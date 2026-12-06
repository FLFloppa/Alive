#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using Alive.Core;
using Alive.Unity;
using Alive.Unity.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Editor.Graph
{
    public sealed partial class TreeGraphView
    {
        private sealed partial class TreeCanvasController
        {
            // ==================== GROUP COMMENT BOXES ====================

            private void RebuildGroups()
            {
                _groupsLayer.Clear();
                var groups = _ctx.Layout.groups;
                for (int i = 0; i < groups.Count; i++)
                {
                    var g = groups[i];
                    if (!string.Equals(g.scopeKey, _ctx.ScopeKeyPrefix, StringComparison.Ordinal)) continue;
                    _groupsLayer.Add(CreateGroupBoxElement(g));
                }
            }

            private VisualElement CreateGroupBoxElement(GraphGroupEntry group)
            {
                Color col = AliveStudioStyle.HarmonizeAccent(group.ResolveColor());

                var box = new VisualElement();
                box.AddToClassList("alive-group-box");
                box.style.left = group.bounds.x;
                box.style.top = group.bounds.y;
                box.style.width = Mathf.Max(180f, group.bounds.width);
                box.style.height = Mathf.Max(110f, group.bounds.height);
                box.style.backgroundColor = new Color(col.r, col.g, col.b, 0.085f);
                var bc = new Color(col.r, col.g, col.b, 0.38f);
                box.style.borderTopColor = bc;
                box.style.borderBottomColor = bc;
                box.style.borderLeftColor = bc;
                box.style.borderRightColor = bc;
                box.pickingMode = PickingMode.Ignore;

                var header = new VisualElement();
                header.AddToClassList("alive-group-header");
                header.style.backgroundColor = new Color(col.r, col.g, col.b, 0.20f);
                header.pickingMode = PickingMode.Position;

                var titleField = new TextField { value = group.title };
                titleField.AddToClassList("alive-no-label");
                titleField.style.flexGrow = 1;
                titleField.style.marginRight = 6;
                titleField.style.fontSize = 11;
                titleField.style.unityFontStyleAndWeight = FontStyle.Bold;
                titleField.RegisterValueChangedCallback(evt =>
                {
                    group.title = evt.newValue;
                    _ctx.SaveLayoutOnly();
                });
                header.Add(titleField);

                var delBtn = new Button(() =>
                {
                    _ctx.Layout.RemoveGroup(group.groupId);
                    _ctx.SaveLayoutOnly();
                    RebuildGroups();
                    _minimapCanvas.MarkDirtyRepaint();
                })
                { text = "×", tooltip = "Remove group frame (keeps nodes inside)" };
                delBtn.AddToClassList("alive-mini-btn");
                header.Add(delBtn);
                box.Add(header);

                // Dragging the group header moves both the group AND all nodes currently inside it!
                bool dragging = false;
                Vector2 startMouse = Vector2.zero;
                Vector2 startOrigin = Vector2.zero;
                var insideStarts = new List<(TreeNodeInfo Node, Vector2 Pos)>();

                header.RegisterCallback<PointerDownEvent>(evt =>
                {
                    if (evt.button != 0 || evt.altKey) return;
                    if (evt.target is TextElement || (evt.target is VisualElement ve && (ve is Button || ve.GetFirstAncestorOfType<TextField>() != null)))
                    {
                        return;
                    }

                    dragging = true;
                    startMouse = evt.position;
                    startOrigin = group.bounds.position;
                    insideStarts.Clear();

                    for (int i = 0; i < _entries.Count; i++)
                    {
                        var e = _entries[i];
                        var center = e.Position + new Vector2(NodeWidth * 0.5f, 32f);
                        if (group.bounds.Contains(center))
                        {
                            insideStarts.Add((e, e.Position));
                        }
                    }

                    header.CapturePointer(evt.pointerId);
                    evt.StopPropagation();
                });

                Vector2 lastSnappedDelta = new Vector2(float.NaN, float.NaN);

                header.RegisterCallback<PointerMoveEvent>(evt =>
                {
                    if (!dragging) return;
                    float z = Mathf.Max(0.25f, Zoom);
                    Vector2 delta = ((Vector2)evt.position - startMouse) / z;
                    Vector2 nextOrigin = SnapIfEnabled(startOrigin + delta);
                    Vector2 snappedDelta = nextOrigin - startOrigin;
                    if (snappedDelta == lastSnappedDelta)
                    {
                        evt.StopPropagation();
                        return;
                    }

                    lastSnappedDelta = snappedDelta;
                    group.bounds.position = nextOrigin;
                    box.style.left = nextOrigin.x;
                    box.style.top = nextOrigin.y;

                    for (int i = 0; i < insideStarts.Count; i++)
                    {
                        var item = insideStarts[i];
                        Vector2 p = item.Pos + snappedDelta;
                        item.Node.Position = p;
                        _ctx.Layout.SetPosition(item.Node.Key, p);
                        if (_cardByKey.TryGetValue(item.Node.Key, out var card))
                        {
                            card.style.left = p.x;
                            card.style.top = p.y;
                        }
                    }

                    UpdateEdgeLabelPositions();
                    RepaintEdgesOnly(includeMinimap: true);
                    evt.StopPropagation();
                });

                header.RegisterCallback<PointerUpEvent>(evt =>
                {
                    if (!dragging) return;
                    dragging = false;
                    if (header.HasPointerCapture(evt.pointerId)) header.ReleasePointer(evt.pointerId);
                    _ctx.SaveLayoutOnly();
                    evt.StopPropagation();
                });

                // Bottom-right resize grip
                var grip = new VisualElement();
                grip.style.position = Position.Absolute;
                grip.style.right = 0;
                grip.style.bottom = 0;
                grip.style.width = 14;
                grip.style.height = 14;
                grip.style.backgroundColor = new Color(col.r, col.g, col.b, 0.35f);
                grip.style.borderTopLeftRadius = 4;
                grip.pickingMode = PickingMode.Position;
                grip.tooltip = "Drag to resize group";

                bool resizing = false;
                Vector2 resizeStartMouse = Vector2.zero;
                Vector2 resizeStartSize = Vector2.zero;

                grip.RegisterCallback<PointerDownEvent>(evt =>
                {
                    if (evt.button != 0) return;
                    resizing = true;
                    resizeStartMouse = evt.position;
                    resizeStartSize = group.bounds.size;
                    grip.CapturePointer(evt.pointerId);
                    evt.StopPropagation();
                });

                grip.RegisterCallback<PointerMoveEvent>(evt =>
                {
                    if (!resizing) return;
                    float z = Mathf.Max(0.25f, Zoom);
                    Vector2 delta = ((Vector2)evt.position - resizeStartMouse) / z;
                    Vector2 nextSize = new Vector2(
                        Mathf.Max(200f, resizeStartSize.x + delta.x),
                        Mathf.Max(120f, resizeStartSize.y + delta.y));
                    group.bounds.size = nextSize;
                    box.style.width = nextSize.x;
                    box.style.height = nextSize.y;
                    _minimapCanvas.MarkDirtyRepaint();
                    evt.StopPropagation();
                });

                grip.RegisterCallback<PointerUpEvent>(evt =>
                {
                    if (!resizing) return;
                    resizing = false;
                    if (grip.HasPointerCapture(evt.pointerId)) grip.ReleasePointer(evt.pointerId);
                    _ctx.SaveLayoutOnly();
                    evt.StopPropagation();
                });

                box.Add(grip);
                return box;
            }

            private void CreateGroupFromSelectionOrDefault()
            {
                Rect bounds;
                if (_selectedKeys.Count > 0)
                {
                    float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
                    foreach (var k in _selectedKeys)
                    {
                        if (!_entryByKey.TryGetValue(k, out var info)) continue;
                        minX = Mathf.Min(minX, info.Position.x);
                        minY = Mathf.Min(minY, info.Position.y);
                        maxX = Mathf.Max(maxX, info.Position.x + NodeWidth);
                        maxY = Mathf.Max(maxY, info.Position.y + 84f);
                    }

                    bounds = new Rect(minX - 24f, minY - 42f, (maxX - minX) + 48f, (maxY - minY) + 66f);
                }
                else
                {
                    float z = Mathf.Max(0.25f, Zoom);
                    Vector2 centerCanvas = (new Vector2(300f, 220f) - Pan) / z;
                    bounds = new Rect(centerCanvas.x - 160f, centerCanvas.y - 100f, 340f, 210f);
                }

                string[] palette = { "#4F7EB3", "#549678", "#8B6EB8", "#B3844D", "#4D96A3" };
                string hex = palette[_ctx.Layout.groups.Count % palette.Length];
                _ctx.Layout.AddGroup(_ctx.ScopeKeyPrefix, "Behavior Group", bounds, hex);
                _ctx.SaveLayoutOnly();
                RebuildGroups();
                _minimapCanvas.MarkDirtyRepaint();
                _ctx.SetStatus("Added visual Group Box (saved in sidecar layout).", isError: false);
            }


            // ==================== INTERACTIVE MINIMAP ====================

            private void DrawMinimap(MeshGenerationContext mgc)
            {
                float mw = _minimapCanvas.resolvedStyle.width;
                float mh = _minimapCanvas.resolvedStyle.height;
                if (mw <= 4f || mh <= 4f || _entries.Count == 0) return;

                float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
                for (int i = 0; i < _entries.Count; i++)
                {
                    var p = _entries[i].Position;
                    minX = Mathf.Min(minX, p.x);
                    minY = Mathf.Min(minY, p.y);
                    maxX = Mathf.Max(maxX, p.x + NodeWidth);
                    maxY = Mathf.Max(maxY, p.y + 84f);
                }

                float pad = 120f;
                minX -= pad; minY -= pad; maxX += pad; maxY += pad;
                _lastMinimapContentRect = Rect.MinMaxRect(minX, minY, maxX, maxY);

                float scale = Mathf.Min((mw - 12f) / Mathf.Max(1f, maxX - minX), (mh - 12f) / Mathf.Max(1f, maxY - minY));
                Vector2 offset = new Vector2(
                    (mw - (maxX - minX) * scale) * 0.5f,
                    (mh - (maxY - minY) * scale) * 0.5f);

                Vector2 ToMini(Vector2 c) => offset + (c - new Vector2(minX, minY)) * scale;

                var painter = mgc.painter2D;

                // Edges
                painter.strokeColor = new Color(0.38f, 0.48f, 0.64f, 0.45f);
                painter.lineWidth = 1f;
                for (int i = 0; i < _edges.Count; i++)
                {
                    if (!_entryByKey.TryGetValue(_edges[i].FromKey, out var a) || !_entryByKey.TryGetValue(_edges[i].ToKey, out var b)) continue;
                    painter.BeginPath();
                    painter.MoveTo(ToMini(a.Position + new Vector2(NodeWidth, PortCenterY)));
                    painter.LineTo(ToMini(b.Position + new Vector2(0f, PortCenterY)));
                    painter.Stroke();
                }

                // Node rectangles
                for (int i = 0; i < _entries.Count; i++)
                {
                    var e = _entries[i];
                    Vector2 p = ToMini(e.Position);
                    float nw = Mathf.Max(5f, NodeWidth * scale);
                    float nh = Mathf.Max(3f, 68f * scale);
                    bool active = _liveBgByKey.ContainsKey(e.Key);
                    bool sel = _selectedKeys.Contains(e.Key);

                    painter.fillColor = active
                        ? AliveStudioStyle.LiveRunning
                        : (sel ? AliveStudioStyle.SelectionGold : AliveGraphContributionRegistry.GetAccentColor(e.Model.GetType()));
                    painter.BeginPath();
                    painter.MoveTo(p);
                    painter.LineTo(new Vector2(p.x + nw, p.y));
                    painter.LineTo(new Vector2(p.x + nw, p.y + nh));
                    painter.LineTo(new Vector2(p.x, p.y + nh));
                    painter.ClosePath();
                    painter.Fill();
                }

                // Current camera viewport rectangle
                float vw = Mathf.Max(100f, _viewport.resolvedStyle.width);
                float vh = Mathf.Max(100f, _viewport.resolvedStyle.height);
                float z = Mathf.Max(0.25f, Zoom);
                Vector2 camMin = ToMini((-Pan) / z);
                Vector2 camMax = ToMini((new Vector2(vw, vh) - Pan) / z);
                camMin.x = Mathf.Clamp(camMin.x, 2f, mw - 2f);
                camMin.y = Mathf.Clamp(camMin.y, 2f, mh - 2f);
                camMax.x = Mathf.Clamp(camMax.x, 2f, mw - 2f);
                camMax.y = Mathf.Clamp(camMax.y, 2f, mh - 2f);

                painter.strokeColor = new Color(0.86f, 0.92f, 1.0f, 0.85f);
                painter.lineWidth = 1.25f;
                painter.BeginPath();
                painter.MoveTo(camMin);
                painter.LineTo(new Vector2(camMax.x, camMin.y));
                painter.LineTo(camMax);
                painter.LineTo(new Vector2(camMin.x, camMax.y));
                painter.ClosePath();
                painter.Stroke();
            }

            private void OnMinimapPointerDown(PointerDownEvent evt)
            {
                if (evt.button != 0) return;
                _isDraggingMinimap = true;
                _minimapHost.CapturePointer(evt.pointerId);
                CenterCameraOnMinimapPoint(_minimapCanvas.WorldToLocal(evt.position));
                evt.StopPropagation();
            }

            private void OnMinimapPointerMove(PointerMoveEvent evt)
            {
                if (!_isDraggingMinimap) return;
                CenterCameraOnMinimapPoint(_minimapCanvas.WorldToLocal(evt.position));
                evt.StopPropagation();
            }

            private void OnMinimapPointerUp(PointerUpEvent evt)
            {
                if (!_isDraggingMinimap) return;
                _isDraggingMinimap = false;
                if (_minimapHost.HasPointerCapture(evt.pointerId)) _minimapHost.ReleasePointer(evt.pointerId);
                _ctx.SaveLayoutOnly();
                evt.StopPropagation();
            }

            private void CenterCameraOnMinimapPoint(Vector2 miniLocal)
            {
                float mw = _minimapCanvas.resolvedStyle.width;
                float mh = _minimapCanvas.resolvedStyle.height;
                if (mw <= 4f || mh <= 4f || _lastMinimapContentRect.width <= 1f) return;

                float scale = Mathf.Min((mw - 12f) / _lastMinimapContentRect.width, (mh - 12f) / _lastMinimapContentRect.height);
                Vector2 offset = new Vector2(
                    (mw - _lastMinimapContentRect.width * scale) * 0.5f,
                    (mh - _lastMinimapContentRect.height * scale) * 0.5f);

                Vector2 canvasPoint = _lastMinimapContentRect.min + (miniLocal - offset) / Mathf.Max(0.0001f, scale);
                float vw = Mathf.Max(200f, _viewport.resolvedStyle.width);
                float vh = Mathf.Max(200f, _viewport.resolvedStyle.height);
                Pan = new Vector2(vw * 0.5f, vh * 0.5f) - canvasPoint * Zoom;
                ApplyTransform();
                RepaintAll();
            }

            private static bool IsInsideButton(VisualElement? el)
            {
                while (el != null)
                {
                    if (el is Button) return true;
                    el = el.parent;
                }

                return false;
            }

        }
    }
}
