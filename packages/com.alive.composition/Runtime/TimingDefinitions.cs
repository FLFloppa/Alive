#nullable enable
using System;
using Alive.Core;

namespace Alive.Composition
{
    /// <summary>
    /// Waits for a duration in SimulationTime, emitting WakeHint.At(endTime) so schedulers
    /// can sleep the Agent with zero CPU cost, and persists remaining time in Snapshots.
    /// </summary>
    public sealed class DelayDefinition : IActivityDefinition
    {
        public NodeId Id { get; }
        public double DurationSeconds { get; }

        public DelayDefinition(NodeId id, double durationSeconds)
        {
            if (durationSeconds < 0.0)
            {
                throw new ArgumentOutOfRangeException(nameof(durationSeconds));
            }

            Id = id;
            DurationSeconds = durationSeconds;
        }

        public IActivityInstance Bind(IBindContext context)
            => new Instance(context.CurrentPath, DurationSeconds);

        private sealed class Instance : ActivityInstanceBase, ISnapshotable
        {
            private readonly double _durationSeconds;
            private double _endTimeSeconds;
            private bool _hasRestoredEndTime;

            public int SchemaVersion => 1;

            public Instance(NodePath path, double durationSeconds) : base(path)
            {
                _durationSeconds = durationSeconds;
            }

            protected override ActivityStatus OnEnter(in TickContext tick)
            {
                if (_durationSeconds <= 0.0)
                {
                    return ActivityStatus.Succeeded();
                }

                if (!_hasRestoredEndTime)
                {
                    _endTimeSeconds = tick.Time.ElapsedSeconds + _durationSeconds;
                }
                else
                {
                    _hasRestoredEndTime = false;
                }

                if (tick.Time.ElapsedSeconds >= _endTimeSeconds)
                {
                    return ActivityStatus.Succeeded();
                }

                tick.RequestWake(WakeHint.At(_endTimeSeconds));
                return ActivityStatus.Running;
            }

            protected override ActivityStatus OnTick(in TickContext tick)
            {
                if (tick.Time.ElapsedSeconds >= _endTimeSeconds)
                {
                    return ActivityStatus.Succeeded();
                }

                tick.RequestWake(WakeHint.At(_endTimeSeconds));
                return ActivityStatus.Running;
            }

            public void CaptureSnapshot(ISnapshotWriter writer)
            {
                writer.WriteBool(Phase == ActivityPhase.Running);
                writer.WriteDouble(_endTimeSeconds);
            }

            public void RestoreSnapshot(ISnapshotReader reader, int capturedSchemaVersion)
            {
                bool wasRunning = reader.ReadBool();
                double endTime = reader.ReadDouble();
                _endTimeSeconds = endTime;
                _hasRestoredEndTime = wasRunning;
            }
        }
    }

    /// <summary>
    /// Enforces a minimum cooldown interval in SimulationTime between child executions.
    /// </summary>
    public sealed class CooldownDefinition : IActivityDefinition
    {
        public static readonly OutcomeTag OnCooldownTag = new OutcomeTag("composition.on_cooldown");

        public NodeId Id { get; }
        public double CooldownSeconds { get; }
        private readonly IActivityDefinition _child;

        public CooldownDefinition(NodeId id, double cooldownSeconds, IActivityDefinition child)
        {
            if (cooldownSeconds < 0.0)
            {
                throw new ArgumentOutOfRangeException(nameof(cooldownSeconds));
            }

            Id = id;
            CooldownSeconds = cooldownSeconds;
            _child = child ?? throw new ArgumentNullException(nameof(child));
        }

        public IActivityInstance Bind(IBindContext context)
            => new Instance(context.CurrentPath, CooldownSeconds, context.BindChild(_child));

        private sealed class Instance : ActivityInstanceBase, IActivityHierarchy, ISnapshotable
        {
            private readonly double _cooldownSeconds;
            private readonly IActivityInstance _child;
            private double _nextAllowedTime = double.NegativeInfinity;
            private OutcomeTag _pendingStopReason;

            public int ChildCount => 1;
            public IActivityInstance GetChild(int index) => _child;
            public int SchemaVersion => 1;

            public Instance(NodePath path, double cooldownSeconds, IActivityInstance child)
                : base(path)
            {
                _cooldownSeconds = cooldownSeconds;
                _child = child;
            }

            protected override ActivityStatus OnEnter(in TickContext tick)
            {
                if (tick.Time.ElapsedSeconds < _nextAllowedTime)
                {
                    return ActivityStatus.Failed(OnCooldownTag);
                }

                var st = _child.Enter(in tick);
                if (st.IsCompleted)
                {
                    _nextAllowedTime = tick.Time.ElapsedSeconds + _cooldownSeconds;
                }

                return st;
            }

            protected override ActivityStatus OnTick(in TickContext tick)
            {
                if (Phase == ActivityPhase.Stopping)
                {
                    var stStop = _child.Tick(in tick);
                    if (stStop.IsActive)
                    {
                        return ActivityStatus.Stopping;
                    }

                    _nextAllowedTime = tick.Time.ElapsedSeconds + _cooldownSeconds;
                    return ActivityStatus.Stopped(_pendingStopReason);
                }

                var st = _child.Tick(in tick);
                if (st.IsCompleted)
                {
                    _nextAllowedTime = tick.Time.ElapsedSeconds + _cooldownSeconds;
                }

                return st;
            }

            protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
            {
                _pendingStopReason = reason;
                if (_child.IsActive())
                {
                    var st = _child.RequestStop(in tick, reason);
                    if (st.IsActive)
                    {
                        return ActivityStatus.Stopping;
                    }
                }

                _nextAllowedTime = tick.Time.ElapsedSeconds + _cooldownSeconds;
                return ActivityStatus.Stopped(reason);
            }

            protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
            {
                _child.ForceAbort(in tick, reason);
            }

            protected override void OnDispose() => _child.Dispose();

            public void CaptureSnapshot(ISnapshotWriter writer) => writer.WriteDouble(_nextAllowedTime);

            public void RestoreSnapshot(ISnapshotReader reader, int capturedSchemaVersion)
                => _nextAllowedTime = reader.ReadDouble();
        }
    }

    /// <summary>
    /// Bounds a child Activity's execution time; triggers SoftStop or ForceAbort when exceeded.
    /// </summary>
    public sealed class TimeoutDefinition : IActivityDefinition
    {
        public static readonly OutcomeTag TimedOutTag = new OutcomeTag("composition.timed_out");

        public NodeId Id { get; }
        public double TimeoutSeconds { get; }
        public LayerInterruptMode InterruptMode { get; }
        private readonly IActivityDefinition _child;

        public TimeoutDefinition(
            NodeId id,
            double timeoutSeconds,
            IActivityDefinition child,
            LayerInterruptMode interruptMode = LayerInterruptMode.SoftStop)
        {
            if (timeoutSeconds < 0.0)
            {
                throw new ArgumentOutOfRangeException(nameof(timeoutSeconds));
            }

            Id = id;
            TimeoutSeconds = timeoutSeconds;
            InterruptMode = interruptMode;
            _child = child ?? throw new ArgumentNullException(nameof(child));
        }

        public IActivityInstance Bind(IBindContext context)
            => new Instance(context.CurrentPath, TimeoutSeconds, InterruptMode, context.BindChild(_child));

        private sealed class Instance : ActivityInstanceBase, IActivityHierarchy
        {
            private readonly double _timeoutSeconds;
            private readonly LayerInterruptMode _interruptMode;
            private readonly IActivityInstance _child;
            private double _deadlineSeconds;
            private bool _stoppingDueToTimeout;
            private OutcomeTag _pendingStopReason;

            public int ChildCount => 1;
            public IActivityInstance GetChild(int index) => _child;

            public Instance(
                NodePath path,
                double timeoutSeconds,
                LayerInterruptMode interruptMode,
                IActivityInstance child)
                : base(path)
            {
                _timeoutSeconds = timeoutSeconds;
                _interruptMode = interruptMode;
                _child = child;
            }

            protected override ActivityStatus OnEnter(in TickContext tick)
            {
                _stoppingDueToTimeout = false;
                _pendingStopReason = default;
                _deadlineSeconds = tick.Time.ElapsedSeconds + _timeoutSeconds;

                var saved = tick.PushWakeScope();
                var st = _child.Enter(in tick);
                var childWake = tick.PopWakeScope(saved);
                if (st.IsActive)
                {
                    tick.RequestWake(WakeHint.Min(childWake, WakeHint.At(_deadlineSeconds)));
                }

                return st;
            }

            protected override ActivityStatus OnTick(in TickContext tick)
            {
                if (Phase == ActivityPhase.Stopping)
                {
                    if (_child.IsActive())
                    {
                        var st = _child.Tick(in tick);
                        if (st.IsActive)
                        {
                            return ActivityStatus.Stopping;
                        }
                    }

                    return ActivityStatus.Stopped(_pendingStopReason);
                }

                if (_stoppingDueToTimeout)
                {
                    var st = _child.Tick(in tick);
                    return st.IsActive ? ActivityStatus.Running : ActivityStatus.Failed(TimedOutTag);
                }

                if (tick.Time.ElapsedSeconds >= _deadlineSeconds)
                {
                    if (_interruptMode == LayerInterruptMode.ForceAbort)
                    {
                        _child.ForceAbort(in tick, TimedOutTag);
                        return ActivityStatus.Failed(TimedOutTag);
                    }

                    var stopStatus = _child.RequestStop(in tick, TimedOutTag);
                    if (stopStatus.IsActive)
                    {
                        _stoppingDueToTimeout = true;
                        return ActivityStatus.Running;
                    }

                    return ActivityStatus.Failed(TimedOutTag);
                }

                var saved = tick.PushWakeScope();
                var tickStatus = _child.Tick(in tick);
                var childWake = tick.PopWakeScope(saved);
                if (tickStatus.IsActive)
                {
                    tick.RequestWake(WakeHint.Min(childWake, WakeHint.At(_deadlineSeconds)));
                }

                return tickStatus;
            }

            protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
            {
                _pendingStopReason = reason;
                if (_child.IsActive())
                {
                    var st = _child.RequestStop(in tick, reason);
                    if (st.IsActive)
                    {
                        return ActivityStatus.Stopping;
                    }
                }

                return ActivityStatus.Stopped(reason);
            }

            protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
                => _child.ForceAbort(in tick, reason);

            protected override void OnDispose() => _child.Dispose();
        }
    }
}
