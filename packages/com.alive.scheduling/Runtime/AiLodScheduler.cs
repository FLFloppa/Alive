#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Alive.Core;

namespace Alive.Scheduling
{
    public static class SchedulingFacts
    {
        /// <summary>
        /// Open LOD tier tag written automatically by AiLodScheduler when AgentLodBudget.LodTag changes
        /// (e.g. "full", "reduced", "offscreen") so an agent's behavior tree can switch to lightweight macro-AI!
        /// </summary>
        public static readonly FactKey<string> CurrentLodTag = new FactKey<string>("scheduling.current_lod_tag");
    }

    /// <summary>
    /// Open LOD budget returned by an evaluator — no closed LodTier enum is imposed.
    /// </summary>
    public readonly struct AgentLodBudget : IEquatable<AgentLodBudget>
    {
        public static readonly AgentLodBudget FullRate = new AgentLodBudget(0.0, priority: 100, isPaused: false, lodTag: "full");
        public static readonly AgentLodBudget Paused = new AgentLodBudget(double.PositiveInfinity, priority: 0, isPaused: true, lodTag: "paused");

        /// <summary>Minimum elapsed simulation seconds between steps (0 = every frame).</summary>
        public double MinTickIntervalSeconds { get; }

        /// <summary>Higher priority agents are guaranteed to tick first when time-slicing budget is tight.</summary>
        public int Priority { get; }

        /// <summary>When true, agent is frozen unless explicitly unpaused.</summary>
        public bool IsPaused { get; }

        /// <summary>Optional open LOD tier identifier exposed to the agent via SchedulingFacts.CurrentLodTag.</summary>
        public string LodTag { get; }

        public AgentLodBudget(double minTickIntervalSeconds, int priority = 0, bool isPaused = false, string? lodTag = null)
        {
            MinTickIntervalSeconds = minTickIntervalSeconds < 0.0 ? 0.0 : minTickIntervalSeconds;
            Priority = priority;
            IsPaused = isPaused;
            LodTag = lodTag ?? string.Empty;
        }

        public bool Equals(AgentLodBudget other)
            => MinTickIntervalSeconds.Equals(other.MinTickIntervalSeconds) &&
               Priority == other.Priority &&
               IsPaused == other.IsPaused &&
               string.Equals(LodTag, other.LodTag, StringComparison.Ordinal);

        public override bool Equals(object? obj) => obj is AgentLodBudget other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(MinTickIntervalSeconds, Priority, IsPaused, LodTag);
    }

    public interface IAgentLodEvaluator
    {
        AgentLodBudget Evaluate(AgentRuntime agent);
    }

    public sealed class ConstantLodEvaluator : IAgentLodEvaluator
    {
        public static readonly ConstantLodEvaluator FullRate = new ConstantLodEvaluator(AgentLodBudget.FullRate);
        private readonly AgentLodBudget _budget;

        public ConstantLodEvaluator(AgentLodBudget budget) => _budget = budget;
        public AgentLodBudget Evaluate(AgentRuntime agent) => _budget;
    }

    public readonly struct SchedulerStats
    {
        public int RegisteredCount { get; }
        public int TickedCount { get; }
        public int SleepingCount { get; }
        public int DeferredByBudgetCount { get; }
        public double LastFrameElapsedMs { get; }

        public SchedulerStats(
            int registeredCount,
            int tickedCount,
            int sleepingCount,
            int deferredByBudgetCount,
            double lastFrameElapsedMs)
        {
            RegisteredCount = registeredCount;
            TickedCount = tickedCount;
            SleepingCount = sleepingCount;
            DeferredByBudgetCount = deferredByBudgetCount;
            LastFrameElapsedMs = lastFrameElapsedMs;
        }
    }

    public interface IScheduler
    {
        int RegisteredCount { get; }
        SchedulerStats LastStats { get; }
        void Register(AgentRuntime agent, IAgentLodEvaluator? lodEvaluator = null);
        bool Unregister(AgentRuntime agent);
        void Tick(double elapsedSeconds);
    }

