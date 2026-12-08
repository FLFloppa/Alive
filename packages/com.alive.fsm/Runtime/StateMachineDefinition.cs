#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;

namespace Alive.FSM
{
    public sealed class FsmStateDefinition
    {
        public StateId Id { get; }
        public IActivityDefinition Activity { get; }
        public bool IsTerminal { get; }

        public FsmStateDefinition(StateId id, IActivityDefinition activity, bool isTerminal = false)
        {
            if (!id.IsValid)
            {
                throw new ArgumentException("StateId must not be empty.", nameof(id));
            }

            Id = id;
            Activity = activity ?? throw new ArgumentNullException(nameof(activity));
            IsTerminal = isTerminal;
        }
    }

    public sealed class FsmTransitionDefinition
    {
        public StateId FromState { get; } // Invalid/empty means AnyState transition
        public StateId ToState { get; }
        public ITransitionTriggerDefinition Trigger { get; }
        public FsmInterruptMode InterruptMode { get; }
        public bool AllowSelfTransition { get; }

        public bool IsAnyState => !FromState.IsValid;

        public FsmTransitionDefinition(
            StateId fromState,
            StateId toState,
            ITransitionTriggerDefinition trigger,
            FsmInterruptMode interruptMode = FsmInterruptMode.SoftStop,
            bool allowSelfTransition = false)
        {
            if (!toState.IsValid)
            {
                throw new ArgumentException("ToState must not be empty.", nameof(toState));
            }

            FromState = fromState;
            ToState = toState;
            Trigger = trigger ?? throw new ArgumentNullException(nameof(trigger));
            InterruptMode = interruptMode;
            AllowSelfTransition = allowSelfTransition;
        }
    }

    /// <summary>
    /// Finite / Hierarchical State Machine implementing IActivityDefinition.
    /// Any state can host ANY other IActivityDefinition (BT, Utility, nested FSM, GOAP, LLM, custom action).
    /// </summary>
    public sealed class StateMachineDefinition : IActivityDefinition
    {
        public NodeId Id { get; }
        public StateId InitialStateId { get; }
        public IReadOnlyList<FsmStateDefinition> States { get; }
        public IReadOnlyList<FsmTransitionDefinition> Transitions { get; }

        public StateMachineDefinition(
            NodeId id,
            StateId initialStateId,
            IReadOnlyList<FsmStateDefinition> states,
            IReadOnlyList<FsmTransitionDefinition> transitions)
        {
            Id = id;
            InitialStateId = initialStateId;
            States = states ?? throw new ArgumentNullException(nameof(states));
            Transitions = transitions ?? throw new ArgumentNullException(nameof(transitions));

            if (States.Count == 0)
            {
                throw new ArgumentException("StateMachine must define at least one state.", nameof(states));
            }
        }

