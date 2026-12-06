#nullable enable
using System;
using System.Collections.Generic;
using Alive.Navigation;
using UnityEngine;

namespace Alive.Unity.Navigation
{
    [Serializable]
    public sealed class VolumetricOctreeBakedData
    {
        [Serializable]
        public struct SerializedLeaf
        {
            public Vector3 center;
            public float halfSize;
            public int cx;
            public int cy;
            public int cz;
        }

        [Serializable]
        public struct SerializedEdge
        {
            public int from;
            public int to;
        }

        public Bounds worldBounds;
        public float chunkSize = 8f;
        public int maxDepth = 3;
        public List<SerializedLeaf> leaves = new List<SerializedLeaf>();
        public List<SerializedEdge> edges = new List<SerializedEdge>();
    }

    /// <summary>
    /// Adaptive Chunked 3D Sparse Voxel Octree (SVO) Navigation Domain for 3D flying / swimming agents
    /// (drones, harpies, ghosts, fish): collapses wide empty skies into large octree leaves while subdividing
    /// finely around walls, windows, and vents — with 3D SphereCast route smoothing and live InvalidateBounds()!
    /// </summary>
    public sealed class VolumetricOctreeNavDomain : INavigationDomain, IRouteSmootherDomain
    {
        public readonly struct ChunkCoord : IEquatable<ChunkCoord>
        {
            public readonly int X;
            public readonly int Y;
            public readonly int Z;
            public ChunkCoord(int x, int y, int z) => (X, Y, Z) = (x, y, z);
            public bool Equals(ChunkCoord other) => X == other.X && Y == other.Y && Z == other.Z;
            public override bool Equals(object? obj) => obj is ChunkCoord other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(X, Y, Z);
        }

        public struct AirLeafNode
        {
            public Vector3 Center;
            public float HalfSize;
            public NavPose Pose;
            public ChunkCoord Chunk;
            public bool Alive;
        }

        private readonly LayerMask _obstacleMask;
        private readonly NavSurfaceTag _mediumTag;

        private readonly List<AirLeafNode> _nodes = new List<AirLeafNode>(512);
        private readonly List<List<NavEdge>> _edges = new List<List<NavEdge>>(512);
        private readonly Stack<int> _freeNodeIds = new Stack<int>(64);
        private readonly Dictionary<ChunkCoord, List<int>> _chunkNodes = new Dictionary<ChunkCoord, List<int>>();
        private readonly Queue<ChunkCoord> _dirtyChunks = new Queue<ChunkCoord>();
        private readonly HashSet<ChunkCoord> _dirtySet = new HashSet<ChunkCoord>();

        private long _version = 1;

        public NavDomainId Id { get; }
        public long TopologyVersion => _version;
        public Bounds WorldBounds { get; private set; }
        public float ChunkSize { get; private set; }
        public int MaxDepth { get; private set; }
        public int ActiveNodeCount { get; private set; }
        public int PendingDirtyChunks => _dirtyChunks.Count;
        public IReadOnlyList<AirLeafNode> RawNodes => _nodes;

        public event Action<ChunkCoord, Bounds>? ChunkRebuilt;

        public VolumetricOctreeNavDomain(
            NavDomainId id,
            Bounds worldBounds,
            LayerMask obstacleMask,
            float chunkSize = 8f,
            int maxDepth = 3,
            NavSurfaceTag? mediumTag = null)
        {
            Id = id;
            WorldBounds = worldBounds;
            _obstacleMask = obstacleMask;
            ChunkSize = Mathf.Max(2f, chunkSize);
            MaxDepth = Mathf.Clamp(maxDepth, 1, 5);
            _mediumTag = mediumTag ?? new NavSurfaceTag("volume.air");
        }