    /// <summary>
    /// High-performance zero-GC AI LOD & Time-Sliced Scheduler.
    /// Features:
    /// - Respects AgentRuntime.NextWakeHint (Immediate, AtTime, UntilSignal) and HasPendingWake.
    /// - Delivers accurate accumulated DeltaSeconds to throttled LOD agents.
    /// - Supports both agent-count and wall-clock millisecond budgets per frame with round-robin fairness.
    /// </summary>
    public sealed class AiLodScheduler : IScheduler
    {
        private readonly List<Entry> _entries = new List<Entry>(64);
        private readonly Dictionary<AgentRuntime, int> _indexByAgent = new Dictionary<AgentRuntime, int>(64);
        private readonly List<DueCandidate> _dueScratch = new List<DueCandidate>(64);
        private readonly IAgentLodEvaluator _defaultLodEvaluator;
        private readonly Stopwatch _stopwatch = new Stopwatch();
        private int _roundRobinCursor;
        private long _globalFrameIndex;

        public int MaxAgentsPerTick { get; set; }
        public double MaxMillisecondsPerTick { get; set; }
        public int RegisteredCount => _entries.Count;
        public SchedulerStats LastStats { get; private set; }

        public AiLodScheduler(
            IAgentLodEvaluator? defaultLodEvaluator = null,
            int maxAgentsPerTick = int.MaxValue,
            double maxMillisecondsPerTick = double.PositiveInfinity)
        {
            _defaultLodEvaluator = defaultLodEvaluator ?? ConstantLodEvaluator.FullRate;
            MaxAgentsPerTick = maxAgentsPerTick <= 0 ? int.MaxValue : maxAgentsPerTick;
            MaxMillisecondsPerTick = maxMillisecondsPerTick <= 0.0 ? double.PositiveInfinity : maxMillisecondsPerTick;
        }

        public void Register(AgentRuntime agent, IAgentLodEvaluator? lodEvaluator = null)
        {
            if (agent == null) throw new ArgumentNullException(nameof(agent));
            if (_indexByAgent.ContainsKey(agent))
            {
                return;
            }

            int idx = _entries.Count;
            _entries.Add(new Entry(agent, lodEvaluator));
            _indexByAgent.Add(agent, idx);
        }

        public bool Unregister(AgentRuntime agent)
        {
            if (agent == null || !_indexByAgent.TryGetValue(agent, out int idx))
            {
                return false;
            }

            int last = _entries.Count - 1;
            if (idx != last)
            {
                var moved = _entries[last];
                _entries[idx] = moved;
                _indexByAgent[moved.Agent] = idx;
            }

            _entries.RemoveAt(last);
            _indexByAgent.Remove(agent);
            if (_entries.Count == 0)
            {
                _roundRobinCursor = 0;
            }
            else if (_roundRobinCursor >= _entries.Count)
            {
                _roundRobinCursor %= _entries.Count;
            }

            return true;
        }

