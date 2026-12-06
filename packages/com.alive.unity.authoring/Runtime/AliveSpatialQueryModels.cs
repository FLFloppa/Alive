#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;
using Alive.SpatialQuery;
using Alive.Unity.Navigation;
using UnityEngine;
using UnityEngine.AI;

namespace Alive.Unity.Authoring
{
    // ==================== ATOMIC OPEN EQS GENERATORS ====================

    /// <summary>
    /// Extensible [SerializeReference] EQS candidate point generator.
    /// Built-in ring/grid generators and custom game generators (cover waypoints, squad anchors, etc.) are 100% equal.
    /// </summary>
    [Serializable]
    public abstract class SpatialGeneratorModel
    {
        public abstract ISpatialGeneratorDefinition<Vector3> Compile();
        public virtual string GetSummary() => GetType().Name.Replace("GeneratorModel", string.Empty);
    }

    [Serializable]
    public sealed class NavMeshRingGeneratorModel : SpatialGeneratorModel
    {
        public Vector3FactRef optionalAnchorFact = new Vector3FactRef();
        public float innerRadius = 3.5f;
        public float outerRadius = 8.5f;
        public int rings = 2;
        public int pointsPerRing = 10;
        public float sampleMaxDistance = 2.5f;

        public override string GetSummary() => $"NavRing {innerRadius:0.#}–{outerRadius:0.#}m";

        public override ISpatialGeneratorDefinition<Vector3> Compile()
            => new UnityNavMeshRingGenerator(
                innerRadius,
                outerRadius,
                rings,
                pointsPerRing,
                sampleMaxDistance,
                optionalAnchorFact.IsAssigned ? optionalAnchorFact.ToFactKey() : null);
    }

    [Serializable]
    public sealed class PlanarRingGeneratorModel : SpatialGeneratorModel
    {
        public Vector3FactRef optionalAnchorFact = new Vector3FactRef();
        [SerializeReference] public AliveSpatialPhysicsProvider? physicsProvider = new Physics3DSpatialProvider();
        public float innerRadius = 3.5f;
        public float outerRadius = 8.5f;
        public int rings = 2;
        public int pointsPerRing = 10;

        public override string GetSummary() => $"Ring {innerRadius:0.#}–{outerRadius:0.#}m";

        public override ISpatialGeneratorDefinition<Vector3> Compile()
            => new Def(
                (physicsProvider ?? new Physics3DSpatialProvider()).CreateBackend(),
                innerRadius,
                outerRadius,
                rings,
                pointsPerRing,
                optionalAnchorFact.IsAssigned ? optionalAnchorFact.ToFactKey() : null);

        private sealed class Def : ISpatialGeneratorDefinition<Vector3>
        {
            private readonly IAliveSpatialPhysics _physics;
            private readonly float _inner;
            private readonly float _outer;
            private readonly int _rings;
            private readonly int _perRing;
            private readonly FactKey<Vector3>? _anchor;

            public Def(IAliveSpatialPhysics physics, float inner, float outer, int rings, int perRing, FactKey<Vector3>? anchor)
                => (_physics, _inner, _outer, _rings, _perRing, _anchor)
                 = (physics, Mathf.Max(0.5f, inner), Mathf.Max(inner, outer), Mathf.Max(1, rings), Mathf.Max(4, perRing), anchor);

            public ISpatialGeneratorInstance<Vector3> Bind(IBindContext context)
                => new Inst(context.Capabilities.Require<IUnityTransformCapability>(), _anchor != null ? context.Knowledge.BindRead(_anchor) : default, _physics, _inner, _outer, _rings, _perRing);

            private sealed class Inst : ISpatialGeneratorInstance<Vector3>
            {
                private readonly IUnityTransformCapability _body;
                private readonly FactReader<Vector3> _anchor;
                private readonly IAliveSpatialPhysics _physics;
                private readonly float _inner;
                private readonly float _outer;
                private readonly int _rings;
                private readonly int _perRing;

                public Inst(IUnityTransformCapability body, FactReader<Vector3> anchor, IAliveSpatialPhysics physics, float inner, float outer, int rings, int perRing)
                    => (_body, _anchor, _physics, _inner, _outer, _rings, _perRing) = (body, anchor, physics, inner, outer, rings, perRing);

                public void Generate(in TickContext tick, IList<Vector3> output)
                {
                    Vector3 center = _anchor.IsBound && _anchor.TryGet(out var a) ? a : _body.Position;
                    for (int r = 0; r < _rings; r++)
                    {
                        float t = _rings == 1 ? 1f : (float)r / (_rings - 1);
                        float rad = Mathf.Lerp(_inner, _outer, t);
                        float step = (Mathf.PI * 2f) / _perRing;
                        for (int p = 0; p < _perRing; p++)
                        {
                            output.Add(_physics.PlanarOffset(center, step * p, rad));
                        }
                    }
                }

