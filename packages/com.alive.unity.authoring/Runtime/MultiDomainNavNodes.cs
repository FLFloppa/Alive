#nullable enable
using System;
using Alive.Composition;
using Alive.Core;
using Alive.Navigation;
using Alive.Unity.Navigation;
using UnityEngine;

namespace Alive.Unity.Authoring
{
    /// <summary>
    /// Navigates toward a <see cref="Vector3FactRef"/> destination across 6-DOF surfaces, 3D air,
    /// 2D grids, and smart traversal links (elevators, parkour jumps, destructible barriers).
    /// </summary>
    [Serializable]
    [AliveNode("Movement/Navigate (Multi-Domain)", Badge = "NAV", AccentHex = "#34D9B0", Tooltip = "Plans and follows a route across 3D surfaces, air, 2D grids, and traversal links.")]
    public sealed class NavigateToFactNodeModel : ActivityNodeModel
    {
        public Vector3FactRef destinationFact = new Vector3FactRef();
        public float speedOverride = 0f;
        public float arrivalRadius = 0.55f;
        public float sampleRadius = 4.5f;
        public float intentPriority = 35f;
        public int maxExpansionsPerTick = 256;
        public bool completeOnArrival = true;

        public override string GetEditorSummary()
            => $"🧭 → {destinationFact.ShortLabel}";

        public override IActivityDefinition Compile()
            => new BridgeDef(
                NodeId,
                destinationFact.ToFactKey(),
                speedOverride,
                arrivalRadius,
                intentPriority,
                sampleRadius,
                maxExpansionsPerTick,
                completeOnArrival);

        private sealed class BridgeDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly FactKey<Vector3> _unityDestKey;
            private readonly FactKey<NavVec3> _navDestKey;
            private readonly NavigateAlongRouteDefinition _inner;

            public BridgeDef(
                NodeId id,
                FactKey<Vector3> unityDestKey,
                float speedOverride,
                float arrivalRadius,
                float priority,
                float sampleRadius,
                int maxExpansionsPerTick,
                bool completeOnArrival)
            {
                Id = id;
                _unityDestKey = unityDestKey;
                _navDestKey = new FactKey<NavVec3>($"alive.nav.bridge.{id.Value}");
                _inner = new NavigateAlongRouteDefinition(
                    $"{id.Value}_route",
                    _navDestKey,
                    speedOverride,
                    arrivalRadius,
                    priority,
                    sampleRadius,
                    maxExpansionsPerTick,
                    completeOnArrival);
            }

            public IActivityInstance Bind(IBindContext context)
            {
                var childScope = context.Knowledge.CreateChild(Id.Value);
                var srcReader = context.Knowledge.BindRead(_unityDestKey);
                var dstWriter = childScope.BindWrite(_navDestKey);
                var innerInst = context.BindChild(_inner, childScope);
                return new Inst(context.CurrentPath, childScope, srcReader, dstWriter, innerInst);
            }

            private sealed class Inst : ActivityInstanceBase, IActivityHierarchy
            {
                private readonly IKnowledgeScope _scope;
                private readonly FactReader<Vector3> _src;
                private readonly FactWriter<NavVec3> _dst;
                private readonly IActivityInstance _inner;

                public int ChildCount => 1;
                public IActivityInstance GetChild(int index) => _inner;

                public Inst(NodePath p, IKnowledgeScope scope, FactReader<Vector3> src, FactWriter<NavVec3> dst, IActivityInstance inner)
                    : base(p) => (_scope, _src, _dst, _inner) = (scope, src, dst, inner);

                private void MirrorDestination()
                {
                    if (_src.TryGet(out var v)) _dst.Set(v.ToNav());
                    else _dst.Clear();
                }

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    MirrorDestination();
                    return _inner.Enter(in tick);
                }