        public void BuildAllChunks()
        {
            Physics.SyncTransforms();
            ClearAll();
            GetChunkRange(WorldBounds, out var minC, out var maxC);

            for (int cx = minC.X; cx <= maxC.X; cx++)
            for (int cy = minC.Y; cy <= maxC.Y; cy++)
            for (int cz = minC.Z; cz <= maxC.Z; cz++)
            {
                BuildChunkOctree(new ChunkCoord(cx, cy, cz));
            }

            foreach (var kv in _chunkNodes)
            {
                ConnectChunkLeaves(kv.Key);
            }

            _version++;
        }

        public int ProcessDirtyChunks(int maxChunksThisFrame = 2)
        {
            if (_dirtyChunks.Count > 0) Physics.SyncTransforms();
            int rebuilt = 0;
            int limit = Mathf.Max(1, maxChunksThisFrame);
            var rebuiltCoords = new List<ChunkCoord>(limit);

            while (rebuilt < limit && _dirtyChunks.Count > 0)
            {
                var coord = _dirtyChunks.Dequeue();
                _dirtySet.Remove(coord);
                RemoveChunkNodes(coord);
                BuildChunkOctree(coord);
                rebuiltCoords.Add(coord);
                rebuilt++;
            }

            if (rebuiltCoords.Count > 0)
            {
                var toReconnect = new HashSet<ChunkCoord>();
                for (int i = 0; i < rebuiltCoords.Count; i++)
                {
                    var c = rebuiltCoords[i];
                    for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        var nc = new ChunkCoord(c.X + dx, c.Y + dy, c.Z + dz);
                        if (_chunkNodes.ContainsKey(nc)) toReconnect.Add(nc);
                    }
                }

                foreach (var c in toReconnect)
                {
                    ConnectChunkLeaves(c);
                }

                _version++;
                for (int i = 0; i < rebuiltCoords.Count; i++)
                {
                    ChunkRebuilt?.Invoke(rebuiltCoords[i], GetChunkWorldBounds(rebuiltCoords[i]));
                }
            }

            return rebuilt;
        }

        public void InvalidateBounds(in NavBounds bounds)
        {
            var unityBounds = bounds.ToUnity();
            unityBounds.Expand(ChunkSize * 0.25f);
            GetChunkRange(unityBounds, out var minC, out var maxC);

            for (int cx = minC.X; cx <= maxC.X; cx++)
            for (int cy = minC.Y; cy <= maxC.Y; cy++)
            for (int cz = minC.Z; cz <= maxC.Z; cz++)
            {
                var coord = new ChunkCoord(cx, cy, cz);
                if (_dirtySet.Add(coord))
                {
                    _dirtyChunks.Enqueue(coord);
                }
            }

            _version++;
        }

