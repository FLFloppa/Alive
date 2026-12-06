#nullable enable
using System;
using Alive.Composition;
using Alive.Core;
using Alive.SmartObjects;
using Alive.Unity.Navigation;
using UnityEngine;

namespace Alive.Unity.Authoring
{
    // ==================== EXTENSIBLE KNOWLEDGE ATOMS ====================

    /// <summary>
    /// Open universal Fact writer action node: writes ANY built-in or third-party [SerializeReference]
    /// AliveFactBinding into Local, Ancestor (Squad), or Root Knowledge Scope with zero GC on tick.
    /// </summary>
    [Serializable]
    [AliveNode("Knowledge/Set Any Fact (Open)", Badge = "FACT", AccentHex = "#63D496", Tooltip = "Writes any fact binding (built-in or custom) into the agent or shared squad scope.")]
    public sealed class ApplyFactBindingNodeModel : AliveActionNodeModel<ApplyFactBindingNodeModel.State>
    {
        [SerializeReference] public AliveFactBinding? binding = new BoolFactBinding();
        public ScopeLookup writeScope = ScopeLookup.LocalOnly;

        public override string GetEditorSummary()
            => binding != null ? binding.GetEditorSummary() : "<Pick Fact Binding>";

        public struct State
        {
            public IAliveFactWriterHandle? Handle;
        }

        protected override State OnBind(IBindContext ctx) => new State
        {
            Handle = binding?.BindWriter(ctx.Knowledge, writeScope)
        };

        protected override ActivityStatus OnTick(ref State state, NodePath path, in TickContext tick)
        {
            state.Handle?.Apply();
            return ActivityStatus.Succeeded();
        }
    }

    /// <summary>
    /// Open universal Fact clearer action node: clears ANY built-in or custom AliveFactRef&lt;T&gt; slot
    /// in Local, Ancestor (Squad), or Root Knowledge Scope with zero GC on tick.
    /// </summary>
    [Serializable]
    [AliveNode("Knowledge/Clear Any Fact", Badge = "CLR", AccentHex = "#9EA8B8", Tooltip = "Clears any fact slot in the agent or shared squad scope.")]
    public sealed class ClearFactNodeModel : AliveActionNodeModel<ClearFactNodeModel.State>
    {
        [SerializeReference] public AliveFactRefBase? targetFact = new BoolFactRef();
        public ScopeLookup scope = ScopeLookup.LocalOnly;

        public override string GetEditorSummary()
            => targetFact != null && targetFact.IsAssigned ? $"✕ {targetFact.ShortLabel}" : "✕ <Pick Fact>";

        public struct State
        {
            public IAliveFactClearHandle? Handle;
        }

        protected override State OnBind(IBindContext ctx) => new State
        {
            Handle = targetFact?.BindClear(ctx.Knowledge, scope)
        };

        protected override ActivityStatus OnTick(ref State state, NodePath path, in TickContext tick)
        {
            state.Handle?.Clear();
            return ActivityStatus.Succeeded();
        }
    }

    /// <summary>
    /// Atomic continuous or one-shot Float Fact remapper: evaluates a designer AnimationCurve over
    /// normalized [minInput..maxInput] from sourceFact into outputFact, with optional Condition gate and
    /// smooth decay when inactive (decouples threat, fear, suspicion, fatigue, and need curves from sensors!).
    /// </summary>
    [Serializable]
    [AliveNode("Knowledge/Remap Float Fact (Curve)", Badge = "CURVE", AccentHex = "#4CC9B0", Tooltip = "Maps a float fact through an AnimationCurve into an output float fact, with optional smooth decay.")]
    public sealed class EvaluateCurveFactNodeModel : AliveActionNodeModel<EvaluateCurveFactNodeModel.State>
    {
        public FloatFactRef sourceFact = new FloatFactRef();
        public FloatFactRef outputFact = new FloatFactRef();
        public float minInput = 0f;
        public float maxInput = 15f;
        public AnimationCurve curve = AnimationCurve.Linear(0f, 1f, 1f, 0f);
        [SerializeReference] public ConditionNodeModel? activeCondition = null;
        public float decayPerSecond = 0.25f;
        public float decayTarget = 0f;
        public bool clampOutput01 = true;
        public bool runContinuously = true;
        public ScopeLookup writeScope = ScopeLookup.LocalOnly;

