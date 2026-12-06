#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;
using Alive.Intents;
using Alive.Navigation;
using UnityEngine;

namespace Alive.Unity.Navigation
{
    /// <summary>
    /// Compact baked asset storing precomputed chunk/octree/grid navigation data for zero-hitch scene load.
    /// Runtime InvalidateBounds() seamlessly rebuilds only affected chunks on top of loaded baked data!
    /// </summary>
    [CreateAssetMenu(fileName = "NewAliveNavWorldData", menuName = "Alive/Navigation World Data", order = 3)]
    public sealed class AliveNavWorldDataAsset : ScriptableObject
    {
        public SurfaceVoxelBakedData? surfaceVoxelData;
        public VolumetricOctreeBakedData? volumetricOctreeData;
        public Grid2DBakedData? grid2DData;
    }

    /// <summary>
    /// Extensible [SerializeReference] domain provider configured on AliveNavigationWorldComponent.
    /// Built-in domains (3D Surface Voxel, 3D SVO Air, 2D Grid, Unity NavMesh) and custom user domains are 100% equal.
    /// </summary>
    [Serializable]
    public abstract class AliveNavDomainProvider
    {
        public string domainId = "domain";
        public bool enabled = true;

        public abstract INavigationDomain CreateAndInitialize(Bounds worldBounds, AliveNavWorldDataAsset? bakedData, bool forceRebuildFromScene);
        public virtual void ExportToBakedAsset(INavigationDomain domain, AliveNavWorldDataAsset asset) { }
        public virtual int ProcessDirtyChunks(INavigationDomain domain, int maxChunksThisFrame) => 0;

        /// <summary>
        /// Extensible Scene View gizmo renderer for this navigation domain.
        /// Both built-in and custom user domains render through this single virtual seam.
        /// </summary>
        public virtual void DrawGizmos(INavigationDomain domain, INavigationReferenceFrame? frame, AliveNavigationWorldComponent host) { }

        /// <summary>
        /// Extensible Inspector telemetry badge and summary for this navigation domain.
        /// </summary>
        public virtual (string Badge, Color Accent, string Summary) DescribeStats(INavigationDomain domain)
            => ("DOM", new Color(0.34f, 0.75f, 0.78f), $"v{domain.TopologyVersion}");
    }

    [Serializable]
    public sealed class SurfaceVoxelDomainProvider : AliveNavDomainProvider
    {
        public LayerMask geometryMask = 1 << 0;
        public float cellSize = 0.85f;
        public int chunkCells = 8;
        public float surfaceOffset = 0.12f;
        public float minClearanceProbe = 0.25f;
        public float maxClearanceProbe = 1.2f;
        public bool allowWallAndCeiling = true;

        public SurfaceVoxelDomainProvider() => domainId = "surface.voxel";

        public override INavigationDomain CreateAndInitialize(Bounds worldBounds, AliveNavWorldDataAsset? bakedData, bool forceRebuildFromScene)
        {
            var domain = new SurfaceVoxelNavDomain(
                string.IsNullOrWhiteSpace(domainId) ? "surface.voxel" : domainId,
                worldBounds,
                geometryMask,
                cellSize,
                chunkCells,
                surfaceOffset,
                minClearanceProbe,
                maxClearanceProbe,
                allowWallAndCeiling);

            if (!forceRebuildFromScene && bakedData != null && bakedData.surfaceVoxelData != null && bakedData.surfaceVoxelData.nodes.Count > 0)
            {
                domain.ImportBakedData(bakedData.surfaceVoxelData);
            }
            else
            {
                domain.BuildAllChunks();
            }

            return domain;
        }

        public override void ExportToBakedAsset(INavigationDomain domain, AliveNavWorldDataAsset asset)
        {
            if (domain is SurfaceVoxelNavDomain sv)
            {
                asset.surfaceVoxelData = sv.ExportBakedData();
            }
        }

        public override int ProcessDirtyChunks(INavigationDomain domain, int maxChunksThisFrame)
            => domain is SurfaceVoxelNavDomain sv ? sv.ProcessDirtyChunks(maxChunksThisFrame) : 0;

        public override (string Badge, Color Accent, string Summary) DescribeStats(INavigationDomain domain)
            => domain is SurfaceVoxelNavDomain sv
                ? ("6-DOF", new Color(0.33f, 0.76f, 0.56f), $"{sv.ActiveNodeCount} surface nodes (dirty: {sv.PendingDirtyChunks})")
                : base.DescribeStats(domain);

