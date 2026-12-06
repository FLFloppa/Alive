#nullable enable
using System;
using System.Collections.Generic;
using Alive.Navigation;
using UnityEngine;
using UnityEngine.AI;

namespace Alive.Unity.Navigation
{
    [Serializable]
    public sealed class Grid2DBakedData
    {
        public Bounds worldBounds;
        public float cellSize = 0.75f;
        public float planeZ = 0f;
        public bool emitAsVolumetricAir = true;
        public int width;
        public int height;
        public float[] clearances = Array.Empty<float>();
    }

    /// <summary>
    /// Chunk-invalidatable 2D Navigation Domain backed by Unity Physics2D (XY plane):
    /// ideal for 2D flying enemies (bats, drones, bees in side-scrollers) AND 2D top-down games,
    /// with 8-way non-corner-cutting adjacency, CircleCast route smoothing, and live InvalidateBounds()!
    /// </summary>
    public sealed class Grid2DNavDomain : INavigationDomain, IRouteSmootherDomain
    {
        private readonly LayerMask _obstacleMask;
        private readonly float _minClearance;
        private readonly float _maxClearance;
        private readonly bool _emitAsVolumetricAir;
        private readonly NavSurfaceTag _tag;

        private float[] _clearances = Array.Empty<float>();
        private int _width;
        private int _height;
        private long _version = 1;

        public NavDomainId Id { get; }
        public long TopologyVersion => _version;
        public Bounds WorldBounds { get; private set; }
        public float CellSize { get; private set; }
        public float PlaneZ { get; private set; }
        public int Width => _width;
        public int Height => _height;
        public int WalkableCellCount { get; private set; }

        public Grid2DNavDomain(
            NavDomainId id,
            Bounds worldBounds,
            LayerMask obstacleMask,
            float cellSize = 0.75f,
            float planeZ = 0f,
            float minClearance = 0.2f,
            float maxClearance = 1.2f,
            bool emitAsVolumetricAir = true,
            NavSurfaceTag? tag = null)
        {
            Id = id;
            WorldBounds = worldBounds;
            _obstacleMask = obstacleMask;
            CellSize = Mathf.Max(0.2f, cellSize);
            PlaneZ = planeZ;
            _minClearance = Mathf.Max(0.05f, minClearance);
            _maxClearance = Mathf.Max(_minClearance + 0.1f, maxClearance);
            _emitAsVolumetricAir = emitAsVolumetricAir;
            _tag = tag ?? new NavSurfaceTag(emitAsVolumetricAir ? "volume.air2d" : "surface.2d");
        }

        public void BuildAll()
        {
            _width = Mathf.Max(1, Mathf.CeilToInt(WorldBounds.size.x / CellSize));
            _height = Mathf.Max(1, Mathf.CeilToInt(WorldBounds.size.y / CellSize));
            _clearances = new float[_width * _height];
            WalkableCellCount = 0;

            RebuildRect(0, 0, _width - 1, _height - 1);
            _version++;
        }

        public void InvalidateBounds(in NavBounds bounds)
        {
            if (_clearances.Length == 0) return;
            var ub = bounds.ToUnity();
            ub.Expand(CellSize);
            int minX = Mathf.Clamp(Mathf.FloorToInt((ub.min.x - WorldBounds.min.x) / CellSize), 0, _width - 1);
            int minY = Mathf.Clamp(Mathf.FloorToInt((ub.min.y - WorldBounds.min.y) / CellSize), 0, _height - 1);
            int maxX = Mathf.Clamp(Mathf.FloorToInt((ub.max.x - WorldBounds.min.x) / CellSize), 0, _width - 1);
            int maxY = Mathf.Clamp(Mathf.FloorToInt((ub.max.y - WorldBounds.min.y) / CellSize), 0, _height - 1);
            RebuildRect(minX, minY, maxX, maxY);
            _version++;
        }

