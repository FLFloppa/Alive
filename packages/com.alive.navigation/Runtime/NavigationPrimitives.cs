#nullable enable
using System;

namespace Alive.Navigation
{
    /// <summary>
    /// Engine-agnostic 3D vector value type for Pure .NET navigation (zero UnityEngine dependency).
    /// </summary>
    public readonly struct NavVec3 : IEquatable<NavVec3>
    {
        public static readonly NavVec3 Zero = new NavVec3(0f, 0f, 0f);
        public static readonly NavVec3 Up = new NavVec3(0f, 1f, 0f);
        public static readonly NavVec3 Down = new NavVec3(0f, -1f, 0f);
        public static readonly NavVec3 Forward = new NavVec3(0f, 0f, 1f);
        public static readonly NavVec3 Right = new NavVec3(1f, 0f, 0f);

        public readonly float X;
        public readonly float Y;
        public readonly float Z;

        public NavVec3(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public float LengthSquared => X * X + Y * Y + Z * Z;
        public float Length => MathF.Sqrt(LengthSquared);

        public NavVec3 Normalized
        {
            get
            {
                float lenSq = LengthSquared;
                if (lenSq < 1e-10f) return Zero;
                float inv = 1f / MathF.Sqrt(lenSq);
                return new NavVec3(X * inv, Y * inv, Z * inv);
            }
        }

        public static float Dot(in NavVec3 a, in NavVec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        public static NavVec3 Cross(in NavVec3 a, in NavVec3 b)
            => new NavVec3(
                a.Y * b.Z - a.Z * b.Y,
                a.Z * b.X - a.X * b.Z,
                a.X * b.Y - a.Y * b.X);

        public static float DistanceSquared(in NavVec3 a, in NavVec3 b)
        {
            float dx = a.X - b.X;
            float dy = a.Y - b.Y;
            float dz = a.Z - b.Z;
            return dx * dx + dy * dy + dz * dz;
        }

        public static float Distance(in NavVec3 a, in NavVec3 b) => MathF.Sqrt(DistanceSquared(in a, in b));

        public static NavVec3 ProjectOnPlane(in NavVec3 vector, in NavVec3 planeNormal)
        {
            float normalSq = planeNormal.LengthSquared;
            if (normalSq < 1e-8f) return vector;
            float dot = Dot(in vector, in planeNormal) / normalSq;
            return new NavVec3(
                vector.X - planeNormal.X * dot,
                vector.Y - planeNormal.Y * dot,
                vector.Z - planeNormal.Z * dot);
        }

        public static NavVec3 Lerp(in NavVec3 a, in NavVec3 b, float t)
        {
            if (t <= 0f) return a;
            if (t >= 1f) return b;
            return new NavVec3(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);
        }

        public static NavVec3 operator +(in NavVec3 a, in NavVec3 b) => new NavVec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static NavVec3 operator -(in NavVec3 a, in NavVec3 b) => new NavVec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static NavVec3 operator -(in NavVec3 v) => new NavVec3(-v.X, -v.Y, -v.Z);
        public static NavVec3 operator *(in NavVec3 v, float s) => new NavVec3(v.X * s, v.Y * s, v.Z * s);
        public static NavVec3 operator *(float s, in NavVec3 v) => new NavVec3(v.X * s, v.Y * s, v.Z * s);

        public bool Equals(NavVec3 other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);
        public override bool Equals(object? obj) => obj is NavVec3 other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(X, Y, Z);
        public override string ToString() => $"({X:0.##}, {Y:0.##}, {Z:0.##})";
        public static bool operator ==(in NavVec3 a, in NavVec3 b) => a.Equals(b);
        public static bool operator !=(in NavVec3 a, in NavVec3 b) => !a.Equals(b);
    }

    /// <summary>
    /// Axis-aligned 3D bounding box for chunk indexing and dynamic world invalidation.
    /// </summary>
    public readonly struct NavBounds : IEquatable<NavBounds>
    {
        public readonly NavVec3 Min;
        public readonly NavVec3 Max;

        public NavVec3 Center => (Min + Max) * 0.5f;
        public NavVec3 Size => Max - Min;

        public NavBounds(in NavVec3 min, in NavVec3 max)
        {
            Min = new NavVec3(MathF.Min(min.X, max.X), MathF.Min(min.Y, max.Y), MathF.Min(min.Z, max.Z));
            Max = new NavVec3(MathF.Max(min.X, max.X), MathF.Max(min.Y, max.Y), MathF.Max(min.Z, max.Z));
        }

        public static NavBounds FromCenterSize(in NavVec3 center, in NavVec3 size)
        {
            var half = new NavVec3(MathF.Abs(size.X) * 0.5f, MathF.Abs(size.Y) * 0.5f, MathF.Abs(size.Z) * 0.5f);
            return new NavBounds(center - half, center + half);
        }

        public bool Contains(in NavVec3 p)
            => p.X >= Min.X && p.X <= Max.X
            && p.Y >= Min.Y && p.Y <= Max.Y
            && p.Z >= Min.Z && p.Z <= Max.Z;

        public bool Intersects(in NavBounds other)
            => Min.X <= other.Max.X && Max.X >= other.Min.X
            && Min.Y <= other.Max.Y && Max.Y >= other.Min.Y
            && Min.Z <= other.Max.Z && Max.Z >= other.Min.Z;

        public NavBounds Expand(float margin)
        {
            var m = new NavVec3(margin, margin, margin);
            return new NavBounds(Min - m, Max + m);
        }

        public bool Equals(NavBounds other) => Min.Equals(other.Min) && Max.Equals(other.Max);
        public override bool Equals(object? obj) => obj is NavBounds other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Min, Max);
        public override string ToString() => $"[{Min} .. {Max}]";
    }

    /// <summary>
    /// Open identifier for a navigation domain (e.g. "surface.voxel", "volumetric.svo", "grid.2d", "unity.navmesh").
    /// </summary>
    public readonly struct NavDomainId : IEquatable<NavDomainId>
    {
        public string Value { get; }
        public bool IsValid => !string.IsNullOrEmpty(Value);

        public NavDomainId(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("NavDomainId must not be empty.", nameof(value));
            }

            Value = value;
        }

        public static implicit operator NavDomainId(string value) => new NavDomainId(value);
        public bool Equals(NavDomainId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is NavDomainId other && Equals(other);
        public override int GetHashCode() => Value != null ? StringComparer.Ordinal.GetHashCode(Value) : 0;
        public override string ToString() => Value ?? string.Empty;
        public static bool operator ==(NavDomainId a, NavDomainId b) => a.Equals(b);
        public static bool operator !=(NavDomainId a, NavDomainId b) => !a.Equals(b);
    }

    /// <summary>
    /// Open identifier for an agent locomotion/traversal capability (e.g. "nav.parkour.jump", "nav.elevator", "nav.breach.wall", "nav.fly").
    /// Zero closed enums: any game or module defines its own ability tags.
    /// </summary>
    public readonly struct NavAbilityTag : IEquatable<NavAbilityTag>
    {
        public static readonly NavAbilityTag None = default;

        public string Value { get; }
        public bool IsValid => !string.IsNullOrEmpty(Value);

        public NavAbilityTag(string value)
        {
            Value = string.IsNullOrWhiteSpace(value) ? string.Empty : value;
        }

        public static implicit operator NavAbilityTag(string value) => new NavAbilityTag(value);
        public bool Equals(NavAbilityTag other) => string.Equals(Value ?? string.Empty, other.Value ?? string.Empty, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is NavAbilityTag other && Equals(other);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value ?? string.Empty);
        public override string ToString() => Value ?? string.Empty;
        public static bool operator ==(NavAbilityTag a, NavAbilityTag b) => a.Equals(b);
        public static bool operator !=(NavAbilityTag a, NavAbilityTag b) => !a.Equals(b);
    }

    /// <summary>
    /// Open identifier for a navigable surface or volume medium (e.g. "surface.concrete", "surface.vent", "volume.air", "volume.water").
    /// </summary>
    public readonly struct NavSurfaceTag : IEquatable<NavSurfaceTag>
    {
        public static readonly NavSurfaceTag Default = default;

        public string Value { get; }
        public bool IsValid => !string.IsNullOrEmpty(Value);

        public NavSurfaceTag(string value)
        {
            Value = string.IsNullOrWhiteSpace(value) ? string.Empty : value;
        }

        public static implicit operator NavSurfaceTag(string value) => new NavSurfaceTag(value);
        public bool Equals(NavSurfaceTag other) => string.Equals(Value ?? string.Empty, other.Value ?? string.Empty, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is NavSurfaceTag other && Equals(other);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value ?? string.Empty);
        public override string ToString() => Value ?? string.Empty;
        public static bool operator ==(NavSurfaceTag a, NavSurfaceTag b) => a.Equals(b);
        public static bool operator !=(NavSurfaceTag a, NavSurfaceTag b) => !a.Equals(b);
    }

    /// <summary>
    /// Globally unique lightweight handle identifying one graph node inside a specific INavigationDomain.
    /// </summary>
    public readonly struct NavNodeRef : IEquatable<NavNodeRef>
    {
        public static readonly NavNodeRef Invalid = new NavNodeRef(default, -1);

        public readonly NavDomainId Domain;
        public readonly int LocalNodeId;

        public bool IsValid => Domain.IsValid && LocalNodeId >= 0;

        public NavNodeRef(NavDomainId domain, int localNodeId)
        {
            Domain = domain;
            LocalNodeId = localNodeId;
        }

        public bool Equals(NavNodeRef other) => LocalNodeId == other.LocalNodeId && Domain.Equals(other.Domain);
        public override bool Equals(object? obj) => obj is NavNodeRef other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Domain, LocalNodeId);
        public override string ToString() => IsValid ? $"{Domain}#{LocalNodeId}" : "<invalid>";
        public static bool operator ==(NavNodeRef a, NavNodeRef b) => a.Equals(b);
        public static bool operator !=(NavNodeRef a, NavNodeRef b) => !a.Equals(b);
    }

