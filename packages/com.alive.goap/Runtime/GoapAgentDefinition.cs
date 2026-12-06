#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Alive.Core;

namespace Alive.GOAP
{
    /// <summary>
    /// Binds one or more WorldAtomKeys to KnowledgeScope facts during Bind Phase.
    /// </summary>
    public interface IWorldAtomSensorDefinition
    {
        WorldAtomKey Atom { get; }
        IWorldAtomSensorInstance Bind(IBindContext context);
    }

    public interface IWorldAtomSensorInstance : IDisposable
    {
        bool ReadValue(in TickContext tick);
    }

    public sealed class FactWorldAtomSensorDefinition<T> : IWorldAtomSensorDefinition
    {
        public WorldAtomKey Atom { get; }
        private readonly FactKey<T> _factKey;
        private readonly Func<T, bool> _predicate;
        private readonly ScopeLookup _lookup;
        private readonly bool _defaultWhenMissing;

        public FactWorldAtomSensorDefinition(
            WorldAtomKey atom,
            FactKey<T> factKey,
            Func<T, bool> predicate,
            ScopeLookup lookup = ScopeLookup.SelfOrAncestors,
            bool defaultWhenMissing = false)
        {
            Atom = atom;
            _factKey = factKey ?? throw new ArgumentNullException(nameof(factKey));
            _predicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
            _lookup = lookup;
            _defaultWhenMissing = defaultWhenMissing;
        }

        public IWorldAtomSensorInstance Bind(IBindContext context)
            => new Instance(context.Knowledge.BindRead(_factKey, _lookup), _predicate, _defaultWhenMissing);

        private sealed class Instance : IWorldAtomSensorInstance
        {
            private readonly FactReader<T> _reader;
            private readonly Func<T, bool> _predicate;
            private readonly bool _defaultWhenMissing;

            public Instance(FactReader<T> reader, Func<T, bool> predicate, bool defaultWhenMissing)
                => (_reader, _predicate, _defaultWhenMissing) = (reader, predicate, defaultWhenMissing);

            public bool ReadValue(in TickContext tick)
                => _reader.TryGet(out var v) ? _predicate(v) : _defaultWhenMissing;

            public void Dispose() { }
        }
    }

    /// <summary>
    /// Optional dynamic cost evaluator for a GOAP action (bound during Bind Phase).
    /// </summary>
    public interface IGoapFloatEvaluatorDefinition
    {
        IGoapFloatEvaluatorInstance Bind(IBindContext context);
    }

    public interface IGoapFloatEvaluatorInstance : IDisposable
    {
        float Evaluate(in TickContext tick);
    }

    public sealed class ConstantGoapFloatEvaluator : IGoapFloatEvaluatorDefinition, IGoapFloatEvaluatorInstance
    {
        private readonly float _value;
        public ConstantGoapFloatEvaluator(float value) => _value = value;
        public IGoapFloatEvaluatorInstance Bind(IBindContext context) => this;
        public float Evaluate(in TickContext tick) => _value;
        public void Dispose() { }
    }

    public sealed class FactGoapFloatEvaluator : IGoapFloatEvaluatorDefinition
    {
        private readonly FactKey<float> _key;
        private readonly float _fallback;
        private readonly ScopeLookup _lookup;

        public FactGoapFloatEvaluator(FactKey<float> key, float fallback = 0f, ScopeLookup lookup = ScopeLookup.SelfOrAncestors)
            => (_key, _fallback, _lookup) = (key ?? throw new ArgumentNullException(nameof(key)), fallback, lookup);

        public IGoapFloatEvaluatorInstance Bind(IBindContext context)
            => new Inst(context.Knowledge.BindRead(_key, _lookup), _fallback);

        private sealed class Inst : IGoapFloatEvaluatorInstance
        {
            private readonly FactReader<float> _reader;
            private readonly float _fallback;
            public Inst(FactReader<float> reader, float fallback) => (_reader, _fallback) = (reader, fallback);
            public float Evaluate(in TickContext tick) => _reader.GetOrDefault(_fallback);
            public void Dispose() { }
        }
    }

    /// <summary>
    /// Open procedural precondition evaluated against live Knowledge facts or Capabilities right before GOAP planning.
    /// Returning false excludes this action from the A* planning graph without needing extra boolean WorldState64 bits
    /// (e.g. numeric inventory checks like wood >= 5 or live world-availability checks).
    /// </summary>
    public interface IGoapActionConditionDefinition
    {
        IGoapActionConditionInstance Bind(IBindContext context);
    }

    public interface IGoapActionConditionInstance : IDisposable
    {
        bool CanExecute(in TickContext tick);
    }

    /// <summary>
    /// Procedural GOAP action precondition backed by a typed KnowledgeScope fact and predicate.
    /// </summary>
    public sealed class FactPredicateGoapCondition<T> : IGoapActionConditionDefinition
    {
        private readonly FactKey<T> _factKey;
        private readonly Func<T, bool> _predicate;
        private readonly ScopeLookup _lookup;
        private readonly bool _defaultWhenMissing;

        public FactPredicateGoapCondition(
            FactKey<T> factKey,
            Func<T, bool> predicate,
            ScopeLookup lookup = ScopeLookup.SelfOrAncestors,
            bool defaultWhenMissing = false)
        {
            _factKey = factKey ?? throw new ArgumentNullException(nameof(factKey));
            _predicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
            _lookup = lookup;
            _defaultWhenMissing = defaultWhenMissing;
        }