        public override string GetEditorSummary()
            => $"{sourceFact.ShortLabel} ↝ {outputFact.ShortLabel}";

        public struct State
        {
            public FactReader<float> Source;
            public FactWriter<float> Output;
            public IConditionInstance? Condition;
            public float InvRange;
        }

        protected override State OnBind(IBindContext ctx)
        {
            float range = maxInput - minInput;
            return new State
            {
                Source = ctx.Knowledge.BindRead(sourceFact.ToFactKey()),
                Output = ctx.Knowledge.BindWrite(outputFact.ToFactKey(), writeScope),
                Condition = activeCondition != null ? activeCondition.Compile().Bind(ctx) : null,
                InvRange = Mathf.Abs(range) > 1e-5f ? 1f / range : 1f
            };
        }

        protected override ActivityStatus OnTick(ref State state, NodePath path, in TickContext tick)
        {
            bool condOk = state.Condition == null || state.Condition.Evaluate(in tick);
            if (condOk && state.Source.TryGet(out var input))
            {
                float norm = Mathf.Clamp01((input - minInput) * state.InvRange);
                float mapped = curve != null ? curve.Evaluate(norm) : norm;
                if (clampOutput01) mapped = Mathf.Clamp01(mapped);
                state.Output.Set(mapped);
            }
            else if (decayPerSecond > 0f)
            {
                float cur = state.Output.TryGet(out var prev) ? prev : decayTarget;
                float next = Mathf.MoveTowards(cur, decayTarget, decayPerSecond * tick.Time.DeltaSeconds);
                if (clampOutput01) next = Mathf.Clamp01(next);
                state.Output.Set(next);
            }

            return runContinuously ? ActivityStatus.Running : ActivityStatus.Succeeded();
        }

        protected override void OnDispose(ref State state)
        {
            state.Condition?.Dispose();
            state.Condition = null;
        }
    }

    // ==================== EXTENSIBLE SIGNAL ATOMS ====================

    /// <summary>
    /// Extensible polymorphic Signal Emitter model stored via [SerializeReference] on SendSignalNodeModel.
    /// Built-in emitters (Int, Vector3, String) and custom game event emitters are discovered equally via TypeCache.
    /// </summary>
    [Serializable]
    public abstract class AliveSignalEmitterModel
    {
        public abstract void Publish(ISignalBus bus);
        public virtual string GetSummary() => GetType().Name.Replace("SignalEmitterModel", string.Empty);
    }

    /// <summary>
    /// Generic base letting any custom game AliveSignalRef&lt;TPayload&gt; become a Graph Studio Signal Emitter in 2 lines.
    /// </summary>
    [Serializable]
    public abstract class AliveSignalEmitterModel<TPayload, TRef> : AliveSignalEmitterModel
        where TRef : AliveSignalRef<TPayload>, new()
    {
        public TRef signal = new TRef();
        public TPayload payload = default!;

        public override void Publish(ISignalBus bus)
        {
            if (bus != null && signal != null && signal.TryToSignalKey(out var sk))
            {
                bus.Publish(sk, in payload);
            }
        }

        public override string GetSummary()
        {
            string label = signal != null && signal.IsAssigned ? signal.ShortLabel : "…";
            string val = payload != null ? payload.ToString() : "null";
            return $"⚡ {label} ({val})";
        }
    }

    [Serializable]
    public sealed class IntSignalEmitterModel : AliveSignalEmitterModel<int, IntSignalRef>
    {
        public IntSignalEmitterModel() => payload = 1;
    }

    [Serializable]
    public sealed class Vector3SignalEmitterModel : AliveSignalEmitterModel<Vector3, Vector3SignalRef> { }

    [Serializable]
    public sealed class StringSignalEmitterModel : AliveSignalEmitterModel<string, StringSignalRef>
    {
        public StringSignalEmitterModel() => payload = string.Empty;
    }

