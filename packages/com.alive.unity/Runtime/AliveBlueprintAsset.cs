#nullable enable
using System;
using System.Collections.Generic;
using Alive.Composition;
using Alive.Core;
using UnityEngine;

namespace Alive.Unity
{
    /// <summary>
    /// Base polymorphic Inspector model for authoring Alive behaviors via Unity's [SerializeReference].
    /// Any user or ecosystem package can inherit from this class with zero changes to Alive.Core or Alive.Unity.
    /// </summary>
    [Serializable]
    public abstract class ActivityNodeModel
    {
        [SerializeField] private string nodeId = string.Empty;
        [SerializeField, HideInInspector] private bool isMuted = false;

        public string RawNodeId
        {
            get => nodeId;
            set => nodeId = value ?? string.Empty;
        }

        /// <summary>
        /// When true, this node is temporarily bypassed during Play Mode debugging (compiled as a no-op Succeeded step)
        /// without losing its authored parameters or child connections.
        /// </summary>
        public bool IsMuted
        {
            get => isMuted;
            set => isMuted = value;
        }

        public NodeId NodeId => new NodeId(string.IsNullOrWhiteSpace(nodeId) ? GetType().Name : nodeId);
        public abstract IActivityDefinition Compile();

        public IActivityDefinition CompileOrBypass()
            => isMuted ? AliveCompose.Action(NodeId, () => { }) : Compile();

        /// <summary>
        /// Optional concise 1-line summary rendered directly on the node card in Alive Graph Studio
        /// (e.g. "→ TargetPos (4.5 m/s)" or "⏱ 2.0s") with zero Editor scripting boilerplate.
        /// </summary>
        public virtual string GetEditorSummary() => string.Empty;
    }

    /// <summary>
    /// Lightweight per-agent context passed to AliveInstantActionNodeModel and AliveSimpleActionNodeModel
    /// so custom actions stay 100% multi-agent safe without declaring a custom TState struct.
    /// </summary>
    public readonly struct AliveAgentContext
    {
        public ICapabilityResolver Capabilities { get; }
        public IKnowledgeScope Knowledge { get; }
        public ISignalBus Signals { get; }
        public NodePath Path { get; }

        public AliveAgentContext(ICapabilityResolver capabilities, IKnowledgeScope knowledge, ISignalBus signals, NodePath path)
            => (Capabilities, Knowledge, Signals, Path) = (capabilities, knowledge, signals, path);

        public T Require<T>() where T : class => Capabilities.Require<T>();
        public bool TryResolve<T>(out T capability) where T : class => Capabilities.TryResolve(out capability);
    }

    /// <summary>
    /// Level-1 ergonomic base for fire-and-forget instant actions (e.g. TriggerVfx, ReloadWeapon, PlayDialogue).
    /// Runs Execute() once on Enter and returns Succeeded (true) or Failed (false) — zero TState boilerplate
    /// and 100% safe when the same Blueprint asset is shared across hundreds of agents.
    /// </summary>
    [Serializable]
    public abstract class AliveInstantActionNodeModel : ActivityNodeModel
    {
        protected abstract bool Execute(in AliveAgentContext agent, in TickContext tick);

        public sealed override IActivityDefinition Compile() => new CompiledDef(this, NodeId);

        private sealed class CompiledDef : IActivityDefinition
        {
            private readonly AliveInstantActionNodeModel _owner;
            public NodeId Id { get; }
            public CompiledDef(AliveInstantActionNodeModel owner, NodeId id) => (_owner, Id) = (owner, id);
            public IActivityInstance Bind(IBindContext ctx) => new BoundInst(ctx, _owner);
        }

        private sealed class BoundInst : ActivityInstanceBase
        {
            private readonly AliveInstantActionNodeModel _owner;
            private readonly AliveAgentContext _agent;

            public BoundInst(IBindContext ctx, AliveInstantActionNodeModel owner) : base(ctx.CurrentPath)
            {
                _owner = owner;
                _agent = new AliveAgentContext(ctx.Capabilities, ctx.Knowledge, ctx.Signals, ctx.CurrentPath);
            }

