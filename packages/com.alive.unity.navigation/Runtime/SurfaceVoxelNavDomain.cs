#nullable enable
using System;
using System.Collections.Generic;
using Alive.Navigation;
using UnityEngine;

namespace Alive.Unity.Navigation
{
    /// <summary>
    /// Serializable compact baked snapshot for a single SurfaceVoxelNavDomain so levels load instantly
    /// from an AliveNavWorldDataAsset while still supporting live InvalidateBounds() chunk rebuilds!
    /// </summary>
    [Serializable]
    public sealed class SurfaceVoxelBakedData
    {
        [Serializable]
        public struct SerializedNode
        {
            public Vector3 position;
            public Vector3 normal;
            public float clearance;
            public string surfaceTag;
            public int cx;
            public int cy;
            public int cz;
        }

        [Serializable]
        public struct SerializedEdge
        {
            public int from;
            public int to;
            public float cost;
        }

        public Bounds worldBounds;
        public float cellSize = 0.8f;
        public int chunkCells = 8;
        public List<SerializedNode> nodes = new List<SerializedNode>();
        public List<SerializedEdge> edges = new List<SerializedEdge>();
    }

    /// <summary>
    /// Chunked 3D Surface Voxel / Point-Normal Navigation Domain:
    /// samples floors, walls, ceilings, columns, and slopes into (Position, Normal, Clearance, SurfaceTag) nodes,
    /// stitches smooth transitions plus 90-degree inner and outer corners, supports surface string-pulling smoothing,
    /// and rebuilds only affected chunks on runtime InvalidateBounds() (e.g. destructible walls!).
    /// </summary>
    public sealed class SurfaceVoxelNavDomain : INavigationDomain, IRouteSmootherDomain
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

        public struct SurfaceNode
        {
            public NavPose Pose;
            public ChunkCoord Chunk;
            public bool Alive;
        }

        private static readonly Vector3[] SixDirs =
        {
            Vector3.down,
            Vector3.up,
            Vector3.left,
            Vector3.right,
            Vector3.back,
            Vector3.forward
        };

        private readonly LayerMask _geometryMask;
        private readonly float _surfaceOffset;
        private readonly float _minClearanceProbe;
        private readonly float _maxClearanceProbe;
        private readonly bool _allowWallAndCeiling;

        private readonly List<SurfaceNode> _nodes = new List<SurfaceNode>(512);
        private readonly List<List<NavEdge>> _edges = new List<List<NavEdge>>(512);
        private readonly Stack<int> _freeNodeIds = new Stack<int>(64);
        private readonly Dictionary<ChunkCoord, List<int>> _chunkNodes = new Dictionary<ChunkCoord, List<int>>();
        private readonly Queue<ChunkCoord> _dirtyChunks = new Queue<ChunkCoord>();
        private readonly HashSet<ChunkCoord> _dirtyChunkSet = new HashSet<ChunkCoord>();
        private readonly Collider[] _overlapScratch = new Collider[8];

        private long _version = 1;

        public NavDomainId Id { get; }
        public long TopologyVersion => _version;
        public Bounds WorldBounds { get; private set; }
        public float CellSize { get; private set; }
        public int ChunkCells { get; private set; }
        public int ActiveNodeCount { get; private set; }
        public int PendingDirtyChunks => _dirtyChunks.Count;
        public IReadOnlyList<SurfaceNode> RawNodes => _nodes;

        public event Action<ChunkCoord, Bounds>? ChunkRebuilt;

        public SurfaceVoxelNavDomain(
            NavDomainId id,
            Bounds worldBounds,
            LayerMask geometryMask,
            float cellSize = 0.85f,
            int chunkCells = 8,
            float surfaceOffset = 0.12f,
            float minClearanceProbe = 0.25f,
            float maxClearanceProbe = 1.2f,
            bool allowWallAndCeiling = true)
        {
            Id = id;
            WorldBounds = worldBounds;
            _geometryMask = geometryMask;
            CellSize = Mathf.Max(0.25f, cellSize);
            ChunkCells = Mathf.Clamp(chunkCells, 4, 24);
            _surfaceOffset = Mathf.Max(0.02f, surfaceOffset);
            _minClearanceProbe = Mathf.Max(0.1f, minClearanceProbe);
            _maxClearanceProbe = Mathf.Max(_minClearanceProbe + 0.1f, maxClearanceProbe);
            _allowWallAndCeiling = allowWallAndCeiling;
        }

