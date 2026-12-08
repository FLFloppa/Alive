#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using Alive.Core;

namespace Alive.Utility
{
    public sealed class UtilityOptionDefinition
    {
        public string OptionId { get; }
        public IActivityDefinition Activity { get; }
        public IReadOnlyList<IConsiderationDefinition> Considerations { get; }
        public IReadOnlyList<string> Tags { get; }
        public float Weight { get; }
        public float InertiaBonus { get; }
        public double MinCommitSeconds { get; }
        public double CooldownSeconds { get; }

        public UtilityOptionDefinition(
            string optionId,
            IActivityDefinition activity,
            IReadOnlyList<IConsiderationDefinition> considerations,
            float weight = 1f,
            float inertiaBonus = 0f,
            double minCommitSeconds = 0.0,
            double cooldownSeconds = 0.0,
            IReadOnlyList<string>? tags = null)
        {
            if (string.IsNullOrWhiteSpace(optionId))
            {
                throw new ArgumentException("OptionId must not be empty.", nameof(optionId));
            }

            OptionId = optionId;
            Activity = activity ?? throw new ArgumentNullException(nameof(activity));
            Considerations = considerations ?? throw new ArgumentNullException(nameof(considerations));
            Tags = tags ?? Array.Empty<string>();
            Weight = weight;
            InertiaBonus = inertiaBonus;
            MinCommitSeconds = minCommitSeconds;
            CooldownSeconds = cooldownSeconds;
        }
    }

    /// <summary>
    /// Utility AI Selector implementing IActivityDefinition.
    /// Any option can host ANY IActivityDefinition (FSM, BT, nested Utility, GOAP, LLM, action).
    /// Respects InertiaBonus (hysteresis), MinCommitSeconds, CooldownSeconds, and child Stopping commit windows.
    /// </summary>
    public sealed class UtilitySelectorDefinition : IActivityDefinition
    {
        public NodeId Id { get; }
        public IReadOnlyList<UtilityOptionDefinition> Options { get; }
        public IScoreAggregator Aggregator { get; }
        public IUtilitySelectionPolicy SelectionPolicy { get; }
        public IReadOnlyList<IUtilityScoreModifierDefinition> ScoreModifiers { get; }
        public float MinThreshold { get; }

        public UtilitySelectorDefinition(
            NodeId id,
            IReadOnlyList<UtilityOptionDefinition> options,
            IScoreAggregator? aggregator = null,
            float minThreshold = 0.0001f,
            IUtilitySelectionPolicy? selectionPolicy = null,
            IReadOnlyList<IUtilityScoreModifierDefinition>? scoreModifiers = null)
        {
            Id = id;
            Options = options ?? throw new ArgumentNullException(nameof(options));
            Aggregator = aggregator ?? CompensatedMultiplicativeAggregator.Instance;
            SelectionPolicy = selectionPolicy ?? ArgMaxSelectionPolicy.Instance;
            ScoreModifiers = scoreModifiers ?? Array.Empty<IUtilityScoreModifierDefinition>();
            MinThreshold = minThreshold;
        }

        public IActivityInstance Bind(IBindContext context)
        {
            var bound = new BoundOption[Options.Count];
            int maxConsiderations = 0;

            for (int i = 0; i < Options.Count; i++)
            {
                var opt = Options[i];
                var considerations = new IConsiderationInstance[opt.Considerations.Count];
                for (int c = 0; c < opt.Considerations.Count; c++)
                {
                    considerations[c] = opt.Considerations[c].Bind(context);
                }

                if (considerations.Length > maxConsiderations)
                {
                    maxConsiderations = considerations.Length;
                }

                var optCtx = context.ForChild(new NodeId(opt.OptionId));
                var act = opt.Activity.Bind(optCtx);
                bound[i] = new BoundOption(
                    opt,
                    opt.OptionId,
                    act,
                    considerations,
                    opt.Tags,
                    opt.Weight,
                    opt.InertiaBonus,
                    opt.MinCommitSeconds,
                    opt.CooldownSeconds);
            }

            var boundMods = new IUtilityScoreModifierInstance[ScoreModifiers.Count];
            for (int i = 0; i < boundMods.Length; i++) boundMods[i] = ScoreModifiers[i].Bind(context);

            return new Instance(
                context.CurrentPath,
                context.AgentId,
                context.Capabilities,
                context.Catalog,
                bound,
                Aggregator,
                SelectionPolicy,
                boundMods,
                ScoreModifiers,
                MinThreshold,
                maxConsiderations);
        }

