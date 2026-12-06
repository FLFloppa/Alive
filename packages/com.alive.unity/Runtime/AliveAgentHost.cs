#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using Alive.Core;
using Alive.Scheduling;
using Unity.Profiling;
using UnityEngine;

namespace Alive.Unity
{
    /// <summary>
    /// Collects capabilities from a GameObject from BOTH [AliveCapability]-annotated MonoBehaviours
    /// and explicit IAliveCapabilityContributor components (used identically by Runtime &amp; Edit-Time Validator).
    /// </summary>
    public static class AliveCapabilityCollector
    {
        public static void CollectFromGameObject(GameObject gameObject, AgentBuildOptions options)
        {
            if (gameObject == null || options == null) return;

            var behaviours = gameObject.GetComponents<MonoBehaviour>();
            for (int i = 0; i < behaviours.Length; i++)
            {
                var mb = behaviours[i];
                if (mb == null) continue;

                var type = mb.GetType();
                var attr = type.GetCustomAttribute<AliveCapabilityAttribute>(inherit: true);
                if (attr != null)
                {
                    if (attr.ContractTypes.Length == 0)
                    {
                        options.WithCapability(type, mb);
                    }
                    else
                    {
                        for (int c = 0; c < attr.ContractTypes.Length; c++)
                        {
                            var contract = attr.ContractTypes[c];
                            if (contract != null && contract.IsInstanceOfType(mb))
                            {
                                options.WithCapability(contract, mb);
                            }
                        }
                    }
                }

                if (mb is IAliveCapabilityContributor contributor)
                {
                    contributor.ContributeCapabilities(options);
                }
            }
        }
    }

    /// <summary>
    /// Implemented by Unity components on an Agent's GameObject to register narrow Capabilities during Bind Phase.
    /// </summary>
    public interface IAliveCapabilityContributor
    {
        void ContributeCapabilities(AgentBuildOptions options);
    }

    /// <summary>
    /// Optional opt-in gizmo contributor drawn by AliveAgentHost in Scene View.
    /// </summary>
    public interface IAliveGizmoContributor
    {
        void DrawAliveGizmos(AgentRuntime runtime, bool selected);
    }

    /// <summary>
    /// Lightweight runtime list of active Unity AliveAgentHosts for the Editor Live Debugger.
    /// Completely outside Alive.Core (zero global state in the core runtime).
    /// </summary>
    public static class AliveDebugHub
    {
        private static readonly List<AliveAgentHost> ActiveHosts = new List<AliveAgentHost>(32);

        public static IReadOnlyList<AliveAgentHost> Hosts => ActiveHosts;
        public static event Action? HostsChanged;

        internal static void Register(AliveAgentHost host)
        {
            if (!ActiveHosts.Contains(host))
            {
                ActiveHosts.Add(host);
                HostsChanged?.Invoke();
            }
        }

        internal static void Unregister(AliveAgentHost host)
        {
            if (ActiveHosts.Remove(host))
            {
                HostsChanged?.Invoke();
            }
        }
    }

    /// <summary>
    /// Thin Unity MonoBehaviour host owning an Alive AgentRuntime.
    /// Supports both Inspector ScriptableObject blueprints and direct code-first initialization.
    /// Automatically calls ForceAbort() and Dispose() on OnDestroy().
    /// </summary>
    public sealed class AliveAgentHost : MonoBehaviour
    {
        [SerializeField] private string agentId = string.Empty;
        [SerializeField] private AliveBlueprintAsset? blueprintAsset = null;
        [SerializeField] private AliveSchedulerBehaviour? scheduler = null;
        [SerializeField] private bool autoInitializeOnStart = true;
        [SerializeField] private bool enableDebugTrace = true;
        [SerializeField] private int traceRingBufferCapacity = 256;
        [SerializeField] private ulong deterministicSeed = 0xA11FE5EED0000001UL;
        [SerializeField] private bool pauseWhenDisabled = true;
        [SerializeReference] private List<AliveFactBinding> initialFacts = new List<AliveFactBinding>();

        private static readonly ProfilerMarker AgentStepMarker = new ProfilerMarker("Alive.Agent.Step");

        private AgentRuntime? _runtime;
        private RingBufferTraceSink? _traceSink;
        private AliveSchedulerBehaviour? _registeredScheduler;
        private IAliveGizmoContributor[] _gizmoContributors = Array.Empty<IAliveGizmoContributor>();
        private readonly List<IAliveLiveFactSync> _liveFactSyncs = new List<IAliveLiveFactSync>(4);
        private Action<AgentBuildOptions>? _lastConfigure;
        private long _manualTickIndex;

