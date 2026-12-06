#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;

namespace Alive.GOAP
{
    /// <summary>
    /// Open symbolic identifier for a boolean world-state atom used by GOAP preconditions and effects.
    /// Mapped dynamically to compact bit positions (0..63) per planner definition — no closed WorldAtom enum.
    /// </summary>
    public readonly struct WorldAtomKey : IEquatable<WorldAtomKey>
    {
        public string Value { get; }
        public bool IsValid => !string.IsNullOrEmpty(Value);

        public WorldAtomKey(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("WorldAtomKey value must not be empty.", nameof(value));
            }

            Value = value;
        }

        public static implicit operator WorldAtomKey(string value) => new WorldAtomKey(value);
        public bool Equals(WorldAtomKey other) => string.Equals(Value, other.Value, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is WorldAtomKey other && Equals(other);
        public override int GetHashCode() => Value != null ? StringComparer.Ordinal.GetHashCode(Value) : 0;
        public override string ToString() => Value ?? string.Empty;
        public static bool operator ==(WorldAtomKey left, WorldAtomKey right) => left.Equals(right);
        public static bool operator !=(WorldAtomKey left, WorldAtomKey right) => !left.Equals(right);
    }

    public readonly struct WorldAtomAssignment
    {
        public WorldAtomKey Atom { get; }
        public bool Value { get; }

        public WorldAtomAssignment(WorldAtomKey atom, bool value)
        {
            Atom = atom;
            Value = value;
        }
    }