        private sealed class BoundOption
        {
            public readonly UtilityOptionDefinition SourceDefinition;
            public readonly string Id;
            public readonly IActivityInstance Activity;
            public readonly IConsiderationInstance[] Considerations;
            public readonly float[] LastConsiderationScores;
            public readonly IReadOnlyList<string> Tags;
            public readonly float Weight;
            public readonly float InertiaBonus;
            public readonly double MinCommitSeconds;
            public readonly double CooldownSeconds;
            public double CooldownUntilSeconds = double.NegativeInfinity;
            public float LastRawScore;
            public float LastEffectiveScore;
            public bool LastOnCooldown;

            public BoundOption(
                UtilityOptionDefinition sourceDefinition,
                string id,
                IActivityInstance activity,
                IConsiderationInstance[] considerations,
                IReadOnlyList<string> tags,
                float weight,
                float inertiaBonus,
                double minCommitSeconds,
                double cooldownSeconds)
            {
                SourceDefinition = sourceDefinition;
                Id = id;
                Activity = activity;
                Considerations = considerations;
                LastConsiderationScores = considerations.Length > 0 ? new float[considerations.Length] : Array.Empty<float>();
                Tags = tags;
                Weight = weight;
                InertiaBonus = inertiaBonus;
                MinCommitSeconds = minCommitSeconds;
                CooldownSeconds = cooldownSeconds;
            }
        }

        private sealed class Instance : ActivityInstanceBase, IActivityHierarchy, ISnapshotable, IDiagnosticInspectable, IDecisionExplainer, IWhatIfEvaluator
        {
            private readonly AgentId _agentId;
            private readonly ICapabilityResolver _capabilities;
            private readonly ITypeCatalog _catalog;
            private readonly BoundOption[] _options;
            private readonly IScoreAggregator _aggregator;
            private readonly IUtilitySelectionPolicy _selectionPolicy;
            private readonly IUtilityScoreModifierInstance[] _modifiers;
            private readonly IReadOnlyList<IUtilityScoreModifierDefinition> _sourceModifiers;
            private readonly float _minThreshold;
            private readonly float[] _scratchScores;
            private readonly float[] _effectiveScores;

            private int _activeIndex = -1;
            private int _pendingIndex = -1;
            private double _activeEnteredAtSeconds;
            private OutcomeTag _pendingStopReason;
            private int _restoredIndex = -1;

            public int ChildCount => _options.Length;
            public IActivityInstance GetChild(int index) => _options[index].Activity;
            public int SchemaVersion => 1;

            public Instance(
                NodePath path,
                AgentId agentId,
                ICapabilityResolver capabilities,
                ITypeCatalog catalog,
                BoundOption[] options,
                IScoreAggregator aggregator,
                IUtilitySelectionPolicy selectionPolicy,
                IUtilityScoreModifierInstance[] modifiers,
                IReadOnlyList<IUtilityScoreModifierDefinition> sourceModifiers,
                float minThreshold,
                int maxConsiderations)
                : base(path)
            {
                _agentId = agentId;
                _capabilities = capabilities;
                _catalog = catalog;
                _options = options;
                _aggregator = aggregator;
                _selectionPolicy = selectionPolicy;
                _modifiers = modifiers;
                _sourceModifiers = sourceModifiers;
                _minThreshold = minThreshold;
                _scratchScores = maxConsiderations > 0 ? new float[maxConsiderations] : Array.Empty<float>();
                _effectiveScores = options.Length > 0 ? new float[options.Length] : Array.Empty<float>();
            }

            protected override ActivityStatus OnEnter(in TickContext tick)
            {
                _activeIndex = -1;
                _pendingIndex = -1;
                _pendingStopReason = default;

                if (_restoredIndex >= 0 && _restoredIndex < _options.Length)
                {
                    int idx = _restoredIndex;
                    _restoredIndex = -1;
                    return StartOption(idx, in tick);
                }

                return EvaluateAndStep(in tick);
            }

