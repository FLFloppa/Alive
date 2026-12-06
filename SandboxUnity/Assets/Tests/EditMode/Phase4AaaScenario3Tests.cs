#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using Alive.BehaviorTree;
using Alive.Composition;
using Alive.Coordination;
using Alive.Core;
using Alive.GOAP;
using Alive.LLM;
using Alive.Perception;
using Alive.SmartObjects;
using Alive.SpatialQuery;
using NUnit.Framework;
using R3;

namespace Alive.Integration.Tests
{
    /// <summary>
    /// Phase 4 Proof-of-Architecture tests covering:
    /// - Alive.Perception (subjective memory, stimulus fusion, confidence decay, Signals)
    /// - Alive.SmartObjects (ReservationLease during SoftStop Stopping vs immediate ForceAbort release)
    /// - Alive.SpatialQuery (time-sliced EQS Generator -> Filter -> Scorer)
    /// - Alive.GOAP (64-bit A* Synchronous, TimeSliced, BackgroundAsync via AsyncInbox, OutcomeTag replanning)
    /// - Full Scenario 3 (Virtual Squad Director + Tokens + SmartObjects + EQS + Background LLM + same-frame ForceAbort cleanup)
    /// </summary>
    public sealed class Phase4AaaScenario3Tests
    {
        private readonly struct Point2D : IEquatable<Point2D>
        {
            public readonly float X;
            public readonly float Y;
            public Point2D(float x, float y) => (X, Y) = (x, y);
            public float DistanceTo(Point2D other)
            {
                float dx = X - other.X;
                float dy = Y - other.Y;
                return (float)Math.Sqrt(dx * dx + dy * dy);
            }

            public bool Equals(Point2D other) => X.Equals(other.X) && Y.Equals(other.Y);
            public override bool Equals(object? obj) => obj is Point2D o && Equals(o);
            public override int GetHashCode() => HashCode.Combine(X, Y);
        }

        [Test]
        public void PerceptionMemory_FusesStimuli_DecaysConfidence_EmitsSpottedAndForgottenSignals()
        {
            var hasTarget = new FactKey<bool>("perc.has_target");
            var primaryPos = new FactKey<Point2D>("perc.primary_pos");
            var confidence = new FactKey<float>("perc.confidence");
            var spottedSignal = new SignalKey<PerceivedRecord<Point2D>>("perc.spotted");
            var forgottenSignal = new SignalKey<PerceivedRecord<Point2D>>("perc.forgotten");

            var memory = new PerceptionMemory<Point2D>(
                new LinearMemoryDecayPolicy(graceSeconds: 1.0, decayPerSecond: 0.5f, forgetThreshold: 0.05f));

            var projector = new PerceptionProjectorDefinition<Point2D>(
                "perception_projector",
                hasTargetFact: hasTarget,
                primaryPayloadFact: primaryPos,
                primaryConfidenceFact: confidence,
                spottedSignal: spottedSignal,
                forgottenSignal: forgottenSignal);

            using var agent = AgentRuntime.Create(new AgentBuildOptions(projector)
                .WithAgentId("guard_stealth")
                .WithCapability(memory));

            var spotted = new List<PerceivedEntityId>();
            var forgotten = new List<PerceivedEntityId>();
            using var sub1 = agent.Signals.Observe(spottedSignal).Subscribe(r => spotted.Add(r.EntityId));
            using var sub2 = agent.Signals.Observe(forgottenSignal).Subscribe(r => forgotten.Add(r.EntityId));

            // Hearing + Vision stimuli fuse confidence toward 1.0
            memory.ReportStimulus(new StimulusRecord<Point2D>("player", "hearing", new Point2D(3f, 4f), 0.4f, 0.0));
            memory.ReportStimulus(new StimulusRecord<Point2D>("player", "vision", new Point2D(5f, 6f), 0.5f, 0.0));

            agent.Step(new SimulationTime(0.0, 0.1f, 0));
            Assert.That(spotted, Is.EqualTo(new[] { new PerceivedEntityId("player") }));
            Assert.That(agent.Knowledge.BindRead(hasTarget).GetOrDefault(), Is.True);
            Assert.That(agent.Knowledge.BindRead(primaryPos).GetOrDefault(), Is.EqualTo(new Point2D(5f, 6f)));
            // Probabilistic OR fusion: 1 - (1 - 0.4)*(1 - 0.5) = 0.70
            Assert.That(agent.Knowledge.BindRead(confidence).GetOrDefault(), Is.EqualTo(0.7f).Within(1e-4f));

            // Within 1.0s grace period -> confidence does not decay
            agent.Step(new SimulationTime(0.8, 0.8f, 1));
            Assert.That(agent.Knowledge.BindRead(confidence).GetOrDefault(), Is.EqualTo(0.7f).Within(1e-4f));

            // After grace period -> decays smoothly
            agent.Step(new SimulationTime(1.5, 0.7f, 2));
            Assert.That(agent.Knowledge.BindRead(confidence).GetOrDefault(), Is.LessThan(0.5f));
            Assert.That(forgotten, Is.Empty);

            // Eventually forgotten -> emits Forgotten signal and clears Knowledge
            agent.Step(new SimulationTime(3.0, 1.5f, 3));
            Assert.That(forgotten, Is.EqualTo(new[] { new PerceivedEntityId("player") }));
            Assert.That(agent.Knowledge.BindRead(hasTarget).GetOrDefault(), Is.False);
            Assert.That(agent.Knowledge.BindRead(confidence).GetOrDefault(), Is.EqualTo(0f));
        }

