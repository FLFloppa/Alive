#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;

namespace Alive.Utility
{
    public interface IResponseCurve
    {
        float Evaluate(float normalizedInput);
    }

    public static class ResponseCurves
    {
        public static IResponseCurve Linear(float slope = 1f, float offset = 0f)
            => new LinearCurve(slope, offset);

        public static IResponseCurve InverseLinear()
            => new LinearCurve(-1f, 1f);

        public static IResponseCurve Polynomial(float exponent, float slope = 1f, float shiftX = 0f, float shiftY = 0f)
            => new PolynomialCurve(exponent, slope, shiftX, shiftY);

        public static IResponseCurve Logistic(float steepness = 10f, float midpoint = 0.5f)
            => new LogisticCurve(steepness, midpoint);

        public static IResponseCurve Step(float threshold, float belowValue = 0f, float aboveOrEqualValue = 1f)
            => new StepCurve(threshold, belowValue, aboveOrEqualValue);

        public static IResponseCurve Constant(float value)
            => new ConstantCurve(value);

        public static IResponseCurve Custom(Func<float, float> func)
            => new DelegateCurve(func);

        internal static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);

        private sealed class LinearCurve : IResponseCurve
        {
            private readonly float _slope;
            private readonly float _offset;
            public LinearCurve(float slope, float offset) => (_slope, _offset) = (slope, offset);
            public float Evaluate(float x) => Clamp01(_slope * Clamp01(x) + _offset);
        }

        private sealed class PolynomialCurve : IResponseCurve
        {
            private readonly float _exp;
            private readonly float _slope;
            private readonly float _shiftX;
            private readonly float _shiftY;

            public PolynomialCurve(float exp, float slope, float shiftX, float shiftY)
                => (_exp, _slope, _shiftX, _shiftY) = (exp, slope, shiftX, shiftY);

            public float Evaluate(float x)
            {
                float nx = Clamp01(x) - _shiftX;
                float val = _slope * MathF.Pow(MathF.Max(0f, nx), _exp) + _shiftY;
                return Clamp01(val);
            }
        }

        private sealed class LogisticCurve : IResponseCurve
        {
            private readonly float _k;
            private readonly float _mid;
            public LogisticCurve(float k, float mid) => (_k, _mid) = (k, mid);
            public float Evaluate(float x)
            {
                float raw = 1f / (1f + MathF.Exp(-_k * (Clamp01(x) - _mid)));
                return Clamp01(raw);
            }
        }

        private sealed class StepCurve : IResponseCurve
        {
            private readonly float _threshold;
            private readonly float _below;
            private readonly float _above;
            public StepCurve(float threshold, float below, float above)
                => (_threshold, _below, _above) = (threshold, Clamp01(below), Clamp01(above));
            public float Evaluate(float x) => x >= _threshold ? _above : _below;
        }

        private sealed class ConstantCurve : IResponseCurve
        {
            private readonly float _value;
            public ConstantCurve(float value) => _value = Clamp01(value);
            public float Evaluate(float x) => _value;
        }

