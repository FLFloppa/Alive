#nullable enable
using System;
using System.Collections.Generic;
using Alive.BehaviorTree;
using Alive.Composition;
using Alive.Core;
using Alive.Unity.Navigation;
using UnityEngine;

namespace Alive.Unity.Authoring
{
    /// <summary>
    /// Polymorphic zero-string condition model compiled into Alive.Composition.IConditionDefinition.
    /// </summary>
    [Serializable]
    public abstract class ConditionNodeModel
    {
        public abstract IConditionDefinition Compile();

        /// <summary>
        /// Concise 1-line summary rendered on FSM transition pills, Guards, and GOAP sensors.
        /// Any built-in or user custom ConditionNodeModel can override this on equal footing.
        /// </summary>
        public virtual string GetSummary()
        {
            string n = GetType().Name;
            if (n.EndsWith("ConditionModel", StringComparison.Ordinal)) n = n.Substring(0, n.Length - "ConditionModel".Length);
            return n;
        }
    }

    [Serializable]
    public sealed class AlwaysTrueConditionModel : ConditionNodeModel
    {
        public override IConditionDefinition Compile() => Conditions.Always();
        public override string GetSummary() => "Always";
    }

    [Serializable]
    public sealed class BoolFactConditionModel : ConditionNodeModel
    {
        public BoolFactRef fact = new BoolFactRef();
        public bool expectedValue = true;

        public override IConditionDefinition Compile()
        {
            bool target = expectedValue;
            return Conditions.Fact(fact.ToFactKey(), v => v == target);
        }

        public override string GetSummary() => expectedValue ? $"{fact.ShortLabel} = true" : $"!{fact.ShortLabel}";
    }

    [Serializable]
    public sealed class CompareFloatConditionModel : ConditionNodeModel
    {
        public FloatFactRef fact = new FloatFactRef();
        public AliveComparisonOp comparison = AliveComparisonOp.GreaterOrEqual;
        public float threshold = 0.5f;

        public override IConditionDefinition Compile()
        {
            var op = comparison;
            float t = threshold;
            return Conditions.Fact(fact.ToFactKey(), v => AliveKeyRefExtensions.EvaluateFloat(v, op, t));
        }

        public override string GetSummary() => $"{fact.ShortLabel} {AliveKeyRefExtensions.FormatOp(comparison)} {threshold:0.##}";
    }

    [Serializable]
    public sealed class CompareIntConditionModel : ConditionNodeModel
    {
        public IntFactRef fact = new IntFactRef();
        public AliveComparisonOp comparison = AliveComparisonOp.GreaterOrEqual;
        public int threshold = 1;

        public override IConditionDefinition Compile()
        {
            var op = comparison;
            int t = threshold;
            return Conditions.Fact(fact.ToFactKey(), v => AliveKeyRefExtensions.EvaluateFloat(v, op, t));
        }

        public override string GetSummary() => $"{fact.ShortLabel} {AliveKeyRefExtensions.FormatOp(comparison)} {threshold}";
    }

    [Serializable]
    public sealed class HasVector3FactConditionModel : ConditionNodeModel
    {
        public Vector3FactRef fact = new Vector3FactRef();
        public override IConditionDefinition Compile() => Conditions.FactPresent(fact.ToFactKey());
        public override string GetSummary() => $"Has({fact.ShortLabel})";
    }

    [Serializable]
    public sealed class DistanceToFactConditionModel : ConditionNodeModel
    {
        public Vector3FactRef targetPositionFact = new Vector3FactRef();
        public AliveComparisonOp comparison = AliveComparisonOp.LessOrEqual;
        public float distanceMeters = 5.0f;

        public override string GetSummary() => $"Dist({targetPositionFact.ShortLabel}) {AliveKeyRefExtensions.FormatOp(comparison)} {distanceMeters:0.#}m";

        public override IConditionDefinition Compile()
            => new DistanceConditionDef(targetPositionFact.ToFactKey(), comparison, distanceMeters);

        private sealed class DistanceConditionDef : IConditionDefinition
        {
            private readonly FactKey<Vector3> _key;
            private readonly AliveComparisonOp _op;
            private readonly float _dist;

            public DistanceConditionDef(FactKey<Vector3> key, AliveComparisonOp op, float dist)
                => (_key, _op, _dist) = (key, op, dist);

            public IConditionInstance Bind(IBindContext context)
                => new Inst(context.Capabilities.Require<IUnityTransformCapability>(), context.Knowledge.BindRead(_key), _op, _dist);

            private sealed class Inst : IConditionInstance
            {
                private readonly IUnityTransformCapability _body;
                private readonly FactReader<Vector3> _target;
                private readonly AliveComparisonOp _op;
                private readonly float _dist;

                public Inst(IUnityTransformCapability body, FactReader<Vector3> target, AliveComparisonOp op, float dist)
                    => (_body, _target, _op, _dist) = (body, target, op, dist);

                public bool Evaluate(in TickContext tick)
                {
                    if (!_target.TryGet(out var pos)) return false;
                    float d = Vector3.Distance(_body.Position, pos);
                    return AliveKeyRefExtensions.EvaluateFloat(d, _op, _dist);
                }

