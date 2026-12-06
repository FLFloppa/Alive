#nullable enable
using System;
using Alive.Core;
using Alive.Intents;
using UnityEngine;
using UnityEngine.AI;

namespace Alive.Unity.Navigation
{
    public readonly struct UnityMoveIntent
    {
        public Vector3 Destination { get; }
        public float Speed { get; }
        public float StoppingDistance { get; }
        public bool StopImmediately { get; }

        public UnityMoveIntent(Vector3 destination, float speed = 4f, float stoppingDistance = 0.5f, bool stopImmediately = false)
        {
            Destination = destination;
            Speed = speed;
            StoppingDistance = stoppingDistance;
            StopImmediately = stopImmediately;
        }

        public static UnityMoveIntent Halt => new UnityMoveIntent(Vector3.zero, 0f, 0f, stopImmediately: true);
    }

    public readonly struct UnityLookIntent
    {
        public Vector3 WorldTarget { get; }
        public float TurnSpeedDegrees { get; }

        public UnityLookIntent(Vector3 worldTarget, float turnSpeedDegrees = 360f)
        {
            WorldTarget = worldTarget;
            TurnSpeedDegrees = turnSpeedDegrees;
        }
    }

    /// <summary>
    /// Standard open channel keys for 3D Unity locomotion and look (projects may define any additional channels).
    /// </summary>
    public static class UnityNavigationChannels
    {
        public static readonly ChannelKey<UnityMoveIntent> Locomotion = new ChannelKey<UnityMoveIntent>("unity.locomotion");
        public static readonly ChannelKey<UnitySteeringIntent> Steering = new ChannelKey<UnitySteeringIntent>("unity.steering");
        public static readonly ChannelKey<UnityLookIntent> Look = new ChannelKey<UnityLookIntent>("unity.look");
    }

    /// <summary>
    /// Zero-allocation NavMeshAgent actuator satisfying IChannelActuator&lt;UnityMoveIntent&gt;.
    /// </summary>
    public sealed class NavMeshChannelActuator : IChannelActuator<UnityMoveIntent>
    {
        private readonly NavMeshAgent _agent;
        private Vector3 _lastDestination;
        private bool _hasLastDestination;

        public NavMeshChannelActuator(NavMeshAgent agent)
        {
            _agent = agent ?? throw new ArgumentNullException(nameof(agent));
        }

        public void Apply(in UnityMoveIntent intent, in SimulationTime time)
        {
            if (!_agent.isActiveAndEnabled || !_agent.isOnNavMesh)
            {
                return;
            }

            if (intent.StopImmediately)
            {
                _agent.isStopped = true;
                return;
            }

            _agent.isStopped = false;
            _agent.speed = intent.Speed;
            _agent.stoppingDistance = intent.StoppingDistance;

            if (!_hasLastDestination || (_lastDestination - intent.Destination).sqrMagnitude > 0.04f)
            {
                _agent.SetDestination(intent.Destination);
                _lastDestination = intent.Destination;
                _hasLastDestination = true;
            }
        }

        public void OnIdle(in SimulationTime time)
        {
            if (_agent.isActiveAndEnabled && _agent.isOnNavMesh && !_agent.isStopped)
            {
                _agent.isStopped = true;
            }

            _hasLastDestination = false;
        }
    }

    public sealed class UnityLookIntentBlender : IIntentBlender<UnityLookIntent>
    {
        public UnityLookIntent Blend(ReadOnlySpan<IntentSubmission<UnityLookIntent>> submissions)
        {
            Vector3 weightedSum = Vector3.zero;
            float totalWeight = 0f;
            float maxSpeed = 180f;

            for (int i = 0; i < submissions.Length; i++)
            {
                float w = Mathf.Max(0.001f, submissions[i].Weight);
                weightedSum += submissions[i].Payload.WorldTarget * w;
                totalWeight += w;
                if (submissions[i].Payload.TurnSpeedDegrees > maxSpeed)
                {
                    maxSpeed = submissions[i].Payload.TurnSpeedDegrees;
                }
            }

            return new UnityLookIntent(totalWeight > 0f ? weightedSum / totalWeight : Vector3.zero, maxSpeed);
        }
    }

    public sealed class TransformLookActuator : IChannelActuator<UnityLookIntent>
    {
        private readonly Transform _transform;

