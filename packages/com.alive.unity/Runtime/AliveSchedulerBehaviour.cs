#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;
using Alive.Scheduling;
using Unity.Profiling;
using UnityEngine;

namespace Alive.Unity
{
    [Serializable]
    public struct DistanceLodBand
    {
        public float maxDistance;
        public float minTickIntervalSeconds;
        public int priority;
    }

    /// <summary>
    /// Frame-cached context passed to open AliveLodPolicy implementations to avoid per-agent allocations
    /// or repeated Camera.main / frustum plane lookups across hundreds of agents.
    /// </summary>
    public sealed class AliveLodFrameContext
    {
        public Transform? ObserverTransform { get; internal set; }
        public Vector3 ObserverPosition { get; internal set; }
        public bool HasObserver { get; internal set; }
        public Camera? ActiveCamera { get; internal set; }
        public bool HasFrustumPlanes { get; internal set; }
        public readonly Plane[] FrustumPlanes = new Plane[6];
    }

    /// <summary>
    /// Extensible [SerializeReference] AI LOD policy evaluated by AliveSchedulerBehaviour.
    /// Built-in Distance / Frustum / FactBoost / Composite policies and custom game policies are 100% equal.
    /// </summary>
    [Serializable]
    public abstract class AliveLodPolicy
    {
        public virtual void PrepareFrame(AliveLodFrameContext frame) { }
        public abstract AgentLodBudget Evaluate(AliveAgentHost host, AliveLodFrameContext frame);
    }

    [Serializable]
    public sealed class DistanceLodPolicy : AliveLodPolicy
    {
        public DistanceLodBand[] bands = new[]
        {
            new DistanceLodBand { maxDistance = 20f, minTickIntervalSeconds = 0.0f, priority = 100 },
            new DistanceLodBand { maxDistance = 45f, minTickIntervalSeconds = 0.1f, priority = 50 },
            new DistanceLodBand { maxDistance = 90f, minTickIntervalSeconds = 0.5f, priority = 10 }
        };

        public float farTickIntervalSeconds = 1.0f;

        public override AgentLodBudget Evaluate(AliveAgentHost host, AliveLodFrameContext frame)
        {
            if (!frame.HasObserver) return AgentLodBudget.FullRate;

            float distSqr = (host.transform.position - frame.ObserverPosition).sqrMagnitude;
            for (int i = 0; i < bands.Length; i++)
            {
                float maxDist = bands[i].maxDistance;
                if (distSqr <= maxDist * maxDist)
                {
                    return new AgentLodBudget(bands[i].minTickIntervalSeconds, bands[i].priority);
                }
            }

            return new AgentLodBudget(farTickIntervalSeconds, priority: 1);
        }
    }

    [Serializable]
    public sealed class CameraFrustumLodPolicy : AliveLodPolicy
    {
        public float agentBoundsRadius = 1.2f;
        public float visibleTickIntervalSeconds = 0.0f;
        public int visiblePriority = 100;
        public float offscreenTickIntervalSeconds = 0.35f;
        public int offscreenPriority = 20;

        public override AgentLodBudget Evaluate(AliveAgentHost host, AliveLodFrameContext frame)
        {
            if (!frame.HasFrustumPlanes) return AgentLodBudget.FullRate;
            var bounds = new Bounds(host.transform.position, Vector3.one * (agentBoundsRadius * 2f));
            bool visible = GeometryUtility.TestPlanesAABB(frame.FrustumPlanes, bounds);
            return visible
                ? new AgentLodBudget(visibleTickIntervalSeconds, visiblePriority)
                : new AgentLodBudget(offscreenTickIntervalSeconds, offscreenPriority);
        }
    }

    [Serializable]
    public sealed class FactBoostLodPolicy : AliveLodPolicy
    {
        public BoolFactRef boostFact = new BoolFactRef();
        public float boostedTickIntervalSeconds = 0.0f;
        public int boostedPriority = 200;
        public float defaultTickIntervalSeconds = 0.5f;
        public int defaultPriority = 10;

        public override AgentLodBudget Evaluate(AliveAgentHost host, AliveLodFrameContext frame)
        {
            if (boostFact != null && boostFact.IsAssigned && host.TryGetFact(boostFact, out bool active) && active)
            {
                return new AgentLodBudget(boostedTickIntervalSeconds, boostedPriority);
            }

            return new AgentLodBudget(defaultTickIntervalSeconds, defaultPriority);
        }
    }

    [Serializable]
    public sealed class CompositeBestLodPolicy : AliveLodPolicy
    {
        [SerializeReference] public List<AliveLodPolicy> policies = new List<AliveLodPolicy>
        {
            new DistanceLodPolicy()
        };

        public override void PrepareFrame(AliveLodFrameContext frame)
        {
            for (int i = 0; i < policies.Count; i++)
            {
                policies[i]?.PrepareFrame(frame);
            }
        }

