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
            // ==================== NODE CARDS (CRISP, ZERO CORNER ARTIFACTS, ZERO DEAD BOTTOM SPACE) ====================

            private VisualElement CreateCard(TreeNodeInfo info)
            {
                var nodeType = info.Model.GetType();
                Color accent = AliveGraphContributionRegistry.GetAccentColor(nodeType);
                string title = AliveGraphContributionRegistry.GetDisplayName(nodeType);
                string badge = AliveGraphContributionRegistry.GetBadge(nodeType);
                string tooltip = AliveGraphContributionRegistry.GetTooltip(nodeType);
                string summary = AliveGraphContributionRegistry.GetNodeSummary(info.Model);

                // Wrapper holds the clipped card + outside port dots so ports are NEVER clipped by overflow:hidden!
                var wrapper = new VisualElement();
                wrapper.style.position = Position.Absolute;
                wrapper.style.left = info.Position.x;
                wrapper.style.top = info.Position.y;
                wrapper.style.width = NodeWidth;
                wrapper.pickingMode = PickingMode.Ignore;

                var card = new VisualElement();
                card.AddToClassList("alive-node-card");
                if (info.Model.IsMuted) card.AddToClassList("alive-node-card--muted");
                card.name = "alive-card-surface";
                card.tooltip = string.IsNullOrWhiteSpace(tooltip)
                    ? $"{title} (id: {info.Model.NodeId.Value})"
                    : $"{title} (id: {info.Model.NodeId.Value})\n{tooltip}";
                card.style.width = NodeWidth;
                card.style.minHeight = NodeMinHeight;
                card.style.backgroundColor = AliveStudioStyle.CardBg;

                // Clean top accent stripe inside overflow:hidden card (ZERO corner spike artifacts!)
                var stripe = new VisualElement();
                stripe.style.height = 3;
                stripe.style.backgroundColor = info.Model.IsMuted ? new Color(0.45f, 0.48f, 0.54f) : accent;
                card.Add(stripe);

                // Header
                var header = new VisualElement();
                header.style.flexDirection = FlexDirection.Row;
                header.style.alignItems = Align.Center;
                header.style.justifyContent = Justify.SpaceBetween;
                header.style.backgroundColor = new Color(accent.r * 0.16f, accent.g * 0.16f, accent.b * 0.16f, 0.85f);
                header.style.paddingLeft = 9;
                header.style.paddingRight = 7;
                header.style.paddingTop = 5;
                header.style.paddingBottom = 5;

                var leftHeader = new VisualElement();
                leftHeader.style.flexDirection = FlexDirection.Row;
                leftHeader.style.alignItems = Align.Center;
                leftHeader.style.flexShrink = 1;
                leftHeader.style.overflow = Overflow.Hidden;

                // Inline Collapse / Expand toggle for containers with children
                if (!info.IsPortal && info.ChildPortCount > 0)
                {
                    var collapseBtn = new Button(() =>
                    {
                        _ctx.Layout.SetCollapsed(info.Key, !info.IsCollapsed);
                        _ctx.SaveLayoutOnly();
                        BuildContents();
                    })
                    {
                        text = info.IsCollapsed ? "▸" : "▾",
                        tooltip = info.IsCollapsed ? "Expand subtree" : "Collapse subtree"
                    };
                    collapseBtn.style.width = 16;
                    collapseBtn.style.height = 16;
                    collapseBtn.style.paddingLeft = 0;
                    collapseBtn.style.paddingRight = 0;
                    collapseBtn.style.paddingTop = 0;
                    collapseBtn.style.paddingBottom = 0;
                    collapseBtn.style.marginRight = 4;
                    collapseBtn.style.fontSize = 10;
                    collapseBtn.style.borderTopWidth = 0;
                    collapseBtn.style.borderBottomWidth = 0;
                    collapseBtn.style.borderLeftWidth = 0;
                    collapseBtn.style.borderRightWidth = 0;
                    collapseBtn.style.backgroundColor = Color.clear;
                    collapseBtn.style.color = new Color(0.75f, 0.82f, 0.92f);
                    leftHeader.Add(collapseBtn);
                }

                var titleLbl = new Label(title);
                titleLbl.style.unityFontStyleAndWeight = FontStyle.Bold;
                titleLbl.style.fontSize = 11.5f;
                titleLbl.style.color = new Color(0.94f, 0.96f, 1.0f);
                titleLbl.style.overflow = Overflow.Hidden;
                titleLbl.style.textOverflow = TextOverflow.Ellipsis;
                titleLbl.style.whiteSpace = WhiteSpace.NoWrap;
                titleLbl.style.flexShrink = 1;
                leftHeader.Add(titleLbl);
                header.Add(leftHeader);

                var badgeLbl = new Label(info.Model.IsMuted ? "MUTED" : badge);
                badgeLbl.AddToClassList("alive-badge-pill");
                badgeLbl.style.color = info.Model.IsMuted ? new Color(0.95f, 0.74f, 0.34f) : accent;
                badgeLbl.style.backgroundColor = info.Model.IsMuted
                    ? new Color(0.35f, 0.25f, 0.10f, 0.85f)
                    : new Color(accent.r * 0.15f, accent.g * 0.15f, accent.b * 0.15f, 0.9f);
                badgeLbl.style.flexShrink = 0;
                badgeLbl.style.marginLeft = 5;
                header.Add(badgeLbl);
                card.Add(header);

                // Compact Body (no reserved empty button strip!)
                var body = new VisualElement();
                body.style.paddingLeft = 9;
                body.style.paddingRight = 9;
                body.style.paddingTop = 4;
                body.style.paddingBottom = 7;

                string pillText = !string.IsNullOrWhiteSpace(summary) ? summary : info.Model.NodeId.Value;
                var summaryPill = new Label(pillText);
                summaryPill.AddToClassList("alive-node-pill");
                body.Add(summaryPill);

                if (info.IsCollapsed)
                {
                    var collapsedBadge = new Label($"▸ {info.HiddenDescendantCount} hidden node{(info.HiddenDescendantCount == 1 ? "" : "s")}");
                    collapsedBadge.style.fontSize = 9.5f;
                    collapsedBadge.style.color = accent;
                    collapsedBadge.style.marginTop = 4;
                    body.Add(collapsedBadge);
                }

                // Play Mode live status pill (hidden in Edit Mode)
                var liveBadge = new Label();
                liveBadge.style.display = DisplayStyle.None;
                liveBadge.AddToClassList("alive-badge-pill");
                liveBadge.style.color = Color.white;
                liveBadge.style.marginTop = 4;
                liveBadge.style.alignSelf = Align.FlexStart;
                body.Add(liveBadge);

                // Play Mode live Utility score bar
                var scoreContainer = new VisualElement();
                scoreContainer.style.display = DisplayStyle.None;
                scoreContainer.style.marginTop = 5;

                var scoreLbl = new Label();
                scoreLbl.style.fontSize = 9.5f;
                scoreLbl.style.color = new Color(0.75f, 0.88f, 0.98f);
                scoreLbl.style.marginBottom = 2;
                scoreContainer.Add(scoreLbl);

                var scoreTrack = new VisualElement();
                scoreTrack.style.height = 5;
                scoreTrack.style.backgroundColor = new Color(0.08f, 0.10f, 0.14f);
                scoreTrack.style.borderTopLeftRadius = 3;
                scoreTrack.style.borderTopRightRadius = 3;
                scoreTrack.style.borderBottomLeftRadius = 3;
                scoreTrack.style.borderBottomRightRadius = 3;
                scoreTrack.style.overflow = Overflow.Hidden;

                var scoreFill = new VisualElement();
                scoreFill.style.height = 5;
                scoreFill.style.width = Length.Percent(0f);
                scoreFill.style.backgroundColor = AliveStudioStyle.RoleFlow;
                scoreTrack.Add(scoreFill);
                scoreContainer.Add(scoreTrack);
                body.Add(scoreContainer);

                _liveWidgetsByKey[info.Key] = new CardLiveWidgets(liveBadge, scoreContainer, scoreFill, scoreLbl);

                IAliveExternalAssetPortal? externalPortal = null;
                bool hasExternalPortal = !info.IsPortal && AliveGraphContributionRegistry.TryFindExternalPortal(info.Model, out externalPortal);

                if (info.IsPortal)
                {
                    var portalRow = new VisualElement();
                    portalRow.style.flexDirection = FlexDirection.Row;
                    portalRow.style.alignItems = Align.Center;
                    portalRow.style.justifyContent = Justify.SpaceBetween;
                    portalRow.style.marginTop = 5;

                    var portalHint = new Label("Double-click to open");
                    portalHint.style.fontSize = 9.5f;
                    portalHint.style.color = new Color(0.58f, 0.65f, 0.76f);
                    portalRow.Add(portalHint);

                    var openBtn = new Button(() => _ctx.DrillInto(info.Model, $"{title} ({info.Model.NodeId.Value})", info.Key))
                    { text = "Open ↗" };
                    openBtn.AddToClassList("alive-mini-btn");
                    openBtn.style.height = 18;
                    openBtn.style.marginRight = 0;
                    portalRow.Add(openBtn);
                    body.Add(portalRow);
                }
                else if (hasExternalPortal)
                {
                    var capturedPortal = externalPortal!;
                    var extRow = new VisualElement();
                    extRow.style.flexDirection = FlexDirection.Row;
                    extRow.style.alignItems = Align.Center;
                    extRow.style.justifyContent = Justify.SpaceBetween;
                    extRow.style.marginTop = 5;

                    var extHint = new Label("Reusable asset");
                    extHint.style.fontSize = 9.5f;
                    extHint.style.color = new Color(0.58f, 0.65f, 0.76f);
                    extRow.Add(extHint);

                    var openAssetBtn = new Button(() => capturedPortal.Open(info.Model))
                    { text = capturedPortal.GetActionLabel(info.Model) };
                    openAssetBtn.AddToClassList("alive-mini-btn");
                    openAssetBtn.style.height = 18;
                    openAssetBtn.style.marginRight = 0;
                    extRow.Add(openAssetBtn);
                    body.Add(extRow);
                }

                var note = _ctx.Layout.Find(info.Key)?.note;
                if (!string.IsNullOrWhiteSpace(note))
                {
                    var noteLbl = new Label(note);
                    noteLbl.style.fontSize = 9.5f;
                    noteLbl.style.color = new Color(0.88f, 0.78f, 0.48f);
                    noteLbl.style.whiteSpace = WhiteSpace.Normal;
                    noteLbl.style.marginTop = 4;
                    body.Add(noteLbl);
                }

                card.Add(body);
                wrapper.Add(card);

                // Clean aligned Input Port (left)
                if (info.Depth > 0)
                {
                    var inPort = CreatePortDot(accent, isOutput: false, isConnected: true);
                    inPort.style.left = -5;
                    inPort.style.top = PortCenterY - 5;
                    wrapper.Add(inPort);
                }

                // Clean aligned Output Port (right) — subtle when optional/unconnected, bright when connected!
                if (!info.IsPortal && info.PortAdapter.CanAcceptChildren(info.Model))
                {
                    bool hasKids = info.ChildPortCount > 0;
                    var outPort = CreatePortDot(accent, isOutput: true, isConnected: hasKids);
                    outPort.style.right = -5;
                    outPort.style.top = PortCenterY - 5;
                    outPort.tooltip = hasKids
                        ? "Drag wire to add & connect another child"
                        : "Optional child port — drag wire into canvas to connect";
                    outPort.RegisterCallback<PointerDownEvent>(evt =>
                    {
                        if (evt.button != 0 || evt.altKey) return;
                        _wiringFromNode = info;
                        _wirePointerId = evt.pointerId;
                        _wireCurrentViewportPos = _viewport.WorldToLocal(evt.position);
                        _viewport.CapturePointer(evt.pointerId);
                        RepaintAll();
                        evt.StopPropagation();
                    });
                    wrapper.Add(outPort);
                }

                // Right-click Context Menu on any node!
                card.RegisterCallback<ContextClickEvent>(evt =>
                {
                    if (!_selectedKeys.Contains(info.Key))
                    {
                        SelectSingle(info);
                    }

                    ShowNodeContextMenu(info, evt.mousePosition);
                    evt.StopPropagation();
                });

                // Card Drag (supports multi-select + Shift+Drag subtree!) + Native Double-Click Drill-Down
                bool dragArmed = false;
                bool hasMoved = false;
                Vector2 dragStartMouse = Vector2.zero;
                Vector2 lastAppliedDelta = new Vector2(float.NaN, float.NaN);
                var dragBatch = new List<(TreeNodeInfo Node, Vector2 StartPos)>(8);
                bool canDrill = info.IsPortal || (info.Depth > 0 && info.PortAdapter.CanAcceptChildren(info.Model));

                _cardSurfaceByKey[info.Key] = card;

                card.RegisterCallback<PointerDownEvent>(evt =>
                {
                    if (evt.button != 0 || evt.altKey || _spaceHeld) return;
                    if (IsInsideButton(evt.target as VisualElement)) return;

                    double now = EditorApplication.timeSinceStartup;
                    bool isDoubleClick = evt.clickCount >= 2 ||
                                         (string.Equals(_lastClickKey, info.Key, StringComparison.Ordinal) && now - _lastClickTime < 0.45);

                    if (isDoubleClick && (canDrill || hasExternalPortal))
                    {
                        _lastClickKey = null;
                        _lastClickTime = 0.0;
                        dragArmed = false;
                        hasMoved = false;
                        if (hasExternalPortal) externalPortal!.Open(info.Model);
                        else _ctx.DrillInto(info.Model, $"{title} ({info.Model.NodeId.Value})", info.Key);
                        evt.StopPropagation();
                        return;
                    }

                    _lastClickKey = info.Key;
                    _lastClickTime = now;

                    if (evt.shiftKey)
                    {
                        if (!_selectedKeys.Add(info.Key) && _selectedKeys.Count > 1)
                        {
                            _selectedKeys.Remove(info.Key);
                        }

                        _primarySelectedKey = info.Key;
                        HighlightSelection();
                        _ctx.SelectNode(info.Model, info.Key);
                    }
                    else if (!_selectedKeys.Contains(info.Key))
                    {
                        SelectSingle(info);
                    }
                    else
                    {
                        _primarySelectedKey = info.Key;
                        HighlightSelection();
                        _ctx.SelectNode(info.Model, info.Key);
                    }

                    // Build drag set: all selected nodes, plus entire subtree if Shift is held!
                    dragBatch.Clear();
                    var keysToMove = new HashSet<string>(_selectedKeys, StringComparer.Ordinal);
                    if (evt.shiftKey)
                    {
                        CollectSubtreeKeys(info.Key, keysToMove);
                    }

                    foreach (var k in keysToMove)
                    {
                        if (_entryByKey.TryGetValue(k, out var n))
                        {
                            dragBatch.Add((n, n.Position));
                        }
                    }

                    dragArmed = true;
                    hasMoved = false;
                    dragStartMouse = evt.position;
                    lastAppliedDelta = new Vector2(float.NaN, float.NaN);
                    card.CapturePointer(evt.pointerId);
                    evt.StopPropagation();
                });

                card.RegisterCallback<PointerMoveEvent>(evt =>
                {
                    if (!dragArmed) return;

                    if (evt.pressedButtons == 0)
                    {
                        dragArmed = false;
                        if (card.HasPointerCapture(evt.pointerId)) card.ReleasePointer(evt.pointerId);
                        if (hasMoved) _ctx.SaveLayoutOnly();
                        hasMoved = false;
                        return;
                    }

                    Vector2 screenDelta = (Vector2)evt.position - dragStartMouse;
                    if (!hasMoved && screenDelta.sqrMagnitude < DragThresholdPx * DragThresholdPx) return;
                    hasMoved = true;

                    float z = Mathf.Max(0.25f, Zoom);
                    Vector2 delta = screenDelta / z;
                    Vector2 primaryStart = info.Position;
                    for (int i = 0; i < dragBatch.Count; i++)
                    {
                        if (ReferenceEquals(dragBatch[i].Node, info))
                        {
                            primaryStart = dragBatch[i].StartPos;
                            break;
                        }
                    }

                    Vector2 primaryTarget = SnapIfEnabled(primaryStart + delta);
                    Vector2 appliedDelta = primaryTarget - primaryStart;
                    if (appliedDelta == lastAppliedDelta)
                    {
                        evt.StopPropagation();
                        return;
                    }

                    lastAppliedDelta = appliedDelta;
                    for (int i = 0; i < dragBatch.Count; i++)
                    {
                        var item = dragBatch[i];
                        Vector2 p = item.StartPos + appliedDelta;
                        item.Node.Position = p;
                        _ctx.Layout.SetPosition(item.Node.Key, p);
                        if (_cardByKey.TryGetValue(item.Node.Key, out var w))
                        {
                            w.style.left = p.x;
                            w.style.top = p.y;
                        }
                    }

                    UpdateEdgeLabelPositions();
                    RepaintEdgesOnly(includeMinimap: true);
                    evt.StopPropagation();
                });

                card.RegisterCallback<PointerUpEvent>(evt =>
                {
                    if (!dragArmed) return;
                    dragArmed = false;
                    if (card.HasPointerCapture(evt.pointerId)) card.ReleasePointer(evt.pointerId);
                    if (hasMoved) _ctx.SaveLayoutOnly();
                    hasMoved = false;
                    evt.StopPropagation();
                });

                card.RegisterCallback<PointerCancelEvent>(_ =>
                {
                    if (dragArmed && hasMoved) _ctx.SaveLayoutOnly();
                    dragArmed = false;
                    hasMoved = false;
                });

                return wrapper;
            }

            private void CollectSubtreeKeys(string rootKey, HashSet<string> output)
            {
                output.Add(rootKey);
                if (!_childrenKeysByParent.TryGetValue(rootKey, out var kids)) return;
                for (int i = 0; i < kids.Count; i++)
                {
                    CollectSubtreeKeys(kids[i], output);
                }
            }

            private Vector2 SnapIfEnabled(Vector2 pos)
            {
                if (!_ctx.Layout.snapToGrid) return pos;
                return new Vector2(
                    Mathf.Round(pos.x / GridSnapStep) * GridSnapStep,
                    Mathf.Round(pos.y / GridSnapStep) * GridSnapStep);
            }

            private void SelectSingle(TreeNodeInfo info)
            {
                _selectedKeys.Clear();
                _selectedKeys.Add(info.Key);
                _primarySelectedKey = info.Key;
                HighlightSelection();
                _ctx.SelectNode(info.Model, info.Key);
            }

            // ==================== CONTEXT MENUS (WRAP WITH, MUTE, COLLAPSE, GROUP, ALIGN) ====================

            private void ShowNodeContextMenu(TreeNodeInfo info, Vector2 mousePos)
            {
                var menu = new GenericMenu();
                string title = AliveGraphContributionRegistry.GetDisplayName(info.Model.GetType());

                if (info.IsPortal || (info.Depth > 0 && info.PortAdapter.CanAcceptChildren(info.Model)))
                {
                    menu.AddItem(new GUIContent(info.IsPortal ? "Open Portal Canvas ↗" : "Focus Scope ↗"), false,
                        () => _ctx.DrillInto(info.Model, $"{title} ({info.Model.NodeId.Value})", info.Key));
                }

                if (!info.IsPortal && info.PortAdapter.CanAcceptChildren(info.Model))
                {
                    menu.AddItem(new GUIContent("Add Child Node..."), false,
                        () => OpenAddChildPalette(new Rect(mousePos.x, mousePos.y, 1f, 1f), info, null));
                }

                // Extensible "Wrap With..." — discovers all container/decorator ActivityNodeModels dynamically!
                bool canWrap = info.ReplaceInParent != null || (info.Depth == 0 && ReferenceEquals(info.Model, _ctx.Asset.RootNode));
                if (canWrap)
                {
                    var allTypes = AliveGraphContributionRegistry.GetAllCreatableNodeModelTypes();
                    for (int i = 0; i < allTypes.Count; i++)
                    {
                        var wt = allTypes[i];
                        if (wt == info.Model.GetType()) continue;
                        if (Activator.CreateInstance(wt) is ActivityNodeModel probe)
                        {
                            var probeAdapter = AliveGraphContributionRegistry.GetPortAdapter(probe);
                            if (probeAdapter.CanAcceptChildren(probe) && !_ctx.HasDedicatedView(probe))
                            {
                                string wName = AliveGraphContributionRegistry.GetDisplayName(wt);
                                string wCat = AliveGraphContributionRegistry.GetCategory(wt);
                                var capturedType = wt;
                                menu.AddItem(new GUIContent($"Wrap With/{wCat}/{wName}"), false, () => WrapNodeWith(info, capturedType));
                            }
                        }
                    }
                }

                menu.AddSeparator("");

                menu.AddItem(new GUIContent(info.Model.IsMuted ? "Unmute Node (Ctrl+M)" : "Mute / Bypass Node (Ctrl+M)"), info.Model.IsMuted, () =>
                {
                    Undo.RecordObject(_ctx.Asset, "Toggle Mute Node");
                    info.Model.IsMuted = !info.Model.IsMuted;
                    _ctx.Asset.InvalidateCompiledCache();
                    _ctx.SaveAndRefresh(true);
                });

                if (!info.IsPortal && info.ChildPortCount > 0)
                {
                    menu.AddItem(new GUIContent(info.IsCollapsed ? "Expand Subtree" : "Collapse Subtree"), info.IsCollapsed, () =>
                    {
                        _ctx.Layout.SetCollapsed(info.Key, !info.IsCollapsed);
                        _ctx.SaveLayoutOnly();
                        BuildContents();
                    });
                }

                if (info.ReorderAction != null)
                {
                    menu.AddItem(new GUIContent("Order/Move Up ▲"), false, () =>
                    {
                        Undo.RecordObject(_ctx.Asset, "Move Node Up");
                        info.ReorderAction(-1);
                        _ctx.SaveAndRefresh(true);
                    });
                    menu.AddItem(new GUIContent("Order/Move Down ▼"), false, () =>
                    {
                        Undo.RecordObject(_ctx.Asset, "Move Node Down");
                        info.ReorderAction(+1);
                        _ctx.SaveAndRefresh(true);
                    });
                }

                menu.AddSeparator("");
                menu.AddItem(new GUIContent("Create Group Around Selection"), false, CreateGroupFromSelectionOrDefault);

                if (_selectedKeys.Count >= 2)
                {
                    menu.AddItem(new GUIContent("Align Selected/Align Horizontally (Same Y)"), false, () => AlignSelected(vertical: false));
                    menu.AddItem(new GUIContent("Align Selected/Align Vertically (Same X)"), false, () => AlignSelected(vertical: true));
                }

                if (info.RemoveFromParent != null)
                {
                    menu.AddSeparator("");
                    menu.AddItem(new GUIContent("Delete Node"), false, () =>
                    {
                        Undo.RecordObject(_ctx.Asset, "Remove Alive Node");
                        info.RemoveFromParent();
                        _selectedKeys.Clear();
                        _primarySelectedKey = null;
                        _ctx.SelectNode(null, null);
                        _ctx.SaveAndRefresh(true);
                    });
                }

                menu.ShowAsContext();
            }

            private void ShowCanvasContextMenu(Vector2 mousePos)
            {
                var menu = new GenericMenu();
                if (_entries.Count > 0 && _entries[0].PortAdapter.CanAcceptChildren(_entries[0].Model))
                {
                    float z = Mathf.Max(0.25f, Zoom);
                    Vector2 dropPos = (_viewport.WorldToLocal(mousePos) - Pan) / z;
                    menu.AddItem(new GUIContent("Add Child to Root..."), false,
                        () => OpenAddChildPalette(new Rect(mousePos.x, mousePos.y, 1f, 1f), _entries[0], dropPos));
                }

                menu.AddItem(new GUIContent("Create Group Box"), false, CreateGroupFromSelectionOrDefault);
                menu.AddSeparator("");
                menu.AddItem(new GUIContent("Auto Layout"), false, () => _ctx.AutoLayoutActiveView());
                menu.AddItem(new GUIContent("Fit View (F)"), false, FitAllNodes);
                menu.ShowAsContext();
            }

            private void WrapNodeWith(TreeNodeInfo target, Type wrapperType)
            {
                if (Activator.CreateInstance(wrapperType) is not ActivityNodeModel wrapper) return;
                wrapper.RawNodeId = $"{wrapperType.Name.Replace("NodeModel", "").ToLowerInvariant()}_{target.Model.NodeId.Value}";

                var wrapperAdapter = AliveGraphContributionRegistry.GetPortAdapter(wrapper);
                if (!wrapperAdapter.TryAttachChild(wrapper, target.Model))
                {
                    _ctx.SetStatus($"'{wrapperType.Name}' could not wrap '{target.Model.NodeId}'.", isError: true);
                    return;
                }

                if (target.ReplaceInParent != null)
                {
                    Undo.RecordObject(_ctx.Asset, "Wrap Alive Node");
                    target.ReplaceInParent(wrapper);
                    _ctx.Asset.InvalidateCompiledCache();
                    _ctx.SaveAndRefresh(true);
                }
                else if (target.Depth == 0 && ReferenceEquals(target.Model, _ctx.Asset.RootNode))
                {
                    _ctx.ReplaceRootNode(wrapper);
                }

                _ctx.SetStatus($"Wrapped '{target.Model.NodeId}' with {AliveGraphContributionRegistry.GetDisplayName(wrapperType)}.", isError: false);
            }

            private void AlignSelected(bool vertical)
            {
                if (_selectedKeys.Count < 2) return;
                float avg = 0f;
                int count = 0;
                foreach (var k in _selectedKeys)
                {
                    if (!_entryByKey.TryGetValue(k, out var info)) continue;
                    avg += vertical ? info.Position.x : info.Position.y;
                    count++;
                }

                if (count < 2) return;
                avg /= count;
                if (_ctx.Layout.snapToGrid) avg = Mathf.Round(avg / GridSnapStep) * GridSnapStep;

                foreach (var k in _selectedKeys)
                {
                    if (!_entryByKey.TryGetValue(k, out var info)) continue;
                    info.Position = vertical ? new Vector2(avg, info.Position.y) : new Vector2(info.Position.x, avg);
                    _ctx.Layout.SetPosition(k, info.Position);
                    if (_cardByKey.TryGetValue(k, out var w))
                    {
                        w.style.left = info.Position.x;
                        w.style.top = info.Position.y;
                    }
                }

                UpdateEdgeLabelPositions();
                RepaintEdgesOnly(includeMinimap: true);
                _ctx.SaveLayoutOnly();
            }

            private void OpenAddChildPalette(Rect anchorRect, TreeNodeInfo parentInfo, Vector2? dropPosition)
            {
                _ctx.OpenNodePalette(anchorRect, chosenType =>
                {
                    Undo.RecordObject(_ctx.Asset, "Add Child Alive Node");
                    if (Activator.CreateInstance(chosenType) is not ActivityNodeModel childInst) return;
                    childInst.RawNodeId = $"{chosenType.Name.Replace("NodeModel", "").ToLowerInvariant()}_{UnityEngine.Random.Range(10, 99)}";
                    if (parentInfo.PortAdapter.TryAttachChild(parentInfo.Model, childInst))
                    {
                        var ports = new List<GraphChildPort>();
                        parentInfo.PortAdapter.CollectChildPorts(parentInfo.Model, ports);
                        int newIdx = Mathf.Max(0, ports.Count - 1);
                        string childKey = $"{parentInfo.Key}/{childInst.RawNodeId}#{newIdx}";

                        Vector2 targetPos = SnapIfEnabled(dropPosition ?? new Vector2(
                            parentInfo.Position.x + HorizontalGap,
                            parentInfo.Position.y + newIdx * VerticalGap * 0.8f));
                        _ctx.Layout.SetPosition(childKey, targetPos);
                        _ctx.Layout.SetCollapsed(parentInfo.Key, false);
                        _ctx.SaveAndRefresh(true);
                    }
                });
            }


            private static VisualElement CreatePortDot(Color accent, bool isOutput, bool isConnected)
            {
                var dot = new VisualElement();
                dot.style.position = Position.Absolute;
                dot.style.width = 10;
                dot.style.height = 10;
                dot.style.borderTopLeftRadius = 5;
                dot.style.borderTopRightRadius = 5;
                dot.style.borderBottomLeftRadius = 5;
                dot.style.borderBottomRightRadius = 5;
                dot.style.backgroundColor = isOutput
                    ? (isConnected ? accent : new Color(accent.r, accent.g, accent.b, 0.35f))
                    : new Color(0.18f, 0.22f, 0.29f);
                dot.style.borderTopWidth = 1.5f;
                dot.style.borderBottomWidth = 1.5f;
                dot.style.borderLeftWidth = 1.5f;
                dot.style.borderRightWidth = 1.5f;
                Color ring = isConnected ? new Color(0.84f, 0.89f, 0.96f, 0.92f) : new Color(0.55f, 0.62f, 0.74f, 0.48f);
                dot.style.borderTopColor = ring;
                dot.style.borderBottomColor = ring;
                dot.style.borderLeftColor = ring;
                dot.style.borderRightColor = ring;
                return dot;
            }
        }
    }
}