            protected override ActivityStatus OnTick(in TickContext tick)
            {
                if (Phase == ActivityPhase.Stopping)
                {
                    if (_activeIndex >= 0 && IsActive(_options[_activeIndex].Activity))
                    {
                        var st = _options[_activeIndex].Activity.Tick(in tick);
                        if (st.IsActive)
                        {
                            return ActivityStatus.Stopping;
                        }
                    }

                    _activeIndex = -1;
                    return ActivityStatus.Stopped(_pendingStopReason);
                }

                // Wait for previous option to finish Stopping commit window before starting winner:
                if (_pendingIndex >= 0)
                {
                    var st = _options[_activeIndex].Activity.Tick(in tick);
                    if (st.IsActive)
                    {
                        return ActivityStatus.Running;
                    }

                    ApplyCooldown(_activeIndex, tick.Time.ElapsedSeconds);
                    int next = _pendingIndex;
                    _pendingIndex = -1;
                    _activeIndex = -1;
                    return StartOption(next, in tick);
                }

                return EvaluateAndStep(in tick);
            }

            protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
            {
                _pendingStopReason = reason;
                _pendingIndex = -1;

                if (_activeIndex >= 0 && IsActive(_options[_activeIndex].Activity))
                {
                    var st = _options[_activeIndex].Activity.RequestStop(in tick, reason);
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
                _pendingIndex = -1;
                if (_activeIndex >= 0 && IsActive(_options[_activeIndex].Activity))
                {
                    _options[_activeIndex].Activity.ForceAbort(in tick, reason);
                }

                _activeIndex = -1;
            }

            protected override void OnDispose()
            {
                for (int i = 0; i < _options.Length; i++)
                {
                    _options[i].Activity.Dispose();
                    var cons = _options[i].Considerations;
                    for (int c = 0; c < cons.Length; c++)
                    {
                        cons[c].Dispose();
                    }
                }

                for (int i = 0; i < _modifiers.Length; i++)
                {
                    _modifiers[i].Dispose();
                }
            }

            public void CaptureSnapshot(ISnapshotWriter writer)
            {
                writer.WriteString(_activeIndex >= 0 ? _options[_activeIndex].Id : string.Empty);
                writer.WriteInt(_options.Length);
                for (int i = 0; i < _options.Length; i++)
                {
                    writer.WriteDouble(_options[i].CooldownUntilSeconds);
                }
            }

            public void RestoreSnapshot(ISnapshotReader reader, int capturedSchemaVersion)
            {
                var savedId = reader.ReadString();
                int count = reader.ReadInt();
                for (int i = 0; i < count; i++)
                {
                    double cd = reader.ReadDouble();
                    if (i < _options.Length)
                    {
                        _options[i].CooldownUntilSeconds = cd;
                    }
                }

                _restoredIndex = -1;
                if (!string.IsNullOrEmpty(savedId))
                {
                    for (int i = 0; i < _options.Length; i++)
                    {
                        if (string.Equals(_options[i].Id, savedId, StringComparison.Ordinal))
                        {
                            _restoredIndex = i;
                            break;
                        }
                    }
                }
            }

            public void WriteDiagnostics(IDiagnosticWriter writer)
            {
                writer.WriteField("ActiveOption", _activeIndex >= 0 ? _options[_activeIndex].Id : "<none>");
                if (_pendingIndex >= 0)
                {
                    writer.WriteField("PendingSwitchTo", _options[_pendingIndex].Id);
                }

                for (int i = 0; i < _options.Length; i++)
                {
                    var opt = _options[i];
                    writer.WriteField($"OptionScore:{opt.Id}", opt.LastEffectiveScore.ToString("0.###", CultureInfo.InvariantCulture));
                    if (opt.LastOnCooldown)
                    {
                        writer.WriteField($"OptionCooldown:{opt.Id}", "true");
                    }
                }
            }

            public void ExplainWhyNot(NodePath targetPath, in ExplainContext context, List<WhyNotReason> reasons)
            {
                int targetIndex = FindOptionIndexForPath(targetPath);
                if (targetIndex < 0 || targetIndex == _activeIndex)
                {
                    return;
                }

                var opt = _options[targetIndex];
                double now = context.ElapsedSeconds;

                if (now < opt.CooldownUntilSeconds)
                {
                    double remaining = opt.CooldownUntilSeconds - now;
                    reasons.Add(new WhyNotReason(
                        Path,
                        WhyNotCategory.Cooldown,
                        $"Option '{opt.Id}' is on cooldown ({remaining.ToString("0.00", CultureInfo.InvariantCulture)}s left)",
                        $"Cooldown is {opt.CooldownSeconds.ToString("0.00", CultureInfo.InvariantCulture)}s and expires at t={opt.CooldownUntilSeconds.ToString("0.00", CultureInfo.InvariantCulture)}s.",
                        suggestedFix: $"Reduce CooldownSeconds on '{opt.Id}' if it should re-enter sooner."));
                    return;
                }

                if (_activeIndex >= 0 && IsActive(_options[_activeIndex].Activity))
                {
                    var activeOpt = _options[_activeIndex];
                    double elapsedActive = now - _activeEnteredAtSeconds;
                    if (elapsedActive < activeOpt.MinCommitSeconds)
                    {
                        double remaining = activeOpt.MinCommitSeconds - elapsedActive;
                        reasons.Add(new WhyNotReason(
                            Path,
                            WhyNotCategory.MinCommitLock,
                            $"Locked by '{activeOpt.Id}' MinCommit ({remaining.ToString("0.00", CultureInfo.InvariantCulture)}s left)",
                            $"Active option '{activeOpt.Id}' cannot be preempted for {activeOpt.MinCommitSeconds.ToString("0.00", CultureInfo.InvariantCulture)}s (started at t={_activeEnteredAtSeconds.ToString("0.00", CultureInfo.InvariantCulture)}s).",
                            suggestedFix: $"Lower MinCommitSeconds on '{activeOpt.Id}' to allow faster switching."));
                    }
                }

                string? weakestFactId = null;
                string? weakestName = null;
                float weakestScore = float.PositiveInfinity;
                var breakdownParts = new List<string>(opt.Considerations.Length);

                for (int c = 0; c < opt.Considerations.Length; c++)
                {
                    float cs = c < opt.LastConsiderationScores.Length ? opt.LastConsiderationScores[c] : 0f;
                    string cname = opt.Considerations[c].Name;
                    breakdownParts.Add($"{cname}={cs.ToString("0.00", CultureInfo.InvariantCulture)}");
                    if (cs < weakestScore)
                    {
                        weakestScore = cs;
                        weakestName = cname;
                        weakestFactId = opt.Considerations[c] is IFactReferencingConsideration fref ? fref.FactId : null;
                    }
                }

                string breakdown = breakdownParts.Count > 0 ? string.Join(", ", breakdownParts) : "no considerations";

                if (opt.LastEffectiveScore < _minThreshold)
                {
                    string vetoNote = weakestScore <= 0.0001f && weakestName != null
                        ? $" Consideration '{weakestName}' scored 0.00 (zero-veto)."
                        : string.Empty;

                    reasons.Add(new WhyNotReason(
                        Path,
                        WhyNotCategory.BelowThreshold,
                        $"Score {opt.LastEffectiveScore.ToString("0.00", CultureInfo.InvariantCulture)} is below MinThreshold ({_minThreshold.ToString("0.###", CultureInfo.InvariantCulture)})",
                        $"Option '{opt.Id}' factors: [{breakdown}], weight={opt.Weight.ToString("0.##", CultureInfo.InvariantCulture)}.{vetoNote}",
                        deltaToWin: _minThreshold - opt.LastEffectiveScore,
                        relatedFactId: weakestFactId,
                        suggestedFix: weakestName != null
                            ? $"Adjust '{weakestName}' response curve or lower MinThreshold."
                            : "Add a consideration or lower MinThreshold."));
                    return;
                }

                if (_activeIndex >= 0)
                {
                    var winner = _options[_activeIndex];
                    float winnerScoreToBeat = winner.LastRawScore + winner.InertiaBonus;
                    float delta = winnerScoreToBeat - opt.LastEffectiveScore;
                    if (delta >= 0f)
                    {
                        string inertiaNote = winner.InertiaBonus > 0f
                            ? $" (includes +{winner.InertiaBonus.ToString("0.00", CultureInfo.InvariantCulture)} inertia)"
                            : string.Empty;

                        float baseUnweighted = opt.Weight > 0.0001f ? opt.LastRawScore / opt.Weight : 0f;
                        string suggestedFix = baseUnweighted > 0.0001f
                            ? $"Raise '{opt.Id}' Weight above {((winnerScoreToBeat / baseUnweighted) + 0.05f).ToString("0.00", CultureInfo.InvariantCulture)}" +
                              (winner.InertiaBonus > 0f ? $" or reduce '{winner.Id}' InertiaBonus." : ".")
                            : $"Boost '{weakestName ?? "considerations"}' on '{opt.Id}' so its score exceeds {winnerScoreToBeat.ToString("0.00", CultureInfo.InvariantCulture)}.";

                        reasons.Add(new WhyNotReason(
                            Path,
                            WhyNotCategory.ScoreLost,
                            $"Lost to '{winner.Id}' by {delta.ToString("0.00", CultureInfo.InvariantCulture)} ({opt.LastEffectiveScore.ToString("0.00", CultureInfo.InvariantCulture)} vs {winnerScoreToBeat.ToString("0.00", CultureInfo.InvariantCulture)})",
                            $"'{opt.Id}': [{breakdown}] × w={opt.Weight.ToString("0.##", CultureInfo.InvariantCulture)} = {opt.LastEffectiveScore.ToString("0.00", CultureInfo.InvariantCulture)}; winner '{winner.Id}' = {winnerScoreToBeat.ToString("0.00", CultureInfo.InvariantCulture)}{inertiaNote}.",
                            deltaToWin: delta,
                            relatedFactId: weakestFactId,
                            suggestedFix: suggestedFix));
                    }
                }
            }

            public WhatIfEvaluationReport EvaluateWhatIf(
                IKnowledgeScope counterfactualKnowledge,
                double elapsedSeconds,
                IReadOnlyDictionary<string, float>? parameterOverrides = null)
            {
                if (counterfactualKnowledge == null)
                {
                    throw new ArgumentNullException(nameof(counterfactualKnowledge));
                }

                var detachedCtx = DetachedBindContext.Create(_agentId, Path, counterfactualKnowledge, _capabilities, null, _catalog);
                var syntheticTick = new TickContext(_agentId, new SimulationTime(elapsedSeconds, 0.016f, 0), new DeterministicRandom(1), null, null);

                var tempDisposables = new List<IDisposable>(_options.Length * 3);
                var factIds = new List<string>(8);
                var factIdSet = new HashSet<string>(StringComparer.Ordinal);
                var tunables = new List<WhatIfTunableParameter>(_options.Length * 2);
                var effectiveScores = new float[_options.Length];
                var rawScores = new float[_options.Length];
                var onCooldownFlags = new bool[_options.Length];
                var appliedWeights = new float[_options.Length];
                var appliedInertias = new float[_options.Length];
                var factorLists = new List<WhatIfFactorScore>[_options.Length];

                try
                {
                    var boundMods = new IUtilityScoreModifierInstance[_sourceModifiers.Count];
                    for (int m = 0; m < _sourceModifiers.Count; m++)
                    {
                        boundMods[m] = _sourceModifiers[m].Bind(detachedCtx);
                        tempDisposables.Add(boundMods[m]);
                    }

                    for (int i = 0; i < _options.Length; i++)
                    {
                        var opt = _options[i];
                        var def = opt.SourceDefinition;

                        string weightKey = "weight:" + opt.Id;
                        float weight = opt.Weight;
                        if (parameterOverrides != null && parameterOverrides.TryGetValue(weightKey, out float wOverride))
                        {
                            weight = wOverride;
                        }

                        string inertiaKey = "inertia:" + opt.Id;
                        float inertia = opt.InertiaBonus;
                        if (parameterOverrides != null && parameterOverrides.TryGetValue(inertiaKey, out float iOverride))
                        {
                            inertia = iOverride;
                        }

                        appliedWeights[i] = weight;
                        appliedInertias[i] = inertia;

                        tunables.Add(new WhatIfTunableParameter(weightKey, opt.Id, $"{opt.Id} Weight", opt.Weight, 0f, MathF.Max(3f, opt.Weight * 2f)));
                        if (opt.InertiaBonus > 0f || i == _activeIndex)
                        {
                            tunables.Add(new WhatIfTunableParameter(inertiaKey, opt.Id, $"{opt.Id} Inertia", opt.InertiaBonus, 0f, MathF.Max(1f, opt.InertiaBonus * 2f)));
                        }

                        bool onCooldown = elapsedSeconds < opt.CooldownUntilSeconds && i != _activeIndex;
                        onCooldownFlags[i] = onCooldown;

                        int consCount = def.Considerations.Count;
                        var factors = new List<WhatIfFactorScore>(consCount);
                        var localScores = consCount > 0 ? new float[consCount] : Array.Empty<float>();

                        for (int c = 0; c < consCount; c++)
                        {
                            var cDef = def.Considerations[c];
                            var cInst = cDef.Bind(detachedCtx);
                            tempDisposables.Add(cInst);

                            string? fId = cDef is IFactReferencingConsideration defRef
                                ? defRef.FactId
                                : (cInst is IFactReferencingConsideration instRef ? instRef.FactId : null);

                            if (!string.IsNullOrEmpty(fId) && factIdSet.Add(fId!))
                            {
                                factIds.Add(fId!);
                            }

                            float cs = cInst.Score(in syntheticTick);
                            localScores[c] = cs;
                            factors.Add(new WhatIfFactorScore(cInst.Name, cs, fId));
                        }

                        factorLists[i] = factors;

                        if (onCooldown)
                        {
                            rawScores[i] = 0f;
                            effectiveScores[i] = float.NegativeInfinity;
                        }
                        else
                        {
                            float raw = _aggregator.Aggregate(new ReadOnlySpan<float>(localScores, 0, consCount)) * weight;
                            for (int m = 0; m < boundMods.Length; m++)
                            {
                                raw = boundMods[m].ModifyScore(opt.Id, opt.Tags, raw, in syntheticTick);
                            }

                            rawScores[i] = raw;
                            effectiveScores[i] = i == _activeIndex ? raw + inertia : raw;
                        }
                    }

                    int winnerIndex = _selectionPolicy.SelectWinner(
                        new ReadOnlySpan<float>(effectiveScores, 0, _options.Length),
                        _minThreshold,
                        syntheticTick.Random);

                    var optionReports = new List<WhatIfOptionScore>(_options.Length);
                    for (int i = 0; i < _options.Length; i++)
                    {
                        var opt = _options[i];
                        optionReports.Add(new WhatIfOptionScore(
                            opt.Id,
                            opt.Activity.Path,
                            rawScores[i],
                            onCooldownFlags[i] ? 0f : effectiveScores[i],
                            i == winnerIndex,
                            onCooldownFlags[i],
                            appliedWeights[i],
                            i == _activeIndex ? appliedInertias[i] : 0f,
                            factorLists[i]));
                    }

                    return new WhatIfEvaluationReport(
                        Path,
                        winnerIndex >= 0 ? _options[winnerIndex].Id : string.Empty,
                        _activeIndex >= 0 ? _options[_activeIndex].Id : string.Empty,
                        optionReports,
                        factIds,
                        tunables);
                }
                finally
                {
                    for (int i = 0; i < tempDisposables.Count; i++)
                    {
                        tempDisposables[i].Dispose();
                    }
                }
            }

            private int FindOptionIndexForPath(NodePath targetPath)
            {
                for (int i = 0; i < _options.Length; i++)
                {
                    if (_options[i].Activity.Path.IsAncestorOrEqualOf(targetPath))
                    {
                        return i;
                    }
                }

                return -1;
            }

            private ActivityStatus EvaluateAndStep(in TickContext tick)
            {
                bool lockedByMinCommit = _activeIndex >= 0 &&
                    IsActive(_options[_activeIndex].Activity) &&
                    (tick.Time.ElapsedSeconds - _activeEnteredAtSeconds) < _options[_activeIndex].MinCommitSeconds;

                int bestIndex = _activeIndex;

                if (!lockedByMinCommit)
                {
                    bestIndex = SelectBestOption(in tick);
                }

                if (bestIndex != _activeIndex)
                {
                    if (_activeIndex >= 0 && IsActive(_options[_activeIndex].Activity))
                    {
                        var stopTag = bestIndex >= 0
                            ? new OutcomeTag("utility.switch:" + _options[bestIndex].Id)
                            : new OutcomeTag("utility.no_eligible_option");

                        var stopStatus = _options[_activeIndex].Activity.RequestStop(in tick, stopTag);
                        if (stopStatus.IsActive)
                        {
                            _pendingIndex = bestIndex;
                            return ActivityStatus.Running;
                        }

                        ApplyCooldown(_activeIndex, tick.Time.ElapsedSeconds);
                    }

                    _activeIndex = -1;
                    if (bestIndex >= 0)
                    {
                        return StartOption(bestIndex, in tick);
                    }

                    return ActivityStatus.Running;
                }

                if (_activeIndex >= 0)
                {
                    var act = _options[_activeIndex].Activity;
                    var st = IsActive(act) ? act.Tick(in tick) : act.Enter(in tick);
                    if (st.IsCompleted)
                    {
                        ApplyCooldown(_activeIndex, tick.Time.ElapsedSeconds);
                        _activeIndex = -1;
                    }
                }

                return ActivityStatus.Running;
            }

            private ActivityStatus StartOption(int index, in TickContext tick)
            {
                _activeIndex = index;
                _activeEnteredAtSeconds = tick.Time.ElapsedSeconds;
                var st = _options[index].Activity.Enter(in tick);
                if (st.IsCompleted)
                {
                    ApplyCooldown(index, tick.Time.ElapsedSeconds);
                    _activeIndex = -1;
                }

                return ActivityStatus.Running;
            }

            private int SelectBestOption(in TickContext tick)
            {
                bool traceEnabled = tick.Trace is { IsEnabled: true };
                List<UtilityOptionScoreSnapshot>? traceSnapshots = traceEnabled
                    ? new List<UtilityOptionScoreSnapshot>(_options.Length)
                    : null;

                double now = tick.Time.ElapsedSeconds;

                for (int i = 0; i < _options.Length; i++)
                {
                    var opt = _options[i];
                    bool onCooldown = now < opt.CooldownUntilSeconds && i != _activeIndex;
                    float rawScore = 0f;
                    float effectiveScore = float.NegativeInfinity;
                    List<(string, float)>? traceCons = traceEnabled
                        ? new List<(string, float)>(opt.Considerations.Length)
                        : null;

                    if (!onCooldown)
                    {
                        int count = opt.Considerations.Length;
                        for (int c = 0; c < count; c++)
                        {
                            float cs = opt.Considerations[c].Score(in tick);
                            _scratchScores[c] = cs;
                            opt.LastConsiderationScores[c] = cs;
                            traceCons?.Add((opt.Considerations[c].Name, cs));
                        }

                        rawScore = _aggregator.Aggregate(new ReadOnlySpan<float>(_scratchScores, 0, count)) * opt.Weight;
                        for (int m = 0; m < _modifiers.Length; m++)
                        {
                            rawScore = _modifiers[m].ModifyScore(opt.Id, opt.Tags, rawScore, in tick);
                        }

                        effectiveScore = i == _activeIndex ? rawScore + opt.InertiaBonus : rawScore;
                    }

                    _effectiveScores[i] = effectiveScore;
                    opt.LastRawScore = rawScore;
                    opt.LastEffectiveScore = onCooldown ? 0f : effectiveScore;
                    opt.LastOnCooldown = onCooldown;

                    traceSnapshots?.Add(new UtilityOptionScoreSnapshot(
                        opt.Id,
                        rawScore,
                        onCooldown ? 0f : effectiveScore,
                        onCooldown,
                        traceCons!));
                }

                int bestIndex = _selectionPolicy.SelectWinner(
                    new ReadOnlySpan<float>(_effectiveScores, 0, _options.Length),
                    _minThreshold,
                    tick.Random);

                if (traceEnabled && bestIndex != _activeIndex)
                {
                    tick.Trace!.Record(new TraceRecord(
                        tick.AgentId,
                        tick.Time.TickIndex,
                        tick.Time.ElapsedSeconds,
                        Path,
                        new UtilityEvaluationTracePayload(
                            bestIndex >= 0 ? _options[bestIndex].Id : "<none>",
                            _activeIndex >= 0 ? _options[_activeIndex].Id : "<none>",
                            traceSnapshots!)));
                }

                return bestIndex;
            }

            private void ApplyCooldown(int index, double now)
            {
                if (index >= 0 && _options[index].CooldownSeconds > 0.0)
                {
                    _options[index].CooldownUntilSeconds = now + _options[index].CooldownSeconds;
                }
            }

            private static bool IsActive(IActivityInstance act)
                => act.Phase == ActivityPhase.Running || act.Phase == ActivityPhase.Stopping;
        }
    }