        public IActivityInstance Bind(IBindContext context)
        {
            var stateIndexById = new Dictionary<StateId, int>(States.Count);
            var boundStates = new BoundState[States.Count];

            for (int i = 0; i < States.Count; i++)
            {
                var st = States[i];
                if (stateIndexById.ContainsKey(st.Id))
                {
                    context.ReportDiagnostic(new BindDiagnostic(
                        context.CurrentPath,
                        DiagnosticSeverity.Error,
                        "ALIVE_FSM_DUPLICATE_STATE",
                        $"Duplicate FSM state '{st.Id}'."));
                    continue;
                }

                stateIndexById.Add(st.Id, i);
                var stateCtx = context.ForChild(new NodeId(st.Id.Value));
                var actInstance = st.Activity.Bind(stateCtx);
                boundStates[i] = new BoundState(st.Id, actInstance, st.IsTerminal);
            }

            if (!stateIndexById.TryGetValue(InitialStateId, out int initialIndex))
            {
                context.ReportDiagnostic(new BindDiagnostic(
                    context.CurrentPath,
                    DiagnosticSeverity.Error,
                    "ALIVE_FSM_INVALID_INITIAL_STATE",
                    $"Initial state '{InitialStateId}' does not exist in FSM '{Id}'."));
                initialIndex = 0;
            }

            var perStateTransitions = new List<BoundTransition>[States.Count];
            for (int i = 0; i < States.Count; i++)
            {
                perStateTransitions[i] = new List<BoundTransition>();
            }

            var anyStateTransitions = new List<BoundTransition>();

            for (int i = 0; i < Transitions.Count; i++)
            {
                var tr = Transitions[i];
                if (!stateIndexById.TryGetValue(tr.ToState, out int toIndex))
                {
                    context.ReportDiagnostic(new BindDiagnostic(
                        context.CurrentPath,
                        DiagnosticSeverity.Error,
                        "ALIVE_FSM_INVALID_TARGET_STATE",
                        $"Transition target state '{tr.ToState}' does not exist in FSM '{Id}'."));
                    continue;
                }

                var boundTr = new BoundTransition(
                    toIndex,
                    tr.Trigger.Bind(context),
                    tr.Trigger.Description,
                    tr.InterruptMode,
                    tr.AllowSelfTransition,
                    tr.IsAnyState);

                if (tr.IsAnyState)
                {
                    anyStateTransitions.Add(boundTr);
                }
                else if (stateIndexById.TryGetValue(tr.FromState, out int fromIndex))
                {
                    perStateTransitions[fromIndex].Add(boundTr);
                }
                else
                {
                    boundTr.Trigger.Dispose();
                    context.ReportDiagnostic(new BindDiagnostic(
                        context.CurrentPath,
                        DiagnosticSeverity.Error,
                        "ALIVE_FSM_INVALID_SOURCE_STATE",
                        $"Transition source state '{tr.FromState}' does not exist in FSM '{Id}'."));
                }
            }

            var stateTransitionsArrays = new BoundTransition[States.Count][];
            for (int i = 0; i < States.Count; i++)
            {
                stateTransitionsArrays[i] = perStateTransitions[i].ToArray();
            }

            return new Instance(
                context.CurrentPath,
                initialIndex,
                boundStates,
                stateIndexById,
                stateTransitionsArrays,
                anyStateTransitions.ToArray());
        }

        private readonly struct BoundState
        {
            public readonly StateId Id;
            public readonly IActivityInstance Activity;
            public readonly bool IsTerminal;

            public BoundState(StateId id, IActivityInstance activity, bool isTerminal)
                => (Id, Activity, IsTerminal) = (id, activity, isTerminal);
        }

        private readonly struct BoundTransition
        {
            public readonly int ToIndex;
            public readonly ITransitionTriggerInstance Trigger;
            public readonly string Description;
            public readonly FsmInterruptMode InterruptMode;
            public readonly bool AllowSelfTransition;
            public readonly bool IsAnyState;

            public BoundTransition(
                int toIndex,
                ITransitionTriggerInstance trigger,
                string description,
                FsmInterruptMode interruptMode,
                bool allowSelfTransition,
                bool isAnyState)
            {
                ToIndex = toIndex;
                Trigger = trigger;
                Description = description;
                InterruptMode = interruptMode;
                AllowSelfTransition = allowSelfTransition;
                IsAnyState = isAnyState;
            }
        }

        private sealed class Instance : ActivityInstanceBase, IActivityHierarchy, ISnapshotable, IDiagnosticInspectable, IDecisionExplainer
        {
            private readonly int _initialIndex;
            private readonly BoundState[] _states;
            private readonly Dictionary<StateId, int> _stateIndexById;
            private readonly BoundTransition[][] _stateTransitions;
            private readonly BoundTransition[] _anyStateTransitions;

            private int _currentIndex = -1;
            private int _pendingTargetIndex = -1;
            private bool _currentStateCompleted;
            private ActivityOutcome _currentStateOutcome;
            private OutcomeTag _pendingStopReason;
            private int _restoredIndex = -1;
            private StateId _lastFromState;
            private StateId _lastToState;
            private bool _lastWasAnyState;

            public int ChildCount => _states.Length;
            public IActivityInstance GetChild(int index) => _states[index].Activity;
            public int SchemaVersion => 1;