        public AgentRuntime? Runtime => _runtime;
        public RingBufferTraceSink? DebugTraceSink => _traceSink;
        public AliveBlueprintAsset? BlueprintAsset { get => blueprintAsset; set => blueprintAsset = value; }
        public AliveSchedulerBehaviour? Scheduler => scheduler;
        public List<AliveFactBinding> InitialFacts => initialFacts;
        public string DisplayAgentId => _runtime != null ? _runtime.Id.Value : (string.IsNullOrEmpty(agentId) ? name : agentId);
        public bool IsInitialized => _runtime != null;
        public bool IsManagedByScheduler => _registeredScheduler != null;

        private void Start()
        {
            if (autoInitializeOnStart && _runtime == null && blueprintAsset != null)
            {
                var def = blueprintAsset.Compile();
                if (def != null)
                {
                    Initialize(def);
                }
            }
        }

        /// <summary>
        /// Initializes this host from any code-first or compiled IActivityDefinition.
        /// Automatically collects local IAliveCapabilityContributor components on this GameObject.
        /// </summary>
        public AgentRuntime Initialize(
            IActivityDefinition rootDefinition,
            Action<AgentBuildOptions>? configure = null,
            AliveSchedulerBehaviour? schedulerOverride = null)
        {
            if (rootDefinition == null) throw new ArgumentNullException(nameof(rootDefinition));

            ShutdownRuntime();
            _lastConfigure = configure;

            var resolvedId = string.IsNullOrWhiteSpace(agentId) ? name : agentId;
            var options = new AgentBuildOptions(rootDefinition)
                .WithAgentId(resolvedId)
                .WithRandomSource(new DeterministicRandom(deterministicSeed));

            if (enableDebugTrace)
            {
                _traceSink = new RingBufferTraceSink(Mathf.Max(16, traceRingBufferCapacity));
                options.WithTraceSink(_traceSink);
            }

            AliveCapabilityCollector.CollectFromGameObject(gameObject, options);

            configure?.Invoke(options);

            _gizmoContributors = GetComponents<IAliveGizmoContributor>();
            _runtime = AgentRuntime.Create(options);
            _manualTickIndex = 0;

            _liveFactSyncs.Clear();
            ApplyInitialFacts(_runtime.Knowledge, buildLiveSyncs: true);

            var targetScheduler = schedulerOverride != null ? schedulerOverride : scheduler;
            if (targetScheduler != null && isActiveAndEnabled)
            {
                targetScheduler.RegisterHost(this);
                _registeredScheduler = targetScheduler;
            }

            AliveDebugHub.Register(this);
            return _runtime;
        }

        private void OnEnable()
        {
            if (pauseWhenDisabled && _runtime != null && _registeredScheduler == null && scheduler != null)
            {
                scheduler.RegisterHost(this);
                _registeredScheduler = scheduler;
            }
        }

        private void OnDisable()
        {
            if (pauseWhenDisabled && _registeredScheduler != null && _runtime != null)
            {
                _registeredScheduler.UnregisterHost(this);
                _registeredScheduler = null;
            }
        }

        /// <summary>
        /// Zero-GC pool reset: reuses the existing bound AgentRuntime and KnowledgeScope slots without
        /// re-running Bind() or allocating a new runtime. Ideal for pooled enemy/NPC waves.
        /// </summary>
        public void ResetForPool(bool reapplyInitialFacts = true, bool clearPersistentFacts = true)
        {
            if (_runtime == null)
            {
                if (blueprintAsset != null)
                {
                    var def = blueprintAsset.Compile();
                    if (def != null) Initialize(def);
                }

                return;
            }

            var simTime = new SimulationTime(Time.timeAsDouble, 0f, _manualTickIndex);
            _runtime.ResetForReuse(in simTime, clearLocalKnowledge: true, clearPersistentFacts: clearPersistentFacts);

            if (reapplyInitialFacts)
            {
                ApplyInitialFacts(_runtime.Knowledge, buildLiveSyncs: false);
                for (int i = 0; i < _liveFactSyncs.Count; i++)
                {
                    _liveFactSyncs[i].Sync();
                }
            }

            if (_registeredScheduler == null && scheduler != null && isActiveAndEnabled)
            {
                scheduler.RegisterHost(this);
                _registeredScheduler = scheduler;
            }
        }

        /// <summary>
        /// Live Hot-Reload during Play Mode: captures all Knowledge Facts (including transient) &amp; branch states,
        /// recompiles the assigned BlueprintAsset, rebinds this agent, and restores its state seamlessly.
        /// </summary>
        public bool HotReloadBlueprint()
        {
            if (blueprintAsset == null || _runtime == null) return false;

            var snapshot = _runtime.CaptureSnapshot(includeTransientFacts: true);
            var targetSched = _registeredScheduler ?? scheduler;

            blueprintAsset.InvalidateCompiledCache();
            var compiled = blueprintAsset.Compile(forceRecompile: true);
            if (compiled == null) return false;

            Initialize(compiled, _lastConfigure, targetSched);
            _runtime?.RestoreSnapshot(snapshot, SnapshotMismatchBehavior.ResetBranch);
            return true;
        }