        public float ChunkWorldSize => CellSize * ChunkCells;

        /// <summary>
        /// Full synchronous bake of all chunks inside WorldBounds (used by Editor Bake button or initial runtime setup).
        /// </summary>
        public void BuildAllChunks()
        {
            Physics.SyncTransforms();
            ClearAll();
            GetChunkRange(WorldBounds, out var minC, out var maxC);

            for (int cx = minC.X; cx <= maxC.X; cx++)
            {
                for (int cy = minC.Y; cy <= maxC.Y; cy++)
                {
                    for (int cz = minC.Z; cz <= maxC.Z; cz++)
                    {
                        SampleChunkNodes(new ChunkCoord(cx, cy, cz));
                    }
                }
            }

            foreach (var kv in _chunkNodes)
            {
                ConnectChunkNodes(kv.Key);
            }

            _version++;
        }

        /// <summary>
        /// Time-sliced runtime chunk rebuilder: processes at most maxChunksThisFrame invalidated chunks
        /// (e.g. after a wall is blown up via InvalidateBounds) without frame spikes!
        /// </summary>
        public int ProcessDirtyChunks(int maxChunksThisFrame = 2)
        {
            if (_dirtyChunks.Count > 0) Physics.SyncTransforms();
            int rebuilt = 0;
            int limit = Mathf.Max(1, maxChunksThisFrame);
            var rebuiltCoords = new List<ChunkCoord>(limit);

            while (rebuilt < limit && _dirtyChunks.Count > 0)
            {
                var coord = _dirtyChunks.Dequeue();
                _dirtyChunkSet.Remove(coord);
                RemoveChunkNodes(coord);
                SampleChunkNodes(coord);
                rebuiltCoords.Add(coord);
                rebuilt++;
            }

            if (rebuiltCoords.Count > 0)
            {
                // Reconnect rebuilt chunks and their 26 immediate neighbor chunks cleanly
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
                    ConnectChunkNodes(c);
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
            unityBounds.Expand(CellSize * 1.5f);
            GetChunkRange(unityBounds, out var minC, out var maxC);

            for (int cx = minC.X; cx <= maxC.X; cx++)
            {
                for (int cy = minC.Y; cy <= maxC.Y; cy++)
                {
                    for (int cz = minC.Z; cz <= maxC.Z; cz++)
                    {
                        var coord = new ChunkCoord(cx, cy, cz);
                        if (_dirtyChunkSet.Add(coord))
                        {
                            _dirtyChunks.Enqueue(coord);
                        }
                    }
                }
            }

            _version++;
        }

        public bool TrySampleNearest(in NavVec3 position, in NavQueryContext query, float maxRadius, out NavNodeRef node, out NavPose snappedPose)
        {
            Vector3 pos = position.ToUnity();
            float bestDistSq = maxRadius * maxRadius;
            int bestIdx = -1;

            int chunkSpan = Mathf.Max(1, Mathf.CeilToInt(maxRadius / ChunkWorldSize));
            var centerChunk = WorldToChunk(pos);

            for (int dx = -chunkSpan; dx <= chunkSpan; dx++)
            {
                for (int dy = -chunkSpan; dy <= chunkSpan; dy++)
                {
                    for (int dz = -chunkSpan; dz <= chunkSpan; dz++)
                    {
                        var cc = new ChunkCoord(centerChunk.X + dx, centerChunk.Y + dy, centerChunk.Z + dz);
                        if (!_chunkNodes.TryGetValue(cc, out var list)) continue;

                        for (int i = 0; i < list.Count; i++)
                        {
                            int idx = list[i];
                            var n = _nodes[idx];
                            if (!n.Alive || !query.Profile.AcceptsPose(in n.Pose)) continue;

                            float dSq = NavVec3.DistanceSquared(in position, in n.Pose.Position);
                            if (dSq <= bestDistSq)
                            {
                                bestDistSq = dSq;
                                bestIdx = idx;
                            }
                        }
                    }
                }
            }

            if (bestIdx >= 0)
            {
                node = new NavNodeRef(Id, bestIdx);
                snappedPose = _nodes[bestIdx].Pose;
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
            if (!from.HasSurfaceNormal || !to.HasSurfaceNormal) return false;
            // Only string-pull across coplanar/gently curved segments to preserve 90-degree corner waypoints
            if (NavVec3.Dot(in from.Normal, in to.Normal) < 0.88f) return false;

            Vector3 a = from.Position.ToUnity();
            Vector3 b = to.Position.ToUnity();
            Vector3 n = ((from.Normal + to.Normal) * 0.5f).Normalized.ToUnity();
            float dist = Vector3.Distance(a, b);
            if (dist > CellSize * 6f) return false;

            float lift = Mathf.Max(0.18f, query.Profile.Radius * 0.65f);
            if (Physics.Linecast(a + n * lift, b + n * lift, _geometryMask, QueryTriggerInteraction.Ignore))
            {
                return false;
            }

            // Confirm continuous surface support at midpoint (prevents string-pulling across gaps/pits!)
            Vector3 mid = (a + b) * 0.5f + n * (CellSize * 0.5f);
            return Physics.Raycast(mid, -n, CellSize * 1.15f, _geometryMask, QueryTriggerInteraction.Ignore);
        }

        public void CollectNodesInBounds(Bounds bounds, List<int> output)
        {
            GetChunkRange(bounds, out var minC, out var maxC);
            for (int cx = minC.X; cx <= maxC.X; cx++)
            for (int cy = minC.Y; cy <= maxC.Y; cy++)
            for (int cz = minC.Z; cz <= maxC.Z; cz++)
            {
                if (!_chunkNodes.TryGetValue(new ChunkCoord(cx, cy, cz), out var list)) continue;
                for (int i = 0; i < list.Count; i++)
                {
                    int idx = list[i];
                    if (_nodes[idx].Alive && bounds.Contains(_nodes[idx].Pose.Position.ToUnity()))
                    {
                        output.Add(idx);
                    }
                }
            }
        }

        public IReadOnlyList<NavEdge> GetRawEdges(int localNodeId)
            => (uint)localNodeId < (uint)_edges.Count ? _edges[localNodeId] : Array.Empty<NavEdge>();

        // ==================== BAKED DATA IMPORT / EXPORT ====================

        public SurfaceVoxelBakedData ExportBakedData()
        {
            var data = new SurfaceVoxelBakedData
            {
                worldBounds = WorldBounds,
                cellSize = CellSize,
                chunkCells = ChunkCells
            };

            var remap = new Dictionary<int, int>(_nodes.Count);
            for (int i = 0; i < _nodes.Count; i++)
            {
                if (!_nodes[i].Alive) continue;
                int compactId = data.nodes.Count;
                remap[i] = compactId;
                var n = _nodes[i];
                data.nodes.Add(new SurfaceVoxelBakedData.SerializedNode
                {
                    position = n.Pose.Position.ToUnity(),
                    normal = n.Pose.Normal.ToUnity(),
                    clearance = n.Pose.Clearance,
                    surfaceTag = n.Pose.SurfaceTag.Value ?? string.Empty,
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
                        data.edges.Add(new SurfaceVoxelBakedData.SerializedEdge
                        {
                            from = kv.Value,
                            to = toCompact,
                            cost = edges[e].BaseCost
                        });
                    }
                }
            }

            return data;
        }

        public void ImportBakedData(SurfaceVoxelBakedData data)
        {
            if (data == null) return;
            ClearAll();
            WorldBounds = data.worldBounds;
            CellSize = Mathf.Max(0.25f, data.cellSize);
            ChunkCells = Mathf.Clamp(data.chunkCells, 4, 24);

            for (int i = 0; i < data.nodes.Count; i++)
            {
                var sn = data.nodes[i];
                var cc = new ChunkCoord(sn.cx, sn.cy, sn.cz);
                var pose = new NavPose(
                    sn.position.ToNav(),
                    sn.normal.ToNav(),
                    sn.clearance,
                    string.IsNullOrEmpty(sn.surfaceTag) ? NavSurfaceTag.Default : new NavSurfaceTag(sn.surfaceTag));

                int idx = AllocateNode(in pose, cc);
                RegisterNodeInChunk(cc, idx);
            }

            for (int i = 0; i < data.edges.Count; i++)
            {
                var se = data.edges[i];
                if ((uint)se.from < (uint)_edges.Count && (uint)se.to < (uint)_nodes.Count)
                {
                    _edges[se.from].Add(new NavEdge(new NavNodeRef(Id, se.to), se.cost));
                }
            }

            _version++;
        }

        // ==================== CHUNK VOXELIZATION & 90-DEGREE STITCHING ====================

        private void SampleChunkNodes(ChunkCoord coord)
        {
            Bounds chunkBounds = GetChunkWorldBounds(coord);
            if (!chunkBounds.Intersects(WorldBounds)) return;

            // Fast empty-space skip: if no geometry intersects this chunk + 1-cell border, skip voxel loop!
            Vector3 checkHalf = chunkBounds.extents + Vector3.one * CellSize;
            if (!Physics.CheckBox(chunkBounds.center, checkHalf, Quaternion.identity, _geometryMask, QueryTriggerInteraction.Ignore))
            {
                return;
            }

            Vector3 origin = chunkBounds.min;
            // Must exceed CellSize + insideProbeRadius so surfaces skipped by OverlapSphere in an adjacent cell
            // are ALWAYS caught by rays cast from the next free cell (eliminates periodic horizontal/vertical blind bands!).
            float rayLen = CellSize * 1.38f;
            float insideProbeRadius = Mathf.Min(CellSize * 0.22f, _minClearanceProbe * 0.7f);
            float dupDistSq = (CellSize * 0.38f) * (CellSize * 0.38f);

            var localList = GetOrCreateChunkList(coord);

            for (int ix = 0; ix < ChunkCells; ix++)
            {
                for (int iy = 0; iy < ChunkCells; iy++)
                {
                    for (int iz = 0; iz < ChunkCells; iz++)
                    {
                        Vector3 cellCenter = new Vector3(
                            origin.x + (ix + 0.5f) * CellSize,
                            origin.y + (iy + 0.5f) * CellSize,
                            origin.z + (iz + 0.5f) * CellSize);

                        if (!WorldBounds.Contains(cellCenter)) continue;

                        // Skip cells embedded inside solid walls/floors
                        int insideCount = Physics.OverlapSphereNonAlloc(cellCenter, insideProbeRadius, _overlapScratch, _geometryMask, QueryTriggerInteraction.Ignore);
                        if (insideCount > 0) continue;

                        int dirCount = _allowWallAndCeiling ? SixDirs.Length : 1;
                        for (int d = 0; d < dirCount; d++)
                        {
                            if (!Physics.Raycast(cellCenter, SixDirs[d], out var hit, rayLen, _geometryMask, QueryTriggerInteraction.Ignore))
                            {
                                continue;
                            }

                            var tagComp = hit.collider != null ? hit.collider.GetComponentInParent<AliveNavSurfaceTagComponent>() : null;
                            if (tagComp != null && !tagComp.walkableOverride) continue;

                            Vector3 normal = hit.normal.normalized;
                            Vector3 pos = hit.point + normal * _surfaceOffset;

                            // Deduplicate nearly-identical points with similar normal inside this chunk
                            bool duplicate = false;
                            for (int k = 0; k < localList.Count; k++)
                            {
                                var existing = _nodes[localList[k]].Pose;
                                Vector3 ep = existing.Position.ToUnity();
                                if ((ep - pos).sqrMagnitude < dupDistSq && Vector3.Dot(existing.Normal.ToUnity(), normal) > 0.85f)
                                {
                                    duplicate = true;
                                    break;
                                }
                            }

                            if (duplicate) continue;

                            float clearance = MeasureClearance(pos, normal);
                            if (clearance < _minClearanceProbe) continue;

                            NavSurfaceTag tag = tagComp != null && tagComp.surfaceTag.IsAssigned
                                ? tagComp.surfaceTag.ToSurfaceTag()
                                : NavSurfaceTag.Default;

                            var pose = new NavPose(pos.ToNav(), normal.ToNav(), clearance, tag);
                            int nodeId = AllocateNode(in pose, coord);
                            localList.Add(nodeId);
                        }
                    }
                }
            }
        }

        private float MeasureClearance(Vector3 surfacePos, Vector3 normal)
        {
            Vector3 probeCenter = surfacePos + normal * (_minClearanceProbe + 0.08f);
            if (Physics.CheckSphere(probeCenter, _minClearanceProbe, _geometryMask, QueryTriggerInteraction.Ignore))
            {
                return 0f;
            }

            float step = (_maxClearanceProbe - _minClearanceProbe) / 3f;
            float best = _minClearanceProbe;
            for (int s = 1; s <= 3; s++)
            {
                float r = _minClearanceProbe + step * s;
                Vector3 c = surfacePos + normal * (r + 0.05f);
                if (Physics.CheckSphere(c, r, _geometryMask, QueryTriggerInteraction.Ignore))
                {
                    break;
                }

                best = r;
            }

            return best;
        }

        private void ConnectChunkNodes(ChunkCoord coord)
        {
            if (!_chunkNodes.TryGetValue(coord, out var myNodes) || myNodes.Count == 0) return;

            float maxSamePlaneDistSq = (CellSize * 1.65f) * (CellSize * 1.65f);
            float maxCornerDistSq = (CellSize * 1.55f) * (CellSize * 1.55f);

            for (int i = 0; i < myNodes.Count; i++)
            {
                int aId = myNodes[i];
                if (!_nodes[aId].Alive) continue;

                var aEdges = _edges[aId];
                aEdges.Clear();
                var poseA = _nodes[aId].Pose;
                Vector3 posA = poseA.Position.ToUnity();
                Vector3 nA = poseA.Normal.ToUnity();

                for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    var nc = new ChunkCoord(coord.X + dx, coord.Y + dy, coord.Z + dz);
                    if (!_chunkNodes.TryGetValue(nc, out var otherNodes)) continue;

                    for (int j = 0; j < otherNodes.Count; j++)
                    {
                        int bId = otherNodes[j];
                        if (bId == aId || !_nodes[bId].Alive) continue;

                        var poseB = _nodes[bId].Pose;
                        Vector3 posB = poseB.Position.ToUnity();
                        float distSq = (posB - posA).sqrMagnitude;
                        if (distSq > maxSamePlaneDistSq || distSq < 1e-4f) continue;

                        Vector3 nB = poseB.Normal.ToUnity();
                        float normalDot = Vector3.Dot(nA, nB);

                        if (normalDot >= 0.45f)
                        {
                            // Continuous floor/wall/ceiling/slope transition:
                            // verify both clear line-of-sight AND continuous solid surface beneath the midpoint (zero air-walking!)
                            Vector3 liftA = posA + nA * 0.16f;
                            Vector3 liftB = posB + nB * 0.16f;
                            Vector3 midN = (nA + nB).normalized;
                            Vector3 midProbe = (posA + posB) * 0.5f + midN * 0.28f;
                            if (!Physics.Linecast(liftA, liftB, _geometryMask, QueryTriggerInteraction.Ignore) &&
                                Physics.Raycast(midProbe, -midN, CellSize * 0.95f, _geometryMask, QueryTriggerInteraction.Ignore))
                            {
                                aEdges.Add(new NavEdge(new NavNodeRef(Id, bId), -1f));
                            }
                        }
                        else if (_allowWallAndCeiling && normalDot > -0.25f && distSq <= maxCornerDistSq)
                        {
                            // 90-degree inner corner (floor <-> wall, wall <-> ceiling) or outer corner (pillar/ledge wrap!)
                            // Confirm solid geometry actually meets near the corner instead of bridging empty air between separate blocks!
                            Vector3 mid = (posA + posB) * 0.5f;
                            Vector3 bisector = (nA + nB).normalized;
                            bool hasCornerSupport =
                                Physics.Raycast(mid + bisector * 0.25f, -nA, CellSize * 0.95f, _geometryMask, QueryTriggerInteraction.Ignore) &&
                                Physics.Raycast(mid + bisector * 0.25f, -nB, CellSize * 0.95f, _geometryMask, QueryTriggerInteraction.Ignore);

                            if (!hasCornerSupport)
                            {
                                // Outer corner wrap check: corner edge lies inward along -bisector from midpoint
                                hasCornerSupport = Physics.CheckSphere(mid - bisector * (CellSize * 0.22f), CellSize * 0.36f, _geometryMask, QueryTriggerInteraction.Ignore);
                            }

                            if (!hasCornerSupport) continue;

                            Vector3 liftA = posA + nA * 0.22f;
                            Vector3 liftB = posB + nB * 0.22f;

                            if (!Physics.Linecast(liftA, liftB, _geometryMask, QueryTriggerInteraction.Ignore))
                            {
                                aEdges.Add(new NavEdge(new NavNodeRef(Id, bId), -1f));
                            }
                            else
                            {
                                // Outer corner wrap: check clear 2-segment wrap around the corner edge!
                                Vector3 wrapMid = mid + bisector * (CellSize * 0.55f);
                                if (!Physics.Linecast(liftA, wrapMid, _geometryMask, QueryTriggerInteraction.Ignore) &&
                                    !Physics.Linecast(wrapMid, liftB, _geometryMask, QueryTriggerInteraction.Ignore))
                                {
                                    aEdges.Add(new NavEdge(new NavNodeRef(Id, bId), -1f));
                                }
                            }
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
                    var node = _nodes[idx];
                    node.Alive = false;
                    _nodes[idx] = node;
                    _edges[idx].Clear();
                    _freeNodeIds.Push(idx);
                    ActiveNodeCount--;
                }
            }

            list.Clear();
        }

        private int AllocateNode(in NavPose pose, ChunkCoord chunk)
        {
            ActiveNodeCount++;
            if (_freeNodeIds.Count > 0)
            {
                int id = _freeNodeIds.Pop();
                _nodes[id] = new SurfaceNode { Pose = pose, Chunk = chunk, Alive = true };
                _edges[id].Clear();
                return id;
            }

            int newId = _nodes.Count;
            _nodes.Add(new SurfaceNode { Pose = pose, Chunk = chunk, Alive = true });
            _edges.Add(new List<NavEdge>(8));
            return newId;
        }

        private List<int> GetOrCreateChunkList(ChunkCoord coord)
        {
            if (!_chunkNodes.TryGetValue(coord, out var list))
            {
                list = new List<int>(32);
                _chunkNodes[coord] = list;
            }

            return list;
        }

        private void RegisterNodeInChunk(ChunkCoord coord, int nodeId)
            => GetOrCreateChunkList(coord).Add(nodeId);

        private ChunkCoord WorldToChunk(Vector3 pos)
        {
            float cSize = ChunkWorldSize;
            return new ChunkCoord(
                Mathf.FloorToInt((pos.x - WorldBounds.min.x) / cSize),
                Mathf.FloorToInt((pos.y - WorldBounds.min.y) / cSize),
                Mathf.FloorToInt((pos.z - WorldBounds.min.z) / cSize));
        }

        private void GetChunkRange(Bounds bounds, out ChunkCoord minC, out ChunkCoord maxC)
        {
            minC = WorldToChunk(bounds.min);
            maxC = WorldToChunk(bounds.max);
        }

        private Bounds GetChunkWorldBounds(ChunkCoord c)
        {
            float s = ChunkWorldSize;
            Vector3 min = WorldBounds.min + new Vector3(c.X * s, c.Y * s, c.Z * s);
            return new Bounds(min + Vector3.one * (s * 0.5f), Vector3.one * s);
        }

        private void ClearAll()
        {
            _nodes.Clear();
            _edges.Clear();
            _freeNodeIds.Clear();
            _chunkNodes.Clear();
            _dirtyChunks.Clear();
            _dirtyChunkSet.Clear();
            ActiveNodeCount = 0;
        }
    }
}
