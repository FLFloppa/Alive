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
    /// <summary>
    /// Tree Graph Canvas for Composition, BehaviorTree, Utility, and general AI hierarchies.
    /// Features:
    /// - Calm dot-matrix grid, shadowed crisp cards without corner artifacts, centered clean edge pills (no "opt:" noise)
    /// - Auto-Fit on first open, floating bottom-left Canvas HUD (- 100% + | Fit | Auto-Layout | Snap | Minimap | + Group)
    /// - Interactive Minimap showing full graph, group frames, live Play Mode active nodes, and draggable camera viewport
    /// - Marquee Multi-Select (LMB drag on background), Shift+Click multi-select, Shift+Drag whole subtree, 16px Grid Snap
    /// - Editor-only Group Comment Boxes &amp; Subtree Collapse stored in ".alivegraph.json"
    /// - Extensible Right-Click Context Menu ("Wrap With...", Mute/Bypass, Collapse, Group, Align, Reorder, Delete)
    /// - Play Mode live overlay with fixed portal/UtilityOption matching, glowing execution pulses &amp; subtle inactive dimming
    /// </summary>
    public sealed partial class TreeGraphView : IAliveGraphView
    {
        public static readonly TreeGraphView Instance = new TreeGraphView();

        private const float NodeWidth = 224f;
        private const float NodeMinHeight = 62f;
        private const float HorizontalGap = 396f;
        private const float VerticalGap = 98f;
        private const float GridSnapStep = 16f;
        private const float DragThresholdPx = 5f;
        private const float PortCenterY = 30f;

        public int Priority => 0;
        public string ViewBadge => "TREE";

        public bool CanHandle(ActivityNodeModel scopeRoot) => true;

        public VisualElement BuildView(IAliveGraphViewContext context)
        {
            var controller = new TreeCanvasController(context);
            controller.Root.userData = controller;
            controller.UpdateLiveOverlay(context.LiveSnapshot);
            return controller.Root;
        }

        public void UpdateLiveOverlay(VisualElement viewRoot, IAliveGraphViewContext context)
        {
            if (viewRoot.userData is TreeCanvasController controller)
            {
                controller.UpdateLiveOverlay(context.LiveSnapshot);
            }
        }

        public void AutoLayout(IAliveGraphViewContext context)
        {
            var entries = new List<TreeNodeInfo>();
            var edges = new List<TreeEdgeInfo>();
            CollectHierarchy(context, context.ScopeRoot, context.ScopeKeyPrefix, null, null, null, 0,
                new HashSet<ActivityNodeModel>(), entries, edges);
            ComputeTreeLayout(context.Layout, entries, edges, overwriteExisting: true);
            context.SaveLayoutOnly();
        }

        public void ResetCamera(IAliveGraphViewContext context)
        {
            var entries = new List<TreeNodeInfo>();
            var edges = new List<TreeEdgeInfo>();
            CollectHierarchy(context, context.ScopeRoot, context.ScopeKeyPrefix, null, null, null, 0,
                new HashSet<ActivityNodeModel>(), entries, edges);

            if (entries.Count == 0)
            {
                context.Layout.SetPan(context.ScopeKeyPrefix, new Vector2(44f, 44f));
                context.Layout.SetZoom(context.ScopeKeyPrefix, 1.0f);
                context.SaveLayoutOnly();
                return;
            }

            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            for (int i = 0; i < entries.Count; i++)
            {
                var found = context.Layout.Find(entries[i].Key);
                if (found == null) continue;
                minX = Mathf.Min(minX, found.position.x);
                minY = Mathf.Min(minY, found.position.y);
                maxX = Mathf.Max(maxX, found.position.x + NodeWidth);
                maxY = Mathf.Max(maxY, found.position.y + 84f);
            }

            if (minX < maxX && minY < maxY)
            {
                float targetZoom = Mathf.Clamp(Mathf.Min(820f / (maxX - minX + 100f), 540f / (maxY - minY + 100f)), 0.48f, 1.0f);
                context.Layout.SetZoom(context.ScopeKeyPrefix, targetZoom);
                context.Layout.SetPan(context.ScopeKeyPrefix, new Vector2(40f - minX * targetZoom, 40f - minY * targetZoom));
            }
            else
            {
                context.Layout.SetPan(context.ScopeKeyPrefix, new Vector2(44f, 44f));
                context.Layout.SetZoom(context.ScopeKeyPrefix, 1.0f);
            }

            context.SaveLayoutOnly();
        }

        private static int CountDescendants(IAliveGraphViewContext context, ActivityNodeModel node, HashSet<ActivityNodeModel> visited)
        {
            int total = 0;
            var adapter = AliveGraphContributionRegistry.GetPortAdapter(node);
            var ports = new List<GraphChildPort>();
            adapter.CollectChildPorts(node, ports);
            for (int i = 0; i < ports.Count; i++)
            {
                var child = ports[i].Child;
                if (child == null || !visited.Add(child)) continue;
                total += 1;
                if (!context.HasDedicatedView(child))
                {
                    total += CountDescendants(context, child, visited);
                }
            }

            return total;
        }

        private static void CollectHierarchy(
            IAliveGraphViewContext context,
            ActivityNodeModel node,
            string key,
            Action? removeFromParent,
            Action<int>? reorderAction,
            Action<ActivityNodeModel>? replaceInParent,
            int depth,
            HashSet<ActivityNodeModel> visited,
            List<TreeNodeInfo> entries,
            List<TreeEdgeInfo> edges)
        {
            if (!visited.Add(node)) return;

            bool isPortal = depth > 0 && context.HasDedicatedView(node);
            var adapter = AliveGraphContributionRegistry.GetPortAdapter(node);
            var ports = new List<GraphChildPort>();
            if (!isPortal)
            {
                adapter.CollectChildPorts(node, ports);
            }

            bool isCollapsed = !isPortal && ports.Count > 0 && context.Layout.IsCollapsed(key);
            int hiddenCount = isCollapsed ? CountDescendants(context, node, new HashSet<ActivityNodeModel> { node }) : 0;

            var info = new TreeNodeInfo(
                key,
                node,
                adapter,
                removeFromParent,
                reorderAction,
                replaceInParent,
                depth,
                isPortal,
                childPortCount: ports.Count,
                isCollapsed: isCollapsed,
                hiddenDescendantCount: hiddenCount);
            entries.Add(info);

            if (isPortal || isCollapsed) return;

            for (int i = 0; i < ports.Count; i++)
            {
                var port = ports[i];
                string childSeg = !string.IsNullOrWhiteSpace(port.Child.RawNodeId)
                    ? port.Child.RawNodeId
                    : $"child_{i}";
                string childKey = $"{key}/{childSeg}#{i}";

                edges.Add(new TreeEdgeInfo(key, childKey, port.PortLabel));

                CollectHierarchy(
                    context,
                    port.Child,
                    childKey,
                    port.RemoveAction,
                    port.ReorderAction,
                    port.ReplaceAction,
                    depth + 1,
                    visited,
                    entries,
                    edges);
            }
        }

        private static bool ComputeTreeLayout(
            GraphLayoutMetadata layout,
            List<TreeNodeInfo> entries,
            List<TreeEdgeInfo> edges,
            bool overwriteExisting)
        {
            if (entries.Count == 0) return false;

            var kidsMap = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            for (int i = 0; i < edges.Count; i++)
            {
                if (!kidsMap.TryGetValue(edges[i].FromKey, out var list))
                {
                    list = new List<string>();
                    kidsMap[edges[i].FromKey] = list;
                }

                list.Add(edges[i].ToKey);
            }

            bool anyWritten = false;
            float nextLeafY = 48f;

            float Place(string key, int depth)
            {
                float y;
                if (!kidsMap.TryGetValue(key, out var kids) || kids.Count == 0)
                {
                    y = nextLeafY;
                    nextLeafY += VerticalGap;
                }
                else
                {
                    float sum = 0f;
                    for (int i = 0; i < kids.Count; i++) sum += Place(kids[i], depth + 1);
                    y = sum / kids.Count;
                }

                if (overwriteExisting || layout.Find(key) == null)
                {
                    layout.SetPosition(key, new Vector2(48f + depth * HorizontalGap, y));
                    anyWritten = true;
                }

                return y;
            }

            Place(entries[0].Key, 0);
            return anyWritten;
        }

        private static string FormatCleanEdgeLabel(string rawLabel)
        {
            if (string.IsNullOrWhiteSpace(rawLabel) || rawLabel.StartsWith("#", StringComparison.Ordinal))
            {
                return string.Empty;
            }

            if (rawLabel.StartsWith("opt:", StringComparison.Ordinal)) return rawLabel.Substring(4);
            if (rawLabel.StartsWith("state:", StringComparison.Ordinal)) return rawLabel.Substring(6);
            if (rawLabel.StartsWith("act:", StringComparison.Ordinal)) return rawLabel.Substring(4);
            return rawLabel;
        }

        private sealed partial class TreeCanvasController
        {
            private readonly IAliveGraphViewContext _ctx;
            private readonly List<TreeNodeInfo> _entries = new List<TreeNodeInfo>(32);
            private readonly List<TreeEdgeInfo> _edges = new List<TreeEdgeInfo>(32);
            private readonly Dictionary<string, TreeNodeInfo> _entryByKey = new Dictionary<string, TreeNodeInfo>(StringComparer.Ordinal);
            private readonly Dictionary<string, List<string>> _childrenKeysByParent = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            private readonly Dictionary<string, VisualElement> _cardByKey = new Dictionary<string, VisualElement>(StringComparer.Ordinal);
            private readonly Dictionary<string, VisualElement> _cardSurfaceByKey = new Dictionary<string, VisualElement>(StringComparer.Ordinal);
            private readonly List<(TreeEdgeInfo Edge, Label Pill)> _edgePills = new List<(TreeEdgeInfo, Label)>(32);
            private readonly Dictionary<string, CardLiveWidgets> _liveWidgetsByKey = new Dictionary<string, CardLiveWidgets>(StringComparer.Ordinal);
            private readonly Dictionary<string, Color> _liveBorderByKey = new Dictionary<string, Color>(StringComparer.Ordinal);
            private readonly Dictionary<string, Color> _liveBgByKey = new Dictionary<string, Color>(StringComparer.Ordinal);
            private readonly Dictionary<string, Color> _liveEdgeColorByChildKey = new Dictionary<string, Color>(StringComparer.Ordinal);
            private readonly Dictionary<string, (string ParentKey, string PortLabel)> _incomingEdgeByChildKey = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
            private readonly Dictionary<string, string> _diagScratch = new Dictionary<string, string>(StringComparer.Ordinal);

            private readonly HashSet<string> _selectedKeys = new HashSet<string>(StringComparer.Ordinal);
            private string? _primarySelectedKey;

            private readonly VisualElement _viewport;
            private readonly VisualElement _gridLayer;
            private readonly VisualElement _edgesLayer;
            private readonly VisualElement _groupsLayer;
            private readonly VisualElement _edgeLabelsLayer;
            private readonly VisualElement _nodesLayer;
            private readonly VisualElement _marqueeOverlay;
            private readonly VisualElement _minimapHost;
            private readonly VisualElement _minimapCanvas;
            private Label? _zoomReadout;
            private Button? _snapBtn;
            private Button? _minimapBtn;

            private string? _lastClickKey;
            private double _lastClickTime;
            private bool _hasAnyLiveActive;
            private int _lastLiveActiveHash;
            private bool _spaceHeld;

            // Pan state
            private bool _isPanning;
            private int _panPointerId = -1;
            private Vector2 _panStartMouse;
            private Vector2 _panStartOffset;

            // Marquee box-select state
            private bool _isMarqueeSelecting;
            private int _marqueePointerId = -1;
            private Vector2 _marqueeStartViewport;
            private Vector2 _marqueeCurrentViewport;
            private bool _marqueeHasMoved;

            // Drag-and-drop wire creation & Re-Parent state
            private TreeNodeInfo? _wiringFromNode;
            private TreeNodeInfo? _wireDropTarget;
            private int _wirePointerId = -1;
            private Vector2 _wireCurrentViewportPos;

            // Minimap drag navigation
            private bool _isDraggingMinimap;
            private Rect _lastMinimapContentRect;

            public VisualElement Root => _viewport;

            private Vector2 Pan
            {
                get => _ctx.Layout.GetPan(_ctx.ScopeKeyPrefix);
                set => _ctx.Layout.SetPan(_ctx.ScopeKeyPrefix, value);
            }

            private float Zoom
            {
                get => _ctx.Layout.GetZoom(_ctx.ScopeKeyPrefix);
                set => _ctx.Layout.SetZoom(_ctx.ScopeKeyPrefix, value);
            }

            public TreeCanvasController(IAliveGraphViewContext ctx)
            {
                _ctx = ctx;

                _viewport = new VisualElement();
                _viewport.style.flexGrow = 1;
                _viewport.style.overflow = Overflow.Hidden;
                _viewport.style.backgroundColor = AliveStudioStyle.CanvasBg;
                _viewport.pickingMode = PickingMode.Position;
                _viewport.focusable = true;

                // Layer 1: Groups background (behind wires & cards)
                _groupsLayer = new VisualElement();
                _groupsLayer.style.position = Position.Absolute;
                _groupsLayer.style.left = 0;
                _groupsLayer.style.top = 0;
                _groupsLayer.style.transformOrigin = new TransformOrigin(0, 0, 0);
                _groupsLayer.pickingMode = PickingMode.Ignore;

                // Layer 1: Dedicated GPU-batched dot-matrix grid (repainted ONLY on Pan/Zoom — 0ms during node drag & Play Mode!)
                _gridLayer = new VisualElement();
                _gridLayer.style.position = Position.Absolute;
                _gridLayer.style.left = 0;
                _gridLayer.style.top = 0;
                _gridLayer.style.right = 0;
                _gridLayer.style.bottom = 0;
                _gridLayer.pickingMode = PickingMode.Ignore;
                _gridLayer.generateVisualContent += DrawGridLayer;
                _viewport.Add(_gridLayer);

                // Layer 2: Soft card shadows & bezier wires
                _edgesLayer = new VisualElement();
                _edgesLayer.style.position = Position.Absolute;
                _edgesLayer.style.left = 0;
                _edgesLayer.style.top = 0;
                _edgesLayer.style.right = 0;
                _edgesLayer.style.bottom = 0;
                _edgesLayer.pickingMode = PickingMode.Ignore;
                _edgesLayer.generateVisualContent += DrawEdgesAndShadows;
                _viewport.Add(_edgesLayer);
                _viewport.Add(_groupsLayer);

                // Layer 3: Centered wire labels
                _edgeLabelsLayer = new VisualElement();
                _edgeLabelsLayer.style.position = Position.Absolute;
                _edgeLabelsLayer.style.left = 0;
                _edgeLabelsLayer.style.top = 0;
                _edgeLabelsLayer.style.transformOrigin = new TransformOrigin(0, 0, 0);
                _edgeLabelsLayer.pickingMode = PickingMode.Ignore;
                _viewport.Add(_edgeLabelsLayer);

                // Layer 4: Node cards
                _nodesLayer = new VisualElement();
                _nodesLayer.style.position = Position.Absolute;
                _nodesLayer.style.left = 0;
                _nodesLayer.style.top = 0;
                _nodesLayer.style.transformOrigin = new TransformOrigin(0, 0, 0);
                _nodesLayer.pickingMode = PickingMode.Ignore;
                _viewport.Add(_nodesLayer);

                // Layer 5: Marquee box-selection rectangle
                _marqueeOverlay = new VisualElement();
                _marqueeOverlay.style.position = Position.Absolute;
                _marqueeOverlay.style.display = DisplayStyle.None;
                _marqueeOverlay.style.backgroundColor = new Color(0.28f, 0.56f, 0.92f, 0.14f);
                _marqueeOverlay.style.borderTopWidth = 1;
                _marqueeOverlay.style.borderBottomWidth = 1;
                _marqueeOverlay.style.borderLeftWidth = 1;
                _marqueeOverlay.style.borderRightWidth = 1;
                var mBorder = new Color(0.45f, 0.72f, 1.0f, 0.78f);
                _marqueeOverlay.style.borderTopColor = mBorder;
                _marqueeOverlay.style.borderBottomColor = mBorder;
                _marqueeOverlay.style.borderLeftColor = mBorder;
                _marqueeOverlay.style.borderRightColor = mBorder;
                _marqueeOverlay.style.borderTopLeftRadius = 3;
                _marqueeOverlay.style.borderTopRightRadius = 3;
                _marqueeOverlay.style.borderBottomLeftRadius = 3;
                _marqueeOverlay.style.borderBottomRightRadius = 3;
                _marqueeOverlay.pickingMode = PickingMode.Ignore;
                _viewport.Add(_marqueeOverlay);

                // Layer 6: Floating bottom-left Canvas HUD
                BuildFloatingHud();

                // Layer 7: Floating bottom-right interactive Minimap
                _minimapHost = new VisualElement();
                _minimapHost.AddToClassList("alive-minimap");
                _minimapHost.style.display = _ctx.Layout.showMinimap ? DisplayStyle.Flex : DisplayStyle.None;

                _minimapCanvas = new VisualElement();
                _minimapCanvas.style.flexGrow = 1;
                _minimapCanvas.generateVisualContent += DrawMinimap;
                _minimapHost.Add(_minimapCanvas);

                _minimapHost.RegisterCallback<PointerDownEvent>(OnMinimapPointerDown);
                _minimapHost.RegisterCallback<PointerMoveEvent>(OnMinimapPointerMove);
                _minimapHost.RegisterCallback<PointerUpEvent>(OnMinimapPointerUp);
                _viewport.Add(_minimapHost);

                // Pointer & keyboard handlers
                _viewport.RegisterCallback<PointerDownEvent>(OnViewportPointerDown, TrickleDown.TrickleDown);
                _viewport.RegisterCallback<PointerMoveEvent>(OnViewportPointerMove, TrickleDown.TrickleDown);
                _viewport.RegisterCallback<PointerUpEvent>(OnViewportPointerUp, TrickleDown.TrickleDown);
                _viewport.RegisterCallback<PointerCancelEvent>(OnViewportPointerLost);
                _viewport.RegisterCallback<PointerCaptureOutEvent>(OnViewportPointerLost);
                _viewport.RegisterCallback<WheelEvent>(OnViewportWheel, TrickleDown.TrickleDown);
                _viewport.RegisterCallback<KeyDownEvent>(OnViewportKeyDown);
                _viewport.RegisterCallback<KeyUpEvent>(evt => { if (evt.keyCode == KeyCode.Space) _spaceHeld = false; });

                bool needsInitialAutoFit = !_ctx.Layout.HasCamera(_ctx.ScopeKeyPrefix);
                BuildContents();

                if (needsInitialAutoFit)
                {
                    _viewport.schedule.Execute(FitAllNodes).ExecuteLater(20);
                }
            }

            private void BuildFloatingHud()
            {
                var hud = new VisualElement();
                hud.AddToClassList("alive-canvas-hud");

                hud.Add(MakeHudButton("−", "Zoom out", () => AdjustZoom(Zoom * 0.85f)));
                _zoomReadout = new Label($"{Mathf.RoundToInt(Zoom * 100f)}%");
                _zoomReadout.style.width = 40;
                _zoomReadout.style.unityTextAlign = TextAnchor.MiddleCenter;
                _zoomReadout.style.fontSize = 10.5f;
                _zoomReadout.style.color = new Color(0.75f, 0.80f, 0.90f);
                hud.Add(_zoomReadout);
                hud.Add(MakeHudButton("+", "Zoom in", () => AdjustZoom(Zoom * 1.18f)));

                hud.Add(MakeHudSep());
                hud.Add(MakeHudButton("Fit", "Fit all nodes in view (F)", FitAllNodes));
                hud.Add(MakeHudButton("Layout", "Recompute clean tree auto-layout", () => _ctx.AutoLayoutActiveView()));
                hud.Add(MakeHudSep());

                _snapBtn = MakeHudButton("Snap", "Toggle 16px Grid Snap", () =>
                {
                    _ctx.Layout.snapToGrid = !_ctx.Layout.snapToGrid;
                    _snapBtn?.EnableInClassList("alive-hud-btn--active", _ctx.Layout.snapToGrid);
                    _ctx.SaveLayoutOnly();
                });
                _snapBtn.EnableInClassList("alive-hud-btn--active", _ctx.Layout.snapToGrid);
                hud.Add(_snapBtn);

                _minimapBtn = MakeHudButton("Map", "Toggle interactive Minimap", () =>
                {
                    _ctx.Layout.showMinimap = !_ctx.Layout.showMinimap;
                    _minimapBtn?.EnableInClassList("alive-hud-btn--active", _ctx.Layout.showMinimap);
                    _minimapHost.style.display = _ctx.Layout.showMinimap ? DisplayStyle.Flex : DisplayStyle.None;
                    _ctx.SaveLayoutOnly();
                    _minimapCanvas.MarkDirtyRepaint();
                });
                _minimapBtn.EnableInClassList("alive-hud-btn--active", _ctx.Layout.showMinimap);
                hud.Add(_minimapBtn);

                hud.Add(MakeHudButton("+ Group", "Create a visual comment group box around selected nodes", CreateGroupFromSelectionOrDefault));
                _viewport.Add(hud);
            }

            private static Button MakeHudButton(string text, string tooltip, Action onClick)
            {
                var btn = new Button(onClick) { text = text, tooltip = tooltip };
                btn.AddToClassList("alive-hud-btn");
                return btn;
            }

            private static VisualElement MakeHudSep()
            {
                var sep = new VisualElement();
                sep.style.width = 1;
                sep.style.height = 14;
                sep.style.backgroundColor = new Color(0.22f, 0.26f, 0.34f);
                sep.style.marginLeft = 4;
                sep.style.marginRight = 4;
                return sep;
            }

            private void AdjustZoom(float targetZoom)
            {
                float oldZoom = Zoom;
                float newZoom = Mathf.Clamp(targetZoom, 0.35f, 2.0f);
                if (Mathf.Approximately(oldZoom, newZoom)) return;
                float vw = Mathf.Max(400f, _viewport.resolvedStyle.width);
                float vh = Mathf.Max(300f, _viewport.resolvedStyle.height);
                Vector2 center = new Vector2(vw * 0.5f, vh * 0.5f);
                Vector2 canvasPoint = (center - Pan) / oldZoom;
                Pan = center - canvasPoint * newZoom;
                Zoom = newZoom;
                ApplyTransform();
                RepaintAll();
                _ctx.SaveLayoutOnly();
            }

            private void BuildContents()
            {
                _entries.Clear();
                _edges.Clear();
                _entryByKey.Clear();
                _childrenKeysByParent.Clear();
                _cardByKey.Clear();
                _liveWidgetsByKey.Clear();
                _incomingEdgeByChildKey.Clear();
                _nodesLayer.Clear();
                _edgeLabelsLayer.Clear();
                _groupsLayer.Clear();

                CollectHierarchy(_ctx, _ctx.ScopeRoot, _ctx.ScopeKeyPrefix, null, null, null, 0,
                    new HashSet<ActivityNodeModel>(), _entries, _edges);

                for (int i = 0; i < _edges.Count; i++)
                {
                    _incomingEdgeByChildKey[_edges[i].ToKey] = (_edges[i].FromKey, _edges[i].Label);
                    if (!_childrenKeysByParent.TryGetValue(_edges[i].FromKey, out var kids))
                    {
                        kids = new List<string>(4);
                        _childrenKeysByParent[_edges[i].FromKey] = kids;
                    }

                    kids.Add(_edges[i].ToKey);
                }

                for (int i = 0; i < _entries.Count; i++)
                {
                    _entryByKey[_entries[i].Key] = _entries[i];
                }

                if (ComputeTreeLayout(_ctx.Layout, _entries, _edges, overwriteExisting: false))
                {
                    _ctx.SaveLayoutOnly();
                }

                RebuildGroups();

                for (int i = 0; i < _entries.Count; i++)
                {
                    var e = _entries[i];
                    e.Position = _ctx.Layout.GetOrCreate(e.Key, new Vector2(48f + e.Depth * HorizontalGap, 48f + i * VerticalGap)).position;
                    var card = CreateCard(e);
                    _cardByKey[e.Key] = card;
                    _nodesLayer.Add(card);
                }

                RebuildEdgeLabels();
                ApplyTransform();
                RepaintAll();
            }

        }

        public static void DrawGrid(Painter2D painter, float w, float h, Vector2 pan, float zoom)
            => AliveStudioStyle.DrawDotMatrixGrid(painter, w, h, pan, zoom);

        public static void DrawBezierWire(Painter2D painter, Vector2 p0, Vector2 p3, Color color, float zoom, bool animateFlow = false, float lineWidth = 2.0f)
        {
            float tangent = Mathf.Max(48f * zoom, Mathf.Abs(p3.x - p0.x) * 0.45f);
            Vector2 p1 = p0 + new Vector2(tangent, 0f);
            Vector2 p2 = p3 - new Vector2(tangent, 0f);

            // Subtle dark halo underneath so wires stay crisp over dots and crossing cables
            painter.strokeColor = new Color(0.05f, 0.06f, 0.09f, 0.72f);
            painter.lineWidth = lineWidth + 2.2f;
            painter.BeginPath();
            painter.MoveTo(p0);
            painter.BezierCurveTo(p1, p2, p3);
            painter.Stroke();

            painter.strokeColor = color;
            painter.lineWidth = lineWidth;
            painter.BeginPath();
            painter.MoveTo(p0);
            painter.BezierCurveTo(p1, p2, p3);
            painter.Stroke();

            if (animateFlow)
            {
                float phase = (float)((EditorApplication.timeSinceStartup * 0.72) % 1.0);
                float radius = 3.4f * Mathf.Clamp(zoom, 0.7f, 1.2f);
                painter.fillColor = Color.Lerp(color, Color.white, 0.55f);

                for (int k = 0; k < 2; k++)
                {
                    float t = (phase + k * 0.5f) % 1.0f;
                    Vector2 pt = EvalCubic(p0, p1, p2, p3, t);
                    painter.BeginPath();
                    painter.Arc(pt, radius, 0f, 360f);
                    painter.Fill();
                }
            }
        }

        private static Vector2 EvalCubic(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float t)
        {
            float u = 1f - t;
            return u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3;
        }

        private sealed class TreeNodeInfo
        {
            public readonly string Key;
            public readonly ActivityNodeModel Model;
            public readonly IAliveGraphPortAdapter PortAdapter;
            public readonly Action? RemoveFromParent;
            public readonly Action<int>? ReorderAction;
            public readonly Action<ActivityNodeModel>? ReplaceInParent;
            public readonly int Depth;
            public readonly bool IsPortal;
            public readonly int ChildPortCount;
            public readonly bool IsCollapsed;
            public readonly int HiddenDescendantCount;
            public Vector2 Position;

            public TreeNodeInfo(
                string key,
                ActivityNodeModel model,
                IAliveGraphPortAdapter adapter,
                Action? removeFromParent,
                Action<int>? reorderAction,
                Action<ActivityNodeModel>? replaceInParent,
                int depth,
                bool isPortal,
                int childPortCount,
                bool isCollapsed,
                int hiddenDescendantCount)
            {
                Key = key;
                Model = model;
                PortAdapter = adapter;
                RemoveFromParent = removeFromParent;
                ReorderAction = reorderAction;
                ReplaceInParent = replaceInParent;
                Depth = depth;
                IsPortal = isPortal;
                ChildPortCount = childPortCount;
                IsCollapsed = isCollapsed;
                HiddenDescendantCount = hiddenDescendantCount;
            }
        }

        private readonly struct CardLiveWidgets
        {
            public readonly Label StatusBadge;
            public readonly VisualElement ScoreContainer;
            public readonly VisualElement ScoreFill;
            public readonly Label ScoreLabel;

            public CardLiveWidgets(Label statusBadge, VisualElement scoreContainer, VisualElement scoreFill, Label scoreLabel)
                => (StatusBadge, ScoreContainer, ScoreFill, ScoreLabel) = (statusBadge, scoreContainer, scoreFill, scoreLabel);
        }

        private readonly struct TreeEdgeInfo
        {
            public readonly string FromKey;
            public readonly string ToKey;
            public readonly string Label;
            public TreeEdgeInfo(string fromKey, string toKey, string label) => (FromKey, ToKey, Label) = (fromKey, toKey, label);
        }
    }
}
