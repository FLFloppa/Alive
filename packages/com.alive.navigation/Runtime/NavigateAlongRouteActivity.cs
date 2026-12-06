#nullable enable
using System;
using Alive.Core;
using Alive.Intents;

namespace Alive.Navigation
{
    public sealed class NavigationTracePayload : ITracePayload
    {
        public string EventKind { get; }
        public string Detail { get; }

        public NavigationTracePayload(string eventKind, string detail)
        {
            EventKind = eventKind;
            Detail = detail;
        }
    }

    /// <summary>
    /// First-class Alive Activity that plans and executes a composite multi-domain NavigationRoute:
    /// - Continuous surface/volume segments submit 6-DOF NavSurfaceMoveIntent (with optional ILocalAvoidanceSolver).
    /// - Smart Traversal Link segments optionally execute PreconditionUnlockActivity, approach PrerequisiteAnchor
    ///   (e.g. remote elevator call button), and dynamically mount link.CreateTraversalActivity via IDynamicActivityHost
    ///   with full SoftStop, ForceAbort, Live Debugger hierarchy inspection, and WorldVersion auto-replanning!
    /// </summary>
    public sealed class NavigateAlongRouteDefinition : IActivityDefinition
    {
        public static readonly OutcomeTag DestinationMissingTag = new OutcomeTag("navigation.destination_missing");
        public static readonly OutcomeTag NoRouteFoundTag = new OutcomeTag("navigation.no_route_found");
        public static readonly OutcomeTag LinkTraversalFailedTag = new OutcomeTag("navigation.link_failed");

        public NodeId Id { get; }
        private readonly FactKey<NavVec3> _destinationKey;
        private readonly float _speedOverride;
        private readonly float _arrivalRadius;
        private readonly float _intentPriority;
        private readonly float _sampleRadius;
        private readonly int _maxExpansionsPerTick;
        private readonly bool _completeOnArrival;

        public NavigateAlongRouteDefinition(
            NodeId id,
            FactKey<NavVec3> destinationKey,
            float speedOverride = 0f,
            float arrivalRadius = 0.5f,
            float intentPriority = 30f,
            float sampleRadius = 4f,
            int maxExpansionsPerTick = 256,
            bool completeOnArrival = true)
        {
            Id = id;
            _destinationKey = destinationKey ?? throw new ArgumentNullException(nameof(destinationKey));
            _speedOverride = speedOverride;
            _arrivalRadius = MathF.Max(0.1f, arrivalRadius);
            _intentPriority = intentPriority;
            _sampleRadius = MathF.Max(0.5f, sampleRadius);
            _maxExpansionsPerTick = Math.Max(16, maxExpansionsPerTick);
            _completeOnArrival = completeOnArrival;
        }

        public IActivityInstance Bind(IBindContext context)
        {
            var world = context.Capabilities.Require<INavigationWorld>();
            context.Capabilities.TryResolve<INavigationProfileProvider>(out var profileProvider);
            var profile = profileProvider != null
                ? profileProvider.GetActiveProfile(context.AgentId, context.Knowledge)
                : context.Capabilities.Require<NavigationAgentProfile>();
            var body = context.Capabilities.Require<INavigationBodyCapability>();
            var moveChannel = context.Capabilities.Require<IIntentSubmissionBus>().BindChannel(NavigationChannels.SurfaceMovement);

            context.Capabilities.TryResolve<INavigationPlanner>(out var planner);
            context.Capabilities.TryResolve<ITraversalPreconditionResolver>(out var precondResolver);
            context.Capabilities.TryResolve<ILocalAvoidanceSolver>(out var avoidance);
            context.Capabilities.TryResolve<INavigationCrowdObserver>(out var crowd);

            return new Instance(
                context.CurrentPath,
                Id,
                world,
                planner ?? new BudgetedNavigationPlanner(),
                profile,
                profileProvider,
                body,
                moveChannel,
                context.Knowledge,
                context.Capabilities,
                context.DynamicHost,
                context.Knowledge.BindRead(_destinationKey),
                precondResolver,
                avoidance,
                crowd,
                _speedOverride,
                _arrivalRadius,
                _intentPriority,
                _sampleRadius,
                _maxExpansionsPerTick,
                _completeOnArrival);
        }

