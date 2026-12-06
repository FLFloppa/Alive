#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;
using Alive.Intents;
using Alive.Navigation;
using Alive.Unity.Navigation;
using UnityEngine;

namespace Alive.Unity.Authoring
{
    // ==================== 1. CUSTOM MANUAL SMART TRAVERSAL LINK ====================

    /// <summary>
    /// Designer-placed Smart Traversal Link between any two Transforms (zipline, ladder, teleport, custom parkour)
    /// with optional remote Prerequisite Anchor, zero-string NavAbilityTagRef, and optional custom AliveBlueprintAsset!
    /// </summary>
    public sealed class AliveCustomTraversalLinkComponent : MonoBehaviour, IAliveSmartLinkSource
    {
        public AliveNavigationWorldComponent? navigationWorld = null;
        public Transform? entryPoint = null;
        public Transform? exitPoint = null;
        public Transform? optionalPrerequisiteAnchor = null;
        public NavAbilityTagRef requiredAbility = new NavAbilityTagRef();
        public AliveBlueprintAsset? customTraversalBlueprint = null;
        public bool bidirectional = true;
        public float baseCostSeconds = 1.5f;
        public float arcHeight = 0.6f;

        private void OnEnable()
        {
            var world = navigationWorld != null ? navigationWorld : FindAnyObjectByType<AliveNavigationWorldComponent>();
            world?.RegisterSmartLinkSource(this);
        }

        private void OnDisable()
        {
            var world = navigationWorld != null ? navigationWorld : FindAnyObjectByType<AliveNavigationWorldComponent>();
            world?.UnregisterSmartLinkSource(this);
        }

        public void RegisterLinks(AliveNavigationWorldComponent navWorld, List<INavigationLink> outputLinks)
        {
            if (!isActiveAndEnabled || entryPoint == null || exitPoint == null) return;
            if (!navWorld.TrySnapEndpoint(entryPoint.position, 3.5f, null, out var entryNode, out var entryPose)) return;
            if (!navWorld.TrySnapEndpoint(exitPoint.position, 3.5f, null, out var exitNode, out var exitPose)) return;

            var ability = requiredAbility.ToAbilityTag();
            if (customTraversalBlueprint != null && customTraversalBlueprint.RootNode != null)
            {
                outputLinks.Add(new BlueprintTraversalLink(
                    $"{name}_link",
                    entryNode,
                    exitNode,
                    entryPose,
                    exitPose,
                    ability,
                    bidirectional,
                    baseCostSeconds,
                    optionalPrerequisiteAnchor != null ? optionalPrerequisiteAnchor.position.ToNav() : (NavVec3?)null,
                    customTraversalBlueprint));
            }
            else
            {
                outputLinks.Add(new InterpolatedMotionTraversalLink(
                    $"{name}_link",
                    entryNode,
                    exitNode,
                    entryPose,
                    exitPose,
                    ability,
                    bidirectional,
                    arcHeight));
            }
        }

        private sealed class BlueprintTraversalLink : INavigationLink
        {
            private readonly float _cost;
            private readonly NavVec3? _prereq;
            private readonly AliveBlueprintAsset _blueprint;

            public string LinkId { get; }
            public NavNodeRef EntryNode { get; }
            public NavNodeRef ExitNode { get; }
            public NavPose EntryPose { get; }
            public NavPose ExitPose { get; }
            public bool IsBidirectional { get; }
            public bool IsEnabled => true;
            public NavAbilityTag RequiredAbility { get; }

            public BlueprintTraversalLink(string id, NavNodeRef entry, NavNodeRef exit, NavPose entryPose, NavPose exitPose,
                NavAbilityTag ability, bool bidirectional, float cost, NavVec3? prereq, AliveBlueprintAsset bp)
            {
                LinkId = id;
                EntryNode = entry;
                ExitNode = exit;
                EntryPose = entryPose;
                ExitPose = exitPose;
                RequiredAbility = ability;
                IsBidirectional = bidirectional;
                _cost = Mathf.Max(0.1f, cost);
                _prereq = prereq;
                _blueprint = bp;
            }

