#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;

namespace Alive.Utility
{
    // ==================== OPEN SELECTION POLICIES (ARGMAX, WEIGHTED TOP-K, SOFTMAX) ====================

    /// <summary>
    /// Open winner-selection policy for Utility AI selectors (replaces hardcoded argmax).
    /// Returns index of winning option in effectiveScores, or -1 if none meets minThreshold.
    /// </summary>
    public interface IUtilitySelectionPolicy
    {
        int SelectWinner(ReadOnlySpan<float> effectiveScores, float minThreshold, IRandomSource random);
    }

    public sealed class ArgMaxSelectionPolicy : IUtilitySelectionPolicy
    {
        public static readonly ArgMaxSelectionPolicy Instance = new ArgMaxSelectionPolicy();

        public int SelectWinner(ReadOnlySpan<float> effectiveScores, float minThreshold, IRandomSource random)
        {
            int bestIndex = -1;
            float bestScore = minThreshold;
            for (int i = 0; i < effectiveScores.Length; i++)
            {
                if (effectiveScores[i] >= bestScore)
                {
                    bestScore = effectiveScores[i];
                    bestIndex = i;
                }
            }

            return bestIndex;
        }
    }

    /// <summary>
    /// Selects randomly (weighted by score) among the top-K eligible options — ideal for believable crowds and non-robotic NPCs.
    /// Zero GC via stackalloc for K &lt;= 32.
    /// </summary>
    public sealed class WeightedRandomTopKSelectionPolicy : IUtilitySelectionPolicy
    {
        public int TopK { get; }

        public WeightedRandomTopKSelectionPolicy(int topK = 3) => TopK = topK <= 0 ? 1 : topK;

        public int SelectWinner(ReadOnlySpan<float> effectiveScores, float minThreshold, IRandomSource random)
        {
            int k = Math.Min(TopK, effectiveScores.Length);
            if (k <= 1) return ArgMaxSelectionPolicy.Instance.SelectWinner(effectiveScores, minThreshold, random);

            Span<int> topIdx = k <= 32 ? stackalloc int[k] : new int[k];
            Span<float> topVal = k <= 32 ? stackalloc float[k] : new float[k];
            int filled = 0;

            for (int i = 0; i < effectiveScores.Length; i++)
            {
                float s = effectiveScores[i];
                if (s < minThreshold) continue;

                if (filled < k)
                {
                    topIdx[filled] = i;
                    topVal[filled] = s;
                    filled++;
                }
                else
                {
                    int minSlot = 0;
                    for (int j = 1; j < k; j++)
                    {
                        if (topVal[j] < topVal[minSlot]) minSlot = j;
                    }

                    if (s > topVal[minSlot])
                    {
                        topIdx[minSlot] = i;
                        topVal[minSlot] = s;
                    }
                }
            }

            if (filled == 0) return -1;
            if (filled == 1) return topIdx[0];

            float totalWeight = 0f;
            for (int i = 0; i < filled; i++) totalWeight += MathF.Max(0.0001f, topVal[i]);

            float roll = random.NextFloat() * totalWeight;
            float acc = 0f;
            for (int i = 0; i < filled; i++)
            {
                acc += MathF.Max(0.0001f, topVal[i]);
                if (roll <= acc) return topIdx[i];
            }

            return topIdx[filled - 1];
        }
    }

    /// <summary>
    /// Boltzmann / Softmax probabilistic selection with temperature (low temperature -&gt; near-greedy, high -&gt; exploratory).
    /// </summary>
    public sealed class SoftmaxSelectionPolicy : IUtilitySelectionPolicy
    {
        public float Temperature { get; }

        public SoftmaxSelectionPolicy(float temperature = 0.25f)
            => Temperature = MathF.Max(0.01f, temperature);

        public int SelectWinner(ReadOnlySpan<float> effectiveScores, float minThreshold, IRandomSource random)
        {
            float maxEligible = float.NegativeInfinity;
            int eligibleCount = 0;
            for (int i = 0; i < effectiveScores.Length; i++)
            {
                if (effectiveScores[i] >= minThreshold)
                {
                    eligibleCount++;
                    if (effectiveScores[i] > maxEligible) maxEligible = effectiveScores[i];
                }
            }

            if (eligibleCount == 0) return -1;

            float sumExp = 0f;
            for (int i = 0; i < effectiveScores.Length; i++)
            {
                if (effectiveScores[i] >= minThreshold)
                {
                    sumExp += MathF.Exp((effectiveScores[i] - maxEligible) / Temperature);
                }
            }

            float roll = random.NextFloat() * sumExp;
            float acc = 0f;
            int lastEligible = -1;
            for (int i = 0; i < effectiveScores.Length; i++)
            {
                if (effectiveScores[i] < minThreshold) continue;
                lastEligible = i;
                acc += MathF.Exp((effectiveScores[i] - maxEligible) / Temperature);
                if (roll <= acc) return i;
            }

            return lastEligible;
        }
    }