        public bool TrySampleNearest(in NavVec3 position, in NavQueryContext query, float maxRadius, out NavNodeRef node, out NavPose snappedPose)
        {
            Vector3 pos = position.ToUnity();
            float bestDistSq = maxRadius * maxRadius;
            int bestIdx = -1;
            Vector3 bestSnappedPos = pos;

            int span = Mathf.Max(1, Mathf.CeilToInt(maxRadius / ChunkSize));
            var centerChunk = WorldToChunk(pos);

            for (int dx = -span; dx <= span; dx++)
            for (int dy = -span; dy <= span; dy++)
            for (int dz = -span; dz <= span; dz++)
            {
                var cc = new ChunkCoord(centerChunk.X + dx, centerChunk.Y + dy, centerChunk.Z + dz);
                if (!_chunkNodes.TryGetValue(cc, out var list)) continue;

                for (int i = 0; i < list.Count; i++)
                {
                    int idx = list[i];
                    var leaf = _nodes[idx];
                    if (!leaf.Alive || !query.Profile.AcceptsPose(in leaf.Pose)) continue;

                    // Distance from point to leaf's AABB (0 if point is inside this large open-air octant!)
                    Vector3 clamped = new Vector3(
                        Mathf.Clamp(pos.x, leaf.Center.x - leaf.HalfSize, leaf.Center.x + leaf.HalfSize),
                        Mathf.Clamp(pos.y, leaf.Center.y - leaf.HalfSize, leaf.Center.y + leaf.HalfSize),
                        Mathf.Clamp(pos.z, leaf.Center.z - leaf.HalfSize, leaf.Center.z + leaf.HalfSize));
                    float boxDistSq = (pos - clamped).sqrMagnitude;
                    float centerTie = (pos - leaf.Center).sqrMagnitude * 0.001f;
                    float metric = boxDistSq + centerTie;

                    if (boxDistSq <= bestDistSq && (bestIdx < 0 || metric < bestDistSq))
                    {
                        bestDistSq = metric;
                        bestIdx = idx;
                        float inset = Mathf.Min(leaf.HalfSize * 0.25f, Mathf.Max(0.1f, query.Profile.Radius * 0.5f));
                        float safeHalf = Mathf.Max(0f, leaf.HalfSize - inset);
                        Vector3 safePos = new Vector3(
                            Mathf.Clamp(pos.x, leaf.Center.x - safeHalf, leaf.Center.x + safeHalf),
                            Mathf.Clamp(pos.y, leaf.Center.y - safeHalf, leaf.Center.y + safeHalf),
                            Mathf.Clamp(pos.z, leaf.Center.z - safeHalf, leaf.Center.z + safeHalf));
                        bestSnappedPos = Physics.CheckSphere(safePos, Mathf.Max(0.12f, query.Profile.Radius * 0.65f), _obstacleMask, QueryTriggerInteraction.Ignore)
                            ? leaf.Center
                            : safePos;
                    }
                }
            }

            if (bestIdx >= 0)
            {
                node = new NavNodeRef(Id, bestIdx);
                snappedPose = NavPose.Air(bestSnappedPos.ToNav(), _nodes[bestIdx].HalfSize, _mediumTag);
                return true;
            }

            node = NavNodeRef.Invalid;
            snappedPose = default;
            return false;
        }

        public bool TryGetNodePose(int localNodeId, out NavPose pose)
        {
            if ((uint)localNodeId < (uint)_nodes.Count && _nodes[localNodeId].Alive)
            {
                pose = _nodes[localNodeId].Pose;
                return true;
            }

            pose = default;
            return false;
        }

        public void CollectNeighbors(int localNodeId, in NavQueryContext query, IList<NavEdge> output)
        {
            if ((uint)localNodeId >= (uint)_edges.Count || !_nodes[localNodeId].Alive) return;
            var list = _edges[localNodeId];
            for (int i = 0; i < list.Count; i++)
            {
                var edge = list[i];
                if ((uint)edge.Target.LocalNodeId < (uint)_nodes.Count && _nodes[edge.Target.LocalNodeId].Alive)
                {
                    output.Add(edge);
                }
            }
        }

        public float EstimateHeuristic(in NavPose from, in NavPose to, in NavQueryContext query)
            => NavVec3.Distance(in from.Position, in to.Position) / query.Profile.MoveSpeed;

        public bool HasDirectLineOfTravel(in NavPose from, in NavPose to, in NavQueryContext query)
        {
            if (from.HasSurfaceNormal || to.HasSurfaceNormal) return false;
            Vector3 a = from.Position.ToUnity();
            Vector3 b = to.Position.ToUnity();
            Vector3 delta = b - a;
            float dist = delta.magnitude;
            if (dist < 0.01f) return true;

            float radius = Mathf.Max(0.15f, query.Profile.Radius * 0.9f);
            return !Physics.SphereCast(a, radius, delta / dist, out _, dist, _obstacleMask, QueryTriggerInteraction.Ignore);
        }