            public TraversalEstimate EvaluateTraversal(in NavQueryContext query, bool reverseDirection)
                => TraversalEstimate.Passable(_cost, prerequisiteAnchor: _prereq);

            public IActivityDefinition CreateTraversalActivity(in NavTraversalExecutionRequest request)
                => _blueprint.Compile()!;
        }
    }

    // ==================== 2. LIVE MULTI-FLOOR ELEVATOR WITH REMOTE CALL BUTTON & LIVE ETA ====================

    [Serializable]
    public sealed class ElevatorFloorStop
    {
        public string floorName = "Floor 1";
        public Transform? landingPoint = null;
        public Transform? cabinStopPoint = null;
        public Transform? remoteCallButtonPoint = null;
    }

    /// <summary>
    /// Live interactive multi-floor Elevator prefab:
    /// - Publishes Smart Traversal Links between every pair of floors in AliveNavigationWorldComponent.
    /// - Dynamically estimates REAL travel time in A* right now: (walk to remote call button + live cabin ETA + door wait + ride time)!
    ///   If stairs are faster right now, AI takes stairs; when elevator is nearby, AI detours to call button, waits, rides, and exits!
    /// - Supports power-off Precondition Hook (delegates to ITraversalPreconditionResolver if isPowered == false)
    ///   and clean SoftStop / ForceAbort if the agent is interrupted while waiting!
    /// </summary>
    public sealed class AliveElevatorComponent : MonoBehaviour, IAliveSmartLinkSource
    {
        public AliveNavigationWorldComponent? navigationWorld = null;
        public Transform? cabinTransform = null;
        public List<ElevatorFloorStop> stops = new List<ElevatorFloorStop>();
        public NavAbilityTagRef requiredAbility = new NavAbilityTagRef();
        public float cabinSpeed = 2.8f;
        public float doorDelaySeconds = 0.6f;
        public bool isPowered = true;
        public string powerPreconditionId = "elevator.power";
        public Transform? powerBreakerHint = null;
        public int currentFloorIndex = 0;

        private int _targetFloorIndex;
        private bool _isMoving;
        private float _extraDelaySeconds;

        public int CurrentFloorIndex => currentFloorIndex;
        public bool IsMoving => _isMoving;
        public float ExtraDelaySeconds { get => _extraDelaySeconds; set => _extraDelaySeconds = Mathf.Max(0f, value); }

        private void Awake()
        {
            _targetFloorIndex = Mathf.Clamp(currentFloorIndex, 0, Mathf.Max(0, stops.Count - 1));
            if (cabinTransform != null && stops.Count > 0 && stops[_targetFloorIndex].cabinStopPoint != null)
            {
                cabinTransform.position = stops[_targetFloorIndex].cabinStopPoint!.position;
            }
        }

        private void OnEnable()
        {
            var world = navigationWorld != null ? navigationWorld : FindAnyObjectByType<AliveNavigationWorldComponent>();
            world?.RegisterSmartLinkSource(this);
        }

        private void OnDisable()
        {
            var world = navigationWorld != null ? navigationWorld : FindAnyObjectByType<AliveNavigationWorldComponent>();
            world?.UnregisterSmartLinkSource(this);
        }

        private void Update()
        {
            if (!isPowered || cabinTransform == null || stops.Count == 0) return;

            if (_extraDelaySeconds > 0f)
            {
                _extraDelaySeconds = Mathf.Max(0f, _extraDelaySeconds - Time.deltaTime);
                return;
            }

            var targetStop = stops[Mathf.Clamp(_targetFloorIndex, 0, stops.Count - 1)];
            if (targetStop.cabinStopPoint == null) return;

            Vector3 dest = targetStop.cabinStopPoint.position;
            float dist = Vector3.Distance(cabinTransform.position, dest);
            if (dist <= 0.04f)
            {
                cabinTransform.position = dest;
                currentFloorIndex = _targetFloorIndex;
                _isMoving = false;
            }
            else
            {
                _isMoving = true;
                cabinTransform.position = Vector3.MoveTowards(cabinTransform.position, dest, Mathf.Max(0.2f, cabinSpeed) * Time.deltaTime);
            }
        }

