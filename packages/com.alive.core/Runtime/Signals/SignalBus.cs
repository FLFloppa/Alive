#nullable enable
using System;
using System.Collections.Generic;
using R3;

namespace Alive.Core
{
    public interface ISignalKey
    {
        string Id { get; }
        Type PayloadType { get; }
    }

    /// <summary>
    /// Immutable typed descriptor for an instantaneous Signal impulse.
    /// </summary>
    public sealed class SignalKey<T> : ISignalKey, IEquatable<SignalKey<T>>
    {
        public string Id { get; }
        public Type PayloadType => typeof(T);

        public SignalKey(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new ArgumentException("SignalKey id must not be null or whitespace.", nameof(id));
            }

            Id = id;
        }

        public bool Equals(SignalKey<T>? other)
            => other != null && string.Equals(Id, other.Id, StringComparison.Ordinal);

        public override bool Equals(object? obj) => obj is SignalKey<T> other && Equals(other);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Id);
        public override string ToString() => $"{Id}<{typeof(T).Name}>";
    }

    /// <summary>
    /// Typed instantaneous event bus backed by R3.
    /// </summary>
    public interface ISignalBus : IDisposable
    {
        void Publish<T>(SignalKey<T> key, in T payload);
        Observable<T> Observe<T>(SignalKey<T> key);
    }

    public sealed class SignalBus : ISignalBus
    {
        private readonly Dictionary<string, ISignalChannel> _channels = new Dictionary<string, ISignalChannel>(StringComparer.Ordinal);
        private readonly List<Action> _wakeListeners = new List<Action>();
        private bool _disposed;

        internal IDisposable RegisterWakeListener(Action listener)
        {
            _wakeListeners.Add(listener);
            return new WakeUnsubscribe(this, listener);
        }

        public void Publish<T>(SignalKey<T> key, in T payload)
        {
            if (key == null)
            {
                throw new ArgumentNullException(nameof(key));
            }

            if (_disposed)
            {
                return;
            }

            if (_channels.TryGetValue(key.Id, out var raw))
            {
                var typed = EnsureChannelType<T>(raw, key);
                typed.Publish(in payload);
            }

            for (int i = 0; i < _wakeListeners.Count; i++)
            {
                _wakeListeners[i]();
            }
        }

        public Observable<T> Observe<T>(SignalKey<T> key)
        {
            if (key == null)
            {
                throw new ArgumentNullException(nameof(key));
            }

            if (_disposed)
            {
                return Observable.Empty<T>();
            }

            if (_channels.TryGetValue(key.Id, out var raw))
            {
                return EnsureChannelType<T>(raw, key).Observable;
            }

            var created = new SignalChannel<T>(key);
            _channels.Add(key.Id, created);
            return created.Observable;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var ch in _channels.Values)
            {
                ch.Dispose();
            }

            _channels.Clear();
            _wakeListeners.Clear();
        }

        private static SignalChannel<T> EnsureChannelType<T>(ISignalChannel channel, SignalKey<T> key)
        {
            if (channel is SignalChannel<T> typed)
            {
                return typed;
            }

            throw new InvalidOperationException(
                $"SignalKey type mismatch for '{key.Id}': existing payload type is '{channel.PayloadType.FullName}', requested '{typeof(T).FullName}'.");
        }

        private interface ISignalChannel : IDisposable
        {
            Type PayloadType { get; }
        }

        private sealed class SignalChannel<T> : ISignalChannel
        {
            private readonly Subject<T> _subject = new Subject<T>();
            public Type PayloadType => typeof(T);
            public Observable<T> Observable => _subject;

            public SignalChannel(SignalKey<T> _) { }

            public void Publish(in T payload) => _subject.OnNext(payload);

            public void Dispose()
            {
                _subject.OnCompleted();
                _subject.Dispose();
            }
        }

        private sealed class WakeUnsubscribe : IDisposable
        {
            private readonly SignalBus _bus;
            private readonly Action _listener;
            private bool _disposed;

            public WakeUnsubscribe(SignalBus bus, Action listener)
            {
                _bus = bus;
                _listener = listener;
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _bus._wakeListeners.Remove(_listener);
            }
        }
    }
}
