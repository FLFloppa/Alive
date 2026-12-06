#nullable enable
using System.Collections.Generic;
using System.Linq;
using Alive.BehaviorTree;
using Alive.Composition;
using Alive.Core;
using Alive.FSM;
using Alive.Utility;
using NUnit.Framework;

namespace Alive.Integration.Tests
{
    /// <summary>
    /// Proves arbitrary multi-paradigm nesting without cross-paradigm dependencies:
    /// 1) Utility -> HFSM -> BehaviorTree -> Nested Mini-FSM (LeapAttack with non-interruptible Commit)
    /// 2) BehaviorTree -> [Node A: StateMachine, Node B: UtilitySelector -> Nested BT]
    /// </summary>
    public sealed class MultiParadigmCompositionTests
    {
        private static readonly FactKey<float> ThreatLevel = new FactKey<float>("hunter.threat");
        private static readonly FactKey<float> HealthRatio = new FactKey<float>("hunter.hp_ratio");
        private static readonly FactKey<float> DistanceToTarget = new FactKey<float>("hunter.distance");
        private static readonly FactKey<bool> HasTarget = new FactKey<bool>("hunter.has_target");
        private static readonly SignalKey<int> TargetSpottedSignal = new SignalKey<int>("perception.target_spotted");
        private static readonly SignalKey<int> StunnedSignal = new SignalKey<int>("combat.stunned");

        [Test]
        public void FourLevelNesting_Utility_HFSM_BT_CommitLeaf_PropagatesSoftStopAndForceAbortCleanly()
        {
            var events = new List<string>();
            var trace = new TestAssertionTraceSink();

            // Level 4 (innermost): LeapAttack with 2-tick non-interruptible mid-air commit window
            var leapWithCommit = new MidAirLeapDefinition("leap_attack", airTicks: 2, events);

            // Level 3: Behavior Tree inside FSM's "combat" state
            var combatBt = Bt.Selector("combat_bt",
                Bt.Guard("leap_guard", DistanceToTarget, d => d >= 3f && d <= 8f, leapWithCommit),
                AliveCompose.Action("melee_swing", _ =>
                {
                    events.Add("melee_tick");
                    return ActivityStatus.Running;
                }, _ => ActivityStatus.Running));

            // Level 2: HFSM inside Utility's "hunt" option
            var huntFsm = Fsm.Machine("hunt_fsm", initialState: "investigate")
                .State("investigate", AliveCompose.Action("search", _ =>
                {
                    events.Add("investigate_enter");
                    return ActivityStatus.Running;
                }, _ => ActivityStatus.Running))
                .State("combat", combatBt)
                .State("retreat", AliveCompose.Action("flee", _ =>
                {
                    events.Add("retreat_enter");
                    return ActivityStatus.Running;
                }, _ => ActivityStatus.Running))
                .State("stunned", AliveCompose.Action("stun", _ =>
                {
                    events.Add("stunned_enter");
                    return ActivityStatus.Running;
                }, _ => ActivityStatus.Running))
                .Transition("investigate", "combat", Fsm.OnSignal(TargetSpottedSignal))
                .Transition("combat", "retreat", Fsm.WhenFact(HealthRatio, hp => hp < 0.25f), FsmInterruptMode.SoftStop)
                .AnyStateTransition("stunned", Fsm.OnSignal(StunnedSignal), FsmInterruptMode.ForceAbort)
                .Build();

            // Level 1 (root): Utility Selector choosing between Patrol and Hunt(HFSM)
            var hunterRoot = UtilityAI.Selector("hunter_root")
                .Option("patrol", AliveCompose.Action("patrol_act", _ =>
                {
                    events.Add("patrol_enter");
                    return ActivityStatus.Running;
                }, _ => ActivityStatus.Running), UtilityAI.Constant(0.3f))
                .Option("hunt", huntFsm,
                    UtilityAI.FactFloat(ThreatLevel, ResponseCurves.Linear()),
                    inertiaBonus: 0.1f)
                .Build();

            using var agent = AgentRuntime.Create(new AgentBuildOptions(hunterRoot)
                .WithAgentId("hunter_01")
                .WithTraceSink(trace));

            var threat = agent.Knowledge.BindWrite(ThreatLevel);
            var hp = agent.Knowledge.BindWrite(HealthRatio);
            var dist = agent.Knowledge.BindWrite(DistanceToTarget);

            threat.Set(0.1f);
            hp.Set(1.0f);
            dist.Set(5.0f);

            var t = new SimulationTime(0.0, 0.1f, 0);
            agent.Step(t);
            Assert.That(events, Is.EqualTo(new[] { "patrol_enter" }));

            // Threat rises -> Utility switches Patrol -> Hunt (FSM enters Investigate)
            threat.Set(0.9f);
            agent.Step(t = t.Advance(0.1f));
            Assert.That(events, Does.Contain("investigate_enter"));

            // Signal fires -> FSM transitions Investigate -> Combat (BT enters LeapAttack in mid-air!)
            agent.Signals.Publish(TargetSpottedSignal, 1);
            agent.Step(t = t.Advance(0.1f));
            Assert.That(events, Does.Contain("leap_takeoff"));

            // HP drops below 25% -> FSM triggers SoftStop transition Combat -> Retreat.
            // Because LeapAttack is mid-air (2 ticks left), FSM MUST wait for Stopping -> landing!
            hp.Set(0.15f);
            agent.Step(t = t.Advance(0.1f));
            Assert.That(events, Does.Not.Contain("retreat_enter"), "SoftStop must wait for mid-air commit to land.");
            agent.Step(t = t.Advance(0.1f));
            Assert.That(events, Does.Not.Contain("retreat_enter"));
            agent.Step(t = t.Advance(0.1f));
            Assert.That(events, Does.Contain("leap_landed_cleanly"));
            Assert.That(events, Does.Contain("retreat_enter"));

            // Now test ForceAbort piercing straight through Utility -> FSM -> BT -> LeapAttack on a single tick!
            agent.Signals.Publish(StunnedSignal, 99);
            agent.Step(t = t.Advance(0.1f));
            Assert.That(events, Does.Contain("stunned_enter"));

            // Verify trace captured events from both Utility and FSM paradigms
            Assert.That(trace.Records.Any(r => r.Payload is UtilityEvaluationTracePayload), Is.True);
            Assert.That(trace.Records.Any(r => r.Payload is FsmTransitionTracePayload), Is.True);
        }