        public void CallToFloor(int floorIndex)
        {
            if (stops.Count == 0) return;
            _targetFloorIndex = Mathf.Clamp(floorIndex, 0, stops.Count - 1);
            if (cabinTransform != null && stops[_targetFloorIndex].cabinStopPoint != null)
            {
                _isMoving = Vector3.Distance(cabinTransform.position, stops[_targetFloorIndex].cabinStopPoint!.position) > 0.05f;
            }
        }

        public bool IsCabinAtFloor(int floorIndex)
        {
            if (floorIndex < 0 || floorIndex >= stops.Count) return false;
            if (cabinTransform == null || stops[floorIndex].cabinStopPoint == null) return currentFloorIndex == floorIndex && !_isMoving;
            return !_isMoving && Vector3.Distance(cabinTransform.position, stops[floorIndex].cabinStopPoint!.position) <= 0.15f;
        }

        public float EstimateWaitSecondsForFloor(int floorIndex)
        {
            if (floorIndex < 0 || floorIndex >= stops.Count) return 999f;
            float speed = Mathf.Max(0.2f, cabinSpeed);
            Vector3 cabinPos = cabinTransform != null
                ? cabinTransform.position
                : (stops[Mathf.Clamp(currentFloorIndex, 0, stops.Count - 1)].cabinStopPoint?.position ?? transform.position);
            Vector3 stopPos = stops[floorIndex].cabinStopPoint != null
                ? stops[floorIndex].cabinStopPoint!.position
                : (stops[floorIndex].landingPoint?.position ?? transform.position);

            return _extraDelaySeconds + Vector3.Distance(cabinPos, stopPos) / speed + doorDelaySeconds;
        }

        public float EstimateRideSeconds(int fromFloor, int toFloor)
        {
            if (fromFloor < 0 || fromFloor >= stops.Count || toFloor < 0 || toFloor >= stops.Count) return 999f;
            Vector3 a = stops[fromFloor].cabinStopPoint?.position ?? stops[fromFloor].landingPoint?.position ?? Vector3.zero;
            Vector3 b = stops[toFloor].cabinStopPoint?.position ?? stops[toFloor].landingPoint?.position ?? Vector3.zero;
            return Vector3.Distance(a, b) / Mathf.Max(0.2f, cabinSpeed) + doorDelaySeconds;
        }

        public void RegisterLinks(AliveNavigationWorldComponent navWorld, List<INavigationLink> outputLinks)
        {
            if (!isActiveAndEnabled || stops.Count < 2) return;
            var ability = requiredAbility.ToAbilityTag();
            var floorPolicy = new GravityFloorSurfacePolicy(55f);

            var snappedNodes = new NavNodeRef[stops.Count];
            var snappedPoses = new NavPose[stops.Count];

            for (int i = 0; i < stops.Count; i++)
            {
                if (stops[i].landingPoint == null) continue;
                if (navWorld.TrySnapEndpoint(stops[i].landingPoint!.position, 3.5f, floorPolicy, out var node, out var pose))
                {
                    snappedNodes[i] = node;
                    snappedPoses[i] = pose;
                }
            }

            for (int a = 0; a < stops.Count; a++)
            {
                if (!snappedNodes[a].IsValid) continue;
                for (int b = 0; b < stops.Count; b++)
                {
                    if (a == b || !snappedNodes[b].IsValid) continue;
                    outputLinks.Add(new ElevatorLink(
                        this,
                        $"{name}_elevator_{a}_to_{b}",
                        a,
                        b,
                        snappedNodes[a],
                        snappedNodes[b],
                        snappedPoses[a],
                        snappedPoses[b],
                        ability));
                }
            }
        }

        private sealed class ElevatorLink : INavigationLink
        {
            private readonly AliveElevatorComponent _elevator;
            private readonly int _fromFloor;
            private readonly int _toFloor;
            private readonly SimpleTraversalPrecondition _powerPrecond;

            public string LinkId { get; }
            public NavNodeRef EntryNode { get; }
            public NavNodeRef ExitNode { get; }
            public NavPose EntryPose { get; }
            public NavPose ExitPose { get; }
            public bool IsBidirectional => false;
            public bool IsEnabled => _elevator != null && _elevator.isActiveAndEnabled;
            public NavAbilityTag RequiredAbility { get; }