        [Test]
        public void SmartObjects_SoftStopHoldsReservationDuringStopping_ForceAbortReleasesImmediately()
        {
            var bedTag = new SmartTag("rest.bed");
            var standUpLog = new List<string>();
            var bedInteraction = new BedWithStandUpCommitDef("sleep_in_bed", standUpLog, standUpTicks: 2);
            var bedSlot = new SmartObjectSlot("bed_slot_01", "inn_bed_1", bedInteraction, bedTag);

            var registry = new SmartObjectRegistry();
            registry.Register(bedSlot);

            var useBedDef = new UseSmartObjectByTagDefinition("use_bed", bedTag);

            using var agentA = AgentRuntime.Create(new AgentBuildOptions(useBedDef)
                .WithAgentId("villager_A")
                .WithCapability<ISmartObjectRegistry>(registry));

            using var agentB = AgentRuntime.Create(new AgentBuildOptions(useBedDef)
                .WithAgentId("villager_B")
                .WithCapability<ISmartObjectRegistry>(registry));

            // Agent A reserves bed and mounts its InteractionActivity
            var stA = agentA.Step(new SimulationTime(0.0, 0.1f, 0));
            Assert.That(stA.Phase, Is.EqualTo(ActivityPhase.Running));
            Assert.That(bedSlot.IsReserved, Is.True);
            Assert.That(bedSlot.ReservedBy, Is.EqualTo(new AgentId("villager_A")));

            // Agent B cannot steal the bed while A holds it
            var stB = agentB.Step(new SimulationTime(0.0, 0.1f, 0));
            Assert.That(stB.Outcome.Kind, Is.EqualTo(CompletionKind.Failed));
            Assert.That(stB.Outcome.Tag, Is.EqualTo(UseSmartObjectByTagDefinition.NoAvailableSlotTag));

            // Soft Stop on Agent A: bed must stay reserved while A plays out "stand up" Stopping window!
            var stopA = agentA.RequestStop(new SimulationTime(1.0, 0.1f, 1), new OutcomeTag("alarm"));
            Assert.That(stopA.Phase, Is.EqualTo(ActivityPhase.Stopping));
            Assert.That(bedSlot.IsReserved, Is.True, "ReservationLease must stay held while standing up in Stopping!");

            // Tick 1 of stand-up: still Stopping and reserved
            stopA = agentA.Step(new SimulationTime(1.1, 0.1f, 2));
            Assert.That(stopA.Phase, Is.EqualTo(ActivityPhase.Stopping));
            Assert.That(bedSlot.IsReserved, Is.True);

            // Tick 2 of stand-up: finishes cleanly and releases bed!
            stopA = agentA.Step(new SimulationTime(1.2, 0.1f, 3));
            Assert.That(stopA.Outcome.Kind, Is.EqualTo(CompletionKind.Stopped));
            Assert.That(bedSlot.IsReserved, Is.False);
            Assert.That(standUpLog, Contains.Item("villager_A:stood_up"));

            // Now Agent B reserves the bed
            stB = agentB.Step(new SimulationTime(1.3, 0.1f, 4));
            Assert.That(stB.Phase, Is.EqualTo(ActivityPhase.Running));
            Assert.That(bedSlot.ReservedBy, Is.EqualTo(new AgentId("villager_B")));

            // Instant ForceAbort (death) on Agent B releases bed in the EXACT SAME FRAME!
            agentB.ForceAbort(new SimulationTime(1.4, 0.1f, 5), new OutcomeTag("killed"));
            Assert.That(bedSlot.IsReserved, Is.False, "ForceAbort must release SmartObject ReservationLease immediately!");
        }