        public TransformLookActuator(Transform transform)
        {
            _transform = transform ?? throw new ArgumentNullException(nameof(transform));
        }

        public void Apply(in UnityLookIntent intent, in SimulationTime time)
        {
            Vector3 flatDir = intent.WorldTarget - _transform.position;
            flatDir.y = 0f;
            if (flatDir.sqrMagnitude < 0.0001f)
            {
                return;
            }

            Quaternion targetRot = Quaternion.LookRotation(flatDir.normalized, Vector3.up);
            float maxStep = intent.TurnSpeedDegrees * Mathf.Max(0.001f, time.DeltaSeconds);
            _transform.rotation = Quaternion.RotateTowards(_transform.rotation, targetRot, maxStep);
        }

        public void OnIdle(in SimulationTime time) { }
    }

    /// <summary>
    /// Narrow body transform port for sensors and movement activities.
    /// </summary>
    public interface IUnityTransformCapability
    {
        Transform Transform { get; }
        Vector3 Position { get; }
        Vector3 Forward { get; }
    }

    public sealed class UnityTransformCapability : IUnityTransformCapability
    {
        public Transform Transform { get; }
        public Vector3 Position => Transform.position;
        public Vector3 Forward => Transform.forward;
        public UnityTransformCapability(Transform transform) => Transform = transform ?? throw new ArgumentNullException(nameof(transform));
    }

    /// <summary>
    /// Zero-allocation Unity Physics vision sensor Activity (OverlapSphereNonAlloc + FOV + RaycastNonAlloc LOS).
    /// Writes target presence, position, and distance into typed Knowledge slots and publishes target spotted/lost Signals.
    /// <summary>
    /// Optional read-only zero-GC diagnostic snapshot exposed by Unity vision sensors for 3D FOV &amp; LOS gizmos.
    /// </summary>
    public interface IAliveVisionDebugView
    {
        Vector3 EyePosition { get; }
        Vector3 Forward { get; }
        float ViewRadius { get; }
        float FovDegrees { get; }
        bool HasSpottedTarget { get; }
        Vector3 LastSeenPosition { get; }
    }

    /// <summary>
    /// Non-alloc Unity Physics vision sensor (OverlapSphereNonAlloc + FOV cone + LOS RaycastNonAlloc).
    /// </summary>
    public sealed class UnityVisionSensorDefinition : IActivityDefinition
    {
        public NodeId Id { get; }
        private readonly float _viewRadius;
        private readonly float _fovDegrees;
        private readonly float _halfFovCos;
        private readonly LayerMask _targetMask;
        private readonly LayerMask _occlusionMask;
        private readonly FactKey<bool> _hasTargetFact;
        private readonly FactKey<Vector3> _targetPosFact;
        private readonly FactKey<float> _targetDistanceFact;
        private readonly SignalKey<Vector3>? _spottedSignal;
        private readonly SignalKey<Vector3>? _lostSignal;

        public UnityVisionSensorDefinition(
            NodeId id,
            float viewRadius,
            float fovDegrees,
            LayerMask targetMask,
            LayerMask occlusionMask,
            FactKey<bool> hasTargetFact,
            FactKey<Vector3> targetPosFact,
            FactKey<float> targetDistanceFact,
            SignalKey<Vector3>? spottedSignal = null,
            SignalKey<Vector3>? lostSignal = null)
        {
            Id = id;
            _viewRadius = viewRadius;
            _fovDegrees = fovDegrees;
            _halfFovCos = Mathf.Cos(fovDegrees * 0.5f * Mathf.Deg2Rad);
            _targetMask = targetMask;
            _occlusionMask = occlusionMask;
            _hasTargetFact = hasTargetFact;
            _targetPosFact = targetPosFact;
            _targetDistanceFact = targetDistanceFact;
            _spottedSignal = spottedSignal;
            _lostSignal = lostSignal;
        }

        public IActivityInstance Bind(IBindContext context)
        {
            return new Instance(
                context.CurrentPath,
                context.Capabilities.Require<IUnityTransformCapability>(),
                context.Knowledge.BindWrite(_hasTargetFact),
                context.Knowledge.BindWrite(_targetPosFact),
                context.Knowledge.BindWrite(_targetDistanceFact),
                context.Signals,
                _viewRadius,
                _fovDegrees,
                _halfFovCos,
                _targetMask,
                _occlusionMask,
                _spottedSignal,
                _lostSignal);
        }