                public void Dispose() { }
            }
        }
    }

    [Serializable]
    public sealed class NotConditionModel : ConditionNodeModel
    {
        [SerializeReference] public ConditionNodeModel? inner = null;
        public override IConditionDefinition Compile()
            => inner != null ? Conditions.Not(inner.Compile()) : Conditions.Always();
        public override string GetSummary() => inner != null ? $"!({inner.GetSummary()})" : "!<None>";
    }

    [Serializable]
    public sealed class AllConditionsModel : ConditionNodeModel
    {
        [SerializeReference] public List<ConditionNodeModel> conditions = new List<ConditionNodeModel>();

        public override IConditionDefinition Compile()
        {
            var list = new List<IConditionDefinition>(conditions.Count);
            for (int i = 0; i < conditions.Count; i++)
            {
                if (conditions[i] != null) list.Add(conditions[i].Compile());
            }

            return Conditions.All(list.ToArray());
        }

        public override string GetSummary() => $"All({conditions.Count})";
    }

    [Serializable]
    public sealed class AnyConditionModel : ConditionNodeModel
    {
        [SerializeReference] public List<ConditionNodeModel> conditions = new List<ConditionNodeModel>();

        public override IConditionDefinition Compile()
        {
            var list = new List<IConditionDefinition>(conditions.Count);
            for (int i = 0; i < conditions.Count; i++)
            {
                if (conditions[i] != null) list.Add(conditions[i].Compile());
            }

            return Conditions.Any(list.ToArray());
        }

        public override string GetSummary() => $"Any({conditions.Count})";
    }

    // --- Additional Composition & Reactive Decorator NodeModels ---

    [Serializable]
    public sealed class LayeredStackEntryModel
    {
        public string layerName = "Layer";
        public bool isDefaultFallback = false;
        [SerializeReference] public ConditionNodeModel? condition = new BoolFactConditionModel();
        public LayerInterruptMode interruptMode = LayerInterruptMode.SoftStop;
        [SerializeReference] public ActivityNodeModel? activity = null;
    }

    [Serializable]
    [AliveNode("Composition/Layered Stack", Badge = "STACK", AccentHex = "#E67E52", Tooltip = "Runs priority layers so higher-priority reflexes can preempt the main behavior.")]
    public sealed class LayeredStackNodeModel : ActivityNodeModel
    {
        [SerializeField] private List<LayeredStackEntryModel> layers = new List<LayeredStackEntryModel>();
        public List<LayeredStackEntryModel> Layers => layers;

        public override IActivityDefinition Compile()
        {
            var compiled = new List<LayerDefinition>(layers.Count);
            for (int i = 0; i < layers.Count; i++)
            {
                var l = layers[i];
                if (l.activity == null) continue;
                var cond = l.isDefaultFallback || l.condition == null
                    ? Conditions.Always()
                    : l.condition.Compile();
                compiled.Add(AliveCompose.Layer(cond, l.activity.Compile(), l.interruptMode));
            }

            return AliveCompose.LayeredStack(NodeId, compiled.ToArray());
        }
    }

    [Serializable]
    [AliveNode("Composition/Condition Guard", Badge = "GUARD", AccentHex = "#D9A84E", Tooltip = "Runs its child only while the condition holds, stopping it when the condition becomes false.")]
    public sealed class GuardNodeModel : ActivityNodeModel
    {
        [SerializeReference] public ConditionNodeModel? condition = new BoolFactConditionModel();
        public LayerInterruptMode interruptMode = LayerInterruptMode.SoftStop;
        [SerializeReference] private ActivityNodeModel? child = null;

        public ActivityNodeModel? Child { get => child; set => child = value; }

        public override IActivityDefinition Compile()
        {
            if (child == null) throw new InvalidOperationException($"GuardNodeModel '{NodeId}' has no child.");
            var cond = condition != null ? condition.Compile() : Conditions.Always();
            return AliveCompose.Guard(NodeId, cond, child.Compile(), interruptMode);
        }
    }

    [Serializable]
    [AliveNode("Timing/Cooldown", Badge = "CD", AccentHex = "#C2A84B", Tooltip = "Prevents its child activity from re-entering until cooldown seconds have elapsed.")]
    public sealed class CooldownNodeModel : ActivityNodeModel
    {
        [SerializeField] private double cooldownSeconds = 3.0;
        [SerializeReference] private ActivityNodeModel? child = null;

        public double CooldownSeconds => cooldownSeconds;
        public ActivityNodeModel? Child { get => child; set => child = value; }

        public override IActivityDefinition Compile()
        {
            if (child == null) throw new InvalidOperationException($"CooldownNodeModel '{NodeId}' has no child.");
            return AliveCompose.Cooldown(NodeId, cooldownSeconds, child.Compile());
        }
    }