            public Instance(
                NodePath path,
                int initialIndex,
                BoundState[] states,
                Dictionary<StateId, int> stateIndexById,
                BoundTransition[][] stateTransitions,
                BoundTransition[] anyStateTransitions)
                : base(path)
            {
                _initialIndex = initialIndex;
                _states = states;
                _stateIndexById = stateIndexById;
                _stateTransitions = stateTransitions;
                _anyStateTransitions = anyStateTransitions;
            }

            protected override ActivityStatus OnEnter(in TickContext tick)
            {
                _pendingTargetIndex = -1;
                _pendingStopReason = default;
                int startIndex = _restoredIndex >= 0 ? _restoredIndex : _initialIndex;
                _restoredIndex = -1;
                return EnterState(startIndex, in tick);
            }

            protected override ActivityStatus OnTick(in TickContext tick)
            {
                if (Phase == ActivityPhase.Stopping)
                {
                    if (_currentIndex >= 0 && IsActive(_states[_currentIndex].Activity))
                    {
                        var st = _states[_currentIndex].Activity.Tick(in tick);
                        if (st.IsActive)
                        {
                            return ActivityStatus.Stopping;
                        }
                    }

                    return ActivityStatus.Stopped(_pendingStopReason);
                }

                // 1. If waiting for a SoftStop transition to finish its commit window:
                if (_pendingTargetIndex >= 0)
                {
                    // Allow an urgent ForceAbort transition (e.g. death/stun) to supersede a pending SoftStop!
                    if (TryFindTriggeredTransition(in tick, out var urgent, forceAbortOnly: true))
                    {
                        return ExecuteTransition(urgent, in tick);
                    }

                    var stoppingState = _states[_currentIndex].Activity;
                    var stopTick = stoppingState.Tick(in tick);
                    if (stopTick.IsActive)
                    {
                        return ActivityStatus.Running;
                    }

                    int target = _pendingTargetIndex;
                    _pendingTargetIndex = -1;
                    return EnterState(target, in tick);
                }

                // 2. Evaluate transitions before ticking current state (handles immediate signals/facts):
                if (TryFindTriggeredTransition(in tick, out var preTransition, forceAbortOnly: false))
                {
                    return ExecuteTransition(preTransition, in tick);
                }

                // 3. Advance current state if still active:
                if (!_currentStateCompleted)
                {
                    var currentAct = _states[_currentIndex].Activity;
                    var status = currentAct.Tick(in tick);
                    if (status.IsCompleted)
                    {
                        _currentStateCompleted = true;
                        _currentStateOutcome = status.Outcome;

                        // Check completion transitions immediately on the same tick:
                        if (TryFindTriggeredTransition(in tick, out var postTransition, forceAbortOnly: false))
                        {
                            return ExecuteTransition(postTransition, in tick);
                        }

                        if (_states[_currentIndex].IsTerminal)
                        {
                            return ActivityStatus.Completed(_currentStateOutcome);
                        }
                    }
                }
                else
                {
                    // State finished earlier and has no matching transition yet -> wait for Signal/fact or terminal exit.
                    if (_states[_currentIndex].IsTerminal)
                    {
                        return ActivityStatus.Completed(_currentStateOutcome);
                    }

                    tick.RequestWake(WakeHint.UntilSignal);
                }

                return ActivityStatus.Running;
            }

            protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
            {
                _pendingStopReason = reason;
                _pendingTargetIndex = -1;

                if (_currentIndex >= 0 && IsActive(_states[_currentIndex].Activity))
                {
                    var st = _states[_currentIndex].Activity.RequestStop(in tick, reason);
                    if (st.IsActive)
                    {
                        return ActivityStatus.Stopping;
                    }
                }

                return ActivityStatus.Stopped(reason);
            }

            protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
            {
                _pendingTargetIndex = -1;
                if (_currentIndex >= 0 && IsActive(_states[_currentIndex].Activity))
                {
                    _states[_currentIndex].Activity.ForceAbort(in tick, reason);
                }
            }

