#nullable enable
using System;
using System.Collections.Generic;
using Alive.BehaviorTree;
using Alive.Composition;
using Alive.Coordination;
using Alive.Core;
using Alive.FSM;
using Alive.GOAP;
using Alive.SmartObjects;
using Alive.Utility;
using UnityEngine;

namespace Alive.Unity.Authoring
{
    public enum AliveComparisonOp : byte
    {
        LessThan = 0,
        LessOrEqual = 1,
        GreaterThan = 2,
        GreaterOrEqual = 3,
        Equal = 4,
        NotEqual = 5
    }

    public static class AliveKeyRefExtensions
    {
        public static bool EvaluateFloat(float value, AliveComparisonOp op, float threshold) => op switch
        {
            AliveComparisonOp.LessThan => value < threshold,
            AliveComparisonOp.LessOrEqual => value <= threshold,
            AliveComparisonOp.GreaterThan => value > threshold,
            AliveComparisonOp.GreaterOrEqual => value >= threshold,
            AliveComparisonOp.Equal => Mathf.Approximately(value, threshold),
            AliveComparisonOp.NotEqual => !Mathf.Approximately(value, threshold),
            _ => false
        };

        public static string FormatOp(AliveComparisonOp op) => op switch
        {
            AliveComparisonOp.LessThan => "<",
            AliveComparisonOp.LessOrEqual => "≤",
            AliveComparisonOp.GreaterThan => ">",
            AliveComparisonOp.GreaterOrEqual => "≥",
            AliveComparisonOp.Equal => "==",
            AliveComparisonOp.NotEqual => "!=",
            _ => "?"
        };
    }

    /// <summary>
    /// Extensible polymorphic FSM transition trigger stored via [SerializeReference].
    /// Built-in fact/signal/completion/condition triggers and custom game triggers are discovered equally via TypeCache.
    /// </summary>
    [Serializable]
    public abstract class FsmTransitionTriggerModel
    {
        public abstract string DisplayName { get; }
        public abstract ITransitionTriggerDefinition? Compile();
        public virtual string FormatPillLabel() => DisplayName;
    }

    /// <summary>
    /// Reusable generic base so any built-in or custom game AliveSignalRef&lt;T&gt; becomes
    /// an FSM transition trigger in 2 lines of code.
    /// </summary>
    [Serializable]
    public abstract class SignalTriggerModel<TPayload, TRef> : FsmTransitionTriggerModel
        where TRef : AliveSignalRef<TPayload>, new()
    {
        public TRef signal = new TRef();

        public override ITransitionTriggerDefinition? Compile()
            => signal != null && signal.IsAssigned ? Fsm.OnSignal(signal.ToSignalKey()) : null;

        public override string FormatPillLabel()
            => signal != null && signal.IsAssigned ? $"⚡ {signal.ShortLabel}" : "⚡ <Pick Signal>";
    }

    [Serializable]
    public sealed class BoolFactTriggerModel : FsmTransitionTriggerModel
    {
        public BoolFactRef fact = new BoolFactRef();
        public bool expectedValue = true;

        public override string DisplayName => "Bool Fact";

        public override ITransitionTriggerDefinition? Compile()
        {
            if (fact == null || !fact.IsAssigned) return null;
            bool target = expectedValue;
            return target
                ? Fsm.WhenFactTrue(fact.ToFactKey())
                : Fsm.WhenFact(fact.ToFactKey(), static v => !v);
        }

        public override string FormatPillLabel()
        {
            string k = fact != null && fact.IsAssigned ? fact.ShortLabel : "<Pick Key>";
            return expectedValue ? $"{k} = true" : $"!{k}";
        }
    }

    [Serializable]
    public sealed class FloatFactTriggerModel : FsmTransitionTriggerModel
    {
        public FloatFactRef fact = new FloatFactRef();
        public AliveComparisonOp comparison = AliveComparisonOp.LessThan;
        public float threshold = 0.3f;