        private sealed class Instance : ActivityInstanceBase, IActivityHierarchy, IDiagnosticInspectable
        {
            private enum ExecStage : byte
            {
                Planning = 0,
                MovingToPose = 1,
                UnlockingPrecondition = 2,
                ApproachingPrerequisite = 3,
                ExecutingLink = 4
            }

            private readonly NodeId _mountId;
            private readonly INavigationWorld _world;
            private readonly INavigationPlanner _planner;
            private readonly NavigationAgentProfile _staticProfile;
            private readonly INavigationProfileProvider? _profileProvider;
            private readonly INavigationBodyCapability _body;
            private readonly IntentChannelWriter<NavSurfaceMoveIntent> _move;
            private readonly IKnowledgeScope _knowledge;
            private readonly ICapabilityResolver _capabilities;
            private readonly IDynamicActivityHost _dynamicHost;
            private readonly FactReader<NavVec3> _destReader;
            private readonly ITraversalPreconditionResolver? _precondResolver;
            private readonly ILocalAvoidanceSolver? _avoidance;
            private readonly INavigationCrowdObserver? _crowd;
            private readonly float _speedOverride;
            private readonly float _arrivalRadius;
            private readonly float _priority;
            private readonly float _sampleRadius;
            private readonly int _maxExpansionsPerTick;
            private readonly bool _completeOnArrival;

            private readonly NavigationRoute _route = new NavigationRoute();
            private readonly LocalAvoidanceNeighbor[] _neighborBuffer = new LocalAvoidanceNeighbor[16];

            private NavSearchSession? _activeSearch;
            private IActivityInstance? _mountedActivity;
            private NavVec3 _plannedGoal;
            private bool _hasPlannedGoal;
            private int _segmentIndex;
            private ExecStage _stage;

            public int ChildCount => _mountedActivity != null ? 1 : 0;
            public IActivityInstance GetChild(int index) => _mountedActivity!;

            public Instance(
                NodePath path,
                NodeId mountId,
                INavigationWorld world,
                INavigationPlanner planner,
                NavigationAgentProfile profile,
                INavigationProfileProvider? profileProvider,
                INavigationBodyCapability body,
                IntentChannelWriter<NavSurfaceMoveIntent> move,
                IKnowledgeScope knowledge,
                ICapabilityResolver capabilities,
                IDynamicActivityHost dynamicHost,
                FactReader<NavVec3> destReader,
                ITraversalPreconditionResolver? precondResolver,
                ILocalAvoidanceSolver? avoidance,
                INavigationCrowdObserver? crowd,
                float speedOverride,
                float arrivalRadius,
                float priority,
                float sampleRadius,
                int maxExpansionsPerTick,
                bool completeOnArrival) : base(path)
            {
                _mountId = mountId;
                _world = world;
                _planner = planner;
                _staticProfile = profile;
                _profileProvider = profileProvider;
                _body = body;
                _move = move;
                _knowledge = knowledge;
                _capabilities = capabilities;
                _dynamicHost = dynamicHost;
                _destReader = destReader;
                _precondResolver = precondResolver;
                _avoidance = avoidance;
                _crowd = crowd;
                _speedOverride = speedOverride;
                _arrivalRadius = arrivalRadius;
                _priority = priority;
                _sampleRadius = sampleRadius;
                _maxExpansionsPerTick = maxExpansionsPerTick;
                _completeOnArrival = completeOnArrival;
            }

            protected override ActivityStatus OnEnter(in TickContext tick)
            {
                CleanupDynamicState();
                return Step(in tick);
            }

            protected override ActivityStatus OnTick(in TickContext tick) => Step(in tick);

            protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
            {
                if (_mountedActivity != null && _mountedActivity.Phase is ActivityPhase.Running or ActivityPhase.Stopping)
                {
                    return _mountedActivity.RequestStop(in tick, reason);
                }

                _move.Submit(NavSurfaceMoveIntent.Halt, _priority, Path);
                return ActivityStatus.Stopped(reason);
            }