    /// <summary>
    /// Full 6-DOF navigable sample: world position, surface normal (Zero for volumetric air/water),
    /// available spatial clearance radius, and open surface/medium tag.
    /// </summary>
    public readonly struct NavPose : IEquatable<NavPose>
    {
        public readonly NavVec3 Position;
        public readonly NavVec3 Normal;
        public readonly float Clearance;
        public readonly NavSurfaceTag SurfaceTag;

        public bool HasSurfaceNormal => Normal.LengthSquared > 0.01f;

        public NavPose(in NavVec3 position, in NavVec3 normal, float clearance = 1f, NavSurfaceTag surfaceTag = default)
        {
            Position = position;
            Normal = normal.LengthSquared > 1e-6f ? normal.Normalized : NavVec3.Zero;
            Clearance = clearance;
            SurfaceTag = surfaceTag;
        }

        public static NavPose Air(in NavVec3 position, float clearance = 1f, NavSurfaceTag tag = default)
            => new NavPose(in position, NavVec3.Zero, clearance, tag.IsValid ? tag : new NavSurfaceTag("volume.air"));

        public static NavPose Floor(in NavVec3 position, float clearance = 1f, NavSurfaceTag tag = default)
            => new NavPose(in position, NavVec3.Up, clearance, tag);

        public bool Equals(NavPose other)
            => Position.Equals(other.Position)
            && Normal.Equals(other.Normal)
            && Clearance.Equals(other.Clearance)
            && SurfaceTag.Equals(other.SurfaceTag);

        public override bool Equals(object? obj) => obj is NavPose other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Position, Normal, Clearance, SurfaceTag);
        public override string ToString() => HasSurfaceNormal ? $"{Position} n={Normal}" : $"{Position} [vol]";
    }

    /// <summary>
    /// Intra-domain adjacency edge returned by INavigationDomain.CollectNeighbors.
    /// </summary>
    public readonly struct NavEdge
    {
        public readonly NavNodeRef Target;
        public readonly float BaseCost;
        public readonly NavAbilityTag RequiredAbility;

        public NavEdge(NavNodeRef target, float baseCost, NavAbilityTag requiredAbility = default)
        {
            Target = target;
            BaseCost = baseCost;
            RequiredAbility = requiredAbility;
        }
    }
}