        public override void DrawGizmos(INavigationDomain domain, INavigationReferenceFrame? frame, AliveNavigationWorldComponent host)
        {
            if (!host.drawSurfaceNodes || domain is not SurfaceVoxelNavDomain sv) return;

            var raw = sv.RawNodes;
            int stride = Mathf.Max(1, raw.Count / Mathf.Max(50, host.maxGizmoNodes));
            for (int i = 0; i < raw.Count; i += stride)
            {
                var n = raw[i];
                if (!n.Alive) continue;
                NavVec3 rawPos = n.Pose.Position;
                NavVec3 rawNorm = n.Pose.Normal;
                Vector3 pos = (frame != null ? frame.LocalToWorldPoint(in rawPos) : rawPos).ToUnity();
                Vector3 norm = (frame != null ? frame.LocalToWorldDirection(in rawNorm) : rawNorm).ToUnity();

                // Color-code by surface orientation: green=floor, cyan=wall, magenta=ceiling
                if (norm.y > 0.65f) Gizmos.color = new Color(0.28f, 0.92f, 0.45f, 0.85f);
                else if (norm.y < -0.55f) Gizmos.color = new Color(0.85f, 0.35f, 0.98f, 0.85f);
                else Gizmos.color = new Color(0.25f, 0.80f, 1.0f, 0.85f);

                Gizmos.DrawCube(pos, Vector3.one * 0.14f);
                Gizmos.DrawLine(pos, pos + norm * 0.35f);
            }
        }
    }

    [Serializable]
    public sealed class VolumetricOctreeDomainProvider : AliveNavDomainProvider
    {
        public LayerMask obstacleMask = 1 << 0;
        public float chunkSize = 8f;
        [Range(1, 5)] public int maxDepth = 3;

        public VolumetricOctreeDomainProvider() => domainId = "volumetric.svo";

        public override INavigationDomain CreateAndInitialize(Bounds worldBounds, AliveNavWorldDataAsset? bakedData, bool forceRebuildFromScene)
        {
            var domain = new VolumetricOctreeNavDomain(
                string.IsNullOrWhiteSpace(domainId) ? "volumetric.svo" : domainId,
                worldBounds,
                obstacleMask,
                chunkSize,
                maxDepth);

            if (!forceRebuildFromScene && bakedData != null && bakedData.volumetricOctreeData != null && bakedData.volumetricOctreeData.leaves.Count > 0)
            {
                domain.ImportBakedData(bakedData.volumetricOctreeData);
            }
            else
            {
                domain.BuildAllChunks();
            }

            return domain;
        }

        public override void ExportToBakedAsset(INavigationDomain domain, AliveNavWorldDataAsset asset)
        {
            if (domain is VolumetricOctreeNavDomain svo)
            {
                asset.volumetricOctreeData = svo.ExportBakedData();
            }
        }

        public override int ProcessDirtyChunks(INavigationDomain domain, int maxChunksThisFrame)
            => domain is VolumetricOctreeNavDomain svo ? svo.ProcessDirtyChunks(maxChunksThisFrame) : 0;

        public override (string Badge, Color Accent, string Summary) DescribeStats(INavigationDomain domain)
            => domain is VolumetricOctreeNavDomain svo
                ? ("3D AIR", new Color(0.36f, 0.67f, 0.85f), $"{svo.ActiveNodeCount} SVO leaves (dirty: {svo.PendingDirtyChunks})")
                : base.DescribeStats(domain);

        public override void DrawGizmos(INavigationDomain domain, INavigationReferenceFrame? frame, AliveNavigationWorldComponent host)
        {
            if (!host.drawOctreeAir || domain is not VolumetricOctreeNavDomain svo) return;

            var leaves = svo.RawNodes;
            int stride = Mathf.Max(1, leaves.Count / Mathf.Max(50, host.maxGizmoNodes));
            Gizmos.color = new Color(0.35f, 0.75f, 1f, 0.22f);
            for (int i = 0; i < leaves.Count; i += stride)
            {
                var l = leaves[i];
                if (!l.Alive) continue;
                Vector3 center = frame != null
                    ? frame.LocalToWorldPoint(l.Center.ToNav()).ToUnity()
                    : l.Center;
                Gizmos.DrawWireCube(center, Vector3.one * (l.HalfSize * 1.92f));
            }
        }
    }

    [Serializable]
    public sealed class Grid2DDomainProvider : AliveNavDomainProvider
    {
        public LayerMask obstacleMask = 1 << 0;
        public float cellSize = 0.75f;
        public float planeZ = 0f;
        public float minClearance = 0.2f;
        public float maxClearance = 1.2f;
        public bool emitAsVolumetricAir = true;

