#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;

namespace Alive.Navigation
{
    /// <summary>
    /// Single step of a computed multi-domain route: either continuous surface/volume travel to TargetPose
    /// or an interactive Smart Traversal Link (IsLink == true) with optional prerequisite anchor and unlock activity.
    /// </summary>
    public readonly struct NavigationSegment
    {
        public readonly NavPose TargetPose;
        public readonly NavNodeRef TargetNode;
        public readonly INavigationLink? Link;
        public readonly bool LinkReversed;
        public readonly bool HasPrerequisiteAnchor;
        public readonly NavVec3 PrerequisiteAnchor;
        public readonly IActivityDefinition? PreconditionUnlockActivity;
        public readonly float EstimatedCost;

        public bool IsLink => Link != null;

        public NavigationSegment(
            in NavPose targetPose,
            NavNodeRef targetNode,
            float estimatedCost,
            INavigationLink? link = null,
            bool linkReversed = false,
            bool hasPrerequisiteAnchor = false,
            NavVec3 prerequisiteAnchor = default,
            IActivityDefinition? preconditionUnlockActivity = null)
        {
            TargetPose = targetPose;
            TargetNode = targetNode;
            EstimatedCost = estimatedCost;
            Link = link;
            LinkReversed = linkReversed;
            HasPrerequisiteAnchor = hasPrerequisiteAnchor;
            PrerequisiteAnchor = prerequisiteAnchor;
            PreconditionUnlockActivity = preconditionUnlockActivity;
        }
    }

    /// <summary>
    /// Reusable container holding a solved multi-domain route (zero-GC when reused across replans).
    /// </summary>
    public sealed class NavigationRoute
    {
        private readonly List<NavigationSegment> _segments = new List<NavigationSegment>(32);

        public IReadOnlyList<NavigationSegment> Segments => _segments;
        public int SegmentCount => _segments.Count;
        public float TotalEstimatedCost { get; private set; }
        public long CapturedWorldVersion { get; private set; }
        public bool IsValid { get; private set; }

        public void Clear()
        {
            _segments.Clear();
            TotalEstimatedCost = 0f;
            CapturedWorldVersion = 0;
            IsValid = false;
        }

        internal void BeginWrite(long worldVersion)
        {
            _segments.Clear();
            TotalEstimatedCost = 0f;
            CapturedWorldVersion = worldVersion;
            IsValid = false;
        }

        internal void AddSegment(in NavigationSegment segment)
        {
            _segments.Add(segment);
        }

        internal void Complete(float totalCost)
        {
            TotalEstimatedCost = totalCost;
            IsValid = _segments.Count > 0;
        }

        internal List<NavigationSegment> InternalList => _segments;
    }

    /// <summary>
    /// Explicit world-owned container of all navigation domains and Smart Traversal Links (zero global singletons).
    /// Passed to Agents as a Capability.
    /// </summary>
    public interface INavigationWorld
    {
        long WorldVersion { get; }
        IReadOnlyList<INavigationDomain> Domains { get; }
        IReadOnlyList<INavigationLink> Links { get; }

        event Action<NavBounds>? BoundsInvalidated;

        void RegisterDomain(INavigationDomain domain);
        bool UnregisterDomain(NavDomainId id);
        bool TryGetDomain(NavDomainId id, out INavigationDomain domain);

        void RegisterLink(INavigationLink link);
        bool UnregisterLink(INavigationLink link);
        void CollectLinksFrom(NavNodeRef node, IList<(INavigationLink Link, bool Reversed)> output);

        bool TrySampleNearest(in NavVec3 position, in NavQueryContext query, float maxRadius, out NavNodeRef node, out NavPose pose);
        bool TryGetNodePose(NavNodeRef node, out NavPose pose);
        void InvalidateBounds(in NavBounds bounds);
    }

    public sealed class NavigationWorld : INavigationWorld
    {
        private readonly List<INavigationDomain> _domains = new List<INavigationDomain>(8);
        private readonly Dictionary<NavDomainId, INavigationDomain> _domainsById = new Dictionary<NavDomainId, INavigationDomain>();
        private readonly List<INavigationLink> _links = new List<INavigationLink>(32);
        private readonly Dictionary<NavNodeRef, List<(INavigationLink Link, bool Reversed)>> _linksByNode
            = new Dictionary<NavNodeRef, List<(INavigationLink, bool)>>();

