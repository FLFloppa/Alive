#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;

namespace Alive.GOAP
{
    /// <summary>
    /// Output of probing a GoapDomainSpec for a single desired world-state goal.
    /// </summary>
    public readonly struct GoapSubPlanProbeResult
    {
        public bool Succeeded { get; }
        public float TotalCost { get; }
        public int ExpandedNodes { get; }
        public IReadOnlyList<string> ActionNames { get; }
        public IActivityDefinition? SubPlanActivity { get; }

        public GoapSubPlanProbeResult(
            bool succeeded,
            float totalCost,
            int expandedNodes,
            IReadOnlyList<string> actionNames,
            IActivityDefinition? subPlanActivity)
        {
            Succeeded = succeeded;
            TotalCost = totalCost;
            ExpandedNodes = expandedNodes;
            ActionNames = actionNames ?? Array.Empty<string>();
            SubPlanActivity = subPlanActivity;
        }

        public static GoapSubPlanProbeResult Failed(int expandedNodes)
            => new GoapSubPlanProbeResult(false, 0f, expandedNodes, Array.Empty<string>(), null);
    }

    /// <summary>
    /// Reusable, engine-agnostic GOAP domain specification (sensors + actions + planner) that can be
    /// probed on demand for any desired WorldAtomKey goal without requiring a pre-mounted GOAP root.
    /// Ideal for Utility cost estimation, quest/dialogue feasibility checks, or Navigation precondition solving
    /// (e.g. synthesizing a multi-step unlock plan when a Smart Traversal Link is blocked).
    /// </summary>
    public sealed class GoapDomainSpec
    {
        private readonly IWorldAtomSensorDefinition[] _sensors;
        private readonly GoapActionDefinition[] _actions;
        private readonly IGoapPlanner _planner;
        private readonly IGoapFailurePolicy _failurePolicy;
        private readonly int _maxExpandedNodes;

        public IReadOnlyList<IWorldAtomSensorDefinition> Sensors => _sensors;
        public IReadOnlyList<GoapActionDefinition> Actions => _actions;

        public GoapDomainSpec(
            IReadOnlyList<IWorldAtomSensorDefinition> sensors,
            IReadOnlyList<GoapActionDefinition> actions,
            IGoapPlanner? planner = null,
            IGoapFailurePolicy? failurePolicy = null,
            int maxExpandedNodes = 512)
        {
            if (sensors == null) throw new ArgumentNullException(nameof(sensors));
            if (actions == null) throw new ArgumentNullException(nameof(actions));
            if (actions.Count > 64)
            {
                throw new ArgumentException("WorldState64 GOAP planner supports at most 64 actions.", nameof(actions));
            }

            _sensors = new IWorldAtomSensorDefinition[sensors.Count];
            for (int i = 0; i < sensors.Count; i++) _sensors[i] = sensors[i];

            _actions = new GoapActionDefinition[actions.Count];
            for (int i = 0; i < actions.Count; i++) _actions[i] = actions[i];

            _planner = planner ?? AStarGoapPlanner.Instance;
            _failurePolicy = failurePolicy ?? new DefaultGoapFailurePolicy();
            _maxExpandedNodes = maxExpandedNodes <= 0 ? 512 : maxExpandedNodes;
        }

