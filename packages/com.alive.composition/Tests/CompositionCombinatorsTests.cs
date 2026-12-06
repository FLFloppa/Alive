#nullable enable
using System.Collections.Generic;
using Alive.Core;
using NUnit.Framework;

namespace Alive.Composition.Tests
{
    public sealed class CompositionCombinatorsTests
    {
        [Test]
        public void Sequence_ExecutesInOrder_AndPersistsIndexInSnapshot()
        {
            var log = new List<string>();
            var seq = AliveCompose.Sequence("seq",
                AliveCompose.Action("a", () => log.Add("A")),
                AliveCompose.Delay("wait", 1.0),
                AliveCompose.Action("b", () => log.Add("B")));

            using var agent = AgentRuntime.Create(new AgentBuildOptions(seq));
            var t = new SimulationTime(0.0, 0.25f, 0);

            Assert.That(agent.Step(t).IsRunning, Is.True);
            Assert.That(log, Is.EqualTo(new[] { "A" }));
            Assert.That(agent.NextWakeHint, Is.EqualTo(WakeHint.At(1.0)));

            // Capture snapshot mid-delay and restore into a brand new agent
            var snap = agent.CaptureSnapshot();
            var logRestored = new List<string>();
            var seqRestored = AliveCompose.Sequence("seq",
                AliveCompose.Action("a", () => logRestored.Add("A")),
                AliveCompose.Delay("wait", 1.0),
                AliveCompose.Action("b", () => logRestored.Add("B")));

            using var agent2 = AgentRuntime.Create(new AgentBuildOptions(seqRestored));
            var report = agent2.RestoreSnapshot(snap);
            Assert.That(report.Succeeded, Is.True);

            // At t=0.5 still waiting; at t=1.0 finishes B without re-running A!
            Assert.That(agent2.Step(new SimulationTime(0.5, 0.5f, 1)).IsRunning, Is.True);
            Assert.That(logRestored, Is.Empty);

            var done = agent2.Step(new SimulationTime(1.0, 0.5f, 2));
            Assert.That(done.Outcome.IsSucceeded, Is.True);
            Assert.That(logRestored, Is.EqualTo(new[] { "B" }));
        }

        [Test]
        public void Parallel_CombinesWakeHintsCorrectly_ImmediateBeatsDelay_AndEarliestDelayWins()
        {
            // Case 1: Parallel(Delay(2.0s), Delay(0.5s)) -> WakeHint.At(0.5)
            var twoDelays = AliveCompose.Parallel("delays", ParallelCompletionPolicy.WaitAll,
                AliveCompose.Delay("d_long", 2.0),
                AliveCompose.Delay("d_short", 0.5));

            using (var agent = AgentRuntime.Create(new AgentBuildOptions(twoDelays)))
            {
                var st = agent.Step(new SimulationTime(0.0, 0.1f, 0));
                Assert.That(st.IsRunning, Is.True);
                Assert.That(agent.NextWakeHint, Is.EqualTo(WakeHint.At(0.5)));
            }

            // Case 2: Parallel(Continuous [no RequestWake], Delay(2.0s)) -> WakeHint.Immediate!
            var continuousAndDelay = AliveCompose.Parallel("mixed", ParallelCompletionPolicy.NeverComplete,
                AliveCompose.Action("continuous", _ => ActivityStatus.Running, _ => ActivityStatus.Running),
                AliveCompose.Delay("d_long", 2.0));

            using (var agent = AgentRuntime.Create(new AgentBuildOptions(continuousAndDelay)))
            {
                var st = agent.Step(new SimulationTime(0.0, 0.1f, 0));
                Assert.That(st.IsRunning, Is.True);
                Assert.That(agent.NextWakeHint.Mode, Is.EqualTo(WakeMode.Immediate));
            }
        }

        [Test]
        public void LayeredStack_RespectsSoftStopCommitWindow_AndPreemptsInstantlyOnForceAbortReflex()
        {
            var grenadeKey = new FactKey<bool>("danger.grenade");
            var alertKey = new FactKey<bool>("combat.alert");
            var events = new List<string>();

            var patrolWithCommit = new CommitActivityDef("patrol_commit", commitTicks: 2, events);
            var alertLayer = AliveCompose.Action("alert_act",
                _ => { events.Add("alert_enter"); return ActivityStatus.Running; },
                _ => ActivityStatus.Running);
            var grenadeReflex = AliveCompose.Action("dive_grenade",
                _ => { events.Add("dive_enter"); return ActivityStatus.Running; },
                _ => ActivityStatus.Running);

            var stack = AliveCompose.LayeredStack("subsumption",
                AliveCompose.Layer(Conditions.FactTrue(grenadeKey), grenadeReflex, LayerInterruptMode.ForceAbort),
                AliveCompose.Layer(Conditions.FactTrue(alertKey), alertLayer, LayerInterruptMode.SoftStop),
                AliveCompose.DefaultLayer(patrolWithCommit));

            using var agent = AgentRuntime.Create(new AgentBuildOptions(stack));
            var alertWriter = agent.Knowledge.BindWrite(alertKey);
            var grenadeWriter = agent.Knowledge.BindWrite(grenadeKey);

            var t = new SimulationTime(0, 0.1f, 0);
            agent.Step(t);
            Assert.That(events, Is.EqualTo(new[] { "patrol_enter" }));

            // SoftStop preemption by Alert layer -> patrol enters Stopping for 2 ticks before alert enters.
            alertWriter.Set(true);
            agent.Step(t = t.Advance(0.1f));
            Assert.That(events, Does.Not.Contain("alert_enter"));
            agent.Step(t = t.Advance(0.1f));
            Assert.That(events, Does.Not.Contain("alert_enter"));
            agent.Step(t = t.Advance(0.1f));
            Assert.That(events, Does.Contain("patrol_soft_stopped"));
            Assert.That(events, Does.Contain("alert_enter"));

            // Reset to patrol, then trigger ForceAbort grenade reflex -> immediate abort on same tick!
            alertWriter.Set(false);
            agent.Step(t = t.Advance(0.1f));
            events.Clear();

            grenadeWriter.Set(true);
            agent.Step(t = t.Advance(0.1f));
            Assert.That(events, Is.EqualTo(new[] { "patrol_aborted", "dive_enter" }));
        }

