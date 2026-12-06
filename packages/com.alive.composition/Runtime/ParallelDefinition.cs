#nullable enable
using System;
using Alive.Core;

namespace Alive.Composition
{
    public enum ParallelCompletionPolicy : byte
    {
        /// <summary>Runs continuously until externally stopped or aborted (ideal for agent root layers).</summary>
        NeverComplete = 0,

        /// <summary>Completes when all children have completed; fails if any child fails.</summary>
        WaitAll = 1,

        /// <summary>Completes as soon as any child completes, softly stopping remaining active children.</summary>
        FirstCompleted = 2,

        /// <summary>Completes with Succeeded when any child succeeds, or Failed if all fail.</summary>
        FirstSucceeded = 3,

        /// <summary>Child index 0 drives completion; remaining children are softly stopped when primary ends.</summary>
        PrimaryDrivesCompletion = 4
    }

    /// <summary>
    /// Executes multiple child Activity Definitions concurrently on the same simulation tick,
    /// properly combining per-child WakeHints and coordinating graceful Stopping / ForceAbort.
    /// </summary>
    public sealed class ParallelDefinition : IActivityDefinition
    {
        public NodeId Id { get; }
        public ParallelCompletionPolicy Policy { get; }
        private readonly IActivityDefinition[] _children;

        public ParallelDefinition(
            NodeId id,
            ParallelCompletionPolicy policy,
            params IActivityDefinition[] children)
        {
            Id = id;
            Policy = policy;
            _children = children ?? throw new ArgumentNullException(nameof(children));
        }

        public IActivityInstance Bind(IBindContext context)
        {
            var instances = new IActivityInstance[_children.Length];
            for (int i = 0; i < _children.Length; i++)
            {
                instances[i] = context.BindChild(_children[i]);
            }

            return new Instance(context.CurrentPath, Policy, instances);
        }

        private sealed class Instance : ActivityInstanceBase, IActivityHierarchy
        {
            private readonly ParallelCompletionPolicy _policy;
            private readonly IActivityInstance[] _children;
            private readonly bool[] _finished;
            private bool _drainingForCompletion;
            private ActivityOutcome _pendingFinalOutcome;

            public int ChildCount => _children.Length;
            public IActivityInstance GetChild(int index) => _children[index];

            public Instance(NodePath path, ParallelCompletionPolicy policy, IActivityInstance[] children)
                : base(path)
            {
                _policy = policy;
                _children = children;
                _finished = new bool[children.Length];
            }

            protected override ActivityStatus OnEnter(in TickContext tick)
            {
                _drainingForCompletion = false;
                _pendingFinalOutcome = default;
                Array.Clear(_finished, 0, _finished.Length);

                if (_children.Length == 0)
                {
                    return _policy == ParallelCompletionPolicy.NeverComplete
                        ? ActivityStatus.Running
                        : ActivityStatus.Succeeded();
                }

                return StepChildren(in tick, isInitialEnter: true);
            }

            protected override ActivityStatus OnTick(in TickContext tick)
            {
                if (_children.Length == 0)
                {
                    if (Phase == ActivityPhase.Stopping)
                    {
                        return ActivityStatus.Completed(_pendingFinalOutcome);
                    }

                    tick.RequestWake(WakeHint.UntilSignal);
                    return ActivityStatus.Running;
                }

                return StepChildren(in tick, isInitialEnter: false);
            }

            protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
            {
                _drainingForCompletion = true;
                _pendingFinalOutcome = ActivityOutcome.Stopped(reason);
                return StopRemainingActiveChildren(in tick, reason)
                    ? ActivityStatus.Stopping
                    : ActivityStatus.Completed(_pendingFinalOutcome);
            }

            protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
            {
                for (int i = 0; i < _children.Length; i++)
                {
                    if (_children[i].IsActive())
                    {
                        _children[i].ForceAbort(in tick, reason);
                    }
                }
            }

            protected override void OnDispose()
            {
                for (int i = 0; i < _children.Length; i++)
                {
                    _children[i].Dispose();
                }
            }

