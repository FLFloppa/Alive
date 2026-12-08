#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;

namespace Alive.BehaviorTree
{
    public enum BtAbortMode : byte
    {
        SoftStop = 0,
        ForceAbort = 1
    }

    /// <summary>
    /// Opt-in contract for BT guard/decorator nodes that can be reactively re-evaluated
    /// by a parent Selector when higher-priority branches become eligible (Observer Abort).
    /// </summary>
    public interface IBtConditionalBranch
    {
        bool CanEnterOrContinue(in TickContext tick);
        BtAbortMode AbortMode { get; }
    }

    public sealed class BtTracePayload : ITracePayload
    {
        public string EventKind { get; }
        public string Detail { get; }

        public BtTracePayload(string eventKind, string detail)
        {
            EventKind = eventKind;
            Detail = detail;
        }
    }

    /// <summary>
    /// Reactive Selector (Fallback): tries children left-to-right until one succeeds or stays active.
    /// If an earlier (higher-priority) child implements IBtConditionalBranch and becomes true while a
    /// lower-priority child is running, preempts the running child via SoftStop (respecting Stopping)
    /// or ForceAbort!
    /// </summary>
    public sealed class BtSelectorDefinition : IActivityDefinition
    {
        public NodeId Id { get; }
        public bool ReactiveReevaluate { get; }
        private readonly IActivityDefinition[] _children;

        public BtSelectorDefinition(NodeId id, bool reactiveReevaluate, params IActivityDefinition[] children)
        {
            Id = id;
            ReactiveReevaluate = reactiveReevaluate;
            _children = children ?? throw new ArgumentNullException(nameof(children));
        }

        public BtSelectorDefinition(NodeId id, params IActivityDefinition[] children)
            : this(id, reactiveReevaluate: true, children)
        {
        }

        public IActivityInstance Bind(IBindContext context)
        {
            var bound = new IActivityInstance[_children.Length];
            for (int i = 0; i < _children.Length; i++)
            {
                bound[i] = context.BindChild(_children[i]);
            }

            return new Instance(context.CurrentPath, ReactiveReevaluate, bound);
        }

        private sealed class Instance : ActivityInstanceBase, IActivityHierarchy, IDecisionExplainer
        {
            private readonly bool _reactive;
            private readonly IActivityInstance[] _children;
            private int _activeIndex = -1;
            private int _preemptTargetIndex = -1;
            private OutcomeTag _pendingStopReason;

            public int ChildCount => _children.Length;
            public IActivityInstance GetChild(int index) => _children[index];

            public Instance(NodePath path, bool reactive, IActivityInstance[] children) : base(path)
            {
                _reactive = reactive;
                _children = children;
            }

            public void ExplainWhyNot(NodePath targetPath, in ExplainContext context, List<WhyNotReason> reasons)
            {
                int targetIdx = -1;
                for (int i = 0; i < _children.Length; i++)
                {
                    if (_children[i].Path.IsAncestorOrEqualOf(targetPath))
                    {
                        targetIdx = i;
                        break;
                    }
                }

                if (targetIdx < 0 || targetIdx == _activeIndex)
                {
                    return;
                }

                if (_activeIndex >= 0 && _activeIndex < targetIdx)
                {
                    var activeChild = _children[_activeIndex];
                    reasons.Add(new WhyNotReason(
                        Path,
                        WhyNotCategory.HigherPrioritySibling,
                        $"Blocked by higher-priority branch '{activeChild.Path.LocalId}' (#{_activeIndex + 1} vs #{targetIdx + 1})",
                        $"BT Selector '{Path.LocalId}' is currently running branch #{_activeIndex + 1} ('{activeChild.Path.LocalId}'). Branch #{targetIdx + 1} only runs if earlier branches fail.",
                        suggestedFix: $"Move '{_children[targetIdx].Path.LocalId}' above '{activeChild.Path.LocalId}' or narrow the earlier branch's guard condition."));
                }
                else if (_activeIndex >= 0 && targetIdx < _activeIndex)
                {
                    var skippedChild = _children[targetIdx];
                    reasons.Add(new WhyNotReason(
                        Path,
                        WhyNotCategory.ConditionFalse,
                        $"Branch '{skippedChild.Path.LocalId}' (#{targetIdx + 1}) was skipped before reaching '{_children[_activeIndex].Path.LocalId}'",
                        $"Earlier branch '{skippedChild.Path.LocalId}' returned {skippedChild.LastOutcome.Kind} (phase={skippedChild.Phase}), so selector fell through to #{_activeIndex + 1}."));
                }
            }

