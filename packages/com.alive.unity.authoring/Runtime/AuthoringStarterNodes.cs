#nullable enable
using System;
using System.Collections.Generic;
using Alive.Composition;
using Alive.Core;
using Alive.GOAP;
using Alive.Intents;
using Alive.Perception;
using Alive.SpatialQuery;
using Alive.Unity.Navigation;
using R3;
using UnityEngine;
using UnityEngine.AI;

namespace Alive.Unity.Authoring
{
    public interface IAliveAnimatorCapability
    {
        void SetTrigger(string triggerName);
        void SetBool(string paramName, bool value);
    }

    public interface IAliveAudioCapability
    {
        void PlayOneShot(AudioClip clip, float volume);
    }

    // ==================== MOVEMENT & LOOK ====================

    [Serializable]
    [AliveNode("Movement/Move To Fact Position", Badge = "MOVE", AccentHex = "#4EA8DE", Tooltip = "Moves toward a target Vector3 fact.")]
    public sealed class MoveToFactNodeModel : ActivityNodeModel
    {
        public Vector3FactRef destinationFact = new Vector3FactRef();
        public float speed = 4.5f;
        public float stoppingDistance = 0.8f;
        public float intentPriority = 30f;
        public bool completeOnArrival = true;

        public override IActivityDefinition Compile()
            => new MoveToFactDef(NodeId, destinationFact.ToFactKey(), speed, stoppingDistance, intentPriority, completeOnArrival);

        private sealed class MoveToFactDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly FactKey<Vector3> _destKey;
            private readonly float _speed;
            private readonly float _stopDist;
            private readonly float _priority;
            private readonly bool _completeOnArrival;

            public MoveToFactDef(NodeId id, FactKey<Vector3> destKey, float speed, float stopDist, float priority, bool completeOnArrival)
                => (Id, _destKey, _speed, _stopDist, _priority, _completeOnArrival) = (id, destKey, speed, stopDist, priority, completeOnArrival);

            public IActivityInstance Bind(IBindContext ctx) => new Inst(
                ctx.CurrentPath,
                ctx.Capabilities.Require<IUnityTransformCapability>(),
                ctx.Capabilities.Require<IIntentSubmissionBus>().BindChannel(UnityNavigationChannels.Locomotion),
                ctx.Knowledge.BindRead(_destKey),
                _speed, _stopDist, _priority, _completeOnArrival);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IUnityTransformCapability _body;
                private readonly IntentChannelWriter<UnityMoveIntent> _move;
                private readonly FactReader<Vector3> _dest;
                private readonly float _speed;
                private readonly float _stopDist;
                private readonly float _priority;
                private readonly bool _completeOnArrival;

                public Inst(NodePath p, IUnityTransformCapability body, IntentChannelWriter<UnityMoveIntent> move,
                    FactReader<Vector3> dest, float speed, float stopDist, float priority, bool completeOnArrival) : base(p)
                    => (_body, _move, _dest, _speed, _stopDist, _priority, _completeOnArrival) = (body, move, dest, speed, stopDist, priority, completeOnArrival);

                protected override ActivityStatus OnEnter(in TickContext tick) => Step();
                protected override ActivityStatus OnTick(in TickContext tick) => Step();