    /// <summary>
    /// Open universal Signal Publisher action node: emits ANY built-in or custom game AliveSignalEmitterModel.
    /// </summary>
    [Serializable]
    [AliveNode("Signals/Send Any Signal (Open)", Badge = "SIG", AccentHex = "#C285FF", Tooltip = "Publishes a typed signal payload onto the agent's signal bus.")]
    public sealed class SendSignalNodeModel : AliveActionNodeModel<SendSignalNodeModel.State>
    {
        [SerializeReference] public AliveSignalEmitterModel? emitter = new IntSignalEmitterModel();

        public override string GetEditorSummary()
            => emitter != null ? emitter.GetSummary() : "⚡ <Pick Signal>";

        public struct State
        {
            public ISignalBus Bus;
        }

        protected override State OnBind(IBindContext ctx) => new State
        {
            Bus = ctx.Signals
        };

        protected override ActivityStatus OnTick(ref State state, NodePath path, in TickContext tick)
        {
            emitter?.Publish(state.Bus);
            return ActivityStatus.Succeeded();
        }
    }

    /// <summary>
    /// Open universal Signal Waiter action node: sleeps cleanly via WakeHint.UntilSignal until ANY built-in
    /// or custom game AliveSignalRef&lt;T&gt; fires — zero extra wrapper classes needed for custom signal types!
    /// </summary>
    [Serializable]
    [AliveNode("Signals/Wait For Any Signal (Open)", Badge = "WAIT", AccentHex = "#A574FF", Tooltip = "Waits until the selected typed signal arrives.")]
    public sealed class WaitForSignalNodeModel : ActivityNodeModel
    {
        [SerializeReference] public AliveSignalRefBase? signal = new IntSignalRef();

        public override string GetEditorSummary()
            => signal != null && signal.IsAssigned ? $"⏳ {signal.ShortLabel}" : "⏳ <Pick Signal>";

        public override IActivityDefinition Compile() => new Def(NodeId, signal);

        private sealed class Def : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly AliveSignalRefBase? _signal;

            public Def(NodeId id, AliveSignalRefBase? signal) => (Id, _signal) = (id, signal);

            public IActivityInstance Bind(IBindContext ctx) => new Inst(ctx.CurrentPath, ctx.Signals, _signal);

            private sealed class Inst : ActivityInstanceBase
            {
                private bool _received;

                public Inst(NodePath path, ISignalBus bus, AliveSignalRefBase? signal) : base(path)
                {
                    var sub = signal?.BindSubscribe(bus, () => _received = true);
                    if (sub != null) AddBindSubscription(sub);
                }

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    _received = false;
                    tick.RequestWake(WakeHint.UntilSignal);
                    return ActivityStatus.Running;
                }