            protected override ActivityStatus OnEnter(in TickContext tick)
            {
                _activeIndex = -1;
                _preemptTargetIndex = -1;
                _pendingStopReason = default;
                return TryFromIndex(0, in tick);
            }

            protected override ActivityStatus OnTick(in TickContext tick)
            {
                if (Phase == ActivityPhase.Stopping)
                {
                    if (_activeIndex >= 0 && IsActive(_children[_activeIndex]))
                    {
                        var st = _children[_activeIndex].Tick(in tick);
                        if (st.IsActive)
                        {
                            return ActivityStatus.Stopping;
                        }
                    }

                    _activeIndex = -1;
                    return ActivityStatus.Stopped(_pendingStopReason);
                }

                // Finish pending SoftStop preemption if active child was in a commit window:
                if (_preemptTargetIndex >= 0)
                {
                    var st = _children[_activeIndex].Tick(in tick);
                    if (st.IsActive)
                    {
                        return ActivityStatus.Running;
                    }

                    int target = _preemptTargetIndex;
                    _preemptTargetIndex = -1;
                    _activeIndex = -1;
                    return TryFromIndex(target, in tick);
                }

                // Reactive Observer Abort check on higher-priority branches (0 .. _activeIndex - 1):
                if (_reactive && _activeIndex > 0)
                {
                    for (int i = 0; i < _activeIndex; i++)
                    {
                        if (_children[i] is IBtConditionalBranch branch && branch.CanEnterOrContinue(in tick))
                        {
                            if (tick.Trace is { IsEnabled: true } trace)
                            {
                                trace.Record(new TraceRecord(
                                    tick.AgentId,
                                    tick.Time.TickIndex,
                                    tick.Time.ElapsedSeconds,
                                    Path,
                                    new BtTracePayload("bt.observer_abort",
                                        $"Branch[{i}] preempted Branch[{_activeIndex}] ({branch.AbortMode})")));
                            }

                            var reason = new OutcomeTag("bt.observer_abort");
                            if (branch.AbortMode == BtAbortMode.ForceAbort)
                            {
                                _children[_activeIndex].ForceAbort(in tick, reason);
                                _activeIndex = -1;
                                return TryFromIndex(i, in tick);
                            }

                            var stopSt = _children[_activeIndex].RequestStop(in tick, reason);
                            if (stopSt.IsActive)
                            {
                                _preemptTargetIndex = i;
                                return ActivityStatus.Running;
                            }

                            _activeIndex = -1;
                            return TryFromIndex(i, in tick);
                        }
                    }
                }

                if (_activeIndex < 0)
                {
                    return TryFromIndex(0, in tick);
                }

                var activeStatus = _children[_activeIndex].Tick(in tick);
                if (activeStatus.IsActive)
                {
                    return ActivityStatus.Running;
                }

                if (activeStatus.Outcome.IsSucceeded)
                {
                    _activeIndex = -1;
                    return ActivityStatus.Completed(activeStatus.Outcome);
                }

                if (activeStatus.Outcome.IsStopped || activeStatus.Outcome.IsAborted)
                {
                    _activeIndex = -1;
                    return ActivityStatus.Completed(activeStatus.Outcome);
                }

                int nextIndex = _activeIndex + 1;
                _activeIndex = -1;
                return TryFromIndex(nextIndex, in tick);
            }

            protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
            {
                _pendingStopReason = reason;
                _preemptTargetIndex = -1;
                if (_activeIndex >= 0 && IsActive(_children[_activeIndex]))
                {
                    var st = _children[_activeIndex].RequestStop(in tick, reason);
                    if (st.IsActive)
                    {
                        return ActivityStatus.Stopping;
                    }
                }

                _activeIndex = -1;
                return ActivityStatus.Stopped(reason);
            }

            protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
            {
                _preemptTargetIndex = -1;
                if (_activeIndex >= 0 && IsActive(_children[_activeIndex]))
                {
                    _children[_activeIndex].ForceAbort(in tick, reason);
                }

                _activeIndex = -1;
            }

            protected override void OnDispose()
            {
                for (int i = 0; i < _children.Length; i++)
                {
                    _children[i].Dispose();
                }
            }

            private ActivityStatus TryFromIndex(int startIndex, in TickContext tick)
            {
                ActivityOutcome lastFailure = ActivityOutcome.Failed();
                for (int i = startIndex; i < _children.Length; i++)
                {
                    var st = _children[i].Enter(in tick);
                    if (st.IsActive)
                    {
                        _activeIndex = i;
                        return ActivityStatus.Running;
                    }

                    if (st.Outcome.IsSucceeded || st.Outcome.IsStopped || st.Outcome.IsAborted)
                    {
                        _activeIndex = -1;
                        return ActivityStatus.Completed(st.Outcome);
                    }

                    lastFailure = st.Outcome;
                }

                _activeIndex = -1;
                return ActivityStatus.Completed(lastFailure);
            }

            private static bool IsActive(IActivityInstance act)
                => act.Phase == ActivityPhase.Running || act.Phase == ActivityPhase.Stopping;
        }
    }

    /// <summary>
    /// Behavior Tree Sequence: executes children left-to-right, failing immediately on first Failed child.
    /// Can also be probed reactively by a parent BtSelector if its first child is an IBtConditionalBranch.
    /// </summary>
    public sealed class BtSequenceDefinition : IActivityDefinition
    {
        public NodeId Id { get; }
        private readonly IActivityDefinition[] _children;

        public BtSequenceDefinition(NodeId id, params IActivityDefinition[] children)
        {
            Id = id;
            _children = children ?? throw new ArgumentNullException(nameof(children));
        }

        public IActivityInstance Bind(IBindContext context)
        {
            var bound = new IActivityInstance[_children.Length];
            for (int i = 0; i < _children.Length; i++)
            {
                bound[i] = context.BindChild(_children[i]);
            }

            return new Instance(context.CurrentPath, bound);
        }

        private sealed class Instance : ActivityInstanceBase, IActivityHierarchy, IBtConditionalBranch, IDecisionExplainer
        {
            private readonly IActivityInstance[] _children;
            private int _currentIndex;
            private OutcomeTag _pendingStopReason;

            public int ChildCount => _children.Length;
            public IActivityInstance GetChild(int index) => _children[index];

            public BtAbortMode AbortMode
                => _children.Length > 0 && _children[0] is IBtConditionalBranch branch
                    ? branch.AbortMode
                    : BtAbortMode.SoftStop;

            public Instance(NodePath path, IActivityInstance[] children) : base(path)
                => _children = children;

            public void ExplainWhyNot(NodePath targetPath, in ExplainContext context, List<WhyNotReason> reasons)
            {
                int targetIdx = -1;
                for (int i = 0; i < _children.Length; i++)
                {
                    if (_children[i].Path.IsAncestorOrEqualOf(targetPath))
                    {
                        targetIdx = i;
                        break;
                    }
                }

                if (targetIdx < 0 || targetIdx == _currentIndex)
                {
                    return;
                }

                if (_currentIndex < targetIdx && _currentIndex >= 0 && _currentIndex < _children.Length)
                {
                    var blocker = _children[_currentIndex];
                    reasons.Add(new WhyNotReason(
                        Path,
                        WhyNotCategory.SequenceWaiting,
                        $"Waiting for earlier sequence step '{blocker.Path.LocalId}' (#{_currentIndex + 1} of {_children.Length})",
                        $"Step #{_currentIndex + 1} ('{blocker.Path.LocalId}') is currently {blocker.Phase} ({blocker.LastOutcome.Kind}); step #{targetIdx + 1} runs only after it succeeds."));
                }
            }