            public ElevatorLink(
                AliveElevatorComponent elevator,
                string linkId,
                int fromFloor,
                int toFloor,
                NavNodeRef entryNode,
                NavNodeRef exitNode,
                NavPose entryPose,
                NavPose exitPose,
                NavAbilityTag ability)
            {
                _elevator = elevator;
                LinkId = linkId;
                _fromFloor = fromFloor;
                _toFloor = toFloor;
                EntryNode = entryNode;
                ExitNode = exitNode;
                EntryPose = entryPose;
                ExitPose = exitPose;
                RequiredAbility = ability;
                _powerPrecond = new SimpleTraversalPrecondition(
                    elevator.powerPreconditionId,
                    elevator.powerBreakerHint != null ? elevator.powerBreakerHint.position.ToNav() : (NavVec3?)null);
            }

            public TraversalEstimate EvaluateTraversal(in NavQueryContext query, bool reverseDirection)
            {
                if (_elevator == null) return TraversalEstimate.Impassable;

                var fromStop = _elevator.stops[_fromFloor];
                float waitSec = _elevator.EstimateWaitSecondsForFloor(_fromFloor);
                float rideSec = _elevator.EstimateRideSeconds(_fromFloor, _toFloor);

                float buttonDetour = 0f;
                NavVec3? buttonAnchor = null;
                if (fromStop.remoteCallButtonPoint != null && !_elevator.IsCabinAtFloor(_fromFloor))
                {
                    Vector3 btnPos = fromStop.remoteCallButtonPoint.position;
                    buttonAnchor = btnPos.ToNav();
                    buttonDetour = Vector3.Distance(EntryPose.Position.ToUnity(), btnPos) / Mathf.Max(0.5f, query.Profile.MoveSpeed);
                }

                float totalCost = buttonDetour + waitSec + rideSec;

                if (!_elevator.isPowered)
                {
                    return TraversalEstimate.BlockedBy(_powerPrecond, totalCost);
                }

                return TraversalEstimate.Passable(totalCost, waitSec, buttonAnchor);
            }

            public IActivityDefinition CreateTraversalActivity(in NavTraversalExecutionRequest request)
                => new RideElevatorDef(LinkId, _elevator, _fromFloor, _toFloor, ExitPose);

            private sealed class RideElevatorDef : IActivityDefinition
            {
                public NodeId Id { get; }
                private readonly AliveElevatorComponent _elevator;
                private readonly int _fromFloor;
                private readonly int _toFloor;
                private readonly NavPose _exitPose;

                public RideElevatorDef(string id, AliveElevatorComponent elevator, int fromFloor, int toFloor, NavPose exitPose)
                    => (Id, _elevator, _fromFloor, _toFloor, _exitPose) = (id, elevator, fromFloor, toFloor, exitPose);

                public IActivityInstance Bind(IBindContext context)
                {
                    context.Capabilities.TryResolve<IUnityTransformCapability>(out var tf);
                    context.Capabilities.TryResolve<IIntentSubmissionBus>(out var bus);
                    return new Inst(
                        context.CurrentPath,
                        _elevator,
                        tf,
                        bus != null ? bus.BindChannel(NavigationChannels.SurfaceMovement) : default,
                        _fromFloor,
                        _toFloor,
                        _exitPose);
                }

                private sealed class Inst : ActivityInstanceBase
                {
                    private enum RidePhase : byte { WaitingForCabin = 0, Boarding = 1, Riding = 2, Exiting = 3 }

                    private readonly AliveElevatorComponent _elevator;
                    private readonly IUnityTransformCapability? _tf;
                    private readonly IntentChannelWriter<NavSurfaceMoveIntent> _move;
                    private readonly int _fromFloor;
                    private readonly int _toFloor;
                    private readonly NavPose _exitPose;
                    private RidePhase _phase;
                    private float _doorTimer;

