#nullable enable
using System;
using System.Collections.Generic;

namespace Alive.Core
{
    /// <summary>
    /// Hierarchical store of typed facts (Local -> Agent -> Group -> World)
    /// with zero-boxing slots and lazy R3 reactivity.
    /// </summary>
    public interface IKnowledgeScope : IDisposable
    {
        string ScopeName { get; }
        IKnowledgeScope? Parent { get; }

        FactReader<T> BindRead<T>(FactKey<T> key, ScopeLookup lookup = ScopeLookup.SelfOrAncestors);
        FactWriter<T> BindWrite<T>(FactKey<T> key, ScopeLookup lookup = ScopeLookup.LocalOnly);

        IKnowledgeScope CreateChild(string scopeName);
        IReadOnlyCollection<IFactSlotView> EnumerateSlots(bool includeAncestors = false);
    }

    /// <summary>
    /// Standard zero-boxing hierarchical Knowledge Scope implementation.
    /// </summary>
    public sealed class KnowledgeScope : IKnowledgeScope
    {
        private readonly Dictionary<string, IFactSlotView> _slots = new Dictionary<string, IFactSlotView>(StringComparer.Ordinal);
        private readonly List<IFactSlotView> _slotList = new List<IFactSlotView>(16);
        private readonly KnowledgeScope? _parent;
        private readonly List<Action> _wakeListeners = new List<Action>();
        private Dictionary<string, (bool HasValue, object? Value)>? _pendingRestoredValues;
        private bool _disposed;

        public string ScopeName { get; }
        public IKnowledgeScope? Parent => _parent;

        public KnowledgeScope(string scopeName = "agent", KnowledgeScope? parent = null)
        {
            ScopeName = string.IsNullOrWhiteSpace(scopeName) ? "scope" : scopeName;
            _parent = parent;
        }

        /// <summary>
        /// Subscribes a wake callback notified whenever a fact in this scope (or an ancestor) changes.
        /// </summary>
        internal IDisposable RegisterWakeListener(Action listener)
        {
            _wakeListeners.Add(listener);
            var parentSub = _parent?.RegisterWakeListener(listener);
            return new WakeListenerHandle(this, listener, parentSub);
        }

        public FactReader<T> BindRead<T>(FactKey<T> key, ScopeLookup lookup = ScopeLookup.SelfOrAncestors)
        {
            if (key == null)
            {
                throw new ArgumentNullException(nameof(key));
            }

            var slot = ResolveSlot(key, lookup, createInTargetIfMissing: true);
            return new FactReader<T>(slot);
        }

        public FactWriter<T> BindWrite<T>(FactKey<T> key, ScopeLookup lookup = ScopeLookup.LocalOnly)
        {
            if (key == null)
            {
                throw new ArgumentNullException(nameof(key));
            }

            var slot = ResolveSlot(key, lookup, createInTargetIfMissing: true);
            return new FactWriter<T>(slot);
        }

        public IKnowledgeScope CreateChild(string scopeName)
        {
            return new KnowledgeScope(scopeName, this);
        }

        public IReadOnlyCollection<IFactSlotView> EnumerateSlots(bool includeAncestors = false)
        {
            if (!includeAncestors || _parent == null)
            {
                return _slots.Values;
            }

            var result = new List<IFactSlotView>(_slots.Values);
            var seen = new HashSet<string>(_slots.Keys, StringComparer.Ordinal);
            var current = _parent;
            while (current != null)
            {
                foreach (var kv in current._slots)
                {
                    if (seen.Add(kv.Key))
                    {
                        result.Add(kv.Value);
                    }
                }

                current = current._parent;
            }

            return result;
        }

        public void Set<T>(FactKey<T> key, in T value, ScopeLookup lookup = ScopeLookup.LocalOnly)
        {
            BindWrite(key, lookup).Set(in value);
        }

        public bool TryGet<T>(FactKey<T> key, out T value, ScopeLookup lookup = ScopeLookup.SelfOrAncestors)
        {
            if (key == null)
            {
                throw new ArgumentNullException(nameof(key));
            }

            if (TryFindExistingSlot(key, lookup, out FactSlot<T>? slot) && slot != null)
            {
                return slot.TryGet(out value);
            }

            value = default!;
            return false;
        }

        /// <summary>
        /// Zero-GC reset of local fact values for agent pooling without breaking bound FactReader/FactWriter handles.
        /// </summary>
        public void ClearLocalValues(bool clearPersistent = true)
        {
            for (int i = 0; i < _slotList.Count; i++)
            {
                var slot = _slotList[i];
                if (clearPersistent || slot.Key.Persistence != FactPersistence.Persistent)
                {
                    slot.Clear();
                }
            }

            _pendingRestoredValues?.Clear();
        }