    [Serializable]
    [AliveNode("Timing/Timeout", Badge = "TIME", AccentHex = "#C97D4F", Tooltip = "Stops or aborts its child if it takes longer than timeoutSeconds.")]
    public sealed class TimeoutNodeModel : ActivityNodeModel
    {
        [SerializeField] private double timeoutSeconds = 5.0;
        [SerializeField] private LayerInterruptMode interruptMode = LayerInterruptMode.SoftStop;
        [SerializeReference] private ActivityNodeModel? child = null;

        public double TimeoutSeconds => timeoutSeconds;
        public ActivityNodeModel? Child { get => child; set => child = value; }

        public override IActivityDefinition Compile()
        {
            if (child == null) throw new InvalidOperationException($"TimeoutNodeModel '{NodeId}' has no child.");
            return AliveCompose.Timeout(NodeId, timeoutSeconds, child.Compile(), interruptMode);
        }
    }

    [Serializable]
    [AliveNode("Composition/Repeat Count", Badge = "REP", AccentHex = "#8C7AF2", Tooltip = "Repeats its child activity a fixed number of times.")]
    public sealed class RepeatCountNodeModel : ActivityNodeModel
    {
        [SerializeField] private int count = 3;
        [SerializeField] private bool stopOnChildFailure = true;
        [SerializeReference] private ActivityNodeModel? child = null;

        public int Count => count;
        public ActivityNodeModel? Child { get => child; set => child = value; }

        public override IActivityDefinition Compile()
        {
            if (child == null) throw new InvalidOperationException($"RepeatCountNodeModel '{NodeId}' has no child.");
            return AliveCompose.Repeat(NodeId, Mathf.Max(1, count), child.Compile(), stopOnChildFailure);
        }
    }

    [Serializable]
    [AliveNode("Paradigms/Behavior Tree/BT Conditional Guard", Badge = "BT-IF", AccentHex = "#4CC46A", Tooltip = "Runs its child when the condition holds, with optional observer aborts for sibling branches.")]
    public sealed class BtGuardNodeModel : ActivityNodeModel
    {
        [SerializeReference] public ConditionNodeModel? condition = new BoolFactConditionModel();
        public BtAbortMode abortMode = BtAbortMode.SoftStop;
        [SerializeReference] private ActivityNodeModel? child = null;

        public ActivityNodeModel? Child { get => child; set => child = value; }

        public override string GetEditorSummary() => condition != null ? $"⚑ {condition.GetSummary()}" : "⚑ Always";

        public override IActivityDefinition Compile()
        {
            if (child == null) throw new InvalidOperationException($"BtGuardNodeModel '{NodeId}' has no child.");
            var cond = condition != null ? condition.Compile() : Conditions.Always();
            return new BtConditionGuardDefinition(NodeId, cond, child.Compile(), abortMode);
        }

        private sealed class BtConditionGuardDefinition : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly IConditionDefinition _condition;
            private readonly IActivityDefinition _child;
            private readonly BtAbortMode _abortMode;

            public BtConditionGuardDefinition(NodeId id, IConditionDefinition condition, IActivityDefinition child, BtAbortMode abortMode)
                => (Id, _condition, _child, _abortMode) = (id, condition, child, abortMode);

            public IActivityInstance Bind(IBindContext context)
                => new Inst(context.CurrentPath, _condition.Bind(context), context.BindChild(_child), _abortMode);

            private sealed class Inst : ActivityInstanceBase, IBtConditionalBranch, IActivityHierarchy
            {
                private readonly IConditionInstance _condition;
                private readonly IActivityInstance _child;
                public BtAbortMode AbortMode { get; }
                public int ChildCount => 1;
                public IActivityInstance GetChild(int index) => _child;

                public Inst(NodePath path, IConditionInstance condition, IActivityInstance child, BtAbortMode abortMode) : base(path)
                {
                    _condition = condition;
                    _child = child;
                    AbortMode = abortMode;
                }

                public bool CanEnterOrContinue(in TickContext tick) => _condition.Evaluate(in tick);

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    if (!_condition.Evaluate(in tick)) return ActivityStatus.Failed();
                    return _child.Enter(in tick);
                }

                protected override ActivityStatus OnTick(in TickContext tick)
                {
                    if (!_condition.Evaluate(in tick))
                    {
                        if (AbortMode == BtAbortMode.ForceAbort)
                        {
                            _child.ForceAbort(in tick, OutcomeTag.None);
                            return ActivityStatus.Failed();
                        }

                        var stopStatus = _child.RequestStop(in tick, OutcomeTag.None);
                        return stopStatus.IsCompleted ? ActivityStatus.Failed() : stopStatus;
                    }

                    return _child.Tick(in tick);
                }

                protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
                    => _child.Phase is ActivityPhase.Running or ActivityPhase.Stopping
                        ? _child.RequestStop(in tick, reason)
                        : ActivityStatus.Stopped(reason);

                protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
                {
                    if (_child.Phase is ActivityPhase.Running or ActivityPhase.Stopping)
                    {
                        _child.ForceAbort(in tick, reason);
                    }
                }

                protected override void OnDispose()
                {
                    _child.Dispose();
                    _condition.Dispose();
                }
            }
        }
    }
}
