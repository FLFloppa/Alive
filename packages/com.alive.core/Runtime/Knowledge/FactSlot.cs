#nullable enable
using System;
using System.Collections.Generic;
using R3;

namespace Alive.Core
{
    /// <summary>
    /// Non-generic inspection and snapshot view of a typed fact slot.
    /// Used by Live Debuggers, LLM Context Projectors, and Snapshot capture (never on the hot tick path).
    /// </summary>
    public interface IFactSlotView
    {
        IFactKey Key { get; }
        string OwnerScopeName { get; }
        bool HasValue { get; }
        int Version { get; }
        object? GetBoxedValueOrNull();
        bool TrySetBoxedValue(object? value);
        void Clear();
        void CopyTo(KnowledgeScope targetScope);
    }

    internal sealed class FactSlot<T> : IFactSlotView, IDisposable
    {
        private readonly FactKey<T> _key;
        private readonly Action? _onWakeNotify;
        private Subject<FactChange<T>>? _changedSubject;
        private T _value = default!;
        private bool _hasValue;
        private int _version;

        public IFactKey Key => _key;
        public string OwnerScopeName { get; }
        public bool HasValue => _hasValue;
        public int Version => _version;

        public FactSlot(FactKey<T> key, string ownerScopeName, Action? onWakeNotify)
        {
            _key = key;
            OwnerScopeName = ownerScopeName;
            _onWakeNotify = onWakeNotify;
        }

        public bool TryGet(out T value)
        {
            if (_hasValue)
            {
                value = _value;
                return true;
            }

            value = default!;
            return false;
        }

        public T GetOrDefault(T fallback = default!) => _hasValue ? _value : fallback;

        public void Set(in T value)
        {
            bool hadPrev = _hasValue;
            T prev = _value;

            if (hadPrev && EqualityComparer<T>.Default.Equals(prev, value))
            {
                return;
            }

            _value = value;
            _hasValue = true;
            _version++;

            if (_changedSubject != null)
            {
                _changedSubject.OnNext(new FactChange<T>(hadPrev, prev, true, value, _version));
            }

            _onWakeNotify?.Invoke();
        }

        public void Clear()
        {
            if (!_hasValue)
            {
                return;
            }

            T prev = _value;
            _value = default!;
            _hasValue = false;
            _version++;

            if (_changedSubject != null)
            {
                _changedSubject.OnNext(new FactChange<T>(true, prev, false, default!, _version));
            }

            _onWakeNotify?.Invoke();
        }

        public Observable<FactChange<T>> Changed
        {
            get
            {
                _changedSubject ??= new Subject<FactChange<T>>();
                return _changedSubject;
            }
        }

        public object? GetBoxedValueOrNull() => _hasValue ? (object?)_value : null;

        public bool TrySetBoxedValue(object? value)
        {
            if (value == null)
            {
                if (default(T) == null)
                {
                    Set(default!);
                    return true;
                }

                Clear();
                return true;
            }

            if (value is T typed)
            {
                Set(in typed);
                return true;
            }

            return false;
        }

        public void CopyTo(KnowledgeScope targetScope)
        {
            if (targetScope == null)
            {
                throw new ArgumentNullException(nameof(targetScope));
            }

            var writer = targetScope.BindWrite(_key, ScopeLookup.LocalOnly);
            if (_hasValue)
            {
                writer.Set(in _value);
            }
            else
            {
                writer.Clear();
            }
        }

        public void Dispose()
        {
            _changedSubject?.OnCompleted();
            _changedSubject?.Dispose();
            _changedSubject = null;
        }
    }

    /// <summary>
    /// Zero-boxing, O(1) typed read handle bound during Bind Phase.
    /// </summary>
    public readonly struct FactReader<T>
    {
        private readonly FactSlot<T>? _slot;

        public bool IsBound => _slot != null;
        public bool HasValue => _slot != null && _slot.HasValue;
        public int Version => _slot != null ? _slot.Version : 0;

        internal FactReader(FactSlot<T> slot) => _slot = slot;

        public bool TryGet(out T value)
        {
            if (_slot != null)
            {
                return _slot.TryGet(out value);
            }

            value = default!;
            return false;
        }

        public T GetOrDefault(T fallback = default!)
            => _slot != null ? _slot.GetOrDefault(fallback) : fallback;

        public Observable<FactChange<T>> Changed
        {
            get
            {
                if (_slot == null)
                {
                    return Observable.Empty<FactChange<T>>();
                }

                return _slot.Changed;
            }
        }
    }

    /// <summary>
    /// Zero-boxing, O(1) typed write handle bound during Bind Phase.
    /// </summary>
    public readonly struct FactWriter<T>
    {
        private readonly FactSlot<T>? _slot;

        public bool IsBound => _slot != null;
        public bool HasValue => _slot != null && _slot.HasValue;
        public int Version => _slot != null ? _slot.Version : 0;

        internal FactWriter(FactSlot<T> slot) => _slot = slot;

        public void Set(in T value)
        {
            if (_slot == null)
            {
                throw new InvalidOperationException("FactWriter is not bound to a Knowledge Scope.");
            }

            _slot.Set(in value);
        }

        public void Clear()
        {
            if (_slot == null)
            {
                throw new InvalidOperationException("FactWriter is not bound to a Knowledge Scope.");
            }

            _slot.Clear();
        }

        public bool TryGet(out T value)
        {
            if (_slot != null)
            {
                return _slot.TryGet(out value);
            }

            value = default!;
            return false;
        }

        public FactReader<T> AsReader() => _slot != null ? new FactReader<T>(_slot) : default;
    }
}