        /// <summary>
        /// Creates an isolated, standalone snapshot copy of this scope (optionally flattening ancestor facts)
        /// with zero wake listeners and zero side effects on the live agent.
        /// </summary>
        public KnowledgeScope CreateDetachedSnapshotCopy(bool includeAncestors = true)
        {
            var copy = new KnowledgeScope(ScopeName + ".whatif");
            var slots = EnumerateSlots(includeAncestors);
            foreach (var slot in slots)
            {
                slot.CopyTo(copy);
            }

            return copy;
        }

        internal bool TryFindLocalSlotView(string keyId, out IFactSlotView slot)
        {
            return _slots.TryGetValue(keyId, out slot!);
        }

        internal void StagePendingRestoredFact(string keyId, bool hasValue, object? value)
        {
            _pendingRestoredValues ??= new Dictionary<string, (bool, object?)>(StringComparer.Ordinal);
            _pendingRestoredValues[keyId] = (hasValue, value);
        }

        private FactSlot<T> ResolveSlot<T>(FactKey<T> key, ScopeLookup lookup, bool createInTargetIfMissing)
        {
            if (lookup == ScopeLookup.RootOnly)
            {
                var root = GetRoot();
                return root.GetOrCreateLocalSlot(key);
            }

            if (lookup == ScopeLookup.LocalOnly)
            {
                return GetOrCreateLocalSlot(key);
            }

            // SelfOrAncestors: if an ancestor already declares the slot and local doesn't shadow it, bind to ancestor.
            var cursor = this;
            while (cursor != null)
            {
                if (cursor._slots.TryGetValue(key.Id, out var existing))
                {
                    return EnsureSlotType<T>(existing, key, cursor.ScopeName);
                }

                cursor = cursor._parent;
            }

            return GetOrCreateLocalSlot(key);
        }

        private bool TryFindExistingSlot<T>(FactKey<T> key, ScopeLookup lookup, out FactSlot<T>? slot)
        {
            if (lookup == ScopeLookup.RootOnly)
            {
                var root = GetRoot();
                if (root._slots.TryGetValue(key.Id, out var existing))
                {
                    slot = EnsureSlotType<T>(existing, key, root.ScopeName);
                    return true;
                }

                slot = null;
                return false;
            }

            if (lookup == ScopeLookup.LocalOnly)
            {
                if (_slots.TryGetValue(key.Id, out var existing))
                {
                    slot = EnsureSlotType<T>(existing, key, ScopeName);
                    return true;
                }

                slot = null;
                return false;
            }

            var cursor = this;
            while (cursor != null)
            {
                if (cursor._slots.TryGetValue(key.Id, out var existing))
                {
                    slot = EnsureSlotType<T>(existing, key, cursor.ScopeName);
                    return true;
                }

                cursor = cursor._parent;
            }

            slot = null;
            return false;
        }

        private FactSlot<T> GetOrCreateLocalSlot<T>(FactKey<T> key)
        {
            if (_slots.TryGetValue(key.Id, out var existing))
            {
                return EnsureSlotType<T>(existing, key, ScopeName);
            }

            var created = new FactSlot<T>(key, ScopeName, NotifyWakeListeners);
            if (_pendingRestoredValues != null && _pendingRestoredValues.TryGetValue(key.Id, out var staged))
            {
                _pendingRestoredValues.Remove(key.Id);
                if (staged.HasValue)
                {
                    created.TrySetBoxedValue(staged.Value);
                }
            }

            _slots.Add(key.Id, created);
            _slotList.Add(created);
            return created;
        }

        private static FactSlot<T> EnsureSlotType<T>(IFactSlotView existing, FactKey<T> key, string scopeName)
        {
            if (existing is FactSlot<T> typed)
            {
                return typed;
            }

            throw new InvalidOperationException(
                $"FactKey type mismatch for '{key.Id}' in scope '{scopeName}': " +
                $"existing slot type is '{existing.Key.ValueType.FullName}', requested '{typeof(T).FullName}'.");
        }

        private KnowledgeScope GetRoot()
        {
            var cursor = this;
            while (cursor._parent != null)
            {
                cursor = cursor._parent;
            }

            return cursor;
        }

        private void NotifyWakeListeners()
        {
            for (int i = 0; i < _wakeListeners.Count; i++)
            {
                _wakeListeners[i]();
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var slot in _slots.Values)
            {
                if (slot is IDisposable d)
                {
                    d.Dispose();
                }
            }

            _slots.Clear();
            _slotList.Clear();
            _wakeListeners.Clear();
        }

        private sealed class WakeListenerHandle : IDisposable
        {
            private readonly KnowledgeScope _scope;
            private readonly Action _listener;
            private readonly IDisposable? _parentHandle;
            private bool _disposed;

            public WakeListenerHandle(KnowledgeScope scope, Action listener, IDisposable? parentHandle)
            {
                _scope = scope;
                _listener = listener;
                _parentHandle = parentHandle;
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _scope._wakeListeners.Remove(_listener);
                _parentHandle?.Dispose();
            }
        }
    }
}
