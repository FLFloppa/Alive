#nullable enable
using System;
using Alive.Core;
using R3;

namespace Alive.FSM
{
    public readonly struct StateId : IEquatable<StateId>
    {
        public string Value { get; }
        public bool IsValid => !string.IsNullOrEmpty(Value);

        public StateId(string value) => Value = value ?? string.Empty;

        public bool Equals(StateId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is StateId other && Equals(other);
        public override int GetHashCode() => Value == null ? 0 : StringComparer.Ordinal.GetHashCode(Value);
        public override string ToString() => Value ?? string.Empty;

        public static bool operator ==(StateId left, StateId right) => left.Equals(right);
        public static bool operator !=(StateId left, StateId right) => !left.Equals(right);
        public static implicit operator StateId(string value) => new StateId(value);
    }

    public enum FsmInterruptMode : byte
    {
        SoftStop = 0,
        ForceAbort = 1
    }

    public interface ITransitionTriggerDefinition
    {
        string Description { get; }
        ITransitionTriggerInstance Bind(IBindContext context);
    }

    public interface ITransitionTriggerInstance : IDisposable
    {
        bool IsTriggered(in TickContext tick, bool stateCompleted, ActivityOutcome stateOutcome);
        void OnStateEntered();
    }

    /// <summary>
    /// Optional diagnostic seam allowing FSM transition triggers to report why they have not fired yet.
    /// </summary>
    public interface ITransitionTriggerExplainer
    {
        string? RelatedFactId { get; }
        string DescribeNotTriggered(in ExplainContext context, bool stateCompleted, ActivityOutcome stateOutcome);
    }

    public sealed class FactTransitionTrigger<T> : ITransitionTriggerDefinition
    {
        private readonly FactKey<T> _key;
        private readonly Func<T, bool> _predicate;
        private readonly ScopeLookup _lookup;
        private readonly bool _resultWhenMissing;

        public string Description { get; }

        public FactTransitionTrigger(
            FactKey<T> key,
            Func<T, bool> predicate,
            ScopeLookup lookup = ScopeLookup.SelfOrAncestors,
            bool resultWhenMissing = false,
            string? description = null)
        {
            _key = key ?? throw new ArgumentNullException(nameof(key));
            _predicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
            _lookup = lookup;
            _resultWhenMissing = resultWhenMissing;
            Description = description ?? $"fact:{key.Id}";
        }

        public ITransitionTriggerInstance Bind(IBindContext context)
            => new Instance(_key.Id, context.Knowledge.BindRead(_key, _lookup), _predicate, _resultWhenMissing);

        private sealed class Instance : ITransitionTriggerInstance, ITransitionTriggerExplainer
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

            public bool IsTriggered(in TickContext tick, bool stateCompleted, ActivityOutcome stateOutcome)
                => _reader.TryGet(out var value) ? _predicate(value) : _resultWhenMissing;

            public string DescribeNotTriggered(in ExplainContext context, bool stateCompleted, ActivityOutcome stateOutcome)
            {
                string valText = _reader.TryGet(out var value) ? (value?.ToString() ?? "null") : "<missing>";
                return $"Fact '{_factId}' = {valText} did not satisfy transition predicate";
            }

            public void OnStateEntered() { }
            public void Dispose() { }
        }
    }

    public sealed class SignalTransitionTrigger<T> : ITransitionTriggerDefinition
    {
        private readonly SignalKey<T> _signalKey;
        private readonly Func<T, bool>? _filter;

        public string Description { get; }

        public SignalTransitionTrigger(SignalKey<T> signalKey, Func<T, bool>? filter = null, string? description = null)
        {
            _signalKey = signalKey ?? throw new ArgumentNullException(nameof(signalKey));
            _filter = filter;
            Description = description ?? $"signal:{signalKey.Id}";
        }

        public ITransitionTriggerInstance Bind(IBindContext context)
            => new Instance(_signalKey.Id, context.Signals, _signalKey, _filter);