        [Test]
        public void BehaviorTree_CanHostNestedStateMachineAndNestedUtilityWithNestedBT()
        {
            var events = new List<string>();
            var ammoFact = new FactKey<float>("weapon.ammo_ratio");
            var energyFact = new FactKey<float>("agent.energy");

            // Node A inside BT: a complete StateMachine (Aim -> Fire -> Reload)
            var combatMiniFsm = Fsm.Machine("combat_fsm_inside_bt", initialState: "aim")
                .State("aim", AliveCompose.Action("aim_step", () => events.Add("fsm:aim")))
                .State("fire", AliveCompose.Action("fire_step", () => events.Add("fsm:fire")), isTerminal: true)
                .Transition("aim", "fire", Fsm.OnCompleted(CompletionKind.Succeeded))
                .Build();

            // Node B inside BT: a Utility Selector whose option itself contains a nested BehaviorTree!
            var nestedIdleBt = Bt.Sequence("idle_bt_inside_utility",
                AliveCompose.Action("sit", () => events.Add("bt_in_utility:sit")),
                AliveCompose.Action("rest", _ =>
                {
                    events.Add("bt_in_utility:rest_tick");
                    return ActivityStatus.Running;
                }, _ => ActivityStatus.Running));

            var downtimeUtility = UtilityAI.Selector("downtime_utility_inside_bt")
                .Option("rest_opt", nestedIdleBt, UtilityAI.FactFloat(energyFact, ResponseCurves.InverseLinear()))
                .Option("wander_opt", AliveCompose.Action("wander", _ =>
                {
                    events.Add("utility:wander");
                    return ActivityStatus.Running;
                }, _ => ActivityStatus.Running), UtilityAI.Constant(0.4f))
                .Build();

            // Root: Behavior Tree whose branches are FSM and Utility(BT)!
            var rootBt = Bt.Selector("root_bt",
                Bt.Guard("has_target_branch", HasTarget, has => has, combatMiniFsm, BtAbortMode.ForceAbort),
                downtimeUtility);

            using var agent = AgentRuntime.Create(new AgentBuildOptions(rootBt));
            var hasTarget = agent.Knowledge.BindWrite(HasTarget);
            var energy = agent.Knowledge.BindWrite(energyFact);

            hasTarget.Set(false);
            energy.Set(0.1f); // low energy -> inverse linear = 0.9 -> Utility picks rest_opt -> nested BT!

            var t = new SimulationTime(0.0, 0.1f, 0);
            agent.Step(t);
            Assert.That(events, Is.EqualTo(new[] { "bt_in_utility:sit", "bt_in_utility:rest_tick" }));

            // Target suddenly appears -> Root BT Observer Abort preempts Utility(BT) and runs nested FSM!
            hasTarget.Set(true);
            var res = agent.Step(t = t.Advance(0.1f));
            Assert.That(events, Does.Contain("fsm:aim"));
            Assert.That(events, Does.Contain("fsm:fire"));
            Assert.That(res.Outcome.IsSucceeded, Is.True);
        }

        private sealed class MidAirLeapDefinition : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly int _airTicks;
            private readonly List<string> _events;

            public MidAirLeapDefinition(NodeId id, int airTicks, List<string> events)
                => (Id, _airTicks, _events) = (id, airTicks, events);

            public IActivityInstance Bind(IBindContext context)
                => new Instance(context.CurrentPath, _airTicks, _events);

            private sealed class Instance : ActivityInstanceBase
            {
                private readonly int _initialAirTicks;
                private readonly List<string> _events;
                private int _airRemaining;
                private OutcomeTag _stopReason;

                public Instance(NodePath path, int airTicks, List<string> events) : base(path)
                    => (_initialAirTicks, _events) = (airTicks, events);

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    _airRemaining = _initialAirTicks;
                    _events.Add("leap_takeoff");
                    return ActivityStatus.Running;
                }

                protected override ActivityStatus OnTick(in TickContext tick)
                {
                    if (Phase == ActivityPhase.Stopping)
                    {
                        _airRemaining--;
                        if (_airRemaining <= 0)
                        {
                            _events.Add("leap_landed_cleanly");
                            return ActivityStatus.Stopped(_stopReason);
                        }

                        return ActivityStatus.Stopping;
                    }

                    return ActivityStatus.Running;
                }

                protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
                {
                    _stopReason = reason;
                    return _airRemaining > 0 ? ActivityStatus.Stopping : ActivityStatus.Stopped(reason);
                }

                protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
                    => _events.Add("leap_aborted_midair");
            }
        }
    }
}