    /// <summary>
    /// Compact 64-atom bitmask world state for zero-allocation A* state transitions.
    /// </summary>
    public readonly struct WorldState64 : IEquatable<WorldState64>
    {
        public ulong Values { get; }
        public ulong Mask { get; }

        public WorldState64(ulong values, ulong mask)
        {
            Values = values & mask;
            Mask = mask;
        }

        public WorldState64 WithBit(int bitIndex, bool value)
        {
            ulong bit = 1UL << bitIndex;
            ulong nextMask = Mask | bit;
            ulong nextValues = value ? (Values | bit) : (Values & ~bit);
            return new WorldState64(nextValues, nextMask);
        }

        public bool Satisfies(in WorldState64 condition)
            => (Values & condition.Mask) == (condition.Values & condition.Mask) &&
               (Mask & condition.Mask) == condition.Mask;

        public WorldState64 Apply(in WorldState64 effects)
        {
            ulong nextMask = Mask | effects.Mask;
            ulong nextValues = (Values & ~effects.Mask) | (effects.Values & effects.Mask);
            return new WorldState64(nextValues, nextMask);
        }

        public int CountMismatches(in WorldState64 goal)
        {
            ulong diff = ((Values ^ goal.Values) & goal.Mask) | ((~Mask) & goal.Mask);
            return PopCount64(diff);
        }

        private static int PopCount64(ulong x)
        {
            int count = 0;
            while (x != 0UL)
            {
                x &= x - 1UL;
                count++;
            }

            return count;
        }

        public bool Equals(WorldState64 other) => Values == other.Values && Mask == other.Mask;
        public override bool Equals(object? obj) => obj is WorldState64 other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Values, Mask);
    }

    public enum GoapPlanningMode : byte
    {
        /// <summary>Runs A* to completion within the current tick.</summary>
        Synchronous = 0,

        /// <summary>Expands at most MaxNodesPerTick A* nodes per tick so large searches never spike frame time.</summary>
        TimeSliced = 1,

        /// <summary>Runs A* on a background thread and lands the resulting plan safely via IAsyncInbox.</summary>
        BackgroundAsync = 2
    }

    public readonly struct CompiledGoapAction
    {
        public int Index { get; }
        public string Name { get; }
        public WorldState64 Preconditions { get; }
        public WorldState64 Effects { get; }
        public float Cost { get; }

        public CompiledGoapAction(int index, string name, WorldState64 preconditions, WorldState64 effects, float cost)
        {
            Index = index;
            Name = name;
            Preconditions = preconditions;
            Effects = effects;
            Cost = cost < 0.001f ? 0.001f : cost;
        }
    }

    public readonly struct GoapPlanResult
    {
        public bool Succeeded { get; }
        public int GoalIndex { get; }
        public int[] ActionIndices { get; }
        public float TotalCost { get; }
        public int ExpandedNodes { get; }

        public GoapPlanResult(bool succeeded, int goalIndex, int[] actionIndices, float totalCost, int expandedNodes)
        {
            Succeeded = succeeded;
            GoalIndex = goalIndex;
            ActionIndices = actionIndices;
            TotalCost = totalCost;
            ExpandedNodes = expandedNodes;
        }

        public static GoapPlanResult Failed(int goalIndex, int expandedNodes)
            => new GoapPlanResult(false, goalIndex, Array.Empty<int>(), 0f, expandedNodes);
    }

    /// <summary>
    /// Replaceable planning algorithm seam (default: AStarGoapPlanner).
    /// </summary>
    public interface IGoapPlanner
    {
        IGoapSearchSession CreateSession(
            WorldState64 initialState,
            int goalIndex,
            WorldState64 goalCondition,
            CompiledGoapAction[] actions,
            ulong excludedActionMask,
            int maxExpandedNodes);
    }

    public interface IGoapSearchSession
    {
        bool IsFinished { get; }
        GoapPlanResult Result { get; }
        void Step(int maxNodeExpansions);
    }

    /// <summary>
    /// Forward bitmask A* GOAP planner supporting both synchronous, time-sliced, and background-thread execution.
    /// </summary>
    public sealed class AStarGoapPlanner : IGoapPlanner
    {
        public static readonly AStarGoapPlanner Instance = new AStarGoapPlanner();

        public IGoapSearchSession CreateSession(
            WorldState64 initialState,
            int goalIndex,
            WorldState64 goalCondition,
            CompiledGoapAction[] actions,
            ulong excludedActionMask,
            int maxExpandedNodes)
            => new AStarSession(initialState, goalIndex, goalCondition, actions, excludedActionMask, maxExpandedNodes);

        private sealed class AStarSession : IGoapSearchSession
        {
            private readonly WorldState64 _goal;
            private readonly int _goalIndex;
            private readonly CompiledGoapAction[] _actions;
            private readonly ulong _excludedMask;
            private readonly int _maxExpanded;

            private readonly List<SearchNode> _nodes = new List<SearchNode>(64);
            private readonly MinHeap _open = new MinHeap();
            private readonly Dictionary<WorldState64, float> _bestG = new Dictionary<WorldState64, float>(64);
            private int _expanded;

            public bool IsFinished { get; private set; }
            public GoapPlanResult Result { get; private set; }

            public AStarSession(
                WorldState64 initialState,
                int goalIndex,
                WorldState64 goalCondition,
                CompiledGoapAction[] actions,
                ulong excludedActionMask,
                int maxExpandedNodes)
            {
                _goal = goalCondition;
                _goalIndex = goalIndex;
                _actions = actions;
                _excludedMask = excludedActionMask;
                _maxExpanded = maxExpandedNodes <= 0 ? 512 : maxExpandedNodes;

                if (initialState.Satisfies(in goalCondition))
                {
                    IsFinished = true;
                    Result = new GoapPlanResult(true, goalIndex, Array.Empty<int>(), 0f, 0);
                    return;
                }

                float h = initialState.CountMismatches(in goalCondition);
                _nodes.Add(new SearchNode(initialState, parentNodeIndex: -1, actionIndex: -1, gCost: 0f, fCost: h));
                _bestG[initialState] = 0f;
                _open.Push(0, h);
            }

            public void Step(int maxNodeExpansions)
            {
                if (IsFinished)
                {
                    return;
                }

                int budget = maxNodeExpansions <= 0 ? int.MaxValue : maxNodeExpansions;
                int stepped = 0;

                while (stepped < budget && _open.Count > 0 && _expanded < _maxExpanded)
                {
                    int currentIdx = _open.Pop();
                    var current = _nodes[currentIdx];

                    if (_bestG.TryGetValue(current.State, out float knownBest) && current.GCost > knownBest + 1e-5f)
                    {
                        continue;
                    }

                    if (current.State.Satisfies(in _goal))
                    {
                        IsFinished = true;
                        Result = ReconstructPlan(currentIdx, current.GCost);
                        return;
                    }

                    _expanded++;
                    stepped++;

                    for (int i = 0; i < _actions.Length; i++)
                    {
                        if (i < 64 && (_excludedMask & (1UL << i)) != 0UL)
                        {
                            continue;
                        }

                        ref readonly var act = ref _actions[i];
                        var pre = act.Preconditions;
                        if (!current.State.Satisfies(in pre))
                        {
                            continue;
                        }

                        var eff = act.Effects;
                        var nextState = current.State.Apply(in eff);
                        if (nextState.Equals(current.State))
                        {
                            continue;
                        }

                        float nextG = current.GCost + act.Cost;
                        if (_bestG.TryGetValue(nextState, out float prevG) && nextG >= prevG - 1e-5f)
                        {
                            continue;
                        }

                        _bestG[nextState] = nextG;
                        float nextF = nextG + nextState.CountMismatches(in _goal);
                        int nextNodeIdx = _nodes.Count;
                        _nodes.Add(new SearchNode(nextState, currentIdx, act.Index, nextG, nextF));
                        _open.Push(nextNodeIdx, nextF);
                    }
                }

                if (_open.Count == 0 || _expanded >= _maxExpanded)
                {
                    IsFinished = true;
                    Result = GoapPlanResult.Failed(_goalIndex, _expanded);
                }
            }

            private GoapPlanResult ReconstructPlan(int goalNodeIdx, float totalCost)
            {
                var reversed = new List<int>(8);
                int cursor = goalNodeIdx;
                while (cursor >= 0)
                {
                    var node = _nodes[cursor];
                    if (node.ActionIndex >= 0)
                    {
                        reversed.Add(node.ActionIndex);
                    }

                    cursor = node.ParentNodeIndex;
                }

                reversed.Reverse();
                return new GoapPlanResult(true, _goalIndex, reversed.ToArray(), totalCost, _expanded);
            }

            private readonly struct SearchNode
            {
                public readonly WorldState64 State;
                public readonly int ParentNodeIndex;
                public readonly int ActionIndex;
                public readonly float GCost;
                public readonly float FCost;

                public SearchNode(WorldState64 state, int parentNodeIndex, int actionIndex, float gCost, float fCost)
                {
                    State = state;
                    ParentNodeIndex = parentNodeIndex;
                    ActionIndex = actionIndex;
                    GCost = gCost;
                    FCost = fCost;
                }
            }

            private sealed class MinHeap
            {
                private readonly List<(int NodeIndex, float FCost)> _items = new List<(int, float)>(64);
                public int Count => _items.Count;

                public void Push(int nodeIndex, float fCost)
                {
                    _items.Add((nodeIndex, fCost));
                    int idx = _items.Count - 1;
                    while (idx > 0)
                    {
                        int parent = (idx - 1) >> 1;
                        if (_items[parent].FCost <= _items[idx].FCost) break;
                        var tmp = _items[parent];
                        _items[parent] = _items[idx];
                        _items[idx] = tmp;
                        idx = parent;
                    }
                }

                public int Pop()
                {
                    int top = _items[0].NodeIndex;
                    int last = _items.Count - 1;
                    _items[0] = _items[last];
                    _items.RemoveAt(last);

                    int idx = 0;
                    int count = _items.Count;
                    while (true)
                    {
                        int left = (idx << 1) + 1;
                        int right = left + 1;
                        int smallest = idx;

                        if (left < count && _items[left].FCost < _items[smallest].FCost) smallest = left;
                        if (right < count && _items[right].FCost < _items[smallest].FCost) smallest = right;
                        if (smallest == idx) break;

                        var tmp = _items[idx];
                        _items[idx] = _items[smallest];
                        _items[smallest] = tmp;
                        idx = smallest;
                    }

                    return top;
                }
            }
        }
    }

    public sealed class GoapTracePayload : ITracePayload
    {
        public string EventKind { get; }
        public string GoalName { get; }
        public string Detail { get; }

        public GoapTracePayload(string eventKind, string goalName, string detail)
        {
            EventKind = eventKind;
            GoalName = goalName;
            Detail = detail;
        }
    }
}