        public Grid2DDomainProvider() => domainId = "grid.2d";

        public override INavigationDomain CreateAndInitialize(Bounds worldBounds, AliveNavWorldDataAsset? bakedData, bool forceRebuildFromScene)
        {
            var domain = new Grid2DNavDomain(
                string.IsNullOrWhiteSpace(domainId) ? "grid.2d" : domainId,
                worldBounds,
                obstacleMask,
                cellSize,
                planeZ,
                minClearance,
                maxClearance,
                emitAsVolumetricAir);

            if (!forceRebuildFromScene && bakedData != null && bakedData.grid2DData != null && bakedData.grid2DData.clearances.Length > 0)
            {
                domain.ImportBakedData(bakedData.grid2DData);
            }
            else
            {
                domain.BuildAll();
            }

            return domain;
        }

        public override void ExportToBakedAsset(INavigationDomain domain, AliveNavWorldDataAsset asset)
        {
            if (domain is Grid2DNavDomain g2d)
            {
                asset.grid2DData = g2d.ExportBakedData();
            }
        }

        public override (string Badge, Color Accent, string Summary) DescribeStats(INavigationDomain domain)
            => domain is Grid2DNavDomain g2d
                ? ("2D", new Color(0.34f, 0.75f, 0.78f), $"{g2d.WalkableCellCount} cells ({g2d.Width}×{g2d.Height})")
                : base.DescribeStats(domain);

        public override void DrawGizmos(INavigationDomain domain, INavigationReferenceFrame? frame, AliveNavigationWorldComponent host)
        {
            if (!host.draw2DGrid || domain is not Grid2DNavDomain g2d) return;

            Gizmos.color = new Color(0.45f, 0.95f, 0.75f, 0.55f);
            int stride = Mathf.Max(1, (g2d.Width * g2d.Height) / Mathf.Max(50, host.maxGizmoNodes));
            int idx = 0;
            for (int y = 0; y < g2d.Height; y++)
            for (int x = 0; x < g2d.Width; x++, idx++)
            {
                if (idx % stride != 0) continue;
                if (g2d.GetCellClearance(x, y) > 0f)
                {
                    Vector3 cellCenter = g2d.GetCellWorldCenter(x, y);
                    if (frame != null) cellCenter = frame.LocalToWorldPoint(cellCenter.ToNav()).ToUnity();
                    Gizmos.DrawWireCube(cellCenter, new Vector3(g2d.CellSize * 0.85f, g2d.CellSize * 0.85f, 0.05f));
                }
            }
        }
    }

    [Serializable]
    public sealed class UnityNavMeshDomainProvider : AliveNavDomainProvider
    {
        public int areaMask = -1;
        public float sampleSpacing = 2.0f;

        public UnityNavMeshDomainProvider() => domainId = "unity.navmesh";

        public override INavigationDomain CreateAndInitialize(Bounds worldBounds, AliveNavWorldDataAsset? bakedData, bool forceRebuildFromScene)
        {
            var domain = new UnityNavMeshNavDomain(
                string.IsNullOrWhiteSpace(domainId) ? "unity.navmesh" : domainId,
                areaMask,
                sampleSpacing);
            domain.BuildFromBakedNavMesh();
            return domain;
        }

        public override (string Badge, Color Accent, string Summary) DescribeStats(INavigationDomain domain)
            => domain is UnityNavMeshNavDomain nm
                ? ("NAVMESH", new Color(0.86f, 0.68f, 0.34f), $"{nm.NodeCount} NavMesh nodes")
                : base.DescribeStats(domain);
    }

    // ==================== OPEN AUTO-LINK GENERATORS & SURFACE <-> AIR PORTALS ====================

    /// <summary>
    /// Extensible [SerializeReference] automatic navigation link generator
    /// (parkour jumps, ledge climbs, drop-downs, Surface &lt;-&gt; Air flight portals, or custom game wall-runs/grapples).
    /// Runs both at bake time and incrementally inside affected bounds when chunks rebuild at runtime!
    /// </summary>
    [Serializable]
    public abstract class AliveNavLinkGeneratorModel
    {
        public bool enabled = true;
        public NavAbilityTagRef requiredAbility = new NavAbilityTagRef();
        public float traversalSpeedMultiplier = 1.0f;

        public abstract void GenerateLinks(NavigationWorld world, Bounds scanBounds, List<INavigationLink> outputLinks);
    }