            protected override ActivityStatus OnEnter(in TickContext tick)
                => _owner.Execute(in _agent, in tick)
                    ? ActivityStatus.Succeeded()
                    : ActivityStatus.Failed(new OutcomeTag("action.failed"));

            protected override ActivityStatus OnTick(in TickContext tick) => ActivityStatus.Succeeded();
        }
    }

    /// <summary>
    /// Level-1 ergonomic base for multi-tick actions whose state already lives on a MonoBehaviour Capability
    /// or Knowledge Facts (no custom TState struct required; 100% multi-agent safe).
    /// For high-frequency 500+ agent hot paths with per-agent timers or pre-bound FactReaders, prefer AliveActionNodeModel&lt;TState&gt;.
    /// </summary>
    [Serializable]
    public abstract class AliveSimpleActionNodeModel : ActivityNodeModel
    {
        protected virtual ActivityStatus OnEnter(in AliveAgentContext agent, in TickContext tick)
            => OnTick(in agent, in tick);

        protected abstract ActivityStatus OnTick(in AliveAgentContext agent, in TickContext tick);

        protected virtual ActivityStatus OnRequestStop(in AliveAgentContext agent, in TickContext tick, OutcomeTag reason)
            => ActivityStatus.Stopped(reason);

        protected virtual void OnForceAbort(in AliveAgentContext agent, in TickContext tick, OutcomeTag reason) { }

        public sealed override IActivityDefinition Compile() => new CompiledDef(this, NodeId);

        private sealed class CompiledDef : IActivityDefinition
        {
            private readonly AliveSimpleActionNodeModel _owner;
            public NodeId Id { get; }
            public CompiledDef(AliveSimpleActionNodeModel owner, NodeId id) => (_owner, Id) = (owner, id);
            public IActivityInstance Bind(IBindContext ctx) => new BoundInst(ctx, _owner);
        }

        private sealed class BoundInst : ActivityInstanceBase
        {
            private readonly AliveSimpleActionNodeModel _owner;
            private readonly AliveAgentContext _agent;

            public BoundInst(IBindContext ctx, AliveSimpleActionNodeModel owner) : base(ctx.CurrentPath)
            {
                _owner = owner;
                _agent = new AliveAgentContext(ctx.Capabilities, ctx.Knowledge, ctx.Signals, ctx.CurrentPath);
            }

