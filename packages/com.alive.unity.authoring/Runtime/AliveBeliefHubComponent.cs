#nullable enable
using System.Collections.Generic;
using Alive.Core;
using Alive.Perception;
using UnityEngine;

namespace Alive.Unity.Authoring
{
    /// <summary>
    /// Scene-scoped epistemic propagation hub connecting nearby or same-faction agents
    /// so subjective beliefs and on-site refutations spread naturally instead of via hive-mind telepathy.
    /// Draws live 3D gossip and refutation arcs in both Scene View (Gizmos) and Game View (pooled LineRenderers).
    /// </summary>
    public sealed class AliveBeliefHubComponent : MonoBehaviour, IAliveCapabilityContributor
    {
        [SerializeField] private bool drawGossipArcs = true;
        [SerializeField] private bool renderArcsInGameView = true;
        [SerializeField] private float arcLifetimeSeconds = 2.8f;
        [SerializeField] private float gameViewArcWidth = 0.09f;

        private const int ArcSegments = 16;
        private const int MaxRuntimeRenderers = 16;

        private struct VisualArc
        {
            public Vector3 From;
            public Vector3 To;
            public float Confidence;
            public bool IsRefutation;
            public double ExpiresAt;
        }

        private readonly BeliefPropagationHub _hub = new BeliefPropagationHub();
        private readonly List<VisualArc> _recentArcs = new List<VisualArc>(32);
        private readonly List<LineRenderer> _arcPool = new List<LineRenderer>(MaxRuntimeRenderers);
        private Material? _runtimeLineMaterial;

        public BeliefPropagationHub Hub => _hub;

        private void OnEnable()
        {
            _hub.BeliefPropagated += OnBeliefPropagated;
        }

        private void OnDisable()
        {
            _hub.BeliefPropagated -= OnBeliefPropagated;
            DisableAllRuntimeRenderers();
        }

        private void OnDestroy()
        {
            if (_runtimeLineMaterial != null)
            {
                if (Application.isPlaying) Destroy(_runtimeLineMaterial);
                else DestroyImmediate(_runtimeLineMaterial);
                _runtimeLineMaterial = null;
            }
        }

        private void OnBeliefPropagated(BeliefPropagationEvent evt)
        {
            if (!drawGossipArcs) return;
            if (!_hub.TryGetPosition(evt.SenderId, out var pA) || !_hub.TryGetPosition(evt.RecipientId, out var pB))
            {
                return;
            }

            if (_recentArcs.Count >= 64) _recentArcs.RemoveAt(0);
            _recentArcs.Add(new VisualArc
            {
                From = new Vector3(pA.X, pA.Y + 1.45f, pA.Z),
                To = new Vector3(pB.X, pB.Y + 1.45f, pB.Z),
                Confidence = evt.TransferredConfidence,
                IsRefutation = evt.IsRefutation,
                ExpiresAt = Time.timeAsDouble + Mathf.Max(0.4f, arcLifetimeSeconds)
            });
        }

        public void ContributeCapabilities(AgentBuildOptions options)
        {
            options.WithCapability<BeliefPropagationHub>(_hub);
        }