        private sealed class Instance : ITransitionTriggerInstance, ITransitionTriggerExplainer
        {
            private readonly string _signalId;
            private readonly IDisposable _subscription;
            private readonly Func<T, bool>? _filter;
            private bool _latched;

            public string? RelatedFactId => null;

            public Instance(string signalId, ISignalBus signals, SignalKey<T> key, Func<T, bool>? filter)
            {
                _signalId = signalId;
                _filter = filter;
                _subscription = signals.Observe(key).Subscribe(OnSignal);
            }

            private void OnSignal(T payload)
            {
                if (_filter == null || _filter(payload))
                {
                    _latched = true;
                }
            }

            public bool IsTriggered(in TickContext tick, bool stateCompleted, ActivityOutcome stateOutcome)
                => _latched;

            public string DescribeNotTriggered(in ExplainContext context, bool stateCompleted, ActivityOutcome stateOutcome)
                => $"Signal '{_signalId}' has not been received in the current state";

            public void OnStateEntered() => _latched = false;
            public void Dispose() => _subscription.Dispose();
        }
    }

    public sealed class CompletionTransitionTrigger : ITransitionTriggerDefinition
    {
        private readonly CompletionKind? _requiredKind;
        private readonly OutcomeTag _requiredTag;

        public string Description { get; }

        public CompletionTransitionTrigger(
            CompletionKind? requiredKind = null,
            OutcomeTag requiredTag = default,
            string? description = null)
        {
            _requiredKind = requiredKind;
            _requiredTag = requiredTag;
            Description = description ?? (requiredKind.HasValue ? $"completed:{requiredKind.Value}" : "completed:any");
        }

        public ITransitionTriggerInstance Bind(IBindContext context)
            => new Instance(_requiredKind, _requiredTag);

        private sealed class Instance : ITransitionTriggerInstance
        {
            private readonly CompletionKind? _requiredKind;
            private readonly OutcomeTag _requiredTag;

            public Instance(CompletionKind? requiredKind, OutcomeTag requiredTag)
                => (_requiredKind, _requiredTag) = (requiredKind, requiredTag);

            public bool IsTriggered(in TickContext tick, bool stateCompleted, ActivityOutcome stateOutcome)
            {
                if (!stateCompleted)
                {
                    return false;
                }

                if (_requiredKind.HasValue && stateOutcome.Kind != _requiredKind.Value)
                {
                    return false;
                }

                if (_requiredTag.IsSet && !stateOutcome.Tag.Equals(_requiredTag))
                {
                    return false;
                }

                return true;
            }

            public void OnStateEntered() { }
            public void Dispose() { }
        }
    }

    public sealed class DelegateTransitionTrigger : ITransitionTriggerDefinition
    {
        private readonly Func<TickContext, bool> _predicate;
        public string Description { get; }

        public DelegateTransitionTrigger(Func<TickContext, bool> predicate, string? description = null)
        {
            _predicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
            Description = description ?? "delegate";
        }

        public ITransitionTriggerInstance Bind(IBindContext context) => new Instance(_predicate);

        private sealed class Instance : ITransitionTriggerInstance
        {
            private readonly Func<TickContext, bool> _predicate;
            public Instance(Func<TickContext, bool> predicate) => _predicate = predicate;
            public bool IsTriggered(in TickContext tick, bool stateCompleted, ActivityOutcome stateOutcome)
                => _predicate(tick);
            public void OnStateEntered() { }
            public void Dispose() { }
        }
    }

    public sealed class FsmTransitionTracePayload : ITracePayload
    {
        public string EventKind => "fsm.transition";
        public StateId FromState { get; }
        public StateId ToState { get; }
        public string Trigger { get; }
        public FsmInterruptMode InterruptMode { get; }

        public FsmTransitionTracePayload(
            StateId fromState,
            StateId toState,
            string trigger,
            FsmInterruptMode interruptMode)
        {
            FromState = fromState;
            ToState = toState;
            Trigger = trigger;
            InterruptMode = interruptMode;
        }
    }
}