                    public Inst(NodePath p, AliveElevatorComponent el, IUnityTransformCapability? tf,
                        IntentChannelWriter<NavSurfaceMoveIntent> move, int fromFloor, int toFloor, NavPose exitPose) : base(p)
                        => (_elevator, _tf, _move, _fromFloor, _toFloor, _exitPose) = (el, tf, move, fromFloor, toFloor, exitPose);

                    protected override ActivityStatus OnEnter(in TickContext tick)
                    {
                        if (_elevator == null || !_elevator.isPowered)
                        {
                            return ActivityStatus.Failed(new OutcomeTag("elevator.unpowered"));
                        }

                        _phase = RidePhase.WaitingForCabin;
                        _doorTimer = 0f;
                        _elevator.CallToFloor(_fromFloor);
                        return Step(tick.Time.DeltaSeconds);
                    }

                    protected override ActivityStatus OnTick(in TickContext tick) => Step(tick.Time.DeltaSeconds);

                    protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
                    {
                        // If still waiting outside before riding, exit immediately!
                        if (_phase == RidePhase.WaitingForCabin)
                        {
                            return ActivityStatus.Stopped(reason);
                        }

                        // While mid-ride inside shaft, keep riding safely until destination floor (true SoftStop!)
                        return ActivityStatus.Stopping;
                    }

                    private ActivityStatus Step(float dt)
                    {
                        if (_elevator == null || !_elevator.isPowered)
                        {
                            return ActivityStatus.Failed(new OutcomeTag("elevator.unpowered"));
                        }

                        if (_move.IsBound) _move.Submit(NavSurfaceMoveIntent.Halt, priority: 75f, Path);

                        switch (_phase)
                        {
                            case RidePhase.WaitingForCabin:
                                if (_elevator.IsCabinAtFloor(_fromFloor))
                                {
                                    _doorTimer += dt;
                                    if (_doorTimer >= _elevator.doorDelaySeconds * 0.5f)
                                    {
                                        _phase = RidePhase.Boarding;
                                    }
                                }
                                else
                                {
                                    _elevator.CallToFloor(_fromFloor);
                                }

                                return ActivityStatus.Running;

                            case RidePhase.Boarding:
                                if (_tf != null && _tf.Transform != null && _elevator.cabinTransform != null)
                                {
                                    Vector3 cabinTarget = _elevator.cabinTransform.position + Vector3.up * 0.15f;
                                    _tf.Transform.position = Vector3.MoveTowards(_tf.Transform.position, cabinTarget, 4.5f * dt);
                                    if (Vector3.Distance(_tf.Transform.position, cabinTarget) <= 0.25f)
                                    {
                                        _elevator.CallToFloor(_toFloor);
                                        _phase = RidePhase.Riding;
                                    }
                                }
                                else
                                {
                                    _elevator.CallToFloor(_toFloor);
                                    _phase = RidePhase.Riding;
                                }

                                return ActivityStatus.Running;

                            case RidePhase.Riding:
                                if (_tf != null && _tf.Transform != null && _elevator.cabinTransform != null)
                                {
                                    _tf.Transform.position = _elevator.cabinTransform.position + Vector3.up * 0.15f;
                                }

                                if (_elevator.IsCabinAtFloor(_toFloor))
                                {
                                    _phase = RidePhase.Exiting;
                                }

                                return ActivityStatus.Running;

                            case RidePhase.Exiting:
                                Vector3 exitPos = _exitPose.Position.ToUnity();
                                if (_tf != null && _tf.Transform != null)
                                {
                                    _tf.Transform.position = Vector3.MoveTowards(_tf.Transform.position, exitPos, 4.5f * dt);
                                    if (Vector3.Distance(_tf.Transform.position, exitPos) <= 0.25f)
                                    {
                                        return Phase == ActivityPhase.Stopping
                                            ? ActivityStatus.Stopped(new OutcomeTag("elevator.soft_stopped"))
                                            : ActivityStatus.Succeeded();
                                    }

                                    return ActivityStatus.Running;
                                }

                                return ActivityStatus.Succeeded();
                        }

                        return ActivityStatus.Succeeded();
                    }
                }
            }
        }
    }

    // ==================== 3. DESTRUCTIBLE BARRIER / BREACHABLE WALL ====================