        private void LateUpdate()
        {
            if (!Application.isPlaying) return;

            double now = Time.timeAsDouble;
            for (int i = _recentArcs.Count - 1; i >= 0; i--)
            {
                if (now > _recentArcs[i].ExpiresAt)
                {
                    _recentArcs.RemoveAt(i);
                }
            }

            if (!drawGossipArcs || !renderArcsInGameView || _recentArcs.Count == 0)
            {
                DisableAllRuntimeRenderers();
                return;
            }

            int activeCount = Mathf.Min(_recentArcs.Count, MaxRuntimeRenderers);
            EnsurePoolSize(activeCount);

            float invLifetime = 1f / Mathf.Max(0.2f, arcLifetimeSeconds);
            for (int i = 0; i < _arcPool.Count; i++)
            {
                var lr = _arcPool[i];
                if (lr == null) continue;

                if (i >= activeCount)
                {
                    if (lr.enabled) lr.enabled = false;
                    continue;
                }

                var arc = _recentArcs[_recentArcs.Count - 1 - i];
                float alpha = Mathf.Clamp01((float)((arc.ExpiresAt - now) * invLifetime));
                Color c = arc.IsRefutation
                    ? new Color(1.0f, 0.24f, 0.36f, alpha)
                    : new Color(0.28f, 0.88f, 0.96f, alpha);

                lr.enabled = true;
                lr.startColor = c;
                lr.endColor = new Color(c.r, c.g, c.b, alpha * 0.65f);
                float width = Mathf.Max(0.02f, gameViewArcWidth) * (0.55f + 0.45f * alpha);
                lr.startWidth = width;
                lr.endWidth = width * 0.7f;

                Vector3 mid = (arc.From + arc.To) * 0.5f +
                              Vector3.up * Mathf.Clamp(Vector3.Distance(arc.From, arc.To) * 0.20f, 0.7f, 2.8f);
                for (int s = 0; s <= ArcSegments; s++)
                {
                    float t = s / (float)ArcSegments;
                    float omt = 1f - t;
                    Vector3 pt = omt * omt * arc.From + 2f * omt * t * mid + t * t * arc.To;
                    lr.SetPosition(s, pt);
                }
            }
        }

        private void EnsurePoolSize(int count)
        {
            if (_runtimeLineMaterial == null)
            {
                var shader = Shader.Find("Sprites/Default")
                             ?? Shader.Find("Universal Render Pipeline/Unlit")
                             ?? Shader.Find("Unlit/Color");
                if (shader != null)
                {
                    _runtimeLineMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                }
            }

            while (_arcPool.Count < count)
            {
                var child = new GameObject($"GossipArc_{_arcPool.Count}")
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                child.transform.SetParent(transform, false);
                var lr = child.AddComponent<LineRenderer>();
                lr.useWorldSpace = true;
                lr.positionCount = ArcSegments + 1;
                lr.numCapVertices = 4;
                lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                lr.receiveShadows = false;
                if (_runtimeLineMaterial != null) lr.sharedMaterial = _runtimeLineMaterial;
                lr.enabled = false;
                _arcPool.Add(lr);
            }
        }

        private void DisableAllRuntimeRenderers()
        {
            for (int i = 0; i < _arcPool.Count; i++)
            {
                if (_arcPool[i] != null && _arcPool[i].enabled)
                {
                    _arcPool[i].enabled = false;
                }
            }
        }

        private void OnDrawGizmos()
        {
            if (!drawGossipArcs || _recentArcs.Count == 0) return;

            double now = Application.isPlaying ? Time.timeAsDouble : 0.0;
            for (int i = _recentArcs.Count - 1; i >= 0; i--)
            {
                var arc = _recentArcs[i];
                if (Application.isPlaying && now > arc.ExpiresAt)
                {
                    _recentArcs.RemoveAt(i);
                    continue;
                }

                float alpha = Application.isPlaying
                    ? Mathf.Clamp01((float)((arc.ExpiresAt - now) / Mathf.Max(0.2f, arcLifetimeSeconds)))
                    : 0.9f;

                Gizmos.color = arc.IsRefutation
                    ? new Color(1.0f, 0.24f, 0.36f, alpha)
                    : new Color(0.28f, 0.88f, 0.96f, alpha);

                Vector3 mid = (arc.From + arc.To) * 0.5f +
                              Vector3.up * Mathf.Clamp(Vector3.Distance(arc.From, arc.To) * 0.18f, 0.6f, 2.8f);
                const int steps = 12;
                Vector3 prev = arc.From;
                for (int s = 1; s <= steps; s++)
                {
                    float t = s / (float)steps;
                    float omt = 1f - t;
                    Vector3 pt = omt * omt * arc.From + 2f * omt * t * mid + t * t * arc.To;
                    Gizmos.DrawLine(prev, pt);
                    prev = pt;
                }

                Gizmos.DrawSphere(arc.To, 0.14f);
            }
        }
    }
}