        [Test]
        public void SpatialQuery_TimeSlicedPipeline_FiltersScoresAndSelectsDeterministically()
        {
            var outputSpot = new FactKey<Point2D>("tactical.cover_spot");
            var grenadePos = new Point2D(5f, 0f);
            var idealCover = new Point2D(10f, 0f);

            var queryDef = SpatialQueries.Query("find_cover",
                    SpatialQueries.Generator<Point2D>((_, list) =>
                    {
                        for (int i = 0; i < 30; i++)
                        {
                            list.Add(new Point2D(i, 0f));
                        }
                    }),
                    outputSpot)
                .Filter(p => p.DistanceTo(grenadePos) >= 4.0f) // Exclude points near grenade (x = 2..8)
                .Scorer(2.0f, p => 1f / (1f + p.DistanceTo(idealCover)), "near_ideal_cover")
                .TimeSliced(maxEvaluationsPerTick: 10)
                .Build();

            var traceSink = new TestAssertionTraceSink();
            using var agent = AgentRuntime.Create(new AgentBuildOptions(queryDef)
                .WithAgentId("tactical_unit")
                .WithTraceSink(traceSink));

            // 30 items / 10 per tick = exactly 3 ticks
            Assert.That(agent.Step(new SimulationTime(0.0, 0.016f, 0)).Phase, Is.EqualTo(ActivityPhase.Running));
            Assert.That(agent.Step(new SimulationTime(0.016, 0.016f, 1)).Phase, Is.EqualTo(ActivityPhase.Running));
            var finalStatus = agent.Step(new SimulationTime(0.032, 0.016f, 2));

            Assert.That(finalStatus.Outcome.Kind, Is.EqualTo(CompletionKind.Succeeded));
            Assert.That(agent.Knowledge.BindRead(outputSpot).GetOrDefault(), Is.EqualTo(idealCover));

            SpatialQueryTracePayload? foundTrace = null;
            for (int i = 0; i < traceSink.Records.Count; i++)
            {
                if (traceSink.Records[i].Payload is SpatialQueryTracePayload sp)
                {
                    foundTrace = sp;
                    break;
                }
            }

            Assert.That(foundTrace, Is.Not.Null);
            Assert.That(foundTrace!.GeneratedCount, Is.EqualTo(30));
            Assert.That(foundTrace.TicksSpent, Is.EqualTo(3));
        }

