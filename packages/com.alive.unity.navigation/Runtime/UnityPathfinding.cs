#nullable enable
using System;
using Alive.Core;
using Alive.Intents;
using UnityEngine;
using UnityEngine.AI;

namespace Alive.Unity.Navigation
{
    /// <summary>
    /// Low-level directional steering intent (e.g. orbit, strafe, dodge, 2D or custom controller movement)
    /// decoupled from high-level destination pathfinding.
    /// </summary>
    public readonly struct UnitySteeringIntent
    {
        public Vector3 DesiredDirection { get; }
        public float Speed { get; }
        public bool StopImmediately { get; }

        public UnitySteeringIntent(Vector3 desiredDirection, float speed = 4f, bool stopImmediately = false)
        {
            DesiredDirection = desiredDirection;
            Speed = speed;
            StopImmediately = stopImmediately;
        }

        public static UnitySteeringIntent Halt => new UnitySteeringIntent(Vector3.zero, 0f, stopImmediately: true);
    }

    /// <summary>
    /// Resolved path-following / steering output produced each step for custom character controllers,
    /// CharacterController, Rigidbody, KCC, Root Motion animators, or 2D physics motors.
    /// </summary>
    public readonly struct UnitySteeringState
    {
        public bool IsMoving { get; }
        public bool HasPath { get; }
        public Vector3 DesiredDirection { get; }
        public Vector3 DesiredVelocity { get; }
        public Vector3 NextCorner { get; }
        public Vector3 FinalDestination { get; }
        public float RemainingDistance { get; }

        public UnitySteeringState(
            bool isMoving,
            bool hasPath,
            Vector3 desiredDirection,
            Vector3 desiredVelocity,
            Vector3 nextCorner,
            Vector3 finalDestination,
            float remainingDistance)
        {
            IsMoving = isMoving;
            HasPath = hasPath;
            DesiredDirection = desiredDirection;
            DesiredVelocity = desiredVelocity;
            NextCorner = nextCorner;
            FinalDestination = finalDestination;
            RemainingDistance = remainingDistance;
        }

        public static UnitySteeringState Idle => default;
    }

    /// <summary>
    /// Narrow replaceable pathfinding &amp; navigation-mesh sampling port (zero dependency on NavMeshAgent).
    /// Games can plug in UnityNavMeshPathfinder, DirectPathfinder, A* Pathfinding Project, Recast, or 2D grids.
    /// </summary>
    public interface IPathfinderCapability
    {
        bool TryCalculatePathNonAlloc(Vector3 origin, Vector3 destination, Vector3[] cornersBuffer, out int cornerCount);
        bool TrySamplePoint(Vector3 position, float maxDistance, out Vector3 sampledPosition);
    }

    /// <summary>
    /// Optional motor port implemented by custom game character controllers (CharacterController, Rigidbody, KCC,
    /// Root Motion, or 2D) to consume resolved UnitySteeringState without using Unity's NavMeshAgent.
    /// </summary>
    public interface IAliveLocomotionMotor
    {
        void ApplyLocomotion(in UnitySteeringState state, float deltaTime);
        void OnLocomotionIdle(float deltaTime);
    }

    /// <summary>
    /// Zero-allocation Unity NavMesh pathfinder using NavMesh.CalculatePath + GetCornersNonAlloc (zero NavMeshAgent!).
    /// </summary>
    public sealed class UnityNavMeshPathfinder : IPathfinderCapability
    {
        private readonly NavMeshPath _reusablePath = new NavMeshPath();
        private readonly int _areaMask;
        private readonly float _endpointSampleRadius;

        public UnityNavMeshPathfinder(int areaMask = NavMesh.AllAreas, float endpointSampleRadius = 2.5f)
        {
            _areaMask = areaMask;
            _endpointSampleRadius = Mathf.Max(0.25f, endpointSampleRadius);
        }

        public bool TryCalculatePathNonAlloc(Vector3 origin, Vector3 destination, Vector3[] cornersBuffer, out int cornerCount)
        {
            cornerCount = 0;
            if (cornersBuffer == null || cornersBuffer.Length == 0) return false;

            Vector3 start = NavMesh.SamplePosition(origin, out var startHit, _endpointSampleRadius, _areaMask)
                ? startHit.position
                : origin;
            Vector3 end = NavMesh.SamplePosition(destination, out var endHit, _endpointSampleRadius, _areaMask)
                ? endHit.position
                : destination;

            if (!NavMesh.CalculatePath(start, end, _areaMask, _reusablePath))
            {
                return false;
            }

            if (_reusablePath.status == NavMeshPathStatus.PathInvalid)
            {
                return false;
            }

            cornerCount = _reusablePath.GetCornersNonAlloc(cornersBuffer);
            return cornerCount > 0;
        }