        private long _worldVersion = 1;

        public long WorldVersion => _worldVersion;
        public IReadOnlyList<INavigationDomain> Domains => _domains;
        public IReadOnlyList<INavigationLink> Links => _links;

        public event Action<NavBounds>? BoundsInvalidated;

        public void RegisterDomain(INavigationDomain domain)
        {
            if (domain == null) throw new ArgumentNullException(nameof(domain));
            if (_domainsById.TryGetValue(domain.Id, out var existing))
            {
                _domains.Remove(existing);
            }

            _domainsById[domain.Id] = domain;
            _domains.Add(domain);
            _worldVersion++;
        }

        public bool UnregisterDomain(NavDomainId id)
        {
            if (!_domainsById.TryGetValue(id, out var existing)) return false;
            _domainsById.Remove(id);
            _domains.Remove(existing);
            _worldVersion++;
            return true;
        }

        public bool TryGetDomain(NavDomainId id, out INavigationDomain domain)
            => _domainsById.TryGetValue(id, out domain!);

        public void RegisterLink(INavigationLink link)
        {
            if (link == null) throw new ArgumentNullException(nameof(link));
            if (_links.Contains(link)) return;

            _links.Add(link);
            IndexLinkEndpoint(link.EntryNode, link, reversed: false);
            if (link.IsBidirectional)
            {
                IndexLinkEndpoint(link.ExitNode, link, reversed: true);
            }

            _worldVersion++;
        }

        public bool UnregisterLink(INavigationLink link)
        {
            if (link == null || !_links.Remove(link)) return false;
            RemoveLinkEndpoint(link.EntryNode, link);
            if (link.IsBidirectional)
            {
                RemoveLinkEndpoint(link.ExitNode, link);
            }

            _worldVersion++;
            return true;
        }

        public void RebuildLinkIndex()
        {
            _linksByNode.Clear();
            for (int i = 0; i < _links.Count; i++)
            {
                var link = _links[i];
                IndexLinkEndpoint(link.EntryNode, link, reversed: false);
                if (link.IsBidirectional)
                {
                    IndexLinkEndpoint(link.ExitNode, link, reversed: true);
                }
            }

            _worldVersion++;
        }