    // ==================== GLOBAL PERSONALITY / TRAIT SCORE MODIFIERS ====================

    /// <summary>
    /// Open cross-cutting Utility score modifier (personality traits, emotions, buffs)
    /// that modulates any option matching its tags without duplicating curves into every option!
    /// </summary>
    public interface IUtilityScoreModifierDefinition
    {
        IUtilityScoreModifierInstance Bind(IBindContext context);
    }

    public interface IUtilityScoreModifierInstance : IDisposable
    {
        float ModifyScore(string optionId, IReadOnlyList<string> optionTags, float currentScore, in TickContext tick);
    }

    public sealed class TagMultiplierUtilityModifier : IUtilityScoreModifierDefinition, IUtilityScoreModifierInstance
    {
        private readonly string _tag;
        private readonly float _multiplier;

        public TagMultiplierUtilityModifier(string tag, float multiplier)
            => (_tag, _multiplier) = (tag ?? string.Empty, MathF.Max(0f, multiplier));

        public IUtilityScoreModifierInstance Bind(IBindContext context) => this;

        public float ModifyScore(string optionId, IReadOnlyList<string> optionTags, float currentScore, in TickContext tick)
        {
            for (int i = 0; i < optionTags.Count; i++)
            {
                if (string.Equals(optionTags[i], _tag, StringComparison.Ordinal))
                {
                    return currentScore * _multiplier;
                }
            }

            return currentScore;
        }

        public void Dispose() { }
    }

    public sealed class FactTagUtilityModifier : IUtilityScoreModifierDefinition
    {
        private readonly FactKey<bool> _factKey;
        private readonly string _tag;
        private readonly float _multiplierWhenTrue;

        public FactTagUtilityModifier(FactKey<bool> factKey, string tag, float multiplierWhenTrue)
            => (_factKey, _tag, _multiplierWhenTrue) = (factKey ?? throw new ArgumentNullException(nameof(factKey)), tag ?? string.Empty, MathF.Max(0f, multiplierWhenTrue));

        public IUtilityScoreModifierInstance Bind(IBindContext context)
            => new Inst(context.Knowledge.BindRead(_factKey), _tag, _multiplierWhenTrue);

        private sealed class Inst : IUtilityScoreModifierInstance
        {
            private readonly FactReader<bool> _reader;
            private readonly string _tag;
            private readonly float _mult;

            public Inst(FactReader<bool> reader, string tag, float mult) => (_reader, _tag, _mult) = (reader, tag, mult);

            public float ModifyScore(string optionId, IReadOnlyList<string> optionTags, float currentScore, in TickContext tick)
            {
                if (!_reader.GetOrDefault()) return currentScore;
                for (int i = 0; i < optionTags.Count; i++)
                {
                    if (string.Equals(optionTags[i], _tag, StringComparison.Ordinal)) return currentScore * _mult;
                }

                return currentScore;
            }

            public void Dispose() { }
        }
    }

    // ==================== TARGET-PARAMETERIZED / DYNAMIC-OPTION UTILITY AI ====================

    /// <summary>
    /// Supplies live candidate targets each tick for a ParameterizedUtilitySelectorDefinition&lt;TTarget&gt;
    /// (e.g. all perceived enemies, injured allies, nearby weapons, or interactive SmartObjects).
    /// </summary>
    public interface IUtilityTargetProviderDefinition<TTarget>
    {
        IUtilityTargetProviderInstance<TTarget> Bind(IBindContext context);
    }

    public interface IUtilityTargetProviderInstance<TTarget> : IDisposable
    {
        void CollectTargets(in TickContext tick, IList<TTarget> output);
    }

    public interface ITargetConsiderationDefinition<TTarget>
    {
        string Name { get; }
        ITargetConsiderationInstance<TTarget> Bind(IBindContext context);
    }