        public VolumetricOctreeBakedData ExportBakedData()
        {
            var data = new VolumetricOctreeBakedData
            {
                worldBounds = WorldBounds,
                chunkSize = ChunkSize,
                maxDepth = MaxDepth
            };

            var remap = new Dictionary<int, int>(_nodes.Count);
            for (int i = 0; i < _nodes.Count; i++)
            {
                if (!_nodes[i].Alive) continue;
                int compact = data.leaves.Count;
                remap[i] = compact;
                var n = _nodes[i];
                data.leaves.Add(new VolumetricOctreeBakedData.SerializedLeaf
                {
                    center = n.Center,
                    halfSize = n.HalfSize,
                    cx = n.Chunk.X,
                    cy = n.Chunk.Y,
                    cz = n.Chunk.Z
                });
            }

            foreach (var kv in remap)
            {
                var edges = _edges[kv.Key];
                for (int e = 0; e < edges.Count; e++)
                {
                    if (remap.TryGetValue(edges[e].Target.LocalNodeId, out int toCompact))
                    {
                        data.edges.Add(new VolumetricOctreeBakedData.SerializedEdge { from = kv.Value, to = toCompact });
                    }
                }
            }

            return data;
        }

        public void ImportBakedData(VolumetricOctreeBakedData data)
        {
            if (data == null) return;
            ClearAll();
            WorldBounds = data.worldBounds;
            ChunkSize = Mathf.Max(2f, data.chunkSize);
            MaxDepth = Mathf.Clamp(data.maxDepth, 1, 5);

            for (int i = 0; i < data.leaves.Count; i++)
            {
                var sl = data.leaves[i];
                var cc = new ChunkCoord(sl.cx, sl.cy, sl.cz);
                int idx = AllocateLeaf(sl.center, sl.halfSize, cc);
                GetOrCreateChunkList(cc).Add(idx);
            }

            for (int i = 0; i < data.edges.Count; i++)
            {
                var se = data.edges[i];
                if ((uint)se.from < (uint)_edges.Count && (uint)se.to < (uint)_nodes.Count)
                {
                    _edges[se.from].Add(new NavEdge(new NavNodeRef(Id, se.to), -1f));
                }
            }

            _version++;
        }

        // ==================== OCTREE SUBDIVISION & ADJACENCY ====================

        private void BuildChunkOctree(ChunkCoord coord)
        {
            Bounds cb = GetChunkWorldBounds(coord);
            if (!cb.Intersects(WorldBounds)) return;
            var list = GetOrCreateChunkList(coord);
            Subdivide(cb.center, ChunkSize * 0.5f, 0, coord, list);
        }

        private void Subdivide(Vector3 center, float halfSize, int depth, ChunkCoord chunk, List<int> chunkList)
        {
            Vector3 probe = Vector3.one * Mathf.Max(0.05f, halfSize - 0.02f);
            bool blocked = Physics.CheckBox(center, probe, Quaternion.identity, _obstacleMask, QueryTriggerInteraction.Ignore);

            if (!blocked)
            {
                int idx = AllocateLeaf(center, halfSize, chunk);
                chunkList.Add(idx);
                return;
            }

            if (depth >= MaxDepth)
            {
                // Solid obstacle leaf at maximum resolution -> impassable
                return;
            }

            float childHalf = halfSize * 0.5f;
            for (int ox = -1; ox <= 1; ox += 2)
            for (int oy = -1; oy <= 1; oy += 2)
            for (int oz = -1; oz <= 1; oz += 2)
            {
                Vector3 childCenter = center + new Vector3(ox * childHalf, oy * childHalf, oz * childHalf);
                Subdivide(childCenter, childHalf, depth + 1, chunk, chunkList);
            }
        }

