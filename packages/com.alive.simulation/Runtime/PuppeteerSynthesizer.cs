#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Alive.Simulation
{
    public readonly struct CurvePoint
    {
        public float X { get; }
        public float Y { get; }

        public CurvePoint(float x, float y)
        {
            X = x;
            Y = y;
        }

        public override string ToString() => $"({X.ToString("0.00", CultureInfo.InvariantCulture)}, {Y.ToString("0.00", CultureInfo.InvariantCulture)})";
    }

    /// <summary>
    /// Open, extensible predicate kind for synthesized FSM transitions (zero closed enums).
    /// </summary>
    public readonly struct ThresholdRuleKind : IEquatable<ThresholdRuleKind>
    {
        public static readonly ThresholdRuleKind GreaterOrEqual = new ThresholdRuleKind("rule.gte");
        public static readonly ThresholdRuleKind LessOrEqual = new ThresholdRuleKind("rule.lte");
        public static readonly ThresholdRuleKind BoolTrue = new ThresholdRuleKind("rule.bool_true");
        public static readonly ThresholdRuleKind BoolFalse = new ThresholdRuleKind("rule.bool_false");

        public string Value { get; }
        public bool IsValid => !string.IsNullOrEmpty(Value);

        public ThresholdRuleKind(string value) => Value = value ?? string.Empty;

        public bool Equals(ThresholdRuleKind other) => string.Equals(Value, other.Value, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is ThresholdRuleKind other && Equals(other);
        public override int GetHashCode() => Value == null ? 0 : StringComparer.Ordinal.GetHashCode(Value);
        public override string ToString() => Value ?? string.Empty;

        public static bool operator ==(ThresholdRuleKind left, ThresholdRuleKind right) => left.Equals(right);
        public static bool operator !=(ThresholdRuleKind left, ThresholdRuleKind right) => !left.Equals(right);
    }

    public sealed class FeatureDescriptor
    {
        public string FactId { get; }
        public string DisplayName { get; }
        public float MinValue { get; }
        public float MaxValue { get; }
        public bool IsBool { get; }

        public FeatureDescriptor(
            string factId,
            string displayName,
            float minValue = 0f,
            float maxValue = 1f,
            bool isBool = false)
        {
            if (string.IsNullOrWhiteSpace(factId))
            {
                throw new ArgumentException("FactId must not be empty.", nameof(factId));
            }

            FactId = factId;
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? factId : displayName;
            IsBool = isBool;
            MinValue = isBool ? 0f : minValue;
            MaxValue = isBool ? 1f : (maxValue <= minValue ? minValue + 1f : maxValue);
        }

        public float Normalize(float rawValue)
        {
            if (IsBool) return rawValue >= 0.5f ? 1f : 0f;
            float t = (rawValue - MinValue) / MathF.Max(0.0001f, MaxValue - MinValue);
            return t < 0f ? 0f : (t > 1f ? 1f : t);
        }
    }

    public readonly struct DemonstrationSample
    {
        public double TimestampSeconds { get; }
        public float[] FeatureValues { get; }
        public string ActionId { get; }

        public DemonstrationSample(double timestampSeconds, float[] featureValues, string actionId)
        {
            TimestampSeconds = timestampSeconds;
            FeatureValues = featureValues ?? throw new ArgumentNullException(nameof(featureValues));
            ActionId = actionId ?? throw new ArgumentNullException(nameof(actionId));
        }
    }

    /// <summary>
    /// Time-ordered demonstration log captured while a designer puppets an AI agent.
    /// </summary>
    public sealed class DemonstrationTrack
    {
        private readonly List<FeatureDescriptor> _features;
        private readonly List<DemonstrationSample> _samples = new List<DemonstrationSample>(256);
        private readonly List<string> _actionOrder = new List<string>(8);
        private readonly HashSet<string> _actionSet = new HashSet<string>(StringComparer.Ordinal);

        public IReadOnlyList<FeatureDescriptor> Features => _features;
        public IReadOnlyList<DemonstrationSample> Samples => _samples;
        public IReadOnlyList<string> ActionIds => _actionOrder;

        public DemonstrationTrack(IReadOnlyList<FeatureDescriptor> features)
        {
            if (features == null || features.Count == 0)
            {
                throw new ArgumentException("DemonstrationTrack requires at least one FeatureDescriptor.", nameof(features));
            }

            _features = new List<FeatureDescriptor>(features);
        }

        public void RecordSample(double timestampSeconds, float[] featureValues, string actionId)
        {
            if (featureValues == null || featureValues.Length != _features.Count)
            {
                throw new ArgumentException($"Expected {_features.Count} feature values.", nameof(featureValues));
            }

            if (string.IsNullOrWhiteSpace(actionId))
            {
                throw new ArgumentException("ActionId must not be empty.", nameof(actionId));
            }

            var copy = new float[featureValues.Length];
            Array.Copy(featureValues, copy, featureValues.Length);
            _samples.Add(new DemonstrationSample(timestampSeconds, copy, actionId));
            if (_actionSet.Add(actionId))
            {
                _actionOrder.Add(actionId);
            }
        }

        public void ClearSamples()
        {
            _samples.Clear();
            _actionOrder.Clear();
            _actionSet.Clear();
        }
    }

    /// <summary>
    /// Open behavior synthesizer seam converting a DemonstrationTrack into an inspectable,
    /// human-editable AI model (Utility curves, FSM thresholds, or custom user paradigms).
    /// </summary>
    public interface IBehaviorSynthesizer<out TResult>
    {
        string SynthesizerId { get; }
        TResult Synthesize(DemonstrationTrack track);
    }

    public sealed class SynthesizedConsideration
    {
        public FeatureDescriptor Feature { get; }
        public float Importance { get; }
        public CurvePoint[] CurvePoints { get; }
        public float BoolTrueScore { get; }
        public float BoolFalseScore { get; }

        public SynthesizedConsideration(
            FeatureDescriptor feature,
            float importance,
            CurvePoint[] curvePoints,
            float boolTrueScore = 1f,
            float boolFalseScore = 0f)
        {
            Feature = feature;
            Importance = importance;
            CurvePoints = curvePoints;
            BoolTrueScore = boolTrueScore;
            BoolFalseScore = boolFalseScore;
        }

        public float EvaluateRaw(float rawValue)
        {
            if (Feature.IsBool)
            {
                return rawValue >= 0.5f ? BoolTrueScore : BoolFalseScore;
            }

            float x = Feature.Normalize(rawValue);
            if (CurvePoints.Length == 0) return 0.5f;
            if (x <= CurvePoints[0].X) return CurvePoints[0].Y;
            for (int i = 1; i < CurvePoints.Length; i++)
            {
                if (x <= CurvePoints[i].X)
                {
                    float dx = MathF.Max(0.0001f, CurvePoints[i].X - CurvePoints[i - 1].X);
                    float t = (x - CurvePoints[i - 1].X) / dx;
                    return CurvePoints[i - 1].Y + (CurvePoints[i].Y - CurvePoints[i - 1].Y) * t;
                }
            }

            return CurvePoints[CurvePoints.Length - 1].Y;
        }
    }

    public sealed class SynthesizedUtilityOption
    {
        public string ActionId { get; }
        public float Weight { get; }
        public float InertiaBonus { get; }
        public double MinCommitSeconds { get; }
        public int SampleCount { get; }
        public double MedianHoldSeconds { get; }
        public IReadOnlyList<SynthesizedConsideration> Considerations { get; }

        public SynthesizedUtilityOption(
            string actionId,
            float weight,
            float inertiaBonus,
            double minCommitSeconds,
            int sampleCount,
            double medianHoldSeconds,
            IReadOnlyList<SynthesizedConsideration> considerations)
        {
            ActionId = actionId;
            Weight = weight;
            InertiaBonus = inertiaBonus;
            MinCommitSeconds = minCommitSeconds;
            SampleCount = sampleCount;
            MedianHoldSeconds = medianHoldSeconds;
            Considerations = considerations;
        }
    }

    public sealed class SynthesizedUtilityBlueprint
    {
        public IReadOnlyList<SynthesizedUtilityOption> Options { get; }
        public IReadOnlyList<string> DiscardedNoiseFeatures { get; }
        public double ReplayAccuracy { get; }
        public int SampleCount { get; }

        public SynthesizedUtilityBlueprint(
            IReadOnlyList<SynthesizedUtilityOption> options,
            IReadOnlyList<string> discardedNoiseFeatures,
            double replayAccuracy,
            int sampleCount)
        {
            Options = options;
            DiscardedNoiseFeatures = discardedNoiseFeatures;
            ReplayAccuracy = replayAccuracy;
            SampleCount = sampleCount;
        }
    }

    /// <summary>
    /// Transparent, zero-black-box Utility AI synthesizer:
    /// fits 5-point response curves from binned conditional likelihoods, discards low-separation noise features,
    /// derives InertiaBonus and MinCommitSeconds from observed hold durations, and validates Replay Accuracy.
    /// </summary>
    public sealed class UtilityCurveSynthesizer : IBehaviorSynthesizer<SynthesizedUtilityBlueprint>
    {
        public string SynthesizerId => "alive.sim.synthesizer.utility_curves";

        public int BinCount { get; set; } = 5;
        public float MinFeatureSeparation { get; set; } = 0.18f;
        public float MinCurveFloor { get; set; } = 0.04f;
        public float LaplaceSmoothing { get; set; } = 0.5f;

        public SynthesizedUtilityBlueprint Synthesize(DemonstrationTrack track)
        {
            if (track == null) throw new ArgumentNullException(nameof(track));
            if (track.Samples.Count == 0 || track.ActionIds.Count == 0)
            {
                return new SynthesizedUtilityBlueprint(
                    Array.Empty<SynthesizedUtilityOption>(),
                    Array.Empty<string>(),
                    0.0,
                    0);
            }

            int fCount = track.Features.Count;
            int aCount = track.ActionIds.Count;
            int bins = Math.Max(3, BinCount);
            var samples = track.Samples;

            var holdDurationsByAction = ComputeHoldDurations(track);
            var usedFeatureIndices = new HashSet<int>();
            var options = new List<SynthesizedUtilityOption>(aCount);

            for (int a = 0; a < aCount; a++)
            {
                string actionId = track.ActionIds[a];
                int actionSamples = 0;
                for (int s = 0; s < samples.Count; s++)
                {
                    if (string.Equals(samples[s].ActionId, actionId, StringComparison.Ordinal))
                    {
                        actionSamples++;
                    }
                }

                var considerations = new List<SynthesizedConsideration>(fCount);

                for (int f = 0; f < fCount; f++)
                {
                    var feat = track.Features[f];
                    if (feat.IsBool)
                    {
                        int tTot = 0, tPos = 0, fTot = 0, fPos = 0;
                        for (int s = 0; s < samples.Count; s++)
                        {
                            bool isTrue = samples[s].FeatureValues[f] >= 0.5f;
                            bool isAct = string.Equals(samples[s].ActionId, actionId, StringComparison.Ordinal);
                            if (isTrue) { tTot++; if (isAct) tPos++; }
                            else { fTot++; if (isAct) fPos++; }
                        }

                        float pTrue = (tPos + LaplaceSmoothing) / (tTot + 2f * LaplaceSmoothing);
                        float pFalse = (fPos + LaplaceSmoothing) / (fTot + 2f * LaplaceSmoothing);
                        float sep = MathF.Abs(pTrue - pFalse);

                        if (sep >= MinFeatureSeparation)
                        {
                            usedFeatureIndices.Add(f);
                            float tScore = Clamp(pTrue, MinCurveFloor, 1f);
                            float fScore = Clamp(pFalse, MinCurveFloor, 1f);
                            considerations.Add(new SynthesizedConsideration(
                                feat,
                                sep,
                                new[] { new CurvePoint(0f, fScore), new CurvePoint(1f, tScore) },
                                tScore,
                                fScore));
                        }
                    }
                    else
                    {
                        var binTotal = new float[bins];
                        var binPos = new float[bins];

                        for (int s = 0; s < samples.Count; s++)
                        {
                            float nx = feat.Normalize(samples[s].FeatureValues[f]);
                            int b = (int)MathF.Floor(nx * bins);
                            if (b >= bins) b = bins - 1;
                            if (b < 0) b = 0;

                            binTotal[b] += 1f;
                            if (string.Equals(samples[s].ActionId, actionId, StringComparison.Ordinal))
                            {
                                binPos[b] += 1f;
                            }
                        }

                        float prior = (actionSamples + LaplaceSmoothing) / (samples.Count + aCount * LaplaceSmoothing);
                        var probs = new float[bins];
                        float tvd = 0f;

                        for (int b = 0; b < bins; b++)
                        {
                            // Shrink sparsely-populated bins toward the action prior
                            float p = binTotal[b] > 0f
                                ? (binPos[b] + LaplaceSmoothing * prior) / (binTotal[b] + LaplaceSmoothing)
                                : prior;
                            probs[b] = p;
                            float binWeight = binTotal[b] / MathF.Max(1f, samples.Count);
                            tvd += binWeight * MathF.Abs(p - prior);
                        }

                        // Normalized weighted deviation (robust against small-bin random noise!)
                        float sep = tvd * 2.0f;
                        if (sep >= MinFeatureSeparation)
                        {
                            usedFeatureIndices.Add(f);
                            // Gentle 3-tap smoothing so curves look natural and clean for designers
                            var smoothed = new float[bins];
                            for (int b = 0; b < bins; b++)
                            {
                                float left = b > 0 ? probs[b - 1] : probs[b];
                                float right = b + 1 < bins ? probs[b + 1] : probs[b];
                                smoothed[b] = Clamp(left * 0.15f + probs[b] * 0.70f + right * 0.15f, MinCurveFloor, 1f);
                            }

                            var pts = new CurvePoint[bins];
                            for (int b = 0; b < bins; b++)
                            {
                                float x = bins == 1 ? 0.5f : b / (float)(bins - 1);
                                pts[b] = new CurvePoint(x, smoothed[b]);
                            }

                            considerations.Add(new SynthesizedConsideration(feat, sep, pts));
                        }
                    }
                }

                // Fallback: if all features were filtered for an action, keep the single highest-separation feature
                if (considerations.Count == 0)
                {
                    float prior = Clamp(actionSamples / (float)Math.Max(1, samples.Count), 0.1f, 0.9f);
                    var feat0 = track.Features[0];
                    considerations.Add(new SynthesizedConsideration(
                        feat0,
                        0.05f,
                        new[] { new CurvePoint(0f, prior), new CurvePoint(1f, prior) },
                        prior,
                        prior));
                }

                considerations.Sort((x, y) => y.Importance.CompareTo(x.Importance));

                double medianHold = holdDurationsByAction.TryGetValue(actionId, out var holds) && holds.Count > 0
                    ? ComputeMedian(holds)
                    : 0.5;
                float inertia = Clamp((float)(0.05 + Math.Min(0.18, medianHold * 0.03)), 0.05f, 0.22f);
                double minCommit = Math.Min(1.5, Math.Max(0.0, Math.Round(medianHold * 0.2, 2)));

                options.Add(new SynthesizedUtilityOption(
                    actionId,
                    weight: 1.0f,
                    inertiaBonus: MathF.Round(inertia, 2),
                    minCommitSeconds: minCommit,
                    sampleCount: actionSamples,
                    medianHoldSeconds: medianHold,
                    considerations: considerations));
            }

            var discarded = new List<string>();
            for (int f = 0; f < fCount; f++)
            {
                if (!usedFeatureIndices.Contains(f))
                {
                    discarded.Add(track.Features[f].DisplayName);
                }
            }

            double accuracy = EvaluateUtilityReplayAccuracy(track, options);
            return new SynthesizedUtilityBlueprint(options, discarded, accuracy, samples.Count);
        }

        private static double EvaluateUtilityReplayAccuracy(DemonstrationTrack track, List<SynthesizedUtilityOption> options)
        {
            if (track.Samples.Count == 0 || options.Count == 0) return 0.0;

            var featIndexById = new Dictionary<string, int>(track.Features.Count, StringComparer.Ordinal);
            for (int f = 0; f < track.Features.Count; f++) featIndexById[track.Features[f].FactId] = f;

            int correct = 0;
            for (int s = 0; s < track.Samples.Count; s++)
            {
                var sample = track.Samples[s];
                string bestAction = options[0].ActionId;
                float bestScore = float.NegativeInfinity;

                for (int o = 0; o < options.Count; o++)
                {
                    var opt = options[o];
                    float score = AggregateCompensatedMultiplicative(opt, sample.FeatureValues, featIndexById) * opt.Weight;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestAction = opt.ActionId;
                    }
                }

                if (string.Equals(bestAction, sample.ActionId, StringComparison.Ordinal))
                {
                    correct++;
                }
            }

            return (correct * 100.0) / track.Samples.Count;
        }

        private static float AggregateCompensatedMultiplicative(
            SynthesizedUtilityOption opt,
            float[] rawFeatures,
            Dictionary<string, int> featIndexById)
        {
            int count = opt.Considerations.Count;
            if (count == 0) return 0f;

            float product = 1f;
            for (int i = 0; i < count; i++)
            {
                var c = opt.Considerations[i];
                if (!featIndexById.TryGetValue(c.Feature.FactId, out int fi)) continue;
                float val = Clamp(c.EvaluateRaw(rawFeatures[fi]), 0f, 1f);
                if (val <= 0f) return 0f;
                product *= val;
            }

            if (count == 1) return product;
            float modFactor = 1f - (1f / count);
            float makeUp = (1f - product) * modFactor;
            return Clamp(product + makeUp * product, 0f, 1f);
        }

        private static Dictionary<string, List<double>> ComputeHoldDurations(DemonstrationTrack track)
        {
            var result = new Dictionary<string, List<double>>(StringComparer.Ordinal);
            var samples = track.Samples;
            if (samples.Count == 0) return result;

            string cur = samples[0].ActionId;
            double start = samples[0].TimestampSeconds;

            for (int i = 1; i < samples.Count; i++)
            {
                if (!string.Equals(samples[i].ActionId, cur, StringComparison.Ordinal))
                {
                    double dur = Math.Max(0.05, samples[i].TimestampSeconds - start);
                    if (!result.TryGetValue(cur, out var list))
                    {
                        list = new List<double>();
                        result[cur] = list;
                    }

                    list.Add(dur);
                    cur = samples[i].ActionId;
                    start = samples[i].TimestampSeconds;
                }
            }

            double lastDur = Math.Max(0.05, samples[samples.Count - 1].TimestampSeconds - start);
            if (!result.TryGetValue(cur, out var lastList))
            {
                lastList = new List<double>();
                result[cur] = lastList;
            }

            lastList.Add(lastDur);
            return result;
        }

        private static double ComputeMedian(List<double> values)
        {
            values.Sort();
            int mid = values.Count / 2;
            return values.Count % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) * 0.5;
        }

        private static float Clamp(float v, float lo, float hi) => v < lo ? lo : (v > hi ? hi : v);
    }

    public sealed class SynthesizedFsmTransition
    {
        public string FromState { get; }
        public string ToState { get; }
        public FeatureDescriptor Feature { get; }
        public ThresholdRuleKind RuleKind { get; }
        public float Threshold { get; }
        public double Confidence { get; }
        public int ObservedTransitions { get; }

        public SynthesizedFsmTransition(
            string fromState,
            string toState,
            FeatureDescriptor feature,
            ThresholdRuleKind ruleKind,
            float threshold,
            double confidence,
            int observedTransitions)
        {
            FromState = fromState;
            ToState = toState;
            Feature = feature;
            RuleKind = ruleKind;
            Threshold = threshold;
            Confidence = confidence;
            ObservedTransitions = observedTransitions;
        }

        public bool Matches(float rawValue)
        {
            if (RuleKind == ThresholdRuleKind.BoolTrue) return rawValue >= 0.5f;
            if (RuleKind == ThresholdRuleKind.BoolFalse) return rawValue < 0.5f;
            if (RuleKind == ThresholdRuleKind.GreaterOrEqual) return rawValue >= Threshold;
            if (RuleKind == ThresholdRuleKind.LessOrEqual) return rawValue <= Threshold;
            return false;
        }

        public string FormatRule()
        {
            if (RuleKind == ThresholdRuleKind.BoolTrue) return $"{Feature.DisplayName} == true";
            if (RuleKind == ThresholdRuleKind.BoolFalse) return $"{Feature.DisplayName} == false";
            string op = RuleKind == ThresholdRuleKind.GreaterOrEqual ? ">=" : "<=";
            return $"{Feature.DisplayName} {op} {Threshold.ToString("0.00", CultureInfo.InvariantCulture)}";
        }
    }

    public sealed class SynthesizedFsmBlueprint
    {
        public string InitialStateId { get; }
        public IReadOnlyList<string> States { get; }
        public IReadOnlyList<SynthesizedFsmTransition> Transitions { get; }
        public double ReplayAccuracy { get; }
        public int SampleCount { get; }

        public SynthesizedFsmBlueprint(
            string initialStateId,
            IReadOnlyList<string> states,
            IReadOnlyList<SynthesizedFsmTransition> transitions,
            double replayAccuracy,
            int sampleCount)
        {
            InitialStateId = initialStateId;
            States = states;
            Transitions = transitions;
            ReplayAccuracy = replayAccuracy;
            SampleCount = sampleCount;
        }
    }

    /// <summary>
    /// Transparent FSM threshold synthesizer:
    /// discovers observed A -> B transitions and finds the single cleanest 1-feature threshold split
    /// maximizing balanced accuracy between staying in A vs switching to B.
    /// </summary>
    public sealed class FsmThresholdSynthesizer : IBehaviorSynthesizer<SynthesizedFsmBlueprint>
    {
        public string SynthesizerId => "alive.sim.synthesizer.fsm_thresholds";

        public int MinObservedTransitions { get; set; } = 1;

        public SynthesizedFsmBlueprint Synthesize(DemonstrationTrack track)
        {
            if (track == null) throw new ArgumentNullException(nameof(track));
            if (track.Samples.Count == 0 || track.ActionIds.Count == 0)
            {
                return new SynthesizedFsmBlueprint(
                    string.Empty,
                    Array.Empty<string>(),
                    Array.Empty<SynthesizedFsmTransition>(),
                    0.0,
                    0);
            }

            var samples = track.Samples;
            string initialState = samples[0].ActionId;

            // Collect observed transitions A -> B and stay-in-A samples
            var transitionCounts = new Dictionary<(string From, string To), int>();
            var positiveSamplesByPair = new Dictionary<(string From, string To), List<int>>();
            var staySamplesByState = new Dictionary<string, List<int>>(StringComparer.Ordinal);

            for (int i = 0; i < samples.Count; i++)
            {
                string cur = samples[i].ActionId;
                if (i > 0)
                {
                    string prev = samples[i - 1].ActionId;
                    if (!string.Equals(prev, cur, StringComparison.Ordinal))
                    {
                        var pair = (prev, cur);
                        transitionCounts[pair] = transitionCounts.TryGetValue(pair, out int c) ? c + 1 : 1;
                        if (!positiveSamplesByPair.TryGetValue(pair, out var posList))
                        {
                            posList = new List<int>();
                            positiveSamplesByPair[pair] = posList;
                        }

                        posList.Add(i);
                        continue;
                    }
                }

                // If next sample switches away, don't count this boundary sample as pure stay
                if (i + 1 < samples.Count && !string.Equals(samples[i + 1].ActionId, cur, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!staySamplesByState.TryGetValue(cur, out var stayList))
                {
                    stayList = new List<int>();
                    staySamplesByState[cur] = stayList;
                }

                stayList.Add(i);
            }

            // Also include all samples belonging to target state B when scoring A -> B so the threshold generalizes smoothly
            var stateSamples = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (int i = 0; i < samples.Count; i++)
            {
                string act = samples[i].ActionId;
                if (!stateSamples.TryGetValue(act, out var list))
                {
                    list = new List<int>();
                    stateSamples[act] = list;
                }

                list.Add(i);
            }

            var synthesizedTransitions = new List<SynthesizedFsmTransition>();

            foreach (var kv in transitionCounts)
            {
                if (kv.Value < MinObservedTransitions) continue;
                string from = kv.Key.From;
                string to = kv.Key.To;

                var positives = new List<int>(positiveSamplesByPair[kv.Key]);
                if (stateSamples.TryGetValue(to, out var toAll))
                {
                    // Weight actual transition instants higher while including B's steady-state samples
                    for (int k = 0; k < toAll.Count; k++) positives.Add(toAll[k]);
                }

                var negatives = staySamplesByState.TryGetValue(from, out var stays)
                    ? stays
                    : (stateSamples.TryGetValue(from, out var fromAll) ? fromAll : new List<int>());

                var best = FindBestThresholdRule(track, positives, negatives, from, to, kv.Value);
                if (best != null)
                {
                    synthesizedTransitions.Add(best);
                }
            }

            synthesizedTransitions.Sort((a, b) =>
            {
                int cmp = string.Compare(a.FromState, b.FromState, StringComparison.Ordinal);
                return cmp != 0 ? cmp : b.Confidence.CompareTo(a.Confidence);
            });

            double replayAcc = EvaluateFsmReplayAccuracy(track, initialState, synthesizedTransitions);
            return new SynthesizedFsmBlueprint(initialState, track.ActionIds, synthesizedTransitions, replayAcc, samples.Count);
        }

        private static SynthesizedFsmTransition? FindBestThresholdRule(
            DemonstrationTrack track,
            List<int> posIndices,
            List<int> negIndices,
            string fromState,
            string toState,
            int observedCount)
        {
            if (posIndices.Count == 0 || track.Features.Count == 0) return null;

            var samples = track.Samples;
            FeatureDescriptor bestFeat = track.Features[0];
            ThresholdRuleKind bestRule = ThresholdRuleKind.GreaterOrEqual;
            float bestThreshold = 0.5f;
            double bestScore = -1.0;

            for (int f = 0; f < track.Features.Count; f++)
            {
                var feat = track.Features[f];
                if (feat.IsBool)
                {
                    EvaluateCandidate(samples, posIndices, negIndices, f, ThresholdRuleKind.BoolTrue, 0.5f, feat,
                        ref bestScore, ref bestFeat, ref bestRule, ref bestThreshold);
                    EvaluateCandidate(samples, posIndices, negIndices, f, ThresholdRuleKind.BoolFalse, 0.5f, feat,
                        ref bestScore, ref bestFeat, ref bestRule, ref bestThreshold);
                    continue;
                }

                // Collect sorted candidate midpoints
                var vals = new List<float>(posIndices.Count + negIndices.Count);
                for (int i = 0; i < posIndices.Count; i++) vals.Add(samples[posIndices[i]].FeatureValues[f]);
                for (int i = 0; i < negIndices.Count; i++) vals.Add(samples[negIndices[i]].FeatureValues[f]);
                vals.Sort();

                for (int i = 1; i < vals.Count; i++)
                {
                    if (MathF.Abs(vals[i] - vals[i - 1]) < 0.0005f) continue;
                    float mid = (vals[i - 1] + vals[i]) * 0.5f;
                    EvaluateCandidate(samples, posIndices, negIndices, f, ThresholdRuleKind.GreaterOrEqual, mid, feat,
                        ref bestScore, ref bestFeat, ref bestRule, ref bestThreshold);
                    EvaluateCandidate(samples, posIndices, negIndices, f, ThresholdRuleKind.LessOrEqual, mid, feat,
                        ref bestScore, ref bestFeat, ref bestRule, ref bestThreshold);
                }
            }

            if (bestScore < 0.0) return null;

            return new SynthesizedFsmTransition(
                fromState,
                toState,
                bestFeat,
                bestRule,
                MathF.Round(bestThreshold, 3),
                Math.Min(100.0, Math.Round(bestScore * 100.0, 1)),
                observedCount);
        }

        private static void EvaluateCandidate(
            IReadOnlyList<DemonstrationSample> samples,
            List<int> posIndices,
            List<int> negIndices,
            int featureIdx,
            ThresholdRuleKind rule,
            float threshold,
            FeatureDescriptor feat,
            ref double bestScore,
            ref FeatureDescriptor bestFeat,
            ref ThresholdRuleKind bestRule,
            ref float bestThreshold)
        {
            int tp = 0;
            double posSum = 0.0;
            for (int i = 0; i < posIndices.Count; i++)
            {
                float v = samples[posIndices[i]].FeatureValues[featureIdx];
                posSum += v;
                if (MatchesRule(v, rule, threshold)) tp++;
            }

            int tn = 0;
            double negSum = 0.0;
            for (int i = 0; i < negIndices.Count; i++)
            {
                float v = samples[negIndices[i]].FeatureValues[featureIdx];
                negSum += v;
                if (!MatchesRule(v, rule, threshold)) tn++;
            }

            double tpr = posIndices.Count > 0 ? tp / (double)posIndices.Count : 1.0;
            double tnr = negIndices.Count > 0 ? tn / (double)negIndices.Count : 1.0;
            double posMean = posIndices.Count > 0 ? posSum / posIndices.Count : 0.0;
            double negMean = negIndices.Count > 0 ? negSum / negIndices.Count : 0.0;
            double normRange = Math.Max(0.0001, feat.MaxValue - feat.MinValue);
            double normGap = Math.Min(1.0, Math.Abs(posMean - negMean) / normRange);

            // Balanced accuracy + normalized separation-margin tie-breaker so wide, stable splits win over tiny incidental gaps
            double score = 0.45 * tpr + 0.55 * tnr + 0.02 * normGap;

            if (score > bestScore)
            {
                bestScore = score;
                bestFeat = feat;
                bestRule = rule;
                bestThreshold = threshold;
            }
        }

        private static bool MatchesRule(float v, ThresholdRuleKind rule, float t)
        {
            if (rule == ThresholdRuleKind.BoolTrue) return v >= 0.5f;
            if (rule == ThresholdRuleKind.BoolFalse) return v < 0.5f;
            if (rule == ThresholdRuleKind.GreaterOrEqual) return v >= t;
            return v <= t;
        }

        private static double EvaluateFsmReplayAccuracy(
            DemonstrationTrack track,
            string initialState,
            List<SynthesizedFsmTransition> transitions)
        {
            if (track.Samples.Count == 0) return 0.0;

            var featIdx = new Dictionary<string, int>(track.Features.Count, StringComparer.Ordinal);
            for (int f = 0; f < track.Features.Count; f++) featIdx[track.Features[f].FactId] = f;

            string currentState = initialState;
            int correct = 0;

            for (int s = 0; s < track.Samples.Count; s++)
            {
                var sample = track.Samples[s];
                for (int t = 0; t < transitions.Count; t++)
                {
                    var tr = transitions[t];
                    if (!string.Equals(tr.FromState, currentState, StringComparison.Ordinal)) continue;
                    if (!featIdx.TryGetValue(tr.Feature.FactId, out int fi)) continue;
                    if (tr.Matches(sample.FeatureValues[fi]))
                    {
                        currentState = tr.ToState;
                        break;
                    }
                }

                if (string.Equals(currentState, sample.ActionId, StringComparison.Ordinal))
                {
                    correct++;
                }
            }

            return (correct * 100.0) / track.Samples.Count;
        }
    }
}
