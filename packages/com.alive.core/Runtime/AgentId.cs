#nullable enable
using System;

namespace Alive.Core
{
    /// <summary>
    /// Stable identifier of an Agent instance (physical character or virtual coordinator).
    /// </summary>
    public readonly struct AgentId : IEquatable<AgentId>
    {
        public string Value { get; }
        public bool IsValid => !string.IsNullOrEmpty(Value);

        public AgentId(string value)
        {
            Value = value ?? string.Empty;
        }

        public bool Equals(AgentId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is AgentId other && Equals(other);
        public override int GetHashCode() => Value == null ? 0 : StringComparer.Ordinal.GetHashCode(Value);
        public override string ToString() => Value ?? string.Empty;

        public static bool operator ==(AgentId left, AgentId right) => left.Equals(right);
        public static bool operator !=(AgentId left, AgentId right) => !left.Equals(right);
        public static implicit operator AgentId(string value) => new AgentId(value);
    }
}