    /// <summary>
    /// Destructible barrier / breachable wall prefab:
    /// - While intact, advertises a Smart Traversal Link usable only by agents with requiredAbility (e.g. "nav.breach").
    /// - When breached by an AI agent OR blown up by the player via DestroyBarrier(), disables colliders/visuals
    ///   and automatically calls navWorld.InvalidateBounds(bounds) so ALL agents &amp; 3D drones flow through the new opening!
    /// </summary>
    public sealed class AliveDestructibleBarrierComponent : MonoBehaviour, IAliveSmartLinkSource
    {
        public AliveNavigationWorldComponent? navigationWorld = null;
        public Transform? sideAPoint = null;
        public Transform? sideBPoint = null;
        public GameObject? barrierVisualAndCollider = null;
        public NavAbilityTagRef requiredAbility = new NavAbilityTagRef();
        public float breachDurationSeconds = 2.0f;
        public float breachCostWeight = 2.5f;
        public bool isIntact = true;

        private void OnEnable()
        {
            var world = navigationWorld != null ? navigationWorld : FindAnyObjectByType<AliveNavigationWorldComponent>();
            world?.RegisterSmartLinkSource(this);
        }

        private void OnDisable()
        {
            var world = navigationWorld != null ? navigationWorld : FindAnyObjectByType<AliveNavigationWorldComponent>();
            world?.UnregisterSmartLinkSource(this);
        }

        /// <summary>
        /// Destroys the wall immediately and invalidates surrounding navigation chunks (surface + 3D air + 2D grid)!
        /// </summary>
        public void DestroyBarrier()
        {
            if (!isIntact) return;
            isIntact = false;

            Bounds invalidBounds = ComputeBarrierBounds();
            if (barrierVisualAndCollider != null)
            {
                barrierVisualAndCollider.SetActive(false);
            }
            else
            {
                var cols = GetComponentsInChildren<Collider>();
                for (int i = 0; i < cols.Length; i++) cols[i].enabled = false;
                var rends = GetComponentsInChildren<Renderer>();
                for (int i = 0; i < rends.Length; i++) rends[i].enabled = false;
            }

            var world = navigationWorld != null ? navigationWorld : FindAnyObjectByType<AliveNavigationWorldComponent>();
            world?.InvalidateBounds(invalidBounds);
        }

        /// <summary>
        /// Restores the barrier (great for resetting in demo scenes / editor play testing!).
        /// </summary>
        public void RestoreBarrier()
        {
            if (isIntact) return;
            isIntact = true;

            if (barrierVisualAndCollider != null)
            {
                barrierVisualAndCollider.SetActive(true);
            }
            else
            {
                var cols = GetComponentsInChildren<Collider>();
                for (int i = 0; i < cols.Length; i++) cols[i].enabled = true;
                var rends = GetComponentsInChildren<Renderer>();
                for (int i = 0; i < rends.Length; i++) rends[i].enabled = true;
            }

            var world = navigationWorld != null ? navigationWorld : FindAnyObjectByType<AliveNavigationWorldComponent>();
            world?.InvalidateBounds(ComputeBarrierBounds());
        }

        public void RegisterLinks(AliveNavigationWorldComponent navWorld, List<INavigationLink> outputLinks)
        {
            if (!isActiveAndEnabled || !isIntact || sideAPoint == null || sideBPoint == null) return;
            if (!navWorld.TrySnapEndpoint(sideAPoint.position, 3.5f, null, out var nodeA, out var poseA)) return;
            if (!navWorld.TrySnapEndpoint(sideBPoint.position, 3.5f, null, out var nodeB, out var poseB)) return;

            var ability = requiredAbility.IsAssigned ? requiredAbility.ToAbilityTag() : new NavAbilityTag("nav.breach");
            outputLinks.Add(new BreachLink(this, $"{name}_breach", nodeA, nodeB, poseA, poseB, ability));
        }

        private Bounds ComputeBarrierBounds()
        {
            var col = barrierVisualAndCollider != null
                ? barrierVisualAndCollider.GetComponentInChildren<Collider>()
                : GetComponentInChildren<Collider>();

            if (col != null)
            {
                var b = col.bounds;
                b.Expand(1.5f);
                return b;
            }

            return new Bounds(transform.position, new Vector3(4f, 4f, 4f));
        }

