#nullable enable
using System;

namespace Alive.Core
{
    public enum FactPersistence : byte
    {
        Transient = 0,
        Persistent = 1
    }

    public enum ScopeLookup : byte
    {
        SelfOrAncestors = 0,
        LocalOnly = 1,
        RootOnly = 2
    }

    public interface IFactKey
    {
        string Id { get; }
        Type ValueType { get; }
        FactPersistence Persistence { get; }
    }

    /// <summary>
    /// Immutable typed descriptor of a fact in a Knowledge Scope.
    /// Carries no global mutable state.
    /// </summary>
    public sealed class FactKey<T> : IFactKey, IEquatable<FactKey<T>>
    {
        public string Id { get; }
        public Type ValueType => typeof(T);
        public FactPersistence Persistence { get; }

        public FactKey(string id, FactPersistence persistence = FactPersistence.Transient)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new ArgumentException("FactKey id must not be null or whitespace.", nameof(id));
            }

            Id = id;
            Persistence = persistence;
        }

        public bool Equals(FactKey<T>? other)
            => other != null && string.Equals(Id, other.Id, StringComparison.Ordinal);

        public override bool Equals(object? obj) => obj is FactKey<T> other && Equals(other);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Id);
        public override string ToString() => $"{Id}<{typeof(T).Name}>";
    }

    /// <summary>
    /// Value-type notification emitted when a typed fact changes.
    /// </summary>
    public readonly struct FactChange<T>
    {
        public bool HadPrevious { get; }
        public T Previous { get; }
        public bool HasCurrent { get; }
        public T Current { get; }
        public int Version { get; }

        public FactChange(bool hadPrevious, T previous, bool hasCurrent, T current, int version)
        {
            HadPrevious = hadPrevious;
            Previous = previous;
            HasCurrent = hasCurrent;
            Current = current;
            Version = version;
        }
    }
}