            protected override ActivityStatus OnEnter(in TickContext tick) => _owner.OnEnter(in _agent, in tick);
            protected override ActivityStatus OnTick(in TickContext tick) => _owner.OnTick(in _agent, in tick);
            protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason) => _owner.OnRequestStop(in _agent, in tick, reason);
            protected override void OnForceAbort(in TickContext tick, OutcomeTag reason) => _owner.OnForceAbort(in _agent, in tick, reason);
        }
    }

    /// <summary>
    /// Ergonomic single-class base for custom zero-GC game actions in Unity.
    /// Eliminates the 3-class boilerplate (NodeModel -> IActivityDefinition -> ActivityInstanceBase):
    /// store per-agent bound handles &amp; runtime fields inside a lightweight value-type struct TState.
    /// </summary>
    [Serializable]
    public abstract class AliveActionNodeModel<TState> : ActivityNodeModel where TState : struct
    {
        protected abstract TState OnBind(IBindContext ctx);

        protected virtual ActivityStatus OnEnter(ref TState state, NodePath path, in TickContext tick)
            => OnTick(ref state, path, in tick);

        protected abstract ActivityStatus OnTick(ref TState state, NodePath path, in TickContext tick);

        protected virtual ActivityStatus OnRequestStop(ref TState state, NodePath path, in TickContext tick, OutcomeTag reason)
            => ActivityStatus.Stopped(reason);

        protected virtual void OnForceAbort(ref TState state, NodePath path, in TickContext tick, OutcomeTag reason) { }

        protected virtual void OnDispose(ref TState state) { }

        public sealed override IActivityDefinition Compile() => new CompiledDef(this, NodeId);

        private sealed class CompiledDef : IActivityDefinition
        {
            private readonly AliveActionNodeModel<TState> _owner;
            public NodeId Id { get; }
            public CompiledDef(AliveActionNodeModel<TState> owner, NodeId id) => (_owner, Id) = (owner, id);
            public IActivityInstance Bind(IBindContext ctx) => new BoundInst(ctx.CurrentPath, _owner, _owner.OnBind(ctx));
        }

        private sealed class BoundInst : ActivityInstanceBase
        {
            private readonly AliveActionNodeModel<TState> _owner;
            private TState _state;

            public BoundInst(NodePath path, AliveActionNodeModel<TState> owner, TState state) : base(path)
            {
                _owner = owner;
                _state = state;
            }

            protected override ActivityStatus OnEnter(in TickContext tick) => _owner.OnEnter(ref _state, Path, in tick);
            protected override ActivityStatus OnTick(in TickContext tick) => _owner.OnTick(ref _state, Path, in tick);
            protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason) => _owner.OnRequestStop(ref _state, Path, in tick, reason);
            protected override void OnForceAbort(in TickContext tick, OutcomeTag reason) => _owner.OnForceAbort(ref _state, Path, in tick, reason);
            protected override void OnDispose() => _owner.OnDispose(ref _state);
        }
    }

    [Serializable]
    [AliveNode("Composition/Sequence", Badge = "SEQ", AccentHex = "#529EF2", Tooltip = "Runs child activities in order one by one.")]
    public sealed class SequenceNodeModel : ActivityNodeModel
    {
        [SerializeField] private SequenceFailurePolicy failurePolicy = SequenceFailurePolicy.StopOnFailure;
        [SerializeReference] private List<ActivityNodeModel> children = new List<ActivityNodeModel>();

        public List<ActivityNodeModel> Children => children;

        public override string GetEditorSummary() => $"{children.Count} steps";

        public override IActivityDefinition Compile()
        {
            var compiled = new List<IActivityDefinition>(children.Count);
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] != null) compiled.Add(children[i].CompileOrBypass());
            }

            return new SequenceDefinition(NodeId, failurePolicy, compiled.ToArray());
        }
    }

    [Serializable]
    [AliveNode("Composition/Parallel", Badge = "PAR", AccentHex = "#42C7BD", Tooltip = "Runs all child activities simultaneously (e.g. Sensors + Reflexes + Brain).")]
    public sealed class ParallelNodeModel : ActivityNodeModel
    {
        [SerializeField] private ParallelCompletionPolicy completionPolicy = ParallelCompletionPolicy.NeverComplete;
        [SerializeReference] private List<ActivityNodeModel> children = new List<ActivityNodeModel>();

        public List<ActivityNodeModel> Children => children;

        public override string GetEditorSummary() => $"{children.Count} branches";

        public override IActivityDefinition Compile()
        {
            var compiled = new List<IActivityDefinition>(children.Count);
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] != null) compiled.Add(children[i].CompileOrBypass());
            }

            return new ParallelDefinition(NodeId, completionPolicy, compiled.ToArray());
        }
    }

    [Serializable]
    [AliveNode("Timing/Delay", Badge = "WAIT", AccentHex = "#BFB859", Tooltip = "Waits for a set duration without ticking every frame.")]
    public sealed class DelayNodeModel : ActivityNodeModel
    {
        [SerializeField] private double durationSeconds = 1.0;
        public override IActivityDefinition Compile() => new DelayDefinition(NodeId, durationSeconds);
        public override string GetEditorSummary() => $"⏱ {durationSeconds:0.##}s";
    }

    [Serializable]
    [AliveNode("Composition/Repeat Forever", Badge = "LOOP", AccentHex = "#8C7AF2", Tooltip = "Continuously restarts its child activity forever.")]
    public sealed class RepeatForeverNodeModel : ActivityNodeModel
    {
        [SerializeReference] private ActivityNodeModel? child = null;
        [SerializeField] private bool stopOnChildFailure = false;

        public ActivityNodeModel? Child
        {
            get => child;
            set => child = value;
        }

        public override string GetEditorSummary() => "∞ Loop";

        public override IActivityDefinition Compile()
        {
            if (child == null)
            {
                throw new InvalidOperationException($"RepeatForeverNodeModel '{NodeId}' has no child assigned.");
            }

            return AliveCompose.RepeatForever(NodeId, child.CompileOrBypass(), stopOnChildFailure);
        }
    }

    [Serializable]
    [AliveNode("Composition/Sub-Blueprint", Badge = "SUB", AccentHex = "#E080C7", Tooltip = "Runs another AliveBlueprintAsset inside this node with optional fact overrides.")]
    public sealed class SubBlueprintNodeModel : ActivityNodeModel
    {
        [SerializeField] private AliveBlueprintAsset? subBlueprint = null;
        [SerializeReference] private List<AliveFactBinding> inputOverrides = new List<AliveFactBinding>();

        public AliveBlueprintAsset? SubBlueprint { get => subBlueprint; set => subBlueprint = value; }
        public List<AliveFactBinding> InputOverrides => inputOverrides;

        public override string GetEditorSummary()
        {
            if (subBlueprint == null) return "↗ <Pick Blueprint>";
            return inputOverrides.Count > 0
                ? $"↗ {subBlueprint.name} ({inputOverrides.Count} params)"
                : $"↗ {subBlueprint.name}";
        }

        public override IActivityDefinition Compile()
        {
            if (subBlueprint == null)
            {
                throw new InvalidOperationException($"SubBlueprintNodeModel '{NodeId}' references a null AliveBlueprintAsset.");
            }

            var inner = subBlueprint.CompileFromParent()
                ?? throw new InvalidOperationException($"SubBlueprint '{subBlueprint.name}' has no root node.");

            List<AliveFactBinding>? snapshotBindings = null;
            if (inputOverrides.Count > 0)
            {
                snapshotBindings = new List<AliveFactBinding>(inputOverrides.Count);
                for (int i = 0; i < inputOverrides.Count; i++)
                {
                    if (inputOverrides[i] != null) snapshotBindings.Add(inputOverrides[i]);
                }

                if (snapshotBindings.Count == 0) snapshotBindings = null;
            }

            // Always wrap with a lightweight NodeId-preserving definition so Play Mode live overlay
            // highlights this SubBlueprint card accurately while sharing parent KnowledgeScope when no overrides exist!
            return new ScopedSubBlueprintDefinition(NodeId, inner, snapshotBindings);
        }

        private sealed class ScopedSubBlueprintDefinition : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly IActivityDefinition _inner;
            private readonly List<AliveFactBinding>? _overrides;

            public ScopedSubBlueprintDefinition(NodeId id, IActivityDefinition inner, List<AliveFactBinding>? overrides)
                => (Id, _inner, _overrides) = (id, inner, overrides);

            public IActivityInstance Bind(IBindContext context)
            {
                IKnowledgeScope? childScope = null;
                List<IAliveLiveFactSync>? liveSyncs = null;

                if (_overrides != null && _overrides.Count > 0)
                {
                    childScope = context.Knowledge.CreateChild(Id.Value);
                    for (int i = 0; i < _overrides.Count; i++)
                    {
                        var binding = _overrides[i];
                        var sync = binding.CreateLiveSync(childScope);
                        if (sync != null)
                        {
                            liveSyncs ??= new List<IAliveLiveFactSync>(2);
                            liveSyncs.Add(sync);
                        }
                        else
                        {
                            binding.ApplyTo(childScope);
                        }
                    }
                }

                var innerInst = childScope != null
                    ? context.BindChild(_inner, childScope)
                    : context.BindChild(_inner);
                return new ScopedInstance(context.CurrentPath, childScope, innerInst, liveSyncs);
            }

            private sealed class ScopedInstance : ActivityInstanceBase, IActivityHierarchy
            {
                private readonly IKnowledgeScope? _childScope;
                private readonly IActivityInstance _inner;
                private readonly List<IAliveLiveFactSync>? _liveSyncs;

                public int ChildCount => 1;
                public IActivityInstance GetChild(int index) => _inner;

                public ScopedInstance(NodePath path, IKnowledgeScope? childScope, IActivityInstance inner, List<IAliveLiveFactSync>? liveSyncs)
                    : base(path)
                {
                    _childScope = childScope;
                    _inner = inner;
                    _liveSyncs = liveSyncs;
                }

                private void SyncOverrides()
                {
                    if (_liveSyncs == null) return;
                    for (int i = 0; i < _liveSyncs.Count; i++) _liveSyncs[i].Sync();
                }

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    SyncOverrides();
                    return _inner.Enter(in tick);
                }

                protected override ActivityStatus OnTick(in TickContext tick)
                {
                    SyncOverrides();
                    return _inner.Tick(in tick);
                }

                protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
                    => _inner.Phase is ActivityPhase.Running or ActivityPhase.Stopping
                        ? _inner.RequestStop(in tick, reason)
                        : ActivityStatus.Stopped(reason);

                protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
                {
                    if (_inner.Phase is ActivityPhase.Running or ActivityPhase.Stopping)
                    {
                        _inner.ForceAbort(in tick, reason);
                    }
                }

                protected override void OnDispose()
                {
                    _inner.Dispose();
                    _childScope?.Dispose();
                }
            }
        }
    }

    /// <summary>
    /// Reusable ScriptableObject Blueprint compiling into a cached immutable Alive.Core IActivityDefinition
    /// shared across any number of AliveAgentHost instances (zero duplicate compilation on wave spawn).
    /// </summary>
    [CreateAssetMenu(fileName = "NewAliveBlueprint", menuName = "Alive/AI Blueprint", order = 1)]
    public sealed class AliveBlueprintAsset : ScriptableObject
    {
        [SerializeReference] private ActivityNodeModel? rootNode = null;
        [NonSerialized] private IActivityDefinition? _cachedDefinition;

        [ThreadStatic] private static HashSet<AliveBlueprintAsset>? s_activeCompileSet;
        [ThreadStatic] private static List<string>? s_activeCompileChain;
        [ThreadStatic] private static bool s_propagatingForceRecompile;

        public ActivityNodeModel? RootNode
        {
            get => rootNode;
            set
            {
                rootNode = value;
                _cachedDefinition = null;
            }
        }

        public void InvalidateCompiledCache() => _cachedDefinition = null;

        public IActivityDefinition? Compile() => Compile(forceRecompile: false);

        internal IActivityDefinition? CompileFromParent() => Compile(forceRecompile: s_propagatingForceRecompile);

        public IActivityDefinition? Compile(bool forceRecompile)
        {
            if (rootNode == null)
            {
                _cachedDefinition = null;
                return null;
            }

            s_activeCompileSet ??= new HashSet<AliveBlueprintAsset>();
            s_activeCompileChain ??= new List<string>(8);

            if (!s_activeCompileSet.Add(this))
            {
                string chain = string.Join(" → ", s_activeCompileChain) + $" → {name}";
                throw new InvalidOperationException($"Cyclic Sub-Blueprint reference detected: {chain}");
            }

            bool prevForce = s_propagatingForceRecompile;
            s_activeCompileChain.Add(name);
            if (forceRecompile) s_propagatingForceRecompile = true;

            try
            {
                if (forceRecompile || _cachedDefinition == null)
                {
                    _cachedDefinition = rootNode.CompileOrBypass();
                }

                return _cachedDefinition;
            }
            finally
            {
                s_propagatingForceRecompile = prevForce;
                s_activeCompileSet.Remove(this);
                if (s_activeCompileChain.Count > 0)
                {
                    s_activeCompileChain.RemoveAt(s_activeCompileChain.Count - 1);
                }
            }
        }

        private void OnValidate() => _cachedDefinition = null;
    }
}