                private ActivityStatus Step()
                {
                    if (!_dest.TryGet(out var target))
                    {
                        return ActivityStatus.Failed(new OutcomeTag("movement.destination_missing"));
                    }

                    Vector3 flat = target - _body.Position;
                    flat.y = 0f;
                    float arrivalRadius = Mathf.Max(0.35f, _stopDist + 0.35f);

                    if (_completeOnArrival && flat.sqrMagnitude <= arrivalRadius * arrivalRadius)
                    {
                        _move.Submit(UnityMoveIntent.Halt, _priority, Path);
                        return ActivityStatus.Succeeded();
                    }

                    _move.Submit(new UnityMoveIntent(target, _speed, _stopDist), _priority, Path);
                    return ActivityStatus.Running;
                }
            }
        }
    }

    [Serializable]
    [AliveNode("Movement/Patrol Around Home", Badge = "PATROL", AccentHex = "#4C8BF5", Tooltip = "Wanders between nearby navigable points around the agent's spawn position.")]
    public sealed class PatrolAroundHomeNodeModel : ActivityNodeModel
    {
        public float patrolRadius = 8.0f;
        public float speed = 3.2f;
        public float waitAtPointSeconds = 1.2f;
        public float intentPriority = 10f;

        public override IActivityDefinition Compile()
            => new PatrolHomeDef(NodeId, patrolRadius, speed, waitAtPointSeconds, intentPriority);

        private sealed class PatrolHomeDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly float _radius;
            private readonly float _speed;
            private readonly float _waitSec;
            private readonly float _priority;

            public PatrolHomeDef(NodeId id, float radius, float speed, float waitSec, float priority)
                => (Id, _radius, _speed, _waitSec, _priority) = (id, radius, speed, waitSec, priority);

            public IActivityInstance Bind(IBindContext ctx)
            {
                ctx.Capabilities.TryResolve<IPathfinderCapability>(out var pathfinder);
                return new Inst(
                    ctx.CurrentPath,
                    ctx.Capabilities.Require<IUnityTransformCapability>(),
                    ctx.Capabilities.Require<IIntentSubmissionBus>().BindChannel(UnityNavigationChannels.Locomotion),
                    pathfinder,
                    _radius, _speed, _waitSec, _priority);
            }

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IUnityTransformCapability _body;
                private readonly IntentChannelWriter<UnityMoveIntent> _move;
                private readonly IPathfinderCapability? _pathfinder;
                private readonly Vector3 _home;
                private readonly float _radius;
                private readonly float _speed;
                private readonly float _waitSec;
                private readonly float _priority;
                private Vector3 _waypoint;
                private bool _waiting;
                private double _waitUntil;

                public Inst(NodePath p, IUnityTransformCapability body, IntentChannelWriter<UnityMoveIntent> move,
                    IPathfinderCapability? pathfinder, float radius, float speed, float waitSec, float priority) : base(p)
                {
                    _body = body;
                    _move = move;
                    _pathfinder = pathfinder;
                    _home = body.Position;
                    _radius = Mathf.Max(1f, radius);
                    _speed = speed;
                    _waitSec = Mathf.Max(0f, waitSec);
                    _priority = priority;
                    _waypoint = _home;
                }

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    _waiting = false;
                    PickNextWaypoint(tick.Random);
                    return Step(in tick);
                }

                protected override ActivityStatus OnTick(in TickContext tick) => Step(in tick);

                private ActivityStatus Step(in TickContext tick)
                {
                    if (_waiting)
                    {
                        _move.Submit(UnityMoveIntent.Halt, _priority, Path);
                        if (tick.Time.ElapsedSeconds >= _waitUntil)
                        {
                            _waiting = false;
                            PickNextWaypoint(tick.Random);
                        }
                        else
                        {
                            tick.RequestWake(WakeHint.At(_waitUntil));
                        }

                        return ActivityStatus.Running;
                    }

                    Vector3 flat = _waypoint - _body.Position;
                    flat.y = 0f;
                    if (flat.sqrMagnitude <= 1.2f)
                    {
                        if (_waitSec > 0.01f)
                        {
                            _waiting = true;
                            _waitUntil = tick.Time.ElapsedSeconds + _waitSec;
                            _move.Submit(UnityMoveIntent.Halt, _priority, Path);
                            return ActivityStatus.Running;
                        }

                        PickNextWaypoint(tick.Random);
                    }

                    _move.Submit(new UnityMoveIntent(_waypoint, _speed, 0.5f), _priority, Path);
                    return ActivityStatus.Running;
                }

                private void PickNextWaypoint(IRandomSource rng)
                {
                    float angle = rng.NextFloat() * Mathf.PI * 2f;
                    float dist = Mathf.Lerp(1.5f, _radius, rng.NextFloat());
                    Vector3 raw = _home + new Vector3(Mathf.Cos(angle) * dist, 0f, Mathf.Sin(angle) * dist);
                    _waypoint = _pathfinder != null && _pathfinder.TrySamplePoint(raw, 3.0f, out var sampled) ? sampled : raw;
                }
            }
        }
    }

    [Serializable]
    [AliveNode("Movement/Flee From Fact Position", Badge = "FLEE", AccentHex = "#48C774", Tooltip = "Moves away from a threat Vector3 fact.")]
    public sealed class FleeFromFactNodeModel : ActivityNodeModel
    {
        public Vector3FactRef threatPositionFact = new Vector3FactRef();
        public float fleeDistance = 9.0f;
        public float speed = 6.0f;
        public float intentPriority = 45f;

        public override IActivityDefinition Compile()
            => new FleeDef(NodeId, threatPositionFact.ToFactKey(), fleeDistance, speed, intentPriority);

        private sealed class FleeDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly FactKey<Vector3> _threatKey;
            private readonly float _dist;
            private readonly float _speed;
            private readonly float _priority;

            public FleeDef(NodeId id, FactKey<Vector3> key, float dist, float speed, float prio)
                => (Id, _threatKey, _dist, _speed, _priority) = (id, key, dist, speed, prio);

            public IActivityInstance Bind(IBindContext ctx)
            {
                ctx.Capabilities.TryResolve<IPathfinderCapability>(out var pathfinder);
                return new Inst(
                    ctx.CurrentPath,
                    ctx.Capabilities.Require<IUnityTransformCapability>(),
                    ctx.Capabilities.Require<IIntentSubmissionBus>().BindChannel(UnityNavigationChannels.Locomotion),
                    pathfinder,
                    ctx.Knowledge.BindRead(_threatKey),
                    _dist, _speed, _priority);
            }

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IUnityTransformCapability _body;
                private readonly IntentChannelWriter<UnityMoveIntent> _move;
                private readonly IPathfinderCapability? _pathfinder;
                private readonly FactReader<Vector3> _threat;
                private readonly float _dist;
                private readonly float _speed;
                private readonly float _priority;

                public Inst(NodePath p, IUnityTransformCapability b, IntentChannelWriter<UnityMoveIntent> m,
                    IPathfinderCapability? pf, FactReader<Vector3> t, float dist, float speed, float prio) : base(p)
                    => (_body, _move, _pathfinder, _threat, _dist, _speed, _priority) = (b, m, pf, t, dist, speed, prio);

                protected override ActivityStatus OnEnter(in TickContext tick) => Step();
                protected override ActivityStatus OnTick(in TickContext tick) => Step();

                private ActivityStatus Step()
                {
                    Vector3 threatPos = _threat.GetOrDefault(Vector3.zero);
                    Vector3 away = _body.Position - threatPos;
                    away.y = 0f;
                    away = away.sqrMagnitude > 0.01f ? away.normalized : Vector3.back;
                    Vector3 raw = _body.Position + away * _dist;
                    Vector3 dest = _pathfinder != null && _pathfinder.TrySamplePoint(raw, 4.0f, out var sampled) ? sampled : raw;
                    _move.Submit(new UnityMoveIntent(dest, _speed, 0.5f), _priority, Path);
                    return ActivityStatus.Running;
                }
            }
        }
    }

    [Serializable]
    [AliveNode("Movement/Look At Fact Position", Badge = "LOOK", AccentHex = "#62C2CC", Tooltip = "Turns to look toward a Vector3 fact position.")]
    public sealed class LookAtFactNodeModel : ActivityNodeModel
    {
        public Vector3FactRef targetPositionFact = new Vector3FactRef();
        public float turnSpeedDegrees = 360f;
        public float weight = 1.5f;
        public float intentPriority = 25f;

        public override IActivityDefinition Compile()
            => new LookDef(NodeId, targetPositionFact.ToFactKey(), turnSpeedDegrees, weight, intentPriority);

        private sealed class LookDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly FactKey<Vector3> _key;
            private readonly float _turnSpeed;
            private readonly float _weight;
            private readonly float _priority;

            public LookDef(NodeId id, FactKey<Vector3> key, float turnSpeed, float weight, float prio)
                => (Id, _key, _turnSpeed, _weight, _priority) = (id, key, turnSpeed, weight, prio);

            public IActivityInstance Bind(IBindContext ctx) => new Inst(
                ctx.CurrentPath,
                ctx.Capabilities.Require<IIntentSubmissionBus>().BindChannel(UnityNavigationChannels.Look),
                ctx.Knowledge.BindRead(_key),
                _turnSpeed, _weight, _priority);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IntentChannelWriter<UnityLookIntent> _look;
                private readonly FactReader<Vector3> _target;
                private readonly float _turnSpeed;
                private readonly float _weight;
                private readonly float _priority;

                public Inst(NodePath p, IntentChannelWriter<UnityLookIntent> l, FactReader<Vector3> t,
                    float turnSpeed, float weight, float prio) : base(p)
                    => (_look, _target, _turnSpeed, _weight, _priority) = (l, t, turnSpeed, weight, prio);

                protected override ActivityStatus OnEnter(in TickContext tick) => Step();
                protected override ActivityStatus OnTick(in TickContext tick) => Step();

                private ActivityStatus Step()
                {
                    if (_target.TryGet(out var pos))
                    {
                        _look.Submit(new UnityLookIntent(pos, _turnSpeed), _priority, Path, _weight);
                    }

                    return ActivityStatus.Running;
                }
            }
        }
    }

    [Serializable]
    [AliveNode("Movement/Stop Movement", Badge = "HALT", AccentHex = "#8E9AAF", Tooltip = "Stops current movement and completes immediately.")]
    public sealed class StopMovementNodeModel : ActivityNodeModel
    {
        public float intentPriority = 35f;

        public override IActivityDefinition Compile() => new StopDef(NodeId, intentPriority);

        private sealed class StopDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly float _priority;
            public StopDef(NodeId id, float prio) => (Id, _priority) = (id, prio);

            public IActivityInstance Bind(IBindContext ctx) => new Inst(
                ctx.CurrentPath,
                ctx.Capabilities.Require<IIntentSubmissionBus>().BindChannel(UnityNavigationChannels.Locomotion),
                _priority);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IntentChannelWriter<UnityMoveIntent> _move;
                private readonly float _priority;
                public Inst(NodePath p, IntentChannelWriter<UnityMoveIntent> m, float prio) : base(p) => (_move, _priority) = (m, prio);
                protected override ActivityStatus OnEnter(in TickContext tick) { _move.Submit(UnityMoveIntent.Halt, _priority, Path); return ActivityStatus.Succeeded(); }
                protected override ActivityStatus OnTick(in TickContext tick) => ActivityStatus.Succeeded();
            }
        }
    }

    [Serializable]
    [AliveNode("Movement/Sample Nav Point", Badge = "SAMPLE", AccentHex = "#4CC3D9", Tooltip = "Picks a random navigable point around a center fact (or the agent) and stores it in a Vector3 fact.")]
    public sealed class SampleNavPointNodeModel : AliveActionNodeModel<SampleNavPointNodeModel.State>
    {
        public bool aroundCenterFact = false;
        public Vector3FactRef centerFact = new Vector3FactRef();
        public Vector3FactRef outputPointFact = new Vector3FactRef();
        public float minRadius = 2.0f;
        public float maxRadius = 7.0f;
        public float maxSampleDistance = 3.5f;
        public bool useXYPlane2D = false;

        public override string GetEditorSummary()
            => $"⌖ {(useXYPlane2D ? "2D " : "")}r={minRadius:0.#}–{maxRadius:0.#}m → {outputPointFact.ShortLabel}";

        public struct State
        {
            public IUnityTransformCapability Body;
            public IPathfinderCapability? Pathfinder;
            public FactReader<Vector3>? Center;
            public FactWriter<Vector3> Output;
        }

        protected override State OnBind(IBindContext ctx)
        {
            ctx.Capabilities.TryResolve<IPathfinderCapability>(out var pf);
            return new State
            {
                Body = ctx.Capabilities.Require<IUnityTransformCapability>(),
                Pathfinder = pf,
                Center = aroundCenterFact && centerFact.IsAssigned ? ctx.Knowledge.BindRead(centerFact.ToFactKey()) : (FactReader<Vector3>?)null,
                Output = ctx.Knowledge.BindWrite(outputPointFact.ToFactKey())
            };
        }

        protected override ActivityStatus OnTick(ref State s, NodePath path, in TickContext tick)
        {
            Vector3 anchor = s.Center.HasValue && s.Center.Value.TryGet(out var c) ? c : s.Body.Position;
            float angle = tick.Random.NextFloat() * Mathf.PI * 2f;
            float dist = Mathf.Lerp(Mathf.Max(0f, minRadius), Mathf.Max(minRadius, maxRadius), tick.Random.NextFloat());
            Vector3 offset = useXYPlane2D
                ? new Vector3(Mathf.Cos(angle) * dist, Mathf.Sin(angle) * dist, 0f)
                : new Vector3(Mathf.Cos(angle) * dist, 0f, Mathf.Sin(angle) * dist);
            Vector3 raw = anchor + offset;
            Vector3 finalPos = s.Pathfinder != null && s.Pathfinder.TrySamplePoint(raw, maxSampleDistance, out var sampled) ? sampled : raw;
            s.Output.Set(finalPos);
            return ActivityStatus.Succeeded();
        }
    }

    [Serializable]
    [AliveNode("Movement/Calculate Next Path Corner", Badge = "PATH", AccentHex = "#3CB8C8", Tooltip = "Computes a path without NavMeshAgent and writes the next waypoint into a Vector3 fact.")]
    public sealed class CalculateNextPathCornerNodeModel : AliveActionNodeModel<CalculateNextPathCornerNodeModel.State>
    {
        public Vector3FactRef destinationFact = new Vector3FactRef();
        public Vector3FactRef nextCornerFact = new Vector3FactRef();
        public BoolFactRef optionalHasPathFact = new BoolFactRef();
        public bool runOnceAndSucceed = false;

        public override string GetEditorSummary()
            => $"⇢ {destinationFact.ShortLabel} → {nextCornerFact.ShortLabel}";

        public struct State
        {
            public IUnityTransformCapability Body;
            public IPathfinderCapability Pathfinder;
            public FactReader<Vector3> Dest;
            public FactWriter<Vector3> NextCorner;
            public FactWriter<bool>? HasPath;
            public Vector3[] Corners;
        }

        protected override State OnBind(IBindContext ctx) => new State
        {
            Body = ctx.Capabilities.Require<IUnityTransformCapability>(),
            Pathfinder = ctx.Capabilities.Require<IPathfinderCapability>(),
            Dest = ctx.Knowledge.BindRead(destinationFact.ToFactKey()),
            NextCorner = ctx.Knowledge.BindWrite(nextCornerFact.ToFactKey()),
            HasPath = optionalHasPathFact.IsAssigned ? ctx.Knowledge.BindWrite(optionalHasPathFact.ToFactKey()) : (FactWriter<bool>?)null,
            Corners = new Vector3[32]
        };

        protected override ActivityStatus OnTick(ref State s, NodePath path, in TickContext tick)
        {
            if (!s.Dest.TryGet(out var dest))
            {
                s.HasPath?.Set(false);
                return ActivityStatus.Failed(new OutcomeTag("path.destination_missing"));
            }

            bool ok = s.Pathfinder.TryCalculatePathNonAlloc(s.Body.Position, dest, s.Corners, out int count) && count > 0;
            s.HasPath?.Set(ok);
            if (!ok)
            {
                return ActivityStatus.Failed(new OutcomeTag("path.unreachable"));
            }

            Vector3 next = count > 1 ? s.Corners[1] : s.Corners[0];
            s.NextCorner.Set(next);
            return runOnceAndSucceed ? ActivityStatus.Succeeded() : ActivityStatus.Running;
        }
    }

    public enum RelativeSteerMode : byte
    {
        Toward = 0,
        Away = 1,
        OrbitClockwise = 2,
        OrbitCounterClockwise = 3
    }

    [Serializable]
    [AliveNode("Movement/Steer Relative To Fact", Badge = "STEER", AccentHex = "#45C49E", Tooltip = "Steers toward, away from, or around a Vector3 fact using custom steering or NavMesh locomotion.")]
    public sealed class SteerRelativeToFactNodeModel : AliveActionNodeModel<SteerRelativeToFactNodeModel.State>
    {
        public Vector3FactRef targetFact = new Vector3FactRef();
        public RelativeSteerMode mode = RelativeSteerMode.OrbitClockwise;
        public float desiredOrbitRadius = 3.5f;
        public float speed = 2.4f;
        public float intentPriority = 28f;

        public override string GetEditorSummary()
            => mode is RelativeSteerMode.OrbitClockwise or RelativeSteerMode.OrbitCounterClockwise
                ? $"↻ {targetFact.ShortLabel} (r={desiredOrbitRadius:0.#}m)"
                : $"{(mode == RelativeSteerMode.Toward ? "→" : "↗")} {targetFact.ShortLabel} ({speed:0.#} m/s)";

        public struct State
        {
            public IUnityTransformCapability Body;
            public IntentChannelWriter<UnitySteeringIntent> Steer;
            public FactReader<Vector3> Target;
        }

        protected override State OnBind(IBindContext ctx) => new State
        {
            Body = ctx.Capabilities.Require<IUnityTransformCapability>(),
            Steer = ctx.Capabilities.Require<IIntentSubmissionBus>().BindChannel(UnityNavigationChannels.Steering),
            Target = ctx.Knowledge.BindRead(targetFact.ToFactKey())
        };

        protected override ActivityStatus OnTick(ref State s, NodePath path, in TickContext tick)
        {
            if (!s.Target.TryGet(out var center))
            {
                return ActivityStatus.Failed(new OutcomeTag("steering.target_missing"));
            }

            Vector3 toTarget = center - s.Body.Position;
            toTarget.y = 0f;
            float dist = toTarget.magnitude;
            Vector3 radial = dist > 0.001f ? toTarget / dist : Vector3.forward;

            Vector3 dir;
            switch (mode)
            {
                case RelativeSteerMode.Toward:
                    dir = radial;
                    break;
                case RelativeSteerMode.Away:
                    dir = -radial;
                    break;
                case RelativeSteerMode.OrbitClockwise:
                case RelativeSteerMode.OrbitCounterClockwise:
                {
                    float sign = mode == RelativeSteerMode.OrbitClockwise ? 1f : -1f;
                    Vector3 tangent = new Vector3(radial.z * sign, 0f, -radial.x * sign);
                    // Gentle radial spring pulls agent onto desiredOrbitRadius while orbiting smoothly
                    float radiusErr = Mathf.Clamp((dist - desiredOrbitRadius) * 0.65f, -0.85f, 0.85f);
                    dir = (tangent + radial * radiusErr).normalized;
                    break;
                }
                default:
                    dir = radial;
                    break;
            }

            s.Steer.Submit(new UnitySteeringIntent(dir, speed), intentPriority, path);
            return ActivityStatus.Running;
        }
    }

}
