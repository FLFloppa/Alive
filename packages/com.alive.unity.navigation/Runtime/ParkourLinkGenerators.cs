#nullable enable
using System;
using System.Collections.Generic;
using Alive.Navigation;
using UnityEngine;

namespace Alive.Unity.Navigation
{
    /// <summary>
    /// Compact 3D uniform spatial hash accelerating automatic traversal link discovery
    /// from O(N^2) to O(N * K) across large multi-domain worlds (10k–30k+ surface nodes).
    /// </summary>
    internal sealed class NavNodeSpatialGrid
    {
        private readonly float _invCellSize;
        private readonly Dictionary<(int X, int Y, int Z), List<int>> _cells = new Dictionary<(int, int, int), List<int>>(256);

        public NavNodeSpatialGrid(float cellSize)
        {
            _invCellSize = 1f / Mathf.Max(0.5f, cellSize);
        }

        public void Add(int id, Vector3 pos)
        {
            var key = ToCell(pos);
            if (!_cells.TryGetValue(key, out var list))
            {
                list = new List<int>(8);
                _cells[key] = list;
            }

            list.Add(id);
        }

        public void CollectNeighbors(Vector3 center, float radiusXZ, float radiusY, List<int> output)
        {
            output.Clear();
            var min = ToCell(new Vector3(center.x - radiusXZ, center.y - radiusY, center.z - radiusXZ));
            var max = ToCell(new Vector3(center.x + radiusXZ, center.y + radiusY, center.z + radiusXZ));

            for (int cx = min.X; cx <= max.X; cx++)
            for (int cy = min.Y; cy <= max.Y; cy++)
            for (int cz = min.Z; cz <= max.Z; cz++)
            {
                if (_cells.TryGetValue((cx, cy, cz), out var list))
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        output.Add(list[i]);
                    }
                }
            }
        }

        private (int X, int Y, int Z) ToCell(Vector3 p)
            => (Mathf.FloorToInt(p.x * _invCellSize),
                Mathf.FloorToInt(p.y * _invCellSize),
                Mathf.FloorToInt(p.z * _invCellSize));
    }

    /// <summary>
    /// O(1) average-time spatial deduplicator preventing clusters of overlapping auto-generated links.
    /// </summary>
    internal sealed class NavPointSpacingHash
    {
        private readonly float _invCellSize;
        private readonly float _minSpacingSq;
        private readonly Dictionary<(int X, int Y, int Z), List<Vector3>> _cells = new Dictionary<(int, int, int), List<Vector3>>(64);

        public NavPointSpacingHash(float minSpacing)
        {
            float clamped = Mathf.Max(0.25f, minSpacing);
            _invCellSize = 1f / clamped;
            _minSpacingSq = clamped * clamped;
        }

        public bool IsNearExisting(Vector3 p)
        {
            var c = ToCell(p);
            for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            for (int dz = -1; dz <= 1; dz++)
            {
                if (_cells.TryGetValue((c.X + dx, c.Y + dy, c.Z + dz), out var list))
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        if ((list[i] - p).sqrMagnitude < _minSpacingSq) return true;
                    }
                }
            }

            return false;
        }

        public void Add(Vector3 p)
        {
            var c = ToCell(p);
            if (!_cells.TryGetValue(c, out var list))
            {
                list = new List<Vector3>(4);
                _cells[c] = list;
            }

            list.Add(p);
        }

        private (int X, int Y, int Z) ToCell(Vector3 p)
            => (Mathf.FloorToInt(p.x * _invCellSize),
                Mathf.FloorToInt(p.y * _invCellSize),
                Mathf.FloorToInt(p.z * _invCellSize));
    }

    /// <summary>
    /// Automatically discovers parkour gap-jumps across chasms/rooftops on SurfaceVoxelNavDomain
    /// using an O(N * K) spatial hash: verifies a genuine empty gap underneath and clear parabolic headroom!
    /// </summary>
    [Serializable]
    public sealed class JumpGapLinkGeneratorModel : AliveNavLinkGeneratorModel
    {
        public float minJumpDistance = 1.8f;
        public float maxJumpDistance = 5.2f;
        public float maxHeightDifference = 1.6f;
        public float arcHeight = 1.1f;
        public float minLinkSpacing = 2.5f;
        public float costMultiplier = 1.25f;
        public LayerMask obstacleMask = 1 << 0;

        public override void GenerateLinks(NavigationWorld world, Bounds scanBounds, List<INavigationLink> outputLinks)
        {
            SurfaceVoxelNavDomain? surface = FindSurfaceDomain(world);
            if (surface == null) return;

            var nodes = new List<int>(256);
            surface.CollectNodesInBounds(scanBounds, nodes);
            var floorNodes = FilterFloorNodes(surface, nodes);
            if (floorNodes.Count < 2) return;

            var grid = new NavNodeSpatialGrid(Mathf.Max(1.5f, maxJumpDistance));
            var poses = new Dictionary<int, NavPose>(floorNodes.Count);
            for (int i = 0; i < floorNodes.Count; i++)
            {
                int id = floorNodes[i];
                if (surface.TryGetNodePose(id, out var pose))
                {
                    poses[id] = pose;
                    grid.Add(id, pose.Position.ToUnity());
                }
            }

            var ability = requiredAbility.IsAssigned ? requiredAbility.ToAbilityTag() : new NavAbilityTag("nav.parkour.jump");
            float minDistSq = minJumpDistance * minJumpDistance;
            float maxDistSq = maxJumpDistance * maxJumpDistance;
            var placedMidpoints = new NavPointSpacingHash(minLinkSpacing);
            var neighbors = new List<int>(64);

            for (int i = 0; i < floorNodes.Count; i++)
            {
                int aId = floorNodes[i];
                if (!poses.TryGetValue(aId, out var poseA)) continue;
                Vector3 a = poseA.Position.ToUnity();

                grid.CollectNeighbors(a, maxJumpDistance, maxHeightDifference, neighbors);
                for (int n = 0; n < neighbors.Count; n++)
                {
                    int bId = neighbors[n];
                    if (bId <= aId || !poses.TryGetValue(bId, out var poseB)) continue;
                    Vector3 b = poseB.Position.ToUnity();

                    if (Mathf.Abs(a.y - b.y) > maxHeightDifference) continue;
                    Vector3 flat = b - a;
                    flat.y = 0f;
                    float flatSq = flat.sqrMagnitude;
                    if (flatSq < minDistSq || flatSq > maxDistSq) continue;

                    Vector3 mid = (a + b) * 0.5f;
                    if (placedMidpoints.IsNearExisting(mid)) continue;

                    // Confirm there IS a real gap underneath midpoint (no floor right below midpoint!)
                    if (Physics.Raycast(mid + Vector3.up * 0.35f, Vector3.down, 1.35f, obstacleMask, QueryTriggerInteraction.Ignore))
                    {
                        continue;
                    }

                    // Confirm clear parabolic jump arc (no ceiling/wall blocking the leap)
                    Vector3 apex = mid + Vector3.up * (arcHeight + 0.45f);
                    if (Physics.Linecast(a + Vector3.up * 0.5f, apex, obstacleMask, QueryTriggerInteraction.Ignore) ||
                        Physics.Linecast(apex, b + Vector3.up * 0.5f, obstacleMask, QueryTriggerInteraction.Ignore))
                    {
                        continue;
                    }

                    placedMidpoints.Add(mid);
                    outputLinks.Add(new InterpolatedMotionTraversalLink(
                        $"parkour_jump_{aId}_{bId}",
                        new NavNodeRef(surface.Id, aId),
                        new NavNodeRef(surface.Id, bId),
                        poseA,
                        poseB,
                        ability,
                        bidirectional: true,
                        arcHeight: arcHeight,
                        costMultiplier: costMultiplier,
                        speedMultiplier: traversalSpeedMultiplier));
                }
            }
        }

        internal static SurfaceVoxelNavDomain? FindSurfaceDomain(NavigationWorld world)
        {
            for (int i = 0; i < world.Domains.Count; i++)
            {
                var d = world.Domains[i];
                if (d is MovingFrameNavDomain moving) d = moving.LocalDomain;
                if (d is SurfaceVoxelNavDomain s) return s;
            }

            return null;
        }

        internal static List<int> FilterFloorNodes(SurfaceVoxelNavDomain surface, List<int> allIds)
        {
            var result = new List<int>(allIds.Count / 2 + 1);
            for (int i = 0; i < allIds.Count; i++)
            {
                if (surface.TryGetNodePose(allIds[i], out var pose) && pose.Normal.Y > 0.75f)
                {
                    result.Add(allIds[i]);
                }
            }

            return result;
        }
    }

    /// <summary>
    /// Automatically discovers vertical ledge climbs (and optional bidirectional vaults/mantles) between
    /// lower and upper floor surfaces on SurfaceVoxelNavDomain using an O(N * K) spatial hash!
    /// </summary>
    [Serializable]
    public sealed class LedgeClimbLinkGeneratorModel : AliveNavLinkGeneratorModel
    {
        public float minClimbHeight = 1.1f;
        public float maxClimbHeight = 3.6f;
        public float maxHorizontalReach = 2.6f;
        public bool bidirectional = true;
        public float minLinkSpacing = 2.5f;
        public float costMultiplier = 1.55f;
        public LayerMask obstacleMask = 1 << 0;

        public override void GenerateLinks(NavigationWorld world, Bounds scanBounds, List<INavigationLink> outputLinks)
        {
            var surface = JumpGapLinkGeneratorModel.FindSurfaceDomain(world);
            if (surface == null) return;

            var nodes = new List<int>(256);
            surface.CollectNodesInBounds(scanBounds, nodes);
            var floors = JumpGapLinkGeneratorModel.FilterFloorNodes(surface, nodes);
            if (floors.Count < 2) return;

            float cellSize = Mathf.Max(1.5f, Mathf.Max(maxHorizontalReach, maxClimbHeight));
            var grid = new NavNodeSpatialGrid(cellSize);
            var poses = new Dictionary<int, NavPose>(floors.Count);
            for (int i = 0; i < floors.Count; i++)
            {
                int id = floors[i];
                if (surface.TryGetNodePose(id, out var pose))
                {
                    poses[id] = pose;
                    grid.Add(id, pose.Position.ToUnity());
                }
            }

            var ability = requiredAbility.IsAssigned ? requiredAbility.ToAbilityTag() : new NavAbilityTag("nav.parkour.climb");
            float maxHorizSq = maxHorizontalReach * maxHorizontalReach;
            var placed = new NavPointSpacingHash(minLinkSpacing);
            var neighbors = new List<int>(64);

            for (int i = 0; i < floors.Count; i++)
            {
                int lowId = floors[i];
                if (!poses.TryGetValue(lowId, out var lowPose)) continue;
                Vector3 low = lowPose.Position.ToUnity();

                grid.CollectNeighbors(low + Vector3.up * (maxClimbHeight * 0.5f), maxHorizontalReach, maxClimbHeight * 0.55f + 0.5f, neighbors);
                for (int n = 0; n < neighbors.Count; n++)
                {
                    int highId = neighbors[n];
                    if (highId == lowId || !poses.TryGetValue(highId, out var highPose)) continue;
                    Vector3 high = highPose.Position.ToUnity();

                    float dy = high.y - low.y;
                    if (dy < minClimbHeight || dy > maxClimbHeight) continue;

                    Vector3 flat = high - low;
                    flat.y = 0f;
                    if (flat.sqrMagnitude > maxHorizSq || flat.sqrMagnitude < 0.15f) continue;

                    Vector3 mid = (low + high) * 0.5f;
                    if (placed.IsNearExisting(mid)) continue;

                    Vector3 climbCorner = new Vector3(low.x, high.y + 0.4f, low.z);
                    if (Physics.Linecast(low + Vector3.up * 0.35f, climbCorner, obstacleMask, QueryTriggerInteraction.Ignore) ||
                        Physics.Linecast(climbCorner, high + Vector3.up * 0.4f, obstacleMask, QueryTriggerInteraction.Ignore))
                    {
                        continue;
                    }

                    placed.Add(mid);
                    outputLinks.Add(new InterpolatedMotionTraversalLink(
                        $"parkour_climb_{lowId}_{highId}",
                        new NavNodeRef(surface.Id, lowId),
                        new NavNodeRef(surface.Id, highId),
                        lowPose,
                        highPose,
                        ability,
                        bidirectional: bidirectional,
                        arcHeight: 0.35f,
                        costMultiplier: costMultiplier,
                        speedMultiplier: traversalSpeedMultiplier * 0.85f));
                }
            }
        }
    }

    /// <summary>
    /// Automatically discovers one-way fast drop-down edges from high platforms/balconies onto lower floors
    /// using an O(N * K) spatial hash.
    /// </summary>
    [Serializable]
    public sealed class DropDownLinkGeneratorModel : AliveNavLinkGeneratorModel
    {
        public float minDropHeight = 1.6f;
        public float maxDropHeight = 6.0f;
        public float maxHorizontalDistance = 2.6f;
        public float minLinkSpacing = 3.0f;
        public float costMultiplier = 0.9f;
        public LayerMask obstacleMask = 1 << 0;

        public override void GenerateLinks(NavigationWorld world, Bounds scanBounds, List<INavigationLink> outputLinks)
        {
            var surface = JumpGapLinkGeneratorModel.FindSurfaceDomain(world);
            if (surface == null) return;

            var nodes = new List<int>(256);
            surface.CollectNodesInBounds(scanBounds, nodes);
            var floors = JumpGapLinkGeneratorModel.FilterFloorNodes(surface, nodes);
            if (floors.Count < 2) return;

            float cellSize = Mathf.Max(2.0f, Mathf.Max(maxHorizontalDistance, maxDropHeight * 0.5f));
            var grid = new NavNodeSpatialGrid(cellSize);
            var poses = new Dictionary<int, NavPose>(floors.Count);
            for (int i = 0; i < floors.Count; i++)
            {
                int id = floors[i];
                if (surface.TryGetNodePose(id, out var pose))
                {
                    poses[id] = pose;
                    grid.Add(id, pose.Position.ToUnity());
                }
            }

            var ability = requiredAbility.IsAssigned ? requiredAbility.ToAbilityTag() : NavAbilityTag.None;
            float maxHorizSq = maxHorizontalDistance * maxHorizontalDistance;
            var placed = new NavPointSpacingHash(minLinkSpacing);
            var neighbors = new List<int>(64);

            for (int i = 0; i < floors.Count; i++)
            {
                int highId = floors[i];
                if (!poses.TryGetValue(highId, out var highPose)) continue;
                Vector3 high = highPose.Position.ToUnity();

                grid.CollectNeighbors(high - Vector3.up * (maxDropHeight * 0.5f), maxHorizontalDistance, maxDropHeight * 0.55f + 0.5f, neighbors);
                for (int n = 0; n < neighbors.Count; n++)
                {
                    int lowId = neighbors[n];
                    if (lowId == highId || !poses.TryGetValue(lowId, out var lowPose)) continue;
                    Vector3 low = lowPose.Position.ToUnity();

                    float drop = high.y - low.y;
                    if (drop < minDropHeight || drop > maxDropHeight) continue;

                    Vector3 flat = low - high;
                    flat.y = 0f;
                    if (flat.sqrMagnitude > maxHorizSq || flat.sqrMagnitude < 0.25f) continue;

                    Vector3 mid = (high + low) * 0.5f;
                    if (placed.IsNearExisting(mid)) continue;

                    Vector3 dropStart = new Vector3(low.x, high.y + 0.35f, low.z);
                    if (Physics.Linecast(high + Vector3.up * 0.35f, dropStart, obstacleMask, QueryTriggerInteraction.Ignore) ||
                        Physics.Linecast(dropStart, low + Vector3.up * 0.35f, obstacleMask, QueryTriggerInteraction.Ignore))
                    {
                        continue;
                    }

                    placed.Add(mid);
                    outputLinks.Add(new InterpolatedMotionTraversalLink(
                        $"parkour_drop_{highId}_{lowId}",
                        new NavNodeRef(surface.Id, highId),
                        new NavNodeRef(surface.Id, lowId),
                        highPose,
                        lowPose,
                        ability,
                        bidirectional: false,
                        arcHeight: 0.25f,
                        costMultiplier: costMultiplier,
                        speedMultiplier: traversalSpeedMultiplier * 1.25f));
                }
            }
        }
    }

    /// <summary>
    /// 360-degree 3D Surface-to-Surface Leap generator for wall/ceiling climbers (e.g. spiders leaping between columns,
    /// wall-to-wall, wall-to-ceiling, or floor-to-elevated-block) using an O(N * K) spatial hash!
    /// Individual agents further filter generated links by their own live jump range via AbilityLinkRangeModifierModel.
    /// </summary>
    [Serializable]
    public sealed class SurfaceToSurfaceLeapGeneratorModel : AliveNavLinkGeneratorModel
    {
        public float minLeapDistance = 1.15f;
        public float maxLeapDistance = 8.5f;
        [Range(0.05f, 0.9f)] public float minNormalAlignment = 0.22f;
        public float arcHeight = 0.55f;
        public float minLinkSpacing = 2.6f;
        public float costMultiplier = 1.2f;
        public bool includeFloorToFloor = false;
        public LayerMask obstacleMask = 1 << 0;

        public override void GenerateLinks(NavigationWorld world, Bounds scanBounds, List<INavigationLink> outputLinks)
        {
            var surface = JumpGapLinkGeneratorModel.FindSurfaceDomain(world);
            if (surface == null) return;

            var nodes = new List<int>(256);
            surface.CollectNodesInBounds(scanBounds, nodes);
            if (nodes.Count < 2) return;

            var grid = new NavNodeSpatialGrid(Mathf.Max(2.0f, maxLeapDistance));
            var poses = new Dictionary<int, NavPose>(nodes.Count);
            for (int i = 0; i < nodes.Count; i++)
            {
                int id = nodes[i];
                if (surface.TryGetNodePose(id, out var pose) && pose.HasSurfaceNormal)
                {
                    poses[id] = pose;
                    grid.Add(id, pose.Position.ToUnity());
                }
            }

            var ability = requiredAbility.IsAssigned ? requiredAbility.ToAbilityTag() : new NavAbilityTag("nav.spider.leap");
            float minDistSq = minLeapDistance * minLeapDistance;
            float maxDistSq = maxLeapDistance * maxLeapDistance;
            var placedMidpoints = new NavPointSpacingHash(minLinkSpacing);
            var neighbors = new List<int>(128);

            for (int i = 0; i < nodes.Count; i++)
            {
                int aId = nodes[i];
                if (!poses.TryGetValue(aId, out var poseA)) continue;
                Vector3 a = poseA.Position.ToUnity();
                Vector3 nA = poseA.Normal.ToUnity();

                grid.CollectNeighbors(a, maxLeapDistance, maxLeapDistance, neighbors);
                for (int n = 0; n < neighbors.Count; n++)
                {
                    int bId = neighbors[n];
                    if (bId <= aId || !poses.TryGetValue(bId, out var poseB)) continue;
                    Vector3 b = poseB.Position.ToUnity();
                    Vector3 nB = poseB.Normal.ToUnity();

                    if (!includeFloorToFloor && nA.y > 0.75f && nB.y > 0.75f) continue;

                    Vector3 delta = b - a;
                    float distSq = delta.sqrMagnitude;
                    if (distSq < minDistSq || distSq > maxDistSq) continue;

                    Vector3 dir = delta / Mathf.Sqrt(distSq);

                    float launchDot = Vector3.Dot(dir, nA);
                    float landDot = Vector3.Dot(-dir, nB);
                    bool directFacingLeap = launchDot >= minNormalAlignment && landDot >= minNormalAlignment;
                    bool parabolicUpwardLeap = launchDot >= minNormalAlignment && nB.y > 0.65f && delta.y > 0.75f && delta.y <= maxLeapDistance * 0.65f;
                    bool parabolicDownwardLeap = landDot >= minNormalAlignment && nA.y > 0.65f && delta.y < -0.75f && -delta.y <= maxLeapDistance * 0.75f;
                    if (!directFacingLeap && !parabolicUpwardLeap && !parabolicDownwardLeap)
                    {
                        continue;
                    }

                    Vector3 mid = (a + b) * 0.5f;
                    if (placedMidpoints.IsNearExisting(mid)) continue;

                    Vector3 launch = a + nA * 0.32f;
                    Vector3 land = b + nB * 0.32f;
                    Vector3 apex;
                    if (parabolicUpwardLeap || parabolicDownwardLeap)
                    {
                        apex = new Vector3(mid.x, Mathf.Max(launch.y, land.y) + arcHeight, mid.z);
                    }
                    else
                    {
                        Vector3 arcAxis = nA + nB;
                        arcAxis = arcAxis.sqrMagnitude > 0.09f ? arcAxis.normalized : Vector3.up;
                        apex = mid + arcAxis * arcHeight;
                    }

                    if (Physics.Linecast(launch, apex, obstacleMask, QueryTriggerInteraction.Ignore) ||
                        Physics.Linecast(apex, land, obstacleMask, QueryTriggerInteraction.Ignore))
                    {
                        continue;
                    }

                    placedMidpoints.Add(mid);
                    outputLinks.Add(new InterpolatedMotionTraversalLink(
                        $"surface_leap_{aId}_{bId}",
                        new NavNodeRef(surface.Id, aId),
                        new NavNodeRef(surface.Id, bId),
                        poseA,
                        poseB,
                        ability,
                        bidirectional: true,
                        arcHeight: arcHeight,
                        costMultiplier: costMultiplier,
                        speedMultiplier: traversalSpeedMultiplier * 1.15f));
                }
            }
        }
    }
}
