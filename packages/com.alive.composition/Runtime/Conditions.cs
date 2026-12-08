#nullable enable
using System;
using Alive.Core;

namespace Alive.Composition
{
    /// <summary>
    /// Immutable condition blueprint bound once during Bind Phase.
    /// </summary>
    public interface IConditionDefinition
    {
        IConditionInstance Bind(IBindContext context);
    }

    /// <summary>
    /// Bound zero-allocation condition evaluator.
    /// </summary>
    public interface IConditionInstance : IDisposable
    {
        bool Evaluate(in TickContext tick);
    }

    /// <summary>
    /// Optional diagnostic seam allowing condition instances to describe why they evaluated false.
    /// </summary>
    public interface IDescribableCondition
    {
        string? RelatedFactId { get; }
        string DescribeFailure(in ExplainContext context);
    }

    public sealed class AlwaysTrueConditionDefinition : IConditionDefinition
    {
        public static readonly AlwaysTrueConditionDefinition Instance = new AlwaysTrueConditionDefinition();
        private static readonly IConditionInstance BoundInstance = new AlwaysTrueInstance();

        private AlwaysTrueConditionDefinition() { }
        public IConditionInstance Bind(IBindContext context) => BoundInstance;

        private sealed class AlwaysTrueInstance : IConditionInstance
        {
            public bool Evaluate(in TickContext tick) => true;
            public void Dispose() { }
        }
    }

    public sealed class FactConditionDefinition<T> : IConditionDefinition
    {
        private readonly FactKey<T> _key;
        private readonly Func<T, bool> _predicate;
        private readonly ScopeLookup _lookup;
        private readonly bool _resultWhenMissing;

        public FactConditionDefinition(
            FactKey<T> key,
            Func<T, bool> predicate,
            ScopeLookup lookup = ScopeLookup.SelfOrAncestors,
            bool resultWhenMissing = false)
        {
            _key = key ?? throw new ArgumentNullException(nameof(key));
            _predicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
            _lookup = lookup;
            _resultWhenMissing = resultWhenMissing;
        }

        public IConditionInstance Bind(IBindContext context)
        {
            var reader = context.Knowledge.BindRead(_key, _lookup);
            return new Instance(_key.Id, reader, _predicate, _resultWhenMissing);
        }

        private sealed class Instance : IConditionInstance, IDescribableCondition
        {
            private readonly string _factId;
            private readonly FactReader<T> _reader;
            private readonly Func<T, bool> _predicate;
            private readonly bool _resultWhenMissing;

            public string? RelatedFactId => _factId;

            public Instance(string factId, FactReader<T> reader, Func<T, bool> predicate, bool resultWhenMissing)
            {
                _factId = factId;
                _reader = reader;
                _predicate = predicate;
                _resultWhenMissing = resultWhenMissing;
            }

            public bool Evaluate(in TickContext tick)
                => _reader.TryGet(out var value) ? _predicate(value) : _resultWhenMissing;

            public string DescribeFailure(in ExplainContext context)
            {
                string valText = _reader.TryGet(out var value) ? (value?.ToString() ?? "null") : "<missing>";
                return $"Fact '{_factId}' = {valText} (predicate returned false)";
            }

            public void Dispose() { }
        }
    }

    public sealed class FactPresentConditionDefinition<T> : IConditionDefinition
    {
        private readonly FactKey<T> _key;
        private readonly ScopeLookup _lookup;

        public FactPresentConditionDefinition(FactKey<T> key, ScopeLookup lookup = ScopeLookup.SelfOrAncestors)
        {
            _key = key ?? throw new ArgumentNullException(nameof(key));
            _lookup = lookup;
        }

        public IConditionInstance Bind(IBindContext context)
            => new Instance(_key.Id, context.Knowledge.BindRead(_key, _lookup));

        private sealed class Instance : IConditionInstance, IDescribableCondition
        {
            private readonly string _factId;
            private readonly FactReader<T> _reader;
            public string? RelatedFactId => _factId;
            public Instance(string factId, FactReader<T> reader) => (_factId, _reader) = (factId, reader);
            public bool Evaluate(in TickContext tick) => _reader.HasValue;
            public string DescribeFailure(in ExplainContext context) => $"Required fact '{_factId}' is missing";
            public void Dispose() { }
        }
    }

    public sealed class DelegateConditionDefinition : IConditionDefinition
    {
        private readonly Func<TickContext, bool> _predicate;

        public DelegateConditionDefinition(Func<TickContext, bool> predicate)
        {
            _predicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
        }

        public IConditionInstance Bind(IBindContext context) => new Instance(_predicate);