    public interface ITargetConsiderationInstance<TTarget> : IDisposable
    {
        string Name { get; }
        float Score(in TTarget target, in TickContext tick);
    }

    public sealed class DelegateTargetConsideration<TTarget> : ITargetConsiderationDefinition<TTarget>, ITargetConsiderationInstance<TTarget>
    {
        private readonly Func<TTarget, TickContext, float> _scorer;
        public string Name { get; }

        public DelegateTargetConsideration(string name, Func<TTarget, TickContext, float> scorer)
            => (Name, _scorer) = (name, scorer ?? throw new ArgumentNullException(nameof(scorer)));

        public ITargetConsiderationInstance<TTarget> Bind(IBindContext context) => this;
        public float Score(in TTarget target, in TickContext tick) => ResponseCurves.Clamp01(_scorer(target, tick));
        public void Dispose() { }
    }

    public sealed class ParameterizedUtilityOptionDefinition<TTarget>
    {
        public string OptionId { get; }
        public IActivityDefinition Activity { get; }
        public IReadOnlyList<ITargetConsiderationDefinition<TTarget>> Considerations { get; }
        public IReadOnlyList<string> Tags { get; }
        public float Weight { get; }
        public float InertiaBonus { get; }

        public ParameterizedUtilityOptionDefinition(
            string optionId,
            IActivityDefinition activity,
            IReadOnlyList<ITargetConsiderationDefinition<TTarget>> considerations,
            float weight = 1f,
            float inertiaBonus = 0.05f,
            IReadOnlyList<string>? tags = null)
        {
            OptionId = string.IsNullOrWhiteSpace(optionId) ? throw new ArgumentException("OptionId required.", nameof(optionId)) : optionId;
            Activity = activity ?? throw new ArgumentNullException(nameof(activity));
            Considerations = considerations ?? throw new ArgumentNullException(nameof(considerations));
            Weight = weight;
            InertiaBonus = inertiaBonus;
            Tags = tags ?? Array.Empty<string>();
        }
    }

    /// <summary>
    /// Infinite-Axis / Target-Parameterized Utility AI Selector:
    /// evaluates every (Option, CandidateTarget) pair dynamically each tick, selects the winning pair via
    /// IUtilitySelectionPolicy + IUtilityScoreModifier[], writes the chosen TTarget into chosenTargetFact
    /// inside an isolated child KnowledgeScope, and runs the winning option's IActivityDefinition!
    /// </summary>
    public sealed class ParameterizedUtilitySelectorDefinition<TTarget> : IActivityDefinition
    {
        public NodeId Id { get; }
        private readonly IUtilityTargetProviderDefinition<TTarget> _targetProvider;
        private readonly FactKey<TTarget> _chosenTargetFact;
        private readonly IReadOnlyList<ParameterizedUtilityOptionDefinition<TTarget>> _options;
        private readonly IScoreAggregator _aggregator;
        private readonly IUtilitySelectionPolicy _selectionPolicy;
        private readonly IReadOnlyList<IUtilityScoreModifierDefinition> _modifiers;
        private readonly float _minThreshold;

        public ParameterizedUtilitySelectorDefinition(
            NodeId id,
            IUtilityTargetProviderDefinition<TTarget> targetProvider,
            FactKey<TTarget> chosenTargetFact,
            IReadOnlyList<ParameterizedUtilityOptionDefinition<TTarget>> options,
            IScoreAggregator? aggregator = null,
            IUtilitySelectionPolicy? selectionPolicy = null,
            IReadOnlyList<IUtilityScoreModifierDefinition>? modifiers = null,
            float minThreshold = 0.0001f)
        {
            Id = id;
            _targetProvider = targetProvider ?? throw new ArgumentNullException(nameof(targetProvider));
            _chosenTargetFact = chosenTargetFact ?? throw new ArgumentNullException(nameof(chosenTargetFact));
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _aggregator = aggregator ?? CompensatedMultiplicativeAggregator.Instance;
            _selectionPolicy = selectionPolicy ?? ArgMaxSelectionPolicy.Instance;
            _modifiers = modifiers ?? Array.Empty<IUtilityScoreModifierDefinition>();
            _minThreshold = minThreshold;
        }