        public bool TrySampleNearest(in NavVec3 position, in NavQueryContext query, float maxRadius, out NavNodeRef node, out NavPose snappedPose)
        {
            if (_clearances.Length == 0)
            {
                node = NavNodeRef.Invalid;
                snappedPose = default;
                return false;
            }

            int cx = Mathf.FloorToInt((position.X - WorldBounds.min.x) / CellSize);
            int cy = Mathf.FloorToInt((position.Y - WorldBounds.min.y) / CellSize);
            int radiusCells = Mathf.Max(1, Mathf.CeilToInt(maxRadius / CellSize));

            int minX = Mathf.Clamp(cx - radiusCells, 0, _width - 1);
            int maxX = Mathf.Clamp(cx + radiusCells, 0, _width - 1);
            int minY = Mathf.Clamp(cy - radiusCells, 0, _height - 1);
            int maxY = Mathf.Clamp(cy + radiusCells, 0, _height - 1);

            float bestSq = maxRadius * maxRadius;
            int bestIdx = -1;
            NavPose bestPose = default;

            for (int y = minY; y <= maxY; y++)
            for (int x = minX; x <= maxX; x++)
            {
                int idx = y * _width + x;
                float c = _clearances[idx];
                if (c <= 0f) continue;

                var pose = CellToPose(x, y, c);
                if (!query.Profile.AcceptsPose(in pose)) continue;

                float dSq = NavVec3.DistanceSquared(in position, in pose.Position);
                if (dSq <= bestSq)
                {
                    bestSq = dSq;
                    bestIdx = idx;
                    bestPose = pose;
                }
            }

            if (bestIdx >= 0)
            {
                node = new NavNodeRef(Id, bestIdx);
                snappedPose = bestPose;
                return true;
            }

            node = NavNodeRef.Invalid;
            snappedPose = default;
            return false;
        }

        public bool TryGetNodePose(int localNodeId, out NavPose pose)
        {
            if ((uint)localNodeId < (uint)_clearances.Length && _clearances[localNodeId] > 0f)
            {
                int x = localNodeId % _width;
                int y = localNodeId / _width;
                pose = CellToPose(x, y, _clearances[localNodeId]);
                return true;
            }

            pose = default;
            return false;
        }

        public void CollectNeighbors(int localNodeId, in NavQueryContext query, IList<NavEdge> output)
        {
            if ((uint)localNodeId >= (uint)_clearances.Length || _clearances[localNodeId] <= 0f) return;
            int x = localNodeId % _width;
            int y = localNodeId / _width;

            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                int nx = x + dx;
                int ny = y + dy;
                if ((uint)nx >= (uint)_width || (uint)ny >= (uint)_height) continue;

                int nIdx = ny * _width + nx;
                if (_clearances[nIdx] < query.Profile.Radius) continue;

                // Prevent diagonal corner cutting around solid 2D walls
                if (dx != 0 && dy != 0)
                {
                    if (_clearances[y * _width + nx] <= 0f || _clearances[ny * _width + x] <= 0f) continue;
                }

                output.Add(new NavEdge(new NavNodeRef(Id, nIdx), -1f));
            }
        }

        public float EstimateHeuristic(in NavPose from, in NavPose to, in NavQueryContext query)
            => NavVec3.Distance(in from.Position, in to.Position) / query.Profile.MoveSpeed;

        public bool HasDirectLineOfTravel(in NavPose from, in NavPose to, in NavQueryContext query)
        {
            Vector2 a = new Vector2(from.Position.X, from.Position.Y);
            Vector2 b = new Vector2(to.Position.X, to.Position.Y);
            Vector2 delta = b - a;
            float dist = delta.magnitude;
            if (dist < 0.01f) return true;

            var hit = Physics2D.CircleCast(a, Mathf.Max(0.1f, query.Profile.Radius * 0.9f), delta / dist, dist, _obstacleMask);
            return hit.collider == null;
        }

        public Grid2DBakedData ExportBakedData() => new Grid2DBakedData
        {
            worldBounds = WorldBounds,
            cellSize = CellSize,
            planeZ = PlaneZ,
            emitAsVolumetricAir = _emitAsVolumetricAir,
            width = _width,
            height = _height,
            clearances = (float[])_clearances.Clone()
        };

