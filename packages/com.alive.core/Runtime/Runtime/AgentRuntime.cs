#nullable enable
using System;
using System.Collections.Generic;

namespace Alive.Core
{
    /// <summary>
    /// Optional post-step extension hook (e.g. for Alive.Intents IntentArbitrator.Flush())
    /// without coupling Alive.Core to actuation or intent arbitration.
    /// </summary>
    public interface IPostStepHook
    {
        void OnAfterStep(in TickContext tick, ActivityStatus rootStatus);
    }

    public sealed class AgentBuildOptions
    {
        private readonly CapabilityMap _localCapabilities = new CapabilityMap();
        private readonly List<IPostStepHook> _postStepHooks = new List<IPostStepHook>();
        private Dictionary<Type, (object Builder, Action<object, AgentBuildOptions> Finalize)>? _sharedBuilders;
        private bool _sharedBuildersFinalized;

        public IActivityDefinition RootDefinition { get; }
        public AgentId AgentId { get; private set; } = new AgentId("agent");
        public ICapabilityResolver? ExternalCapabilities { get; private set; }
        public IKnowledgeScope? KnowledgeScope { get; private set; }
        public ISignalBus? SignalBus { get; private set; }
        public IRandomSource? RandomSource { get; private set; }
        public ITraceSink? TraceSink { get; set; }
        public ITypeCatalog? Catalog { get; private set; }
        public int MaxAsyncDeliveriesPerStep { get; private set; } = int.MaxValue;

        internal ICapabilityResolver BuildCapabilityResolver()
            => ExternalCapabilities != null
                ? new CompositeCapabilityResolver(_localCapabilities, ExternalCapabilities)
                : (ICapabilityResolver)_localCapabilities;

        internal IReadOnlyList<IPostStepHook> PostStepHooks => _postStepHooks;

        public AgentBuildOptions(IActivityDefinition rootDefinition)
        {
            RootDefinition = rootDefinition ?? throw new ArgumentNullException(nameof(rootDefinition));
        }

        public AgentBuildOptions WithAgentId(AgentId agentId)
        {
            AgentId = agentId.IsValid ? agentId : new AgentId("agent");
            return this;
        }

        public AgentBuildOptions WithCapability<TCapability>(TCapability instance) where TCapability : class
        {
            _localCapabilities.Add(instance);
            return this;
        }

        public AgentBuildOptions WithCapability(Type capabilityType, object instance)
        {
            _localCapabilities.Add(capabilityType, instance);
            return this;
        }

        /// <summary>
        /// Zero-coupling build-phase aggregation seam: allows multiple independent components or modules
        /// (e.g. Locomotion, Look, Weapons, Voice) to contribute into one shared builder (such as IntentArbitratorBuilder)
        /// that is finalized automatically once right before Bind Phase.
        /// </summary>
        public TBuilder GetOrCreateSharedBuilder<TBuilder>(
            Func<TBuilder> factory,
            Action<TBuilder, AgentBuildOptions> finalize) where TBuilder : class
        {
            if (factory == null) throw new ArgumentNullException(nameof(factory));
            if (finalize == null) throw new ArgumentNullException(nameof(finalize));

            _sharedBuilders ??= new Dictionary<Type, (object, Action<object, AgentBuildOptions>)>(4);
            var key = typeof(TBuilder);
            if (_sharedBuilders.TryGetValue(key, out var existing))
            {
                return (TBuilder)existing.Builder;
            }

            var created = factory() ?? throw new InvalidOperationException($"Factory for shared builder '{key.FullName}' returned null.");
            _sharedBuilders[key] = (created, (obj, opts) => finalize((TBuilder)obj, opts));
            _sharedBuildersFinalized = false;
            return created;
        }

        internal void FinalizeSharedBuilders()
        {
            if (_sharedBuilders == null || _sharedBuildersFinalized) return;
            _sharedBuildersFinalized = true;

            foreach (var entry in _sharedBuilders.Values)
            {
                entry.Finalize(entry.Builder, this);
            }
        }

        public AgentBuildOptions WithCapabilityResolver(ICapabilityResolver resolver)
        {
            ExternalCapabilities = resolver ?? throw new ArgumentNullException(nameof(resolver));
            return this;
        }