        public override string DisplayName => "Float Fact Compare";

        public override ITransitionTriggerDefinition? Compile()
        {
            if (fact == null || !fact.IsAssigned) return null;
            var op = comparison;
            float t = threshold;
            return Fsm.WhenFact(fact.ToFactKey(), v => AliveKeyRefExtensions.EvaluateFloat(v, op, t));
        }

        public override string FormatPillLabel()
        {
            string k = fact != null && fact.IsAssigned ? fact.ShortLabel : "<Pick Key>";
            return $"{k} {AliveKeyRefExtensions.FormatOp(comparison)} {threshold:0.##}";
        }
    }

    [Serializable]
    public sealed class IntSignalTriggerModel : SignalTriggerModel<int, IntSignalRef>
    {
        public override string DisplayName => "Int Signal";
    }

    [Serializable]
    public sealed class Vector3SignalTriggerModel : SignalTriggerModel<Vector3, Vector3SignalRef>
    {
        public override string DisplayName => "Vector3 Signal";
    }

    [Serializable]
    public sealed class StringSignalTriggerModel : SignalTriggerModel<string, StringSignalRef>
    {
        public override string DisplayName => "String Signal";
    }

    /// <summary>
    /// Open universal FSM signal trigger: reacts to ANY built-in or custom AliveSignalRef&lt;T&gt;
    /// with zero extra trigger wrapper classes needed for custom game signals.
    /// </summary>
    [Serializable]
    public sealed class AnySignalTriggerModel : FsmTransitionTriggerModel
    {
        [SerializeReference] public AliveSignalRefBase? signal = new IntSignalRef();

        public override string DisplayName => "Any Signal (Open)";

        public override ITransitionTriggerDefinition? Compile()
            => signal != null && signal.IsAssigned ? new OpenSignalTriggerDef(signal, FormatPillLabel()) : null;

        public override string FormatPillLabel()
            => signal != null && signal.IsAssigned ? $"⚡ {signal.ShortLabel}" : "⚡ <Pick Signal>";

        private sealed class OpenSignalTriggerDef : ITransitionTriggerDefinition
        {
            private readonly AliveSignalRefBase _signal;
            public string Description { get; }

            public OpenSignalTriggerDef(AliveSignalRefBase signal, string description)
                => (_signal, Description) = (signal, description);

            public ITransitionTriggerInstance Bind(IBindContext context) => new Instance(context.Signals, _signal);

            private sealed class Instance : ITransitionTriggerInstance
            {
                private readonly IDisposable? _sub;
                private bool _fired;

                public Instance(ISignalBus bus, AliveSignalRefBase signal)
                {
                    _sub = signal.BindSubscribe(bus, () => _fired = true);
                }

                public bool IsTriggered(in TickContext tick, bool stateCompleted, ActivityOutcome stateOutcome)
                {
                    if (!_fired) return false;
                    _fired = false;
                    return true;
                }

                public void OnStateEntered() => _fired = false;
                public void Dispose() => _sub?.Dispose();
            }
        }
    }

    [Serializable]
    public sealed class OnStateCompletedTriggerModel : FsmTransitionTriggerModel
    {
        public CompletionKind completionKind = CompletionKind.Succeeded;

        public override string DisplayName => "On State Completed";
        public override ITransitionTriggerDefinition Compile() => Fsm.OnCompleted(completionKind);
        public override string FormatPillLabel() => $"✓ On {completionKind}";
    }

    [Serializable]
    public sealed class ConditionTriggerModel : FsmTransitionTriggerModel
    {
        [SerializeReference] public ConditionNodeModel? condition = new DistanceToFactConditionModel();

        public override string DisplayName => "Condition (Any)";

        public override ITransitionTriggerDefinition? Compile()
            => condition != null ? new ConditionTransitionTrigger(condition.Compile(), FormatPillLabel()) : null;

        public override string FormatPillLabel()
            => condition != null ? $"If {condition.GetSummary()}" : "If <Condition>";

