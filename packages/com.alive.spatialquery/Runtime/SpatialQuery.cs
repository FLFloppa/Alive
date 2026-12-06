#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;

namespace Alive.SpatialQuery
{
    public readonly struct ScoredSpatialItem<TItem>
    {
        public TItem Item { get; }
        public float TotalScore { get; }

        public ScoredSpatialItem(TItem item, float totalScore)
        {
            Item = item;
            TotalScore = totalScore;
        }
    }

    /// <summary>
    /// Optional read-only zero-GC diagnostic snapshot exposed by SpatialQuery instances
    /// for 3D Scene View EQS heatmaps and visual debuggers.
    /// </summary>
    public interface ISpatialQueryDebugView<TItem>
    {
        IReadOnlyList<TItem> LastCandidates { get; }
        ReadOnlySpan<ScoredSpatialItem<TItem>> LastScoredItems { get; }
        bool HasLastWinner { get; }
        ScoredSpatialItem<TItem> LastWinner { get; }
    }

    public interface ISpatialGeneratorDefinition<TItem>
    {
        ISpatialGeneratorInstance<TItem> Bind(IBindContext context);
    }

    public interface ISpatialGeneratorInstance<TItem> : IDisposable
    {
        void Generate(in TickContext tick, IList<TItem> output);
    }

    public interface ISpatialFilterDefinition<TItem>
    {
        ISpatialFilterInstance<TItem> Bind(IBindContext context);
    }

    public interface ISpatialFilterInstance<TItem> : IDisposable
    {
        bool Passes(in TItem item, in TickContext tick);
    }

    public interface ISpatialScorerDefinition<TItem>
    {
        ISpatialScorerInstance<TItem> Bind(IBindContext context);
    }

    public interface ISpatialScorerInstance<TItem> : IDisposable
    {
        string Name { get; }
        float Weight { get; }
        float Score(in TItem item, in TickContext tick);
    }

    /// <summary>
    /// Replaceable policy choosing the winning candidate from all passed &amp; scored items.
    /// </summary>
    public interface ISpatialWinnerSelector<TItem>
    {
        ScoredSpatialItem<TItem> Select(ReadOnlySpan<ScoredSpatialItem<TItem>> scoredItems, IRandomSource random);
    }

    public sealed class BestScoreWinnerSelector<TItem> : ISpatialWinnerSelector<TItem>
    {
        public static readonly BestScoreWinnerSelector<TItem> Instance = new BestScoreWinnerSelector<TItem>();
        private BestScoreWinnerSelector() { }

        public ScoredSpatialItem<TItem> Select(ReadOnlySpan<ScoredSpatialItem<TItem>> scoredItems, IRandomSource random)
        {
            int best = 0;
            for (int i = 1; i < scoredItems.Length; i++)
            {
                if (scoredItems[i].TotalScore > scoredItems[best].TotalScore)
                {
                    best = i;
                }
            }

            return scoredItems[best];
        }
    }

    /// <summary>
    /// Deterministically picks randomly among the top-K highest-scoring items to avoid agents clumping on one spot.
    /// </summary>
    public sealed class TopKRandomWinnerSelector<TItem> : ISpatialWinnerSelector<TItem>
    {
        public int TopK { get; }

        public TopKRandomWinnerSelector(int topK = 3)
        {
            TopK = topK <= 0 ? 1 : topK;
        }