        public IGoapActionConditionInstance Bind(IBindContext context)
            => new Inst(context.Knowledge.BindRead(_factKey, _lookup), _predicate, _defaultWhenMissing);

        private sealed class Inst : IGoapActionConditionInstance
        {
            private readonly FactReader<T> _reader;
            private readonly Func<T, bool> _predicate;
            private readonly bool _defaultWhenMissing;

            public Inst(FactReader<T> reader, Func<T, bool> predicate, bool defaultWhenMissing)
                => (_reader, _predicate, _defaultWhenMissing) = (reader, predicate, defaultWhenMissing);

            public bool CanExecute(in TickContext tick)
                => _reader.TryGet(out var v) ? _predicate(v) : _defaultWhenMissing;

            public void Dispose() { }
        }
    }

    /// <summary>
    /// Delegate-backed procedural GOAP action precondition for custom world/capability checks.
    /// </summary>
    public sealed class DelegateGoapActionCondition : IGoapActionConditionDefinition
    {
        private readonly Func<IBindContext, Func<TickContext, bool>> _factory;

        public DelegateGoapActionCondition(Func<bool> predicate)
        {
            if (predicate == null) throw new ArgumentNullException(nameof(predicate));
            _factory = _ => _ => predicate();
        }

        public DelegateGoapActionCondition(Func<IBindContext, Func<TickContext, bool>> factory)
        {
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        }

        public IGoapActionConditionInstance Bind(IBindContext context)
            => new Inst(_factory(context));

        private sealed class Inst : IGoapActionConditionInstance
        {
            private readonly Func<TickContext, bool> _predicate;
            public Inst(Func<TickContext, bool> predicate) => _predicate = predicate;
            public bool CanExecute(in TickContext tick) => _predicate(tick);
            public void Dispose() { }
        }
    }

    /// <summary>
    /// Logical AND composition of multiple IGoapActionConditionDefinitions.
    /// </summary>
    public sealed class CompositeAllGoapActionCondition : IGoapActionConditionDefinition
    {
        private readonly IGoapActionConditionDefinition[] _conditions;

        public CompositeAllGoapActionCondition(IReadOnlyList<IGoapActionConditionDefinition> conditions)
        {
            if (conditions == null) throw new ArgumentNullException(nameof(conditions));
            _conditions = new IGoapActionConditionDefinition[conditions.Count];
            for (int i = 0; i < conditions.Count; i++)
            {
                _conditions[i] = conditions[i] ?? throw new ArgumentNullException(nameof(conditions));
            }
        }

        public IGoapActionConditionInstance Bind(IBindContext context)
        {
            var bound = new IGoapActionConditionInstance[_conditions.Length];
            for (int i = 0; i < _conditions.Length; i++)
            {
                bound[i] = _conditions[i].Bind(context);
            }

            return new Inst(bound);
        }

        private sealed class Inst : IGoapActionConditionInstance
        {
            private readonly IGoapActionConditionInstance[] _conditions;
            public Inst(IGoapActionConditionInstance[] conditions) => _conditions = conditions;

            public bool CanExecute(in TickContext tick)
            {
                for (int i = 0; i < _conditions.Length; i++)
                {
                    if (!_conditions[i].CanExecute(in tick))
                    {
                        return false;
                    }
                }

                return true;
            }

            public void Dispose()
            {
                for (int i = 0; i < _conditions.Length; i++)
                {
                    _conditions[i].Dispose();
                }
            }
        }
    }

    public sealed class GoapActionDefinition
    {
        public string Name { get; }
        public IActivityDefinition Activity { get; }
        public IReadOnlyList<WorldAtomAssignment> Preconditions { get; }
        public IReadOnlyList<WorldAtomAssignment> Effects { get; }
        public IGoapFloatEvaluatorDefinition CostEvaluator { get; }
        public IGoapActionConditionDefinition? ProceduralPrecondition { get; }

