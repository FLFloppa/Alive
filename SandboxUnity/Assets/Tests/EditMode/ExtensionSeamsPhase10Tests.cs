#nullable enable
using System;
using System.Collections.Generic;
using Alive.Composition;
using Alive.Coordination;
using Alive.Core;
using Alive.GOAP;
using Alive.Intents;
using Alive.Navigation;
using Alive.Perception;
using Alive.Scheduling;
using Alive.SmartObjects;
using Alive.SpatialQuery;
using Alive.Utility;
using NUnit.Framework;

namespace Alive.Integration.Tests
{
    /// <summary>
    /// End-to-end verification of all 12 Phase 10 deep extension seams discovered by the 6-scenario stress audit.
    /// </summary>
    public sealed class ExtensionSeamsPhase10Tests
    {
        private static AgentRuntime BuildAgent(string id, IActivityDefinition root, Action<AgentBuildOptions>? configure = null)
        {
            var opts = new AgentBuildOptions(root).WithAgentId(id);
            configure?.Invoke(opts);
            return AgentRuntime.Create(opts);
        }

        private static IActivityDefinition BindAction(string id, Func<IBindContext, Func<TickContext, ActivityStatus>> factory)
            => new BoundDelegateActivity(new NodeId(id), factory);

        private sealed class BoundDelegateActivity : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly Func<IBindContext, Func<TickContext, ActivityStatus>> _factory;
            public BoundDelegateActivity(NodeId id, Func<IBindContext, Func<TickContext, ActivityStatus>> factory) => (Id, _factory) = (id, factory);
            public IActivityInstance Bind(IBindContext context) => new Inst(context.CurrentPath, _factory(context));

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly Func<TickContext, ActivityStatus> _fn;
                public Inst(NodePath p, Func<TickContext, ActivityStatus> fn) : base(p) => _fn = fn;
                protected override ActivityStatus OnEnter(in TickContext tick) => _fn(tick);
                protected override ActivityStatus OnTick(in TickContext tick) => _fn(tick);
            }
        }

        // ==================== 1. SCHEDULING: PRIORITY + LOD TIER FACT ====================

        [Test]
        public void AiLodScheduler_HonorsPriorityUnderTightBudget_AndPublishesCurrentLodTag()
        {
            int bossTicks = 0;
            int gruntTicks = 0;
            string? observedBossLod = null;

            var bossDef = BindAction("boss_tick", ctx =>
            {
                var lodReader = ctx.Knowledge.BindRead(SchedulingFacts.CurrentLodTag);
                return _ =>
                {
                    bossTicks++;
                    observedBossLod = lodReader.GetOrDefault();
                    return ActivityStatus.Running;
                };
            });

            var gruntDef = BindAction("grunt_tick", _ => _ =>
            {
                gruntTicks++;
                return ActivityStatus.Running;
            });

            using var grunt1 = BuildAgent("grunt_1", gruntDef);
            using var grunt2 = BuildAgent("grunt_2", gruntDef);
            using var boss = BuildAgent("boss_1", bossDef);

            // Register grunts BEFORE boss, but set tight budget = 1 agent per tick!
            var scheduler = new AiLodScheduler { MaxAgentsPerTick = 1 };
            scheduler.Register(grunt1, new ConstantLodEvaluator(new AgentLodBudget(0.0, priority: 1, lodTag: "crowd_low")));
            scheduler.Register(grunt2, new ConstantLodEvaluator(new AgentLodBudget(0.0, priority: 1, lodTag: "crowd_low")));
            scheduler.Register(boss, new ConstantLodEvaluator(new AgentLodBudget(0.0, priority: 100, lodTag: "hero_full")));

            var clock = new SimulationTime(0.0, 0.05f, 0);
            for (int i = 0; i < 3; i++)
            {
                clock = clock.Advance(0.05f);
                scheduler.Tick(clock.ElapsedSeconds);
                var stats = scheduler.LastStats;
                Assert.That(stats.TickedCount, Is.EqualTo(1));
                Assert.That(stats.DeferredByBudgetCount, Is.EqualTo(2));
            }

            // Boss must never be starved by lower-priority crowd agents registered ahead of it!
            Assert.That(bossTicks, Is.EqualTo(3));
            Assert.That(gruntTicks, Is.EqualTo(0));
            Assert.That(observedBossLod, Is.EqualTo("hero_full"));
            Assert.That(grunt1.Knowledge.BindRead(SchedulingFacts.CurrentLodTag).GetOrDefault(), Is.EqualTo("crowd_low"));
        }

        // ==================== 2. INTENTS: RUNTIME ACTUATOR OVERRIDE & WINNER INSPECTION ====================

        private readonly struct MoveCmd
        {
            public readonly float Speed;
            public MoveCmd(float speed) => Speed = speed;
        }

        private sealed class RecordingActuator : IChannelActuator<MoveCmd>
        {
            public float LastAppliedSpeed;
            public int ApplyCount;
            public void Apply(in MoveCmd intent, in SimulationTime time) { LastAppliedSpeed = intent.Speed; ApplyCount++; }
            public void OnIdle(in SimulationTime time) { }
        }

        [Test]
        public void IntentArbitrator_PushActuatorOverride_SwapsAndRestores_AndExposesLastWinner()
        {
            var moveChannel = new ChannelKey<MoveCmd>("test.move");
            var onFootActuator = new RecordingActuator();
            var vehicleActuator = new RecordingActuator();

            var arbitrator = new IntentArbitratorBuilder()
                .Channel(moveChannel, new HighestPriorityPolicy<MoveCmd>(), onFootActuator)
                .Build();

            var lowSource = NodePath.Root(new NodeId("patrol"));
            var highSource = NodePath.Root(new NodeId("sprint"));
            var writer = arbitrator.BindChannel(moveChannel);

            var rng = new DeterministicRandom(1);
            var tick1 = new TickContext(new AgentId("driver"), new SimulationTime(0.1, 0.1f, 1), rng);
            writer.Submit(new MoveCmd(2f), priority: 10f, lowSource);
            writer.Submit(new MoveCmd(8f), priority: 50f, highSource);
            arbitrator.Flush(in tick1);

            Assert.That(onFootActuator.ApplyCount, Is.EqualTo(1));
            Assert.That(onFootActuator.LastAppliedSpeed, Is.EqualTo(8f));
            Assert.That(arbitrator.TryGetLastWinner(moveChannel, out var winner, out long winnerTick), Is.True);
            Assert.That(winner, Is.EqualTo(highSource));
            Assert.That(winnerTick, Is.EqualTo(1));

            // Board a vehicle: push runtime actuator override — zero AgentRuntime rebuild!
            using (arbitrator.PushActuatorOverride(moveChannel, vehicleActuator))
            {
                var tick2 = new TickContext(new AgentId("driver"), tick1.Time.Advance(0.1f), rng);
                writer.Submit(new MoveCmd(25f), priority: 30f, lowSource);
                arbitrator.Flush(in tick2);

                Assert.That(vehicleActuator.ApplyCount, Is.EqualTo(1));
                Assert.That(vehicleActuator.LastAppliedSpeed, Is.EqualTo(25f));
                Assert.That(onFootActuator.ApplyCount, Is.EqualTo(1));
            }

            // Disembark vehicle: original on-foot actuator is cleanly restored!
            var tick3 = new TickContext(new AgentId("driver"), new SimulationTime(0.3, 0.1f, 3), rng);
            writer.Submit(new MoveCmd(4f), priority: 20f, lowSource);
            arbitrator.Flush(in tick3);
            Assert.That(onFootActuator.ApplyCount, Is.EqualTo(2));
            Assert.That(onFootActuator.LastAppliedSpeed, Is.EqualTo(4f));
        }

        // ==================== 3. SPATIAL QUERY: SQUAD CLAIM REGISTRY ====================

        [Test]
        public void SpatialClaimRegistry_PreventsSquadCoverCollision_AcrossConcurrentAgents()
        {
            var chosenCover = new FactKey<int>("tactics.cover_id");
            var claimRegistry = new SpatialClaimRegistry<int>(static (a, b) => a == b);

            var queryDef = SpatialQueries.Query(
                    new NodeId("find_cover"),
                    SpatialQueries.Generator<int>((_, list) => { list.Add(101); list.Add(102); list.Add(103); }),
                    chosenCover)
                .Filter(new UnclaimedSpatialFilter<int>())
                .Scorer(1f, (id, _) => id == 101 ? 1.0f : (id == 102 ? 0.8f : 0.4f))
                .ClaimWinner(holdSeconds: 5.0)
                .Build();

            using var a1 = BuildAgent("trooper_1", queryDef, o => o.WithCapability<ISpatialClaimRegistry<int>>(claimRegistry));
            using var a2 = BuildAgent("trooper_2", queryDef, o => o.WithCapability<ISpatialClaimRegistry<int>>(claimRegistry));

            var t = new SimulationTime(1.0, 0.1f, 1);
            a1.Step(in t);
            a2.Step(in t);

            int cover1 = a1.Knowledge.BindRead(chosenCover).GetOrDefault(-1);
            int cover2 = a2.Knowledge.BindRead(chosenCover).GetOrDefault(-1);

            Assert.That(cover1, Is.EqualTo(101));
            Assert.That(cover2, Is.EqualTo(102));
            Assert.That(cover1, Is.Not.EqualTo(cover2));
        }

        // ==================== 4. NAVIGATION: MOVING SHIP FRAME, SPHERICAL GRAVITY & LIVE PROFILE ====================

        private sealed class TranslatingFrame : INavigationReferenceFrame
        {
            public NavVec3 Offset { get; set; }
            public NavVec3 FrameVelocity { get; set; }
            public NavVec3 WorldToLocalPoint(in NavVec3 p) => p - Offset;
            public NavVec3 LocalToWorldPoint(in NavVec3 p) => p + Offset;
            public NavVec3 WorldToLocalDirection(in NavVec3 d) => d;
            public NavVec3 LocalToWorldDirection(in NavVec3 d) => d;
        }

        [Test]
        public void Navigation_MovingShipFrame_SphericalPlanetGravity_AndLiveProfileSwitch()
        {
            // A) Spherical planet gravity field: accepts floor on south pole (normal = -Y) relative to planet center (0, 10, 0)!
            var planetPolicy = new GravityFloorSurfacePolicy(35f, new SphericalPlanetGravityField(new NavVec3(0f, 10f, 0f)));
            var northPole = new NavPose(new NavVec3(0f, 20f, 0f), new NavVec3(0f, 1f, 0f));
            var southPole = new NavPose(new NavVec3(0f, 0f, 0f), new NavVec3(0f, -1f, 0f));
            var sidewaysWall = new NavPose(new NavVec3(0f, 20f, 0f), new NavVec3(1f, 0f, 0f));
            Assert.That(planetPolicy.Accepts(in northPole), Is.True);
            Assert.That(planetPolicy.Accepts(in southPole), Is.True);
            Assert.That(planetPolicy.Accepts(in sidewaysWall), Is.False);

            // B) Moving ship deck wrapped in MovingFrameNavDomain — 0ms rebake after ship moves 500m!
            var shipLocal = new SimpleGraphNavDomain("ship_deck");
            var n0 = shipLocal.AddNode(new NavPose(new NavVec3(0f, 0f, 0f), NavVec3.Up));
            var n1 = shipLocal.AddNode(new NavPose(new NavVec3(4f, 0f, 0f), NavVec3.Up));
            var nAir = shipLocal.AddNode(new NavPose(new NavVec3(4f, 5f, 0f), NavVec3.Zero));
            shipLocal.Connect(n0, n1, baseCost: 4f);
            shipLocal.Connect(n1, nAir, baseCost: 5f);

            var shipFrame = new TranslatingFrame { Offset = new NavVec3(500f, 20f, -100f) };
            var movingDeck = new MovingFrameNavDomain(shipLocal, shipFrame);

            var world = new NavigationWorld();
            world.RegisterDomain(movingDeck);
            var planner = new BudgetedNavigationPlanner();
            var profile = new NavigationAgentProfile(radius: 0.4f, surfacePolicy: new GravityFloorSurfacePolicy(45f));

            using var scope = new KnowledgeScope("ship_agent");
            var time = new SimulationTime(1.0, 0.1f, 1);
            var query = new NavQueryContext(new AgentId("pirate"), profile, scope, new CapabilityMap(), in time);

            var route = new NavigationRoute();
            // Ground-only profile reaches deck node at world (504, 20, -100), cannot reach air node (504, 25, -100)
            Assert.That(planner.TryPlanRoute(world, new NavVec3(500f, 20f, -100f), new NavVec3(504f, 20f, -100f), in query, route), Is.True);
            Assert.That(route.Segments[route.SegmentCount - 1].TargetPose.Position.X, Is.EqualTo(504f).Within(0.01f));

            Assert.That(planner.TryPlanRoute(world, new NavVec3(500f, 20f, -100f), new NavVec3(504f, 25f, -100f), in query, route), Is.False);

            // Live profile mutation (shapeshift to winged form — no AgentRuntime rebuild!): now reaches air node!
            profile.SetSurfacePolicy(AnySurfaceOrVolumePolicy.Instance);
            Assert.That(planner.TryPlanRoute(world, new NavVec3(500f, 20f, -100f), new NavVec3(504f, 25f, -100f), in query, route), Is.True);
        }

        // ==================== 5. UTILITY AI: PARAMETERIZED TARGETS, TOP-K & PERSONALITY MODIFIERS ====================

        private sealed class StaticTargetsProvider<T> : IUtilityTargetProviderDefinition<T>, IUtilityTargetProviderInstance<T>
        {
            private readonly T[] _items;
            public StaticTargetsProvider(params T[] items) => _items = items;
            public IUtilityTargetProviderInstance<T> Bind(IBindContext context) => this;
            public void CollectTargets(in TickContext tick, IList<T> output) { for (int i = 0; i < _items.Length; i++) output.Add(_items[i]); }
            public void Dispose() { }
        }

        [Test]
        public void Utility_ParameterizedTargets_WeightedTopK_AndTraitTagModifiers()
        {
            var chosenEnemyFact = new FactKey<string>("combat.chosen_enemy");
            var enragedFact = new FactKey<bool>("status.enraged");
            string? attackedTarget = null;
            string? chosenAction = null;

            var snipeAct = BindAction("snipe", ctx =>
            {
                var r = ctx.Knowledge.BindRead(chosenEnemyFact);
                return _ => { chosenAction = "snipe"; attackedTarget = r.GetOrDefault(); return ActivityStatus.Running; };
            });

            var chargeAct = BindAction("charge", ctx =>
            {
                var r = ctx.Knowledge.BindRead(chosenEnemyFact);
                return _ => { chosenAction = "charge"; attackedTarget = r.GetOrDefault(); return ActivityStatus.Running; };
            });

            var targets = new StaticTargetsProvider<string>("tank", "healer");
            var selector = new ParameterizedUtilitySelectorDefinition<string>(
                new NodeId("tactical_util"),
                targets,
                chosenEnemyFact,
                new[]
                {
                    new ParameterizedUtilityOptionDefinition<string>(
                        "snipe",
                        snipeAct,
                        new ITargetConsiderationDefinition<string>[]
                        {
                            new DelegateTargetConsideration<string>("vuln", (t, _) => t == "healer" ? 0.9f : 0.3f)
                        },
                        weight: 1f,
                        inertiaBonus: 0f,
                        tags: new[] { "ranged" }),
                    new ParameterizedUtilityOptionDefinition<string>(
                        "charge",
                        chargeAct,
                        new ITargetConsiderationDefinition<string>[]
                        {
                            new DelegateTargetConsideration<string>("aggro", (t, _) => t == "tank" ? 0.65f : 0.2f)
                        },
                        weight: 1f,
                        inertiaBonus: 0f,
                        tags: new[] { "aggressive" })
                },
                selectionPolicy: ArgMaxSelectionPolicy.Instance,
                modifiers: new IUtilityScoreModifierDefinition[]
                {
                    new FactTagUtilityModifier(enragedFact, "aggressive", multiplierWhenTrue: 2.0f)
                });

            using var agent = BuildAgent("raider", selector);
            var t = new SimulationTime(0.1, 0.1f, 1);

            // Calm state: (snipe, healer) = 0.9 beats (charge, tank) = 0.65
            agent.Step(in t);
            Assert.That(chosenAction, Is.EqualTo("snipe"));
            Assert.That(attackedTarget, Is.EqualTo("healer"));

            // Enraged state: FactTagUtilityModifier boosts "aggressive" x2 => (charge, tank) = 1.30 beats (snipe, healer) = 0.90!
            agent.Knowledge.BindWrite(enragedFact).Set(true);
            t = t.Advance(0.1f);
            agent.Step(in t);
            Assert.That(chosenAction, Is.EqualTo("charge"));
            Assert.That(attackedTarget, Is.EqualTo("tank"));

            // Also verify WeightedRandomTopKSelectionPolicy distributes across top-K deterministically
            var topK = new WeightedRandomTopKSelectionPolicy(topK: 2);
            var rng = new DeterministicRandom(42);
            Span<float> scores = stackalloc float[] { 0.8f, 0.78f, 0.05f };
            int hits0 = 0, hits1 = 0, hits2 = 0;
            for (int i = 0; i < 60; i++)
            {
                int w = topK.SelectWinner(scores, 0.01f, rng);
                if (w == 0) hits0++;
                else if (w == 1) hits1++;
                else if (w == 2) hits2++;
            }

            Assert.That(hits0, Is.GreaterThan(10));
            Assert.That(hits1, Is.GreaterThan(10));
            Assert.That(hits2, Is.EqualTo(0));
        }

        // ==================== 6. COORDINATION: TOKEN PRIORITY PREEMPTION & REVOCATION ====================

        [Test]
        public void TokenPool_HighPriorityBossPreemptsLowPriorityGrunt_AndRevokesChildActivity()
        {
            var attackToken = new TokenKey("combat.melee_slot");
            var pools = new TokenPoolSet().Add(attackToken, capacity: 1, cooldownSeconds: 2.0);

            bool gruntChildStopped = false;
            bool bossEntered = false;

            var gruntInner = new TrackedLoopActivity("grunt_swing", () => gruntChildStopped = true);
            var bossInner = BindAction("boss_slam", _ => _ => { bossEntered = true; return ActivityStatus.Running; });

            var gruntDef = new AcquireTokenScopeDefinition("grunt_tok", attackToken, gruntInner, priority: 1f, allowPreemption: false);
            var bossDef = new AcquireTokenScopeDefinition("boss_tok", attackToken, bossInner, priority: 100f, allowPreemption: true);

            using var grunt = BuildAgent("grunt", gruntDef, o => o.WithCapability<ITokenPoolSet>(pools));
            using var boss = BuildAgent("boss", bossDef, o => o.WithCapability<ITokenPoolSet>(pools));

            var t = new SimulationTime(1.0, 0.1f, 1);
            grunt.Step(in t);
            Assert.That(pools.GetActiveCount(attackToken, t.ElapsedSeconds), Is.EqualTo(1));

            // Boss arrives with priority=100 and allowPreemption=true -> preempts grunt immediately (no cooldown lock)!
            t = t.Advance(0.1f);
            boss.Step(in t);
            Assert.That(bossEntered, Is.True);
            Assert.That(pools.GetActiveCount(attackToken, t.ElapsedSeconds), Is.EqualTo(1));

            // On grunt's next step, AcquireTokenScope sees revocation and cleanly stops grunt's child with TokenRevokedTag!
            var gruntStatus = grunt.Step(in t);
            Assert.That(gruntChildStopped, Is.True);
            Assert.That(gruntStatus.IsCompleted, Is.True);
            Assert.That(gruntStatus.Outcome.Tag, Is.EqualTo(AcquireTokenScopeDefinition.TokenRevokedTag));
        }

        private sealed class TrackedLoopActivity : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly Action _onStop;
            public TrackedLoopActivity(NodeId id, Action onStop) => (Id, _onStop) = (id, onStop);
            public IActivityInstance Bind(IBindContext context) => new Inst(context.CurrentPath, _onStop);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly Action _onStop;
                public Inst(NodePath p, Action onStop) : base(p) => _onStop = onStop;
                protected override ActivityStatus OnEnter(in TickContext tick) => ActivityStatus.Running;
                protected override ActivityStatus OnTick(in TickContext tick) => ActivityStatus.Running;
                protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason) { _onStop(); return ActivityStatus.Stopped(reason); }
                protected override void OnForceAbort(in TickContext tick, OutcomeTag reason) => _onStop();
            }
        }

        // ==================== 7. SMART OBJECTS: COOPERATIVE SYNC BARRIER ====================

        [Test]
        public void SmartObjects_CooperativeSyncBarrier_SynchronizesPartners_AndPropagatesAbort()
        {
            var barrier = new SmartObjectSyncBarrier("buddy_boost_wall", requiredParticipants: 2);
            int aSyncTicks = 0;
            int bSyncTicks = 0;

            var coopA = new CooperativeSyncActivityDefinition("coop_a", barrier,
                BindAction("boost_a", _ => _ => { aSyncTicks++; return ActivityStatus.Running; }), waitTimeoutSeconds: 5.0);
            var coopB = new CooperativeSyncActivityDefinition("coop_b", barrier,
                BindAction("boost_b", _ => _ => { bSyncTicks++; return ActivityStatus.Running; }), waitTimeoutSeconds: 5.0);

            using var agentA = BuildAgent("ally_a", coopA);
            using var agentB = BuildAgent("ally_b", coopB);

            var t = new SimulationTime(0.1, 0.1f, 1);

            // Agent A arrives alone -> waits at barrier, does not run inner activity yet
            agentA.Step(in t);
            Assert.That(aSyncTicks, Is.EqualTo(0));
            Assert.That(barrier.IsReady, Is.False);

            // Agent B arrives -> barrier latches open, BOTH run synchronized activity!
            t = t.Advance(0.1f);
            agentB.Step(in t);
            agentA.Step(in t);
            Assert.That(bSyncTicks, Is.EqualTo(1));
            Assert.That(aSyncTicks, Is.EqualTo(1));

            // Agent A is force-aborted mid-interaction -> barrier aborts -> Agent B cleanly fails with PartnerAbortedTag!
            t = t.Advance(0.1f);
            agentA.ForceAbort(in t);
            var bStatus = agentB.Step(in t);
            Assert.That(bStatus.IsCompleted, Is.True);
            Assert.That(bStatus.Outcome.Tag, Is.EqualTo(CooperativeSyncActivityDefinition.PartnerAbortedTag));
        }

        // ==================== 8. PERCEPTION: MODALITY-PRIORITY PAYLOAD FUSION & SQUAD SHARING ====================

        [Test]
        public void Perception_KindPriorityPayloadFusion_ProtectsVisionFromNoise_AndSharesSquadMemory()
        {
            var policy = new StimulusKindPriorityPayloadFusionPolicy<string>(priorityHoldWindowSeconds: 2.0)
                .WithPriority("vision", 10)
                .WithPriority("radio_intel", 5)
                .WithPriority("hearing", 2);

            var scoutMemory = new PerceptionMemory<string>(payloadFusionPolicy: policy);
            var allyMemory = new PerceptionMemory<string>(payloadFusionPolicy: policy);

            // Scout sees enemy accurately at "Bridge_North"
            scoutMemory.ReportStimulus(new StimulusRecord<string>("enemy_1", "vision", "Bridge_North", 0.9f, 10.0));
            // 0.3s later, noisy footstep hearing arrives with imprecise "Bridge_RoughArea" -> MUST NOT overwrite vision!
            scoutMemory.ReportStimulus(new StimulusRecord<string>("enemy_1", "hearing", "Bridge_RoughArea", 0.4f, 10.3));

            Assert.That(scoutMemory.TryGetRecord("enemy_1", out var scoutRec), Is.True);
            Assert.That(scoutRec.LastKind.Value, Is.EqualTo("vision"));
            Assert.That(scoutRec.LastPayload, Is.EqualTo("Bridge_North"));

            // Scout shares memory over radio with ally who hasn't seen enemy_1 yet
            int shared = scoutMemory.ShareMemoryWith(allyMemory, nowSeconds: 10.5, confidenceScale: 0.8f, overrideKind: "radio_intel");
            Assert.That(shared, Is.EqualTo(1));
            Assert.That(allyMemory.TryGetRecord("enemy_1", out var allyRec), Is.True);
            Assert.That(allyRec.LastKind.Value, Is.EqualTo("radio_intel"));
            Assert.That(allyRec.LastPayload, Is.EqualTo("Bridge_North"));
            Assert.That(allyRec.Confidence, Is.GreaterThan(0.7f));
        }

        // ==================== 9. GOAP: PROCEDURAL PRECONDITIONS & NAVIGATION UNLOCK BRIDGE ====================

        [Test]
        public void Goap_ProceduralPrecondition_ExcludesUnavailableAction_AndBridgesNavigationUnlock()
        {
            var hasKeycardFact = new FactKey<bool>("inv.has_keycard");
            var woodCountFact = new FactKey<int>("inv.wood_count");
            var powerOnFact = new FactKey<bool>("world.power_on");

            var atomHasKeycard = new WorldAtomKey("has_keycard");
            var atomPowerOn = new WorldAtomKey("power_on");
            var executedSteps = new List<string>();

            var pickupKeycard = BindAction("pickup_keycard", ctx =>
            {
                var w = ctx.Knowledge.BindWrite(hasKeycardFact);
                return _ => { executedSteps.Add("pickup_keycard"); w.Set(true); return ActivityStatus.Succeeded(); };
            });
            var flipBreaker = BindAction("flip_breaker", ctx =>
            {
                var w = ctx.Knowledge.BindWrite(powerOnFact);
                return _ => { executedSteps.Add("flip_breaker"); w.Set(true); return ActivityStatus.Succeeded(); };
            });
            var hotwireWood = BindAction("hotwire_with_wood", ctx =>
            {
                var w = ctx.Knowledge.BindWrite(powerOnFact);
                return _ => { executedSteps.Add("hotwire_with_wood"); w.Set(true); return ActivityStatus.Succeeded(); };
            });

            var sensors = new IWorldAtomSensorDefinition[]
            {
                new FactWorldAtomSensorDefinition<bool>(atomHasKeycard, hasKeycardFact, static v => v),
                new FactWorldAtomSensorDefinition<bool>(atomPowerOn, powerOnFact, static v => v)
            };

            var actions = new[]
            {
                // Cheap shortcut (cost=1), BUT requires live procedural precondition: wood >= 5!
                new GoapActionDefinition(
                    "hotwire_with_wood",
                    hotwireWood,
                    Array.Empty<WorldAtomAssignment>(),
                    new[] { new WorldAtomAssignment(atomPowerOn, true) },
                    new ConstantGoapFloatEvaluator(1f),
                    new FactPredicateGoapCondition<int>(woodCountFact, static wood => wood >= 5)),

                // Longer valid 2-step plan (cost=2 + 2 = 4): pickup_keycard -> flip_breaker
                new GoapActionDefinition(
                    "pickup_keycard",
                    pickupKeycard,
                    Array.Empty<WorldAtomAssignment>(),
                    new[] { new WorldAtomAssignment(atomHasKeycard, true) },
                    new ConstantGoapFloatEvaluator(2f)),

                new GoapActionDefinition(
                    "flip_breaker",
                    flipBreaker,
                    new[] { new WorldAtomAssignment(atomHasKeycard, true) },
                    new[] { new WorldAtomAssignment(atomPowerOn, true) },
                    new ConstantGoapFloatEvaluator(2f))
            };

            var domain = new GoapDomainSpec(sensors, actions);

            // Wire GoapDomainSpec into an open ITraversalPreconditionResolver for a blocked Navigation Link!
            var resolver = new InlineGoapNavResolver(domain);
            var graph = new SimpleGraphNavDomain("station");
            var nStart = graph.AddNode(new NavPose(new NavVec3(0f, 0f, 0f), NavVec3.Up));
            var nExit = graph.AddNode(new NavPose(new NavVec3(10f, 0f, 0f), NavVec3.Up));

            var world = new NavigationWorld();
            world.RegisterDomain(graph);
            world.RegisterLink(new PoweredDoorLink(nStart, nExit, powerOnFact));

            using var scope = new KnowledgeScope("engineer");
            scope.BindWrite(woodCountFact).Set(2); // Only 2 wood (< 5), so cheap hotwire is procedurally excluded!

            var profile = new NavigationAgentProfile(radius: 0.4f, surfacePolicy: new GravityFloorSurfacePolicy(45f));
            var time = new SimulationTime(0.0, 0.1f, 0);
            var query = new NavQueryContext(new AgentId("eng_1"), profile, scope, new CapabilityMap(), in time, resolver);

            var planner = new BudgetedNavigationPlanner();
            var route = new NavigationRoute();
            Assert.That(planner.TryPlanRoute(world, new NavVec3(0f, 0f, 0f), new NavVec3(10f, 0f, 0f), in query, route), Is.True);
            Assert.That(route.SegmentCount, Is.EqualTo(1));
            Assert.That(route.Segments[0].PreconditionUnlockActivity, Is.Not.Null);

            // Mounting and ticking the synthesized GOAP unlock sub-activity executes pickup_keycard -> flip_breaker (skipping wood hotwire)!
            using var unlockAgent = BuildAgent("eng_1_run", route.Segments[0].PreconditionUnlockActivity!, o => o.WithKnowledgeScope(scope));
            var st = unlockAgent.Step(in time);
            Assert.That(st.IsCompleted && st.Outcome.IsSucceeded, Is.True);
            Assert.That(executedSteps, Is.EqualTo(new[] { "pickup_keycard", "flip_breaker" }));
            Assert.That(scope.BindRead(powerOnFact).GetOrDefault(), Is.True);
        }

        private sealed class InlineGoapNavResolver : ITraversalPreconditionResolver
        {
            private readonly GoapDomainSpec _domain;
            public InlineGoapNavResolver(GoapDomainSpec domain) => _domain = domain;

            public PreconditionResolution Resolve(ITraversalPrecondition precondition, INavigationLink link, in NavQueryContext query)
            {
                var time = query.Time;
                return _domain.TryProbeGoal(
                        query.AgentId,
                        query.Knowledge,
                        query.Capabilities,
                        in time,
                        new WorldAtomKey(precondition.PreconditionId),
                        true,
                        out var probe)
                    ? new PreconditionResolution(true, probe.TotalCost, probe.SubPlanActivity)
                    : PreconditionResolution.Unresolvable;
            }
        }

        private sealed class PoweredDoorLink : INavigationLink
        {
            private readonly FactKey<bool> _powerOnFact;
            public string LinkId => "powered_airlock";
            public NavNodeRef EntryNode { get; }
            public NavNodeRef ExitNode { get; }
            public NavPose EntryPose { get; }
            public NavPose ExitPose { get; }
            public bool IsBidirectional => false;
            public bool IsEnabled => true;
            public NavAbilityTag RequiredAbility => NavAbilityTag.None;

            public PoweredDoorLink(NavNodeRef entry, NavNodeRef exit, FactKey<bool> powerOnFact)
            {
                EntryNode = entry;
                ExitNode = exit;
                EntryPose = new NavPose(new NavVec3(0f, 0f, 0f), NavVec3.Up);
                ExitPose = new NavPose(new NavVec3(10f, 0f, 0f), NavVec3.Up);
                _powerOnFact = powerOnFact;
            }

            public TraversalEstimate EvaluateTraversal(in NavQueryContext query, bool reverseDirection)
            {
                if (query.Knowledge.BindRead(_powerOnFact).GetOrDefault())
                {
                    return TraversalEstimate.Passable(cost: 1f);
                }

                return TraversalEstimate.BlockedBy(new SimpleTraversalPrecondition("power_on"), baseTraversalCost: 1f);
            }

            public IActivityDefinition CreateTraversalActivity(in NavTraversalExecutionRequest request)
                => AliveCompose.Action("pass_airlock", () => { });
        }
    }
}