                protected override ActivityStatus OnTick(in TickContext tick)
                {
                    if (_received) return ActivityStatus.Succeeded();
                    tick.RequestWake(WakeHint.UntilSignal);
                    return ActivityStatus.Running;
                }
            }
        }
    }

    // ==================== COMPOSABLE SMART OBJECT RESERVATION SCOPE ====================

    /// <summary>
    /// Atomic composable Smart Object scope: reserves a free SmartObject matching SmartTag, publishes its
    /// anchor position into an optional Vector3FactRef (so ANY approach activity can navigate to it),
    /// runs childActivity while holding the ReservationLease, optionally mounts the slot's InteractionActivity
    /// afterwards, and guarantees deterministic lease release on Exit, ForceAbort, or Dispose.
    /// </summary>
    [Serializable]
    [AliveNode("World & Coordination/Reserve Smart Object Scope", Badge = "RSRV", AccentHex = "#F5A056", Tooltip = "Reserves a free Smart Object, runs your child behavior while holding the lease, and optionally mounts its interaction Blueprint.")]
    public sealed class ReserveSmartObjectNodeModel : ActivityNodeModel
    {
        public SmartTagRef smartTag = new SmartTagRef();
        public Vector3FactRef outputPositionFact = new Vector3FactRef();
        [SerializeReference] public ActivityNodeModel? childActivity = null;
        public bool mountSlotInteractionAfterChild = true;
        public bool preferClosestSlot = true;

        public override string GetEditorSummary()
            => outputPositionFact.IsAssigned
                ? $"★ {smartTag.ShortLabel} → {outputPositionFact.ShortLabel}"
                : $"★ Reserve {smartTag.ShortLabel}";

        public override IActivityDefinition Compile()
            => new Def(
                NodeId,
                smartTag.ToSmartTag(),
                outputPositionFact.IsAssigned ? outputPositionFact.ToFactKey() : null,
                childActivity?.Compile(),
                mountSlotInteractionAfterChild,
                preferClosestSlot);

        private sealed class Def : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly SmartTag _tag;
            private readonly FactKey<Vector3>? _posKey;
            private readonly IActivityDefinition? _childDef;
            private readonly bool _mountInteraction;
            private readonly bool _preferClosest;

            public Def(
                NodeId id,
                SmartTag tag,
                FactKey<Vector3>? posKey,
                IActivityDefinition? childDef,
                bool mountInteraction,
                bool preferClosest)
            {
                Id = id;
                _tag = tag;
                _posKey = posKey;
                _childDef = childDef;
                _mountInteraction = mountInteraction;
                _preferClosest = preferClosest;
            }

            public IActivityInstance Bind(IBindContext ctx)
            {
                ctx.Capabilities.TryResolve<IUnityTransformCapability>(out var body);
                return new Inst(
                    ctx.CurrentPath,
                    Id,
                    _tag,
                    ctx.Capabilities.Require<ISmartObjectRegistry>(),
                    body,
                    ctx.Knowledge,
                    ctx.DynamicHost,
                    _posKey != null ? ctx.Knowledge.BindWrite(_posKey) : default,
                    _childDef != null ? ctx.BindChild(_childDef) : null,
                    _mountInteraction,
                    _preferClosest);
            }

            private sealed class Inst : ActivityInstanceBase, IActivityHierarchy, IDiagnosticInspectable
            {
                private enum Stage : byte { None = 0, RunningChild = 1, Interacting = 2 }

                private readonly NodeId _mountId;
                private readonly SmartTag _tag;
                private readonly ISmartObjectRegistry _registry;
                private readonly IUnityTransformCapability? _body;
                private readonly IKnowledgeScope _knowledge;
                private readonly IDynamicActivityHost _dynamicHost;
                private readonly FactWriter<Vector3> _posWriter;
                private readonly IActivityInstance? _child;
                private readonly bool _mountInteraction;
                private readonly Func<ISmartObjectSlot, float>? _scorer;

                private ReservationLease? _lease;
                private IActivityInstance? _mounted;
                private Stage _stage;

                public int ChildCount => (_child != null ? 1 : 0) + (_mounted != null ? 1 : 0);

                public IActivityInstance GetChild(int index)
                {
                    if (_child != null)
                    {
                        return index == 0 ? _child : _mounted!;
                    }

                    return _mounted!;
                }

                public Inst(
                    NodePath path,
                    NodeId mountId,
                    SmartTag tag,
                    ISmartObjectRegistry registry,
                    IUnityTransformCapability? body,
                    IKnowledgeScope knowledge,
                    IDynamicActivityHost dynamicHost,
                    FactWriter<Vector3> posWriter,
                    IActivityInstance? child,
                    bool mountInteraction,
                    bool preferClosest) : base(path)
                {
                    _mountId = mountId;
                    _tag = tag;
                    _registry = registry;
                    _body = body;
                    _knowledge = knowledge;
                    _dynamicHost = dynamicHost;
                    _posWriter = posWriter;
                    _child = child;
                    _mountInteraction = mountInteraction;
                    _scorer = preferClosest && body != null ? ScoreByProximity : (Func<ISmartObjectSlot, float>?)null;
                }

                private float ScoreByProximity(ISmartObjectSlot slot)
                {
                    if (_body != null && slot.ExtraCapabilities != null &&
                        slot.ExtraCapabilities.TryResolve<IUnityTransformCapability>(out var tf))
                    {
                        return -(tf.Position - _body.Position).sqrMagnitude;
                    }

                    return 0f;
                }

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    Cleanup();

                    if (!_registry.TryFindAndReserve(_tag, tick.AgentId, _knowledge, out var lease, _scorer))
                    {
                        return ActivityStatus.Failed(UseSmartObjectByTagDefinition.NoAvailableSlotTag);
                    }

                    _lease = lease;
                    if (_posWriter.IsBound && lease.Slot.ExtraCapabilities != null &&
                        lease.Slot.ExtraCapabilities.TryResolve<IUnityTransformCapability>(out var slotTf))
                    {
                        _posWriter.Set(slotTf.Position);
                    }

                    if (_child != null)
                    {
                        _stage = Stage.RunningChild;
                        var status = _child.Enter(in tick);
                        if (status.IsActive || !status.Outcome.IsSucceeded)
                        {
                            return status;
                        }
                    }

                    return _mountInteraction ? MountAndEnter(in tick) : ActivityStatus.Succeeded();
                }

                protected override ActivityStatus OnTick(in TickContext tick)
                {
                    if (_stage == Stage.RunningChild && _child != null)
                    {
                        var status = _child.Tick(in tick);
                        if (status.IsActive || !status.Outcome.IsSucceeded || Phase == ActivityPhase.Stopping)
                        {
                            return status;
                        }

                        return _mountInteraction ? MountAndEnter(in tick) : ActivityStatus.Succeeded();
                    }

                    if (_stage == Stage.Interacting && _mounted != null)
                    {
                        return _mounted.Tick(in tick);
                    }

                    return ActivityStatus.Succeeded();
                }

                protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
                {
                    if (_stage == Stage.RunningChild && _child != null)
                    {
                        return _child.RequestStop(in tick, reason);
                    }

                    if (_stage == Stage.Interacting && _mounted != null)
                    {
                        return _mounted.RequestStop(in tick, reason);
                    }

                    return ActivityStatus.Stopped(reason);
                }

                protected override void OnExit(in TickContext tick, ActivityOutcome outcome) => Cleanup();

                protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
                {
                    if (_stage == Stage.RunningChild && _child != null &&
                        _child.Phase is ActivityPhase.Running or ActivityPhase.Stopping)
                    {
                        _child.ForceAbort(in tick, reason);
                    }

                    if (_stage == Stage.Interacting && _mounted != null &&
                        _mounted.Phase is ActivityPhase.Running or ActivityPhase.Stopping)
                    {
                        _mounted.ForceAbort(in tick, reason);
                    }

                    Cleanup();
                }

                protected override void OnDispose()
                {
                    Cleanup();
                    _child?.Dispose();
                }

                public void WriteDiagnostics(IDiagnosticWriter writer)
                {
                    writer.WriteField("Tag", _tag.Value);
                    writer.WriteField("Stage", _stage.ToString());
                    writer.WriteField("ReservedSlot", _lease != null ? _lease.Slot.SlotId : "<none>");
                }

                private ActivityStatus MountAndEnter(in TickContext tick)
                {
                    if (_lease == null) return ActivityStatus.Failed(UseSmartObjectByTagDefinition.NoAvailableSlotTag);

                    var slot = _lease.Slot;
                    try
                    {
                        _mounted = _dynamicHost.Mount(
                            slot.InteractionActivity,
                            _mountId,
                            localScopeOverride: null,
                            extraCapabilities: slot.ExtraCapabilities);
                    }
                    catch
                    {
                        Cleanup();
                        return ActivityStatus.Failed(UseSmartObjectByTagDefinition.MountFailedTag);
                    }

                    _stage = Stage.Interacting;
                    var status = _mounted.Enter(in tick);
                    if (status.IsCompleted) Cleanup();
                    return status;
                }

                private void Cleanup()
                {
                    if (_mounted != null)
                    {
                        _mounted.Dispose();
                        _mounted = null;
                    }

                    if (_lease != null)
                    {
                        _lease.Release();
                        _lease = null;
                    }

                    if (_posWriter.IsBound)
                    {
                        _posWriter.Clear();
                    }

                    _stage = Stage.None;
                }
            }
        }
    }
}