    /// <summary>
    /// Lightweight smooth-motion Traversal Link connecting any two 6-DOF or volumetric poses
    /// (used equally by Surface &lt;-&gt; Air takeoff/land portals, parkour jumps, ledge climbs, and drop-downs!).
    /// </summary>
    public sealed class InterpolatedMotionTraversalLink : INavigationLink
    {
        private readonly float _costMultiplier;
        private readonly float _arcHeight;
        private readonly float _speedMultiplier;

        public string LinkId { get; }
        public NavNodeRef EntryNode { get; }
        public NavNodeRef ExitNode { get; }
        public NavPose EntryPose { get; }
        public NavPose ExitPose { get; }
        public bool IsBidirectional { get; }
        public bool IsEnabled { get; set; } = true;
        public NavAbilityTag RequiredAbility { get; }

        public InterpolatedMotionTraversalLink(
            string linkId,
            NavNodeRef entryNode,
            NavNodeRef exitNode,
            NavPose entryPose,
            NavPose exitPose,
            NavAbilityTag requiredAbility,
            bool bidirectional = true,
            float arcHeight = 0.5f,
            float costMultiplier = 1.15f,
            float speedMultiplier = 1.0f)
        {
            LinkId = linkId;
            EntryNode = entryNode;
            ExitNode = exitNode;
            EntryPose = entryPose;
            ExitPose = exitPose;
            RequiredAbility = requiredAbility;
            IsBidirectional = bidirectional;
            _arcHeight = arcHeight;
            _costMultiplier = Mathf.Max(0.1f, costMultiplier);
            _speedMultiplier = Mathf.Max(0.2f, speedMultiplier);
        }

        public TraversalEstimate EvaluateTraversal(in NavQueryContext query, bool reverseDirection)
        {
            float dist = NavVec3.Distance(EntryPose.Position, ExitPose.Position);
            float duration = Mathf.Max(0.15f, dist / (query.Profile.MoveSpeed * _speedMultiplier));
            return TraversalEstimate.Passable(duration * _costMultiplier);
        }

        public IActivityDefinition CreateTraversalActivity(in NavTraversalExecutionRequest request)
            => new MotionDef(LinkId, request.FromPose, request.ToPose, _arcHeight, _speedMultiplier);

        private sealed class MotionDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly NavPose _from;
            private readonly NavPose _to;
            private readonly float _arcHeight;
            private readonly float _speedMult;

            public MotionDef(string id, NavPose from, NavPose to, float arcHeight, float speedMult)
                => (Id, _from, _to, _arcHeight, _speedMult) = (id, from, to, arcHeight, speedMult);

            public IActivityInstance Bind(IBindContext context)
            {
                context.Capabilities.TryResolve<IUnityTransformCapability>(out var tf);
                context.Capabilities.TryResolve<NavigationAgentProfile>(out var profile);
                context.Capabilities.TryResolve<IIntentSubmissionBus>(out var bus);
                return new Inst(
                    context.CurrentPath,
                    tf,
                    bus != null ? bus.BindChannel(NavigationChannels.SurfaceMovement) : default,
                    _from,
                    _to,
                    _arcHeight,
                    (profile != null ? profile.MoveSpeed : 4f) * _speedMult);
            }

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IUnityTransformCapability? _tf;
                private readonly IntentChannelWriter<NavSurfaceMoveIntent> _move;
                private readonly NavPose _from;
                private readonly NavPose _to;
                private readonly float _arcHeight;
                private readonly float _duration;
                private float _elapsed;

                public Inst(
                    NodePath p,
                    IUnityTransformCapability? tf,
                    IntentChannelWriter<NavSurfaceMoveIntent> move,
                    NavPose from,
                    NavPose to,
                    float arcHeight,
                    float speed) : base(p)
                {
                    _tf = tf;
                    _move = move;
                    _from = from;
                    _to = to;
                    _arcHeight = arcHeight;
                    float dist = NavVec3.Distance(from.Position, to.Position);
                    _duration = Mathf.Max(0.12f, dist / Mathf.Max(0.5f, speed));
                }

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    _elapsed = 0f;
                    return Step(tick.Time.DeltaSeconds);
                }

                protected override ActivityStatus OnTick(in TickContext tick) => Step(tick.Time.DeltaSeconds);