        public void ImportBakedData(Grid2DBakedData data)
        {
            if (data == null || data.clearances == null) return;
            WorldBounds = data.worldBounds;
            CellSize = Mathf.Max(0.2f, data.cellSize);
            PlaneZ = data.planeZ;
            _width = Mathf.Max(1, data.width);
            _height = Mathf.Max(1, data.height);
            _clearances = (float[])data.clearances.Clone();

            int count = 0;
            for (int i = 0; i < _clearances.Length; i++) if (_clearances[i] > 0f) count++;
            WalkableCellCount = count;
            _version++;
        }

        public Vector3 GetCellWorldCenter(int x, int y)
            => new Vector3(
                WorldBounds.min.x + (x + 0.5f) * CellSize,
                WorldBounds.min.y + (y + 0.5f) * CellSize,
                PlaneZ);

        public float GetCellClearance(int x, int y)
            => (uint)x < (uint)_width && (uint)y < (uint)_height ? _clearances[y * _width + x] : 0f;

        private NavPose CellToPose(int x, int y, float clearance)
        {
            var pos = GetCellWorldCenter(x, y).ToNav();
            return _emitAsVolumetricAir
                ? NavPose.Air(in pos, clearance, _tag)
                : new NavPose(in pos, new NavVec3(0f, 0f, -1f), clearance, _tag);
        }

        private void RebuildRect(int minX, int minY, int maxX, int maxY)
        {
            for (int y = minY; y <= maxY; y++)
            for (int x = minX; x <= maxX; x++)
            {
                int idx = y * _width + x;
                bool wasWalkable = _clearances[idx] > 0f;
                Vector2 center = new Vector2(
                    WorldBounds.min.x + (x + 0.5f) * CellSize,
                    WorldBounds.min.y + (y + 0.5f) * CellSize);

                float c = MeasureClearance2D(center);
                _clearances[idx] = c;

                if (wasWalkable && c <= 0f) WalkableCellCount--;
                else if (!wasWalkable && c > 0f) WalkableCellCount++;
            }
        }

