#nullable enable
using System;
using Alive.Core;

namespace Alive.Composition
{
    /// <summary>
    /// Repeats a child Activity forever, a fixed number of times, or while a condition holds.
    /// Includes a per-tick iteration cap to guard against infinite synchronous 0-tick spin loops.
    /// </summary>
    public sealed class RepeatDefinition : IActivityDefinition
    {
        public NodeId Id { get; }
        public int MaxRepeats { get; }
        public int MaxIterationsPerTick { get; }
        public bool StopOnChildFailure { get; }
        private readonly IActivityDefinition _child;
        private readonly IConditionDefinition? _whileCondition;

        public RepeatDefinition(
            NodeId id,
            IActivityDefinition child,
            int maxRepeats = -1,
            IConditionDefinition? whileCondition = null,
            bool stopOnChildFailure = false,
            int maxIterationsPerTick = 8)
        {
            if (maxIterationsPerTick <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxIterationsPerTick));
            }

            Id = id;
            _child = child ?? throw new ArgumentNullException(nameof(child));
            MaxRepeats = maxRepeats;
            _whileCondition = whileCondition;
            StopOnChildFailure = stopOnChildFailure;
            MaxIterationsPerTick = maxIterationsPerTick;
        }

        public IActivityInstance Bind(IBindContext context)
        {
            return new Instance(
                context.CurrentPath,
                context.BindChild(_child),
                _whileCondition?.Bind(context),
                MaxRepeats,
                StopOnChildFailure,
                MaxIterationsPerTick);
        }

        private sealed class Instance : ActivityInstanceBase, IActivityHierarchy
        {
            private readonly IActivityInstance _child;
            private readonly IConditionInstance? _whileCondition;
            private readonly int _maxRepeats;
            private readonly bool _stopOnChildFailure;
            private readonly int _maxIterationsPerTick;
            private int _completedIterations;
            private OutcomeTag _pendingStopReason;

            public int ChildCount => 1;
            public IActivityInstance GetChild(int index) => _child;

            public Instance(
                NodePath path,
                IActivityInstance child,
                IConditionInstance? whileCondition,
                int maxRepeats,
                bool stopOnChildFailure,
                int maxIterationsPerTick)
                : base(path)
            {
                _child = child;
                _whileCondition = whileCondition;
                _maxRepeats = maxRepeats;
                _stopOnChildFailure = stopOnChildFailure;
                _maxIterationsPerTick = maxIterationsPerTick;
            }

            protected override ActivityStatus OnEnter(in TickContext tick)
            {
                _completedIterations = 0;
                _pendingStopReason = default;
                return AdvanceLoop(in tick, tickActiveChildFirst: false);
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

                return AdvanceLoop(in tick, tickActiveChildFirst: _child.IsActive());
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
            {
                _child.ForceAbort(in tick, reason);
            }

            protected override void OnDispose()
            {
                _whileCondition?.Dispose();
                _child.Dispose();
            }

            private ActivityStatus AdvanceLoop(in TickContext tick, bool tickActiveChildFirst)
            {
                int iterationsThisTick = 0;

                if (tickActiveChildFirst)
                {
                    var st = _child.Tick(in tick);
                    if (st.IsActive)
                    {
                        return ActivityStatus.Running;
                    }

                    if (!HandleCompletedIteration(st.Outcome, out var earlyExit))
                    {
                        return earlyExit;
                    }

                    iterationsThisTick++;
                }

                while (iterationsThisTick < _maxIterationsPerTick)
                {
                    if (_maxRepeats >= 0 && _completedIterations >= _maxRepeats)
                    {
                        return ActivityStatus.Succeeded();
                    }

                    if (_whileCondition != null && !_whileCondition.Evaluate(in tick))
                    {
                        return ActivityStatus.Succeeded();
                    }

                    var st = _child.Enter(in tick);
                    if (st.IsActive)
                    {
                        return ActivityStatus.Running;
                    }

                    if (!HandleCompletedIteration(st.Outcome, out var earlyExit))
                    {
                        return earlyExit;
                    }

                    iterationsThisTick++;
                }

                return ActivityStatus.Running;
            }

            private bool HandleCompletedIteration(ActivityOutcome outcome, out ActivityStatus exitStatus)
            {
                if (outcome.IsAborted || outcome.IsStopped)
                {
                    exitStatus = ActivityStatus.Completed(outcome);
                    return false;
                }

                if (outcome.IsFailed && _stopOnChildFailure)
                {
                    exitStatus = ActivityStatus.Completed(outcome);
                    return false;
                }

                _completedIterations++;
                if (_maxRepeats >= 0 && _completedIterations >= _maxRepeats)
                {
                    exitStatus = ActivityStatus.Succeeded();
                    return false;
                }

                exitStatus = default;
                return true;
            }
        }
    }
}