            public bool CanEnterOrContinue(in TickContext tick)
                => _children.Length > 0 && _children[0] is IBtConditionalBranch branch && branch.CanEnterOrContinue(in tick);

            protected override ActivityStatus OnEnter(in TickContext tick)
            {
                _currentIndex = 0;
                _pendingStopReason = default;
                return Advance(in tick, enteringCurrent: true);
            }

            protected override ActivityStatus OnTick(in TickContext tick)
            {
                if (Phase == ActivityPhase.Stopping)
                {
                    if (_currentIndex < _children.Length && IsActive(_children[_currentIndex]))
                    {
                        var st = _children[_currentIndex].Tick(in tick);
                        if (st.IsActive)
                        {
                            return ActivityStatus.Stopping;
                        }
                    }

                    return ActivityStatus.Stopped(_pendingStopReason);
                }

                return Advance(in tick, enteringCurrent: false);
            }

            protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
            {
                _pendingStopReason = reason;
                if (_currentIndex < _children.Length && IsActive(_children[_currentIndex]))
                {
                    var st = _children[_currentIndex].RequestStop(in tick, reason);
                    if (st.IsActive)
                    {
                        return ActivityStatus.Stopping;
                    }
                }

                return ActivityStatus.Stopped(reason);
            }

            protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
            {
                if (_currentIndex < _children.Length && IsActive(_children[_currentIndex]))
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

            private ActivityStatus Advance(in TickContext tick, bool enteringCurrent)
            {
                while (_currentIndex < _children.Length)
                {
                    var child = _children[_currentIndex];
                    var st = enteringCurrent ? child.Enter(in tick) : child.Tick(in tick);
                    enteringCurrent = true;

                    if (st.IsActive)
                    {
                        return ActivityStatus.Running;
                    }

                    if (!st.Outcome.IsSucceeded)
                    {
                        return ActivityStatus.Completed(st.Outcome);
                    }

                    _currentIndex++;
                }

                return ActivityStatus.Succeeded();
            }

            private static bool IsActive(IActivityInstance act)
                => act.Phase == ActivityPhase.Running || act.Phase == ActivityPhase.Stopping;
        }
    }

    /// <summary>
    /// Condition leaf / reactive guard decorator in a Behavior Tree.
    /// Implements IBtConditionalBranch so parent BtSelector can reactively preempt lower-priority branches.
    /// </summary>
    public sealed class BtConditionGuardDefinition<T> : IActivityDefinition
    {
        public static readonly OutcomeTag ConditionFailedTag = new OutcomeTag("bt.condition_failed");

        public NodeId Id { get; }
        public BtAbortMode AbortMode { get; }
        public bool AbortSelfWhenFalse { get; }
        private readonly FactKey<T> _key;
        private readonly Func<T, bool> _predicate;
        private readonly ScopeLookup _lookup;
        private readonly bool _resultWhenMissing;
        private readonly IActivityDefinition? _child;

        public BtConditionGuardDefinition(
            NodeId id,
            FactKey<T> key,
            Func<T, bool> predicate,
            IActivityDefinition? child = null,
            BtAbortMode abortMode = BtAbortMode.SoftStop,
            bool abortSelfWhenFalse = true,
            ScopeLookup lookup = ScopeLookup.SelfOrAncestors,
            bool resultWhenMissing = false)
        {
            Id = id;
            _key = key ?? throw new ArgumentNullException(nameof(key));
            _predicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
            _child = child;
            AbortMode = abortMode;
            AbortSelfWhenFalse = abortSelfWhenFalse;
            _lookup = lookup;
            _resultWhenMissing = resultWhenMissing;
        }