        public bool TrySamplePoint(Vector3 position, float maxDistance, out Vector3 sampledPosition)
        {
            if (NavMesh.SamplePosition(position, out var hit, Mathf.Max(0.1f, maxDistance), _areaMask))
            {
                sampledPosition = hit.position;
                return true;
            }

            sampledPosition = position;
            return false;
        }
    }

    /// <summary>
    /// Straight-line pathfinder for 2D games, flying units, or fast prototypes without a baked NavMesh.
    /// </summary>
    public sealed class DirectPathfinder : IPathfinderCapability
    {
        public static readonly DirectPathfinder Instance = new DirectPathfinder();

        public bool TryCalculatePathNonAlloc(Vector3 origin, Vector3 destination, Vector3[] cornersBuffer, out int cornerCount)
        {
            if (cornersBuffer == null || cornersBuffer.Length < 2)
            {
                cornerCount = 0;
                return false;
            }

            cornersBuffer[0] = origin;
            cornersBuffer[1] = destination;
            cornerCount = 2;
            return true;
        }

        public bool TrySamplePoint(Vector3 position, float maxDistance, out Vector3 sampledPosition)
        {
            sampledPosition = position;
            return true;
        }
    }

    /// <summary>
    /// Zero-GC path-following &amp; steering actuator bridging UnityMoveIntent + UnitySteeringIntent
    /// to any custom motor (or readable CurrentState / Corners) using IPathfinderCapability — ZERO NavMeshAgent!
    /// </summary>
    public sealed class PathFollowingSteeringActuator : IChannelActuator<UnityMoveIntent>, IChannelActuator<UnitySteeringIntent>
    {
        private readonly IUnityTransformCapability _body;
        private readonly IPathfinderCapability _pathfinder;
        private readonly IAliveLocomotionMotor? _motor;
        private readonly Vector3[] _corners;
        private readonly float _cornerReachRadius;
        private readonly double _repathIntervalSeconds;
        private readonly bool _planarXZ;

        private int _cornerCount;
        private int _cornerIndex;
        private Vector3 _lastGoal;
        private bool _hasGoal;
        private double _nextRepathTime;
        private long _steeringOverrideTick = -1;

        public UnitySteeringState CurrentState { get; private set; }
        public ReadOnlySpan<Vector3> ActiveCorners => new ReadOnlySpan<Vector3>(_corners, 0, _cornerCount);
        public int ActiveCornerIndex => _cornerIndex;

        public PathFollowingSteeringActuator(
            IUnityTransformCapability body,
            IPathfinderCapability pathfinder,
            IAliveLocomotionMotor? motor = null,
            int maxCorners = 64,
            float cornerReachRadius = 0.45f,
            double repathIntervalSeconds = 0.35,
            bool planarXZ = true)
        {
            _body = body ?? throw new ArgumentNullException(nameof(body));
            _pathfinder = pathfinder ?? throw new ArgumentNullException(nameof(pathfinder));
            _motor = motor;
            _corners = new Vector3[Mathf.Max(4, maxCorners)];
            _cornerReachRadius = Mathf.Max(0.1f, cornerReachRadius);
            _repathIntervalSeconds = Math.Max(0.05, repathIntervalSeconds);
            _planarXZ = planarXZ;
        }

        // Low-level Steering channel takes direct precedence for custom maneuvers (orbit/strafe/dodge)
        public void Apply(in UnitySteeringIntent intent, in SimulationTime time)
        {
            _steeringOverrideTick = time.TickIndex;
            if (intent.StopImmediately || intent.DesiredDirection.sqrMagnitude < 1e-6f || intent.Speed <= 0f)
            {
                CurrentState = UnitySteeringState.Idle;
                _motor?.OnLocomotionIdle(time.DeltaSeconds);
                return;
            }

            Vector3 dir = intent.DesiredDirection;
            if (_planarXZ) dir.y = 0f;
            if (dir.sqrMagnitude < 1e-6f)
            {
                CurrentState = UnitySteeringState.Idle;
                _motor?.OnLocomotionIdle(time.DeltaSeconds);
                return;
            }

            dir.Normalize();
            Vector3 vel = dir * intent.Speed;
            Vector3 nextPt = _body.Position + dir;
            CurrentState = new UnitySteeringState(
                isMoving: true,
                hasPath: false,
                desiredDirection: dir,
                desiredVelocity: vel,
                nextCorner: nextPt,
                finalDestination: nextPt,
                remainingDistance: 1f);

            var state = CurrentState;
            _motor?.ApplyLocomotion(in state, time.DeltaSeconds);
        }