            protected override void OnDispose()
            {
                for (int i = 0; i < _states.Length; i++)
                {
                    _states[i].Activity.Dispose();
                    var list = _stateTransitions[i];
                    for (int j = 0; j < list.Length; j++)
                    {
                        list[j].Trigger.Dispose();
                    }
                }

                for (int i = 0; i < _anyStateTransitions.Length; i++)
                {
                    _anyStateTransitions[i].Trigger.Dispose();
                }
            }

            public void CaptureSnapshot(ISnapshotWriter writer)
            {
                writer.WriteString(_currentIndex >= 0 ? _states[_currentIndex].Id.Value : string.Empty);
            }

            public void RestoreSnapshot(ISnapshotReader reader, int capturedSchemaVersion)
            {
                var id = reader.ReadString();
                if (!string.IsNullOrEmpty(id) && _stateIndexById.TryGetValue(new StateId(id!), out int idx))
                {
                    _restoredIndex = idx;
                }
                else
                {
                    throw new InvalidOperationException($"Saved FSM state '{id}' no longer exists in '{Path}'.");
                }
            }

            public void WriteDiagnostics(IDiagnosticWriter writer)
            {
                writer.WriteField("CurrentState", _currentIndex >= 0 ? _states[_currentIndex].Id.Value : "<none>");
                if (_pendingTargetIndex >= 0)
                {
                    writer.WriteField("PendingTransitionTarget", _states[_pendingTargetIndex].Id.Value);
                }

                if (_lastToState.IsValid)
                {
                    writer.WriteField("LastFromState", _lastWasAnyState ? string.Empty : _lastFromState.Value);
                    writer.WriteField("LastToState", _lastToState.Value);
                    writer.WriteField("LastWasAnyState", _lastWasAnyState ? "true" : "false");
                }
            }

            public void ExplainWhyNot(NodePath targetPath, in ExplainContext context, List<WhyNotReason> reasons)
            {
                int targetStateIdx = -1;
                for (int i = 0; i < _states.Length; i++)
                {
                    if (_states[i].Activity.Path.IsAncestorOrEqualOf(targetPath))
                    {
                        targetStateIdx = i;
                        break;
                    }
                }

                if (targetStateIdx < 0 || targetStateIdx == _currentIndex)
                {
                    return;
                }

                string targetName = _states[targetStateIdx].Id.Value;
                string currentName = _currentIndex >= 0 ? _states[_currentIndex].Id.Value : "<none>";

                if (_pendingTargetIndex == targetStateIdx)
                {
                    reasons.Add(new WhyNotReason(
                        Path,
                        WhyNotCategory.MinCommitLock,
                        $"Transitioning to '{targetName}' — waiting for '{currentName}' to finish Stopping",
                        $"SoftStop transition from '{currentName}' to '{targetName}' is already pending."));
                    return;
                }

                int matchingTransitions = 0;

                if (_currentIndex >= 0)
                {
                    var stateTrs = _stateTransitions[_currentIndex];
                    for (int i = 0; i < stateTrs.Length; i++)
                    {
                        if (stateTrs[i].ToIndex == targetStateIdx)
                        {
                            matchingTransitions++;
                            AddTransitionNotFiredReason(in stateTrs[i], currentName, targetName, in context, reasons);
                        }
                    }
                }

                for (int i = 0; i < _anyStateTransitions.Length; i++)
                {
                    if (_anyStateTransitions[i].ToIndex == targetStateIdx)
                    {
                        matchingTransitions++;
                        AddTransitionNotFiredReason(in _anyStateTransitions[i], "AnyState", targetName, in context, reasons);
                    }
                }

                if (matchingTransitions == 0)
                {
                    reasons.Add(new WhyNotReason(
                        Path,
                        WhyNotCategory.StateNotActive,
                        $"Active state is '{currentName}', no direct transition to '{targetName}'",
                        $"FSM '{Path.LocalId}' is currently in '{currentName}' and has no outgoing or AnyState transition targeting '{targetName}'.",
                        suggestedFix: $"Add a transition from '{currentName}' (or AnyState) to '{targetName}'."));
                }
            }

