#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;
using Alive.SpatialQuery;
using UnityEngine;
using UnityEngine.AI;

namespace Alive.Unity.Navigation
{
    /// <summary>
    /// Generates candidate NavMesh points arranged in concentric rings around the agent (or a FactKey&lt;Vector3&gt; anchor).
    /// </summary>
    public sealed class UnityNavMeshRingGenerator : ISpatialGeneratorDefinition<Vector3>
    {
        private readonly float _innerRadius;
        private readonly float _outerRadius;
        private readonly int _rings;
        private readonly int _pointsPerRing;
        private readonly float _sampleMaxDistance;
        private readonly FactKey<Vector3>? _anchorFact;

        public UnityNavMeshRingGenerator(
            float innerRadius,
            float outerRadius,
            int rings = 2,
            int pointsPerRing = 12,
            float sampleMaxDistance = 2.0f,
            FactKey<Vector3>? anchorFact = null)
        {
            _innerRadius = Mathf.Max(0.5f, innerRadius);
            _outerRadius = Mathf.Max(_innerRadius, outerRadius);
            _rings = Mathf.Max(1, rings);
            _pointsPerRing = Mathf.Max(4, pointsPerRing);
            _sampleMaxDistance = Mathf.Max(0.25f, sampleMaxDistance);
            _anchorFact = anchorFact;
        }

        public ISpatialGeneratorInstance<Vector3> Bind(IBindContext context)
        {
            var body = context.Capabilities.Require<IUnityTransformCapability>();
            var anchor = _anchorFact != null ? context.Knowledge.BindRead(_anchorFact) : default;
            return new Instance(body, anchor, _innerRadius, _outerRadius, _rings, _pointsPerRing, _sampleMaxDistance);
        }

        private sealed class Instance : ISpatialGeneratorInstance<Vector3>
        {
            private readonly IUnityTransformCapability _body;
            private readonly FactReader<Vector3> _anchor;
            private readonly float _innerRadius;
            private readonly float _outerRadius;
            private readonly int _rings;
            private readonly int _pointsPerRing;
            private readonly float _sampleMaxDistance;

            public Instance(
                IUnityTransformCapability body,
                FactReader<Vector3> anchor,
                float innerRadius,
                float outerRadius,
                int rings,
                int pointsPerRing,
                float sampleMaxDistance)
            {
                _body = body;
                _anchor = anchor;
                _innerRadius = innerRadius;
                _outerRadius = outerRadius;
                _rings = rings;
                _pointsPerRing = pointsPerRing;
                _sampleMaxDistance = sampleMaxDistance;
            }

            public void Generate(in TickContext tick, IList<Vector3> output)
            {
                Vector3 center = _anchor.IsBound && _anchor.TryGet(out var a) ? a : _body.Position;
                for (int r = 0; r < _rings; r++)
                {
                    float t = _rings == 1 ? 1f : (float)r / (_rings - 1);
                    float radius = Mathf.Lerp(_innerRadius, _outerRadius, t);
                    float step = (Mathf.PI * 2f) / _pointsPerRing;

                    for (int p = 0; p < _pointsPerRing; p++)
                    {
                        float angle = step * p;
                        Vector3 raw = center + new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
                        if (NavMesh.SamplePosition(raw, out var hit, _sampleMaxDistance, NavMesh.AllAreas))
                        {
                            output.Add(hit.position);
                        }
                    }
                }
            }

            public void Dispose() { }
        }
    }

    /// <summary>
    /// Non-alloc Physics line-of-sight SpatialQuery filter against a threat/reference FactKey&lt;Vector3&gt;.
    /// Set requireBlocked=true to find cover points hidden from the threat; false to find clear firing lines.
    /// </summary>
    public sealed class UnityLineOfSightFilter : ISpatialFilterDefinition<Vector3>
    {
        private readonly FactKey<Vector3> _referencePosFact;
        private readonly LayerMask _occlusionMask;
        private readonly bool _requireBlocked;
        private readonly float _eyeHeight;