                protected override ActivityStatus OnTick(in TickContext tick)
                {
                    MirrorDestination();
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
                    _scope.Dispose();
                }
            }
        }
    }

    /// <summary>
    /// Samples a random valid point from the navigation world matching the agent's movement profile
    /// (floor, walls/ceilings, 3D air, or 2D plane) and stores it in a fact.
    /// </summary>
    [Serializable]
    [AliveNode("Movement/Sample Nav Point", Badge = "POINT", AccentHex = "#3BC9DB", Tooltip = "Picks a random reachable point matching the agent's navigation profile and writes it to a fact.")]
    public sealed class SampleNavDomainPointNodeModel : AliveActionNodeModel<SampleNavDomainPointNodeModel.State>
    {
        public Vector3FactRef optionalAnchorFact = new Vector3FactRef();
        public Vector3FactRef outputPointFact = new Vector3FactRef();
        public float minRadius = 3f;
        public float maxRadius = 10f;
        public float verticalSpan = 4f;
        public bool sample2DXY = false;
        public int maxAttempts = 6;

        public override string GetEditorSummary()
            => $"⌖ {minRadius:0.#}–{maxRadius:0.#}m → {outputPointFact.ShortLabel}";

        public struct State
        {
            public INavigationWorld World;
            public NavigationAgentProfile Profile;
            public INavigationBodyCapability Body;
            public IKnowledgeScope Knowledge;
            public ICapabilityResolver Caps;
            public FactReader<Vector3>? Anchor;
            public FactWriter<Vector3> Output;
        }

        protected override State OnBind(IBindContext ctx) => new State
        {
            World = ctx.Capabilities.Require<INavigationWorld>(),
            Profile = ctx.Capabilities.Require<NavigationAgentProfile>(),
            Body = ctx.Capabilities.Require<INavigationBodyCapability>(),
            Knowledge = ctx.Knowledge,
            Caps = ctx.Capabilities,
            Anchor = optionalAnchorFact.IsAssigned ? ctx.Knowledge.BindRead(optionalAnchorFact.ToFactKey()) : (FactReader<Vector3>?)null,
            Output = ctx.Knowledge.BindWrite(outputPointFact.ToFactKey())
        };

        protected override ActivityStatus OnTick(ref State s, NodePath path, in TickContext tick)
        {
            Vector3 center = s.Anchor.HasValue && s.Anchor.Value.TryGet(out var a) ? a : s.Body.Position.ToUnity();
            var time = tick.Time;
            var query = new NavQueryContext(tick.AgentId, s.Profile, s.Knowledge, s.Caps, in time);
            int attempts = Mathf.Max(1, maxAttempts);

            for (int i = 0; i < attempts; i++)
            {
                float angle = tick.Random.NextFloat() * Mathf.PI * 2f;
                float r = Mathf.Lerp(Mathf.Max(0.5f, minRadius), Mathf.Max(minRadius, maxRadius), tick.Random.NextFloat());
                Vector3 candidate;

                if (sample2DXY)
                {
                    candidate = center + new Vector3(Mathf.Cos(angle) * r, Mathf.Sin(angle) * r, 0f);
                }
                else
                {
                    float yOff = (tick.Random.NextFloat() * 2f - 1f) * verticalSpan;
                    candidate = center + new Vector3(Mathf.Cos(angle) * r, yOff, Mathf.Sin(angle) * r);
                }

                if (s.World.TrySampleNearest(candidate.ToNav(), in query, Mathf.Max(3f, maxRadius * 0.5f), out _, out var pose))
                {
                    s.Output.Set(pose.Position.ToUnity());
                    return ActivityStatus.Succeeded();
                }
            }

            return ActivityStatus.Failed(new OutcomeTag("navigation.sample_failed"));
        }
    }

    /// <summary>
    /// Open Condition checking whether a Vector3FactRef destination is reachable via Alive.Navigation
    /// (optionally bounded by maxAllowedCostSeconds — e.g. skip target if route takes > 12 seconds).
    /// </summary>
    [Serializable]
    public sealed class CheckRouteReachableConditionModel : ConditionNodeModel
    {
        public Vector3FactRef destinationFact = new Vector3FactRef();
        public float maxAllowedCostSeconds = 0f;
        public float sampleRadius = 4f;

        public override string GetSummary()
            => maxAllowedCostSeconds > 0f
                ? $"Route→{destinationFact.ShortLabel} ≤ {maxAllowedCostSeconds:0.#}s"
                : $"Route→{destinationFact.ShortLabel}";

        public override IConditionDefinition Compile()
            => new Def(destinationFact.ToFactKey(), maxAllowedCostSeconds, sampleRadius);

        private sealed class Def : IConditionDefinition
        {
            private readonly FactKey<Vector3> _destKey;
            private readonly float _maxCost;
            private readonly float _sampleRadius;

            public Def(FactKey<Vector3> destKey, float maxCost, float sampleRadius)
                => (_destKey, _maxCost, _sampleRadius) = (destKey, maxCost, sampleRadius);

            public IConditionInstance Bind(IBindContext context)
            {
                context.Capabilities.TryResolve<INavigationPlanner>(out var planner);
                context.Capabilities.TryResolve<ITraversalPreconditionResolver>(out var precond);
                return new Inst(
                    context.Capabilities.Require<INavigationWorld>(),
                    planner ?? new BudgetedNavigationPlanner(),
                    context.Capabilities.Require<NavigationAgentProfile>(),
                    context.Capabilities.Require<INavigationBodyCapability>(),
                    context.Knowledge,
                    context.Capabilities,
                    context.Knowledge.BindRead(_destKey),
                    precond,
                    _maxCost,
                    _sampleRadius);
            }

            private sealed class Inst : IConditionInstance
            {
                private readonly INavigationWorld _world;
                private readonly INavigationPlanner _planner;
                private readonly NavigationAgentProfile _profile;
                private readonly INavigationBodyCapability _body;
                private readonly IKnowledgeScope _knowledge;
                private readonly ICapabilityResolver _caps;
                private readonly FactReader<Vector3> _dest;
                private readonly ITraversalPreconditionResolver? _precond;
                private readonly float _maxCost;
                private readonly float _sampleRadius;
                private readonly NavigationRoute _route = new NavigationRoute();

                public Inst(INavigationWorld world, INavigationPlanner planner, NavigationAgentProfile profile,
                    INavigationBodyCapability body, IKnowledgeScope knowledge, ICapabilityResolver caps,
                    FactReader<Vector3> dest, ITraversalPreconditionResolver? precond, float maxCost, float sampleRadius)
                    => (_world, _planner, _profile, _body, _knowledge, _caps, _dest, _precond, _maxCost, _sampleRadius)
                     = (world, planner, profile, body, knowledge, caps, dest, precond, maxCost, sampleRadius);

                public bool Evaluate(in TickContext tick)
                {
                    if (!_dest.TryGet(out var target)) return false;
                    var time = tick.Time;
                    var query = new NavQueryContext(tick.AgentId, _profile, _knowledge, _caps, in time, _precond);
                    if (!_planner.TryPlanRoute(_world, _body.Position, target.ToNav(), in query, _route, _sampleRadius, 2048))
                    {
                        return false;
                    }

                    return _maxCost <= 0f || _route.TotalEstimatedCost <= _maxCost;
                }

                public void Dispose() => _route.Clear();
            }
        }
    }
}
