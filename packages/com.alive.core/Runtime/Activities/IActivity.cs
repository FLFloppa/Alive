#nullable enable
using System;

namespace Alive.Core
{
    /// <summary>
    /// Immutable blueprint of an executable unit of behavior (action, combinator, or whole AI paradigm).
    /// Safely shared across thousands of Agents.
    /// </summary>
    public interface IActivityDefinition
    {
        NodeId Id { get; }
        IActivityInstance Bind(IBindContext context);
    }

    /// <summary>
    /// Mutable runtime instance bound to a specific Agent.
    /// Designed to be reused across repeated Enter/Tick/Stop cycles with zero GC allocations.
    /// </summary>
    public interface IActivityInstance : IDisposable
    {
        NodePath Path { get; }
        ActivityPhase Phase { get; }
        ActivityOutcome LastOutcome { get; }

        /// <summary>
        /// Starts execution from Idle or Completed. May complete immediately in 0 ticks.
        /// </summary>
        ActivityStatus Enter(in TickContext tick);

        /// <summary>
        /// Advances execution by one synchronous step. Called only in Running or Stopping phases.
        /// </summary>
        ActivityStatus Tick(in TickContext tick);

        /// <summary>
        /// Soft stop request. If not inside a non-interruptible commit window, completes immediately
        /// with Stopped; otherwise transitions to Stopping and finishes on a subsequent Tick.
        /// </summary>
        ActivityStatus RequestStop(in TickContext tick, OutcomeTag reason = default);

        /// <summary>
        /// Hard immediate abort (death, stun, teardown). MUST synchronously release all leases/tokens,
        /// cancel background CancellationTokens, and transition to Completed(Aborted).
        /// </summary>
        void ForceAbort(in TickContext tick, OutcomeTag reason = default);
    }

    /// <summary>
    /// Optional capability contract for composite instances so Snapshot capture/restore
    /// and live diagnostics can traverse active child subtrees without reflection.
    /// </summary>
    public interface IActivityHierarchy
    {
        int ChildCount { get; }
        IActivityInstance GetChild(int index);
    }

    /// <summary>
    /// Allows runtime activities (such as Smart Object runners, GOAP plan executors, or LLM tools)
    /// to dynamically bind and mount an Activity Definition obtained at runtime.
    /// </summary>
    public interface IDynamicActivityHost
    {
        IActivityInstance Mount(
            IActivityDefinition definition,
            NodeId mountSlotId,
            IKnowledgeScope? localScopeOverride = null,
            ICapabilityResolver? extraCapabilities = null);
    }
}