        public void Tick(double elapsedSeconds)
        {
            _globalFrameIndex++;
            int total = _entries.Count;
            if (total == 0)
            {
                LastStats = new SchedulerStats(0, 0, 0, 0, 0.0);
                return;
            }

            bool enforceTimeBudget = !double.IsInfinity(MaxMillisecondsPerTick);
            if (enforceTimeBudget)
            {
                _stopwatch.Restart();
            }

            int ticked = 0;
            int sleeping = 0;
            int deferred = 0;
            int startCursor = _roundRobinCursor % total;
            int nextCursor = startCursor;

            _dueScratch.Clear();
            bool hasDifferentPriorities = false;
            int firstPriority = 0;

            for (int offset = 0; offset < total; offset++)
            {
                int idx = (startCursor + offset) % total;
                var entry = _entries[idx];
                var agent = entry.Agent;
                var evaluator = entry.LodEvaluator ?? _defaultLodEvaluator;
                var budget = evaluator.Evaluate(agent);

                // Propagate open LodTag into agent KnowledgeScope only when it changes (0 GC on steady state)
                if (!string.IsNullOrEmpty(budget.LodTag) && !string.Equals(entry.LastPublishedLodTag, budget.LodTag, StringComparison.Ordinal))
                {
                    if (!entry.LodWriter.IsBound)
                    {
                        entry.LodWriter = agent.Knowledge.BindWrite(SchedulingFacts.CurrentLodTag);
                    }

                    entry.LodWriter.Set(budget.LodTag);
                    entry.LastPublishedLodTag = budget.LodTag;
                }

                if (budget.IsPaused)
                {
                    sleeping++;
                    continue;
                }

                bool due = IsAgentDue(entry, budget, elapsedSeconds);
                if (!due)
                {
                    sleeping++;
                    continue;
                }

                if (_dueScratch.Count == 0) firstPriority = budget.Priority;
                else if (budget.Priority != firstPriority) hasDifferentPriorities = true;

                _dueScratch.Add(new DueCandidate(idx, budget.Priority, offset));
            }

            // Guarantee higher-priority agents (e.g. bosses, combat NPCs) always claim tight budgets before low-priority crowds
            if (hasDifferentPriorities && _dueScratch.Count > 1 && (_dueScratch.Count > MaxAgentsPerTick || enforceTimeBudget))
            {
                SortDueByPriorityDescThenOrder(_dueScratch);
            }

            for (int i = 0; i < _dueScratch.Count; i++)
            {
                if (ticked >= MaxAgentsPerTick ||
                    (enforceTimeBudget && ticked > 0 && _stopwatch.Elapsed.TotalMilliseconds >= MaxMillisecondsPerTick))
                {
                    deferred += _dueScratch.Count - i;
                    break;
                }

                int idx = _dueScratch[i].EntryIndex;
                var entry = _entries[idx];
                float dt = entry.HasTicked
                    ? (float)Math.Max(0.0, elapsedSeconds - entry.LastTickElapsedSeconds)
                    : 0f;

                entry.LastTickElapsedSeconds = elapsedSeconds;
                entry.HasTicked = true;
                entry.AgentTickIndex++;

                var simTime = new SimulationTime(elapsedSeconds, dt, entry.AgentTickIndex);
                entry.Agent.Step(in simTime);

                ticked++;
                nextCursor = (idx + 1) % total;
            }

            _roundRobinCursor = nextCursor;

            double elapsedMs = enforceTimeBudget ? _stopwatch.Elapsed.TotalMilliseconds : 0.0;
            if (enforceTimeBudget)
            {
                _stopwatch.Stop();
            }

            LastStats = new SchedulerStats(total, ticked, sleeping, deferred, elapsedMs);
        }

        private static bool IsAgentDue(Entry entry, AgentLodBudget budget, double elapsedSeconds)
        {
            var agent = entry.Agent;

            // Always wake immediately on pending signals, fact changes, or AsyncInbox deliveries!
            if (agent.HasPendingWake || agent.AsyncInbox.PendingCount > 0)
            {
                return true;
            }

            // First tick always runs to initialize root activity.
            if (!entry.HasTicked)
            {
                return true;
            }

            var wake = agent.NextWakeHint;
            if (wake.Mode == WakeMode.UntilSignal)
            {
                return false;
            }

            if (wake.Mode == WakeMode.AtTime)
            {
                return elapsedSeconds >= wake.WakeAtElapsedSeconds;
            }

            // WakeMode.Immediate -> subject to AI LOD minimum tick interval.
            double sinceLast = elapsedSeconds - entry.LastTickElapsedSeconds;
            return sinceLast + 1e-6 >= budget.MinTickIntervalSeconds;
        }

        private static void SortDueByPriorityDescThenOrder(List<DueCandidate> list)
        {
            // Zero-GC insertion sort (nearly-sorted or moderate due counts; stable tie-break by round-robin order)
            for (int i = 1; i < list.Count; i++)
            {
                var key = list[i];
                int j = i - 1;
                while (j >= 0 && (list[j].Priority < key.Priority || (list[j].Priority == key.Priority && list[j].Order > key.Order)))
                {
                    list[j + 1] = list[j];
                    j--;
                }

                list[j + 1] = key;
            }
        }

        private readonly struct DueCandidate
        {
            public readonly int EntryIndex;
            public readonly int Priority;
            public readonly int Order;

            public DueCandidate(int entryIndex, int priority, int order)
                => (EntryIndex, Priority, Order) = (entryIndex, priority, order);
        }

        private sealed class Entry
        {
            public readonly AgentRuntime Agent;
            public readonly IAgentLodEvaluator? LodEvaluator;
            public double LastTickElapsedSeconds;
            public bool HasTicked;
            public long AgentTickIndex;
            public FactWriter<string> LodWriter;
            public string? LastPublishedLodTag;

            public Entry(AgentRuntime agent, IAgentLodEvaluator? lodEvaluator)
            {
                Agent = agent;
                LodEvaluator = lodEvaluator;
            }
        }
    }
}