        private sealed class Instance : ActivityInstanceBase, IAliveVisionDebugView
        {
            private readonly IUnityTransformCapability _body;
            private readonly FactWriter<bool> _hasTarget;
            private readonly FactWriter<Vector3> _targetPos;
            private readonly FactWriter<float> _targetDist;
            private readonly ISignalBus _signals;
            private readonly float _radius;
            private readonly float _fovDegrees;
            private readonly float _halfFovCos;
            private readonly LayerMask _targetMask;
            private readonly LayerMask _occlusionMask;
            private readonly SignalKey<Vector3>? _spottedSignal;
            private readonly SignalKey<Vector3>? _lostSignal;
            private readonly Collider[] _overlapBuffer = new Collider[16];
            private readonly RaycastHit[] _rayBuffer = new RaycastHit[4];
            private bool _sawTargetLastTick;
            private Vector3 _lastSeenPos;

            public Vector3 EyePosition => _body.Position + Vector3.up * 0.9f;
            public Vector3 Forward => _body.Forward;
            public float ViewRadius => _radius;
            public float FovDegrees => _fovDegrees;
            public bool HasSpottedTarget => _sawTargetLastTick;
            public Vector3 LastSeenPosition => _lastSeenPos;

            public Instance(
                NodePath path,
                IUnityTransformCapability body,
                FactWriter<bool> hasTarget,
                FactWriter<Vector3> targetPos,
                FactWriter<float> targetDist,
                ISignalBus signals,
                float radius,
                float fovDegrees,
                float halfFovCos,
                LayerMask targetMask,
                LayerMask occlusionMask,
                SignalKey<Vector3>? spottedSignal,
                SignalKey<Vector3>? lostSignal) : base(path)
            {
                _body = body;
                _hasTarget = hasTarget;
                _targetPos = targetPos;
                _targetDist = targetDist;
                _signals = signals;
                _radius = radius;
                _fovDegrees = fovDegrees;
                _halfFovCos = halfFovCos;
                _targetMask = targetMask;
                _occlusionMask = occlusionMask;
                _spottedSignal = spottedSignal;
                _lostSignal = lostSignal;
            }

            protected override ActivityStatus OnEnter(in TickContext tick) => Scan();
            protected override ActivityStatus OnTick(in TickContext tick) => Scan();

            private ActivityStatus Scan()
            {
                Vector3 origin = _body.Position + Vector3.up * 0.9f;
                Vector3 forward = _body.Forward;
                int hits = Physics.OverlapSphereNonAlloc(origin, _radius, _overlapBuffer, _targetMask);

                bool found = false;
                float bestDistSqr = float.MaxValue;
                Vector3 bestPos = Vector3.zero;

                for (int i = 0; i < hits; i++)
                {
                    var col = _overlapBuffer[i];
                    if (col == null || col.transform == _body.Transform) continue;

                    Vector3 targetPoint = col.bounds.center;
                    Vector3 toTarget = targetPoint - origin;
                    float distSqr = toTarget.sqrMagnitude;
                    if (distSqr >= bestDistSqr || distSqr < 0.0001f) continue;

                    float dist = Mathf.Sqrt(distSqr);
                    Vector3 dir = toTarget / dist;
                    if (Vector3.Dot(forward, dir) < _halfFovCos) continue;

                    if (_occlusionMask.value != 0)
                    {
                        int occluders = Physics.RaycastNonAlloc(origin, dir, _rayBuffer, dist, _occlusionMask);
                        if (occluders > 0) continue;
                    }

                    found = true;
                    bestDistSqr = distSqr;
                    bestPos = targetPoint;
                }

                _hasTarget.Set(found);
                if (found)
                {
                    float dist = Mathf.Sqrt(bestDistSqr);
                    _targetPos.Set(bestPos);
                    _targetDist.Set(dist);
                    _lastSeenPos = bestPos;

                    if (!_sawTargetLastTick && _spottedSignal != null)
                    {
                        _signals.Publish(_spottedSignal, in bestPos);
                    }
                }
                else if (_sawTargetLastTick && _lostSignal != null)
                {
                    _signals.Publish(_lostSignal, in _lastSeenPos);
                }

                _sawTargetLastTick = found;
                return ActivityStatus.Running;
            }
        }
    }
}