        private void ApplyInitialFacts(IKnowledgeScope knowledge, bool buildLiveSyncs)
        {
            for (int i = 0; i < initialFacts.Count; i++)
            {
                var binding = initialFacts[i];
                if (binding == null) continue;
                if (buildLiveSyncs)
                {
                    var liveSync = binding.CreateLiveSync(knowledge);
                    if (liveSync != null)
                    {
                        _liveFactSyncs.Add(liveSync);
                        continue;
                    }
                }

                binding.ApplyTo(knowledge);
            }
        }

        public void SetScheduler(AliveSchedulerBehaviour? newScheduler)
        {
            if (_registeredScheduler != null && _runtime != null)
            {
                _registeredScheduler.UnregisterHost(this);
            }

            scheduler = newScheduler;
            _registeredScheduler = null;

            if (newScheduler != null && _runtime != null)
            {
                newScheduler.RegisterHost(this);
                _registeredScheduler = newScheduler;
            }
        }

        private void Update()
        {
            if (_runtime == null)
            {
                return;
            }

            // Zero-GC open live fact sync hooks (e.g. Scene Transform -> Vector3Fact, or custom game bindings!)
            for (int i = 0; i < _liveFactSyncs.Count; i++)
            {
                _liveFactSyncs[i].Sync();
            }

            if (_registeredScheduler != null)
            {
                return;
            }

            _manualTickIndex++;
            var simTime = new SimulationTime(Time.timeAsDouble, Time.deltaTime, _manualTickIndex);
            using (AgentStepMarker.Auto())
            {
                _runtime.Step(in simTime);
            }
        }

        // ==================== OPEN GENERIC 1-LINE GAMEPLAY API ====================

        public void SetFact<T>(AliveFactRef<T> key, T value, ScopeLookup lookup = ScopeLookup.LocalOnly)
        {
            if (_runtime != null && key != null && key.TryToFactKey(out var fk))
            {
                _runtime.Knowledge.BindWrite(fk, lookup).Set(in value);
            }
        }

        public bool TryGetFact<T>(AliveFactRef<T> key, out T value, ScopeLookup lookup = ScopeLookup.SelfOrAncestors)
        {
            if (_runtime != null && key != null && key.TryToFactKey(out var fk))
            {
                return _runtime.Knowledge.BindRead(fk, lookup).TryGet(out value);
            }

            value = default!;
            return false;
        }

        public void SendSignal<T>(AliveSignalRef<T> signal, T payload)
        {
            if (_runtime != null && signal != null && signal.TryToSignalKey(out var sk))
            {
                _runtime.Signals.Publish(sk, in payload);
            }
        }

        public void RequestSoftStop(string reason = "unity.host_stop")
        {
            if (_runtime == null) return;
            var simTime = new SimulationTime(Time.timeAsDouble, Time.deltaTime, _manualTickIndex);
            _runtime.RequestStop(in simTime, new OutcomeTag(reason));
        }

        public void TriggerForceAbort(string reason = "unity.host_abort")
        {
            if (_runtime == null) return;
            var simTime = new SimulationTime(Time.timeAsDouble, Time.deltaTime, _manualTickIndex);
            _runtime.ForceAbort(in simTime, new OutcomeTag(reason));
        }

        private void OnDestroy()
        {
            ShutdownRuntime();
        }

        private void ShutdownRuntime()
        {
            _liveFactSyncs.Clear();
            AliveDebugHub.Unregister(this);

            if (_registeredScheduler != null)
            {
                _registeredScheduler.UnregisterHost(this);
                _registeredScheduler = null;
            }

            if (_runtime != null)
            {
                var simTime = new SimulationTime(Time.timeAsDouble, 0f, _manualTickIndex);
                _runtime.ForceAbort(in simTime, new OutcomeTag("unity.on_destroy"));
                _runtime.Dispose();
                _runtime = null;
            }

            if (_traceSink != null)
            {
                _traceSink.Dispose();
                _traceSink = null;
            }
        }

        private void OnDrawGizmos() => DrawGizmosInternal(selected: false);
        private void OnDrawGizmosSelected() => DrawGizmosInternal(selected: true);

        private void DrawGizmosInternal(bool selected)
        {
            if (_runtime == null) return;

            for (int i = 0; i < _gizmoContributors.Length; i++)
            {
                _gizmoContributors[i].DrawAliveGizmos(_runtime, selected);
            }
        }
    }
}