        // High-level Locomotion channel calculates & follows path corners via IPathfinderCapability
        public void Apply(in UnityMoveIntent intent, in SimulationTime time)
        {
            // If a direct Steering intent already drove the motor on this tick, don't overwrite it.
            if (_steeringOverrideTick == time.TickIndex)
            {
                return;
            }

            if (intent.StopImmediately)
            {
                ClearPath();
                CurrentState = UnitySteeringState.Idle;
                _motor?.OnLocomotionIdle(time.DeltaSeconds);
                return;
            }

            Vector3 pos = _body.Position;
            Vector3 toGoal = intent.Destination - pos;
            if (_planarXZ) toGoal.y = 0f;
            float distToGoal = toGoal.magnitude;
            float stopDist = Mathf.Max(0.05f, intent.StoppingDistance);

            if (distToGoal <= stopDist)
            {
                CurrentState = new UnitySteeringState(
                    isMoving: false,
                    hasPath: _cornerCount > 0,
                    desiredDirection: Vector3.zero,
                    desiredVelocity: Vector3.zero,
                    nextCorner: intent.Destination,
                    finalDestination: intent.Destination,
                    remainingDistance: distToGoal);
                _motor?.OnLocomotionIdle(time.DeltaSeconds);
                return;
            }

            bool goalMoved = !_hasGoal || (_lastGoal - intent.Destination).sqrMagnitude > 0.09f;
            if (goalMoved || _cornerCount == 0 || time.ElapsedSeconds >= _nextRepathTime)
            {
                _lastGoal = intent.Destination;
                _hasGoal = true;
                _nextRepathTime = time.ElapsedSeconds + _repathIntervalSeconds;

                if (_pathfinder.TryCalculatePathNonAlloc(pos, intent.Destination, _corners, out int count) && count > 0)
                {
                    _cornerCount = count;
                    _cornerIndex = count > 1 ? 1 : 0;
                }
                else
                {
                    // Graceful direct-line fallback if target is momentarily off-mesh
                    _corners[0] = pos;
                    _corners[1] = intent.Destination;
                    _cornerCount = 2;
                    _cornerIndex = 1;
                }
            }

            // Advance past reached corners
            while (_cornerIndex < _cornerCount - 1)
            {
                Vector3 toCorner = _corners[_cornerIndex] - pos;
                if (_planarXZ) toCorner.y = 0f;
                if (toCorner.sqrMagnitude <= _cornerReachRadius * _cornerReachRadius)
                {
                    _cornerIndex++;
                }
                else
                {
                    break;
                }
            }

            Vector3 nextCorner = _cornerIndex < _cornerCount ? _corners[_cornerIndex] : intent.Destination;
            Vector3 steer = nextCorner - pos;
            if (_planarXZ) steer.y = 0f;

            Vector3 dir = steer.sqrMagnitude > 1e-6f ? steer.normalized : Vector3.zero;
            Vector3 vel = dir * intent.Speed;

            CurrentState = new UnitySteeringState(
                isMoving: dir.sqrMagnitude > 1e-6f,
                hasPath: _cornerCount > 0,
                desiredDirection: dir,
                desiredVelocity: vel,
                nextCorner: nextCorner,
                finalDestination: intent.Destination,
                remainingDistance: distToGoal);

            var state = CurrentState;
            if (state.IsMoving)
            {
                _motor?.ApplyLocomotion(in state, time.DeltaSeconds);
            }
            else
            {
                _motor?.OnLocomotionIdle(time.DeltaSeconds);
            }
        }

        public void OnIdle(in SimulationTime time)
        {
            if (_steeringOverrideTick == time.TickIndex) return;
            ClearPath();
            CurrentState = UnitySteeringState.Idle;
            _motor?.OnLocomotionIdle(time.DeltaSeconds);
        }

        private void ClearPath()
        {
            _cornerCount = 0;
            _cornerIndex = 0;
            _hasGoal = false;
        }
    }

    /// <summary>
    /// Simple NavMeshAgent adapter for direct Steering intents (allows Steering nodes to also work on NavMeshAgent bodies).
    /// </summary>
    public sealed class NavMeshSteeringActuator : IChannelActuator<UnitySteeringIntent>
    {
        private readonly NavMeshAgent _agent;

        public NavMeshSteeringActuator(NavMeshAgent agent)
        {
            _agent = agent ?? throw new ArgumentNullException(nameof(agent));
        }

        public void Apply(in UnitySteeringIntent intent, in SimulationTime time)
        {
            if (!_agent.isActiveAndEnabled || !_agent.isOnNavMesh) return;
            if (intent.StopImmediately || intent.DesiredDirection.sqrMagnitude < 1e-6f || intent.Speed <= 0f)
            {
                _agent.isStopped = true;
                return;
            }

            Vector3 dir = intent.DesiredDirection;
            dir.y = 0f;
            if (dir.sqrMagnitude < 1e-6f) return;
            dir.Normalize();

            _agent.isStopped = true;
            _agent.Move(dir * (intent.Speed * Mathf.Max(0.001f, time.DeltaSeconds)));
            Quaternion targetRot = Quaternion.LookRotation(dir, Vector3.up);
            _agent.transform.rotation = Quaternion.RotateTowards(_agent.transform.rotation, targetRot, 360f * Mathf.Max(0.001f, time.DeltaSeconds));
        }

        public void OnIdle(in SimulationTime time) { }
    }
}