        public void CollectLinksFrom(NavNodeRef node, IList<(INavigationLink Link, bool Reversed)> output)
        {
            if (_linksByNode.TryGetValue(node, out var list))
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].Link.IsEnabled)
                    {
                        output.Add(list[i]);
                    }
                }
            }
        }

        public bool TrySampleNearest(in NavVec3 position, in NavQueryContext query, float maxRadius, out NavNodeRef node, out NavPose pose)
        {
            node = NavNodeRef.Invalid;
            pose = default;
            float bestDistSq = float.PositiveInfinity;
            bool found = false;

            for (int i = 0; i < _domains.Count; i++)
            {
                if (_domains[i].TrySampleNearest(in position, in query, maxRadius, out var candNode, out var candPose))
                {
                    if (!query.Profile.AcceptsPose(in candPose)) continue;
                    float dSq = NavVec3.DistanceSquared(in position, in candPose.Position);
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        node = candNode;
                        pose = candPose;
                        found = true;
                    }
                }
            }

            return found;
        }

        public bool TryGetNodePose(NavNodeRef node, out NavPose pose)
        {
            if (node.IsValid && _domainsById.TryGetValue(node.Domain, out var domain))
            {
                return domain.TryGetNodePose(node.LocalNodeId, out pose);
            }

            pose = default;
            return false;
        }

        public void InvalidateBounds(in NavBounds bounds)
        {
            for (int i = 0; i < _domains.Count; i++)
            {
                _domains[i].InvalidateBounds(in bounds);
            }

            _worldVersion++;
            BoundsInvalidated?.Invoke(bounds);
        }

        private void IndexLinkEndpoint(NavNodeRef node, INavigationLink link, bool reversed)
        {
            if (!node.IsValid) return;
            if (!_linksByNode.TryGetValue(node, out var list))
            {
                list = new List<(INavigationLink, bool)>(2);
                _linksByNode[node] = list;
            }

            list.Add((link, reversed));
        }

        private void RemoveLinkEndpoint(NavNodeRef node, INavigationLink link)
        {
            if (!node.IsValid || !_linksByNode.TryGetValue(node, out var list)) return;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(list[i].Link, link))
                {
                    list.RemoveAt(i);
                }
            }
        }
    }

    // ==================== BUDGETED ZERO-GC MULTI-DOMAIN A* PLANNER ====================

    public interface INavigationPlanner
    {
        bool TryPlanRoute(
            INavigationWorld world,
            in NavVec3 startPosition,
            in NavVec3 goalPosition,
            in NavQueryContext query,
            NavigationRoute outputRoute,
            float sampleRadius = 4f,
            int maxExpansions = 4096);

        NavSearchSession BeginTimeSlicedSearch(
            INavigationWorld world,
            in NavVec3 startPosition,
            in NavVec3 goalPosition,
            in NavQueryContext query,
            NavigationRoute outputRoute,
            float sampleRadius = 4f,
            int maxTotalExpansions = 8192);

        bool StepTimeSlicedSearch(NavSearchSession session, in NavQueryContext query, int maxExpansionsThisStep, out bool succeeded);
        void ReleaseSearch(NavSearchSession session);
    }

    /// <summary>
    /// Pooled, time-sliceable A* search state enabling zero-GC multi-frame pathfinding across hundreds of agents.
    /// </summary>
    public sealed class NavSearchSession
    {
        internal struct NodeRecord
        {
            public NavNodeRef Node;
            public NavPose Pose;
            public int ParentIndex;
            public float G;
            public float F;
            public bool Closed;
            public INavigationLink? ViaLink;
            public bool LinkReversed;
            public bool HasPrerequisiteAnchor;
            public NavVec3 PrerequisiteAnchor;
            public IActivityDefinition? UnlockActivity;
            public float SegmentCost;
        }

        internal INavigationWorld? World;
        internal NavigationRoute? OutputRoute;
        internal NavNodeRef GoalNode;
        internal NavPose GoalPose;
        internal NavVec3 RawGoalPosition;
        internal int MaxTotalExpansions;
        internal int ExpansionsDone;
        internal bool IsComplete;
        internal bool Succeeded;

        internal readonly List<NodeRecord> Records = new List<NodeRecord>(256);
        internal readonly Dictionary<NavNodeRef, int> NodeToRecordIndex = new Dictionary<NavNodeRef, int>(256);
        internal readonly List<int> OpenHeap = new List<int>(256);
        internal readonly List<NavEdge> NeighborScratch = new List<NavEdge>(32);
        internal readonly List<(INavigationLink Link, bool Reversed)> LinkScratch = new List<(INavigationLink, bool)>(8);
        internal readonly List<NavigationSegment> ReverseScratch = new List<NavigationSegment>(64);

        public bool IsFinished => IsComplete;
        public bool DidSucceed => Succeeded;
        public int ExpansionsExecuted => ExpansionsDone;

        internal void Reset()
        {
            World = null;
            OutputRoute = null;
            GoalNode = NavNodeRef.Invalid;
            GoalPose = default;
            RawGoalPosition = NavVec3.Zero;
            MaxTotalExpansions = 0;
            ExpansionsDone = 0;
            IsComplete = false;
            Succeeded = false;
            Records.Clear();
            NodeToRecordIndex.Clear();
            OpenHeap.Clear();
            NeighborScratch.Clear();
            LinkScratch.Clear();
            ReverseScratch.Clear();
        }

        internal void HeapPush(int recordIndex)
        {
            OpenHeap.Add(recordIndex);
            SiftUp(OpenHeap.Count - 1);
        }

        internal int HeapPop()
        {
            int top = OpenHeap[0];
            int last = OpenHeap[OpenHeap.Count - 1];
            OpenHeap.RemoveAt(OpenHeap.Count - 1);
            if (OpenHeap.Count > 0)
            {
                OpenHeap[0] = last;
                SiftDown(0);
            }

            return top;
        }

        private void SiftUp(int i)
        {
            while (i > 0)
            {
                int parent = (i - 1) >> 1;
                if (Records[OpenHeap[i]].F < Records[OpenHeap[parent]].F)
                {
                    int tmp = OpenHeap[i];
                    OpenHeap[i] = OpenHeap[parent];
                    OpenHeap[parent] = tmp;
                    i = parent;
                }
                else
                {
                    break;
                }
            }
        }

        private void SiftDown(int i)
        {
            int count = OpenHeap.Count;
            while (true)
            {
                int left = (i << 1) + 1;
                int right = left + 1;
                int smallest = i;

                if (left < count && Records[OpenHeap[left]].F < Records[OpenHeap[smallest]].F) smallest = left;
                if (right < count && Records[OpenHeap[right]].F < Records[OpenHeap[smallest]].F) smallest = right;

                if (smallest != i)
                {
                    int tmp = OpenHeap[i];
                    OpenHeap[i] = OpenHeap[smallest];
                    OpenHeap[smallest] = tmp;
                    i = smallest;
                }
                else
                {
                    break;
                }
            }
        }
    }

    public sealed class BudgetedNavigationPlanner : INavigationPlanner
    {
        private readonly Stack<NavSearchSession> _pool = new Stack<NavSearchSession>(16);

        public bool TryPlanRoute(
            INavigationWorld world,
            in NavVec3 startPosition,
            in NavVec3 goalPosition,
            in NavQueryContext query,
            NavigationRoute outputRoute,
            float sampleRadius = 4f,
            int maxExpansions = 4096)
        {
            var session = BeginTimeSlicedSearch(world, in startPosition, in goalPosition, in query, outputRoute, sampleRadius, maxExpansions);
            try
            {
                StepTimeSlicedSearch(session, in query, maxExpansions, out bool succeeded);
                return succeeded;
            }
            finally
            {
                ReleaseSearch(session);
            }
        }

        public NavSearchSession BeginTimeSlicedSearch(
            INavigationWorld world,
            in NavVec3 startPosition,
            in NavVec3 goalPosition,
            in NavQueryContext query,
            NavigationRoute outputRoute,
            float sampleRadius = 4f,
            int maxTotalExpansions = 8192)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            if (outputRoute == null) throw new ArgumentNullException(nameof(outputRoute));

            var session = _pool.Count > 0 ? _pool.Pop() : new NavSearchSession();
            session.Reset();
            session.World = world;
            session.OutputRoute = outputRoute;
            session.RawGoalPosition = goalPosition;
            session.MaxTotalExpansions = Math.Max(1, maxTotalExpansions);

            outputRoute.BeginWrite(world.WorldVersion);

            if (!world.TrySampleNearest(in startPosition, in query, sampleRadius, out var startNode, out var startPose) ||
                !world.TrySampleNearest(in goalPosition, in query, sampleRadius, out var goalNode, out var goalPose))
            {
                session.IsComplete = true;
                session.Succeeded = false;
                return session;
            }

            session.GoalNode = goalNode;
            session.GoalPose = goalPose;

            if (startNode == goalNode)
            {
                outputRoute.AddSegment(new NavigationSegment(in goalPose, goalNode, 0f));
                outputRoute.Complete(0f);
                session.IsComplete = true;
                session.Succeeded = true;
                return session;
            }

            float h = EstimateHeuristic(world, in startPose, in goalPose, startNode.Domain, in query);
            session.Records.Add(new NavSearchSession.NodeRecord
            {
                Node = startNode,
                Pose = startPose,
                ParentIndex = -1,
                G = 0f,
                F = h,
                Closed = false
            });
            session.NodeToRecordIndex[startNode] = 0;
            session.HeapPush(0);
            return session;
        }

        public bool StepTimeSlicedSearch(NavSearchSession session, in NavQueryContext query, int maxExpansionsThisStep, out bool succeeded)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (session.IsComplete)
            {
                succeeded = session.Succeeded;
                return true;
            }

            var world = session.World!;
            int budget = Math.Max(1, maxExpansionsThisStep);
            int stepExpansions = 0;

            while (session.OpenHeap.Count > 0 && stepExpansions < budget && session.ExpansionsDone < session.MaxTotalExpansions)
            {
                int currentIdx = session.HeapPop();
                var current = session.Records[currentIdx];
                if (current.Closed) continue;

                current.Closed = true;
                session.Records[currentIdx] = current;
                stepExpansions++;
                session.ExpansionsDone++;

                if (current.Node == session.GoalNode)
                {
                    ReconstructRoute(session, currentIdx, in query);
                    session.IsComplete = true;
                    session.Succeeded = true;
                    succeeded = true;
                    return true;
                }

                // 1. Expand intra-domain neighbors
                if (world.TryGetDomain(current.Node.Domain, out var domain))
                {
                    session.NeighborScratch.Clear();
                    domain.CollectNeighbors(current.Node.LocalNodeId, in query, session.NeighborScratch);

                    for (int i = 0; i < session.NeighborScratch.Count; i++)
                    {
                        var edge = session.NeighborScratch[i];
                        if (!query.Profile.HasAbility(edge.RequiredAbility)) continue;
                        if (!world.TryGetNodePose(edge.Target, out var nextPose)) continue;
                        if (!query.Profile.AcceptsPose(in nextPose)) continue;

                        float cost = edge.BaseCost > 0f
                            ? edge.BaseCost
                            : NavVec3.Distance(in current.Pose.Position, in nextPose.Position) / query.Profile.MoveSpeed;

                        var mods = query.Profile.CostModifiers;
                        for (int m = 0; m < mods.Count; m++)
                        {
                            cost = mods[m].ModifyEdgeCost(in current.Pose, in nextPose, cost, in query);
                            if (float.IsNaN(cost) || float.IsInfinity(cost) || cost <= 0f) break;
                        }

                        if (float.IsNaN(cost) || float.IsInfinity(cost) || cost <= 0f) continue;

                        RelaxNeighbor(
                            session,
                            world,
                            currentIdx,
                            current.G,
                            edge.Target,
                            in nextPose,
                            cost,
                            in query,
                            viaLink: null,
                            linkReversed: false,
                            hasPrereqAnchor: false,
                            prereqAnchor: default,
                            unlockActivity: null);
                    }
                }

                // 2. Expand Smart Traversal Links (elevators, doors, destructible barriers, parkour, Surface <-> Air)
                session.LinkScratch.Clear();
                world.CollectLinksFrom(current.Node, session.LinkScratch);

                for (int i = 0; i < session.LinkScratch.Count; i++)
                {
                    var (link, reversed) = session.LinkScratch[i];
                    if (!query.Profile.HasAbility(link.RequiredAbility)) continue;

                    var estimate = link.EvaluateTraversal(in query, reversed);
                    float linkCost = estimate.Cost;
                    IActivityDefinition? unlockActivity = null;

                    if (!estimate.CanTraverse)
                    {
                        if (estimate.BlockedPrecondition == null || query.PreconditionResolver == null)
                        {
                            continue;
                        }

                        var resolution = query.PreconditionResolver.Resolve(estimate.BlockedPrecondition, link, in query);
                        if (!resolution.CanResolve)
                        {
                            continue;
                        }

                        linkCost = MathF.Max(0.001f, estimate.Cost + MathF.Max(0f, resolution.EstimatedCost));
                        unlockActivity = resolution.UnlockActivity;
                    }

                    var mods = query.Profile.CostModifiers;
                    for (int m = 0; m < mods.Count; m++)
                    {
                        linkCost = mods[m].ModifyLinkCost(link, in estimate, linkCost, in query);
                        if (float.IsNaN(linkCost) || float.IsInfinity(linkCost) || linkCost <= 0f) break;
                    }

                    if (float.IsNaN(linkCost) || float.IsInfinity(linkCost) || linkCost <= 0f) continue;

                    NavNodeRef targetNode = reversed ? link.EntryNode : link.ExitNode;
                    NavPose targetPose = reversed ? link.EntryPose : link.ExitPose;
                    if (!query.Profile.AcceptsPose(in targetPose)) continue;

                    RelaxNeighbor(
                        session,
                        world,
                        currentIdx,
                        current.G,
                        targetNode,
                        in targetPose,
                        linkCost,
                        in query,
                        viaLink: link,
                        linkReversed: reversed,
                        hasPrereqAnchor: estimate.HasPrerequisiteAnchor,
                        prereqAnchor: estimate.PrerequisiteAnchor,
                        unlockActivity: unlockActivity);
                }
            }

            if (session.OpenHeap.Count == 0 || session.ExpansionsDone >= session.MaxTotalExpansions)
            {
                session.IsComplete = true;
                session.Succeeded = false;
                succeeded = false;
                return true;
            }

            succeeded = false;
            return false;
        }

        public void ReleaseSearch(NavSearchSession session)
        {
            if (session == null) return;
            session.Reset();
            if (_pool.Count < 32)
            {
                _pool.Push(session);
            }
        }

        private static void RelaxNeighbor(
            NavSearchSession session,
            INavigationWorld world,
            int parentIndex,
            float parentG,
            NavNodeRef targetNode,
            in NavPose targetPose,
            float edgeCost,
            in NavQueryContext query,
            INavigationLink? viaLink,
            bool linkReversed,
            bool hasPrereqAnchor,
            NavVec3 prereqAnchor,
            IActivityDefinition? unlockActivity)
        {
            float tentativeG = parentG + edgeCost;

            if (session.NodeToRecordIndex.TryGetValue(targetNode, out int existingIdx))
            {
                var rec = session.Records[existingIdx];
                if (rec.Closed || tentativeG >= rec.G) return;

                float h = EstimateHeuristic(world, in targetPose, in session.GoalPose, targetNode.Domain, in query);
                rec.ParentIndex = parentIndex;
                rec.G = tentativeG;
                rec.F = tentativeG + h;
                rec.ViaLink = viaLink;
                rec.LinkReversed = linkReversed;
                rec.HasPrerequisiteAnchor = hasPrereqAnchor;
                rec.PrerequisiteAnchor = prereqAnchor;
                rec.UnlockActivity = unlockActivity;
                rec.SegmentCost = edgeCost;
                session.Records[existingIdx] = rec;
                session.HeapPush(existingIdx);
            }
            else
            {
                float h = EstimateHeuristic(world, in targetPose, in session.GoalPose, targetNode.Domain, in query);
                int newIdx = session.Records.Count;
                session.Records.Add(new NavSearchSession.NodeRecord
                {
                    Node = targetNode,
                    Pose = targetPose,
                    ParentIndex = parentIndex,
                    G = tentativeG,
                    F = tentativeG + h,
                    Closed = false,
                    ViaLink = viaLink,
                    LinkReversed = linkReversed,
                    HasPrerequisiteAnchor = hasPrereqAnchor,
                    PrerequisiteAnchor = prereqAnchor,
                    UnlockActivity = unlockActivity,
                    SegmentCost = edgeCost
                });
                session.NodeToRecordIndex[targetNode] = newIdx;
                session.HeapPush(newIdx);
            }
        }

        private static float EstimateHeuristic(
            INavigationWorld world,
            in NavPose from,
            in NavPose to,
            NavDomainId domainId,
            in NavQueryContext query)
        {
            if (world.TryGetDomain(domainId, out var domain))
            {
                float h = domain.EstimateHeuristic(in from, in to, in query);
                if (h >= 0f && !float.IsNaN(h)) return h;
            }

            return NavVec3.Distance(in from.Position, in to.Position) / query.Profile.MoveSpeed;
        }

        private static void ReconstructRoute(NavSearchSession session, int goalRecordIndex, in NavQueryContext query)
        {
            session.ReverseScratch.Clear();
            float totalCost = session.Records[goalRecordIndex].G;
            int cursor = goalRecordIndex;

            while (cursor >= 0)
            {
                var rec = session.Records[cursor];
                if (rec.ParentIndex >= 0)
                {
                    session.ReverseScratch.Add(new NavigationSegment(
                        in rec.Pose,
                        rec.Node,
                        rec.SegmentCost,
                        rec.ViaLink,
                        rec.LinkReversed,
                        rec.HasPrerequisiteAnchor,
                        rec.PrerequisiteAnchor,
                        rec.UnlockActivity));
                }

                cursor = rec.ParentIndex;
            }

            var output = session.OutputRoute!;
            var rawList = session.ReverseScratch;
            var world = session.World!;

            // Reverse into outputRoute and run optional intra-domain string-pulling smoothing
            for (int i = rawList.Count - 1; i >= 0; i--)
            {
                output.AddSegment(rawList[i]);
            }

            // If the goal domain sampled a precise sub-cell pose inside a coarse leaf (e.g. large SVO air octant),
            // append the exact final pose so agents fly/walk all the way to the snapped goal rather than stopping at the cell center.
            if (output.SegmentCount > 0)
            {
                var last = output.InternalList[output.SegmentCount - 1];
                float tailDistSq = NavVec3.DistanceSquared(in last.TargetPose.Position, in session.GoalPose.Position);
                if (!last.IsLink && tailDistSq > 0.0025f)
                {
                    float tailCost = MathF.Sqrt(tailDistSq) / MathF.Max(0.1f, query.Profile.MoveSpeed);
                    output.AddSegment(new NavigationSegment(in session.GoalPose, session.GoalNode, tailCost));
                    totalCost += tailCost;
                }
            }

            SmoothContiguousMoveSegments(world, output, session.Records[0].Pose, in query);
            output.Complete(totalCost);
        }

        private static void SmoothContiguousMoveSegments(
            INavigationWorld world,
            NavigationRoute route,
            in NavPose startPose,
            in NavQueryContext query)
        {
            var segs = route.InternalList;
            if (segs.Count < 3) return;

            int anchorIdx = 0;
            while (anchorIdx < segs.Count - 2)
            {
                if (segs[anchorIdx].IsLink || segs[anchorIdx + 1].IsLink || segs[anchorIdx + 2].IsLink)
                {
                    anchorIdx++;
                    continue;
                }

                var domainId = segs[anchorIdx].TargetNode.Domain;
                if (segs[anchorIdx + 1].TargetNode.Domain != domainId || segs[anchorIdx + 2].TargetNode.Domain != domainId)
                {
                    anchorIdx++;
                    continue;
                }

                if (world.TryGetDomain(domainId, out var domain) && domain is IRouteSmootherDomain smoother)
                {
                    var fromPose = anchorIdx == 0 ? startPose : segs[anchorIdx].TargetPose;
                    var skipToPose = segs[anchorIdx + 2].TargetPose;
                    if (smoother.HasDirectLineOfTravel(in fromPose, in skipToPose, in query))
                    {
                        segs.RemoveAt(anchorIdx + 1);
                        continue;
                    }
                }

                anchorIdx++;
            }
        }
    }

    // ==================== IN-MEMORY PURE .NET GRAPH DOMAIN (TESTS & SERVER) ====================

    /// <summary>
    /// Lightweight Pure .NET navigation domain storing arbitrary 6-DOF or volumetric nodes and weighted edges.
    /// Useful for headless servers, procedural topologies, and fast deterministic unit tests.
    /// </summary>
    public sealed class SimpleGraphNavDomain : INavigationDomain
    {
        private readonly List<NavPose> _nodes = new List<NavPose>(64);
        private readonly List<List<NavEdge>> _edges = new List<List<NavEdge>>(64);
        private long _version = 1;

        public NavDomainId Id { get; }
        public long TopologyVersion => _version;
        public int NodeCount => _nodes.Count;

        public SimpleGraphNavDomain(NavDomainId id) => Id = id;

        public NavNodeRef AddNode(in NavPose pose)
        {
            int idx = _nodes.Count;
            _nodes.Add(pose);
            _edges.Add(new List<NavEdge>(4));
            _version++;
            return new NavNodeRef(Id, idx);
        }

        public void Connect(NavNodeRef from, NavNodeRef to, float baseCost = -1f, bool bidirectional = true, NavAbilityTag requiredAbility = default)
        {
            if (from.Domain != Id || to.Domain != Id) throw new ArgumentException("Nodes must belong to this domain.");
            _edges[from.LocalNodeId].Add(new NavEdge(to, baseCost, requiredAbility));
            if (bidirectional)
            {
                _edges[to.LocalNodeId].Add(new NavEdge(from, baseCost, requiredAbility));
            }

            _version++;
        }

        public bool RemoveEdge(NavNodeRef from, NavNodeRef to)
        {
            if (from.Domain != Id || from.LocalNodeId < 0 || from.LocalNodeId >= _edges.Count) return false;
            var list = _edges[from.LocalNodeId];
            bool removed = false;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i].Target == to)
                {
                    list.RemoveAt(i);
                    removed = true;
                }
            }

            if (removed) _version++;
            return removed;
        }

        public bool TrySampleNearest(in NavVec3 position, in NavQueryContext query, float maxRadius, out NavNodeRef node, out NavPose snappedPose)
        {
            float bestSq = maxRadius * maxRadius;
            int bestIdx = -1;

            for (int i = 0; i < _nodes.Count; i++)
            {
                var p = _nodes[i];
                if (!query.Profile.AcceptsPose(in p)) continue;
                float dSq = NavVec3.DistanceSquared(in position, in p.Position);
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
            for (int i = 0; i < list.Count; i++)
            {
                output.Add(list[i]);
            }
        }

        public float EstimateHeuristic(in NavPose from, in NavPose to, in NavQueryContext query)
            => NavVec3.Distance(in from.Position, in to.Position) / query.Profile.MoveSpeed;

        public void InvalidateBounds(in NavBounds bounds) => _version++;
    }

    /// <summary>
    /// Zero-rebake moving-frame decorator: wraps ANY INavigationDomain (e.g. a ship deck, train car,
    /// or moving platform built once in local space) and transforms queries/poses dynamically through INavigationReferenceFrame!
    /// </summary>
    public sealed class MovingFrameNavDomain : INavigationDomain, IRouteSmootherDomain
    {
        private readonly INavigationDomain _localDomain;
        private readonly INavigationReferenceFrame _frame;

        public NavDomainId Id => _localDomain.Id;
        public long TopologyVersion => _localDomain.TopologyVersion;
        public INavigationReferenceFrame Frame => _frame;
        public INavigationDomain LocalDomain => _localDomain;

        public MovingFrameNavDomain(INavigationDomain localDomain, INavigationReferenceFrame frame)
        {
            _localDomain = localDomain ?? throw new ArgumentNullException(nameof(localDomain));
            _frame = frame ?? throw new ArgumentNullException(nameof(frame));
        }

        public bool TrySampleNearest(in NavVec3 position, in NavQueryContext query, float maxRadius, out NavNodeRef node, out NavPose snappedPose)
        {
            var localPos = _frame.WorldToLocalPoint(in position);
            if (_localDomain.TrySampleNearest(in localPos, in query, maxRadius, out node, out var localPose))
            {
                snappedPose = ToWorldPose(in localPose);
                return true;
            }

            snappedPose = default;
            return false;
        }

        public bool TryGetNodePose(int localNodeId, out NavPose pose)
        {
            if (_localDomain.TryGetNodePose(localNodeId, out var localPose))
            {
                pose = ToWorldPose(in localPose);
                return true;
            }

            pose = default;
            return false;
        }

        public void CollectNeighbors(int localNodeId, in NavQueryContext query, IList<NavEdge> output)
            => _localDomain.CollectNeighbors(localNodeId, in query, output);

        public float EstimateHeuristic(in NavPose from, in NavPose to, in NavQueryContext query)
            => NavVec3.Distance(in from.Position, in to.Position) / query.Profile.MoveSpeed;

        public void InvalidateBounds(in NavBounds bounds)
        {
            var localMin = _frame.WorldToLocalPoint(in bounds.Min);
            var localMax = _frame.WorldToLocalPoint(in bounds.Max);
            _localDomain.InvalidateBounds(new NavBounds(in localMin, in localMax));
        }

        public bool HasDirectLineOfTravel(in NavPose from, in NavPose to, in NavQueryContext query)
        {
            if (_localDomain is IRouteSmootherDomain smoother)
            {
                var lFrom = ToLocalPose(in from);
                var lTo = ToLocalPose(in to);
                return smoother.HasDirectLineOfTravel(in lFrom, in lTo, in query);
            }

            return false;
        }

        private NavPose ToWorldPose(in NavPose local)
        {
            var pos = _frame.LocalToWorldPoint(in local.Position);
            var norm = local.HasSurfaceNormal ? _frame.LocalToWorldDirection(in local.Normal) : NavVec3.Zero;
            return new NavPose(in pos, in norm, local.Clearance, local.SurfaceTag);
        }

        private NavPose ToLocalPose(in NavPose world)
        {
            var pos = _frame.WorldToLocalPoint(in world.Position);
            var norm = world.HasSurfaceNormal ? _frame.WorldToLocalDirection(in world.Normal) : NavVec3.Zero;
            return new NavPose(in pos, in norm, world.Clearance, world.SurfaceTag);
        }
    }
}