                private ActivityStatus Step(float dt)
                {
                    _elapsed += Mathf.Max(0.001f, dt);
                    float t = Mathf.Clamp01(_elapsed / _duration);
                    Vector3 a = _from.Position.ToUnity();
                    Vector3 b = _to.Position.ToUnity();
                    Vector3 nFrom = _from.HasSurfaceNormal ? _from.Normal.ToUnity() : Vector3.up;
                    Vector3 nTo = _to.HasSurfaceNormal ? _to.Normal.ToUnity() : Vector3.up;
                    Vector3 arcAxis = (nFrom + nTo);
                    arcAxis = arcAxis.sqrMagnitude > 0.09f ? arcAxis.normalized : Vector3.up;
                    Vector3 pos = Vector3.Lerp(a, b, t) + arcAxis * (Mathf.Sin(t * Mathf.PI) * _arcHeight);

                    if (_tf != null && _tf.Transform != null)
                    {
                        _tf.Transform.position = pos;
                        if (_to.HasSurfaceNormal)
                        {
                            Vector3 n = Vector3.Slerp(_from.HasSurfaceNormal ? _from.Normal.ToUnity() : Vector3.up, _to.Normal.ToUnity(), t);
                            Vector3 fwd = (b - a);
                            fwd = Vector3.ProjectOnPlane(fwd, n);
                            if (fwd.sqrMagnitude > 1e-4f)
                            {
                                _tf.Transform.rotation = Quaternion.LookRotation(fwd.normalized, n);
                            }
                        }
                    }

                    if (_move.IsBound)
                    {
                        _move.Submit(NavSurfaceMoveIntent.Halt, priority: 80f, Path);
                    }

                    return t >= 1f ? ActivityStatus.Succeeded() : ActivityStatus.Running;
                }
            }
        }
    }

    /// <summary>
    /// Automatically stitches SurfaceVoxelNavDomain nodes with nearby VolumetricOctreeNavDomain air leaves
    /// so hybrid creatures (harpies, winged insects, jumping drones) can crawl on floors/walls AND take off into 3D flight!
    /// </summary>
    [Serializable]
    public sealed class SurfaceAirPortalGeneratorModel : AliveNavLinkGeneratorModel
    {
        public float maxTakeoffDistance = 3.5f;
        public float portalSpacing = 4.0f;
        public float takeoffCostMultiplier = 1.35f;
        public LayerMask obstacleMask = 1 << 0;

        public override void GenerateLinks(NavigationWorld world, Bounds scanBounds, List<INavigationLink> outputLinks)
        {
            SurfaceVoxelNavDomain? surface = null;
            VolumetricOctreeNavDomain? air = null;

            for (int i = 0; i < world.Domains.Count; i++)
            {
                if (surface == null && world.Domains[i] is SurfaceVoxelNavDomain s) surface = s;
                if (air == null && world.Domains[i] is VolumetricOctreeNavDomain a) air = a;
            }

            if (surface == null || air == null) return;

            var candidateIds = new List<int>(128);
            surface.CollectNodesInBounds(scanBounds, candidateIds);

            var placedAnchors = new NavPointSpacingHash(Mathf.Max(1f, portalSpacing));
            var airProfile = new NavigationAgentProfile(radius: 0.25f, surfacePolicy: AirVolumeOnlyPolicy.Instance);
            using var dummyScope = new KnowledgeScope("portal_gen");
            var query = new NavQueryContext(new AgentId("portal_gen"), airProfile, dummyScope, new CapabilityMap(), default);
            var ability = requiredAbility.IsAssigned ? requiredAbility.ToAbilityTag() : new NavAbilityTag("nav.fly");

            for (int i = 0; i < candidateIds.Count; i++)
            {
                int surfIdx = candidateIds[i];
                if (!surface.TryGetNodePose(surfIdx, out var surfPose)) continue;
                Vector3 surfPos = surfPose.Position.ToUnity();
                Vector3 surfNorm = surfPose.Normal.ToUnity();

                if (placedAnchors.IsNearExisting(surfPos)) continue;

                Vector3 probeAirPos = surfPos + surfNorm * Mathf.Min(maxTakeoffDistance * 0.7f, 2.2f);
                if (!air.TrySampleNearest(probeAirPos.ToNav(), in query, maxTakeoffDistance, out var airNode, out var airPose))
                {
                    continue;
                }

                Vector3 airPos = airPose.Position.ToUnity();
                if (Physics.Linecast(surfPos + surfNorm * 0.2f, airPos, obstacleMask, QueryTriggerInteraction.Ignore))
                {
                    continue;
                }

                placedAnchors.Add(surfPos);
                outputLinks.Add(new InterpolatedMotionTraversalLink(
                    $"surface_air_{surfIdx}_{airNode.LocalNodeId}",
                    new NavNodeRef(surface.Id, surfIdx),
                    airNode,
                    surfPose,
                    airPose,
                    ability,
                    bidirectional: true,
                    arcHeight: 0.25f,
                    costMultiplier: takeoffCostMultiplier,
                    speedMultiplier: traversalSpeedMultiplier));
            }
        }
    }
}
