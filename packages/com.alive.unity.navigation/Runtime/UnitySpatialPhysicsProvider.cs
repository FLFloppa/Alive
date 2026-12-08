#nullable enable
using System;
using UnityEngine;

namespace Alive.Unity.Navigation
{
    public readonly struct AliveSpatialContact
    {
        public readonly Transform Transform;
        public readonly Vector3 Position;
        public readonly string EntityId;

        public AliveSpatialContact(Transform transform, Vector3 position, string entityId)
        {
            Transform = transform;
            Position = position;
            EntityId = entityId;
        }
    }

    /// <summary>
    /// Extensible spatial physics backend used by Vision sensors and EQS Spatial Queries.
    /// Allows built-in 3D Physics, 2D Physics2D, or custom spatial-hash / ECS grids on equal footing.
    /// </summary>
    public interface IAliveSpatialPhysics
    {
        bool Is2D { get; }
        int OverlapRadius(Vector3 center, float radius, LayerMask mask, Transform? ignoreTransform, Span<AliveSpatialContact> buffer);
        bool IsLineBlocked(Vector3 from, Vector3 to, LayerMask occlusionMask);
        Vector3 PlanarOffset(Vector3 center, float angleRad, float radius);
        Vector3 ApplyEyeHeight(Vector3 basePosition, float eyeHeight);
        Vector3 GetForwardDirection(Transform transform);
    }

    /// <summary>
    /// Open [SerializeReference] provider creating an IAliveSpatialPhysics backend.
    /// </summary>
    [Serializable]
    public abstract class AliveSpatialPhysicsProvider
    {
        public abstract IAliveSpatialPhysics CreateBackend();
    }

    [Serializable]
    public sealed class Physics3DSpatialProvider : AliveSpatialPhysicsProvider
    {
        public float eyeHeight = 0.9f;

        public override IAliveSpatialPhysics CreateBackend() => new Backend3D(eyeHeight);

        private sealed class Backend3D : IAliveSpatialPhysics
        {
            private readonly float _eyeHeight;
            private readonly Collider[] _overlap = new Collider[24];
            private readonly RaycastHit[] _rayHits = new RaycastHit[4];

            public bool Is2D => false;
            public Backend3D(float eyeHeight) => _eyeHeight = eyeHeight;

            public int OverlapRadius(Vector3 center, float radius, LayerMask mask, Transform? ignoreTransform, Span<AliveSpatialContact> buffer)
            {
                int hits = Physics.OverlapSphereNonAlloc(center, radius, _overlap, mask);
                int count = 0;
                for (int i = 0; i < hits && count < buffer.Length; i++)
                {
                    var col = _overlap[i];
                    if (col == null || (ignoreTransform != null && col.transform == ignoreTransform)) continue;
                    buffer[count++] = new AliveSpatialContact(col.transform, col.bounds.center, col.gameObject.name);
                }

                return count;
            }

            public bool IsLineBlocked(Vector3 from, Vector3 to, LayerMask occlusionMask)
            {
                if (occlusionMask.value == 0) return false;
                Vector3 delta = to - from;
                float dist = delta.magnitude;
                if (dist < 0.05f) return false;
                return Physics.RaycastNonAlloc(from, delta / dist, _rayHits, dist, occlusionMask) > 0;
            }

            public Vector3 PlanarOffset(Vector3 center, float angleRad, float radius)
                => center + new Vector3(Mathf.Cos(angleRad) * radius, 0f, Mathf.Sin(angleRad) * radius);

            public Vector3 ApplyEyeHeight(Vector3 basePosition, float eyeHeight)
                => basePosition + Vector3.up * (eyeHeight > 0f ? eyeHeight : _eyeHeight);

            public Vector3 GetForwardDirection(Transform transform) => transform != null ? transform.forward : Vector3.forward;
        }
    }

    [Serializable]
    public sealed class Physics2DSpatialProvider : AliveSpatialPhysicsProvider
    {
        public bool useRightAsForward = true;

        public override IAliveSpatialPhysics CreateBackend() => new Backend2D(useRightAsForward);

        private sealed class Backend2D : IAliveSpatialPhysics
        {
            private readonly bool _useRightAsForward;
            private readonly Collider2D[] _overlap = new Collider2D[24];
            private readonly RaycastHit2D[] _rayHits = new RaycastHit2D[4];

            public bool Is2D => true;
            public Backend2D(bool useRightAsForward) => _useRightAsForward = useRightAsForward;

            public int OverlapRadius(Vector3 center, float radius, LayerMask mask, Transform? ignoreTransform, Span<AliveSpatialContact> buffer)
            {
                var filter = new ContactFilter2D
                {
                    useLayerMask = true,
                    layerMask = mask,
                    useTriggers = true
                };
                int hits = Physics2D.OverlapCircle(new Vector2(center.x, center.y), radius, filter, _overlap);
                int count = 0;
                for (int i = 0; i < hits && count < buffer.Length; i++)
                {
                    var col = _overlap[i];
                    if (col == null || (ignoreTransform != null && col.transform == ignoreTransform)) continue;
                    Vector3 pos = col.bounds.center;
                    pos.z = center.z;
                    buffer[count++] = new AliveSpatialContact(col.transform, pos, col.gameObject.name);
                }

                return count;
            }

            public bool IsLineBlocked(Vector3 from, Vector3 to, LayerMask occlusionMask)
            {
                if (occlusionMask.value == 0) return false;
                var filter = new ContactFilter2D
                {
                    useLayerMask = true,
                    layerMask = occlusionMask,
                    useTriggers = false
                };
                return Physics2D.Linecast(new Vector2(from.x, from.y), new Vector2(to.x, to.y), filter, _rayHits) > 0;
            }

            public Vector3 PlanarOffset(Vector3 center, float angleRad, float radius)
                => center + new Vector3(Mathf.Cos(angleRad) * radius, Mathf.Sin(angleRad) * radius, 0f);

            public Vector3 ApplyEyeHeight(Vector3 basePosition, float eyeHeight) => basePosition;

            public Vector3 GetForwardDirection(Transform transform)
                => transform != null ? (_useRightAsForward ? transform.right : transform.up) : (_useRightAsForward ? Vector3.right : Vector3.up);
        }
    }
}