                public void Dispose() { }
            }
        }
    }

    [Serializable]
    public sealed class PlanarGridGeneratorModel : SpatialGeneratorModel
    {
        public Vector3FactRef optionalAnchorFact = new Vector3FactRef();
        [SerializeReference] public AliveSpatialPhysicsProvider? physicsProvider = new Physics3DSpatialProvider();
        public float halfExtent = 6.0f;
        public float stepSize = 2.0f;
        public bool snapToNavMesh = true;

        public override string GetSummary() => $"Grid ±{halfExtent:0.#}m";

        public override ISpatialGeneratorDefinition<Vector3> Compile()
            => new Def(
                (physicsProvider ?? new Physics3DSpatialProvider()).CreateBackend(),
                halfExtent,
                stepSize,
                snapToNavMesh,
                optionalAnchorFact.IsAssigned ? optionalAnchorFact.ToFactKey() : null);

        private sealed class Def : ISpatialGeneratorDefinition<Vector3>
        {
            private readonly IAliveSpatialPhysics _physics;
            private readonly float _halfExtent;
            private readonly float _step;
            private readonly bool _snapNav;
            private readonly FactKey<Vector3>? _anchor;

            public Def(IAliveSpatialPhysics physics, float halfExtent, float step, bool snapNav, FactKey<Vector3>? anchor)
                => (_physics, _halfExtent, _step, _snapNav, _anchor)
                 = (physics, Mathf.Max(1f, halfExtent), Mathf.Max(0.5f, step), snapNav, anchor);

            public ISpatialGeneratorInstance<Vector3> Bind(IBindContext context)
                => new Inst(context.Capabilities.Require<IUnityTransformCapability>(), _anchor != null ? context.Knowledge.BindRead(_anchor) : default, _physics, _halfExtent, _step, _snapNav);

            private sealed class Inst : ISpatialGeneratorInstance<Vector3>
            {
                private readonly IUnityTransformCapability _body;
                private readonly FactReader<Vector3> _anchor;
                private readonly IAliveSpatialPhysics _physics;
                private readonly float _halfExtent;
                private readonly float _step;
                private readonly bool _snapNav;

                public Inst(IUnityTransformCapability body, FactReader<Vector3> anchor, IAliveSpatialPhysics physics, float halfExtent, float step, bool snapNav)
                    => (_body, _anchor, _physics, _halfExtent, _step, _snapNav) = (body, anchor, physics, halfExtent, step, snapNav);

                public void Generate(in TickContext tick, IList<Vector3> output)
                {
                    Vector3 center = _anchor.IsBound && _anchor.TryGet(out var a) ? a : _body.Position;
                    int steps = Mathf.Max(1, Mathf.FloorToInt(_halfExtent / _step));
                    for (int x = -steps; x <= steps; x++)
                    {
                        for (int y = -steps; y <= steps; y++)
                        {
                            Vector3 raw = _physics.Is2D
                                ? center + new Vector3(x * _step, y * _step, 0f)
                                : center + new Vector3(x * _step, 0f, y * _step);

                            if (!_physics.Is2D && _snapNav)
                            {
                                if (NavMesh.SamplePosition(raw, out var hit, _step, NavMesh.AllAreas))
                                {
                                    output.Add(hit.position);
                                }
                            }
                            else
                            {
                                output.Add(raw);
                            }
                        }
                    }
                }

                public void Dispose() { }
            }
        }
    }

    // ==================== ATOMIC OPEN EQS FILTERS ====================

    /// <summary>
    /// Extensible [SerializeReference] EQS candidate filter.
    /// </summary>
    [Serializable]
    public abstract class SpatialFilterModel
    {
        public abstract ISpatialFilterDefinition<Vector3>? Compile();
    }

    [Serializable]
    public sealed class LineOfSightSpatialFilterModel : SpatialFilterModel
    {
        public Vector3FactRef referenceTargetFact = new Vector3FactRef();
        [SerializeReference] public AliveSpatialPhysicsProvider? physicsProvider = new Physics3DSpatialProvider();
        public LayerMask occlusionMask = 1 << 0;
        public bool requireBlockedLos = false;
        public float eyeHeight = 1.2f;

        public override ISpatialFilterDefinition<Vector3>? Compile()
            => referenceTargetFact.IsAssigned
                ? new Def((physicsProvider ?? new Physics3DSpatialProvider()).CreateBackend(), referenceTargetFact.ToFactKey(), occlusionMask, requireBlockedLos, eyeHeight)
                : null;

        private sealed class Def : ISpatialFilterDefinition<Vector3>
        {
            private readonly IAliveSpatialPhysics _physics;
            private readonly FactKey<Vector3> _refFact;
            private readonly LayerMask _mask;
            private readonly bool _requireBlocked;
            private readonly float _eyeHeight;