            protected override void OnExit(in TickContext tick, ActivityOutcome outcome) => CleanupDynamicState();

            protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
            {
                if (_mountedActivity != null && _mountedActivity.Phase is ActivityPhase.Running or ActivityPhase.Stopping)
                {
                    _mountedActivity.ForceAbort(in tick, reason);
                }

                _move.Submit(NavSurfaceMoveIntent.Halt, _priority, Path);
                CleanupDynamicState();
            }

            protected override void OnDispose() => CleanupDynamicState();

            public void WriteDiagnostics(IDiagnosticWriter writer)
            {
                writer.WriteField("Stage", _stage.ToString());
                writer.WriteField("Segment", $"{_segmentIndex}/{_route.SegmentCount}");
                writer.WriteField("RouteCost", _route.TotalEstimatedCost.ToString("0.##"));
                writer.WriteField("WorldVersion", _world.WorldVersion.ToString());
            }

            private ActivityStatus Step(in TickContext tick)
            {
                // If we are inside an active mounted TraversalActivity or PreconditionUnlockActivity, let it run!
                if (_mountedActivity != null)
                {
                    var status = _mountedActivity.Tick(in tick);
                    if (status.IsActive || Phase == ActivityPhase.Stopping)
                    {
                        return status;
                    }

                    bool succeeded = status.Outcome.IsSucceeded;
                    DisposeMounted();

                    if (!succeeded)
                    {
                        RecordTrace(in tick, "navigation.mounted_failed", status.Outcome.ToString());
                        // Replan once if world changed; otherwise surface failure
                        if (_route.CapturedWorldVersion != _world.WorldVersion && _destReader.TryGet(out var retryGoal))
                        {
                            BeginSearch(in retryGoal, in tick);
                            return ActivityStatus.Running;
                        }

                        return ActivityStatus.Failed(LinkTraversalFailedTag);
                    }

                    if (_stage == ExecStage.UnlockingPrecondition)
                    {
                        return EnterLinkStageAfterUnlock(in tick);
                    }

                    // Finished link traversal -> advance to next segment!
                    _segmentIndex++;
                    return AdvanceToCurrentSegment(in tick);
                }

                if (!_destReader.TryGet(out var goal))
                {
                    _move.Submit(NavSurfaceMoveIntent.Halt, _priority, Path);
                    return ActivityStatus.Failed(DestinationMissingTag);
                }

                // Check arrival at final goal
                float goalDistSq = NavVec3.DistanceSquared(_body.Position, in goal);
                if (_completeOnArrival && goalDistSq <= _arrivalRadius * _arrivalRadius && _route.IsValid && _segmentIndex >= _route.SegmentCount)
                {
                    _move.Submit(NavSurfaceMoveIntent.Halt, _priority, Path);
                    return ActivityStatus.Succeeded();
                }

                // Replan if no route yet, goal shifted significantly, or world topology changed!
                bool goalMoved = !_hasPlannedGoal || NavVec3.DistanceSquared(in _plannedGoal, in goal) > 0.25f;
                bool worldChanged = _route.IsValid && _route.CapturedWorldVersion != _world.WorldVersion;

                if (_activeSearch == null && (!_route.IsValid || goalMoved || worldChanged))
                {
                    BeginSearch(in goal, in tick);
                }

                // Step budgeted time-sliced A*
                if (_activeSearch != null)
                {
                    var query = CreateQuery(in tick);
                    if (!_planner.StepTimeSlicedSearch(_activeSearch, in query, _maxExpansionsPerTick, out bool found))
                    {
                        return ActivityStatus.Running;
                    }

                    _planner.ReleaseSearch(_activeSearch);
                    _activeSearch = null;

                    if (!found || !_route.IsValid)
                    {
                        _move.Submit(NavSurfaceMoveIntent.Halt, _priority, Path);
                        RecordTrace(in tick, "navigation.no_route", goal.ToString());
                        return ActivityStatus.Failed(NoRouteFoundTag);
                    }

                    _segmentIndex = 0;
                    RecordTrace(in tick, "navigation.route_ready", $"segments={_route.SegmentCount}, cost={_route.TotalEstimatedCost:0.##}");
                    return AdvanceToCurrentSegment(in tick);
                }

                return ExecuteCurrentSegment(in tick);
            }