        public override AgentLodBudget Evaluate(AliveAgentHost host, AliveLodFrameContext frame)
        {
            bool any = false;
            double bestInterval = double.PositiveInfinity;
            int bestPriority = int.MinValue;
            bool allPaused = true;

            for (int i = 0; i < policies.Count; i++)
            {
                var p = policies[i];
                if (p == null) continue;
                var b = p.Evaluate(host, frame);
                any = true;
                if (!b.IsPaused) allPaused = false;
                if (b.MinTickIntervalSeconds < bestInterval) bestInterval = b.MinTickIntervalSeconds;
                if (b.Priority > bestPriority) bestPriority = b.Priority;
            }

            if (!any) return AgentLodBudget.FullRate;
            return allPaused
                ? AgentLodBudget.Paused
                : new AgentLodBudget(bestInterval, bestPriority, isPaused: false);
        }
    }

    /// <summary>
    /// Unity MonoBehaviour driver wrapping Alive.Scheduling.AiLodScheduler
    /// with open [SerializeReference] AliveLodPolicy evaluation, Unity ProfilerMarker instrumentation,
    /// and frame time-slicing.
    /// </summary>
    public sealed class AliveSchedulerBehaviour : MonoBehaviour
    {
        private static readonly ProfilerMarker SchedulerTickMarker = new ProfilerMarker("Alive.Scheduler.Tick");

        [SerializeField] private Transform? observerTarget = null;
        [SerializeField] private Camera? frustumCamera = null;
        [SerializeField] private int maxAgentsPerFrame = 64;
        [SerializeField] private float maxMillisecondsPerFrame = 2.0f;
        [SerializeReference] private AliveLodPolicy? lodPolicy = new DistanceLodPolicy();

        private AiLodScheduler? _scheduler;
        private readonly Dictionary<AgentRuntime, AliveAgentHost> _hostsByRuntime = new Dictionary<AgentRuntime, AliveAgentHost>(64);
        private readonly AliveLodFrameContext _frameContext = new AliveLodFrameContext();

        public AiLodScheduler Scheduler => _scheduler ??= CreateScheduler();
        public SchedulerStats LastStats => _scheduler != null ? _scheduler.LastStats : default;
        public int RegisteredHostCount => _hostsByRuntime.Count;
        public AliveLodPolicy? LodPolicy { get => lodPolicy; set => lodPolicy = value; }
        public Camera? FrustumCamera { get => frustumCamera; set => frustumCamera = value; }

        public Transform? ObserverTarget
        {
            get => observerTarget;
            set => observerTarget = value;
        }

        private void Awake()
        {
            _scheduler ??= CreateScheduler();
        }

        public void RegisterHost(AliveAgentHost host)
        {
            if (host == null || host.Runtime == null) return;
            _hostsByRuntime[host.Runtime] = host;
            Scheduler.Register(host.Runtime);
        }

        public void UnregisterHost(AliveAgentHost host)
        {
            if (host == null || host.Runtime == null) return;
            _hostsByRuntime.Remove(host.Runtime);
            _scheduler?.Unregister(host.Runtime);
        }

        private void Update()
        {
            if (_scheduler == null) return;

            PrepareFrameContext();
            _scheduler.MaxAgentsPerTick = maxAgentsPerFrame > 0 ? maxAgentsPerFrame : int.MaxValue;
            _scheduler.MaxMillisecondsPerTick = maxMillisecondsPerFrame > 0f ? maxMillisecondsPerFrame : double.PositiveInfinity;

            using (SchedulerTickMarker.Auto())
            {
                _scheduler.Tick(Time.timeAsDouble);
            }
        }

        private void PrepareFrameContext()
        {
            var cam = frustumCamera != null ? frustumCamera : Camera.main;
            var obs = observerTarget != null ? observerTarget : (cam != null ? cam.transform : null);

            _frameContext.ObserverTransform = obs;
            _frameContext.HasObserver = obs != null;
            _frameContext.ObserverPosition = obs != null ? obs.position : Vector3.zero;
            _frameContext.ActiveCamera = cam;

            if (cam != null)
            {
                GeometryUtility.CalculateFrustumPlanes(cam, _frameContext.FrustumPlanes);
                _frameContext.HasFrustumPlanes = true;
            }
            else
            {
                _frameContext.HasFrustumPlanes = false;
            }

            lodPolicy?.PrepareFrame(_frameContext);
        }

        private AiLodScheduler CreateScheduler()
        {
            IAgentLodEvaluator evaluator = GetComponent<IAgentLodEvaluator>() ?? new PolicyEvaluator(this);
            return new AiLodScheduler(
                evaluator,
                maxAgentsPerFrame > 0 ? maxAgentsPerFrame : int.MaxValue,
                maxMillisecondsPerFrame > 0f ? maxMillisecondsPerFrame : double.PositiveInfinity);
        }

        private AgentLodBudget EvaluateHostBudget(AgentRuntime runtime)
        {
            if (lodPolicy == null || !_hostsByRuntime.TryGetValue(runtime, out var host) || host == null)
            {
                return AgentLodBudget.FullRate;
            }

            return lodPolicy.Evaluate(host, _frameContext);
        }

        private sealed class PolicyEvaluator : IAgentLodEvaluator
        {
            private readonly AliveSchedulerBehaviour _owner;
            public PolicyEvaluator(AliveSchedulerBehaviour owner) => _owner = owner;
            public AgentLodBudget Evaluate(AgentRuntime agent) => _owner.EvaluateHostBudget(agent);
        }
    }
}