        public ScoredSpatialItem<TItem> Select(ReadOnlySpan<ScoredSpatialItem<TItem>> scoredItems, IRandomSource random)
        {
            int k = Math.Min(TopK, scoredItems.Length);
            if (k <= 1)
            {
                return BestScoreWinnerSelector<TItem>.Instance.Select(scoredItems, random);
            }

            // Partial selection of top-K indices using stackalloc (0 bytes GC on hot path for k <= 64!)
            Span<int> topIndices = k <= 64 ? stackalloc int[k] : new int[k];
            Span<float> topScores = k <= 64 ? stackalloc float[k] : new float[k];
            for (int i = 0; i < k; i++)
            {
                topIndices[i] = -1;
                topScores[i] = float.NegativeInfinity;
            }

            for (int i = 0; i < scoredItems.Length; i++)
            {
                float s = scoredItems[i].TotalScore;
                int minSlot = 0;
                for (int j = 1; j < k; j++)
                {
                    if (topScores[j] < topScores[minSlot])
                    {
                        minSlot = j;
                    }
                }

                if (s > topScores[minSlot])
                {
                    topScores[minSlot] = s;
                    topIndices[minSlot] = i;
                }
            }

            int pick = random.NextInt(0, k);
            return scoredItems[topIndices[pick]];
        }
    }

    public sealed class SpatialQueryTracePayload : ITracePayload
    {
        public string EventKind => "spatial.query_completed";
        public int GeneratedCount { get; }
        public int PassedCount { get; }
        public int TicksSpent { get; }
        public float BestScore { get; }

        public SpatialQueryTracePayload(int generatedCount, int passedCount, int ticksSpent, float bestScore)
        {
            GeneratedCount = generatedCount;
            PassedCount = passedCount;
            TicksSpent = ticksSpent;
            BestScore = bestScore;
        }
    }

    public static class SpatialQueryOutcomes
    {
        public static readonly OutcomeTag NoCandidates = new OutcomeTag("spatial.no_candidates");
    }

    // ==================== OPEN SPATIAL CLAIM REGISTRY (PREVENTS SQUAD COVER COLLISIONS) ====================

    /// <summary>
    /// Optional world/squad capability preventing multiple agents from claiming the exact same tactical spot/cover
    /// simultaneously during parallel EQS queries.
    /// </summary>
    public interface ISpatialClaimRegistry<TItem>
    {
        bool IsClaimedByOther(in TItem item, AgentId selfId, double nowSeconds);
        void Claim(in TItem item, AgentId holder, double nowSeconds, double holdSeconds);
        void ReleaseAllFor(AgentId holder);
    }

    public sealed class SpatialClaimRegistry<TItem> : ISpatialClaimRegistry<TItem>
    {
        private struct Entry
        {
            public TItem Item;
            public AgentId Holder;
            public double ExpiresAtSeconds;
        }

        private readonly Func<TItem, TItem, bool> _overlapPredicate;
        private readonly List<Entry> _claims = new List<Entry>(32);

        public int ActiveCount => _claims.Count;

        public SpatialClaimRegistry(Func<TItem, TItem, bool> overlapPredicate)
            => _overlapPredicate = overlapPredicate ?? throw new ArgumentNullException(nameof(overlapPredicate));

        public bool IsClaimedByOther(in TItem item, AgentId selfId, double nowSeconds)
        {
            PurgeExpired(nowSeconds);
            for (int i = 0; i < _claims.Count; i++)
            {
                if (_claims[i].Holder == selfId) continue;
                if (_overlapPredicate(_claims[i].Item, item)) return true;
            }

            return false;
        }

        public void Claim(in TItem item, AgentId holder, double nowSeconds, double holdSeconds)
        {
            PurgeExpired(nowSeconds);
            ReleaseAllFor(holder);
            double expires = holdSeconds > 0.0 ? nowSeconds + holdSeconds : double.PositiveInfinity;
            _claims.Add(new Entry { Item = item, Holder = holder, ExpiresAtSeconds = expires });
        }

        public void ReleaseAllFor(AgentId holder)
        {
            for (int i = _claims.Count - 1; i >= 0; i--)
            {
                if (_claims[i].Holder == holder) _claims.RemoveAt(i);
            }
        }