        [Test]
        public void Goap_ReplansOnFailureOutcomeTag_AndSupportsTimeSlicedAndBackgroundAsyncModes()
        {
            var hasKeyFact = new FactKey<bool>("goap.has_key");
            var sideUnlockedFact = new FactKey<bool>("goap.side_unlocked");
            var inVaultFact = new FactKey<bool>("goap.in_vault");

            var executed = new List<string>();
            var lockedTag = new OutcomeTag("door.locked");

            GoapAgentDefinition BuildHeistGoap(GoapPlanningMode mode)
            {
                return GoapPlanner.Create("heist_goap")
                    .SenseBool("has_key", hasKeyFact)
                    .SenseBool("side_unlocked", sideUnlockedFact)
                    .SenseBool("in_vault", inVaultFact)
                    // Cheap shortcut (cost 1) that fails at runtime because door is locked!
                    .Action("open_front_door",
                        AliveCompose.Action("try_front", _ =>
                        {
                            executed.Add("open_front_door:failed");
                            return ActivityStatus.Failed(lockedTag);
                        }),
                        a => a.Effect("in_vault").Cost(1f))
                    // Longer fallback chain: find_key -> unlock_side_door -> enter_vault
                    .Action("find_key",
                        AliveCompose.Sequence("find_key_seq",
                            AliveCompose.Action("search", () => executed.Add("find_key"))),
                        a => a.Effect("has_key").Cost(2f))
                    .Action("unlock_side_door",
                        AliveCompose.Action("unlock", () => executed.Add("unlock_side_door")),
                        a => a.Require("has_key").Effect("side_unlocked").Cost(2f))
                    .Action("enter_vault",
                        AliveCompose.Action("enter", () => executed.Add("enter_vault")),
                        a => a.Require("side_unlocked").Effect("in_vault").Cost(1f))
                    .Goal("reach_vault", g => g.Desire("in_vault").Priority(10f))
                    .Mode(mode, maxNodesPerTick: 2)
                    .Build();
            }

            // 1. Synchronous + OutcomeTag replanning proof
            var trace = new TestAssertionTraceSink();
            using (var agent = AgentRuntime.Create(new AgentBuildOptions(BuildHeistGoap(GoapPlanningMode.Synchronous))
                       .WithAgentId("thief_sync")
                       .WithTraceSink(trace)))
            {
                var st = agent.Step(new SimulationTime(0.0, 0.1f, 0));
                Assert.That(st.Outcome.Kind, Is.EqualTo(CompletionKind.Succeeded));
                Assert.That(executed, Is.EqualTo(new[]
                {
                    "open_front_door:failed",
                    "find_key",
                    "unlock_side_door",
                    "enter_vault"
                }));

                bool sawReplan = false;
                for (int i = 0; i < trace.Records.Count; i++)
                {
                    if (trace.Records[i].Payload is GoapTracePayload gp &&
                        gp.EventKind == "goap.replan" &&
                        gp.Detail.Contains("door.locked"))
                    {
                        sawReplan = true;
                        break;
                    }
                }

                Assert.That(sawReplan, Is.True, "GOAP should emit goap.replan trace including failure OutcomeTag.");
            }

            // 2. TimeSliced mode proof
            executed.Clear();
            using (var sliced = AgentRuntime.Create(new AgentBuildOptions(BuildHeistGoap(GoapPlanningMode.TimeSliced))
                       .WithAgentId("thief_sliced")))
            {
                ActivityStatus st = default;
                int ticks = 0;
                for (int i = 0; i < 20; i++)
                {
                    ticks++;
                    st = sliced.Step(new SimulationTime(i * 0.1, 0.1f, i));
                    if (st.IsCompleted) break;
                }

                Assert.That(st.Outcome.Kind, Is.EqualTo(CompletionKind.Succeeded));
                Assert.That(ticks, Is.GreaterThan(1), "TimeSliced mode should spread node expansions across ticks.");
                Assert.That(executed, Contains.Item("enter_vault"));
            }

            // 3. BackgroundAsync mode proof (A* on worker thread -> delivered via IAsyncInbox)
            executed.Clear();
            using (var asyncAgent = AgentRuntime.Create(new AgentBuildOptions(BuildHeistGoap(GoapPlanningMode.BackgroundAsync))
                       .WithAgentId("thief_async")))
            {
                var st = asyncAgent.Step(new SimulationTime(0.0, 0.1f, 0));
                Assert.That(st.Phase, Is.EqualTo(ActivityPhase.Running));

                // Pump until background plan lands in AsyncInbox and completes replanning too
                int guard = 0;
                while (st.IsActive && guard < 100)
                {
                    Thread.Sleep(5);
                    guard++;
                    st = asyncAgent.Step(new SimulationTime(guard * 0.05, 0.05f, guard));
                }

                Assert.That(st.Outcome.Kind, Is.EqualTo(CompletionKind.Succeeded));
                Assert.That(executed, Contains.Item("enter_vault"));
            }
        }

