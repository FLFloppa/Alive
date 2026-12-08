#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Alive.Core;

namespace Alive.Simulation
{
    /// <summary>
    /// Open, extensible category tag for simulation audit findings (dead branches, oscillation, constant failures).
    /// </summary>
    public readonly struct SimulationAlertKind : IEquatable<SimulationAlertKind>
    {
        public static readonly SimulationAlertKind DeadBranch = new SimulationAlertKind("sim.dead_branch");
        public static readonly SimulationAlertKind Oscillation = new SimulationAlertKind("sim.oscillation");
        public static readonly SimulationAlertKind ConstantFailure = new SimulationAlertKind("sim.constant_failure");
        public static readonly SimulationAlertKind StuckStopping = new SimulationAlertKind("sim.stuck_stopping");

        public string Value { get; }
        public bool IsValid => !string.IsNullOrEmpty(Value);

        public SimulationAlertKind(string value) => Value = value ?? string.Empty;

        public bool Equals(SimulationAlertKind other) => string.Equals(Value, other.Value, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is SimulationAlertKind other && Equals(other);
        public override int GetHashCode() => Value == null ? 0 : StringComparer.Ordinal.GetHashCode(Value);
        public override string ToString() => Value ?? string.Empty;

        public static bool operator ==(SimulationAlertKind left, SimulationAlertKind right) => left.Equals(right);
        public static bool operator !=(SimulationAlertKind left, SimulationAlertKind right) => !left.Equals(right);
    }

    public sealed class SimulationAlert
    {
        public SimulationAlertKind Kind { get; }
        public NodePath NodePath { get; }
        public string Headline { get; }
        public string Detail { get; }
        public string? SuggestedFix { get; }

        public SimulationAlert(
            SimulationAlertKind kind,
            NodePath nodePath,
            string headline,
            string detail,
            string? suggestedFix = null)
        {
            Kind = kind;
            NodePath = nodePath;
            Headline = headline ?? string.Empty;
            Detail = detail ?? string.Empty;
            SuggestedFix = suggestedFix;
        }

        public override string ToString() => $"[{Kind}] {NodePath}: {Headline}";
    }

    public sealed class NodeCoverageStats
    {
        public NodePath Path { get; }
        public string LocalId => Path.LocalId.Value;
        public int EnterCount { get; }
        public double ActiveSeconds { get; }
        public double ActiveRatio { get; }
        public int SucceededCount { get; }
        public int FailedCount { get; }
        public int StoppedCount { get; }
        public int AbortedCount { get; }
        public int ChildSwitchCount { get; }
        public double SwitchesPerMinute { get; }
        public double MaxContinuousStoppingSeconds { get; }
        public bool IsContainer { get; }

        public bool IsDeadBranch => EnterCount == 0 && ActiveSeconds <= 0.0;

        public NodeCoverageStats(
            NodePath path,
            int enterCount,
            double activeSeconds,
            double activeRatio,
            int succeededCount,
            int failedCount,
            int stoppedCount,
            int abortedCount,
            int childSwitchCount,
            double switchesPerMinute,
            double maxContinuousStoppingSeconds,
            bool isContainer)
        {
            Path = path;
            EnterCount = enterCount;
            ActiveSeconds = activeSeconds;
            ActiveRatio = activeRatio;
            SucceededCount = succeededCount;
            FailedCount = failedCount;
            StoppedCount = stoppedCount;
            AbortedCount = abortedCount;
            ChildSwitchCount = childSwitchCount;
            SwitchesPerMinute = switchesPerMinute;
            MaxContinuousStoppingSeconds = maxContinuousStoppingSeconds;
            IsContainer = isContainer;
        }
    }

    public sealed class SimulationReport
    {
        public int TrialCount { get; }
        public double TotalSimulatedSeconds { get; }
        public long TotalTicks { get; }
        public double WallClockMilliseconds { get; }
        public IReadOnlyList<NodeCoverageStats> NodeStats { get; }
        public IReadOnlyList<SimulationAlert> Alerts { get; }
        public int DeadBranchCount { get; }
        public int OscillationCount { get; }
        public double CoveragePercent { get; }

        private readonly Dictionary<string, NodeCoverageStats> _byFullPath;

        public SimulationReport(
            int trialCount,
            double totalSimulatedSeconds,
            long totalTicks,
            double wallClockMilliseconds,
            IReadOnlyList<NodeCoverageStats> nodeStats,
            IReadOnlyList<SimulationAlert> alerts)
        {
            TrialCount = trialCount;
            TotalSimulatedSeconds = totalSimulatedSeconds;
            TotalTicks = totalTicks;
            WallClockMilliseconds = wallClockMilliseconds;
            NodeStats = nodeStats;
            Alerts = alerts;

            _byFullPath = new Dictionary<string, NodeCoverageStats>(nodeStats.Count, StringComparer.Ordinal);
            int visited = 0;
            int dead = 0;
            for (int i = 0; i < nodeStats.Count; i++)
            {
                var s = nodeStats[i];
                _byFullPath[s.Path.FullPath] = s;
                if (s.IsDeadBranch) dead++;
                else visited++;
            }

            int osc = 0;
            for (int i = 0; i < alerts.Count; i++)
            {
                if (alerts[i].Kind == SimulationAlertKind.Oscillation) osc++;
            }

            DeadBranchCount = dead;
            OscillationCount = osc;
            CoveragePercent = nodeStats.Count > 0 ? (visited * 100.0) / nodeStats.Count : 100.0;
        }

        public bool TryGetStats(NodePath path, out NodeCoverageStats stats)
            => _byFullPath.TryGetValue(path.FullPath, out stats!);

        public NodeCoverageStats? FindByLocalId(string localId)
        {
            for (int i = 0; i < NodeStats.Count; i++)
            {
                if (string.Equals(NodeStats[i].LocalId, localId, StringComparison.Ordinal))
                {
                    return NodeStats[i];
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Open environment stimulus fuzzer interface for headless AI simulation trials.
    /// Any game or tool can supply custom world scenarios, combat curves, or perception fuzzers.
    /// </summary>
    public interface ISimulationFuzzer
    {
        void InitializeTrial(int trialIndex, KnowledgeScope scope, ISignalBus signals, IRandomSource random);
        void OnStep(int trialIndex, in SimulationTime time, KnowledgeScope scope, ISignalBus signals, IRandomSource random);
    }

    public sealed class CompositeSimulationFuzzer : ISimulationFuzzer
    {
        private readonly IReadOnlyList<ISimulationFuzzer> _fuzzers;

        public CompositeSimulationFuzzer(params ISimulationFuzzer[] fuzzers)
        {
            _fuzzers = fuzzers ?? Array.Empty<ISimulationFuzzer>();
        }

        public CompositeSimulationFuzzer(IReadOnlyList<ISimulationFuzzer> fuzzers)
        {
            _fuzzers = fuzzers ?? Array.Empty<ISimulationFuzzer>();
        }

        public void InitializeTrial(int trialIndex, KnowledgeScope scope, ISignalBus signals, IRandomSource random)
        {
            for (int i = 0; i < _fuzzers.Count; i++)
            {
                _fuzzers[i].InitializeTrial(trialIndex, scope, signals, random);
            }
        }

        public void OnStep(int trialIndex, in SimulationTime time, KnowledgeScope scope, ISignalBus signals, IRandomSource random)
        {
            for (int i = 0; i < _fuzzers.Count; i++)
            {
                _fuzzers[i].OnStep(trialIndex, in time, scope, signals, random);
            }
        }
    }

    /// <summary>
    /// Smooth bounded random-walk fuzzer for continuous float facts (e.g. health, threat, distance, fatigue).
    /// </summary>
    public sealed class RandomWalkFloatFactFuzzer : ISimulationFuzzer
    {
        private readonly FactKey<float> _key;
        private readonly float _min;
        private readonly float _max;
        private readonly float _maxStepDelta;
        private readonly double _changeIntervalSeconds;
        private float _current;
        private double _nextChangeTime;

        public RandomWalkFloatFactFuzzer(
            FactKey<float> key,
            float min = 0f,
            float max = 1f,
            float maxStepDelta = 0.15f,
            double changeIntervalSeconds = 0.25)
        {
            _key = key ?? throw new ArgumentNullException(nameof(key));
            _min = min;
            _max = max < min ? min : max;
            _maxStepDelta = MathF.Max(0f, maxStepDelta);
            _changeIntervalSeconds = Math.Max(0.0, changeIntervalSeconds);
        }

        public void InitializeTrial(int trialIndex, KnowledgeScope scope, ISignalBus signals, IRandomSource random)
        {
            _current = _min + random.NextFloat() * (_max - _min);
            _nextChangeTime = _changeIntervalSeconds;
            scope.Set(_key, _current);
        }

        public void OnStep(int trialIndex, in SimulationTime time, KnowledgeScope scope, ISignalBus signals, IRandomSource random)
        {
            if (time.ElapsedSeconds < _nextChangeTime) return;
            _nextChangeTime = time.ElapsedSeconds + _changeIntervalSeconds;
            float delta = (random.NextFloat() * 2f - 1f) * _maxStepDelta;
            _current = Clamp(_current + delta, _min, _max);
            scope.Set(_key, _current);
        }

        private static float Clamp(float v, float min, float max) => v < min ? min : (v > max ? max : v);
    }

    /// <summary>
    /// Deterministic triangle-wave sweep across [min, max], guaranteeing full boundary coverage
    /// for response curves and thresholds.
    /// </summary>
    public sealed class SweepFloatFactFuzzer : ISimulationFuzzer
    {
        private readonly FactKey<float> _key;
        private readonly float _min;
        private readonly float _max;
        private readonly double _periodSeconds;
        private double _phaseOffset;

        public SweepFloatFactFuzzer(
            FactKey<float> key,
            float min = 0f,
            float max = 1f,
            double periodSeconds = 12.0)
        {
            _key = key ?? throw new ArgumentNullException(nameof(key));
            _min = min;
            _max = max < min ? min : max;
            _periodSeconds = Math.Max(0.2, periodSeconds);
        }

        public void InitializeTrial(int trialIndex, KnowledgeScope scope, ISignalBus signals, IRandomSource random)
        {
            _phaseOffset = random.NextFloat() * _periodSeconds;
            scope.Set(_key, Sample(0.0));
        }

        public void OnStep(int trialIndex, in SimulationTime time, KnowledgeScope scope, ISignalBus signals, IRandomSource random)
        {
            scope.Set(_key, Sample(time.ElapsedSeconds));
        }

        private float Sample(double elapsedSeconds)
        {
            double p = ((elapsedSeconds + _phaseOffset) % _periodSeconds) / _periodSeconds;
            double tri = p < 0.5 ? p * 2.0 : (1.0 - p) * 2.0;
            return _min + (float)tri * (_max - _min);
        }
    }

    /// <summary>
    /// Stochastic boolean toggle fuzzer (e.g. HasTarget, InCover, LowAmmo, DoorLocked).
    /// </summary>
    public sealed class RandomToggleBoolFactFuzzer : ISimulationFuzzer
    {
        private readonly FactKey<bool> _key;
        private readonly float _trueProbability;
        private readonly double _checkIntervalSeconds;
        private double _nextCheckTime;

        public RandomToggleBoolFactFuzzer(
            FactKey<bool> key,
            float trueProbability = 0.5f,
            double checkIntervalSeconds = 2.0)
        {
            _key = key ?? throw new ArgumentNullException(nameof(key));
            _trueProbability = trueProbability < 0f ? 0f : (trueProbability > 1f ? 1f : trueProbability);
            _checkIntervalSeconds = Math.Max(0.05, checkIntervalSeconds);
        }

        public void InitializeTrial(int trialIndex, KnowledgeScope scope, ISignalBus signals, IRandomSource random)
        {
            _nextCheckTime = _checkIntervalSeconds * (0.25 + random.NextFloat() * 0.75);
            scope.Set(_key, random.NextFloat() < _trueProbability);
        }

        public void OnStep(int trialIndex, in SimulationTime time, KnowledgeScope scope, ISignalBus signals, IRandomSource random)
        {
            if (time.ElapsedSeconds < _nextCheckTime) return;
            _nextCheckTime = time.ElapsedSeconds + _checkIntervalSeconds * (0.5 + random.NextFloat());
            scope.Set(_key, random.NextFloat() < _trueProbability);
        }
    }

    /// <summary>
    /// Periodic signal emitter fuzzer for testing signal-driven FSM transitions and reactive interrupts.
    /// </summary>
    public sealed class PeriodicSignalFuzzer<T> : ISimulationFuzzer
    {
        private readonly SignalKey<T> _key;
        private readonly Func<IRandomSource, T> _payloadFactory;
        private readonly double _intervalSeconds;
        private double _nextEmitTime;

        public PeriodicSignalFuzzer(SignalKey<T> key, Func<IRandomSource, T> payloadFactory, double intervalSeconds = 3.0)
        {
            _key = key ?? throw new ArgumentNullException(nameof(key));
            _payloadFactory = payloadFactory ?? throw new ArgumentNullException(nameof(payloadFactory));
            _intervalSeconds = Math.Max(0.05, intervalSeconds);
        }

        public void InitializeTrial(int trialIndex, KnowledgeScope scope, ISignalBus signals, IRandomSource random)
        {
            _nextEmitTime = _intervalSeconds * (0.25 + random.NextFloat() * 0.75);
        }

        public void OnStep(int trialIndex, in SimulationTime time, KnowledgeScope scope, ISignalBus signals, IRandomSource random)
        {
            if (time.ElapsedSeconds < _nextEmitTime) return;
            _nextEmitTime = time.ElapsedSeconds + _intervalSeconds * (0.6 + random.NextFloat() * 0.8);
            signals.Publish(_key, _payloadFactory(random));
        }
    }

    public sealed class SimulationConfig
    {
        public int TrialCount { get; set; } = 10;
        public double TrialDurationSeconds { get; set; } = 60.0;
        public float StepDeltaSeconds { get; set; } = 0.1f;
        public ulong BaseSeed { get; set; } = 0xA11F5100UL;
        public double OscillationThresholdSwitchesPerMinute { get; set; } = 20.0;
        public double StuckStoppingThresholdSeconds { get; set; } = 5.0;
        public int ConstantFailureMinEnters { get; set; } = 5;
    }

    /// <summary>
    /// Pure C# headless fast-forward simulator for Alive Activity Definitions.
    /// Runs hundreds of simulated minutes in milliseconds on SimulationClock + DeterministicRandom,
    /// collecting per-node coverage heatmaps and automatically detecting dead branches,
    /// sibling oscillation (thrashing), constant failures, and stuck stopping windows.
    /// </summary>
    public static class HeadlessSimulationRunner
    {
        public static SimulationReport Run(
            IActivityDefinition rootDefinition,
            SimulationConfig? config = null,
            ISimulationFuzzer? fuzzer = null,
            Action<AgentBuildOptions, int>? configureAgent = null)
        {
            if (rootDefinition == null)
            {
                throw new ArgumentNullException(nameof(rootDefinition));
            }

            var cfg = config ?? new SimulationConfig();
            int trialCount = Math.Max(1, cfg.TrialCount);
            double duration = Math.Max(0.1, cfg.TrialDurationSeconds);
            float dt = MathF.Max(0.005f, cfg.StepDeltaSeconds);
            int stepsPerTrial = Math.Max(1, (int)Math.Ceiling(duration / dt));

            var sw = Stopwatch.StartNew();

            var aggByPath = new Dictionary<string, NodeAccumulator>(StringComparer.Ordinal);
            var orderedAccs = new List<NodeAccumulator>(32);
            long totalTicks = 0;
            double totalSimSeconds = 0.0;

            for (int trial = 0; trial < trialCount; trial++)
            {
                ulong seed = cfg.BaseSeed ^ ((ulong)(trial + 1) * 0x9E3779B97F4A7C15UL);
                var rng = new DeterministicRandom(seed);
                var scope = new KnowledgeScope($"sim_trial_{trial}");
                var signals = new SignalBus();

                var buildOptions = new AgentBuildOptions(rootDefinition)
                    .WithAgentId(new AgentId($"sim_agent_{trial}"))
                    .WithKnowledgeScope(scope)
                    .WithSignalBus(signals)
                    .WithRandomSource(rng);

                configureAgent?.Invoke(buildOptions, trial);

                using var runtime = AgentRuntime.Create(buildOptions);
                var slots = new List<TrackedNodeSlot>(32);
                CollectSlots(runtime.RootInstance, slots, aggByPath, orderedAccs);

                fuzzer?.InitializeTrial(trial, scope, signals, rng);

                double elapsed = 0.0;
                for (int step = 0; step < stepsPerTrial; step++)
                {
                    var simTime = new SimulationTime(elapsed, dt, step);
                    fuzzer?.OnStep(trial, in simTime, scope, signals, rng);

                    runtime.Step(in simTime);
                    totalTicks++;

                    SampleHierarchy(slots, dt);
                    elapsed += dt;
                }

                totalSimSeconds += stepsPerTrial * (double)dt;
            }

            sw.Stop();

            var nodeStats = new List<NodeCoverageStats>(orderedAccs.Count);
            var alerts = new List<SimulationAlert>(8);
            double totalMinutes = Math.Max(0.001, totalSimSeconds / 60.0);

            for (int i = 0; i < orderedAccs.Count; i++)
            {
                var acc = orderedAccs[i];
                double ratio = totalSimSeconds > 0.0 ? Math.Min(1.0, acc.ActiveSeconds / totalSimSeconds) : 0.0;
                double swPerMin = acc.ChildSwitchCount / totalMinutes;

                var stat = new NodeCoverageStats(
                    acc.Path,
                    acc.EnterCount,
                    acc.ActiveSeconds,
                    ratio,
                    acc.SucceededCount,
                    acc.FailedCount,
                    acc.StoppedCount,
                    acc.AbortedCount,
                    acc.ChildSwitchCount,
                    swPerMin,
                    acc.MaxContinuousStoppingSeconds,
                    acc.IsContainer);
                nodeStats.Add(stat);

                if (stat.IsDeadBranch)
                {
                    alerts.Add(new SimulationAlert(
                        SimulationAlertKind.DeadBranch,
                        stat.Path,
                        $"Dead branch '{stat.LocalId}' (0% coverage across {trialCount} trials)",
                        $"Node '{stat.Path}' was never entered during {totalSimSeconds.ToString("0.0", CultureInfo.InvariantCulture)}s of simulated execution.",
                        "Verify its parent condition, Utility response curve, or FSM incoming transitions."));
                }

                if (stat.IsContainer && swPerMin >= cfg.OscillationThresholdSwitchesPerMinute)
                {
                    alerts.Add(new SimulationAlert(
                        SimulationAlertKind.Oscillation,
                        stat.Path,
                        $"Oscillation on '{stat.LocalId}': {swPerMin.ToString("0.0", CultureInfo.InvariantCulture)} switches/min",
                        $"Container '{stat.Path}' switched active children {stat.ChildSwitchCount} times in {totalMinutes.ToString("0.00", CultureInfo.InvariantCulture)} simulated min (threshold: {cfg.OscillationThresholdSwitchesPerMinute:0.#}/min).",
                        "Add InertiaBonus (e.g. 0.15) or MinCommitSeconds (e.g. 1.0s), or widen FSM transition hysteresis."));
                }

                if (stat.EnterCount >= cfg.ConstantFailureMinEnters &&
                    stat.FailedCount == stat.EnterCount &&
                    stat.SucceededCount == 0)
                {
                    alerts.Add(new SimulationAlert(
                        SimulationAlertKind.ConstantFailure,
                        stat.Path,
                        $"Constant failure on '{stat.LocalId}' ({stat.FailedCount}/{stat.EnterCount} failed)",
                        $"Node '{stat.Path}' failed every single time it was entered.",
                        "Inspect preconditions, missing facts, or failing child actions."));
                }

                if (stat.MaxContinuousStoppingSeconds >= cfg.StuckStoppingThresholdSeconds)
                {
                    alerts.Add(new SimulationAlert(
                        SimulationAlertKind.StuckStopping,
                        stat.Path,
                        $"Long Stopping phase on '{stat.LocalId}' ({stat.MaxContinuousStoppingSeconds.ToString("0.1", CultureInfo.InvariantCulture)}s)",
                        $"Node '{stat.Path}' stayed in Stopping phase for {stat.MaxContinuousStoppingSeconds.ToString("0.1", CultureInfo.InvariantCulture)}s continuously.",
                        "Ensure OnRequestStop transitions cleanly to ActivityStatus.Stopped()."));
                }
            }

            return new SimulationReport(
                trialCount,
                totalSimSeconds,
                totalTicks,
                sw.Elapsed.TotalMilliseconds,
                nodeStats,
                alerts);
        }

        private static void CollectSlots(
            IActivityInstance instance,
            List<TrackedNodeSlot> slots,
            Dictionary<string, NodeAccumulator> aggByPath,
            List<NodeAccumulator> orderedAccs)
        {
            string key = instance.Path.FullPath;
            bool isContainer = instance is IActivityHierarchy h && h.ChildCount >= 2;

            if (!aggByPath.TryGetValue(key, out var acc))
            {
                acc = new NodeAccumulator(instance.Path, isContainer);
                aggByPath[key] = acc;
                orderedAccs.Add(acc);
            }

            slots.Add(new TrackedNodeSlot(instance, acc));

            if (instance is IActivityHierarchy hierarchy)
            {
                int count = hierarchy.ChildCount;
                for (int i = 0; i < count; i++)
                {
                    CollectSlots(hierarchy.GetChild(i), slots, aggByPath, orderedAccs);
                }
            }
        }

        private static void SampleHierarchy(List<TrackedNodeSlot> slots, float dt)
        {
            for (int i = 0; i < slots.Count; i++)
            {
                var slot = slots[i];
                var phase = slot.Instance.Phase;
                bool active = phase == ActivityPhase.Running || phase == ActivityPhase.Stopping;

                if (active)
                {
                    if (!slot.WasActive)
                    {
                        slot.Accumulator.EnterCount++;
                    }

                    slot.Accumulator.ActiveSeconds += dt;
                    if (phase == ActivityPhase.Stopping)
                    {
                        slot.ContinuousStoppingSeconds += dt;
                        if (slot.ContinuousStoppingSeconds > slot.Accumulator.MaxContinuousStoppingSeconds)
                        {
                            slot.Accumulator.MaxContinuousStoppingSeconds = slot.ContinuousStoppingSeconds;
                        }
                    }
                    else
                    {
                        slot.ContinuousStoppingSeconds = 0.0;
                    }
                }
                else
                {
                    slot.ContinuousStoppingSeconds = 0.0;
                    if (slot.WasActive && phase == ActivityPhase.Completed)
                    {
                        switch (slot.Instance.LastOutcome.Kind)
                        {
                            case CompletionKind.Succeeded: slot.Accumulator.SucceededCount++; break;
                            case CompletionKind.Failed: slot.Accumulator.FailedCount++; break;
                            case CompletionKind.Stopped: slot.Accumulator.StoppedCount++; break;
                            case CompletionKind.Aborted: slot.Accumulator.AbortedCount++; break;
                        }
                    }
                    else if (!slot.WasActive && phase == ActivityPhase.Completed && slot.LastPhase != ActivityPhase.Completed)
                    {
                        // Instant 1-tick enter-and-complete node (e.g. instant condition leaf or SetFact action)
                        slot.Accumulator.EnterCount++;
                        switch (slot.Instance.LastOutcome.Kind)
                        {
                            case CompletionKind.Succeeded: slot.Accumulator.SucceededCount++; break;
                            case CompletionKind.Failed: slot.Accumulator.FailedCount++; break;
                            case CompletionKind.Stopped: slot.Accumulator.StoppedCount++; break;
                            case CompletionKind.Aborted: slot.Accumulator.AbortedCount++; break;
                        }
                    }
                }

                // Track active-child switches for oscillation / thrashing detection
                if (slot.Hierarchy != null && slot.Hierarchy.ChildCount >= 2)
                {
                    int activeChild = -1;
                    int childCount = slot.Hierarchy.ChildCount;
                    for (int c = 0; c < childCount; c++)
                    {
                        var cp = slot.Hierarchy.GetChild(c).Phase;
                        if (cp == ActivityPhase.Running || cp == ActivityPhase.Stopping)
                        {
                            activeChild = c;
                            break;
                        }
                    }

                    if (activeChild >= 0)
                    {
                        if (slot.LastActiveChildIndex >= 0 && slot.LastActiveChildIndex != activeChild)
                        {
                            slot.Accumulator.ChildSwitchCount++;
                        }

                        slot.LastActiveChildIndex = activeChild;
                    }
                }

                slot.WasActive = active;
                slot.LastPhase = phase;
            }
        }

        private sealed class NodeAccumulator
        {
            public readonly NodePath Path;
            public readonly bool IsContainer;
            public int EnterCount;
            public double ActiveSeconds;
            public int SucceededCount;
            public int FailedCount;
            public int StoppedCount;
            public int AbortedCount;
            public int ChildSwitchCount;
            public double MaxContinuousStoppingSeconds;

            public NodeAccumulator(NodePath path, bool isContainer)
            {
                Path = path;
                IsContainer = isContainer;
            }
        }

        private sealed class TrackedNodeSlot
        {
            public readonly IActivityInstance Instance;
            public readonly IActivityHierarchy? Hierarchy;
            public readonly NodeAccumulator Accumulator;
            public bool WasActive;
            public ActivityPhase LastPhase;
            public int LastActiveChildIndex = -1;
            public double ContinuousStoppingSeconds;

            public TrackedNodeSlot(IActivityInstance instance, NodeAccumulator accumulator)
            {
                Instance = instance;
                Hierarchy = instance as IActivityHierarchy;
                Accumulator = accumulator;
                LastPhase = instance.Phase;
            }
        }
    }

    public sealed class SimulationModule : IAliveModule
    {
        public string ModuleId => "com.alive.simulation";

        public void Register(IAliveCatalogBuilder builder)
        {
            builder.RegisterType<RandomWalkFloatFactFuzzer>("alive.sim.fuzzer.random_walk", "Random Walk Float Fuzzer");
            builder.RegisterType<SweepFloatFactFuzzer>("alive.sim.fuzzer.sweep", "Sweep Float Fuzzer");
            builder.RegisterType<RandomToggleBoolFactFuzzer>("alive.sim.fuzzer.bool_toggle", "Random Bool Toggle Fuzzer");
        }
    }
}