        public IActivityInstance Bind(IBindContext context)
        {
            var childScope = context.Knowledge.CreateChild(Id.Value);
            var targetWriter = childScope.BindWrite(_chosenTargetFact);
            var provider = _targetProvider.Bind(context);

            var boundOptions = new BoundOption[_options.Count];
            int maxCons = 1;
            for (int i = 0; i < _options.Count; i++)
            {
                var opt = _options[i];
                var cons = new ITargetConsiderationInstance<TTarget>[opt.Considerations.Count];
                for (int c = 0; c < cons.Length; c++) cons[c] = opt.Considerations[c].Bind(context);
                if (cons.Length > maxCons) maxCons = cons.Length;

                var act = context.BindChild(opt.Activity, childScope);
                boundOptions[i] = new BoundOption(opt.OptionId, act, cons, opt.Tags, opt.Weight, opt.InertiaBonus);
            }

            var boundMods = new IUtilityScoreModifierInstance[_modifiers.Count];
            for (int i = 0; i < boundMods.Length; i++) boundMods[i] = _modifiers[i].Bind(context);

            return new Inst(
                context.CurrentPath,
                childScope,
                provider,
                targetWriter,
                boundOptions,
                _aggregator,
                _selectionPolicy,
                boundMods,
                _minThreshold,
                maxCons);
        }

        private sealed class BoundOption
        {
            public readonly string Id;
            public readonly IActivityInstance Activity;
            public readonly ITargetConsiderationInstance<TTarget>[] Considerations;
            public readonly IReadOnlyList<string> Tags;
            public readonly float Weight;
            public readonly float InertiaBonus;

            public BoundOption(string id, IActivityInstance activity, ITargetConsiderationInstance<TTarget>[] considerations,
                IReadOnlyList<string> tags, float weight, float inertiaBonus)
                => (Id, Activity, Considerations, Tags, Weight, InertiaBonus) = (id, activity, considerations, tags, weight, inertiaBonus);
        }

        private sealed class Inst : ActivityInstanceBase, IActivityHierarchy
        {
            private readonly IKnowledgeScope _scope;
            private readonly IUtilityTargetProviderInstance<TTarget> _provider;
            private readonly FactWriter<TTarget> _targetWriter;
            private readonly BoundOption[] _options;
            private readonly IScoreAggregator _aggregator;
            private readonly IUtilitySelectionPolicy _selectionPolicy;
            private readonly IUtilityScoreModifierInstance[] _modifiers;
            private readonly float _minThreshold;

            private readonly List<TTarget> _targetsScratch = new List<TTarget>(16);
            private readonly float[] _consScratch;
            private float[] _pairScores = new float[32];
            private (int OptionIdx, int TargetIdx)[] _pairs = new (int, int)[32];

            private int _activeOption = -1;
            private bool _hasActiveTarget;
            private TTarget _activeTarget = default!;

            public int ChildCount => _options.Length;
            public IActivityInstance GetChild(int index) => _options[index].Activity;

            public Inst(
                NodePath path,
                IKnowledgeScope scope,
                IUtilityTargetProviderInstance<TTarget> provider,
                FactWriter<TTarget> targetWriter,
                BoundOption[] options,
                IScoreAggregator aggregator,
                IUtilitySelectionPolicy selectionPolicy,
                IUtilityScoreModifierInstance[] modifiers,
                float minThreshold,
                int maxCons) : base(path)
            {
                _scope = scope;
                _provider = provider;
                _targetWriter = targetWriter;
                _options = options;
                _aggregator = aggregator;
                _selectionPolicy = selectionPolicy;
                _modifiers = modifiers;
                _minThreshold = minThreshold;
                _consScratch = new float[Math.Max(1, maxCons)];
            }

            protected override ActivityStatus OnEnter(in TickContext tick) => EvaluateAndStep(in tick);
            protected override ActivityStatus OnTick(in TickContext tick) => EvaluateAndStep(in tick);

            protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
            {
                if (_activeOption >= 0 && _options[_activeOption].Activity.Phase is ActivityPhase.Running or ActivityPhase.Stopping)
                {
                    return _options[_activeOption].Activity.RequestStop(in tick, reason);
                }

                return ActivityStatus.Stopped(reason);
            }

            protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
            {
                if (_activeOption >= 0 && _options[_activeOption].Activity.Phase is ActivityPhase.Running or ActivityPhase.Stopping)
                {
                    _options[_activeOption].Activity.ForceAbort(in tick, reason);
                }

                _activeOption = -1;
                _hasActiveTarget = false;
            }

