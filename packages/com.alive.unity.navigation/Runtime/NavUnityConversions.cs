#nullable enable
using System;
using Alive.Navigation;
using UnityEngine;

namespace Alive.Unity.Navigation
{
    /// <summary>
    /// Zero-overhead value conversions between Pure .NET Alive.Navigation types and UnityEngine math types.
    /// </summary>
    public static class NavUnityMath
    {
        public static NavVec3 ToNav(this Vector3 v) => new NavVec3(v.x, v.y, v.z);
        public static Vector3 ToUnity(this NavVec3 v) => new Vector3(v.X, v.Y, v.Z);
        public static NavBounds ToNav(this Bounds b) => new NavBounds(b.min.ToNav(), b.max.ToNav());
        public static Bounds ToUnity(this NavBounds b) => new Bounds(b.Center.ToUnity(), b.Size.ToUnity());
    }

    /// <summary>
    /// Extensible key reference for Navigation Agent Abilities (e.g. "nav.elevator", "nav.parkour.jump",
    /// "nav.breach.wall", "nav.fly") managed via AliveKeyLibraryAsset (zero raw strings, zero closed enums!).
    /// </summary>
    [Serializable]
    [AliveKeyType(TypeId, DisplayName = "Nav Ability Tag", Badge = "N:ABL", Category = "Navigation", AccentHex = "#48D9B5")]
    public sealed class NavAbilityTagRef : AliveKeyRefBase
    {
        public const string TypeId = "navigation:ability";
        public override string ExpectedKeyTypeId => TypeId;
        public override Type? RuntimeKeyType => typeof(NavAbilityTag);
        public NavAbilityTag ToAbilityTag() => IsAssigned ? new NavAbilityTag(KeyId) : NavAbilityTag.None;
    }

    /// <summary>
    /// Extensible key reference for Navigation Surface/Medium Tags (e.g. "surface.vent", "surface.lava", "volume.water").
    /// </summary>
    [Serializable]
    [AliveKeyType(TypeId, DisplayName = "Nav Surface Tag", Badge = "N:SRF", Category = "Navigation", AccentHex = "#63B8FF")]
    public sealed class NavSurfaceTagRef : AliveKeyRefBase
    {
        public const string TypeId = "navigation:surface";
        public override string ExpectedKeyTypeId => TypeId;
        public override Type? RuntimeKeyType => typeof(NavSurfaceTag);
        public NavSurfaceTag ToSurfaceTag() => IsAssigned ? new NavSurfaceTag(KeyId) : NavSurfaceTag.Default;
    }

    /// <summary>
    /// Optional component placed on any Collider / surface object to assign an open NavSurfaceTag
    /// (e.g. "surface.vent", "surface.glass", "surface.hazard") discovered automatically during chunk voxelization.
    /// </summary>
    public sealed class AliveNavSurfaceTagComponent : MonoBehaviour
    {
        public NavSurfaceTagRef surfaceTag = new NavSurfaceTagRef();
        public bool walkableOverride = true;
    }

    /// <summary>
    /// Optional Unity Transform-backed INavigationBodyCapability adapter for 6-DOF surface &amp; 3D flight agents.
    /// </summary>
    public sealed class UnityNavigationBodyCapability : INavigationBodyCapability
    {
        private readonly Transform _transform;
        private Vector3 _lastPosition;
        private Vector3 _velocity;
        private Vector3 _surfaceNormal;

        public NavVec3 Position => _transform != null ? _transform.position.ToNav() : NavVec3.Zero;
        public NavVec3 SurfaceNormal => _surfaceNormal.ToNav();
        public NavVec3 Velocity => _velocity.ToNav();

        public UnityNavigationBodyCapability(Transform transform, Vector3? initialNormal = null)
        {
            _transform = transform ?? throw new ArgumentNullException(nameof(transform));
            _lastPosition = transform.position;
            _surfaceNormal = initialNormal ?? transform.up;
        }

        public void SetSurfaceNormal(Vector3 normal)
        {
            _surfaceNormal = normal.sqrMagnitude > 1e-4f ? normal.normalized : Vector3.zero;
        }

        public void UpdateVelocity(float dt)
        {
            if (_transform == null || dt <= 1e-5f) return;
            Vector3 pos = _transform.position;
            _velocity = (pos - _lastPosition) / dt;
            _lastPosition = pos;
        }
    }

    /// <summary>
    /// Unity Transform-backed INavigationReferenceFrame for moving/rotating ships, trains, giant elevators,
    /// or orbital platforms. Attach to the vehicle root and assign to AliveNavigationWorldComponent.movingReferenceFrame
    /// to get full 6-DOF surface/volumetric pathfinding on moving platforms with 0ms rebake!
    /// </summary>
    [AddComponentMenu("Alive/Navigation/Moving Nav Reference Frame")]
    public sealed class AliveMovingNavFrameComponent : MonoBehaviour, INavigationReferenceFrame
    {
        private Vector3 _lastPosition;
        private Vector3 _frameVelocity;

        public NavVec3 FrameVelocity => _frameVelocity.ToNav();

        private void Awake()
        {
            _lastPosition = transform.position;
        }

        private void LateUpdate()
        {
            float dt = Time.deltaTime;
            if (dt > 1e-5f)
            {
                Vector3 current = transform.position;
                _frameVelocity = (current - _lastPosition) / dt;
                _lastPosition = current;
            }
        }

        public NavVec3 WorldToLocalPoint(in NavVec3 worldPoint)
            => transform.InverseTransformPoint(worldPoint.ToUnity()).ToNav();

        public NavVec3 LocalToWorldPoint(in NavVec3 localPoint)
            => transform.TransformPoint(localPoint.ToUnity()).ToNav();

        public NavVec3 WorldToLocalDirection(in NavVec3 worldDirection)
            => transform.InverseTransformDirection(worldDirection.ToUnity()).ToNav();

        public NavVec3 LocalToWorldDirection(in NavVec3 localDirection)
            => transform.TransformDirection(localDirection.ToUnity()).ToNav();
    }

    /// <summary>
    /// Unity Transform-backed spherical/radial IGravityFieldProvider for planetoids, asteroids,
    /// or inverted centrifugal space-station rings (invertOutward = true).
    /// </summary>
    [AddComponentMenu("Alive/Navigation/Spherical Gravity Field")]
    public sealed class AliveSphericalGravityFieldComponent : MonoBehaviour, IGravityFieldProvider
    {
        [Tooltip("Optional override center Transform. Defaults to this component's Transform.")]
        public Transform? planetCenter = null;

        [Tooltip("When true, gravity pulls outward (e.g. inside a rotating space-station ring), so 'up' points inward.")]
        public bool invertOutward = false;

        public NavVec3 GetGravityUp(in NavVec3 worldPosition)
        {
            Vector3 center = planetCenter != null ? planetCenter.position : transform.position;
            Vector3 radial = worldPosition.ToUnity() - center;
            if (radial.sqrMagnitude <= 1e-6f) return NavVec3.Up;
            Vector3 dir = radial.normalized;
            return (invertOutward ? -dir : dir).ToNav();
        }
    }
}