        public UnityLineOfSightFilter(
            FactKey<Vector3> referencePosFact,
            LayerMask occlusionMask,
            bool requireBlocked,
            float eyeHeight = 1.2f)
        {
            _referencePosFact = referencePosFact ?? throw new ArgumentNullException(nameof(referencePosFact));
            _occlusionMask = occlusionMask;
            _requireBlocked = requireBlocked;
            _eyeHeight = eyeHeight;
        }

        public ISpatialFilterInstance<Vector3> Bind(IBindContext context)
            => new Instance(context.Knowledge.BindRead(_referencePosFact), _occlusionMask, _requireBlocked, _eyeHeight);

        private sealed class Instance : ISpatialFilterInstance<Vector3>
        {
            private readonly FactReader<Vector3> _refPos;
            private readonly LayerMask _mask;
            private readonly bool _requireBlocked;
            private readonly float _eyeHeight;
            private readonly RaycastHit[] _hits = new RaycastHit[2];

            public Instance(FactReader<Vector3> refPos, LayerMask mask, bool requireBlocked, float eyeHeight)
                => (_refPos, _mask, _requireBlocked, _eyeHeight) = (refPos, mask, requireBlocked, eyeHeight);

            public bool Passes(in Vector3 item, in TickContext tick)
            {
                if (!_refPos.TryGet(out var target)) return true;

                Vector3 from = item + Vector3.up * _eyeHeight;
                Vector3 to = target + Vector3.up * _eyeHeight;
                Vector3 delta = to - from;
                float dist = delta.magnitude;
                if (dist < 0.05f) return !_requireBlocked;

                int hitCount = Physics.RaycastNonAlloc(from, delta / dist, _hits, dist, _mask);
                bool blocked = hitCount > 0;
                return _requireBlocked ? blocked : !blocked;
            }

            public void Dispose() { }
        }
    }

    /// <summary>
    /// Scores candidate positions by normalized proximity (preferCloser=true) or distance (preferCloser=false) to a FactKey&lt;Vector3&gt;.
    /// </summary>
    public sealed class UnityDistanceToFactScorer : ISpatialScorerDefinition<Vector3>
    {
        private readonly FactKey<Vector3> _referencePosFact;
        private readonly float _maxDistance;
        private readonly float _weight;
        private readonly bool _preferCloser;
        private readonly string _name;

        public UnityDistanceToFactScorer(
            FactKey<Vector3> referencePosFact,
            float maxDistance,
            float weight = 1f,
            bool preferCloser = true,
            string? name = null)
        {
            _referencePosFact = referencePosFact ?? throw new ArgumentNullException(nameof(referencePosFact));
            _maxDistance = Mathf.Max(0.1f, maxDistance);
            _weight = weight;
            _preferCloser = preferCloser;
            _name = name ?? "distance_to_fact";
        }

        public ISpatialScorerInstance<Vector3> Bind(IBindContext context)
            => new Instance(context.Knowledge.BindRead(_referencePosFact), _maxDistance, _weight, _preferCloser, _name);

        private sealed class Instance : ISpatialScorerInstance<Vector3>
        {
            private readonly FactReader<Vector3> _refPos;
            private readonly float _maxDistance;
            private readonly bool _preferCloser;

            public string Name { get; }
            public float Weight { get; }

            public Instance(FactReader<Vector3> refPos, float maxDistance, float weight, bool preferCloser, string name)
                => (_refPos, _maxDistance, Weight, _preferCloser, Name) = (refPos, maxDistance, weight, preferCloser, name);

            public float Score(in Vector3 item, in TickContext tick)
            {
                if (!_refPos.TryGet(out var target)) return 0f;
                float norm = Mathf.Clamp01(Vector3.Distance(item, target) / _maxDistance);
                return _preferCloser ? (1f - norm) : norm;
            }

            public void Dispose() { }
        }
    }
}
