#nullable enable
using System;
using Alive.Core;

namespace Alive.Composition
{
    public enum SequenceFailurePolicy : byte
    {
        StopOnFailure = 0,
        ContinueOnFailure = 1
    }

    /// <summary>
    /// Executes child Activity Definitions strictly in order.
    /// Respects child Stopping commit windows and supports Snapshot persistence of the active step index.
    /// </summary>
    public sealed class SequenceDefinition : IActivityDefinition
    {
        public NodeId Id { get; }
        public SequenceFailurePolicy FailurePolicy { get; }
        private readonly IActivityDefinition[] _children;

        public SequenceDefinition(
            NodeId id,
            SequenceFailurePolicy failurePolicy,
            params IActivityDefinition[] children)
        {
            Id = id;
            FailurePolicy = failurePolicy;
            _children = children ?? throw new ArgumentNullException(nameof(children));
        }

        public SequenceDefinition(NodeId id, params IActivityDefinition[] children)
            : this(id, SequenceFailurePolicy.StopOnFailure, children)
        {
        }

        public IActivityInstance Bind(IBindContext context)
        {
            var instances = new IActivityInstance[_children.Length];
            for (int i = 0; i < _children.Length; i++)
            {
                instances[i] = context.BindChild(_children[i]);
            }

            return new Instance(context.CurrentPath, FailurePolicy, instances);
        }

        private sealed class Instance : ActivityInstanceBase, IActivityHierarchy, ISnapshotable
        {
            private readonly SequenceFailurePolicy _failurePolicy;
            private readonly IActivityInstance[] _children;
            private int _currentIndex;
            private OutcomeTag _pendingStopReason;
            private bool _hasPendingRestoreIndex;

            public int ChildCount => _children.Length;
            public IActivityInstance GetChild(int index) => _children[index];
            public int SchemaVersion => 1;

            public Instance(NodePath path, SequenceFailurePolicy failurePolicy, IActivityInstance[] children)
                : base(path)
            {
                _failurePolicy = failurePolicy;
                _children = children;
            }

            protected override ActivityStatus OnEnter(in TickContext tick)
            {
                if (!_hasPendingRestoreIndex)
                {
                    _currentIndex = 0;
                }
                else
                {
                    _hasPendingRestoreIndex = false;
                }

                _pendingStopReason = default;
                return AdvanceFromCurrent(in tick, enteringCurrent: true);
            }

            protected override ActivityStatus OnTick(in TickContext tick)
            {
                if (_currentIndex >= _children.Length)
                {
                    return Phase == ActivityPhase.Stopping
                        ? ActivityStatus.Stopped(_pendingStopReason)
                        : ActivityStatus.Succeeded();
                }

                var child = _children[_currentIndex];
                var childStatus = child.IsActive()
                    ? child.Tick(in tick)
                    : child.Enter(in tick);

                if (Phase == ActivityPhase.Stopping)
                {
                    return childStatus.IsActive
                        ? ActivityStatus.Stopping
                        : ActivityStatus.Stopped(_pendingStopReason);
                }

                return HandleChildStatus(childStatus, in tick);
            }

            protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
            {
                _pendingStopReason = reason;
                if (_currentIndex < _children.Length)
                {
                    var child = _children[_currentIndex];
                    if (child.IsActive())
                    {
                        var childStatus = child.RequestStop(in tick, reason);
                        if (childStatus.IsActive)
                        {
                            return ActivityStatus.Stopping;
                        }
                    }
                }

                return ActivityStatus.Stopped(reason);
            }

            protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
            {
                if (_currentIndex < _children.Length)
                {
                    _children[_currentIndex].ForceAbort(in tick, reason);
                }
            }

            protected override void OnDispose()
            {
                for (int i = 0; i < _children.Length; i++)
                {
                    _children[i].Dispose();
                }
            }

            public void CaptureSnapshot(ISnapshotWriter writer)
            {
                writer.WriteInt(_currentIndex);
            }

            public void RestoreSnapshot(ISnapshotReader reader, int capturedSchemaVersion)
            {
                int index = reader.ReadInt();
                if (index < 0 || index >= _children.Length)
                {
                    _currentIndex = 0;
                    _hasPendingRestoreIndex = false;
                }
                else
                {
                    _currentIndex = index;
                    _hasPendingRestoreIndex = true;
                }
            }

            private ActivityStatus AdvanceFromCurrent(in TickContext tick, bool enteringCurrent)
            {
                while (_currentIndex < _children.Length)
                {
                    var child = _children[_currentIndex];
                    var status = enteringCurrent ? child.Enter(in tick) : child.Tick(in tick);
                    enteringCurrent = true;

                    if (status.IsActive)
                    {
                        return ActivityStatus.Running;
                    }

                    if (status.Outcome.IsFailed && _failurePolicy == SequenceFailurePolicy.StopOnFailure)
                    {
                        return ActivityStatus.Completed(status.Outcome);
                    }

                    if (status.Outcome.IsStopped || status.Outcome.IsAborted)
                    {
                        return ActivityStatus.Completed(status.Outcome);
                    }

                    _currentIndex++;
                }

                return ActivityStatus.Succeeded();
            }

            private ActivityStatus HandleChildStatus(ActivityStatus childStatus, in TickContext tick)
            {
                if (childStatus.IsActive)
                {
                    return ActivityStatus.Running;
                }

                if (childStatus.Outcome.IsFailed && _failurePolicy == SequenceFailurePolicy.StopOnFailure)
                {
                    return ActivityStatus.Completed(childStatus.Outcome);
                }

                if (childStatus.Outcome.IsStopped || childStatus.Outcome.IsAborted)
                {
                    return ActivityStatus.Completed(childStatus.Outcome);
                }

                _currentIndex++;
                return AdvanceFromCurrent(in tick, enteringCurrent: true);
            }
        }
    }

    internal static class ActivityPhaseExtensions
    {
        public static bool IsActive(this IActivityInstance instance)
            => instance.Phase == ActivityPhase.Running || instance.Phase == ActivityPhase.Stopping;
    }
}
