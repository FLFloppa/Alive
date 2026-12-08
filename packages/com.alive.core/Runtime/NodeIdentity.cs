#nullable enable
using System;

namespace Alive.Core
{
    /// <summary>
    /// Locally stable identifier for a node inside an Activity Definition.
    /// Used for tracing, snapshots, bind diagnostics, and external editor metadata.
    /// </summary>
    public readonly struct NodeId : IEquatable<NodeId>
    {
        public string Value { get; }
        public bool IsValid => !string.IsNullOrEmpty(Value);

        public NodeId(string value)
        {
            Value = value ?? string.Empty;
        }

        public bool Equals(NodeId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is NodeId other && Equals(other);
        public override int GetHashCode() => Value == null ? 0 : StringComparer.Ordinal.GetHashCode(Value);
        public override string ToString() => Value ?? string.Empty;

        public static bool operator ==(NodeId left, NodeId right) => left.Equals(right);
        public static bool operator !=(NodeId left, NodeId right) => !left.Equals(right);
        public static implicit operator NodeId(string value) => new NodeId(value);
    }

    /// <summary>
    /// Immutable path from the root Activity Definition to a bound Activity Instance,
    /// computed once during Bind Phase (zero allocations on the hot tick path).
    /// </summary>
    public readonly struct NodePath : IEquatable<NodePath>
    {
        public string FullPath { get; }
        public NodeId LocalId { get; }
        public int StableHash { get; }

        public bool IsValid => !string.IsNullOrEmpty(FullPath);

        private NodePath(string fullPath, NodeId localId)
        {
            FullPath = fullPath;
            LocalId = localId;
            StableHash = ComputeFnv1a32(fullPath);
        }

        public static NodePath Root(NodeId rootId)
        {
            var id = rootId.IsValid ? rootId : new NodeId("root");
            return new NodePath(id.Value, id);
        }

        public NodePath Append(NodeId childId)
        {
            if (!childId.IsValid)
            {
                throw new ArgumentException("Child NodeId must not be empty.", nameof(childId));
            }

            var fullPath = IsValid ? string.Concat(FullPath, "/", childId.Value) : childId.Value;
            return new NodePath(fullPath, childId);
        }

        public bool IsAncestorOrEqualOf(NodePath descendant)
        {
            if (!IsValid || !descendant.IsValid)
            {
                return false;
            }

            if (string.Equals(FullPath, descendant.FullPath, StringComparison.Ordinal))
            {
                return true;
            }

            return descendant.FullPath.Length > FullPath.Length
                && descendant.FullPath[FullPath.Length] == '/'
                && descendant.FullPath.StartsWith(FullPath, StringComparison.Ordinal);
        }

        public static NodePath Parse(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath))
            {
                return default;
            }

            int lastSlash = fullPath.LastIndexOf('/');
            string local = lastSlash >= 0 && lastSlash + 1 < fullPath.Length
                ? fullPath.Substring(lastSlash + 1)
                : fullPath;
            return new NodePath(fullPath, new NodeId(local));
        }

        public bool Equals(NodePath other) => string.Equals(FullPath, other.FullPath, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is NodePath other && Equals(other);
        public override int GetHashCode() => StableHash;
        public override string ToString() => FullPath ?? string.Empty;

        public static bool operator ==(NodePath left, NodePath right) => left.Equals(right);
        public static bool operator !=(NodePath left, NodePath right) => !left.Equals(right);

        private static int ComputeFnv1a32(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }

            unchecked
            {
                const uint offsetBasis = 2166136261u;
                const uint prime = 16777619u;
                uint hash = offsetBasis;
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    hash ^= (byte)(c & 0xFF);
                    hash *= prime;
                    hash ^= (byte)(c >> 8);
                    hash *= prime;
                }

                return (int)hash;
            }
        }
    }
}