        public AgentBuildOptions WithKnowledgeScope(IKnowledgeScope scope)
        {
            KnowledgeScope = scope ?? throw new ArgumentNullException(nameof(scope));
            return this;
        }

        public AgentBuildOptions WithSignalBus(ISignalBus signalBus)
        {
            SignalBus = signalBus ?? throw new ArgumentNullException(nameof(signalBus));
            return this;
        }

        public AgentBuildOptions WithRandomSource(IRandomSource random)
        {
            RandomSource = random ?? throw new ArgumentNullException(nameof(random));
            return this;
        }

        public AgentBuildOptions WithTraceSink(ITraceSink? traceSink)
        {
            TraceSink = traceSink;
            return this;
        }

        public AgentBuildOptions WithCatalog(ITypeCatalog catalog)
        {
            Catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            return this;
        }

        public AgentBuildOptions WithPostStepHook(IPostStepHook hook)
        {
            if (hook == null)
            {
                throw new ArgumentNullException(nameof(hook));
            }

            _postStepHooks.Add(hook);
            return this;
        }

        public AgentBuildOptions WithMaxAsyncDeliveriesPerStep(int maxItems)
        {
            if (maxItems <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxItems));
            }

            MaxAsyncDeliveriesPerStep = maxItems;
            return this;
        }
    }

    /// <summary>
    /// Deep runtime entrypoint for any Alive Agent (physical NPC or virtual squad/director).
    /// Orchestrates AsyncInbox draining, root Activity lifecycle, WakeHint tracking,
    /// optional post-step hooks, tracing, and snapshotting with zero GC allocations on Step().
    /// </summary>
    public sealed class AgentRuntime : IDisposable
    {
        private readonly IActivityDefinition _rootDefinition;
        private readonly IActivityInstance _rootInstance;
        private readonly ICapabilityResolver _capabilities;
        private readonly IRandomSource _random;
        private readonly ITypeCatalog _catalog;
        private readonly IPostStepHook[] _postStepHooks;
        private readonly WakeHintCollector _wakeCollector = new WakeHintCollector();
        private readonly AsyncInbox _asyncInbox;
        private readonly DynamicHost _dynamicHost;
        private readonly bool _ownsKnowledge;
        private readonly bool _ownsSignals;
        private readonly IDisposable? _knowledgeWakeSub;
        private readonly IDisposable? _signalWakeSub;
        private readonly int _maxAsyncDeliveriesPerStep;
        private volatile bool _hasPendingWake;
        private bool _disposed;

        public AgentId Id { get; }
        public IKnowledgeScope Knowledge { get; }
        public ISignalBus Signals { get; }
        public IAsyncInbox AsyncInbox => _asyncInbox;
        public ITraceSink? TraceSink { get; set; }
        public BindValidationReport BindReport { get; }
        public IActivityInstance RootInstance => _rootInstance;
        public ActivityPhase RootPhase => _rootInstance.Phase;
        public ActivityOutcome LastRootOutcome => _rootInstance.LastOutcome;
        public WakeHint NextWakeHint { get; private set; } = WakeHint.Immediate;
        public bool HasPendingWake => _hasPendingWake;
        public double LastStepElapsedSeconds { get; private set; }

        private AgentRuntime(
            AgentBuildOptions options,
            IActivityInstance rootInstance,
            ICapabilityResolver capabilities,
            IKnowledgeScope knowledge,
            bool ownsKnowledge,
            ISignalBus signals,
            bool ownsSignals,
            AsyncInbox asyncInbox,
            DynamicHost dynamicHost,
            IRandomSource random,
            ITypeCatalog catalog,
            BindValidationReport bindReport)
        {
            Id = options.AgentId;
            _rootDefinition = options.RootDefinition;
            _rootInstance = rootInstance;
            _capabilities = capabilities;
            Knowledge = knowledge;
            _ownsKnowledge = ownsKnowledge;
            Signals = signals;
            _ownsSignals = ownsSignals;
            _asyncInbox = asyncInbox;
            _dynamicHost = dynamicHost;
            _random = random;
            _catalog = catalog;
            TraceSink = options.TraceSink;
            BindReport = bindReport;
            _maxAsyncDeliveriesPerStep = options.MaxAsyncDeliveriesPerStep;

            _postStepHooks = options.PostStepHooks.Count > 0
                ? new IPostStepHook[options.PostStepHooks.Count]
                : Array.Empty<IPostStepHook>();
            for (int i = 0; i < options.PostStepHooks.Count; i++)
            {
                _postStepHooks[i] = options.PostStepHooks[i];
            }

            if (knowledge is KnowledgeScope concreteScope)
            {
                _knowledgeWakeSub = concreteScope.RegisterWakeListener(MarkWakePending);
            }

            if (signals is SignalBus concreteBus)
            {
                _signalWakeSub = concreteBus.RegisterWakeListener(MarkWakePending);
            }
        }

        public static AgentRuntime Create(AgentBuildOptions options)
        {
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            options.FinalizeSharedBuilders();
            var diagnostics = new List<BindDiagnostic>();
            var capabilities = options.BuildCapabilityResolver();
            bool ownsKnowledge = options.KnowledgeScope == null;
            var knowledge = options.KnowledgeScope ?? new KnowledgeScope(options.AgentId.Value);
            bool ownsSignals = options.SignalBus == null;
            var signals = options.SignalBus ?? new SignalBus();
            var random = options.RandomSource ?? new DeterministicRandom();
            var catalog = options.Catalog ?? AliveCatalog.Empty;

            AgentRuntime? runtimeRef = null;
            var inbox = new AsyncInbox(() => runtimeRef?.MarkWakePending());
            var dynamicHost = new DynamicHost(options.AgentId, capabilities, knowledge, signals, inbox, catalog);

            var rootPath = NodePath.Root(options.RootDefinition.Id);
            var bindCtx = new BindContext(
                options.AgentId,
                rootPath,
                capabilities,
                knowledge,
                signals,
                inbox,
                dynamicHost,
                catalog,
                diagnostics);

            IActivityInstance? rootInstance = null;
            try
            {
                rootInstance = options.RootDefinition.Bind(bindCtx);
            }
            catch (MissingCapabilityException)
            {
                // Already recorded in diagnostics with full NodePath.
            }

            var report = new BindValidationReport(diagnostics);
            if (report.HasErrors)
            {
                rootInstance?.Dispose();
                if (ownsKnowledge) knowledge.Dispose();
                if (ownsSignals) signals.Dispose();
                report.ThrowIfInvalid(options.AgentId);
            }

            if (rootInstance == null)
            {
                if (ownsKnowledge) knowledge.Dispose();
                if (ownsSignals) signals.Dispose();
                throw new InvalidOperationException(
                    $"Root ActivityDefinition '{options.RootDefinition.Id}' returned null from Bind().");
            }

            runtimeRef = new AgentRuntime(
                options,
                rootInstance,
                capabilities,
                knowledge,
                ownsKnowledge,
                signals,
                ownsSignals,
                inbox,
                dynamicHost,
                random,
                catalog,
                report);

            return runtimeRef;
        }

        /// <summary>
        /// Performs Bind Phase validation without keeping a live runtime (for EditMode validators and tests).
        /// </summary>
        public static BindValidationReport Validate(AgentBuildOptions options)
        {
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            options.FinalizeSharedBuilders();
            var diagnostics = new List<BindDiagnostic>();
            var capabilities = options.BuildCapabilityResolver();
            bool ownsKnowledge = options.KnowledgeScope == null;
            var knowledge = options.KnowledgeScope ?? new KnowledgeScope(options.AgentId.Value);
            bool ownsSignals = options.SignalBus == null;
            var signals = options.SignalBus ?? new SignalBus();
            var catalog = options.Catalog ?? AliveCatalog.Empty;
            var inbox = new AsyncInbox();
            var dynamicHost = new DynamicHost(options.AgentId, capabilities, knowledge, signals, inbox, catalog);
            var rootPath = NodePath.Root(options.RootDefinition.Id);

            var bindCtx = new BindContext(
                options.AgentId,
                rootPath,
                capabilities,
                knowledge,
                signals,
                inbox,
                dynamicHost,
                catalog,
                diagnostics);

            IActivityInstance? rootInstance = null;
            try
            {
                rootInstance = options.RootDefinition.Bind(bindCtx);
            }
            catch (MissingCapabilityException)
            {
                // Recorded in diagnostics.
            }
            finally
            {
                rootInstance?.Dispose();
                if (ownsKnowledge) knowledge.Dispose();
                if (ownsSignals) signals.Dispose();
            }

            return new BindValidationReport(diagnostics);
        }

        public ActivityStatus Step(in SimulationTime time)
        {
            ThrowIfDisposed();
            LastStepElapsedSeconds = time.ElapsedSeconds;

            _hasPendingWake = false;
            _asyncInbox.Drain(_maxAsyncDeliveriesPerStep);

            _wakeCollector.Reset();
            var tick = new TickContext(Id, time, _random, TraceSink, _wakeCollector);

            ActivityStatus status;
            if (_rootInstance.Phase == ActivityPhase.Idle || _rootInstance.Phase == ActivityPhase.Completed)
            {
                status = _rootInstance.Enter(in tick);
            }
            else
            {
                status = _rootInstance.Tick(in tick);
            }

            for (int i = 0; i < _postStepHooks.Length; i++)
            {
                _postStepHooks[i].OnAfterStep(in tick, status);
            }

            NextWakeHint = status.IsActive
                ? _wakeCollector.ResolveOrImmediate()
                : WakeHint.UntilSignal;

            if (TraceSink is { IsEnabled: true } trace && status.IsCompleted)
            {
                trace.Record(new TraceRecord(
                    Id,
                    time.TickIndex,
                    time.ElapsedSeconds,
                    _rootInstance.Path,
                    new LifecycleTracePayload("core.root_completed", status.Phase, status.Outcome)));
            }

            return status;
        }

        public ActivityStatus RequestStop(in SimulationTime time, OutcomeTag reason = default)
        {
            ThrowIfDisposed();
            _wakeCollector.Reset();
            var tick = new TickContext(Id, time, _random, TraceSink, _wakeCollector);
            var status = _rootInstance.RequestStop(in tick, reason);
            NextWakeHint = status.IsActive ? _wakeCollector.ResolveOrImmediate() : WakeHint.UntilSignal;
            return status;
        }

        public void ForceAbort(in SimulationTime time, OutcomeTag reason = default)
        {
            if (_disposed)
            {
                return;
            }

            var tick = new TickContext(Id, time, _random, TraceSink, null);
            _rootInstance.ForceAbort(in tick, reason);
            NextWakeHint = WakeHint.UntilSignal;
        }

        /// <summary>
        /// Zero-GC pool reset: aborts any active execution branch, discards stale async deliveries,
        /// optionally clears local KnowledgeScope fact values without invalidating bound readers/writers,
        /// and readies this runtime to re-enter its root Activity cleanly on the next Step().
        /// </summary>
        public void ResetForReuse(
            in SimulationTime time,
            bool clearLocalKnowledge = true,
            bool clearPersistentFacts = true,
            OutcomeTag reason = default)
        {
            ThrowIfDisposed();

            if (_rootInstance.Phase == ActivityPhase.Running || _rootInstance.Phase == ActivityPhase.Stopping)
            {
                var tick = new TickContext(Id, time, _random, TraceSink, null);
                _rootInstance.ForceAbort(in tick, reason.IsSet ? reason : new OutcomeTag("core.pool_reset"));
            }

            _asyncInbox.DiscardPending();

            if (clearLocalKnowledge && Knowledge is KnowledgeScope concreteScope)
            {
                concreteScope.ClearLocalValues(clearPersistentFacts);
            }

            NextWakeHint = WakeHint.Immediate;
            _hasPendingWake = true;
        }

        public AgentSnapshot CaptureSnapshot() => CaptureSnapshot(includeTransientFacts: false);

        /// <summary>
        /// Locates a bound Activity instance in the runtime hierarchy by its exact NodePath.
        /// </summary>
        public IActivityInstance? FindNodeInstance(NodePath targetPath)
        {
            if (!targetPath.IsValid)
            {
                return null;
            }

            return FindNodeRecursive(_rootInstance, targetPath);
        }

        /// <summary>
        /// Explains why a specific node in the Activity tree is not currently running by walking
        /// every ancestor (and the target itself) that implements IDecisionExplainer.
        /// </summary>
        public IReadOnlyList<WhyNotReason> ExplainWhyNot(NodePath targetPath, double? elapsedSeconds = null)
        {
            ThrowIfDisposed();
            var reasons = new List<WhyNotReason>(4);
            if (!targetPath.IsValid)
            {
                return reasons;
            }

            var chain = new List<IActivityInstance>(8);
            if (!CollectPathChain(_rootInstance, targetPath, chain) || chain.Count == 0)
            {
                return reasons;
            }

            var target = chain[chain.Count - 1];
            if (target.Phase == ActivityPhase.Running || target.Phase == ActivityPhase.Stopping)
            {
                reasons.Add(new WhyNotReason(
                    target.Path,
                    WhyNotCategory.AlreadyActive,
                    $"'{target.Path.LocalId}' is currently {target.Phase}",
                    $"Node '{target.Path}' is active right now."));
                return reasons;
            }

            var ctx = new ExplainContext(Id, elapsedSeconds ?? LastStepElapsedSeconds, Knowledge);
            for (int i = 0; i < chain.Count; i++)
            {
                if (chain[i] is IDecisionExplainer explainer)
                {
                    explainer.ExplainWhyNot(targetPath, in ctx, reasons);
                }
            }

            if (reasons.Count == 0 && chain.Count >= 2)
            {
                var parent = chain[chain.Count - 2];
                if (parent.Phase != ActivityPhase.Running && parent.Phase != ActivityPhase.Stopping)
                {
                    reasons.Add(new WhyNotReason(
                        parent.Path,
                        WhyNotCategory.InactiveParent,
                        $"Parent '{parent.Path.LocalId}' is {parent.Phase}",
                        $"'{target.Path.LocalId}' was not entered because its parent '{parent.Path}' is currently {parent.Phase}."));
                }
            }

            return reasons;
        }

        /// <summary>
        /// Finds the nearest IWhatIfEvaluator for a target node (either the node itself or its closest ancestor).
        /// </summary>
        public IWhatIfEvaluator? FindNearestWhatIfEvaluator(NodePath targetPath, out IActivityInstance? ownerInstance)
        {
            ThrowIfDisposed();
            ownerInstance = null;
            if (!targetPath.IsValid)
            {
                return null;
            }

            var chain = new List<IActivityInstance>(8);
            if (!CollectPathChain(_rootInstance, targetPath, chain))
            {
                return null;
            }

            for (int i = chain.Count - 1; i >= 0; i--)
            {
                if (chain[i] is IWhatIfEvaluator evaluator)
                {
                    ownerInstance = chain[i];
                    return evaluator;
                }
            }

            return null;
        }

        private static IActivityInstance? FindNodeRecursive(IActivityInstance current, NodePath targetPath)
        {
            if (current.Path.Equals(targetPath))
            {
                return current;
            }

            if (current is IActivityHierarchy hierarchy)
            {
                int count = hierarchy.ChildCount;
                for (int i = 0; i < count; i++)
                {
                    var found = FindNodeRecursive(hierarchy.GetChild(i), targetPath);
                    if (found != null)
                    {
                        return found;
                    }
                }
            }

            return null;
        }

        private static bool CollectPathChain(IActivityInstance current, NodePath targetPath, List<IActivityInstance> chain)
        {
            chain.Add(current);
            if (current.Path.Equals(targetPath))
            {
                return true;
            }

            if (current is IActivityHierarchy hierarchy)
            {
                int count = hierarchy.ChildCount;
                for (int i = 0; i < count; i++)
                {
                    if (CollectPathChain(hierarchy.GetChild(i), targetPath, chain))
                    {
                        return true;
                    }
                }
            }

            chain.RemoveAt(chain.Count - 1);
            return false;
        }

        public AgentSnapshot CaptureSnapshot(bool includeTransientFacts)
        {
            ThrowIfDisposed();

            var facts = new List<FactSnapshotEntry>();
            foreach (var slot in Knowledge.EnumerateSlots(includeAncestors: false))
            {
                if (includeTransientFacts || slot.Key.Persistence == FactPersistence.Persistent)
                {
                    facts.Add(new FactSnapshotEntry(
                        slot.Key.Id,
                        slot.Key.ValueType.FullName ?? slot.Key.ValueType.Name,
                        slot.HasValue,
                        slot.GetBoxedValueOrNull()));
                }
            }

            var nodes = new Dictionary<string, NodeSnapshotEntry>(StringComparer.Ordinal);
            CaptureNodeRecursive(_rootInstance, nodes);

            return new AgentSnapshot(
                AgentSnapshot.CurrentFormatVersion,
                _rootDefinition.Id.Value,
                facts,
                nodes);
        }

        public SnapshotRestoreReport RestoreSnapshot(
            AgentSnapshot snapshot,
            SnapshotMismatchBehavior onMismatch = SnapshotMismatchBehavior.ResetBranch)
        {
            ThrowIfDisposed();
            if (snapshot == null)
            {
                throw new ArgumentNullException(nameof(snapshot));
            }

            var warnings = new List<string>();
            int restoredFacts = 0;
            int skippedFacts = 0;

            if (Knowledge is KnowledgeScope concreteScope)
            {
                for (int i = 0; i < snapshot.PersistentFacts.Count; i++)
                {
                    var entry = snapshot.PersistentFacts[i];
                    if (concreteScope.TryFindLocalSlotView(entry.KeyId, out var slot))
                    {
                        if (!entry.HasValue)
                        {
                            slot.Clear();
                            restoredFacts++;
                        }
                        else if (slot.TrySetBoxedValue(entry.Value))
                        {
                            restoredFacts++;
                        }
                        else
                        {
                            skippedFacts++;
                            warnings.Add($"Fact '{entry.KeyId}' type mismatch during snapshot restore.");
                        }
                    }
                    else
                    {
                        // Stage for lazy typed hydration when this FactKey is first bound later (e.g. external quests / SmartObjects).
                        concreteScope.StagePendingRestoredFact(entry.KeyId, entry.HasValue, entry.Value);
                        restoredFacts++;
                    }
                }
            }

            int restoredNodes = 0;
            int resetNodes = 0;
            bool failed = false;

            RestoreNodeRecursive(
                _rootInstance,
                snapshot.NodeStates,
                onMismatch,
                warnings,
                ref restoredNodes,
                ref resetNodes,
                ref failed);

            if (failed && onMismatch == SnapshotMismatchBehavior.FailLoad)
            {
                throw new InvalidOperationException(
                    $"Snapshot restore failed for Agent '{Id}': {string.Join("; ", warnings)}");
            }

            return new SnapshotRestoreReport(
                restoredFacts,
                skippedFacts,
                restoredNodes,
                resetNodes,
                warnings,
                !failed);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _knowledgeWakeSub?.Dispose();
            _signalWakeSub?.Dispose();
            _rootInstance.Dispose();

            if (_ownsKnowledge)
            {
                Knowledge.Dispose();
            }

            if (_ownsSignals)
            {
                Signals.Dispose();
            }
        }

        internal void MarkWakePending()
        {
            _hasPendingWake = true;
        }

        private static void CaptureNodeRecursive(
            IActivityInstance instance,
            Dictionary<string, NodeSnapshotEntry> output)
        {
            if (instance is ISnapshotable snapshotable)
            {
                using var writer = new BinarySnapshotWriter();
                snapshotable.CaptureSnapshot(writer);
                output[instance.Path.FullPath] = new NodeSnapshotEntry(
                    instance.Path.FullPath,
                    snapshotable.SchemaVersion,
                    writer.ToArray());
            }

            if (instance is IActivityHierarchy hierarchy)
            {
                int count = hierarchy.ChildCount;
                for (int i = 0; i < count; i++)
                {
                    CaptureNodeRecursive(hierarchy.GetChild(i), output);
                }
            }
        }

        private void RestoreNodeRecursive(
            IActivityInstance instance,
            IReadOnlyDictionary<string, NodeSnapshotEntry> entries,
            SnapshotMismatchBehavior onMismatch,
            List<string> warnings,
            ref int restoredNodes,
            ref int resetNodes,
            ref bool failed)
        {
            if (instance is ISnapshotable snapshotable)
            {
                if (entries.TryGetValue(instance.Path.FullPath, out var entry))
                {
                    try
                    {
                        using var reader = new BinarySnapshotReader(entry.Payload);
                        snapshotable.RestoreSnapshot(reader, entry.SchemaVersion);
                        restoredNodes++;
                    }
                    catch (Exception ex)
                    {
                        warnings.Add($"Failed to restore node '{instance.Path}': {ex.Message}");
                        HandleMismatch(instance, onMismatch, ref resetNodes, ref failed);
                        if (onMismatch == SnapshotMismatchBehavior.ResetBranch || failed)
                        {
                            return;
                        }
                    }
                }
                else
                {
                    warnings.Add($"Snapshot missing entry for stateful node '{instance.Path}'.");
                    HandleMismatch(instance, onMismatch, ref resetNodes, ref failed);
                    if (onMismatch == SnapshotMismatchBehavior.ResetBranch || failed)
                    {
                        return;
                    }
                }
            }

            if (instance is IActivityHierarchy hierarchy)
            {
                int count = hierarchy.ChildCount;
                for (int i = 0; i < count; i++)
                {
                    RestoreNodeRecursive(
                        hierarchy.GetChild(i),
                        entries,
                        onMismatch,
                        warnings,
                        ref restoredNodes,
                        ref resetNodes,
                        ref failed);
                    if (failed)
                    {
                        return;
                    }
                }
            }
        }

        private void HandleMismatch(
            IActivityInstance instance,
            SnapshotMismatchBehavior behavior,
            ref int resetNodes,
            ref bool failed)
        {
            if (behavior == SnapshotMismatchBehavior.FailLoad)
            {
                failed = true;
                return;
            }

            if (behavior == SnapshotMismatchBehavior.ResetBranch)
            {
                var tick = new TickContext(Id, default, _random, TraceSink, null);
                instance.ForceAbort(in tick, new OutcomeTag("core.snapshot_reset"));
                resetNodes++;
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(AgentRuntime), $"Agent '{Id}' has been disposed.");
            }
        }

        private sealed class DynamicHost : IDynamicActivityHost
        {
            private readonly AgentId _agentId;
            private readonly ICapabilityResolver _baseCapabilities;
            private readonly IKnowledgeScope _baseKnowledge;
            private readonly ISignalBus _signals;
            private readonly IAsyncInbox _inbox;
            private readonly ITypeCatalog _catalog;

            public DynamicHost(
                AgentId agentId,
                ICapabilityResolver baseCapabilities,
                IKnowledgeScope baseKnowledge,
                ISignalBus signals,
                IAsyncInbox inbox,
                ITypeCatalog catalog)
            {
                _agentId = agentId;
                _baseCapabilities = baseCapabilities;
                _baseKnowledge = baseKnowledge;
                _signals = signals;
                _inbox = inbox;
                _catalog = catalog;
            }

            public IActivityInstance Mount(
                IActivityDefinition definition,
                NodeId mountSlotId,
                IKnowledgeScope? localScopeOverride = null,
                ICapabilityResolver? extraCapabilities = null)
            {
                if (definition == null)
                {
                    throw new ArgumentNullException(nameof(definition));
                }

                var caps = extraCapabilities != null
                    ? new CompositeCapabilityResolver(extraCapabilities, _baseCapabilities)
                    : _baseCapabilities;

                var diagnostics = new List<BindDiagnostic>();
                var slotPath = NodePath.Root(mountSlotId.IsValid ? mountSlotId : new NodeId("dynamic"))
                    .Append(definition.Id.IsValid ? definition.Id : new NodeId(definition.GetType().Name));

                var ctx = new BindContext(
                    _agentId,
                    slotPath,
                    caps,
                    localScopeOverride ?? _baseKnowledge,
                    _signals,
                    _inbox,
                    this,
                    _catalog,
                    diagnostics);

                IActivityInstance? instance = null;
                try
                {
                    instance = definition.Bind(ctx);
                }
                catch (MissingCapabilityException)
                {
                    // Recorded in diagnostics.
                }

                var report = new BindValidationReport(diagnostics);
                if (report.HasErrors)
                {
                    instance?.Dispose();
                    report.ThrowIfInvalid(_agentId);
                }

                return instance!;
            }
        }
    }
}