        [Test]
        public void FullScenario3_SquadDirector_Tokens_SmartObjects_Eqs_Llm_ForceAbortReleasesEverythingSameFrame()
        {
            // Shared world/squad infrastructure (no global singletons!)
            using var worldScope = new KnowledgeScope("world");
            using var squadScope = (KnowledgeScope)worldScope.CreateChild("squad_alpha");

            var squadAlertFact = new FactKey<bool>("squad.alert");
            var selectedFlankSpot = new FactKey<Point2D>("tactical.flank_spot");
            var llmPromptSignal = new SignalKey<string>("dialogue.squad_radio");
            var flankToken = new TokenKey("combat.flank");
            var coverPostTag = new SmartTag("cover.high");
            var flankerRole = new RoleKey("flanker");

            var tokenPools = new TokenPoolSet().Add(flankToken, capacity: 1, cooldownSeconds: 0.0);
            var squadRoster = new SquadRoster("squad_alpha");
            var smartRegistry = new SmartObjectRegistry();

            var highCoverSlot = new SmartObjectSlot(
                "cover_crate_01",
                "crate_alpha",
                AliveCompose.Action("hold_cover", _ => ActivityStatus.Running, _ => ActivityStatus.Running),
                coverPostTag);
            smartRegistry.Register(highCoverSlot);

            // 1. Virtual Squad Director (same AgentRuntime, zero body capabilities!)
            // Declares squad-level output fact slot in squadScope during Bind Phase (so child soldiers inherit it!)
            var squadAlertWriter = squadScope.BindWrite(squadAlertFact);
            var directorBrain = AliveCompose.Action("assign_flanker_and_alert", _ =>
            {
                if (squadRoster.Members.Count > 0 && squadRoster.CountWithRole(flankerRole) == 0)
                {
                    squadRoster.AssignRole(squadRoster.Members[0].AgentId, flankerRole);
                }

                squadAlertWriter.Set(true);
                return ActivityStatus.Running;
            }, _ => ActivityStatus.Running);

            using var squadDirector = AgentRuntime.Create(new AgentBuildOptions(directorBrain)
                .WithAgentId("squad_director")
                .WithKnowledgeScope(squadScope)
                .WithCapability<ISquadRoster>(squadRoster)
                .WithCapability<ITokenPoolSet>(tokenPools));

            // 2. Combat Soldier combining ALL layers in one Parallel:
            //    - Squad-inherited KnowledgeScope + Perception
            //    - Tactical Flank branch: AcquireTokenScope("combat.flank") -> SpatialQuery(EQS) -> UseSmartObject("cover.high")
            //    - Background System-2 LLM Cognition holding an in-flight async request
            var mockLlm = new ScriptedMockLlmClient();
            mockLlm.EnqueueControlled(out var pendingLlmCall);

            var flankEqs = SpatialQueries.Query("eqs_flank",
                    SpatialQueries.Generator<Point2D>((_, list) =>
                    {
                        list.Add(new Point2D(2f, 0f));
                        list.Add(new Point2D(12f, 4f));
                    }),
                    selectedFlankSpot)
                .Scorer(1.0f, p => p.X, "prefer_far_flank")
                .Build();

            var combatBranch = Bt.Selector("tactical_combat",
                new AcquireTokenScopeDefinition("claim_flank", flankToken,
                    Bt.Sequence("execute_flank",
                        flankEqs,
                        new UseSmartObjectByTagDefinition("occupy_high_cover", coverPostTag))));

            var llmLayer = new LlmCognitionDefinition(
                "llm_system2",
                trigger: new IntervalLlmTrigger(5.0, triggerImmediatelyOnFirstTick: true),
                projector: new SimpleContextProjector(),
                tools: Array.Empty<IAgentTool>(),
                stalenessGuard: AlwaysValidStalenessGuard.Instance);

            var soldierRoot = AliveCompose.Parallel("soldier_root", ParallelCompletionPolicy.NeverComplete,
                AliveCompose.Guard("only_when_squad_alert", Conditions.FactTrue(squadAlertFact), combatBranch),
                llmLayer);

            using var soldierScope = (KnowledgeScope)squadScope.CreateChild("soldier_01");
            using var soldier1 = AgentRuntime.Create(new AgentBuildOptions(soldierRoot)
                .WithAgentId("soldier_01")
                .WithKnowledgeScope(soldierScope)
                .WithCapability<ITokenPoolSet>(tokenPools)
                .WithCapability<ISmartObjectRegistry>(smartRegistry)
                .WithCapability<ILlmClient>(mockLlm));

            squadRoster.AddMember(soldier1);

            // Step director: assigns "flanker" role and sets squad.alert = true in shared squadScope
            squadDirector.Step(new SimulationTime(0.0, 0.1f, 0));
            Assert.That(soldier1.Knowledge.BindRead(CoordinationFacts.AssignedRole).GetOrDefault(), Is.EqualTo(flankerRole));

            // Step soldier -> dispatches LLM req + claims flank token + runs EQS + reserves high cover!
            soldier1.Signals.Publish(llmPromptSignal, "Status report?");
            soldier1.Step(new SimulationTime(0.1, 0.1f, 1));

            // Verify all three resources are simultaneously active on soldier_01!
            Assert.That(tokenPools.GetActiveCount(flankToken, 0.1), Is.EqualTo(1), "Soldier should hold combat.flank TokenLease.");
            Assert.That(soldier1.Knowledge.BindRead(selectedFlankSpot).GetOrDefault(), Is.EqualTo(new Point2D(12f, 4f)), "EQS should have selected best flank spot.");
            Assert.That(highCoverSlot.IsReserved, Is.True, "Soldier should hold SmartObject ReservationLease.");
            Assert.That(highCoverSlot.ReservedBy, Is.EqualTo(new AgentId("soldier_01")));
            Assert.That(mockLlm.RequestCount, Is.EqualTo(1), "LLM System-2 request should be in-flight.");
            Assert.That(pendingLlmCall.Task.IsCompleted, Is.False);

            // CRITICAL AAA INVARIANT: Soldier dies -> ForceAbort MUST release token, SmartObject lease, AND cancel LLM in the EXACT SAME FRAME!
            soldier1.ForceAbort(new SimulationTime(0.2, 0.1f, 2), new OutcomeTag("combat.killed"));

            Assert.That(tokenPools.GetActiveCount(flankToken, 0.2), Is.EqualTo(0), "TokenLease MUST be released immediately on ForceAbort.");
            Assert.That(tokenPools.GetAvailableCount(flankToken, 0.2), Is.EqualTo(1));
            Assert.That(highCoverSlot.IsReserved, Is.False, "SmartObject ReservationLease MUST be released immediately on ForceAbort.");
            Assert.That(mockLlm.CancelledCount, Is.EqualTo(1), "In-flight LLM CancellationToken MUST fire immediately on ForceAbort.");

            // Another teammate can immediately claim both the flank token and the high cover slot!
            Assert.That(tokenPools.TryAcquire(flankToken, "soldier_02", 0.2, out var backupLease), Is.True);
            Assert.That(highCoverSlot.TryReserve("soldier_02", out var backupSlotLease), Is.True);
            backupLease.Dispose();
            backupSlotLease.Dispose();
        }

