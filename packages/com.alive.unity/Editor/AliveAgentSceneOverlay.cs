#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;
using UnityEditor;
using UnityEngine;

namespace Alive.Unity.Editor
{
    /// <summary>
    /// Extensible Scene View 3D gizmo renderer for any live IActivityInstance
    /// (e.g. Vision FOV cone, EQS scored candidate heatmap, or custom game activity debug visuals).
    /// Auto-discovered via TypeCache by AliveAgentSceneOverlay.
    /// </summary>
    public interface IAliveInstanceGizmoRenderer
    {
        bool CanRender(IActivityInstance instance);
        void DrawGizmos(AliveAgentHost host, IActivityInstance instance, bool selected);
    }

    /// <summary>
    /// Clean, zero-coupling Play Mode Scene View overlay drawing minimal floating status badges
    /// above every active AliveAgentHost and dispatching open IAliveInstanceGizmoRenderers.
    /// Uses strictly Alive.Core contracts (IActivityHierarchy + IDiagnosticInspectable).
    /// </summary>
    public static class AliveAgentSceneOverlay
    {
        public static bool ShowAgentBadges { get; set; } = true;
        public static bool ShowInstanceGizmos { get; set; } = true;

        private static GUIStyle? _labelStyle;
        private static readonly Dictionary<string, string> DiagScratch = new Dictionary<string, string>(16);
        private static List<IAliveInstanceGizmoRenderer>? _gizmoRenderers;

        [DrawGizmo(GizmoType.NonSelected | GizmoType.Selected)]
        private static void DrawAgentSceneBadge(AliveAgentHost host, GizmoType gizmoType)
        {
            if (!Application.isPlaying || host == null || host.Runtime == null) return;
            if (!ShowAgentBadges && !ShowInstanceGizmos) return;

            var rt = host.Runtime;
            bool selected = (gizmoType & GizmoType.Selected) != 0;

            if (ShowAgentBadges)
            {
                string activeSummary = ResolveActiveSummary(rt.RootInstance);
                Color dotColor = rt.RootPhase switch
                {
                    ActivityPhase.Running => AliveStudioStyle.LiveRunning,
                    ActivityPhase.Stopping => AliveStudioStyle.LiveStopping,
                    _ => new Color(0.65f, 0.70f, 0.78f)
                };

                Vector3 worldPos = host.transform.position + Vector3.up * 2.35f;
                Gizmos.color = dotColor;
                Gizmos.DrawWireSphere(host.transform.position + Vector3.up * 0.08f, selected ? 0.85f : 0.65f);

                var style = GetOrCreateStyle();
                string dotHex = ColorUtility.ToHtmlStringRGB(dotColor);
                string text = string.IsNullOrEmpty(activeSummary)
                    ? $"<b>{host.DisplayAgentId}</b>  <color=#{dotHex}>●</color> {rt.RootPhase}"
                    : $"<b>{host.DisplayAgentId}</b>  <color=#{dotHex}>●</color> {activeSummary}";

                Handles.Label(worldPos, text, style);
            }

            // Dispatch extensible 3D instance gizmo renderers (Vision FOV, EQS heatmap, custom game nodes!)
            if (ShowInstanceGizmos)
            {
                DispatchInstanceGizmos(host, rt.RootInstance, selected, depth: 0);
            }
        }

        private static void DispatchInstanceGizmos(AliveAgentHost host, IActivityInstance inst, bool selected, int depth)
        {
            if (inst == null || depth > 16) return;
            EnsureGizmoRenderers();

            for (int r = 0; r < _gizmoRenderers!.Count; r++)
            {
                if (_gizmoRenderers[r].CanRender(inst))
                {
                    _gizmoRenderers[r].DrawGizmos(host, inst, selected);
                }
            }

            if (inst is IActivityHierarchy hierarchy)
            {
                int count = hierarchy.ChildCount;
                for (int i = 0; i < count; i++)
                {
                    DispatchInstanceGizmos(host, hierarchy.GetChild(i), selected, depth + 1);
                }
            }
        }

        private static void EnsureGizmoRenderers()
        {
            if (_gizmoRenderers != null) return;
            _gizmoRenderers = new List<IAliveInstanceGizmoRenderer>(4);
            foreach (var t in TypeCache.GetTypesDerivedFrom<IAliveInstanceGizmoRenderer>())
            {
                if (t.IsAbstract || t.IsInterface || t.IsGenericType || t.GetConstructor(Type.EmptyTypes) == null) continue;
                try
                {
                    if (Activator.CreateInstance(t) is IAliveInstanceGizmoRenderer renderer)
                    {
                        _gizmoRenderers.Add(renderer);
                    }
                }
                catch { }
            }
        }

        private static string ResolveActiveSummary(IActivityInstance root)
        {
            var parts = new List<string>(3);
            CollectActiveHighlights(root, parts, depth: 0);
            return parts.Count > 0 ? string.Join(" › ", parts) : root.Phase.ToString();
        }

        private static void CollectActiveHighlights(IActivityInstance inst, List<string> output, int depth)
        {
            if (inst == null || depth > 12 || output.Count >= 3) return;
            if (inst.Phase != ActivityPhase.Running && inst.Phase != ActivityPhase.Stopping) return;

            if (inst is IDiagnosticInspectable inspectable)
            {
                DiagScratch.Clear();
                inspectable.WriteDiagnostics(new Writer(DiagScratch));

                if (DiagScratch.TryGetValue("ActiveOption", out var opt) && !string.IsNullOrEmpty(opt) && opt != "<none>")
                {
                    output.Add(opt);
                }
                else if (DiagScratch.TryGetValue("CurrentState", out var st) && !string.IsNullOrEmpty(st) && st != "<none>")
                {
                    output.Add(st);
                }
                else if (DiagScratch.TryGetValue("ActiveAction", out var act) && !string.IsNullOrEmpty(act))
                {
                    output.Add(act);
                }
            }

            if (inst is IActivityHierarchy hierarchy)
            {
                int count = hierarchy.ChildCount;
                for (int i = 0; i < count; i++)
                {
                    var child = hierarchy.GetChild(i);
                    if (child.Phase == ActivityPhase.Running || child.Phase == ActivityPhase.Stopping)
                    {
                        CollectActiveHighlights(child, output, depth + 1);
                    }
                }
            }
        }

        private static GUIStyle GetOrCreateStyle()
        {
            if (_labelStyle != null) return _labelStyle;

            var bg = new Texture2D(1, 1);
            bg.SetPixel(0, 0, new Color(0.08f, 0.10f, 0.14f, 0.84f));
            bg.Apply();

            _labelStyle = new GUIStyle(EditorStyles.label)
            {
                richText = true,
                fontSize = 11,
                alignment = TextAnchor.MiddleCenter,
                padding = new RectOffset(8, 8, 3, 3)
            };
            _labelStyle.normal.textColor = new Color(0.92f, 0.95f, 1f);
            _labelStyle.normal.background = bg;
            return _labelStyle;
        }

        private sealed class Writer : IDiagnosticWriter
        {
            private readonly Dictionary<string, string> _d;
            public Writer(Dictionary<string, string> d) => _d = d;
            public void WriteField(string name, string value) => _d[name] = value;
            public void BeginSection(string name) { }
            public void EndSection() { }
        }
    }
}