        private void PurgeExpired(double nowSeconds)
        {
            for (int i = _claims.Count - 1; i >= 0; i--)
            {
                if (nowSeconds >= _claims[i].ExpiresAtSeconds) _claims.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// Built-in EQS filter rejecting items currently claimed by another agent in ISpatialClaimRegistry&lt;TItem&gt;.
    /// </summary>
    public sealed class UnclaimedSpatialFilter<TItem> : ISpatialFilterDefinition<TItem>
    {
        public ISpatialFilterInstance<TItem> Bind(IBindContext context)
        {
            context.Capabilities.TryResolve<ISpatialClaimRegistry<TItem>>(out var registry);
            return new Inst(registry);
        }

        private sealed class Inst : ISpatialFilterInstance<TItem>
        {
            private readonly ISpatialClaimRegistry<TItem>? _registry;
            public Inst(ISpatialClaimRegistry<TItem>? registry) => _registry = registry;
            public bool Passes(in TItem item, in TickContext tick)
                => _registry == null || !_registry.IsClaimedByOther(in item, tick.AgentId, tick.Time.ElapsedSeconds);
            public void Dispose() { }
        }
    }

    /// <summary>
    /// Engine-agnostic composite Spatial Query Activity (modular EQS):
    /// Generator -> Filter[] -> Scorer[] -> WinnerSelector -> FactWriter&lt;TItem&gt;,
    /// with optional per-tick evaluation budget (time-slicing).
    /// </summary>
    public sealed class SpatialQueryDefinition<TItem> : IActivityDefinition
    {
        public NodeId Id { get; }
        public int MaxEvaluationsPerTick { get; }
        private readonly ISpatialGeneratorDefinition<TItem> _generator;
        private readonly ISpatialFilterDefinition<TItem>[] _filters;
        private readonly ISpatialScorerDefinition<TItem>[] _scorers;
        private readonly FactKey<TItem> _outputFact;
        private readonly ISpatialWinnerSelector<TItem> _winnerSelector;
        private readonly bool _clearOutputOnNoCandidates;
        private readonly double _claimWinnerHoldSeconds;

        public SpatialQueryDefinition(
            NodeId id,
            ISpatialGeneratorDefinition<TItem> generator,
            IReadOnlyList<ISpatialFilterDefinition<TItem>>? filters,
            IReadOnlyList<ISpatialScorerDefinition<TItem>>? scorers,
            FactKey<TItem> outputFact,
            int maxEvaluationsPerTick = 0,
            ISpatialWinnerSelector<TItem>? winnerSelector = null,
            bool clearOutputOnNoCandidates = false,
            double claimWinnerHoldSeconds = 0.0)
        {
            Id = id;
            _generator = generator ?? throw new ArgumentNullException(nameof(generator));
            _outputFact = outputFact ?? throw new ArgumentNullException(nameof(outputFact));
            MaxEvaluationsPerTick = maxEvaluationsPerTick;
            _winnerSelector = winnerSelector ?? BestScoreWinnerSelector<TItem>.Instance;
            _clearOutputOnNoCandidates = clearOutputOnNoCandidates;
            _claimWinnerHoldSeconds = claimWinnerHoldSeconds < 0.0 ? 0.0 : claimWinnerHoldSeconds;

            _filters = filters != null ? ToArray(filters) : Array.Empty<ISpatialFilterDefinition<TItem>>();
            _scorers = scorers != null ? ToArray(scorers) : Array.Empty<ISpatialScorerDefinition<TItem>>();
        }

        public IActivityInstance Bind(IBindContext context)
        {
            var gen = _generator.Bind(context);
            var filters = new ISpatialFilterInstance<TItem>[_filters.Length];
            for (int i = 0; i < _filters.Length; i++)
            {
                filters[i] = _filters[i].Bind(context);
            }

            var scorers = new ISpatialScorerInstance<TItem>[_scorers.Length];
            for (int i = 0; i < _scorers.Length; i++)
            {
                scorers[i] = _scorers[i].Bind(context);
            }

            var writer = context.Knowledge.BindWrite(_outputFact);
            context.Capabilities.TryResolve<ISpatialClaimRegistry<TItem>>(out var claimRegistry);
            return new Instance(
                context.CurrentPath,
                gen,
                filters,
                scorers,
                writer,
                MaxEvaluationsPerTick,
                _winnerSelector,
                _clearOutputOnNoCandidates,
                claimRegistry,
                _claimWinnerHoldSeconds);
        }

        private static T[] ToArray<T>(IReadOnlyList<T> list)
        {
            var arr = new T[list.Count];
            for (int i = 0; i < list.Count; i++) arr[i] = list[i];
            return arr;
        }

        private sealed class Instance : ActivityInstanceBase, IDiagnosticInspectable, ISpatialQueryDebugView<TItem>
        {
            private readonly ISpatialGeneratorInstance<TItem> _generator;
            private readonly ISpatialFilterInstance<TItem>[] _filters;
            private readonly ISpatialScorerInstance<TItem>[] _scorers;
            private readonly FactWriter<TItem> _outputWriter;
            private readonly int _maxEvalsPerTick;
            private readonly ISpatialWinnerSelector<TItem> _winnerSelector;
            private readonly bool _clearOnFail;
            private readonly ISpatialClaimRegistry<TItem>? _claimRegistry;
            private readonly double _claimHoldSeconds;

            private readonly List<TItem> _candidates = new List<TItem>(32);
            private ScoredSpatialItem<TItem>[] _scoredBuffer = new ScoredSpatialItem<TItem>[32];
            private int _scoredCount;
            private int _evalCursor;
            private int _ticksSpent;
            private float _lastBestScore;
            private bool _hasLastWinner;
            private ScoredSpatialItem<TItem> _lastWinner;

            public IReadOnlyList<TItem> LastCandidates => _candidates;
            public ReadOnlySpan<ScoredSpatialItem<TItem>> LastScoredItems => new ReadOnlySpan<ScoredSpatialItem<TItem>>(_scoredBuffer, 0, _scoredCount);
            public bool HasLastWinner => _hasLastWinner;
            public ScoredSpatialItem<TItem> LastWinner => _lastWinner;

            public Instance(
                NodePath path,
                ISpatialGeneratorInstance<TItem> generator,
                ISpatialFilterInstance<TItem>[] filters,
                ISpatialScorerInstance<TItem>[] scorers,
                FactWriter<TItem> outputWriter,
                int maxEvalsPerTick,
                ISpatialWinnerSelector<TItem> winnerSelector,
                bool clearOnFail,
                ISpatialClaimRegistry<TItem>? claimRegistry,
                double claimHoldSeconds)
                : base(path)
            {
                _generator = generator;
                _filters = filters;
                _scorers = scorers;
                _outputWriter = outputWriter;
                _maxEvalsPerTick = maxEvalsPerTick;
                _winnerSelector = winnerSelector;
                _clearOnFail = clearOnFail;
                _claimRegistry = claimRegistry;
                _claimHoldSeconds = claimHoldSeconds;
            }

            protected override ActivityStatus OnEnter(in TickContext tick)
            {
                _candidates.Clear();
                _scoredCount = 0;
                _evalCursor = 0;
                _ticksSpent = 0;
                _lastBestScore = 0f;

                _generator.Generate(in tick, _candidates);
                if (_candidates.Count == 0)
                {
                    return FinishNoCandidates(in tick);
                }

                return EvaluateBatch(in tick);
            }

            protected override ActivityStatus OnTick(in TickContext tick)
            {
                if (Phase == ActivityPhase.Stopping)
                {
                    return ActivityStatus.Stopped();
                }

                return EvaluateBatch(in tick);
            }

            protected override void OnDispose()
            {
                _generator.Dispose();
                for (int i = 0; i < _filters.Length; i++) _filters[i].Dispose();
                for (int i = 0; i < _scorers.Length; i++) _scorers[i].Dispose();
            }

            public void WriteDiagnostics(IDiagnosticWriter writer)
            {
                writer.WriteField("Candidates", _candidates.Count.ToString());
                writer.WriteField("Evaluated", _evalCursor.ToString());
                writer.WriteField("Passed", _scoredCount.ToString());
                writer.WriteField("LastBestScore", _lastBestScore.ToString("F2"));
            }

            private ActivityStatus EvaluateBatch(in TickContext tick)
            {
                _ticksSpent++;
                int budget = _maxEvalsPerTick > 0 ? _maxEvalsPerTick : _candidates.Count;
                int processed = 0;

                while (_evalCursor < _candidates.Count && processed < budget)
                {
                    TItem item = _candidates[_evalCursor++];
                    processed++;

                    bool passed = true;
                    for (int f = 0; f < _filters.Length; f++)
                    {
                        if (!_filters[f].Passes(in item, in tick))
                        {
                            passed = false;
                            break;
                        }
                    }

                    if (!passed)
                    {
                        continue;
                    }

                    float totalScore = 0f;
                    for (int s = 0; s < _scorers.Length; s++)
                    {
                        totalScore += _scorers[s].Score(in item, in tick) * _scorers[s].Weight;
                    }

                    if (_scoredCount == _scoredBuffer.Length)
                    {
                        Array.Resize(ref _scoredBuffer, _scoredBuffer.Length * 2);
                    }

                    _scoredBuffer[_scoredCount++] = new ScoredSpatialItem<TItem>(item, totalScore);
                }

                if (_evalCursor < _candidates.Count)
                {
                    return ActivityStatus.Running;
                }

                if (_scoredCount == 0)
                {
                    return FinishNoCandidates(in tick);
                }

                var span = new ReadOnlySpan<ScoredSpatialItem<TItem>>(_scoredBuffer, 0, _scoredCount);
                var winner = _winnerSelector.Select(span, tick.Random);
                _lastBestScore = winner.TotalScore;
                _lastWinner = winner;
                _hasLastWinner = true;

                var winnerItem = winner.Item;
                if (_claimHoldSeconds > 0.0 && _claimRegistry != null)
                {
                    _claimRegistry.Claim(in winnerItem, tick.AgentId, tick.Time.ElapsedSeconds, _claimHoldSeconds);
                }

                _outputWriter.Set(in winnerItem);

                if (tick.Trace is { IsEnabled: true } trace)
                {
                    trace.Record(new TraceRecord(
                        tick.AgentId,
                        tick.Time.TickIndex,
                        tick.Time.ElapsedSeconds,
                        Path,
                        new SpatialQueryTracePayload(_candidates.Count, _scoredCount, _ticksSpent, winner.TotalScore)));
                }

                return ActivityStatus.Succeeded();
            }

            private ActivityStatus FinishNoCandidates(in TickContext tick)
            {
                _hasLastWinner = false;
                if (_clearOnFail)
                {
                    _outputWriter.Clear();
                }

                if (tick.Trace is { IsEnabled: true } trace)
                {
                    trace.Record(new TraceRecord(
                        tick.AgentId,
                        tick.Time.TickIndex,
                        tick.Time.ElapsedSeconds,
                        Path,
                        new SpatialQueryTracePayload(_candidates.Count, 0, Math.Max(1, _ticksSpent), 0f)));
                }

                return ActivityStatus.Failed(SpatialQueryOutcomes.NoCandidates);
            }
        }
    }

    public sealed class SpatialQueryBuilder<TItem>
    {
        private readonly NodeId _id;
        private readonly ISpatialGeneratorDefinition<TItem> _generator;
        private readonly FactKey<TItem> _outputFact;
        private readonly List<ISpatialFilterDefinition<TItem>> _filters = new List<ISpatialFilterDefinition<TItem>>();
        private readonly List<ISpatialScorerDefinition<TItem>> _scorers = new List<ISpatialScorerDefinition<TItem>>();
        private int _maxEvaluationsPerTick;
        private ISpatialWinnerSelector<TItem>? _winnerSelector;
        private bool _clearOutputOnNoCandidates;
        private double _claimWinnerHoldSeconds;

        internal SpatialQueryBuilder(NodeId id, ISpatialGeneratorDefinition<TItem> generator, FactKey<TItem> outputFact)
        {
            _id = id;
            _generator = generator;
            _outputFact = outputFact;
        }

        public SpatialQueryBuilder<TItem> Filter(ISpatialFilterDefinition<TItem> filter)
        {
            _filters.Add(filter ?? throw new ArgumentNullException(nameof(filter)));
            return this;
        }

        public SpatialQueryBuilder<TItem> Filter(Func<TItem, TickContext, bool> predicate)
            => Filter(SpatialQueries.Filter(predicate));

        public SpatialQueryBuilder<TItem> Filter(Func<TItem, bool> predicate)
            => Filter(SpatialQueries.Filter<TItem>((item, _) => predicate(item)));

        public SpatialQueryBuilder<TItem> Scorer(ISpatialScorerDefinition<TItem> scorer)
        {
            _scorers.Add(scorer ?? throw new ArgumentNullException(nameof(scorer)));
            return this;
        }

        public SpatialQueryBuilder<TItem> Scorer(float weight, Func<TItem, TickContext, float> score, string? name = null)
            => Scorer(SpatialQueries.Scorer(weight, score, name));

        public SpatialQueryBuilder<TItem> Scorer(float weight, Func<TItem, float> score, string? name = null)
            => Scorer(SpatialQueries.Scorer<TItem>(weight, (item, _) => score(item), name));

        public SpatialQueryBuilder<TItem> TimeSliced(int maxEvaluationsPerTick)
        {
            _maxEvaluationsPerTick = maxEvaluationsPerTick;
            return this;
        }

        public SpatialQueryBuilder<TItem> WinnerSelector(ISpatialWinnerSelector<TItem> selector)
        {
            _winnerSelector = selector ?? throw new ArgumentNullException(nameof(selector));
            return this;
        }

        public SpatialQueryBuilder<TItem> ClearOutputOnFailure(bool clear = true)
        {
            _clearOutputOnNoCandidates = clear;
            return this;
        }

        public SpatialQueryBuilder<TItem> ClaimWinner(double holdSeconds = 4.0)
        {
            _claimWinnerHoldSeconds = holdSeconds < 0.0 ? 0.0 : holdSeconds;
            return this;
        }

        public SpatialQueryDefinition<TItem> Build()
            => new SpatialQueryDefinition<TItem>(
                _id,
                _generator,
                _filters,
                _scorers,
                _outputFact,
                _maxEvaluationsPerTick,
                _winnerSelector,
                _clearOutputOnNoCandidates,
                _claimWinnerHoldSeconds);
    }

    public static class SpatialQueries
    {
        public static SpatialQueryBuilder<TItem> Query<TItem>(
            NodeId id,
            ISpatialGeneratorDefinition<TItem> generator,
            FactKey<TItem> outputFact)
            => new SpatialQueryBuilder<TItem>(id, generator, outputFact);

        public static ISpatialGeneratorDefinition<TItem> Generator<TItem>(Action<TickContext, IList<TItem>> generate)
            => new DelegateGenerator<TItem>(generate);

        public static ISpatialGeneratorDefinition<TItem> Generator<TItem>(Func<IBindContext, ISpatialGeneratorInstance<TItem>> bind)
            => new BindGenerator<TItem>(bind);

        public static ISpatialFilterDefinition<TItem> Filter<TItem>(Func<TItem, TickContext, bool> predicate)
            => new DelegateFilter<TItem>(predicate);

        public static ISpatialFilterDefinition<TItem> Filter<TItem>(Func<IBindContext, ISpatialFilterInstance<TItem>> bind)
            => new BindFilter<TItem>(bind);

        public static ISpatialScorerDefinition<TItem> Scorer<TItem>(
            float weight,
            Func<TItem, TickContext, float> score,
            string? name = null)
            => new DelegateScorer<TItem>(weight, score, name ?? "scorer");

        public static ISpatialScorerDefinition<TItem> Scorer<TItem>(Func<IBindContext, ISpatialScorerInstance<TItem>> bind)
            => new BindScorer<TItem>(bind);

        private sealed class DelegateGenerator<TItem> : ISpatialGeneratorDefinition<TItem>, ISpatialGeneratorInstance<TItem>
        {
            private readonly Action<TickContext, IList<TItem>> _generate;
            public DelegateGenerator(Action<TickContext, IList<TItem>> generate) => _generate = generate ?? throw new ArgumentNullException(nameof(generate));
            public ISpatialGeneratorInstance<TItem> Bind(IBindContext context) => this;
            public void Generate(in TickContext tick, IList<TItem> output) => _generate(tick, output);
            public void Dispose() { }
        }

        private sealed class BindGenerator<TItem> : ISpatialGeneratorDefinition<TItem>
        {
            private readonly Func<IBindContext, ISpatialGeneratorInstance<TItem>> _bind;
            public BindGenerator(Func<IBindContext, ISpatialGeneratorInstance<TItem>> bind) => _bind = bind ?? throw new ArgumentNullException(nameof(bind));
            public ISpatialGeneratorInstance<TItem> Bind(IBindContext context) => _bind(context);
        }

        private sealed class DelegateFilter<TItem> : ISpatialFilterDefinition<TItem>, ISpatialFilterInstance<TItem>
        {
            private readonly Func<TItem, TickContext, bool> _pred;
            public DelegateFilter(Func<TItem, TickContext, bool> pred) => _pred = pred ?? throw new ArgumentNullException(nameof(pred));
            public ISpatialFilterInstance<TItem> Bind(IBindContext context) => this;
            public bool Passes(in TItem item, in TickContext tick) => _pred(item, tick);
            public void Dispose() { }
        }

        private sealed class BindFilter<TItem> : ISpatialFilterDefinition<TItem>
        {
            private readonly Func<IBindContext, ISpatialFilterInstance<TItem>> _bind;
            public BindFilter(Func<IBindContext, ISpatialFilterInstance<TItem>> bind) => _bind = bind ?? throw new ArgumentNullException(nameof(bind));
            public ISpatialFilterInstance<TItem> Bind(IBindContext context) => _bind(context);
        }

        private sealed class DelegateScorer<TItem> : ISpatialScorerDefinition<TItem>, ISpatialScorerInstance<TItem>
        {
            private readonly Func<TItem, TickContext, float> _score;
            public string Name { get; }
            public float Weight { get; }
            public DelegateScorer(float weight, Func<TItem, TickContext, float> score, string name)
                => (Weight, _score, Name) = (weight, score ?? throw new ArgumentNullException(nameof(score)), name);
            public ISpatialScorerInstance<TItem> Bind(IBindContext context) => this;
            public float Score(in TItem item, in TickContext tick) => _score(item, tick);
            public void Dispose() { }
        }

        private sealed class BindScorer<TItem> : ISpatialScorerDefinition<TItem>
        {
            private readonly Func<IBindContext, ISpatialScorerInstance<TItem>> _bind;
            public BindScorer(Func<IBindContext, ISpatialScorerInstance<TItem>> bind) => _bind = bind ?? throw new ArgumentNullException(nameof(bind));
            public ISpatialScorerInstance<TItem> Bind(IBindContext context) => _bind(context);
        }
    }

    public sealed class SpatialQueryModule : IAliveModule
    {
        public string ModuleId => "com.alive.spatialquery";
        public void Register(IAliveCatalogBuilder builder) { }
    }
}