            private void AddTransitionNotFiredReason(
                in BoundTransition tr,
                string fromLabel,
                string toLabel,
                in ExplainContext context,
                List<WhyNotReason> reasons)
            {
                string detail = tr.Trigger is ITransitionTriggerExplainer explainer
                    ? explainer.DescribeNotTriggered(in context, _currentStateCompleted, _currentStateOutcome)
                    : $"Trigger '{tr.Description}' has not fired.";
                string? factId = tr.Trigger is ITransitionTriggerExplainer factExplainer ? factExplainer.RelatedFactId : null;

                reasons.Add(new WhyNotReason(
                    Path,
                    WhyNotCategory.TransitionNotTriggered,
                    $"Transition {fromLabel} -> {toLabel} ({tr.Description}) did not fire",
                    detail,
                    relatedFactId: factId));
            }

            private ActivityStatus EnterState(int index, in TickContext tick)
            {
                _currentIndex = index;
                _currentStateCompleted = false;
                _currentStateOutcome = default;

                ResetTriggersForState(index);

                var status = _states[index].Activity.Enter(in tick);
                if (status.IsCompleted)
                {
                    _currentStateCompleted = true;
                    _currentStateOutcome = status.Outcome;

                    if (TryFindTriggeredTransition(in tick, out var immediateTr, forceAbortOnly: false))
                    {
                        return ExecuteTransition(immediateTr, in tick);
                    }

                    if (_states[index].IsTerminal)
                    {
                        return ActivityStatus.Completed(status.Outcome);
                    }
                }

                return ActivityStatus.Running;
            }

            private ActivityStatus ExecuteTransition(in BoundTransition tr, in TickContext tick)
            {
                var fromId = _states[_currentIndex].Id;
                var toId = _states[tr.ToIndex].Id;
                _lastFromState = fromId;
                _lastToState = toId;
                _lastWasAnyState = tr.IsAnyState;

                if (tick.Trace is { IsEnabled: true } trace)
                {
                    trace.Record(new TraceRecord(
                        tick.AgentId,
                        tick.Time.TickIndex,
                        tick.Time.ElapsedSeconds,
                        Path,
                        new FsmTransitionTracePayload(fromId, toId, tr.Description, tr.InterruptMode)));
                }

                var currentAct = _states[_currentIndex].Activity;
                var reasonTag = new OutcomeTag("fsm.transition:" + toId.Value);

                if (IsActive(currentAct))
                {
                    if (tr.InterruptMode == FsmInterruptMode.ForceAbort)
                    {
                        currentAct.ForceAbort(in tick, reasonTag);
                    }
                    else
                    {
                        var stopStatus = currentAct.RequestStop(in tick, reasonTag);
                        if (stopStatus.IsActive)
                        {
                            _pendingTargetIndex = tr.ToIndex;
                            return ActivityStatus.Running;
                        }
                    }
                }

                _pendingTargetIndex = -1;
                return EnterState(tr.ToIndex, in tick);
            }

            private bool TryFindTriggeredTransition(
                in TickContext tick,
                out BoundTransition matched,
                bool forceAbortOnly)
            {
                // AnyState transitions are evaluated first (higher urgency, e.g. stun/death/alert).
                for (int i = 0; i < _anyStateTransitions.Length; i++)
                {
                    ref readonly var tr = ref _anyStateTransitions[i];
                    if (forceAbortOnly && tr.InterruptMode != FsmInterruptMode.ForceAbort)
                    {
                        continue;
                    }

                    if (!tr.AllowSelfTransition && tr.ToIndex == _currentIndex)
                    {
                        continue;
                    }

                    if (tr.Trigger.IsTriggered(in tick, _currentStateCompleted, _currentStateOutcome))
                    {
                        matched = tr;
                        return true;
                    }
                }

                var stateList = _stateTransitions[_currentIndex];
                for (int i = 0; i < stateList.Length; i++)
                {
                    ref readonly var tr = ref stateList[i];
                    if (forceAbortOnly && tr.InterruptMode != FsmInterruptMode.ForceAbort)
                    {
                        continue;
                    }

                    if (tr.Trigger.IsTriggered(in tick, _currentStateCompleted, _currentStateOutcome))
                    {
                        matched = tr;
                        return true;
                    }
                }

                matched = default;
                return false;
            }