            private void BeginSearch(in NavVec3 goal, in TickContext tick)
            {
                if (_activeSearch != null)
                {
                    _planner.ReleaseSearch(_activeSearch);
                    _activeSearch = null;
                }

                _plannedGoal = goal;
                _hasPlannedGoal = true;
                _stage = ExecStage.Planning;
                var query = CreateQuery(in tick);
                _activeSearch = _planner.BeginTimeSlicedSearch(
                    _world,
                    _body.Position,
                    in goal,
                    in query,
                    _route,
                    _sampleRadius);
            }

            private ActivityStatus AdvanceToCurrentSegment(in TickContext tick)
            {
                if (_segmentIndex >= _route.SegmentCount)
                {
                    _move.Submit(NavSurfaceMoveIntent.Halt, _priority, Path);
                    return _completeOnArrival ? ActivityStatus.Succeeded() : ActivityStatus.Running;
                }

                var seg = _route.Segments[_segmentIndex];
                if (!seg.IsLink)
                {
                    _stage = ExecStage.MovingToPose;
                    return ExecuteCurrentSegment(in tick);
                }

                // Smart Traversal Link segment!
                if (seg.PreconditionUnlockActivity != null)
                {
                    _stage = ExecStage.UnlockingPrecondition;
                    return MountAndEnter(seg.PreconditionUnlockActivity, "unlock", in tick);
                }

                return EnterLinkStageAfterUnlock(in tick);
            }

            private ActivityStatus EnterLinkStageAfterUnlock(in TickContext tick)
            {
                var seg = _route.Segments[_segmentIndex];
                if (seg.HasPrerequisiteAnchor)
                {
                    float distSq = NavVec3.DistanceSquared(_body.Position, in seg.PrerequisiteAnchor);
                    if (distSq > _arrivalRadius * _arrivalRadius)
                    {
                        _stage = ExecStage.ApproachingPrerequisite;
                        return ExecuteCurrentSegment(in tick);
                    }
                }

                return MountLinkTraversal(in seg, in tick);
            }

            private ActivityStatus ExecuteCurrentSegment(in TickContext tick)
            {
                if (_segmentIndex >= _route.SegmentCount)
                {
                    _move.Submit(NavSurfaceMoveIntent.Halt, _priority, Path);
                    return _completeOnArrival ? ActivityStatus.Succeeded() : ActivityStatus.Running;
                }

                var seg = _route.Segments[_segmentIndex];
                if (_stage == ExecStage.ApproachingPrerequisite)
                {
                    if (NavVec3.DistanceSquared(_body.Position, in seg.PrerequisiteAnchor) <= _arrivalRadius * _arrivalRadius)
                    {
                        return MountLinkTraversal(in seg, in tick);
                    }

                    SubmitMove(in seg.PrerequisiteAnchor, _body.SurfaceNormal, in tick);
                    return ActivityStatus.Running;
                }

                if (seg.IsLink)
                {
                    return MountLinkTraversal(in seg, in tick);
                }

                // Moving toward surface or volumetric waypoint
                if (NavVec3.DistanceSquared(_body.Position, in seg.TargetPose.Position) <= _arrivalRadius * _arrivalRadius)
                {
                    _segmentIndex++;
                    return AdvanceToCurrentSegment(in tick);
                }

                SubmitMove(in seg.TargetPose.Position, in seg.TargetPose.Normal, in tick);
                return ActivityStatus.Running;
            }

            private ActivityStatus MountLinkTraversal(in NavigationSegment seg, in TickContext tick)
            {
                var link = seg.Link!;
                var fromPose = seg.LinkReversed ? link.ExitPose : link.EntryPose;
                var toPose = seg.LinkReversed ? link.EntryPose : link.ExitPose;
                var req = new NavTraversalExecutionRequest(
                    tick.AgentId,
                    in fromPose,
                    in toPose,
                    seg.LinkReversed,
                    _knowledge,
                    _capabilities);

                var traversalDef = link.CreateTraversalActivity(in req);
                _stage = ExecStage.ExecutingLink;
                RecordTrace(in tick, "navigation.link_enter", link.LinkId);
                return MountAndEnter(traversalDef, link.LinkId, in tick);
            }