            public Def(IAliveSpatialPhysics physics, FactKey<Vector3> refFact, LayerMask mask, bool requireBlocked, float eyeHeight)
                => (_physics, _refFact, _mask, _requireBlocked, _eyeHeight) = (physics, refFact, mask, requireBlocked, eyeHeight);

            public ISpatialFilterInstance<Vector3> Bind(IBindContext context)
                => new Inst(_physics, context.Knowledge.BindRead(_refFact), _mask, _requireBlocked, _eyeHeight);

            private sealed class Inst : ISpatialFilterInstance<Vector3>
            {
                private readonly IAliveSpatialPhysics _physics;
                private readonly FactReader<Vector3> _refPos;
                private readonly LayerMask _mask;
                private readonly bool _requireBlocked;
                private readonly float _eyeHeight;

                public Inst(IAliveSpatialPhysics physics, FactReader<Vector3> refPos, LayerMask mask, bool requireBlocked, float eyeHeight)
                    => (_physics, _refPos, _mask, _requireBlocked, _eyeHeight) = (physics, refPos, mask, requireBlocked, eyeHeight);

                public bool Passes(in Vector3 item, in TickContext tick)
                {
                    if (!_refPos.TryGet(out var target)) return true;
                    Vector3 from = _physics.ApplyEyeHeight(item, _eyeHeight);
                    Vector3 to = _physics.ApplyEyeHeight(target, _eyeHeight);
                    bool blocked = _physics.IsLineBlocked(from, to, _mask);
                    return _requireBlocked ? blocked : !blocked;
                }

                public void Dispose() { }
            }
        }
    }

    [Serializable]
    public sealed class DistanceRangeSpatialFilterModel : SpatialFilterModel
    {
        public Vector3FactRef referenceTargetFact = new Vector3FactRef();
        public float minDistance = 2.5f;
        public float maxDistance = 12f;

        public override ISpatialFilterDefinition<Vector3>? Compile()
            => referenceTargetFact.IsAssigned
                ? new Def(referenceTargetFact.ToFactKey(), minDistance, maxDistance)
                : null;

        private sealed class Def : ISpatialFilterDefinition<Vector3>
        {
            private readonly FactKey<Vector3> _refFact;
            private readonly float _minSqr;
            private readonly float _maxSqr;

            public Def(FactKey<Vector3> refFact, float minDist, float maxDist)
            {
                _refFact = refFact;
                float mn = Mathf.Max(0f, minDist);
                float mx = Mathf.Max(mn, maxDist);
                _minSqr = mn * mn;
                _maxSqr = mx * mx;
            }

            public ISpatialFilterInstance<Vector3> Bind(IBindContext context)
                => new Inst(context.Knowledge.BindRead(_refFact), _minSqr, _maxSqr);

            private sealed class Inst : ISpatialFilterInstance<Vector3>
            {
                private readonly FactReader<Vector3> _refPos;
                private readonly float _minSqr;
                private readonly float _maxSqr;

                public Inst(FactReader<Vector3> refPos, float minSqr, float maxSqr) => (_refPos, _minSqr, _maxSqr) = (refPos, minSqr, maxSqr);

                public bool Passes(in Vector3 item, in TickContext tick)
                {
                    if (!_refPos.TryGet(out var target)) return true;
                    float d2 = (item - target).sqrMagnitude;
                    return d2 >= _minSqr && d2 <= _maxSqr;
                }

                public void Dispose() { }
            }
        }
    }

    [Serializable]
    public sealed class PathReachableSpatialFilterModel : SpatialFilterModel
    {
        public override ISpatialFilterDefinition<Vector3> Compile() => new Def();

        private sealed class Def : ISpatialFilterDefinition<Vector3>
        {
            public ISpatialFilterInstance<Vector3> Bind(IBindContext context)
            {
                context.Capabilities.TryResolve<IPathfinderCapability>(out var pf);
                return new Inst(context.Capabilities.Require<IUnityTransformCapability>(), pf);
            }

            private sealed class Inst : ISpatialFilterInstance<Vector3>
            {
                private readonly IUnityTransformCapability _body;
                private readonly IPathfinderCapability? _pf;
                private readonly Vector3[] _scratch = new Vector3[32];

                public Inst(IUnityTransformCapability body, IPathfinderCapability? pf) => (_body, _pf) = (body, pf);

                public bool Passes(in Vector3 item, in TickContext tick)
                {
                    if (_pf == null) return true;
                    return _pf.TryCalculatePathNonAlloc(_body.Position, item, _scratch, out int count) && count > 0;
                }

                public void Dispose() { }
            }
        }
    }

    // ==================== ATOMIC OPEN EQS SCORERS ====================