        private void ConnectChunkLeaves(ChunkCoord coord)
        {
            if (!_chunkNodes.TryGetValue(coord, out var myLeaves) || myLeaves.Count == 0) return;
            const float eps = 0.06f;

            for (int i = 0; i < myLeaves.Count; i++)
            {
                int aId = myLeaves[i];
                if (!_nodes[aId].Alive) continue;

                var aEdges = _edges[aId];
                aEdges.Clear();
                var a = _nodes[aId];

                for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    var nc = new ChunkCoord(coord.X + dx, coord.Y + dy, coord.Z + dz);
                    if (!_chunkNodes.TryGetValue(nc, out var otherLeaves)) continue;

                    for (int j = 0; j < otherLeaves.Count; j++)
                    {
                        int bId = otherLeaves[j];
                        if (bId == aId || !_nodes[bId].Alive) continue;

                        var b = _nodes[bId];
                        float sumHalf = a.HalfSize + b.HalfSize + eps;
                        float adx = Mathf.Abs(a.Center.x - b.Center.x);
                        float ady = Mathf.Abs(a.Center.y - b.Center.y);
                        float adz = Mathf.Abs(a.Center.z - b.Center.z);

                        // Face-adjacent octree leaves touch on 1 axis and overlap on the other 2 axes
                        if (adx > sumHalf || ady > sumHalf || adz > sumHalf) continue;

                        int touchingAxes = 0;
                        float strictSum = a.HalfSize + b.HalfSize - eps;
                        if (adx >= strictSum) touchingAxes++;
                        if (ady >= strictSum) touchingAxes++;
                        if (adz >= strictSum) touchingAxes++;

                        if (touchingAxes != 1) continue;

                        if (!Physics.Linecast(a.Center, b.Center, _obstacleMask, QueryTriggerInteraction.Ignore))
                        {
                            aEdges.Add(new NavEdge(new NavNodeRef(Id, bId), -1f));
                        }
                    }
                }
            }
        }

        private void RemoveChunkNodes(ChunkCoord coord)
        {
            if (!_chunkNodes.TryGetValue(coord, out var list)) return;
            for (int i = 0; i < list.Count; i++)
            {
                int idx = list[i];
                if (_nodes[idx].Alive)
                {
                    var n = _nodes[idx];
                    n.Alive = false;
                    _nodes[idx] = n;
                    _edges[idx].Clear();
                    _freeNodeIds.Push(idx);
                    ActiveNodeCount--;
                }
            }

            list.Clear();
        }

        private int AllocateLeaf(Vector3 center, float halfSize, ChunkCoord chunk)
        {
            ActiveNodeCount++;
            var pose = NavPose.Air(center.ToNav(), halfSize, _mediumTag);
            var leaf = new AirLeafNode { Center = center, HalfSize = halfSize, Pose = pose, Chunk = chunk, Alive = true };

            if (_freeNodeIds.Count > 0)
            {
                int id = _freeNodeIds.Pop();
                _nodes[id] = leaf;
                _edges[id].Clear();
                return id;
            }

            int newId = _nodes.Count;
            _nodes.Add(leaf);
            _edges.Add(new List<NavEdge>(8));
            return newId;
        }

        private List<int> GetOrCreateChunkList(ChunkCoord c)
        {
            if (!_chunkNodes.TryGetValue(c, out var list))
            {
                list = new List<int>(16);
                _chunkNodes[c] = list;
            }

            return list;
        }

        private ChunkCoord WorldToChunk(Vector3 pos)
            => new ChunkCoord(
                Mathf.FloorToInt((pos.x - WorldBounds.min.x) / ChunkSize),
                Mathf.FloorToInt((pos.y - WorldBounds.min.y) / ChunkSize),
                Mathf.FloorToInt((pos.z - WorldBounds.min.z) / ChunkSize));

        private void GetChunkRange(Bounds bounds, out ChunkCoord minC, out ChunkCoord maxC)
        {
            minC = WorldToChunk(bounds.min);
            maxC = WorldToChunk(bounds.max);
        }

        private Bounds GetChunkWorldBounds(ChunkCoord c)
        {
            Vector3 min = WorldBounds.min + new Vector3(c.X * ChunkSize, c.Y * ChunkSize, c.Z * ChunkSize);
            return new Bounds(min + Vector3.one * (ChunkSize * 0.5f), Vector3.one * ChunkSize);
        }

        private void ClearAll()
        {
            _nodes.Clear();
            _edges.Clear();
            _freeNodeIds.Clear();
            _chunkNodes.Clear();
            _dirtyChunks.Clear();
            _dirtySet.Clear();
            ActiveNodeCount = 0;
        }
    }
}