        [Test]
        public void Guard_Cooldown_Timeout_AndCompositionModule_WorkAsExpected()
        {
            var staminaKey = new FactKey<float>("agent.stamina");
            int swings = 0;

            var guardedSwing = AliveCompose.Guard("guard_stamina",
                Conditions.Fact(staminaKey, s => s > 0f),
                AliveCompose.Cooldown("swing_cd", 1.0,
                    AliveCompose.Action("swing", () => swings++)));

            using var agent = AgentRuntime.Create(new AgentBuildOptions(guardedSwing));
            var stamina = agent.Knowledge.BindWrite(staminaKey);
            stamina.Set(10f);

            Assert.That(agent.Step(new SimulationTime(0.0, 0.1f, 0)).Outcome.IsSucceeded, Is.True);
            Assert.That(swings, Is.EqualTo(1));

            // Still on cooldown at t=0.5
            var onCd = agent.Step(new SimulationTime(0.5, 0.5f, 1));
            Assert.That(onCd.Outcome.IsFailed, Is.True);
            Assert.That(onCd.Outcome.Tag, Is.EqualTo(CooldownDefinition.OnCooldownTag));

            // Cooldown elapsed at t=1.1
            Assert.That(agent.Step(new SimulationTime(1.1, 0.6f, 2)).Outcome.IsSucceeded, Is.True);
            Assert.That(swings, Is.EqualTo(2));

            // Guard blocks when stamina drops to 0
            stamina.Set(0f);
            var blocked = agent.Step(new SimulationTime(3.0, 1.9f, 3));
            Assert.That(blocked.Outcome.IsFailed, Is.True);
            Assert.That(blocked.Outcome.Tag, Is.EqualTo(GuardDefinition.GuardFailedTag));

            // Timeout triggers Failed(TimedOutTag)
            var timed = AliveCompose.Timeout("limit", 0.5, AliveCompose.Delay("forever", 10.0));
            using var timeoutAgent = AgentRuntime.Create(new AgentBuildOptions(timed));
            Assert.That(timeoutAgent.Step(new SimulationTime(0.0, 0.1f, 0)).IsRunning, Is.True);
            var timedOut = timeoutAgent.Step(new SimulationTime(0.6, 0.6f, 1));
            Assert.That(timedOut.Outcome.IsFailed, Is.True);
            Assert.That(timedOut.Outcome.Tag, Is.EqualTo(TimeoutDefinition.TimedOutTag));

            // CompositionModule registers into explicit TypeCatalog
            var catalog = new AliveCatalogBuilder().AddModule(new CompositionModule()).Build();
            Assert.That(catalog.TryGetRegistration("alive.composition.sequence", out var reg), Is.True);
            Assert.That(reg.ClrType, Is.EqualTo(typeof(SequenceDefinition)));
        }

        private sealed class CommitActivityDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly int _commitTicks;
            private readonly List<string> _events;

            public CommitActivityDef(NodeId id, int commitTicks, List<string> events)
                => (Id, _commitTicks, _events) = (id, commitTicks, events);

            public IActivityInstance Bind(IBindContext context)
                => new Instance(context.CurrentPath, _commitTicks, _events);

            private sealed class Instance : ActivityInstanceBase
            {
                private readonly int _initialCommitTicks;
                private readonly List<string> _events;
                private int _remaining;

                public Instance(NodePath path, int commitTicks, List<string> events) : base(path)
                    => (_initialCommitTicks, _events) = (commitTicks, events);

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    _remaining = _initialCommitTicks;
                    _events.Add("patrol_enter");
                    return ActivityStatus.Running;
                }

                protected override ActivityStatus OnTick(in TickContext tick)
                {
                    if (Phase == ActivityPhase.Stopping)
                    {
                        _remaining--;
                        if (_remaining <= 0)
                        {
                            _events.Add("patrol_soft_stopped");
                            return ActivityStatus.Stopped();
                        }

                        return ActivityStatus.Stopping;
                    }

                    return ActivityStatus.Running;
                }

                protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
                    => _remaining > 0 ? ActivityStatus.Stopping : ActivityStatus.Stopped(reason);

                protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
                    => _events.Add("patrol_aborted");
            }
        }
    }
}