        private sealed class BreachLink : INavigationLink
        {
            private readonly AliveDestructibleBarrierComponent _barrier;

            public string LinkId { get; }
            public NavNodeRef EntryNode { get; }
            public NavNodeRef ExitNode { get; }
            public NavPose EntryPose { get; }
            public NavPose ExitPose { get; }
            public bool IsBidirectional => true;
            public bool IsEnabled => _barrier != null && _barrier.isIntact && _barrier.isActiveAndEnabled;
            public NavAbilityTag RequiredAbility { get; }

            public BreachLink(AliveDestructibleBarrierComponent barrier, string id, NavNodeRef a, NavNodeRef b,
                NavPose poseA, NavPose poseB, NavAbilityTag ability)
            {
                _barrier = barrier;
                LinkId = id;
                EntryNode = a;
                ExitNode = b;
                EntryPose = poseA;
                ExitPose = poseB;
                RequiredAbility = ability;
            }

            public TraversalEstimate EvaluateTraversal(in NavQueryContext query, bool reverseDirection)
                => _barrier != null && _barrier.isIntact
                    ? TraversalEstimate.Passable(_barrier.breachDurationSeconds + _barrier.breachCostWeight)
                    : TraversalEstimate.Impassable;

            public IActivityDefinition CreateTraversalActivity(in NavTraversalExecutionRequest request)
                => new BreachDef(LinkId, _barrier, request.ToPose);

            private sealed class BreachDef : IActivityDefinition
            {
                public NodeId Id { get; }
                private readonly AliveDestructibleBarrierComponent _barrier;
                private readonly NavPose _exitPose;

                public BreachDef(string id, AliveDestructibleBarrierComponent barrier, NavPose exitPose)
                    => (Id, _barrier, _exitPose) = (id, barrier, exitPose);

                public IActivityInstance Bind(IBindContext context)
                {
                    context.Capabilities.TryResolve<IUnityTransformCapability>(out var tf);
                    context.Capabilities.TryResolve<IIntentSubmissionBus>(out var bus);
                    return new Inst(
                        context.CurrentPath,
                        _barrier,
                        tf,
                        bus != null ? bus.BindChannel(NavigationChannels.SurfaceMovement) : default,
                        _exitPose);
                }

                private sealed class Inst : ActivityInstanceBase
                {
                    private readonly AliveDestructibleBarrierComponent _barrier;
                    private readonly IUnityTransformCapability? _tf;
                    private readonly IntentChannelWriter<NavSurfaceMoveIntent> _move;
                    private readonly NavPose _exitPose;
                    private float _elapsed;

                    public Inst(NodePath p, AliveDestructibleBarrierComponent barrier, IUnityTransformCapability? tf,
                        IntentChannelWriter<NavSurfaceMoveIntent> move, NavPose exitPose) : base(p)
                        => (_barrier, _tf, _move, _exitPose) = (barrier, tf, move, exitPose);

                    protected override ActivityStatus OnEnter(in TickContext tick)
                    {
                        _elapsed = 0f;
                        return Step(tick.Time.DeltaSeconds);
                    }

                    protected override ActivityStatus OnTick(in TickContext tick) => Step(tick.Time.DeltaSeconds);

                    private ActivityStatus Step(float dt)
                    {
                        if (_move.IsBound) _move.Submit(NavSurfaceMoveIntent.Halt, priority: 70f, Path);

                        if (_barrier != null && _barrier.isIntact)
                        {
                            _elapsed += dt;
                            if (_elapsed >= _barrier.breachDurationSeconds)
                            {
                                _barrier.DestroyBarrier();
                            }

                            return ActivityStatus.Running;
                        }

                        // Step cleanly through the freshly breached opening
                        if (_tf != null && _tf.Transform != null)
                        {
                            Vector3 exitPos = _exitPose.Position.ToUnity();
                            _tf.Transform.position = Vector3.MoveTowards(_tf.Transform.position, exitPos, 4.5f * dt);
                            if (Vector3.Distance(_tf.Transform.position, exitPos) <= 0.3f)
                            {
                                return ActivityStatus.Succeeded();
                            }

                            return ActivityStatus.Running;
                        }

                        return ActivityStatus.Succeeded();
                    }
                }
            }
        }
    }

