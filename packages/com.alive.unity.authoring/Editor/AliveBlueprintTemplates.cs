#nullable enable
using System.Collections.Generic;
using Alive.Editor.Graph;
using Alive.FSM;
using Alive.Unity;

namespace Alive.Unity.Authoring.Editor
{
    /// <summary>
    /// Built-in Blueprint Starter Templates auto-discovered by Alive Graph Studio via IAliveBlueprintTemplate.
    /// Any game project can add its own studio-specific templates implementing the exact same interface!
    /// </summary>
    public sealed class SimplePatrolBlueprintTemplate : IAliveBlueprintTemplate
    {
        public string DisplayName => "Simple Patrol Agent";
        public string Badge => "PATROL";
        public string Description => "Ready-to-play looping patrol around spawn position.";

        public ActivityNodeModel CreateRoot() => new PatrolAroundHomeNodeModel
        {
            RawNodeId = "patrol_home",
            patrolRadius = 8f,
            speed = 3.5f,
            waitAtPointSeconds = 1.2f
        };
    }

    public sealed class GuardFsmBlueprintTemplate : IAliveBlueprintTemplate
    {
        public string DisplayName => "Patrol / Alert Guard (HFSM + Vision)";
        public string Badge => "FSM";
        public string Description => "Parallel Vision sensor + 2-state HFSM (Patrol ⇄ Chase) ready to bind a HasTarget & TargetPos key.";

        public ActivityNodeModel CreateRoot()
        {
            var stPatrol = new FsmStateEntryModel
            {
                displayName = "Patrol",
                activity = new PatrolAroundHomeNodeModel { RawNodeId = "patrol_loop" }
            };
            var stChase = new FsmStateEntryModel
            {
                displayName = "Chase",
                activity = new MoveToFactNodeModel { RawNodeId = "chase_target", speed = 5.0f, completeOnArrival = false }
            };

            var fsm = new FsmNodeModel { RawNodeId = "guard_hfsm", InitialStateGuid = stPatrol.stateGuid };
            fsm.States.Add(stPatrol);
            fsm.States.Add(stChase);
            fsm.Transitions.Add(new FsmTransitionEntryModel
            {
                fromStateGuid = stPatrol.stateGuid,
                toStateGuid = stChase.stateGuid,
                trigger = new BoolFactTriggerModel { expectedValue = true },
                interruptMode = FsmInterruptMode.SoftStop
            });
            fsm.Transitions.Add(new FsmTransitionEntryModel
            {
                fromStateGuid = stChase.stateGuid,
                toStateGuid = stPatrol.stateGuid,
                trigger = new BoolFactTriggerModel { expectedValue = false },
                interruptMode = FsmInterruptMode.SoftStop
            });

            var root = new ParallelNodeModel { RawNodeId = "guard_root" };
            root.Children.Add(new VisionSensorNodeModel { RawNodeId = "vision_sensor", memoryRetentionSeconds = 3.0f });
            root.Children.Add(fsm);
            return root;
        }
    }

    public sealed class UtilityVillagerBlueprintTemplate : IAliveBlueprintTemplate
    {
        public string DisplayName => "Utility AI Agent (Needs + Wander)";
        public string Badge => "UTIL";
        public string Description => "Utility Selector balancing Wander and Rest with open AnimationCurve considerations.";

        public ActivityNodeModel CreateRoot()
        {
            var util = new UtilitySelectorNodeModel { RawNodeId = "villager_utility" };
            util.Options.Add(new UtilityOptionEntryModel
            {
                optionId = "Wander",
                considerations = new List<UtilityConsiderationModel> { new ConstantConsiderationModel { score = 0.35f } },
                inertiaBonus = 0.08f,
                activity = new PatrolAroundHomeNodeModel { RawNodeId = "wander" }
            });
            util.Options.Add(new UtilityOptionEntryModel
            {
                optionId = "Rest",
                considerations = new List<UtilityConsiderationModel> { new FloatFactCurveConsiderationModel() },
                inertiaBonus = 0.15f,
                activity = new DelayNodeModel { RawNodeId = "rest_idle" }
            });
            return util;
        }
    }
}