        /// <summary>
        /// Synchronously evaluates live sensors, action costs, and procedural preconditions against the supplied
        /// KnowledgeScope and Capabilities, runs A* toward <paramref name="desiredAtom"/> == <paramref name="desiredValue"/>,
        /// and — when solvable — synthesizes a mountable GoapAgentDefinition sub-activity achieving that goal.
        /// </summary>
        public bool TryProbeGoal(
            AgentId agentId,
            IKnowledgeScope knowledge,
            ICapabilityResolver capabilities,
            in SimulationTime time,
            WorldAtomKey desiredAtom,
            bool desiredValue,
            out GoapSubPlanProbeResult result,
            string? goalName = null)
        {
            if (knowledge == null) throw new ArgumentNullException(nameof(knowledge));
            if (capabilities == null) throw new ArgumentNullException(nameof(capabilities));

            var atomIndices = new Dictionary<WorldAtomKey, int>(32);
            int RegisterAtom(WorldAtomKey key)
            {
                if (!atomIndices.TryGetValue(key, out int idx))
                {
                    if (atomIndices.Count >= 64)
                    {
                        return -1;
                    }

                    idx = atomIndices.Count;
                    atomIndices.Add(key, idx);
                }

                return idx;
            }

            using var probeSignals = new SignalBus();
            var probeBind = new ProbeBindContext(agentId, knowledge, capabilities, probeSignals);
            var probeTick = new TickContext(agentId, time, ProbeRandom.Instance);

            var startState = default(WorldState64);
            for (int i = 0; i < _sensors.Length; i++)
            {
                int bit = RegisterAtom(_sensors[i].Atom);
                if (bit < 0) continue;

                using var sensorInst = _sensors[i].Bind(probeBind);
                bool val = sensorInst.ReadValue(in probeTick);
                startState = startState.WithBit(bit, val);
            }

            var compiledActions = new CompiledGoapAction[_actions.Length];
            ulong excludedMask = 0UL;
            ulong allMask = startState.Mask;

            for (int i = 0; i < _actions.Length; i++)
            {
                var def = _actions[i];
                var pre = CompileMask(def.Preconditions, RegisterAtom);
                var eff = CompileMask(def.Effects, RegisterAtom);
                allMask |= pre.Mask | eff.Mask;

                if (def.ProceduralPrecondition != null)
                {
                    using var procInst = def.ProceduralPrecondition.Bind(probeBind);
                    if (!procInst.CanExecute(in probeTick))
                    {
                        excludedMask |= 1UL << i;
                    }
                }

                float cost;
                using (var costInst = def.CostEvaluator.Bind(probeBind))
                {
                    cost = costInst.Evaluate(in probeTick);
                }

                compiledActions[i] = new CompiledGoapAction(i, def.Name, pre, eff, cost);
            }

            int desiredBit = RegisterAtom(desiredAtom);
            if (desiredBit < 0)
            {
                result = GoapSubPlanProbeResult.Failed(0);
                return false;
            }

            var desiredMask = default(WorldState64).WithBit(desiredBit, desiredValue);
            allMask |= desiredMask.Mask;

            var normalizedStart = new WorldState64(startState.Values, allMask);

            var session = _planner.CreateSession(
                normalizedStart,
                goalIndex: 0,
                desiredMask,
                compiledActions,
                excludedMask,
                _maxExpandedNodes);
            session.Step(int.MaxValue);

            var plan = session.Result;
            if (!plan.Succeeded)
            {
                result = GoapSubPlanProbeResult.Failed(plan.ExpandedNodes);
                return false;
            }

            var actionNames = new string[plan.ActionIndices.Length];
            for (int i = 0; i < plan.ActionIndices.Length; i++)
            {
                actionNames[i] = _actions[plan.ActionIndices[i]].Name;
            }

            string resolvedGoalName = string.IsNullOrWhiteSpace(goalName) ? $"achieve.{desiredAtom.Value}" : goalName!;
            var goal = new GoapGoalDefinition(
                resolvedGoalName,
                new[] { new WorldAtomAssignment(desiredAtom, desiredValue) });

            var subActivity = new GoapAgentDefinition(
                new NodeId($"goap_subgoal_{desiredAtom.Value}"),
                _sensors,
                _actions,
                new[] { goal },
                GoapPlanningMode.Synchronous,
                _maxExpandedNodes,
                maxNodesPerTick: 32,
                continuousExecution: false,
                planner: _planner,
                failurePolicy: _failurePolicy);

            result = new GoapSubPlanProbeResult(
                succeeded: true,
                totalCost: plan.TotalCost,
                expandedNodes: plan.ExpandedNodes,
                actionNames: actionNames,
                subPlanActivity: subActivity);
            return true;
        }

        private static WorldState64 CompileMask(
            IReadOnlyList<WorldAtomAssignment> assignments,
            Func<WorldAtomKey, int> registerAtom)
        {
            var state = default(WorldState64);
            for (int i = 0; i < assignments.Count; i++)
            {
                int bit = registerAtom(assignments[i].Atom);
                if (bit >= 0)
                {
                    state = state.WithBit(bit, assignments[i].Value);
                }
            }

            return state;
        }

        private sealed class ProbeRandom : IRandomSource
        {
            public static readonly ProbeRandom Instance = new ProbeRandom();
            public float NextFloat() => 0f;
            public int NextInt(int minInclusive, int maxExclusive) => minInclusive;
        }

        private sealed class ProbeBindContext : IBindContext
        {
            private static readonly IAsyncInbox EmptyInbox = new AsyncInbox();
            private static readonly ITypeCatalog EmptyCatalog = new AliveCatalogBuilder().Build();

            public AgentId AgentId { get; }
            public NodePath CurrentPath { get; }
            public ICapabilityResolver Capabilities { get; }
            public IKnowledgeScope Knowledge { get; }
            public ISignalBus Signals { get; }
            public IAsyncInbox AsyncInbox => EmptyInbox;
            public IDynamicActivityHost DynamicHost => NullDynamicHost.Instance;
            public ITypeCatalog Catalog => EmptyCatalog;

            public ProbeBindContext(AgentId agentId, IKnowledgeScope knowledge, ICapabilityResolver capabilities, ISignalBus signals)
            {
                AgentId = agentId;
                CurrentPath = NodePath.Root(new NodeId("goap_probe"));
                Knowledge = knowledge;
                Capabilities = capabilities;
                Signals = signals;
            }

            public IBindContext ForChild(NodeId childId, IKnowledgeScope? localScope = null)
                => new ProbeBindContext(AgentId, localScope ?? Knowledge, Capabilities, Signals);

            public IActivityInstance BindChild(IActivityDefinition definition, IKnowledgeScope? localScope = null)
                => throw new NotSupportedException("GoapDomainSpec probe evaluates sensors/conditions/costs only and does not bind child activities.");

            public void ReportDiagnostic(BindDiagnostic diagnostic) { }
        }

        private sealed class NullDynamicHost : IDynamicActivityHost
        {
            public static readonly NullDynamicHost Instance = new NullDynamicHost();
            public IActivityInstance Mount(
                IActivityDefinition definition,
                NodeId mountSlotId,
                IKnowledgeScope? localScopeOverride = null,
                ICapabilityResolver? extraCapabilities = null)
                => throw new NotSupportedException("GoapDomainSpec probe does not mount dynamic activities.");
        }
    }
}