        private sealed class DelegateCurve : IResponseCurve
        {
            private readonly Func<float, float> _func;
            public DelegateCurve(Func<float, float> func) => _func = func ?? throw new ArgumentNullException(nameof(func));
            public float Evaluate(float x) => Clamp01(_func(Clamp01(x)));
        }
    }

    public interface IConsiderationDefinition
    {
        string Name { get; }
        IConsiderationInstance Bind(IBindContext context);
    }

    public interface IConsiderationInstance : IDisposable
    {
        string Name { get; }
        float Score(in TickContext tick);
    }

    /// <summary>
    /// Optional metadata seam for considerations backed by a typed Knowledge Scope fact.
    /// Allows "Why Not?" explainers and What-If scrubbers to surface the exact fact key.
    /// </summary>
    public interface IFactReferencingConsideration
    {
        string FactId { get; }
    }

    public sealed class ConstantConsideration : IConsiderationDefinition
    {
        public string Name { get; }
        private readonly float _score;

        public ConstantConsideration(float score, string? name = null)
        {
            _score = ResponseCurves.Clamp01(score);
            Name = name ?? $"const({_score:F2})";
        }

        public IConsiderationInstance Bind(IBindContext context) => new Instance(Name, _score);

        private sealed class Instance : IConsiderationInstance
        {
            public string Name { get; }
            private readonly float _score;
            public Instance(string name, float score) => (Name, _score) = (name, score);
            public float Score(in TickContext tick) => _score;
            public void Dispose() { }
        }
    }

    public sealed class FactConsideration<T> : IConsiderationDefinition, IFactReferencingConsideration
    {
        public string Name { get; }
        public string FactId => _key.Id;
        private readonly FactKey<T> _key;
        private readonly Func<T, float> _normalizer;
        private readonly IResponseCurve _curve;
        private readonly ScopeLookup _lookup;
        private readonly float _missingValue;

        public FactConsideration(
            FactKey<T> key,
            Func<T, float> normalizer,
            IResponseCurve? curve = null,
            float missingValue = 0f,
            ScopeLookup lookup = ScopeLookup.SelfOrAncestors,
            string? name = null)
        {
            _key = key ?? throw new ArgumentNullException(nameof(key));
            _normalizer = normalizer ?? throw new ArgumentNullException(nameof(normalizer));
            _curve = curve ?? ResponseCurves.Linear();
            _missingValue = ResponseCurves.Clamp01(missingValue);
            _lookup = lookup;
            Name = name ?? $"fact:{key.Id}";
        }

        public IConsiderationInstance Bind(IBindContext context)
            => new Instance(Name, _key.Id, context.Knowledge.BindRead(_key, _lookup), _normalizer, _curve, _missingValue);

        private sealed class Instance : IConsiderationInstance, IFactReferencingConsideration
        {
            public string Name { get; }
            public string FactId { get; }
            private readonly FactReader<T> _reader;
            private readonly Func<T, float> _normalizer;
            private readonly IResponseCurve _curve;
            private readonly float _missingValue;

            public Instance(
                string name,
                string factId,
                FactReader<T> reader,
                Func<T, float> normalizer,
                IResponseCurve curve,
                float missingValue)
            {
                Name = name;
                FactId = factId;
                _reader = reader;
                _normalizer = normalizer;
                _curve = curve;
                _missingValue = missingValue;
            }

            public float Score(in TickContext tick)
            {
                if (!_reader.TryGet(out var value))
                {
                    return _missingValue;
                }

                return _curve.Evaluate(_normalizer(value));
            }

            public void Dispose() { }
        }
    }

    public interface IScoreAggregator
    {
        float Aggregate(ReadOnlySpan<float> scores);
    }

    /// <summary>
    /// Dave Mark's compensated multiplicative score aggregator:
    /// prevents adding more considerations from artificially crushing the combined score,
    /// while preserving strict zero-veto behavior (any 0 consideration yields 0).
    /// </summary>
    public sealed class CompensatedMultiplicativeAggregator : IScoreAggregator
    {
        public static readonly CompensatedMultiplicativeAggregator Instance = new CompensatedMultiplicativeAggregator();

        public float Aggregate(ReadOnlySpan<float> scores)
        {
            if (scores.Length == 0)
            {
                return 0f;
            }

            float product = 1f;
            for (int i = 0; i < scores.Length; i++)
            {
                float s = ResponseCurves.Clamp01(scores[i]);
                if (s <= 0f)
                {
                    return 0f;
                }

                product *= s;
            }

            if (scores.Length == 1)
            {
                return product;
            }

            float modificationFactor = 1f - (1f / scores.Length);
            float makeUpValue = (1f - product) * modificationFactor;
            return ResponseCurves.Clamp01(product + (makeUpValue * product));
        }
    }

    public sealed class AverageScoreAggregator : IScoreAggregator
    {
        public static readonly AverageScoreAggregator Instance = new AverageScoreAggregator();

        public float Aggregate(ReadOnlySpan<float> scores)
        {
            if (scores.Length == 0) return 0f;
            float sum = 0f;
            for (int i = 0; i < scores.Length; i++) sum += ResponseCurves.Clamp01(scores[i]);
            return sum / scores.Length;
        }
    }

    public sealed class MinScoreAggregator : IScoreAggregator
    {
        public static readonly MinScoreAggregator Instance = new MinScoreAggregator();

        public float Aggregate(ReadOnlySpan<float> scores)
        {
            if (scores.Length == 0) return 0f;
            float min = 1f;
            for (int i = 0; i < scores.Length; i++)
            {
                float s = ResponseCurves.Clamp01(scores[i]);
                if (s < min) min = s;
            }

            return min;
        }
    }

    public sealed class UtilityOptionScoreSnapshot
    {
        public string OptionId { get; }
        public float RawScore { get; }
        public float EffectiveScore { get; }
        public bool OnCooldown { get; }
        public IReadOnlyList<(string Name, float Score)> Considerations { get; }

        public UtilityOptionScoreSnapshot(
            string optionId,
            float rawScore,
            float effectiveScore,
            bool onCooldown,
            IReadOnlyList<(string Name, float Score)> considerations)
        {
            OptionId = optionId;
            RawScore = rawScore;
            EffectiveScore = effectiveScore;
            OnCooldown = onCooldown;
            Considerations = considerations;
        }
    }

    public sealed class UtilityEvaluationTracePayload : ITracePayload
    {
        public string EventKind => "utility.evaluation";
        public string SelectedOptionId { get; }
        public string PreviousOptionId { get; }
        public IReadOnlyList<UtilityOptionScoreSnapshot> Options { get; }

        public UtilityEvaluationTracePayload(
            string selectedOptionId,
            string previousOptionId,
            IReadOnlyList<UtilityOptionScoreSnapshot> options)
        {
            SelectedOptionId = selectedOptionId;
            PreviousOptionId = previousOptionId;
            Options = options;
        }
    }
}