        private sealed class SimpleContextProjector : IContextProjector
        {
            public LlmRequest BuildRequest(IKnowledgeScope knowledge, IReadOnlyList<LlmToolDescriptor> tools, in TickContext tick)
                => new LlmRequest("Squad tactical radio", new[] { new LlmMessage("user", tick.AgentId.Value) }, tools);
        }

        private sealed class BedWithStandUpCommitDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly List<string> _log;
            private readonly int _standUpTicks;

            public BedWithStandUpCommitDef(NodeId id, List<string> log, int standUpTicks)
                => (Id, _log, _standUpTicks) = (id, log, standUpTicks);

            public IActivityInstance Bind(IBindContext context) => new Inst(context.CurrentPath, _log, _standUpTicks);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly List<string> _log;
                private readonly int _standUpTicks;
                private int _remaining;
                private OutcomeTag _stopReason;

                public Inst(NodePath p, List<string> log, int standUpTicks) : base(p)
                    => (_log, _standUpTicks) = (log, standUpTicks);

                protected override ActivityStatus OnEnter(in TickContext tick) => ActivityStatus.Running;

                protected override ActivityStatus OnTick(in TickContext tick)
                {
                    if (Phase == ActivityPhase.Stopping)
                    {
                        _remaining--;
                        if (_remaining <= 0)
                        {
                            _log.Add($"{tick.AgentId.Value}:stood_up");
                            return ActivityStatus.Stopped(_stopReason);
                        }

                        return ActivityStatus.Stopping;
                    }

                    return ActivityStatus.Running;
                }

                protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
                {
                    _stopReason = reason;
                    _remaining = _standUpTicks;
                    return ActivityStatus.Stopping;
                }
            }
        }
    }
}