            private void ResetTriggersForState(int stateIndex)
            {
                for (int i = 0; i < _anyStateTransitions.Length; i++)
                {
                    _anyStateTransitions[i].Trigger.OnStateEntered();
                }

                var list = _stateTransitions[stateIndex];
                for (int i = 0; i < list.Length; i++)
                {
                    list[i].Trigger.OnStateEntered();
                }
            }

            private static bool IsActive(IActivityInstance act)
                => act.Phase == ActivityPhase.Running || act.Phase == ActivityPhase.Stopping;
        }
    }

    public sealed class FsmBuilder
    {
        private readonly NodeId _id;
        private readonly StateId _initialState;
        private readonly List<FsmStateDefinition> _states = new List<FsmStateDefinition>();
        private readonly List<FsmTransitionDefinition> _transitions = new List<FsmTransitionDefinition>();

        internal FsmBuilder(NodeId id, StateId initialState)
        {
            _id = id;
            _initialState = initialState;
        }

        public FsmBuilder State(StateId id, IActivityDefinition activity, bool isTerminal = false)
        {
            _states.Add(new FsmStateDefinition(id, activity, isTerminal));
            return this;
        }

        public FsmBuilder Transition(
            StateId from,
            StateId to,
            ITransitionTriggerDefinition trigger,
            FsmInterruptMode interruptMode = FsmInterruptMode.SoftStop)
        {
            _transitions.Add(new FsmTransitionDefinition(from, to, trigger, interruptMode));
            return this;
        }

        public FsmBuilder AnyStateTransition(
            StateId to,
            ITransitionTriggerDefinition trigger,
            FsmInterruptMode interruptMode = FsmInterruptMode.ForceAbort,
            bool allowSelfTransition = false)
        {
            _transitions.Add(new FsmTransitionDefinition(default, to, trigger, interruptMode, allowSelfTransition));
            return this;
        }

        public StateMachineDefinition Build()
            => new StateMachineDefinition(_id, _initialState, _states.ToArray(), _transitions.ToArray());
    }

    public static class Fsm
    {
        public static FsmBuilder Machine(NodeId id, StateId initialState)
            => new FsmBuilder(id, initialState);

        public static ITransitionTriggerDefinition WhenFact<T>(
            FactKey<T> key,
            Func<T, bool> predicate,
            ScopeLookup lookup = ScopeLookup.SelfOrAncestors,
            bool resultWhenMissing = false)
            => new FactTransitionTrigger<T>(key, predicate, lookup, resultWhenMissing);

        public static ITransitionTriggerDefinition WhenFactTrue(
            FactKey<bool> key,
            ScopeLookup lookup = ScopeLookup.SelfOrAncestors)
            => new FactTransitionTrigger<bool>(key, static v => v, lookup, resultWhenMissing: false);

        public static ITransitionTriggerDefinition OnSignal<T>(
            SignalKey<T> key,
            Func<T, bool>? filter = null)
            => new SignalTransitionTrigger<T>(key, filter);

        public static ITransitionTriggerDefinition OnCompleted(
            CompletionKind? kind = null,
            OutcomeTag tag = default)
            => new CompletionTransitionTrigger(kind, tag);

        public static ITransitionTriggerDefinition When(Func<TickContext, bool> predicate, string? description = null)
            => new DelegateTransitionTrigger(predicate, description);
    }

    public sealed class FsmModule : IAliveModule
    {
        public string ModuleId => "com.alive.fsm";

        public void Register(IAliveCatalogBuilder builder)
        {
            builder.RegisterType<StateMachineDefinition>("alive.fsm.machine", "State Machine");
        }
    }
}