            private ActivityStatus StepChildren(in TickContext tick, bool isInitialEnter)
            {
                var combinedWake = WakeHint.UntilSignal;
                bool anyActive = false;

                for (int i = 0; i < _children.Length; i++)
                {
                    if (_finished[i])
                    {
                        continue;
                    }

                    var child = _children[i];
                    var savedWake = tick.PushWakeScope();
                    ActivityStatus childStatus;

                    if (isInitialEnter)
                    {
                        childStatus = child.Enter(in tick);
                    }
                    else if (child.IsActive())
                    {
                        childStatus = child.Tick(in tick);
                    }
                    else
                    {
                        childStatus = ActivityStatus.Completed(child.LastOutcome);
                    }

                    var childWake = tick.PopWakeScope(savedWake);

                    if (childStatus.IsActive)
                    {
                        anyActive = true;
                        combinedWake = WakeHint.Min(combinedWake, childWake);
                    }
                    else
                    {
                        _finished[i] = true;
                    }
                }

                if (_drainingForCompletion || Phase == ActivityPhase.Stopping)
                {
                    if (anyActive)
                    {
                        tick.RequestWake(combinedWake);
                        return ActivityStatus.Stopping;
                    }

                    return ActivityStatus.Completed(_pendingFinalOutcome);
                }

                if (TryResolvePolicyCompletion(out var finalOutcome))
                {
                    if (anyActive)
                    {
                        _drainingForCompletion = true;
                        _pendingFinalOutcome = finalOutcome;
                        if (StopRemainingActiveChildren(in tick, finalOutcome.Tag))
                        {
                            tick.RequestWake(WakeHint.Immediate);
                            return ActivityStatus.Stopping;
                        }
                    }

                    return ActivityStatus.Completed(finalOutcome);
                }

                tick.RequestWake(anyActive ? combinedWake : WakeHint.UntilSignal);
                return ActivityStatus.Running;
            }

            private bool StopRemainingActiveChildren(in TickContext tick, OutcomeTag reason)
            {
                bool anyStillStopping = false;
                for (int i = 0; i < _children.Length; i++)
                {
                    if (_finished[i])
                    {
                        continue;
                    }

                    var child = _children[i];
                    if (child.IsActive())
                    {
                        var st = child.RequestStop(in tick, reason);
                        if (st.IsActive)
                        {
                            anyStillStopping = true;
                        }
                        else
                        {
                            _finished[i] = true;
                        }
                    }
                    else
                    {
                        _finished[i] = true;
                    }
                }

                return anyStillStopping;
            }

            private bool TryResolvePolicyCompletion(out ActivityOutcome outcome)
            {
                switch (_policy)
                {
                    case ParallelCompletionPolicy.NeverComplete:
                        outcome = default;
                        return false;

                    case ParallelCompletionPolicy.PrimaryDrivesCompletion:
                        if (_finished[0])
                        {
                            outcome = _children[0].LastOutcome;
                            return true;
                        }

                        outcome = default;
                        return false;

                    case ParallelCompletionPolicy.FirstCompleted:
                        for (int i = 0; i < _children.Length; i++)
                        {
                            if (_finished[i])
                            {
                                outcome = _children[i].LastOutcome;
                                return true;
                            }
                        }

                        outcome = default;
                        return false;

                    case ParallelCompletionPolicy.FirstSucceeded:
                        bool allDone = true;
                        ActivityOutcome lastFail = ActivityOutcome.Failed();
                        for (int i = 0; i < _children.Length; i++)
                        {
                            if (_finished[i])
                            {
                                if (_children[i].LastOutcome.IsSucceeded)
                                {
                                    outcome = _children[i].LastOutcome;
                                    return true;
                                }

                                lastFail = _children[i].LastOutcome;
                            }
                            else
                            {
                                allDone = false;
                            }
                        }

                        if (allDone)
                        {
                            outcome = lastFail;
                            return true;
                        }

                        outcome = default;
                        return false;

                    case ParallelCompletionPolicy.WaitAll:
                    default:
                        ActivityOutcome? firstFailure = null;
                        for (int i = 0; i < _children.Length; i++)
                        {
                            if (!_finished[i])
                            {
                                outcome = default;
                                return false;
                            }

                            if (firstFailure == null && _children[i].LastOutcome.IsFailed)
                            {
                                firstFailure = _children[i].LastOutcome;
                            }
                        }

                        outcome = firstFailure ?? ActivityOutcome.Succeeded();
                        return true;
                }
            }
        }
    }
}