        public IActivityInstance Bind(IBindContext context)
        {
            var reader = context.Knowledge.BindRead(_key, _lookup);
            var childInstance = _child != null ? context.BindChild(_child) : null;
            return new Instance(context.CurrentPath, _key.Id, reader, _predicate, _resultWhenMissing, childInstance, AbortMode, AbortSelfWhenFalse);
        }

        private sealed class Instance : ActivityInstanceBase, IActivityHierarchy, IBtConditionalBranch, IDecisionExplainer
        {
            private readonly string _factId;
            private readonly FactReader<T> _reader;
            private readonly Func<T, bool> _predicate;
            private readonly bool _resultWhenMissing;
            private readonly IActivityInstance? _child;
            private readonly bool _abortSelfWhenFalse;
            private bool _stoppingSelf;
            private OutcomeTag _pendingStopReason;

            public BtAbortMode AbortMode { get; }
            public int ChildCount => _child != null ? 1 : 0;
            public IActivityInstance GetChild(int index) => _child!;

            public Instance(
                NodePath path,
                string factId,
                FactReader<T> reader,
                Func<T, bool> predicate,
                bool resultWhenMissing,
                IActivityInstance? child,
                BtAbortMode abortMode,
                bool abortSelfWhenFalse)
                : base(path)
            {
                _factId = factId;
                _reader = reader;
                _predicate = predicate;
                _resultWhenMissing = resultWhenMissing;
                _child = child;
                AbortMode = abortMode;
                _abortSelfWhenFalse = abortSelfWhenFalse;
            }

            public bool CanEnterOrContinue(in TickContext tick)
                => _reader.TryGet(out var value) ? _predicate(value) : _resultWhenMissing;

            public void ExplainWhyNot(NodePath targetPath, in ExplainContext context, List<WhyNotReason> reasons)
            {
                bool hasValue = _reader.TryGet(out var value);
                bool satisfied = hasValue ? _predicate(value) : _resultWhenMissing;
                if (!satisfied)
                {
                    string valText = hasValue ? (value?.ToString() ?? "null") : "<missing>";
                    reasons.Add(new WhyNotReason(
                        Path,
                        WhyNotCategory.ConditionFalse,
                        $"BT Condition on '{_factId}' is FALSE (current = {valText})",
                        $"Guard '{Path.LocalId}' requires predicate on fact '{_factId}' to evaluate true, but current value is {valText}.",
                        relatedFactId: _factId,
                        suggestedFix: $"Set fact '{_factId}' to a value that satisfies the guard predicate."));
                }
            }

            protected override ActivityStatus OnEnter(in TickContext tick)
            {
                _stoppingSelf = false;
                _pendingStopReason = default;

                if (!CanEnterOrContinue(in tick))
                {
                    return ActivityStatus.Failed(ConditionFailedTag);
                }

                return _child != null ? _child.Enter(in tick) : ActivityStatus.Succeeded();
            }

            protected override ActivityStatus OnTick(in TickContext tick)
            {
                if (_child == null)
                {
                    return CanEnterOrContinue(in tick)
                        ? ActivityStatus.Succeeded()
                        : ActivityStatus.Failed(ConditionFailedTag);
                }

                if (Phase == ActivityPhase.Stopping)
                {
                    var st = _child.Tick(in tick);
                    return st.IsActive ? ActivityStatus.Stopping : ActivityStatus.Stopped(_pendingStopReason);
                }

                if (_stoppingSelf)
                {
                    var st = _child.Tick(in tick);
                    return st.IsActive ? ActivityStatus.Running : ActivityStatus.Failed(ConditionFailedTag);
                }

                if (_abortSelfWhenFalse && !CanEnterOrContinue(in tick))
                {
                    if (AbortMode == BtAbortMode.ForceAbort)
                    {
                        _child.ForceAbort(in tick, ConditionFailedTag);
                        return ActivityStatus.Failed(ConditionFailedTag);
                    }

                    var stopSt = _child.RequestStop(in tick, ConditionFailedTag);
                    if (stopSt.IsActive)
                    {
                        _stoppingSelf = true;
                        return ActivityStatus.Running;
                    }

                    return ActivityStatus.Failed(ConditionFailedTag);
                }

                return _child.Tick(in tick);
            }

            protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
            {
                _pendingStopReason = reason;
                if (_child != null && (_child.Phase == ActivityPhase.Running || _child.Phase == ActivityPhase.Stopping))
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
                => _child?.ForceAbort(in tick, reason);

            protected override void OnDispose() => _child?.Dispose();
        }
    }

    public sealed class BtInverterDefinition : IActivityDefinition
    {
        public NodeId Id { get; }
        private readonly IActivityDefinition _child;

        public BtInverterDefinition(NodeId id, IActivityDefinition child)
            => (Id, _child) = (id, child ?? throw new ArgumentNullException(nameof(child)));

        public IActivityInstance Bind(IBindContext context)
            => new Instance(context.CurrentPath, context.BindChild(_child));

        private sealed class Instance : ActivityInstanceBase, IActivityHierarchy
        {
            private readonly IActivityInstance _child;
            private OutcomeTag _pendingStopReason;

            public int ChildCount => 1;
            public IActivityInstance GetChild(int index) => _child;

            public Instance(NodePath path, IActivityInstance child) : base(path) => _child = child;

            protected override ActivityStatus OnEnter(in TickContext tick)
                => Invert(_child.Enter(in tick));

            protected override ActivityStatus OnTick(in TickContext tick)
            {
                var st = _child.Tick(in tick);
                if (Phase == ActivityPhase.Stopping)
                {
                    return st.IsActive ? ActivityStatus.Stopping : ActivityStatus.Stopped(_pendingStopReason);
                }

                return Invert(st);
            }

            protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
            {
                _pendingStopReason = reason;
                var st = _child.RequestStop(in tick, reason);
                return st.IsActive ? ActivityStatus.Stopping : ActivityStatus.Stopped(reason);
            }

            protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
                => _child.ForceAbort(in tick, reason);

            protected override void OnDispose() => _child.Dispose();

            private static ActivityStatus Invert(ActivityStatus status)
            {
                if (status.IsActive) return status;
                if (status.Outcome.IsSucceeded) return ActivityStatus.Failed(status.Outcome.Tag);
                if (status.Outcome.IsFailed) return ActivityStatus.Succeeded(status.Outcome.Tag);
                return status;
            }
        }
    }

    public sealed class BtRandomSelectorDefinition : IActivityDefinition
    {
        public NodeId Id { get; }
        private readonly IActivityDefinition[] _children;

        public BtRandomSelectorDefinition(NodeId id, params IActivityDefinition[] children)
        {
            Id = id;
            _children = children ?? throw new ArgumentNullException(nameof(children));
        }

        public IActivityInstance Bind(IBindContext context)
        {
            var bound = new IActivityInstance[_children.Length];
            for (int i = 0; i < _children.Length; i++)
            {
                bound[i] = context.BindChild(_children[i]);
            }

            return new Instance(context.CurrentPath, bound);
        }

        private sealed class Instance : ActivityInstanceBase, IActivityHierarchy
        {
            private readonly IActivityInstance[] _children;
            private readonly int[] _order;
            private int _cursor;
            private OutcomeTag _pendingStopReason;

            public int ChildCount => _children.Length;
            public IActivityInstance GetChild(int index) => _children[index];

            public Instance(NodePath path, IActivityInstance[] children) : base(path)
            {
                _children = children;
                _order = new int[children.Length];
            }

            protected override ActivityStatus OnEnter(in TickContext tick)
            {
                for (int i = 0; i < _order.Length; i++) _order[i] = i;
                // Deterministic Fisher-Yates using tick.Random
                for (int i = _order.Length - 1; i > 0; i--)
                {
                    int j = tick.Random.NextInt(0, i + 1);
                    int tmp = _order[i];
                    _order[i] = _order[j];
                    _order[j] = tmp;
                }

                _cursor = 0;
                return TryNext(in tick);
            }

