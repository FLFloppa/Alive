#nullable enable
using System;
using System.Collections.Generic;

namespace Alive.Core
{
    /// <summary>
    /// Open, extensible category tag for "Why Not?" counterfactual explanations.
    /// Any paradigm or game module can define custom categories without modifying Alive.Core.
    /// </summary>
    public readonly struct WhyNotCategory : IEquatable<WhyNotCategory>
    {
        public static readonly WhyNotCategory ScoreLost = new WhyNotCategory("why_not.score_lost");
        public static readonly WhyNotCategory ConditionFalse = new WhyNotCategory("why_not.condition_false");
        public static readonly WhyNotCategory Cooldown = new WhyNotCategory("why_not.cooldown");
        public static readonly WhyNotCategory MinCommitLock = new WhyNotCategory("why_not.min_commit_lock");
        public static readonly WhyNotCategory BelowThreshold = new WhyNotCategory("why_not.below_threshold");
        public static readonly WhyNotCategory HigherPrioritySibling = new WhyNotCategory("why_not.higher_priority_sibling");
        public static readonly WhyNotCategory SequenceWaiting = new WhyNotCategory("why_not.sequence_waiting");
        public static readonly WhyNotCategory InactiveParent = new WhyNotCategory("why_not.inactive_parent");
        public static readonly WhyNotCategory StateNotActive = new WhyNotCategory("why_not.state_not_active");
        public static readonly WhyNotCategory TransitionNotTriggered = new WhyNotCategory("why_not.transition_not_triggered");
        public static readonly WhyNotCategory AlreadyActive = new WhyNotCategory("why_not.already_active");
        public static readonly WhyNotCategory Muted = new WhyNotCategory("why_not.muted");

        public string Value { get; }
        public bool IsValid => !string.IsNullOrEmpty(Value);

        public WhyNotCategory(string value)
        {
            Value = value ?? string.Empty;
        }

        public bool Equals(WhyNotCategory other) => string.Equals(Value, other.Value, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is WhyNotCategory other && Equals(other);
        public override int GetHashCode() => Value == null ? 0 : StringComparer.Ordinal.GetHashCode(Value);
        public override string ToString() => Value ?? string.Empty;

        public static bool operator ==(WhyNotCategory left, WhyNotCategory right) => left.Equals(right);
        public static bool operator !=(WhyNotCategory left, WhyNotCategory right) => !left.Equals(right);
    }

    /// <summary>
    /// Structured explanation of why a specific node in an Agent's Activity tree is not currently running.
    /// </summary>
    public sealed class WhyNotReason
    {
        public NodePath SourcePath { get; }
        public WhyNotCategory Category { get; }
        public string Headline { get; }
        public string Detail { get; }
        public float? DeltaToWin { get; }
        public string? RelatedFactId { get; }
        public string? SuggestedFix { get; }

        public WhyNotReason(
            NodePath sourcePath,
            WhyNotCategory category,
            string headline,
            string detail = "",
            float? deltaToWin = null,
            string? relatedFactId = null,
            string? suggestedFix = null)
        {
            SourcePath = sourcePath;
            Category = category;
            Headline = headline ?? string.Empty;
            Detail = detail ?? string.Empty;
            DeltaToWin = deltaToWin;
            RelatedFactId = relatedFactId;
            SuggestedFix = suggestedFix;
        }

        public override string ToString()
            => string.IsNullOrEmpty(Detail) ? $"[{Category}] {Headline}" : $"[{Category}] {Headline} — {Detail}";
    }

    /// <summary>
    /// Read-only context supplied when asking an Activity tree why a target node did not run.
    /// </summary>
    public readonly struct ExplainContext
    {
        public AgentId AgentId { get; }
        public double ElapsedSeconds { get; }
        public IKnowledgeScope Knowledge { get; }

        public ExplainContext(AgentId agentId, double elapsedSeconds, IKnowledgeScope knowledge)
        {
            AgentId = agentId;
            ElapsedSeconds = elapsedSeconds;
            Knowledge = knowledge ?? throw new ArgumentNullException(nameof(knowledge));
        }
    }

    /// <summary>
    /// Opt-in contract implemented by any Activity instance (Utility, BT, FSM, Composition, GOAP, custom)
    /// to explain why a descendant (or itself) is currently inactive.
    /// </summary>
    public interface IDecisionExplainer
    {
        void ExplainWhyNot(NodePath targetPath, in ExplainContext context, List<WhyNotReason> reasons);
    }

    public readonly struct WhatIfFactorScore
    {
        public string Name { get; }
        public float Score { get; }
        public string? FactId { get; }

        public WhatIfFactorScore(string name, float score, string? factId = null)
        {
            Name = name ?? string.Empty;
            Score = score;
            FactId = factId;
        }
    }

    public sealed class WhatIfOptionScore
    {
        public string OptionId { get; }
        public NodePath OptionPath { get; }
        public float RawScore { get; }
        public float EffectiveScore { get; }
        public bool IsWinner { get; }
        public bool OnCooldown { get; }
        public float AppliedWeight { get; }
        public float AppliedInertiaBonus { get; }
        public IReadOnlyList<WhatIfFactorScore> Factors { get; }

        public WhatIfOptionScore(
            string optionId,
            NodePath optionPath,
            float rawScore,
            float effectiveScore,
            bool isWinner,
            bool onCooldown,
            float appliedWeight,
            float appliedInertiaBonus,
            IReadOnlyList<WhatIfFactorScore> factors)
        {
            OptionId = optionId ?? string.Empty;
            OptionPath = optionPath;
            RawScore = rawScore;
            EffectiveScore = effectiveScore;
            IsWinner = isWinner;
            OnCooldown = onCooldown;
            AppliedWeight = appliedWeight;
            AppliedInertiaBonus = appliedInertiaBonus;
            Factors = factors ?? Array.Empty<WhatIfFactorScore>();
        }
    }

    public readonly struct WhatIfTunableParameter
    {
        public string ParameterKey { get; }
        public string TargetId { get; }
        public string Label { get; }
        public float DefaultValue { get; }
        public float MinValue { get; }
        public float MaxValue { get; }

        public WhatIfTunableParameter(
            string parameterKey,
            string targetId,
            string label,
            float defaultValue,
            float minValue,
            float maxValue)
        {
            ParameterKey = parameterKey ?? string.Empty;
            TargetId = targetId ?? string.Empty;
            Label = label ?? string.Empty;
            DefaultValue = defaultValue;
            MinValue = minValue;
            MaxValue = maxValue;
        }
    }

    /// <summary>
    /// Counterfactual evaluation result produced on a detached Knowledge Scope snapshot
    /// without mutating the live AgentRuntime.
    /// </summary>
    public sealed class WhatIfEvaluationReport
    {
        public NodePath EvaluatorPath { get; }
        public string WinnerId { get; }
        public string CurrentLiveWinnerId { get; }
        public IReadOnlyList<WhatIfOptionScore> Options { get; }
        public IReadOnlyList<string> ReferencedFactIds { get; }
        public IReadOnlyList<WhatIfTunableParameter> TunableParameters { get; }

        public WhatIfEvaluationReport(
            NodePath evaluatorPath,
            string winnerId,
            string currentLiveWinnerId,
            IReadOnlyList<WhatIfOptionScore> options,
            IReadOnlyList<string> referencedFactIds,
            IReadOnlyList<WhatIfTunableParameter> tunableParameters)
        {
            EvaluatorPath = evaluatorPath;
            WinnerId = winnerId ?? string.Empty;
            CurrentLiveWinnerId = currentLiveWinnerId ?? string.Empty;
            Options = options ?? Array.Empty<WhatIfOptionScore>();
            ReferencedFactIds = referencedFactIds ?? Array.Empty<string>();
            TunableParameters = tunableParameters ?? Array.Empty<WhatIfTunableParameter>();
        }
    }

    /// <summary>
    /// Opt-in contract for any decision node (Utility Selector, custom scorer, planner)
    /// that can evaluate hypothetical Knowledge Scope values and parameter overrides
    /// without side effects on the live agent.
    /// </summary>
    public interface IWhatIfEvaluator
    {
        WhatIfEvaluationReport EvaluateWhatIf(
            IKnowledgeScope counterfactualKnowledge,
            double elapsedSeconds,
            IReadOnlyDictionary<string, float>? parameterOverrides = null);
    }

    /// <summary>
    /// Helper for creating an isolated, side-effect-free BindContext for counterfactual evaluation
    /// and tooling without exposing internal Alive.Core constructors.
    /// </summary>
    public static class DetachedBindContext
    {
        public static IBindContext Create(
            AgentId agentId,
            NodePath path,
            IKnowledgeScope knowledge,
            ICapabilityResolver? capabilities = null,
            ISignalBus? signals = null,
            ITypeCatalog? catalog = null)
        {
            if (knowledge == null)
            {
                throw new ArgumentNullException(nameof(knowledge));
            }

            var caps = capabilities ?? new CapabilityMap();
            var bus = signals ?? new SignalBus();
            var cat = catalog ?? AliveCatalog.Empty;
            var inbox = new AsyncInbox();
            var diagnostics = new List<BindDiagnostic>();
            var host = new NullDynamicHost(agentId, caps, knowledge, bus, inbox, cat);
            return new BindContext(agentId, path, caps, knowledge, bus, inbox, host, cat, diagnostics);
        }

        private sealed class NullDynamicHost : IDynamicActivityHost
        {
            private readonly AgentId _agentId;
            private readonly ICapabilityResolver _caps;
            private readonly IKnowledgeScope _knowledge;
            private readonly ISignalBus _signals;
            private readonly IAsyncInbox _inbox;
            private readonly ITypeCatalog _catalog;

            public NullDynamicHost(
                AgentId agentId,
                ICapabilityResolver caps,
                IKnowledgeScope knowledge,
                ISignalBus signals,
                IAsyncInbox inbox,
                ITypeCatalog catalog)
            {
                _agentId = agentId;
                _caps = caps;
                _knowledge = knowledge;
                _signals = signals;
                _inbox = inbox;
                _catalog = catalog;
            }

            public IActivityInstance Mount(
                IActivityDefinition definition,
                NodeId mountSlotId,
                IKnowledgeScope? localScopeOverride = null,
                ICapabilityResolver? extraCapabilities = null)
            {
                var caps = extraCapabilities != null ? new CompositeCapabilityResolver(extraCapabilities, _caps) : _caps;
                var slotPath = NodePath.Root(mountSlotId.IsValid ? mountSlotId : new NodeId("whatif"))
                    .Append(definition.Id.IsValid ? definition.Id : new NodeId(definition.GetType().Name));
                var ctx = new BindContext(_agentId, slotPath, caps, localScopeOverride ?? _knowledge, _signals, _inbox, this, _catalog, new List<BindDiagnostic>());
                return definition.Bind(ctx);
            }
        }
    }

    public static class KnowledgeScopeSnapshotExtensions
    {
        /// <summary>
        /// Creates a detached snapshot copy of any IKnowledgeScope (zero-boxing for standard KnowledgeScope).
        /// </summary>
        public static KnowledgeScope CreateDetachedSnapshotCopy(this IKnowledgeScope scope, bool includeAncestors = true)
        {
            if (scope == null)
            {
                throw new ArgumentNullException(nameof(scope));
            }

            if (scope is KnowledgeScope concrete)
            {
                return concrete.CreateDetachedSnapshotCopy(includeAncestors);
            }

            var copy = new KnowledgeScope(scope.ScopeName + ".whatif");
            foreach (var slot in scope.EnumerateSlots(includeAncestors))
            {
                slot.CopyTo(copy);
            }

            return copy;
        }
    }
}