        public GoapActionDefinition(
            string name,
            IActivityDefinition activity,
            IReadOnlyList<WorldAtomAssignment> preconditions,
            IReadOnlyList<WorldAtomAssignment> effects,
            IGoapFloatEvaluatorDefinition? costEvaluator = null,
            IGoapActionConditionDefinition? proceduralPrecondition = null)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Action name must not be empty.", nameof(name));
            Name = name;
            Activity = activity ?? throw new ArgumentNullException(nameof(activity));
            Preconditions = preconditions ?? Array.Empty<WorldAtomAssignment>();
            Effects = effects ?? Array.Empty<WorldAtomAssignment>();
            CostEvaluator = costEvaluator ?? new ConstantGoapFloatEvaluator(1f);
            ProceduralPrecondition = proceduralPrecondition;
        }
    }

    public sealed class GoapGoalDefinition
    {
        public string Name { get; }
        public IReadOnlyList<WorldAtomAssignment> DesiredState { get; }
        public IGoapFloatEvaluatorDefinition PriorityEvaluator { get; }

        public GoapGoalDefinition(
            string name,
            IReadOnlyList<WorldAtomAssignment> desiredState,
            IGoapFloatEvaluatorDefinition? priorityEvaluator = null)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Goal name must not be empty.", nameof(name));
            Name = name;
            DesiredState = desiredState ?? throw new ArgumentNullException(nameof(desiredState));
            PriorityEvaluator = priorityEvaluator ?? new ConstantGoapFloatEvaluator(1f);
        }
    }

    /// <summary>
    /// Policy deciding how long a failed GOAP action should be excluded from replanning based on OutcomeTag.
    /// </summary>
    public interface IGoapFailurePolicy
    {
        double GetExclusionDurationSeconds(string actionName, OutcomeTag failureTag);
    }

    public sealed class DefaultGoapFailurePolicy : IGoapFailurePolicy
    {
        public double DefaultBackoffSeconds { get; }
        public DefaultGoapFailurePolicy(double defaultBackoffSeconds = 5.0) => DefaultBackoffSeconds = defaultBackoffSeconds;
        public double GetExclusionDurationSeconds(string actionName, OutcomeTag failureTag) => DefaultBackoffSeconds;
    }

    /// <summary>
    /// GOAP paradigm implementing IActivityDefinition.
    /// Plans sequences of arbitrary nested IActivityDefinitions using A* (Synchronous, TimeSliced, or BackgroundAsync)
    /// and replans dynamically when an action step returns Failed(OutcomeTag).
    /// </summary>
    public sealed class GoapAgentDefinition : IActivityDefinition
    {
        public static readonly OutcomeTag NoPlanFoundTag = new OutcomeTag("goap.no_plan_found");

        public NodeId Id { get; }
        public GoapPlanningMode PlanningMode { get; }
        public int MaxExpandedNodes { get; }
        public int MaxNodesPerTick { get; }
        public bool ContinuousExecution { get; }

        private readonly IWorldAtomSensorDefinition[] _sensors;
        private readonly GoapActionDefinition[] _actions;
        private readonly GoapGoalDefinition[] _goals;
        private readonly IGoapPlanner _planner;
        private readonly IGoapFailurePolicy _failurePolicy;

        public GoapAgentDefinition(
            NodeId id,
            IReadOnlyList<IWorldAtomSensorDefinition> sensors,
            IReadOnlyList<GoapActionDefinition> actions,
            IReadOnlyList<GoapGoalDefinition> goals,
            GoapPlanningMode planningMode = GoapPlanningMode.Synchronous,
            int maxExpandedNodes = 512,
            int maxNodesPerTick = 32,
            bool continuousExecution = false,
            IGoapPlanner? planner = null,
            IGoapFailurePolicy? failurePolicy = null)
        {
            Id = id;
            _sensors = CopyList(sensors);
            _actions = CopyList(actions);
            _goals = CopyList(goals);
            PlanningMode = planningMode;
            MaxExpandedNodes = maxExpandedNodes;
            MaxNodesPerTick = maxNodesPerTick <= 0 ? 16 : maxNodesPerTick;
            ContinuousExecution = continuousExecution;
            _planner = planner ?? AStarGoapPlanner.Instance;
            _failurePolicy = failurePolicy ?? new DefaultGoapFailurePolicy();

            if (_actions.Length > 64)
            {
                throw new ArgumentException("WorldState64 GOAP planner supports at most 64 actions per planner definition.", nameof(actions));
            }
        }

        public IActivityInstance Bind(IBindContext context)
        {
            // Build deterministic atom -> bit index schema (up to 64 atoms)
            var atomIndices = new Dictionary<WorldAtomKey, int>(32);
            int RegisterAtom(WorldAtomKey key)
            {
                if (!atomIndices.TryGetValue(key, out int idx))
                {
                    if (atomIndices.Count >= 64)
                    {
                        context.ReportDiagnostic(new BindDiagnostic(
                            context.CurrentPath,
                            DiagnosticSeverity.Error,
                            "ALIVE_GOAP_ATOM_LIMIT",
                            $"GOAP '{Id}' exceeds 64 unique WorldAtomKeys."));
                        return 0;
                    }

                    idx = atomIndices.Count;
                    atomIndices.Add(key, idx);
                }

                return idx;
            }

            var boundSensors = new BoundSensor[_sensors.Length];
            for (int i = 0; i < _sensors.Length; i++)
            {
                int bit = RegisterAtom(_sensors[i].Atom);
                boundSensors[i] = new BoundSensor(bit, _sensors[i].Bind(context));
            }

            var boundActions = new BoundAction[_actions.Length];
            for (int i = 0; i < _actions.Length; i++)
            {
                var def = _actions[i];
                WorldState64 pre = CompileMask(def.Preconditions, RegisterAtom);
                WorldState64 eff = CompileMask(def.Effects, RegisterAtom);
                var actInst = context.BindChild(def.Activity);
                var costInst = def.CostEvaluator.Bind(context);
                var procCond = def.ProceduralPrecondition?.Bind(context);
                boundActions[i] = new BoundAction(i, def.Name, pre, eff, actInst, costInst, procCond);
            }

            var boundGoals = new BoundGoal[_goals.Length];
            for (int i = 0; i < _goals.Length; i++)
            {
                var def = _goals[i];
                WorldState64 desired = CompileMask(def.DesiredState, RegisterAtom);
                var prioInst = def.PriorityEvaluator.Bind(context);
                boundGoals[i] = new BoundGoal(i, def.Name, desired, prioInst);
            }

            return new Instance(
                context.CurrentPath,
                context.AsyncInbox,
                boundSensors,
                boundActions,
                boundGoals,
                PlanningMode,
                MaxExpandedNodes,
                MaxNodesPerTick,
                ContinuousExecution,
                _planner,
                _failurePolicy);
        }

        private static WorldState64 CompileMask(
            IReadOnlyList<WorldAtomAssignment> assignments,
            Func<WorldAtomKey, int> registerAtom)
        {
            var state = default(WorldState64);
            for (int i = 0; i < assignments.Count; i++)
            {
                int bit = registerAtom(assignments[i].Atom);
                state = state.WithBit(bit, assignments[i].Value);
            }

            return state;
        }

        private static T[] CopyList<T>(IReadOnlyList<T> list)
        {
            if (list == null) throw new ArgumentNullException(nameof(list));
            var arr = new T[list.Count];
            for (int i = 0; i < list.Count; i++) arr[i] = list[i];
            return arr;
        }

        private readonly struct BoundSensor
        {
            public readonly int BitIndex;
            public readonly IWorldAtomSensorInstance Sensor;
            public BoundSensor(int bitIndex, IWorldAtomSensorInstance sensor) => (BitIndex, Sensor) = (bitIndex, sensor);
        }

        private readonly struct BoundAction
        {
            public readonly int Index;
            public readonly string Name;
            public readonly WorldState64 Preconditions;
            public readonly WorldState64 Effects;
            public readonly IActivityInstance Activity;
            public readonly IGoapFloatEvaluatorInstance CostEvaluator;
            public readonly IGoapActionConditionInstance? ProceduralPrecondition;

            public BoundAction(
                int index,
                string name,
                WorldState64 preconditions,
                WorldState64 effects,
                IActivityInstance activity,
                IGoapFloatEvaluatorInstance costEvaluator,
                IGoapActionConditionInstance? proceduralPrecondition)
            {
                Index = index;
                Name = name;
                Preconditions = preconditions;
                Effects = effects;
                Activity = activity;
                CostEvaluator = costEvaluator;
                ProceduralPrecondition = proceduralPrecondition;
            }
        }

        private readonly struct BoundGoal
        {
            public readonly int Index;
            public readonly string Name;
            public readonly WorldState64 DesiredState;
            public readonly IGoapFloatEvaluatorInstance PriorityEvaluator;

            public BoundGoal(int index, string name, WorldState64 desiredState, IGoapFloatEvaluatorInstance priorityEvaluator)
                => (Index, Name, DesiredState, PriorityEvaluator) = (index, name, desiredState, priorityEvaluator);
        }

        private sealed class Instance : ActivityInstanceBase, IActivityHierarchy, ISnapshotable, IDiagnosticInspectable
        {
            private readonly IAsyncInbox _inbox;
            private readonly BoundSensor[] _sensors;
            private readonly BoundAction[] _actions;
            private readonly BoundGoal[] _goals;
            private readonly GoapPlanningMode _mode;
            private readonly int _maxExpanded;
            private readonly int _maxNodesPerTick;
            private readonly bool _continuous;
            private readonly IGoapPlanner _planner;
            private readonly IGoapFailurePolicy _failurePolicy;
            private readonly double[] _actionExcludedUntil;

            private int[]? _activePlan;
            private int _activeGoalIndex = -1;
            private int _stepIndex = -1;
            private OutcomeTag _pendingStopReason;

            // Time-sliced / async planning state
            private int[]? _goalOrder;
            private int _goalTryCursor;
            private IGoapSearchSession? _timeSlicedSession;
            private WorldState64 _planningStartState;
            private CompiledGoapAction[]? _planningActions;
            private ulong _planningExcludedMask;

            private long _asyncGeneration;
            private bool _asyncInFlight;
            private bool _hasAsyncResult;
            private GoapPlanResult _asyncResult;

            public int ChildCount => _actions.Length;
            public IActivityInstance GetChild(int index) => _actions[index].Activity;
            public int SchemaVersion => 1;

            public Instance(
                NodePath path,
                IAsyncInbox inbox,
                BoundSensor[] sensors,
                BoundAction[] actions,
                BoundGoal[] goals,
                GoapPlanningMode mode,
                int maxExpanded,
                int maxNodesPerTick,
                bool continuous,
                IGoapPlanner planner,
                IGoapFailurePolicy failurePolicy)
                : base(path)
            {
                _inbox = inbox;
                _sensors = sensors;
                _actions = actions;
                _goals = goals;
                _mode = mode;
                _maxExpanded = maxExpanded;
                _maxNodesPerTick = maxNodesPerTick;
                _continuous = continuous;
                _planner = planner;
                _failurePolicy = failurePolicy;
                _actionExcludedUntil = new double[actions.Length];
            }

            protected override ActivityStatus OnEnter(in TickContext tick)
            {
                _pendingStopReason = default;
                ClearActivePlanState();
                return StartOrAdvancePlanning(in tick);
            }

            protected override ActivityStatus OnTick(in TickContext tick)
            {
                if (Phase == ActivityPhase.Stopping)
                {
                    if (_activePlan != null && _stepIndex >= 0 && _stepIndex < _activePlan.Length)
                    {
                        var act = _actions[_activePlan[_stepIndex]].Activity;
                        if (IsActive(act))
                        {
                            var st = act.Tick(in tick);
                            if (st.IsActive) return ActivityStatus.Stopping;
                        }
                    }

                    ClearActivePlanState();
                    return ActivityStatus.Stopped(_pendingStopReason);
                }

                // 1. If waiting on background async planning:
                if (_asyncInFlight)
                {
                    if (!_hasAsyncResult)
                    {
                        tick.RequestWake(WakeHint.UntilSignal);
                        return ActivityStatus.Running;
                    }

                    _asyncInFlight = false;
                    _hasAsyncResult = false;
                    return HandlePlanResult(_asyncResult, in tick);
                }

                // 2. If continuing a time-sliced search session:
                if (_timeSlicedSession != null)
                {
                    return AdvanceTimeSlicedPlanning(in tick);
                }

                // 3. If executing an active plan step:
                if (_activePlan != null && _stepIndex >= 0 && _stepIndex < _activePlan.Length)
                {
                    var action = _actions[_activePlan[_stepIndex]];
                    var status = action.Activity.Tick(in tick);
                    return HandleStepStatus(action, status, in tick);
                }

                // 4. Otherwise start a new plan
                return StartOrAdvancePlanning(in tick);
            }

            protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
            {
                _pendingStopReason = reason;
                _asyncGeneration++;
                _asyncInFlight = false;
                _timeSlicedSession = null;

                if (_activePlan != null && _stepIndex >= 0 && _stepIndex < _activePlan.Length)
                {
                    var act = _actions[_activePlan[_stepIndex]].Activity;
                    if (IsActive(act))
                    {
                        var st = act.RequestStop(in tick, reason);
                        if (st.IsActive)
                        {
                            return ActivityStatus.Stopping;
                        }
                    }
                }

                ClearActivePlanState();
                return ActivityStatus.Stopped(reason);
            }

            protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
            {
                _asyncGeneration++;
                _asyncInFlight = false;
                _timeSlicedSession = null;

                if (_activePlan != null && _stepIndex >= 0 && _stepIndex < _activePlan.Length)
                {
                    var act = _actions[_activePlan[_stepIndex]].Activity;
                    if (IsActive(act))
                    {
                        act.ForceAbort(in tick, reason);
                    }
                }

                ClearActivePlanState();
            }

            protected override void OnDispose()
            {
                _asyncGeneration++;
                for (int i = 0; i < _sensors.Length; i++) _sensors[i].Sensor.Dispose();
                for (int i = 0; i < _actions.Length; i++)
                {
                    _actions[i].Activity.Dispose();
                    _actions[i].CostEvaluator.Dispose();
                    _actions[i].ProceduralPrecondition?.Dispose();
                }

                for (int i = 0; i < _goals.Length; i++) _goals[i].PriorityEvaluator.Dispose();
            }

            public void CaptureSnapshot(ISnapshotWriter writer)
            {
                writer.WriteString(_activeGoalIndex >= 0 ? _goals[_activeGoalIndex].Name : string.Empty);
                writer.WriteInt(_stepIndex);
            }

            public void RestoreSnapshot(ISnapshotReader reader, int capturedSchemaVersion)
            {
                _ = reader.ReadString();
                _ = reader.ReadInt();
                // GOAP gracefully replans from restored KnowledgeScope facts on next tick.
                ClearActivePlanState();
            }

            public void WriteDiagnostics(IDiagnosticWriter writer)
            {
                writer.WriteField("Mode", _mode.ToString());
                writer.WriteField("Goal", _activeGoalIndex >= 0 ? _goals[_activeGoalIndex].Name : "<none>");
                writer.WriteField("StepIndex", _stepIndex.ToString());
                writer.WriteField("PlanLength", _activePlan != null ? _activePlan.Length.ToString() : "0");
                if (_activePlan != null && _stepIndex >= 0 && _stepIndex < _activePlan.Length)
                {
                    writer.WriteField("ActiveAction", _actions[_activePlan[_stepIndex]].Name);
                }
            }

            private ActivityStatus StartOrAdvancePlanning(in TickContext tick)
            {
                if (_goals.Length == 0)
                {
                    return ActivityStatus.Failed(NoPlanFoundTag);
                }

                _planningStartState = SenseWorldState(in tick);
                _planningActions = BuildCompiledActions(in tick);
                _planningExcludedMask = BuildExcludedMask(in tick);
                _goalOrder = SortGoalsByPriority(in tick);
                _goalTryCursor = 0;

                if (_mode == GoapPlanningMode.BackgroundAsync)
                {
                    LaunchBackgroundPlanning(in tick);
                    tick.RequestWake(WakeHint.UntilSignal);
                    return ActivityStatus.Running;
                }

                if (_mode == GoapPlanningMode.TimeSliced)
                {
                    return AdvanceTimeSlicedPlanning(in tick);
                }

                // Synchronous mode: try goals from highest priority to lowest
                for (int i = 0; i < _goalOrder.Length; i++)
                {
                    int gIdx = _goalOrder[i];
                    var session = _planner.CreateSession(
                        _planningStartState,
                        gIdx,
                        _goals[gIdx].DesiredState,
                        _planningActions,
                        _planningExcludedMask,
                        _maxExpanded);
                    session.Step(int.MaxValue);

                    if (session.Result.Succeeded)
                    {
                        return HandlePlanResult(session.Result, in tick);
                    }
                }

                RecordTrace(in tick, "goap.no_plan", "<none>", $"expanded<={_maxExpanded}");
                return ActivityStatus.Failed(NoPlanFoundTag);
            }

            private ActivityStatus AdvanceTimeSlicedPlanning(in TickContext tick)
            {
                int remainingBudget = _maxNodesPerTick;

                while (remainingBudget > 0)
                {
                    if (_timeSlicedSession == null)
                    {
                        if (_goalOrder == null || _goalTryCursor >= _goalOrder.Length)
                        {
                            RecordTrace(in tick, "goap.no_plan", "<none>", "time_sliced_exhausted");
                            return ActivityStatus.Failed(NoPlanFoundTag);
                        }

                        int gIdx = _goalOrder[_goalTryCursor++];
                        _timeSlicedSession = _planner.CreateSession(
                            _planningStartState,
                            gIdx,
                            _goals[gIdx].DesiredState,
                            _planningActions!,
                            _planningExcludedMask,
                            _maxExpanded);
                    }

                    _timeSlicedSession.Step(remainingBudget);
                    if (!_timeSlicedSession.IsFinished)
                    {
                        return ActivityStatus.Running;
                    }

                    var res = _timeSlicedSession.Result;
                    _timeSlicedSession = null;
                    if (res.Succeeded)
                    {
                        return HandlePlanResult(res, in tick);
                    }

                    remainingBudget = Math.Max(0, remainingBudget - Math.Max(1, res.ExpandedNodes));
                }

                return ActivityStatus.Running;
            }

            private void LaunchBackgroundPlanning(in TickContext tick)
            {
                long gen = ++_asyncGeneration;
                _asyncInFlight = true;
                _hasAsyncResult = false;

                var ct = ExecutionToken;
                var startState = _planningStartState;
                var compiledActions = _planningActions!;
                var excludedMask = _planningExcludedMask;
                var goalOrder = _goalOrder!;
                var goalMasks = new WorldState64[_goals.Length];
                for (int i = 0; i < _goals.Length; i++) goalMasks[i] = _goals[i].DesiredState;

                Task.Run(() =>
                {
                    GoapPlanResult finalResult = GoapPlanResult.Failed(-1, 0);
                    for (int i = 0; i < goalOrder.Length; i++)
                    {
                        if (ct.IsCancellationRequested)
                        {
                            return;
                        }

                        int gIdx = goalOrder[i];
                        var session = _planner.CreateSession(
                            startState,
                            gIdx,
                            goalMasks[gIdx],
                            compiledActions,
                            excludedMask,
                            _maxExpanded);
                        session.Step(int.MaxValue);

                        if (session.Result.Succeeded)
                        {
                            finalResult = session.Result;
                            break;
                        }
                    }

                    if (ct.IsCancellationRequested)
                    {
                        return;
                    }

                    _inbox.Post(static payload =>
                    {
                        if (payload.self._asyncGeneration == payload.gen)
                        {
                            payload.self._asyncResult = payload.result;
                            payload.self._hasAsyncResult = true;
                        }
                    }, (self: this, gen, result: finalResult));
                }, ct);
            }

            private ActivityStatus HandlePlanResult(GoapPlanResult result, in TickContext tick)
            {
                if (!result.Succeeded)
                {
                    RecordTrace(in tick, "goap.no_plan", "<none>", $"expanded={result.ExpandedNodes}");
                    return ActivityStatus.Failed(NoPlanFoundTag);
                }

                _activeGoalIndex = result.GoalIndex;
                _activePlan = result.ActionIndices;
                _stepIndex = 0;

                RecordTrace(in tick, "goap.plan_ready", _goals[_activeGoalIndex].Name,
                    $"steps={_activePlan.Length} cost={result.TotalCost:F2} expanded={result.ExpandedNodes}");

                if (_activePlan.Length == 0)
                {
                    ClearActivePlanState();
                    return _continuous ? ActivityStatus.Running : ActivityStatus.Succeeded();
                }

                return StartCurrentStep(in tick);
            }

            private ActivityStatus StartCurrentStep(in TickContext tick)
            {
                while (_activePlan != null && _stepIndex < _activePlan.Length)
                {
                    var action = _actions[_activePlan[_stepIndex]];
                    var status = action.Activity.Enter(in tick);
                    if (status.IsActive)
                    {
                        return ActivityStatus.Running;
                    }

                    var handled = HandleStepStatus(action, status, in tick);
                    if (handled.IsCompleted || _activePlan == null || _asyncInFlight || _timeSlicedSession != null)
                    {
                        return handled;
                    }
                }

                ClearActivePlanState();
                return _continuous ? ActivityStatus.Running : ActivityStatus.Succeeded();
            }

            private ActivityStatus HandleStepStatus(in BoundAction action, ActivityStatus status, in TickContext tick)
            {
                if (status.IsActive)
                {
                    return ActivityStatus.Running;
                }

                if (status.Outcome.IsSucceeded)
                {
                    _stepIndex++;
                    if (_activePlan != null && _stepIndex < _activePlan.Length)
                    {
                        return StartCurrentStep(in tick);
                    }

                    RecordTrace(in tick, "goap.plan_completed",
                        _activeGoalIndex >= 0 ? _goals[_activeGoalIndex].Name : "<none>", "succeeded");
                    ClearActivePlanState();
                    return _continuous ? ActivityStatus.Running : ActivityStatus.Succeeded();
                }

                if (status.Outcome.IsFailed)
                {
                    double backoff = _failurePolicy.GetExclusionDurationSeconds(action.Name, status.Outcome.Tag);
                    if (backoff > 0.0)
                    {
                        _actionExcludedUntil[action.Index] = tick.Time.ElapsedSeconds + backoff;
                    }

                    RecordTrace(in tick, "goap.replan",
                        _activeGoalIndex >= 0 ? _goals[_activeGoalIndex].Name : "<none>",
                        $"action={action.Name} tag={status.Outcome.Tag} backoff={backoff:F1}s");

                    ClearActivePlanState();
                    return StartOrAdvancePlanning(in tick);
                }

                ClearActivePlanState();
                return status;
            }

            private WorldState64 SenseWorldState(in TickContext tick)
            {
                var state = default(WorldState64);
                for (int i = 0; i < _sensors.Length; i++)
                {
                    bool v = _sensors[i].Sensor.ReadValue(in tick);
                    state = state.WithBit(_sensors[i].BitIndex, v);
                }

                // Ensure atoms mentioned only in actions/goals default to false in initial world state
                ulong allMask = state.Mask;
                for (int i = 0; i < _actions.Length; i++)
                {
                    allMask |= _actions[i].Preconditions.Mask | _actions[i].Effects.Mask;
                }

                for (int i = 0; i < _goals.Length; i++)
                {
                    allMask |= _goals[i].DesiredState.Mask;
                }

                return new WorldState64(state.Values, allMask);
            }

            private CompiledGoapAction[] BuildCompiledActions(in TickContext tick)
            {
                var compiled = new CompiledGoapAction[_actions.Length];
                for (int i = 0; i < _actions.Length; i++)
                {
                    ref readonly var a = ref _actions[i];
                    float cost = a.CostEvaluator.Evaluate(in tick);
                    compiled[i] = new CompiledGoapAction(a.Index, a.Name, a.Preconditions, a.Effects, cost);
                }

                return compiled;
            }

            private ulong BuildExcludedMask(in TickContext tick)
            {
                double nowSeconds = tick.Time.ElapsedSeconds;
                ulong mask = 0UL;
                for (int i = 0; i < _actions.Length; i++)
                {
                    if (nowSeconds < _actionExcludedUntil[i])
                    {
                        mask |= 1UL << i;
                        continue;
                    }

                    var procedural = _actions[i].ProceduralPrecondition;
                    if (procedural != null && !procedural.CanExecute(in tick))
                    {
                        mask |= 1UL << i;
                    }
                }

                return mask;
            }

            private int[] SortGoalsByPriority(in TickContext tick)
            {
                var indices = new int[_goals.Length];
                var priorities = new float[_goals.Length];
                for (int i = 0; i < _goals.Length; i++)
                {
                    indices[i] = i;
                    priorities[i] = _goals[i].PriorityEvaluator.Evaluate(in tick);
                }

                // Simple insertion sort descending by priority (small goal count, zero extra allocs)
                for (int i = 1; i < indices.Length; i++)
                {
                    int keyIdx = indices[i];
                    float keyPrio = priorities[i];
                    int j = i - 1;
                    while (j >= 0 && priorities[j] < keyPrio)
                    {
                        indices[j + 1] = indices[j];
                        priorities[j + 1] = priorities[j];
                        j--;
                    }

                    indices[j + 1] = keyIdx;
                    priorities[j + 1] = keyPrio;
                }

                return indices;
            }

            private void ClearActivePlanState()
            {
                _activePlan = null;
                _activeGoalIndex = -1;
                _stepIndex = -1;
                _timeSlicedSession = null;
            }

            private void RecordTrace(in TickContext tick, string eventKind, string goalName, string detail)
            {
                if (tick.Trace is { IsEnabled: true } trace)
                {
                    trace.Record(new TraceRecord(
                        tick.AgentId,
                        tick.Time.TickIndex,
                        tick.Time.ElapsedSeconds,
                        Path,
                        new GoapTracePayload(eventKind, goalName, detail)));
                }
            }

            private static bool IsActive(IActivityInstance act)
                => act.Phase == ActivityPhase.Running || act.Phase == ActivityPhase.Stopping;
        }
    }

    public sealed class GoapActionBuilder
    {
        private readonly string _name;
        private readonly IActivityDefinition _activity;
        private readonly List<WorldAtomAssignment> _pre = new List<WorldAtomAssignment>();
        private readonly List<WorldAtomAssignment> _eff = new List<WorldAtomAssignment>();
        private readonly List<IGoapActionConditionDefinition> _proceduralConditions = new List<IGoapActionConditionDefinition>();
        private IGoapFloatEvaluatorDefinition _cost = new ConstantGoapFloatEvaluator(1f);

        internal GoapActionBuilder(string name, IActivityDefinition activity)
            => (_name, _activity) = (name, activity);

        public GoapActionBuilder Require(WorldAtomKey atom, bool value = true)
        {
            _pre.Add(new WorldAtomAssignment(atom, value));
            return this;
        }

        public GoapActionBuilder Effect(WorldAtomKey atom, bool value = true)
        {
            _eff.Add(new WorldAtomAssignment(atom, value));
            return this;
        }

        public GoapActionBuilder Cost(float cost)
        {
            _cost = new ConstantGoapFloatEvaluator(cost);
            return this;
        }

        public GoapActionBuilder CostFromFact(FactKey<float> factKey, float fallback = 1f)
        {
            _cost = new FactGoapFloatEvaluator(factKey, fallback);
            return this;
        }

        /// <summary>
        /// Adds a live procedural precondition checked right before planning. If false, A* excludes this action.
        /// Calling When/WhenFact multiple times composes all conditions via logical AND.
        /// </summary>
        public GoapActionBuilder When(IGoapActionConditionDefinition condition)
        {
            _proceduralConditions.Add(condition ?? throw new ArgumentNullException(nameof(condition)));
            return this;
        }

        public GoapActionBuilder WhenFact<T>(
            FactKey<T> factKey,
            Func<T, bool> predicate,
            ScopeLookup lookup = ScopeLookup.SelfOrAncestors,
            bool defaultWhenMissing = false)
        {
            _proceduralConditions.Add(new FactPredicateGoapCondition<T>(factKey, predicate, lookup, defaultWhenMissing));
            return this;
        }

        public GoapActionDefinition Build()
        {
            IGoapActionConditionDefinition? proc = _proceduralConditions.Count switch
            {
                0 => null,
                1 => _proceduralConditions[0],
                _ => new CompositeAllGoapActionCondition(_proceduralConditions)
            };

            return new GoapActionDefinition(_name, _activity, _pre.ToArray(), _eff.ToArray(), _cost, proc);
        }
    }

    public sealed class GoapGoalBuilder
    {
        private readonly string _name;
        private readonly List<WorldAtomAssignment> _desired = new List<WorldAtomAssignment>();
        private IGoapFloatEvaluatorDefinition _priority = new ConstantGoapFloatEvaluator(1f);

        internal GoapGoalBuilder(string name) => _name = name;

        public GoapGoalBuilder Desire(WorldAtomKey atom, bool value = true)
        {
            _desired.Add(new WorldAtomAssignment(atom, value));
            return this;
        }

        public GoapGoalBuilder Priority(float priority)
        {
            _priority = new ConstantGoapFloatEvaluator(priority);
            return this;
        }

        public GoapGoalBuilder PriorityFromFact(FactKey<float> factKey, float fallback = 0f)
        {
            _priority = new FactGoapFloatEvaluator(factKey, fallback);
            return this;
        }

        public GoapGoalDefinition Build()
            => new GoapGoalDefinition(_name, _desired.ToArray(), _priority);
    }

    public sealed class GoapBuilder
    {
        private readonly NodeId _id;
        private readonly List<IWorldAtomSensorDefinition> _sensors = new List<IWorldAtomSensorDefinition>();
        private readonly List<GoapActionDefinition> _actions = new List<GoapActionDefinition>();
        private readonly List<GoapGoalDefinition> _goals = new List<GoapGoalDefinition>();
        private GoapPlanningMode _mode = GoapPlanningMode.Synchronous;
        private int _maxExpanded = 512;
        private int _maxNodesPerTick = 32;
        private bool _continuous;
        private IGoapPlanner? _planner;
        private IGoapFailurePolicy? _failurePolicy;

        internal GoapBuilder(NodeId id) => _id = id;

        public GoapBuilder SenseBool(WorldAtomKey atom, FactKey<bool> factKey, ScopeLookup lookup = ScopeLookup.SelfOrAncestors)
        {
            _sensors.Add(new FactWorldAtomSensorDefinition<bool>(atom, factKey, static v => v, lookup, false));
            return this;
        }

        public GoapBuilder SenseFact<T>(
            WorldAtomKey atom,
            FactKey<T> factKey,
            Func<T, bool> predicate,
            ScopeLookup lookup = ScopeLookup.SelfOrAncestors,
            bool defaultWhenMissing = false)
        {
            _sensors.Add(new FactWorldAtomSensorDefinition<T>(atom, factKey, predicate, lookup, defaultWhenMissing));
            return this;
        }

        public GoapBuilder Sensor(IWorldAtomSensorDefinition sensor)
        {
            _sensors.Add(sensor ?? throw new ArgumentNullException(nameof(sensor)));
            return this;
        }

        public GoapBuilder Action(string name, IActivityDefinition activity, Action<GoapActionBuilder> configure)
        {
            var ab = new GoapActionBuilder(name, activity);
            configure(ab);
            _actions.Add(ab.Build());
            return this;
        }

        public GoapBuilder Goal(string name, Action<GoapGoalBuilder> configure)
        {
            var gb = new GoapGoalBuilder(name);
            configure(gb);
            _goals.Add(gb.Build());
            return this;
        }

        public GoapBuilder Mode(GoapPlanningMode mode, int maxNodesPerTick = 32, int maxExpandedNodes = 512)
        {
            _mode = mode;
            _maxNodesPerTick = maxNodesPerTick;
            _maxExpanded = maxExpandedNodes;
            return this;
        }

        public GoapBuilder Continuous(bool continuous = true)
        {
            _continuous = continuous;
            return this;
        }

        public GoapBuilder WithPlanner(IGoapPlanner planner)
        {
            _planner = planner ?? throw new ArgumentNullException(nameof(planner));
            return this;
        }

        public GoapBuilder WithFailurePolicy(IGoapFailurePolicy failurePolicy)
        {
            _failurePolicy = failurePolicy ?? throw new ArgumentNullException(nameof(failurePolicy));
            return this;
        }

        public GoapAgentDefinition Build()
            => new GoapAgentDefinition(
                _id,
                _sensors,
                _actions,
                _goals,
                _mode,
                _maxExpanded,
                _maxNodesPerTick,
                _continuous,
                _planner,
                _failurePolicy);
    }

    public static class GoapPlanner
    {
        public static GoapBuilder Create(NodeId id) => new GoapBuilder(id);
    }

    public sealed class GoapModule : IAliveModule
    {
        public string ModuleId => "com.alive.goap";

        public void Register(IAliveCatalogBuilder builder)
        {
            builder.RegisterType<GoapAgentDefinition>("alive.goap.agent", "GOAP Planner");
        }
    }
}