            private ActivityStatus MountAndEnter(IActivityDefinition def, string label, in TickContext tick)
            {
                DisposeMounted();
                _mountedActivity = _dynamicHost.Mount(def, new NodeId($"{_mountId.Value}_{label}"));
                var status = _mountedActivity.Enter(in tick);
                if (status.IsCompleted)
                {
                    bool ok = status.Outcome.IsSucceeded;
                    DisposeMounted();
                    if (!ok) return ActivityStatus.Failed(LinkTraversalFailedTag);

                    if (_stage == ExecStage.UnlockingPrecondition)
                    {
                        return EnterLinkStageAfterUnlock(in tick);
                    }

                    _segmentIndex++;
                    return AdvanceToCurrentSegment(in tick);
                }

                return status;
            }

            private NavigationAgentProfile ResolveProfile(AgentId agentId)
                => _profileProvider != null ? _profileProvider.GetActiveProfile(agentId, _knowledge) : _staticProfile;

            private void SubmitMove(in NavVec3 targetPos, in NavVec3 targetNormal, in TickContext tick)
            {
                var profile = ResolveProfile(tick.AgentId);
                float speed = _speedOverride > 0f ? _speedOverride : profile.MoveSpeed;
                NavVec3 toTarget = targetPos - _body.Position;
                NavVec3 dir = toTarget.Normalized;

                if (_avoidance != null && _crowd != null)
                {
                    int nCount = _crowd.CollectNearbyNeighbors(tick.AgentId, _body.Position, profile.Radius * 5f, _neighborBuffer);
                    if (nCount > 0)
                    {
                        var prefVel = dir * speed;
                        var activeNormal = targetNormal.LengthSquared > 0.01f ? targetNormal : _body.SurfaceNormal;
                        var resolvedVel = _avoidance.ResolveVelocity(
                            new LocalAvoidanceQuery(tick.AgentId, _body.Position, _body.Velocity, in activeNormal, profile.Radius, in prefVel, speed),
                            new ReadOnlySpan<LocalAvoidanceNeighbor>(_neighborBuffer, 0, nCount));

                        float resolvedSpeed = resolvedVel.Length;
                        dir = resolvedSpeed > 1e-4f ? resolvedVel * (1f / resolvedSpeed) : dir;
                        speed = resolvedSpeed;
                    }
                }

                _move.Submit(new NavSurfaceMoveIntent(in targetPos, in targetNormal, in dir, speed, _arrivalRadius), _priority, Path);
            }

            private NavQueryContext CreateQuery(in TickContext tick)
            {
                var time = tick.Time;
                return new NavQueryContext(tick.AgentId, ResolveProfile(tick.AgentId), _knowledge, _capabilities, in time, _precondResolver);
            }

            private void DisposeMounted()
            {
                if (_mountedActivity != null)
                {
                    _mountedActivity.Dispose();
                    _mountedActivity = null;
                }
            }

            private void CleanupDynamicState()
            {
                DisposeMounted();
                if (_activeSearch != null)
                {
                    _planner.ReleaseSearch(_activeSearch);
                    _activeSearch = null;
                }

                _route.Clear();
                _hasPlannedGoal = false;
                _segmentIndex = 0;
                _stage = ExecStage.Planning;
            }

            private void RecordTrace(in TickContext tick, string kind, string detail)
            {
                if (tick.Trace is { IsEnabled: true } trace)
                {
                    trace.Record(new TraceRecord(
                        tick.AgentId,
                        tick.Time.TickIndex,
                        tick.Time.ElapsedSeconds,
                        Path,
                        new NavigationTracePayload(kind, detail)));
                }
            }
        }
    }

    public sealed class NavigationModule : IAliveModule
    {
        public string ModuleId => "com.alive.navigation";

        public void Register(IAliveCatalogBuilder builder)
        {
            builder.RegisterType<NavigateAlongRouteDefinition>("alive.navigation.navigate_along_route", "Navigate Along Route");
        }
    }
}