            protected override void OnDispose()
            {
                _provider.Dispose();
                for (int i = 0; i < _modifiers.Length; i++) _modifiers[i].Dispose();
                for (int i = 0; i < _options.Length; i++)
                {
                    for (int c = 0; c < _options[i].Considerations.Length; c++) _options[i].Considerations[c].Dispose();
                    _options[i].Activity.Dispose();
                }

                _scope.Dispose();
            }

            private ActivityStatus EvaluateAndStep(in TickContext tick)
            {
                _targetsScratch.Clear();
                _provider.CollectTargets(in tick, _targetsScratch);

                int pairCount = _options.Length * _targetsScratch.Count;
                if (pairCount == 0)
                {
                    StopCurrentIfNeeded(in tick, new OutcomeTag("utility.no_targets"));
                    return ActivityStatus.Running;
                }

                if (_pairScores.Length < pairCount)
                {
                    int cap = Math.Max(pairCount, _pairScores.Length * 2);
                    _pairScores = new float[cap];
                    _pairs = new (int, int)[cap];
                }

                int cursor = 0;
                var eq = EqualityComparer<TTarget>.Default;
                for (int o = 0; o < _options.Length; o++)
                {
                    var opt = _options[o];
                    for (int t = 0; t < _targetsScratch.Count; t++)
                    {
                        var target = _targetsScratch[t];
                        int cCount = opt.Considerations.Length;
                        for (int c = 0; c < cCount; c++)
                        {
                            _consScratch[c] = opt.Considerations[c].Score(in target, in tick);
                        }

                        float raw = _aggregator.Aggregate(new ReadOnlySpan<float>(_consScratch, 0, cCount)) * opt.Weight;
                        for (int m = 0; m < _modifiers.Length; m++)
                        {
                            raw = _modifiers[m].ModifyScore(opt.Id, opt.Tags, raw, in tick);
                        }

                        bool isSameActive = o == _activeOption && _hasActiveTarget && eq.Equals(_activeTarget, target);
                        _pairScores[cursor] = isSameActive ? raw + opt.InertiaBonus : raw;
                        _pairs[cursor] = (o, t);
                        cursor++;
                    }
                }

                int winIdx = _selectionPolicy.SelectWinner(new ReadOnlySpan<float>(_pairScores, 0, pairCount), _minThreshold, tick.Random);
                if (winIdx < 0)
                {
                    StopCurrentIfNeeded(in tick, new OutcomeTag("utility.below_threshold"));
                    return ActivityStatus.Running;
                }

                var (chosenOpt, chosenTargetIdx) = _pairs[winIdx];
                var chosenTarget = _targetsScratch[chosenTargetIdx];
                bool targetChanged = !_hasActiveTarget || !eq.Equals(_activeTarget, chosenTarget);

                if (chosenOpt != _activeOption)
                {
                    if (StopCurrentIfNeeded(in tick, new OutcomeTag("utility.switch:" + _options[chosenOpt].Id)))
                    {
                        return ActivityStatus.Running;
                    }

                    _activeOption = chosenOpt;
                    _activeTarget = chosenTarget;
                    _hasActiveTarget = true;
                    _targetWriter.Set(in chosenTarget);
                    var enterStatus = _options[chosenOpt].Activity.Enter(in tick);
                    if (enterStatus.IsCompleted)
                    {
                        _activeOption = -1;
                        _hasActiveTarget = false;
                    }

                    return ActivityStatus.Running;
                }

                if (targetChanged)
                {
                    _activeTarget = chosenTarget;
                    _hasActiveTarget = true;
                    _targetWriter.Set(in chosenTarget);
                }

                var act = _options[_activeOption].Activity;
                var status = act.Phase is ActivityPhase.Running or ActivityPhase.Stopping ? act.Tick(in tick) : act.Enter(in tick);
                if (status.IsCompleted)
                {
                    _activeOption = -1;
                    _hasActiveTarget = false;
                }

                return ActivityStatus.Running;
            }

            private bool StopCurrentIfNeeded(in TickContext tick, OutcomeTag reason)
            {
                if (_activeOption >= 0 && _options[_activeOption].Activity.Phase is ActivityPhase.Running or ActivityPhase.Stopping)
                {
                    var st = _options[_activeOption].Activity.RequestStop(in tick, reason);
                    if (st.IsActive) return true;
                }

                _activeOption = -1;
                _hasActiveTarget = false;
                return false;
            }
        }
    }
}