            protected override ActivityStatus OnTick(in TickContext tick)
            {
                var current = _children[_order[_cursor]];
                var st = current.Tick(in tick);
                if (Phase == ActivityPhase.Stopping)
                {
                    return st.IsActive ? ActivityStatus.Stopping : ActivityStatus.Stopped(_pendingStopReason);
                }

                if (st.IsActive) return ActivityStatus.Running;
                if (st.Outcome.IsSucceeded || st.Outcome.IsStopped || st.Outcome.IsAborted) return st;

                _cursor++;
                return TryNext(in tick);
            }

            protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
            {
                _pendingStopReason = reason;
                if (_cursor < _order.Length)
                {
                    var st = _children[_order[_cursor]].RequestStop(in tick, reason);
                    if (st.IsActive) return ActivityStatus.Stopping;
                }

                return ActivityStatus.Stopped(reason);
            }

            protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
            {
                if (_cursor < _order.Length) _children[_order[_cursor]].ForceAbort(in tick, reason);
            }

            protected override void OnDispose()
            {
                for (int i = 0; i < _children.Length; i++) _children[i].Dispose();
            }

            private ActivityStatus TryNext(in TickContext tick)
            {
                while (_cursor < _order.Length)
                {
                    var st = _children[_order[_cursor]].Enter(in tick);
                    if (st.IsActive) return ActivityStatus.Running;
                    if (st.Outcome.IsSucceeded || st.Outcome.IsStopped || st.Outcome.IsAborted) return st;
                    _cursor++;
                }

                return ActivityStatus.Failed();
            }
        }
    }

    public static class Bt
    {
        public static BtSelectorDefinition Selector(NodeId id, params IActivityDefinition[] children)
            => new BtSelectorDefinition(id, reactiveReevaluate: true, children);

        public static BtSelectorDefinition NonReactiveSelector(NodeId id, params IActivityDefinition[] children)
            => new BtSelectorDefinition(id, reactiveReevaluate: false, children);

        public static BtSequenceDefinition Sequence(NodeId id, params IActivityDefinition[] children)
            => new BtSequenceDefinition(id, children);

        public static BtConditionGuardDefinition<T> Condition<T>(
            NodeId id,
            FactKey<T> key,
            Func<T, bool> predicate,
            BtAbortMode abortMode = BtAbortMode.SoftStop,
            ScopeLookup lookup = ScopeLookup.SelfOrAncestors,
            bool resultWhenMissing = false)
            => new BtConditionGuardDefinition<T>(id, key, predicate, child: null, abortMode, true, lookup, resultWhenMissing);

        public static BtConditionGuardDefinition<T> Guard<T>(
            NodeId id,
            FactKey<T> key,
            Func<T, bool> predicate,
            IActivityDefinition child,
            BtAbortMode abortMode = BtAbortMode.SoftStop,
            bool abortSelfWhenFalse = true,
            ScopeLookup lookup = ScopeLookup.SelfOrAncestors,
            bool resultWhenMissing = false)
            => new BtConditionGuardDefinition<T>(id, key, predicate, child, abortMode, abortSelfWhenFalse, lookup, resultWhenMissing);

        public static BtInverterDefinition Invert(NodeId id, IActivityDefinition child)
            => new BtInverterDefinition(id, child);

        public static BtRandomSelectorDefinition RandomSelector(NodeId id, params IActivityDefinition[] children)
            => new BtRandomSelectorDefinition(id, children);
    }

    public sealed class BehaviorTreeModule : IAliveModule
    {
        public string ModuleId => "com.alive.behaviortree";

        public void Register(IAliveCatalogBuilder builder)
        {
            builder
                .RegisterType<BtSelectorDefinition>("alive.bt.selector", "BT Selector")
                .RegisterType<BtSequenceDefinition>("alive.bt.sequence", "BT Sequence")
                .RegisterType<BtInverterDefinition>("alive.bt.inverter", "BT Inverter")
                .RegisterType<BtRandomSelectorDefinition>("alive.bt.random_selector", "BT Random Selector");
        }
    }
}