        private sealed class Instance : IConditionInstance
        {
            private readonly Func<TickContext, bool> _predicate;
            public Instance(Func<TickContext, bool> predicate) => _predicate = predicate;
            public bool Evaluate(in TickContext tick) => _predicate(tick);
            public void Dispose() { }
        }
    }

    public sealed class NotConditionDefinition : IConditionDefinition
    {
        private readonly IConditionDefinition _inner;
        public NotConditionDefinition(IConditionDefinition inner)
            => _inner = inner ?? throw new ArgumentNullException(nameof(inner));

        public IConditionInstance Bind(IBindContext context) => new Instance(_inner.Bind(context));

        private sealed class Instance : IConditionInstance
        {
            private readonly IConditionInstance _inner;
            public Instance(IConditionInstance inner) => _inner = inner;
            public bool Evaluate(in TickContext tick) => !_inner.Evaluate(in tick);
            public void Dispose() => _inner.Dispose();
        }
    }

    public sealed class AllConditionsDefinition : IConditionDefinition
    {
        private readonly IConditionDefinition[] _conditions;

        public AllConditionsDefinition(params IConditionDefinition[] conditions)
        {
            _conditions = conditions ?? throw new ArgumentNullException(nameof(conditions));
        }

        public IConditionInstance Bind(IBindContext context)
        {
            var bound = new IConditionInstance[_conditions.Length];
            for (int i = 0; i < _conditions.Length; i++)
            {
                bound[i] = _conditions[i].Bind(context);
            }

            return new Instance(bound);
        }

        private sealed class Instance : IConditionInstance
        {
            private readonly IConditionInstance[] _conditions;
            public Instance(IConditionInstance[] conditions) => _conditions = conditions;

            public bool Evaluate(in TickContext tick)
            {
                for (int i = 0; i < _conditions.Length; i++)
                {
                    if (!_conditions[i].Evaluate(in tick))
                    {
                        return false;
                    }
                }

                return true;
            }

            public void Dispose()
            {
                for (int i = 0; i < _conditions.Length; i++)
                {
                    _conditions[i].Dispose();
                }
            }
        }
    }

    public sealed class AnyConditionDefinition : IConditionDefinition
    {
        private readonly IConditionDefinition[] _conditions;

        public AnyConditionDefinition(params IConditionDefinition[] conditions)
        {
            _conditions = conditions ?? throw new ArgumentNullException(nameof(conditions));
        }

        public IConditionInstance Bind(IBindContext context)
        {
            var bound = new IConditionInstance[_conditions.Length];
            for (int i = 0; i < _conditions.Length; i++)
            {
                bound[i] = _conditions[i].Bind(context);
            }

            return new Instance(bound);
        }

        private sealed class Instance : IConditionInstance
        {
            private readonly IConditionInstance[] _conditions;
            public Instance(IConditionInstance[] conditions) => _conditions = conditions;

            public bool Evaluate(in TickContext tick)
            {
                for (int i = 0; i < _conditions.Length; i++)
                {
                    if (_conditions[i].Evaluate(in tick))
                    {
                        return true;
                    }
                }

                return false;
            }

            public void Dispose()
            {
                for (int i = 0; i < _conditions.Length; i++)
                {
                    _conditions[i].Dispose();
                }
            }
        }
    }

    public static class Conditions
    {
        public static IConditionDefinition Always() => AlwaysTrueConditionDefinition.Instance;

        public static IConditionDefinition Fact<T>(
            FactKey<T> key,
            Func<T, bool> predicate,
            ScopeLookup lookup = ScopeLookup.SelfOrAncestors,
            bool resultWhenMissing = false)
            => new FactConditionDefinition<T>(key, predicate, lookup, resultWhenMissing);

        public static IConditionDefinition FactTrue(
            FactKey<bool> key,
            ScopeLookup lookup = ScopeLookup.SelfOrAncestors)
            => new FactConditionDefinition<bool>(key, static v => v, lookup, resultWhenMissing: false);

        public static IConditionDefinition FactPresent<T>(
            FactKey<T> key,
            ScopeLookup lookup = ScopeLookup.SelfOrAncestors)
            => new FactPresentConditionDefinition<T>(key, lookup);

        public static IConditionDefinition When(Func<TickContext, bool> predicate)
            => new DelegateConditionDefinition(predicate);

        public static IConditionDefinition When(Func<bool> predicate)
            => new DelegateConditionDefinition(_ => predicate());

        public static IConditionDefinition Not(IConditionDefinition inner)
            => new NotConditionDefinition(inner);

        public static IConditionDefinition All(params IConditionDefinition[] conditions)
            => new AllConditionsDefinition(conditions);

        public static IConditionDefinition Any(params IConditionDefinition[] conditions)
            => new AnyConditionDefinition(conditions);
    }
}