        private sealed class ConditionTransitionTrigger : ITransitionTriggerDefinition
        {
            private readonly IConditionDefinition _condition;
            public string Description { get; }

            public ConditionTransitionTrigger(IConditionDefinition condition, string description)
            {
                _condition = condition;
                Description = description;
            }

            public ITransitionTriggerInstance Bind(IBindContext context) => new Instance(_condition.Bind(context));

            private sealed class Instance : ITransitionTriggerInstance
            {
                private readonly IConditionInstance _inst;
                public Instance(IConditionInstance inst) => _inst = inst;
                public bool IsTriggered(in TickContext tick, bool stateCompleted, ActivityOutcome stateOutcome) => _inst.Evaluate(in tick);
                public void OnStateEntered() { }
                public void Dispose() => _inst.Dispose();
            }
        }
    }

    [Serializable]
    public sealed class BtSelectorNodeModel : ActivityNodeModel
    {
        [SerializeField] private bool reactiveReevaluate = true;
        [SerializeReference] private List<ActivityNodeModel> children = new List<ActivityNodeModel>();

        public List<ActivityNodeModel> Children => children;

        public override IActivityDefinition Compile()
        {
            var compiled = new List<IActivityDefinition>(children.Count);
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] != null) compiled.Add(children[i].Compile());
            }

            return new BtSelectorDefinition(NodeId, reactiveReevaluate, compiled.ToArray());
        }
    }

    [Serializable]
    public sealed class BtSequenceNodeModel : ActivityNodeModel
    {
        [SerializeReference] private List<ActivityNodeModel> children = new List<ActivityNodeModel>();

        public List<ActivityNodeModel> Children => children;

        public override IActivityDefinition Compile()
        {
            var compiled = new List<IActivityDefinition>(children.Count);
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] != null) compiled.Add(children[i].Compile());
            }

            return new BtSequenceDefinition(NodeId, compiled.ToArray());
        }
    }

    [Serializable]
    public sealed class FsmStateEntryModel
    {
        public string stateGuid = string.Empty;
        public string displayName = "State";
        public bool isTerminal = false;
        [SerializeReference] public ActivityNodeModel? activity = null;

        public FsmStateEntryModel()
        {
            EnsureGuid();
        }

        public void EnsureGuid()
        {
            if (string.IsNullOrWhiteSpace(stateGuid))
            {
                stateGuid = Guid.NewGuid().ToString("N").Substring(0, 8);
            }
        }
    }

    [Serializable]
    public sealed class FsmTransitionEntryModel
    {
        /// <summary>Empty string represents an AnyState transition.</summary>
        public string fromStateGuid = string.Empty;
        public string toStateGuid = string.Empty;
        [SerializeReference] public FsmTransitionTriggerModel? trigger = new BoolFactTriggerModel();
        public FsmInterruptMode interruptMode = FsmInterruptMode.SoftStop;
    }

    [Serializable]
    public sealed class FsmNodeModel : ActivityNodeModel
    {
        [SerializeField] private string initialStateGuid = string.Empty;
        [SerializeField] private List<FsmStateEntryModel> states = new List<FsmStateEntryModel>();
        [SerializeField] private List<FsmTransitionEntryModel> transitions = new List<FsmTransitionEntryModel>();

        public string InitialStateGuid { get => initialStateGuid; set => initialStateGuid = value ?? string.Empty; }
        public List<FsmStateEntryModel> States => states;
        public List<FsmTransitionEntryModel> Transitions => transitions;

        public FsmStateEntryModel? FindStateByGuid(string? guid)
        {
            if (string.IsNullOrEmpty(guid)) return null;
            for (int i = 0; i < states.Count; i++)
            {
                if (string.Equals(states[i].stateGuid, guid, StringComparison.Ordinal))
                {
                    return states[i];
                }
            }

            return null;
        }

        public string GetStateDisplayName(string? guid)
        {
            if (string.IsNullOrEmpty(guid)) return "[Any State]";
            var found = FindStateByGuid(guid);
            return found != null ? found.displayName : $"<Missing:{guid}>";
        }

        public override IActivityDefinition Compile()
        {
            if (states.Count == 0)
            {
                throw new InvalidOperationException($"FsmNodeModel '{NodeId}' must define at least one state.");
            }

            for (int i = 0; i < states.Count; i++) states[i].EnsureGuid();

            var resolvedInitial = FindStateByGuid(initialStateGuid) ?? states[0];
            var stateIdByGuid = new Dictionary<string, StateId>(StringComparer.Ordinal);
            var usedNames = new HashSet<string>(StringComparer.Ordinal);

            for (int i = 0; i < states.Count; i++)
            {
                var st = states[i];
                string baseName = string.IsNullOrWhiteSpace(st.displayName) ? $"state_{i}" : st.displayName.Trim();
                string unique = usedNames.Add(baseName) ? baseName : $"{baseName}_{st.stateGuid}";
                stateIdByGuid[st.stateGuid] = new StateId(unique);
            }

            var builder = Fsm.Machine(NodeId, stateIdByGuid[resolvedInitial.stateGuid]);

            for (int i = 0; i < states.Count; i++)
            {
                var st = states[i];
                var id = stateIdByGuid[st.stateGuid];
                var act = st.activity != null
                    ? st.activity.CompileOrBypass()
                    : AliveCompose.Action($"{id.Value}_idle", _ => ActivityStatus.Running, _ => ActivityStatus.Running);
                builder.State(id, act, st.isTerminal);
            }

            for (int i = 0; i < transitions.Count; i++)
            {
                var tr = transitions[i];
                if (string.IsNullOrWhiteSpace(tr.toStateGuid) || !stateIdByGuid.TryGetValue(tr.toStateGuid, out var toId))
                {
                    continue;
                }

                var trigger = CompileTrigger(tr);
                if (trigger == null) continue;

                if (string.IsNullOrWhiteSpace(tr.fromStateGuid))
                {
                    builder.AnyStateTransition(toId, trigger, tr.interruptMode);
                }
                else if (stateIdByGuid.TryGetValue(tr.fromStateGuid, out var fromId))
                {
                    builder.Transition(fromId, toId, trigger, tr.interruptMode);
                }
            }

            return builder.Build();
        }

        private static ITransitionTriggerDefinition? CompileTrigger(FsmTransitionEntryModel tr)
            => tr.trigger?.Compile();
    }

    public sealed class UnityAnimationCurveResponse : IResponseCurve
    {
        private readonly AnimationCurve _curve;
        public UnityAnimationCurveResponse(AnimationCurve curve) => _curve = curve ?? AnimationCurve.Linear(0f, 0f, 1f, 1f);
        public float Evaluate(float normalizedInput) => Mathf.Clamp01(_curve.Evaluate(Mathf.Clamp01(normalizedInput)));
    }

    /// <summary>
    /// Extensible [SerializeReference] Utility AI consideration model.
    /// Built-in considerations (Constant, Float Fact Curve, Bool Fact, Distance, Condition) and custom game
    /// considerations are discovered equally via TypeCache and combined via CompensatedMultiplicativeAggregator.
    /// </summary>
    [Serializable]
    public abstract class UtilityConsiderationModel
    {
        public abstract IConsiderationDefinition? Compile();
    }

    [Serializable]
    public sealed class ConstantConsiderationModel : UtilityConsiderationModel
    {
        [Range(0f, 1f)] public float score = 0.5f;
        public override IConsiderationDefinition Compile() => UtilityAI.Constant(score);
    }

    [Serializable]
    public sealed class FloatFactCurveConsiderationModel : UtilityConsiderationModel
    {
        public FloatFactRef fact = new FloatFactRef();
        public float minInput = 0f;
        public float maxInput = 1f;
        public AnimationCurve responseCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f);
        public float missingValue = 0f;

        public override IConsiderationDefinition? Compile()
        {
            if (fact == null || !fact.IsAssigned) return null;
            float min = minInput;
            float range = Mathf.Max(0.0001f, maxInput - minInput);
            return UtilityAI.Fact(
                fact.ToFactKey(),
                v => Mathf.Clamp01((v - min) / range),
                new UnityAnimationCurveResponse(responseCurve),
                missingValue);
        }
    }

    [Serializable]
    public sealed class BoolFactConsiderationModel : UtilityConsiderationModel
    {
        public BoolFactRef fact = new BoolFactRef();
        [Range(0f, 1f)] public float trueScore = 1f;
        [Range(0f, 1f)] public float falseScore = 0f;

        public override IConsiderationDefinition? Compile()
        {
            if (fact == null || !fact.IsAssigned) return null;
            float ts = trueScore;
            float fs = falseScore;
            return UtilityAI.Fact(fact.ToFactKey(), v => v ? ts : fs);
        }
    }

    [Serializable]
    public sealed class DistanceConsiderationModel : UtilityConsiderationModel
    {
        public Vector3FactRef targetPositionFact = new Vector3FactRef();
        public float maxDistance = 15f;
        public AnimationCurve responseCurve = AnimationCurve.Linear(0f, 1f, 1f, 0f);

        public override IConsiderationDefinition? Compile()
        {
            if (targetPositionFact == null || !targetPositionFact.IsAssigned) return null;
            return new DistanceConsiderationDef(
                targetPositionFact.ToFactKey(),
                Mathf.Max(0.01f, maxDistance),
                new UnityAnimationCurveResponse(responseCurve));
        }

        private sealed class DistanceConsiderationDef : IConsiderationDefinition
        {
            public string Name { get; }
            private readonly FactKey<Vector3> _targetKey;
            private readonly float _maxDist;
            private readonly IResponseCurve _curve;

            public DistanceConsiderationDef(FactKey<Vector3> targetKey, float maxDist, IResponseCurve curve)
            {
                _targetKey = targetKey;
                _maxDist = maxDist;
                _curve = curve;
                Name = $"distance:{targetKey.Id}";
            }

            public IConsiderationInstance Bind(IBindContext context)
                => new Inst(Name, context.Capabilities.Require<Alive.Unity.Navigation.IUnityTransformCapability>(), context.Knowledge.BindRead(_targetKey), _maxDist, _curve);

            private sealed class Inst : IConsiderationInstance
            {
                public string Name { get; }
                private readonly Alive.Unity.Navigation.IUnityTransformCapability _body;
                private readonly FactReader<Vector3> _target;
                private readonly float _maxDist;
                private readonly IResponseCurve _curve;

                public Inst(string name, Alive.Unity.Navigation.IUnityTransformCapability body, FactReader<Vector3> target, float maxDist, IResponseCurve curve)
                    => (Name, _body, _target, _maxDist, _curve) = (name, body, target, maxDist, curve);

                public float Score(in TickContext tick)
                {
                    if (!_target.TryGet(out var pos)) return 0f;
                    float norm = Mathf.Clamp01(Vector3.Distance(_body.Position, pos) / _maxDist);
                    return _curve.Evaluate(norm);
                }

                public void Dispose() { }
            }
        }
    }

    [Serializable]
    public sealed class ConditionConsiderationModel : UtilityConsiderationModel
    {
        [SerializeReference] public ConditionNodeModel? condition = new BoolFactConditionModel();
        [Range(0f, 1f)] public float trueScore = 1f;
        [Range(0f, 1f)] public float falseScore = 0f;

        public override IConsiderationDefinition? Compile()
            => condition != null ? new CondDef(condition.Compile(), trueScore, falseScore, condition.GetSummary()) : null;

        private sealed class CondDef : IConsiderationDefinition
        {
            public string Name { get; }
            private readonly IConditionDefinition _cond;
            private readonly float _trueScore;
            private readonly float _falseScore;

            public CondDef(IConditionDefinition cond, float trueScore, float falseScore, string name)
                => (_cond, _trueScore, _falseScore, Name) = (cond, trueScore, falseScore, name);

            public IConsiderationInstance Bind(IBindContext context) => new Inst(Name, _cond.Bind(context), _trueScore, _falseScore);

            private sealed class Inst : IConsiderationInstance
            {
                public string Name { get; }
                private readonly IConditionInstance _cond;
                private readonly float _ts;
                private readonly float _fs;
                public Inst(string name, IConditionInstance cond, float ts, float fs) => (Name, _cond, _ts, _fs) = (name, cond, ts, fs);
                public float Score(in TickContext tick) => _cond.Evaluate(in tick) ? _ts : _fs;
                public void Dispose() => _cond.Dispose();
            }
        }
    }

    /// <summary>
    /// Open [SerializeReference] Utility AI winner selection policy (ArgMax, Weighted Top-K, Softmax, or custom game policy).
    /// </summary>
    [Serializable]
    public abstract class UtilitySelectionPolicyModel
    {
        public abstract IUtilitySelectionPolicy Compile();
    }

    [Serializable]
    public sealed class ArgMaxUtilitySelectionPolicyModel : UtilitySelectionPolicyModel
    {
        public override IUtilitySelectionPolicy Compile() => ArgMaxSelectionPolicy.Instance;
    }

    [Serializable]
    public sealed class WeightedRandomTopKUtilitySelectionPolicyModel : UtilitySelectionPolicyModel
    {
        [Range(1, 16)] public int topK = 3;
        public override IUtilitySelectionPolicy Compile() => new WeightedRandomTopKSelectionPolicy(topK);
    }

    [Serializable]
    public sealed class SoftmaxUtilitySelectionPolicyModel : UtilitySelectionPolicyModel
    {
        [Range(0.02f, 2f)] public float temperature = 0.25f;
        public override IUtilitySelectionPolicy Compile() => new SoftmaxSelectionPolicy(temperature);
    }

    /// <summary>
    /// Open [SerializeReference] cross-cutting Utility score modifier (personality traits, emotions, buffs)
    /// applied to options matching optionTags without duplicating curves across every option.
    /// </summary>
    [Serializable]
    public abstract class UtilityScoreModifierModel
    {
        public abstract IUtilityScoreModifierDefinition? Compile();
    }

    [Serializable]
    public sealed class TagMultiplierUtilityModifierModel : UtilityScoreModifierModel
    {
        public string optionTag = "aggressive";
        [Range(0f, 5f)] public float multiplier = 1.5f;

        public override IUtilityScoreModifierDefinition? Compile()
            => string.IsNullOrWhiteSpace(optionTag) ? null : new TagMultiplierUtilityModifier(optionTag.Trim(), multiplier);
    }

    [Serializable]
    public sealed class FactTagUtilityModifierModel : UtilityScoreModifierModel
    {
        public BoolFactRef conditionFact = new BoolFactRef();
        public string optionTag = "aggressive";
        [Range(0f, 5f)] public float multiplierWhenTrue = 1.5f;

        public override IUtilityScoreModifierDefinition? Compile()
            => conditionFact.IsAssigned && !string.IsNullOrWhiteSpace(optionTag)
                ? new FactTagUtilityModifier(conditionFact.ToFactKey(), optionTag.Trim(), multiplierWhenTrue)
                : null;
    }

    [Serializable]
    public sealed class UtilityOptionEntryModel
    {
        public string optionId = "Option";
        public List<string> optionTags = new List<string>();
        [SerializeReference] public List<UtilityConsiderationModel> considerations = new List<UtilityConsiderationModel>
        {
            new ConstantConsiderationModel { score = 0.5f }
        };
        public float weight = 1f;
        public float inertiaBonus = 0.1f;
        public double minCommitSeconds = 0.0;
        public double cooldownSeconds = 0.0;
        [SerializeReference] public ActivityNodeModel? activity = null;
    }

    [Serializable]
    public sealed class UtilitySelectorNodeModel : ActivityNodeModel
    {
        [SerializeField] private float minThreshold = 0.001f;
        [SerializeReference] private UtilitySelectionPolicyModel? selectionPolicy = new ArgMaxUtilitySelectionPolicyModel();
        [SerializeReference] private List<UtilityScoreModifierModel> scoreModifiers = new List<UtilityScoreModifierModel>();
        [SerializeField] private List<UtilityOptionEntryModel> options = new List<UtilityOptionEntryModel>();

        public List<UtilityOptionEntryModel> Options => options;
        public UtilitySelectionPolicyModel? SelectionPolicy { get => selectionPolicy; set => selectionPolicy = value; }
        public List<UtilityScoreModifierModel> ScoreModifiers => scoreModifiers;

        public override IActivityDefinition Compile()
        {
            var builder = UtilityAI.Selector(NodeId).WithMinThreshold(minThreshold);
            if (selectionPolicy != null)
            {
                builder.WithSelectionPolicy(selectionPolicy.Compile());
            }

            for (int m = 0; m < scoreModifiers.Count; m++)
            {
                var compiledMod = scoreModifiers[m]?.Compile();
                if (compiledMod != null) builder.WithScoreModifier(compiledMod);
            }

            for (int i = 0; i < options.Count; i++)
            {
                var opt = options[i];
                if (string.IsNullOrWhiteSpace(opt.optionId)) continue;
                var act = opt.activity != null
                    ? opt.activity.CompileOrBypass()
                    : AliveCompose.Action($"{opt.optionId}_idle", _ => ActivityStatus.Running, _ => ActivityStatus.Running);

                var compiled = new List<IConsiderationDefinition>(opt.considerations.Count);
                for (int c = 0; c < opt.considerations.Count; c++)
                {
                    var def = opt.considerations[c]?.Compile();
                    if (def != null) compiled.Add(def);
                }

                if (compiled.Count == 0)
                {
                    compiled.Add(UtilityAI.Constant(0f));
                }

                builder.Option(
                    opt.optionId,
                    act,
                    compiled,
                    opt.weight,
                    opt.inertiaBonus,
                    opt.minCommitSeconds,
                    opt.cooldownSeconds,
                    opt.optionTags.Count > 0 ? opt.optionTags : null);
            }

            return builder.Build();
        }
    }

    [Serializable]
    public sealed class AcquireTokenNodeModel : ActivityNodeModel
    {
        [SerializeField] private TokenRef token = new TokenRef();
        [SerializeField] private double maxHoldSeconds = 0.0;
        [SerializeField] private float priority = 0f;
        [SerializeField] private bool allowPreemption = false;
        [SerializeReference] private ActivityNodeModel? child = null;

        public TokenRef Token => token;
        public float Priority { get => priority; set => priority = value; }
        public bool AllowPreemption { get => allowPreemption; set => allowPreemption = value; }
        public ActivityNodeModel? Child { get => child; set => child = value; }

        public override IActivityDefinition Compile()
        {
            var inner = child != null
                ? child.CompileOrBypass()
                : AliveCompose.Action($"{NodeId}_token_noop", () => { });
            return new AcquireTokenScopeDefinition(
                NodeId,
                token.ToTokenKey(),
                inner,
                maxHoldSeconds > 0.0 ? maxHoldSeconds : (double?)null,
                priority,
                allowPreemption);
        }
    }

    [Serializable]
    [AliveNode("World & Coordination/Use Smart Object", Badge = "SMART", AccentHex = "#F29459", Tooltip = "Reserves a free SmartObject matching SmartTag, optionally walks to it via NavMesh, and mounts its Interaction Blueprint.")]
    public sealed class UseSmartObjectNodeModel : ActivityNodeModel
    {
        [SerializeField] private SmartTagRef smartTag = new SmartTagRef();
        [SerializeField] private bool autoApproachViaNavMesh = true;
        [SerializeField] private float approachSpeed = 4.0f;
        [SerializeField] private float arrivalDistance = 1.6f;
        [SerializeReference] private ActivityNodeModel? approachActivity = null;

        public SmartTagRef SmartTag => smartTag;
        public ActivityNodeModel? ApproachActivity { get => approachActivity; set => approachActivity = value; }

        public override IActivityDefinition Compile()
        {
            if (approachActivity != null)
            {
                return new UseSmartObjectByTagDefinition(NodeId, smartTag.ToSmartTag(), approachActivity.Compile());
            }

            if (autoApproachViaNavMesh)
            {
                var slotFact = new FactKey<ISmartObjectSlot>($"alive.auto_slot.{NodeId.Value}");
                return new UseSmartObjectByTagDefinition(
                    NodeId,
                    smartTag.ToSmartTag(),
                    approachActivity: new AutoApproachSmartSlotDef($"{NodeId}_approach", slotFact, approachSpeed, arrivalDistance),
                    reservedSlotFact: slotFact);
            }

            return new UseSmartObjectByTagDefinition(NodeId, smartTag.ToSmartTag());
        }

        private sealed class AutoApproachSmartSlotDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly FactKey<ISmartObjectSlot> _slotFact;
            private readonly float _speed;
            private readonly float _arrivalDist;

            public AutoApproachSmartSlotDef(NodeId id, FactKey<ISmartObjectSlot> slotFact, float speed, float arrivalDist)
                => (Id, _slotFact, _speed, _arrivalDist) = (id, slotFact, speed, arrivalDist);

            public IActivityInstance Bind(IBindContext ctx) => new Inst(
                ctx.CurrentPath,
                ctx.Capabilities.Require<Alive.Unity.Navigation.IUnityTransformCapability>(),
                ctx.Capabilities.Require<Alive.Intents.IIntentSubmissionBus>().BindChannel(Alive.Unity.Navigation.UnityNavigationChannels.Locomotion),
                ctx.Knowledge.BindRead(_slotFact),
                _speed,
                _arrivalDist);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly Alive.Unity.Navigation.IUnityTransformCapability _body;
                private readonly Alive.Intents.IntentChannelWriter<Alive.Unity.Navigation.UnityMoveIntent> _move;
                private readonly FactReader<ISmartObjectSlot> _slot;
                private readonly float _speed;
                private readonly float _arrivalDist;

                public Inst(NodePath p, Alive.Unity.Navigation.IUnityTransformCapability body,
                    Alive.Intents.IntentChannelWriter<Alive.Unity.Navigation.UnityMoveIntent> move,
                    FactReader<ISmartObjectSlot> slot, float speed, float arrivalDist) : base(p)
                    => (_body, _move, _slot, _speed, _arrivalDist) = (body, move, slot, speed, arrivalDist);

                protected override ActivityStatus OnEnter(in TickContext tick) => Step();
                protected override ActivityStatus OnTick(in TickContext tick) => Step();

                private ActivityStatus Step()
                {
                    if (!_slot.TryGet(out var s) || s == null || s.ExtraCapabilities == null ||
                        !s.ExtraCapabilities.TryResolve<Alive.Unity.Navigation.IUnityTransformCapability>(out var stationTransform))
                    {
                        return ActivityStatus.Succeeded();
                    }

                    Vector3 flat = stationTransform.Position - _body.Position;
                    flat.y = 0f;
                    if (flat.sqrMagnitude <= _arrivalDist * _arrivalDist)
                    {
                        _move.Submit(Alive.Unity.Navigation.UnityMoveIntent.Halt, priority: 35f, Path);
                        return ActivityStatus.Succeeded();
                    }

                    _move.Submit(new Alive.Unity.Navigation.UnityMoveIntent(stationTransform.Position, _speed, _arrivalDist * 0.6f), priority: 35f, Path);
                    return ActivityStatus.Running;
                }
            }
        }
    }
}