    public sealed class UtilitySelectorBuilder
    {
        private readonly NodeId _id;
        private readonly List<UtilityOptionDefinition> _options = new List<UtilityOptionDefinition>();
        private readonly List<IUtilityScoreModifierDefinition> _modifiers = new List<IUtilityScoreModifierDefinition>();
        private IScoreAggregator _aggregator = CompensatedMultiplicativeAggregator.Instance;
        private IUtilitySelectionPolicy _selectionPolicy = ArgMaxSelectionPolicy.Instance;
        private float _minThreshold = 0.0001f;

        internal UtilitySelectorBuilder(NodeId id) => _id = id;

        public UtilitySelectorBuilder WithAggregator(IScoreAggregator aggregator)
        {
            _aggregator = aggregator ?? throw new ArgumentNullException(nameof(aggregator));
            return this;
        }

        public UtilitySelectorBuilder WithSelectionPolicy(IUtilitySelectionPolicy selectionPolicy)
        {
            _selectionPolicy = selectionPolicy ?? throw new ArgumentNullException(nameof(selectionPolicy));
            return this;
        }

        public UtilitySelectorBuilder WithScoreModifier(IUtilityScoreModifierDefinition modifier)
        {
            if (modifier != null) _modifiers.Add(modifier);
            return this;
        }