    /// <summary>
    /// Extensible [SerializeReference] EQS candidate scorer.
    /// </summary>
    [Serializable]
    public abstract class SpatialScorerModel
    {
        public abstract ISpatialScorerDefinition<Vector3>? Compile();
    }

    [Serializable]
    public sealed class DistanceToFactScorerModel : SpatialScorerModel
    {
        public Vector3FactRef referenceTargetFact = new Vector3FactRef();
        public float maxDistance = 14f;
        public float weight = 1.5f;
        public bool preferCloser = true;

        public override ISpatialScorerDefinition<Vector3>? Compile()
            => referenceTargetFact.IsAssigned
                ? new UnityDistanceToFactScorer(referenceTargetFact.ToFactKey(), maxDistance, weight, preferCloser)
                : null;
    }

    [Serializable]
    public sealed class ElevationScorerModel : SpatialScorerModel
    {
        public Vector3FactRef referenceTargetFact = new Vector3FactRef();
        public float maxHeightDelta = 4.0f;
        public float weight = 1.0f;
        public bool preferHigher = true;

        public override ISpatialScorerDefinition<Vector3>? Compile()
            => referenceTargetFact.IsAssigned
                ? new Def(referenceTargetFact.ToFactKey(), maxHeightDelta, weight, preferHigher)
                : null;

        private sealed class Def : ISpatialScorerDefinition<Vector3>
        {
            private readonly FactKey<Vector3> _refFact;
            private readonly float _maxDelta;
            private readonly float _weight;
            private readonly bool _preferHigher;

            public Def(FactKey<Vector3> refFact, float maxDelta, float weight, bool preferHigher)
                => (_refFact, _maxDelta, _weight, _preferHigher) = (refFact, Mathf.Max(0.25f, maxDelta), weight, preferHigher);

            public ISpatialScorerInstance<Vector3> Bind(IBindContext context)
                => new Inst(context.Knowledge.BindRead(_refFact), _maxDelta, _weight, _preferHigher);

            private sealed class Inst : ISpatialScorerInstance<Vector3>
            {
                private readonly FactReader<Vector3> _refPos;
                private readonly float _maxDelta;
                private readonly bool _preferHigher;
                public string Name => "elevation";
                public float Weight { get; }

                public Inst(FactReader<Vector3> refPos, float maxDelta, float weight, bool preferHigher)
                    => (_refPos, _maxDelta, Weight, _preferHigher) = (refPos, maxDelta, weight, preferHigher);

                public float Score(in Vector3 item, in TickContext tick)
                {
                    if (!_refPos.TryGet(out var target)) return 0.5f;
                    float norm = Mathf.Clamp01((item.y - target.y + _maxDelta) / (_maxDelta * 2f));
                    return _preferHigher ? norm : (1f - norm);
                }

                public void Dispose() { }
            }
        }
    }

    [Serializable]
    public sealed class FlankAngleScorerModel : SpatialScorerModel
    {
        public Vector3FactRef referenceTargetFact = new Vector3FactRef();
        public float weight = 1.2f;

        public override ISpatialScorerDefinition<Vector3>? Compile()
            => referenceTargetFact.IsAssigned
                ? new Def(referenceTargetFact.ToFactKey(), weight)
                : null;

        private sealed class Def : ISpatialScorerDefinition<Vector3>
        {
            private readonly FactKey<Vector3> _refFact;
            private readonly float _weight;
            public Def(FactKey<Vector3> refFact, float weight) => (_refFact, _weight) = (refFact, weight);

            public ISpatialScorerInstance<Vector3> Bind(IBindContext context)
                => new Inst(context.Capabilities.Require<IUnityTransformCapability>(), context.Knowledge.BindRead(_refFact), _weight);

            private sealed class Inst : ISpatialScorerInstance<Vector3>
            {
                private readonly IUnityTransformCapability _body;
                private readonly FactReader<Vector3> _refPos;
                public string Name => "flank_angle";
                public float Weight { get; }

                public Inst(IUnityTransformCapability body, FactReader<Vector3> refPos, float weight)
                    => (_body, _refPos, Weight) = (body, refPos, weight);

                public float Score(in Vector3 item, in TickContext tick)
                {
                    if (!_refPos.TryGet(out var target)) return 0.5f;
                    Vector3 toAgent = _body.Position - target;
                    Vector3 toCandidate = item - target;
                    toAgent.y = 0f;
                    toCandidate.y = 0f;
                    if (toAgent.sqrMagnitude < 0.01f || toCandidate.sqrMagnitude < 0.01f) return 0.5f;
                    // Prefer perpendicular flanking spots (~90 deg off the direct agent-target line)
                    float dot = Mathf.Abs(Vector3.Dot(toAgent.normalized, toCandidate.normalized));
                    return 1f - dot;
                }

                public void Dispose() { }
            }
        }
    }
}