    // ==================== 4. PRECONDITION UNLOCK SWITCH RESOLVER ====================

    [Serializable]
    public sealed class WorldPreconditionSwitchEntry
    {
        public string preconditionId = "elevator.power";
        public Transform? switchLocation = null;
        public AliveElevatorComponent? elevatorToPower = null;
        public float interactionDurationSeconds = 1.0f;
    }

    /// <summary>
    /// Built-in ITraversalPreconditionResolver component that lets agents automatically resolve
    /// blocked Smart Traversal Links (e.g. walk to a power breaker, flip it to power an elevator, then ride!).
    /// Games can equally replace or extend this with a custom GOAP or SmartObjects precondition resolver.
    /// </summary>
    public sealed class AliveWorldPreconditionResolverComponent : MonoBehaviour, IAliveCapabilityContributor, ITraversalPreconditionResolver
    {
        public List<WorldPreconditionSwitchEntry> switches = new List<WorldPreconditionSwitchEntry>();

        public void ContributeCapabilities(AgentBuildOptions options)
        {
            options.WithCapability<ITraversalPreconditionResolver>(this);
        }

        public PreconditionResolution Resolve(ITraversalPrecondition precondition, INavigationLink link, in NavQueryContext query)
        {
            for (int i = 0; i < switches.Count; i++)
            {
                var sw = switches[i];
                if (sw == null || sw.switchLocation == null) continue;
                if (!string.Equals(sw.preconditionId, precondition.PreconditionId, StringComparison.Ordinal)) continue;

                float walkDist = Vector3.Distance(link.EntryPose.Position.ToUnity(), sw.switchLocation.position) * 2f;
                float estCost = walkDist / Mathf.Max(0.5f, query.Profile.MoveSpeed) + sw.interactionDurationSeconds;
                return new PreconditionResolution(
                    canResolve: true,
                    estimatedCost: estCost,
                    unlockActivity: new FlipSwitchDef($"unlock_{sw.preconditionId}", sw));
            }

            return PreconditionResolution.Unresolvable;
        }

        private sealed class FlipSwitchDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly WorldPreconditionSwitchEntry _entry;

            public FlipSwitchDef(string id, WorldPreconditionSwitchEntry entry) => (Id, _entry) = (id, entry);

            public IActivityInstance Bind(IBindContext context)
            {
                context.Capabilities.TryResolve<IUnityTransformCapability>(out var tf);
                return new Inst(context.CurrentPath, tf, _entry);
            }

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IUnityTransformCapability? _tf;
                private readonly WorldPreconditionSwitchEntry _entry;
                private float _timer;

                public Inst(NodePath p, IUnityTransformCapability? tf, WorldPreconditionSwitchEntry entry) : base(p)
                    => (_tf, _entry) = (tf, entry);

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    _timer = 0f;
                    return Step(tick.Time.DeltaSeconds);
                }

                protected override ActivityStatus OnTick(in TickContext tick) => Step(tick.Time.DeltaSeconds);

                private ActivityStatus Step(float dt)
                {
                    if (_entry.switchLocation == null) return ActivityStatus.Succeeded();
                    if (_tf != null && _tf.Transform != null)
                    {
                        Vector3 target = _entry.switchLocation.position;
                        if (Vector3.Distance(_tf.Transform.position, target) > 0.5f)
                        {
                            _tf.Transform.position = Vector3.MoveTowards(_tf.Transform.position, target, 4f * dt);
                            return ActivityStatus.Running;
                        }
                    }

                    _timer += dt;
                    if (_timer >= _entry.interactionDurationSeconds)
                    {
                        if (_entry.elevatorToPower != null) _entry.elevatorToPower.isPowered = true;
                        return ActivityStatus.Succeeded();
                    }

                    return ActivityStatus.Running;
                }
            }
        }
    }
}