        public UtilitySelectorBuilder WithMinThreshold(float minThreshold)
        {
            _minThreshold = minThreshold;
            return this;
        }

        public UtilitySelectorBuilder Option(
            string optionId,
            IActivityDefinition activity,
            IConsiderationDefinition consideration,
            float weight = 1f,
            float inertiaBonus = 0f,
            double minCommitSeconds = 0.0,
            double cooldownSeconds = 0.0,
            IReadOnlyList<string>? tags = null)
            => Option(optionId, activity, new[] { consideration }, weight, inertiaBonus, minCommitSeconds, cooldownSeconds, tags);

        public UtilitySelectorBuilder Option(
            string optionId,
            IActivityDefinition activity,
            IReadOnlyList<IConsiderationDefinition> considerations,
            float weight = 1f,
            float inertiaBonus = 0f,
            double minCommitSeconds = 0.0,
            double cooldownSeconds = 0.0,
            IReadOnlyList<string>? tags = null)
        {
            _options.Add(new UtilityOptionDefinition(
                optionId,
                activity,
                considerations,
                weight,
                inertiaBonus,
                minCommitSeconds,
                cooldownSeconds,
                tags));
            return this;
        }

        public UtilitySelectorDefinition Build()
            => new UtilitySelectorDefinition(_id, _options.ToArray(), _aggregator, _minThreshold, _selectionPolicy, _modifiers.ToArray());
    }

    public static class UtilityAI
    {
        public static UtilitySelectorBuilder Selector(NodeId id) => new UtilitySelectorBuilder(id);

        public static IConsiderationDefinition Constant(float score, string? name = null)
            => new ConstantConsideration(score, name);

        public static IConsiderationDefinition Fact<T>(
            FactKey<T> key,
            Func<T, float> normalizer,
            IResponseCurve? curve = null,
            float missingValue = 0f,
            ScopeLookup lookup = ScopeLookup.SelfOrAncestors,
            string? name = null)
            => new FactConsideration<T>(key, normalizer, curve, missingValue, lookup, name);

        public static IConsiderationDefinition FactFloat(
            FactKey<float> key,
            IResponseCurve? curve = null,
            float missingValue = 0f,
            ScopeLookup lookup = ScopeLookup.SelfOrAncestors,
            string? name = null)
            => new FactConsideration<float>(key, static v => v, curve, missingValue, lookup, name);
    }

    public sealed class UtilityModule : IAliveModule
    {
        public string ModuleId => "com.alive.utility";

        public void Register(IAliveCatalogBuilder builder)
        {
            builder.RegisterType<UtilitySelectorDefinition>("alive.utility.selector", "Utility Selector");
        }
    }
}
