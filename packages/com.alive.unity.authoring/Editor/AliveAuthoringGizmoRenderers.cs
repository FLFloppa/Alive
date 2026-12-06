#nullable enable
using Alive.Core;
using Alive.SpatialQuery;
using Alive.Unity.Editor;
using Alive.Unity.Navigation;
using UnityEditor;
using UnityEngine;

namespace Alive.Unity.Authoring.Editor
{
    /// <summary>
    /// 3D Scene View Vision FOV wedge &amp; LOS gizmo renderer (auto-discovered via TypeCache).
    /// Draws subtle arc when unselected and full FOV cone + LOS target beam when the agent is selected.
    /// </summary>
    public sealed class VisionSensorGizmoRenderer : IAliveInstanceGizmoRenderer
    {
        public bool CanRender(IActivityInstance instance) => instance is IAliveVisionDebugView;

        public void DrawGizmos(AliveAgentHost host, IActivityInstance instance, bool selected)
        {
            if (!selected || instance is not IAliveVisionDebugView vis) return;

            Vector3 eye = vis.EyePosition;
            Vector3 fwd = vis.Forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.001f) fwd = Vector3.forward;
            fwd.Normalize();

            float halfFov = vis.FovDegrees * 0.5f;
            Vector3 leftEdge = Quaternion.AngleAxis(-halfFov, Vector3.up) * fwd;
            Vector3 rightEdge = Quaternion.AngleAxis(halfFov, Vector3.up) * fwd;

            Color fill = vis.HasSpottedTarget
                ? new Color(1.0f, 0.36f, 0.30f, 0.14f)
                : new Color(0.95f, 0.86f, 0.34f, 0.10f);
            Color wire = vis.HasSpottedTarget
                ? new Color(1.0f, 0.45f, 0.35f, 0.78f)
                : new Color(0.95f, 0.86f, 0.34f, 0.55f);

            var prevColor = Handles.color;
            Handles.color = fill;
            Handles.DrawSolidArc(eye, Vector3.up, leftEdge, vis.FovDegrees, vis.ViewRadius);

            Handles.color = wire;
            Handles.DrawWireArc(eye, Vector3.up, leftEdge, vis.FovDegrees, vis.ViewRadius);
            Handles.DrawLine(eye, eye + leftEdge * vis.ViewRadius);
            Handles.DrawLine(eye, eye + rightEdge * vis.ViewRadius);

            if (vis.HasSpottedTarget)
            {
                Handles.color = new Color(0.28f, 0.96f, 0.52f, 0.95f);
                Handles.DrawDottedLine(eye, vis.LastSeenPosition, 4f);
                Handles.SphereHandleCap(0, vis.LastSeenPosition, Quaternion.identity, 0.35f, EventType.Repaint);
            }

            Handles.color = prevColor;
        }
    }

    /// <summary>
    /// 3D Scene View EQS Spatial Query heatmap gizmo renderer (auto-discovered via TypeCache).
    /// Visualizes rejected candidates, color-graded passed candidates (Red → Yellow → Green by score),
    /// and the winning tactical spot with a cyan beacon.
    /// </summary>
    public sealed class SpatialQueryEqsGizmoRenderer : IAliveInstanceGizmoRenderer
    {
        public bool CanRender(IActivityInstance instance) => instance is ISpatialQueryDebugView<Vector3>;

        public void DrawGizmos(AliveAgentHost host, IActivityInstance instance, bool selected)
        {
            if (!selected || instance is not ISpatialQueryDebugView<Vector3> eqs) return;

            var scored = eqs.LastScoredItems;
            var candidates = eqs.LastCandidates;
            if (candidates.Count == 0 && scored.Length == 0) return;

            var prevGizmo = Gizmos.color;

            // 1. Subtle dark dots for all generated candidates (reveals rejected/filtered spots)
            Gizmos.color = new Color(0.45f, 0.48f, 0.55f, 0.45f);
            for (int i = 0; i < candidates.Count; i++)
            {
                Gizmos.DrawSphere(candidates[i] + Vector3.up * 0.16f, 0.12f);
            }

            // 2. Color-graded heatmap spheres for all passed & scored candidates
            if (scored.Length > 0)
            {
                float minS = float.MaxValue;
                float maxS = float.MinValue;
                for (int i = 0; i < scored.Length; i++)
                {
                    float s = scored[i].TotalScore;
                    if (s < minS) minS = s;
                    if (s > maxS) maxS = s;
                }

                float span = Mathf.Max(0.0001f, maxS - minS);
                for (int i = 0; i < scored.Length; i++)
                {
                    float norm = Mathf.Clamp01((scored[i].TotalScore - minS) / span);
                    Color col = norm < 0.5f
                        ? Color.Lerp(new Color(0.95f, 0.28f, 0.25f, 0.90f), new Color(1.0f, 0.85f, 0.22f, 0.92f), norm * 2f)
                        : Color.Lerp(new Color(1.0f, 0.85f, 0.22f, 0.92f), new Color(0.24f, 0.96f, 0.48f, 0.96f), (norm - 0.5f) * 2f);

                    Vector3 p = scored[i].Item + Vector3.up * 0.24f;
                    Gizmos.color = col;
                    Gizmos.DrawSphere(p, Mathf.Lerp(0.18f, 0.30f, norm));
                }
            }

            // 3. Winning spot beacon + score readout
            if (eqs.HasLastWinner)
            {
                Vector3 win = eqs.LastWinner.Item;
                Gizmos.color = new Color(0.25f, 0.95f, 1.0f, 0.98f);
                Gizmos.DrawWireSphere(win + Vector3.up * 0.28f, 0.48f);
                Gizmos.DrawLine(win + Vector3.up * 0.28f, win + Vector3.up * 1.45f);
                Handles.Label(win + Vector3.up * 1.55f, $"EQS Winner ({eqs.LastWinner.TotalScore:0.00})");
            }

            Gizmos.color = prevGizmo;
        }
    }
}