        private float MeasureClearance2D(Vector2 center)
        {
            if (Physics2D.OverlapCircle(center, _minClearance, _obstacleMask) != null)
            {
                return 0f;
            }

            float step = (_maxClearance - _minClearance) / 3f;
            float best = _minClearance;
            for (int s = 1; s <= 3; s++)
            {
                float r = _minClearance + step * s;
                if (Physics2D.OverlapCircle(center, r, _obstacleMask) != null) break;
                best = r;
            }

            return best;
        }
    }

    /// <summary>
    /// Pluggable Unity NavMesh adapter domain so existing baked Unity NavMesh floors seamlessly
    /// participate alongside 3D Wall/Ceiling Surface Voxel, 3D SVO Air, and Smart Traversal Links!
    /// </summary>
    public sealed class UnityNavMeshNavDomain : INavigationDomain
    {
        private readonly List<NavPose> _nodes = new List<NavPose>(256);
        private readonly List<List<NavEdge>> _edges = new List<List<NavEdge>>(256);
        private readonly int _areaMask;
        private readonly float _sampleSpacing;
        private long _version = 1;

        public NavDomainId Id { get; }
        public long TopologyVersion => _version;
        public int NodeCount => _nodes.Count;

        public UnityNavMeshNavDomain(NavDomainId id, int areaMask = NavMesh.AllAreas, float sampleSpacing = 2.0f)
        {
            Id = id;
            _areaMask = areaMask;
            _sampleSpacing = Mathf.Max(0.5f, sampleSpacing);
        }

        /// <summary>
        /// Projects Unity's baked NavMesh triangulation into domain nodes so Smart Traversal Links
        /// (elevators, doors, parkour, Surface <-> Air) can attach directly to NavMesh regions!
        /// </summary>
        public void BuildFromBakedNavMesh()
        {
            _nodes.Clear();
            _edges.Clear();

            var tri = NavMesh.CalculateTriangulation();
            if (tri.vertices == null || tri.indices == null || tri.indices.Length < 3)
            {
                _version++;
                return;
            }

            float mergeDistSq = (_sampleSpacing * 0.5f) * (_sampleSpacing * 0.5f);
            int triCount = tri.indices.Length / 3;

            for (int t = 0; t < triCount; t++)
            {
                Vector3 v0 = tri.vertices[tri.indices[t * 3]];
                Vector3 v1 = tri.vertices[tri.indices[t * 3 + 1]];
                Vector3 v2 = tri.vertices[tri.indices[t * 3 + 2]];
                Vector3 centroid = (v0 + v1 + v2) / 3f;

                bool dup = false;
                for (int k = 0; k < _nodes.Count; k++)
                {
                    if ((_nodes[k].Position.ToUnity() - centroid).sqrMagnitude < mergeDistSq)
                    {
                        dup = true;
                        break;
                    }
                }

                if (!dup)
                {
                    _nodes.Add(NavPose.Floor(centroid.ToNav(), clearance: 1.0f));
                    _edges.Add(new List<NavEdge>(6));
                }
            }

            float maxLinkSq = (_sampleSpacing * 2.2f) * (_sampleSpacing * 2.2f);
            for (int i = 0; i < _nodes.Count; i++)
            {
                Vector3 a = _nodes[i].Position.ToUnity();
                for (int j = i + 1; j < _nodes.Count; j++)
                {
                    Vector3 b = _nodes[j].Position.ToUnity();
                    if ((b - a).sqrMagnitude > maxLinkSq) continue;
                    if (!NavMesh.Raycast(a, b, out _, _areaMask))
                    {
                        _edges[i].Add(new NavEdge(new NavNodeRef(Id, j), -1f));
                        _edges[j].Add(new NavEdge(new NavNodeRef(Id, i), -1f));
                    }
                }
            }

            _version++;
        }

        public bool TrySampleNearest(in NavVec3 position, in NavQueryContext query, float maxRadius, out NavNodeRef node, out NavPose snappedPose)
        {
            if (_nodes.Count == 0)
            {
                node = NavNodeRef.Invalid;
                snappedPose = default;
                return false;
            }

            Vector3 queryPos = position.ToUnity();
            if (NavMesh.SamplePosition(queryPos, out var hit, maxRadius, _areaMask))
            {
                queryPos = hit.position;
            }

            float bestSq = (maxRadius * 1.5f) * (maxRadius * 1.5f);
            int bestIdx = -1;
            for (int i = 0; i < _nodes.Count; i++)
            {
                var p = _nodes[i];
                if (!query.Profile.AcceptsPose(in p)) continue;
                float dSq = (_nodes[i].Position.ToUnity() - queryPos).sqrMagnitude;
                if (dSq <= bestSq)
                {
                    bestSq = dSq;
                    bestIdx = i;
                }
            }

            if (bestIdx >= 0)
            {
                node = new NavNodeRef(Id, bestIdx);
                snappedPose = _nodes[bestIdx];
                return true;
            }

            node = NavNodeRef.Invalid;
            snappedPose = default;
            return false;
        }

        public bool TryGetNodePose(int localNodeId, out NavPose pose)
        {
            if ((uint)localNodeId < (uint)_nodes.Count)
            {
                pose = _nodes[localNodeId];
                return true;
            }

            pose = default;
            return false;
        }

        public void CollectNeighbors(int localNodeId, in NavQueryContext query, IList<NavEdge> output)
        {
            if ((uint)localNodeId >= (uint)_edges.Count) return;
            var list = _edges[localNodeId];
            for (int i = 0; i < list.Count; i++) output.Add(list[i]);
        }

        public float EstimateHeuristic(in NavPose from, in NavPose to, in NavQueryContext query)
            => NavVec3.Distance(in from.Position, in to.Position) / query.Profile.MoveSpeed;

        public void InvalidateBounds(in NavBounds bounds) => _version++;
    }
}
