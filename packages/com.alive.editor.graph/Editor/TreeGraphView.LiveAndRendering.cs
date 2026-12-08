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
            // ==================== CENTERED CLEAN EDGE LABELS ====================

            private void RebuildEdgeLabels()
            {
                _edgeLabelsLayer.Clear();
                _edgePills.Clear();
                for (int i = 0; i < _edges.Count; i++)
                {
                    var edge = _edges[i];
                    string cleanLabel = FormatCleanEdgeLabel(edge.Label);
                    if (string.IsNullOrEmpty(cleanLabel)) continue;
                    if (!_entryByKey.TryGetValue(edge.FromKey, out var from) || !_entryByKey.TryGetValue(edge.ToKey, out var to)) continue;

                    Vector2 p0 = new Vector2(from.Position.x + NodeWidth, from.Position.y + PortCenterY);
                    Vector2 p3 = new Vector2(to.Position.x, to.Position.y + PortCenterY);
                    float tangent = Mathf.Max(48f, Mathf.Abs(p3.x - p0.x) * 0.45f);
                    Vector2 mid = EvalCubic(p0, p0 + new Vector2(tangent, 0f), p3 - new Vector2(tangent, 0f), p3, 0.5f);

                    var pill = new Label(cleanLabel);
                    pill.style.position = Position.Absolute;
                    pill.style.left = mid.x;
                    pill.style.top = mid.y;
                    pill.style.translate = new Translate(Length.Percent(-50f), Length.Percent(-50f));
                    pill.style.maxWidth = 114f;
                    pill.style.overflow = Overflow.Hidden;
                    pill.style.textOverflow = TextOverflow.Ellipsis;
                    pill.style.whiteSpace = WhiteSpace.NoWrap;
                    pill.style.fontSize = 9.5f;
                    pill.style.color = new Color(0.84f, 0.89f, 0.96f);
                    pill.style.backgroundColor = new Color(0.09f, 0.11f, 0.15f, 0.94f);
                    pill.style.borderTopWidth = 1;
                    pill.style.borderBottomWidth = 1;
                    pill.style.borderLeftWidth = 1;
                    pill.style.borderRightWidth = 1;
                    var bc = new Color(0.22f, 0.27f, 0.36f, 0.9f);
                    pill.style.borderTopColor = bc;
                    pill.style.borderBottomColor = bc;
                    pill.style.borderLeftColor = bc;
                    pill.style.borderRightColor = bc;
                    pill.style.paddingLeft = 6;
                    pill.style.paddingRight = 6;
                    pill.style.paddingTop = 2;
                    pill.style.paddingBottom = 2;
                    pill.style.borderTopLeftRadius = 8;
                    pill.style.borderTopRightRadius = 8;
                    pill.style.borderBottomLeftRadius = 8;
                    pill.style.borderBottomRightRadius = 8;
                    _edgeLabelsLayer.Add(pill);
                    _edgePills.Add((edge, pill));
                }
            }

            private void UpdateEdgeLabelPositions()
            {
                for (int i = 0; i < _edgePills.Count; i++)
                {
                    var (edge, pill) = _edgePills[i];
                    if (!_entryByKey.TryGetValue(edge.FromKey, out var from) || !_entryByKey.TryGetValue(edge.ToKey, out var to)) continue;
                    Vector2 p0 = new Vector2(from.Position.x + NodeWidth, from.Position.y + PortCenterY);
                    Vector2 p3 = new Vector2(to.Position.x, to.Position.y + PortCenterY);
                    float tangent = Mathf.Max(48f, Mathf.Abs(p3.x - p0.x) * 0.45f);
                    Vector2 mid = EvalCubic(p0, p0 + new Vector2(tangent, 0f), p3 - new Vector2(tangent, 0f), p3, 0.5f);
                    pill.style.left = mid.x;
                    pill.style.top = mid.y;
                }
            }

            // ==================== PLAY MODE LIVE OVERLAY (WITH FIXED PORTAL MATCHING!) ====================

            public void UpdateLiveOverlay(LiveGraphRuntimeSnapshot? snapshot)
            {
                _liveBorderByKey.Clear();
                _liveBgByKey.Clear();
                _liveEdgeColorByChildKey.Clear();
                _hasAnyLiveActive = false;

                if (snapshot == null)
                {
                    if (AliveGraphHeatmapBridge.IsActiveFor(_ctx.Asset) && AliveGraphHeatmapBridge.Current != null)
                    {
                        ApplyHeatmapOverlay(AliveGraphHeatmapBridge.Current);
                        return;
                    }

                    foreach (var kv in _liveWidgetsByKey)
                    {
                        kv.Value.StatusBadge.style.display = DisplayStyle.None;
                        kv.Value.ScoreContainer.style.display = DisplayStyle.None;
                    }

                    HighlightSelection();
                    return;
                }

                var parentDiagCache = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

                for (int i = 0; i < _entries.Count; i++)
                {
                    var e = _entries[i];
                    if (!_liveWidgetsByKey.TryGetValue(e.Key, out var widgets)) continue;

                    string? ancestorHint = null;
                    string? parentKey = null;
                    string? portLabel = null;
                    if (_incomingEdgeByChildKey.TryGetValue(e.Key, out var incoming))
                    {
                        parentKey = incoming.ParentKey;
                        portLabel = incoming.PortLabel;
                        if (_entryByKey.TryGetValue(parentKey, out var parentInfo))
                        {
                            ancestorHint = parentInfo.Model.NodeId.Value;
                        }
                    }

                    // Match by NodeId first, then fallback to UtilityOption / State port alias (fixes portal highlight!)
                    var inst = snapshot.FindInstance(e.Model.NodeId.Value, ancestorHint);
                    if (inst == null && !string.IsNullOrEmpty(portLabel))
                    {
                        string alias = FormatCleanEdgeLabel(portLabel!);
                        if (!string.IsNullOrEmpty(alias))
                        {
                            inst = snapshot.FindInstance(alias, ancestorHint);
                        }
                    }

                    bool isUtilityWinnerFallback = false;
                    if (parentKey != null && portLabel != null && portLabel.StartsWith("opt:", StringComparison.Ordinal))
                    {
                        string optId = portLabel.Substring(4);
                        if (!parentDiagCache.TryGetValue(parentKey, out var pDiag))
                        {
                            pDiag = new Dictionary<string, string>(StringComparer.Ordinal);
                            if (_entryByKey.TryGetValue(parentKey, out var pInfo))
                            {
                                var pInst = snapshot.FindInstance(pInfo.Model.NodeId.Value);
                                if (pInst != null) LiveGraphRuntimeSnapshot.ReadDiagnostics(pInst, pDiag);
                            }

                            parentDiagCache[parentKey] = pDiag;
                        }

                        if (pDiag.TryGetValue($"OptionScore:{optId}", out var scoreStr) &&
                            float.TryParse(scoreStr, NumberStyles.Float, CultureInfo.InvariantCulture, out float score))
                        {
                            bool isWinner = pDiag.TryGetValue("ActiveOption", out var activeOpt) &&
                                            string.Equals(activeOpt, optId, StringComparison.Ordinal);
                            bool onCd = pDiag.ContainsKey($"OptionCooldown:{optId}");
                            isUtilityWinnerFallback = isWinner;

                            widgets.ScoreContainer.style.display = DisplayStyle.Flex;
                            widgets.ScoreLabel.text = onCd
                                ? $"Score {score:0.00} [CD]"
                                : (isWinner ? $"★ {score:0.00}" : $"Score {score:0.00}");
                            widgets.ScoreLabel.style.color = isWinner
                                ? AliveStudioStyle.LiveRunning
                                : new Color(0.66f, 0.78f, 0.92f);
                            widgets.ScoreFill.style.width = Length.Percent(Mathf.Clamp01(score) * 100f);
                            widgets.ScoreFill.style.backgroundColor = isWinner
                                ? AliveStudioStyle.LiveRunning
                                : AliveStudioStyle.RoleFlow;
                        }
                        else
                        {
                            widgets.ScoreContainer.style.display = DisplayStyle.None;
                        }
                    }
                    else
                    {
                        widgets.ScoreContainer.style.display = DisplayStyle.None;
                    }

                    if (inst != null)
                    {
                        var (borderCol, badgeBg, badgeText, isActive) = LiveGraphRuntimeSnapshot.GetStatusVisuals(inst);
                        if (inst.Phase != ActivityPhase.Idle)
                        {
                            string displayBadge = badgeText;
                            if (isActive && inst is IDiagnosticInspectable)
                            {
                                LiveGraphRuntimeSnapshot.ReadDiagnostics(inst, _diagScratch);
                                if (_diagScratch.TryGetValue("CurrentState", out var stName) && stName != "<none>")
                                {
                                    displayBadge = inst.Phase == ActivityPhase.Stopping ? $"◐ {stName}" : $"● {stName}";
                                }
                                else if (_diagScratch.TryGetValue("ActiveAction", out var actName) && !string.IsNullOrEmpty(actName))
                                {
                                    displayBadge = $"● {actName}";
                                }
                            }

                            widgets.StatusBadge.style.display = DisplayStyle.Flex;
                            widgets.StatusBadge.text = displayBadge;
                            widgets.StatusBadge.style.backgroundColor = badgeBg;
                            _liveBorderByKey[e.Key] = borderCol;
                            if (isActive)
                            {
                                _hasAnyLiveActive = true;
                                _liveEdgeColorByChildKey[e.Key] = borderCol;
                                _liveBgByKey[e.Key] = inst.Phase == ActivityPhase.Stopping
                                    ? AliveStudioStyle.LiveStoppingBg
                                    : AliveStudioStyle.LiveRunningBg;
                            }
                        }
                        else
                        {
                            widgets.StatusBadge.style.display = DisplayStyle.None;
                        }
                    }
                    else if (isUtilityWinnerFallback)
                    {
                        _hasAnyLiveActive = true;
                        widgets.StatusBadge.style.display = DisplayStyle.Flex;
                        widgets.StatusBadge.text = "● ACTIVE";
                        widgets.StatusBadge.style.backgroundColor = new Color(0.14f, 0.44f, 0.27f);
                        _liveBorderByKey[e.Key] = AliveStudioStyle.LiveRunning;
                        _liveEdgeColorByChildKey[e.Key] = AliveStudioStyle.LiveRunning;
                        _liveBgByKey[e.Key] = AliveStudioStyle.LiveRunningBg;
                    }
                    else
                    {
                        widgets.StatusBadge.style.display = DisplayStyle.None;
                    }
                }

                HighlightSelection();
            }

            private void ApplyHeatmapOverlay(GraphHeatmapSnapshot heatmap)
            {
                for (int i = 0; i < _entries.Count; i++)
                {
                    var e = _entries[i];
                    if (!_liveWidgetsByKey.TryGetValue(e.Key, out var widgets)) continue;

                    string? ancestorHint = null;
                    string? aliasHint = null;
                    if (_incomingEdgeByChildKey.TryGetValue(e.Key, out var incoming))
                    {
                        if (_entryByKey.TryGetValue(incoming.ParentKey, out var pInfo))
                        {
                            ancestorHint = pInfo.Model.NodeId.Value;
                        }

                        if (!string.IsNullOrEmpty(incoming.PortLabel))
                        {
                            aliasHint = FormatCleanEdgeLabel(incoming.PortLabel);
                        }
                    }

                    var data = heatmap.FindForNode(e.Model.NodeId.Value, ancestorHint, aliasHint);
                    if (data == null)
                    {
                        widgets.StatusBadge.style.display = DisplayStyle.None;
                        widgets.ScoreContainer.style.display = DisplayStyle.None;
                        continue;
                    }

                    Color heatCol = AliveGraphHeatmapBridge.GetHeatColor(data.ActiveRatio, data.IsDeadBranch, data.HasOscillation);
                    _liveBorderByKey[e.Key] = heatCol;

                    widgets.StatusBadge.style.display = DisplayStyle.Flex;
                    if (data.HasOscillation)
                    {
                        widgets.StatusBadge.text = string.Format(CultureInfo.InvariantCulture, "⚡ THRASH {0:F1}/m", data.SwitchesPerMinute);
                        widgets.StatusBadge.style.backgroundColor = new Color(0.58f, 0.22f, 0.10f);
                        _liveBgByKey[e.Key] = new Color(0.24f, 0.14f, 0.10f, 0.96f);
                    }
                    else if (data.IsDeadBranch)
                    {
                        widgets.StatusBadge.text = "☠ 0% DEAD";
                        widgets.StatusBadge.style.backgroundColor = new Color(0.48f, 0.14f, 0.16f);
                        _liveBgByKey[e.Key] = new Color(0.20f, 0.11f, 0.12f, 0.96f);
                    }
                    else
                    {
                        double pct = data.ActiveRatio * 100.0;
                        widgets.StatusBadge.text = string.Format(CultureInfo.InvariantCulture, "● {0:F1}% ({1}×)", pct, data.EnterCount);
                        widgets.StatusBadge.style.backgroundColor = new Color(heatCol.r * 0.45f, heatCol.g * 0.45f, heatCol.b * 0.45f, 0.96f);
                    }

                    widgets.ScoreContainer.style.display = DisplayStyle.Flex;
                    string scoreText = !string.IsNullOrEmpty(data.AlertSummary)
                        ? data.AlertSummary!
                        : string.Format(CultureInfo.InvariantCulture, "Coverage {0:F1}% • {1} enters", data.ActiveRatio * 100.0, data.EnterCount);
                    widgets.ScoreLabel.text = scoreText;
                    widgets.ScoreLabel.tooltip = scoreText;
                    widgets.ScoreLabel.style.overflow = Overflow.Hidden;
                    widgets.ScoreLabel.style.textOverflow = TextOverflow.Ellipsis;
                    widgets.ScoreLabel.style.whiteSpace = WhiteSpace.NoWrap;
                    widgets.ScoreLabel.style.color = data.IsDeadBranch || data.HasOscillation
                        ? new Color(1f, 0.78f, 0.68f)
                        : new Color(0.76f, 0.86f, 0.96f);
                    widgets.ScoreFill.style.width = Length.Percent(Mathf.Clamp01((float)data.ActiveRatio) * 100f);
                    widgets.ScoreFill.style.backgroundColor = heatCol;
                }

                HighlightSelection();
            }

            private void HighlightSelection()
            {
                int activeHash = _hasAnyLiveActive ? 17 : 0;
                foreach (var kv in _cardByKey)
                {
                    if (!_cardSurfaceByKey.TryGetValue(kv.Key, out var cardSurface))
                    {
                        cardSurface = kv.Value.Q("alive-card-surface") ?? kv.Value;
                        _cardSurfaceByKey[kv.Key] = cardSurface;
                    }

                    bool sel = _selectedKeys.Contains(kv.Key);
                    bool hasLive = _liveBorderByKey.TryGetValue(kv.Key, out Color liveCol);
                    bool isLiveActive = _liveBgByKey.TryGetValue(kv.Key, out Color liveBg);
                    if (isLiveActive) activeHash = unchecked(activeHash * 31 + kv.Key.GetHashCode());
                    if (sel) activeHash = unchecked(activeHash * 31 + 7);

                    bool isDropTarget = _wireDropTarget != null && string.Equals(_wireDropTarget.Key, kv.Key, StringComparison.Ordinal);
                    Color c = isDropTarget
                        ? AliveStudioStyle.LiveRunning
                        : (sel
                            ? AliveStudioStyle.SelectionGold
                            : (hasLive ? liveCol : AliveStudioStyle.CardBorder));
                    int bw = (sel || isLiveActive || isDropTarget) ? 2 : 1;

                    cardSurface.style.borderTopColor = c;
                    cardSurface.style.borderBottomColor = c;
                    cardSurface.style.borderLeftColor = c;
                    cardSurface.style.borderRightColor = c;
                    cardSurface.style.borderTopWidth = bw;
                    cardSurface.style.borderBottomWidth = bw;
                    cardSurface.style.borderLeftWidth = bw;
                    cardSurface.style.borderRightWidth = bw;

                    cardSurface.style.backgroundColor = isLiveActive ? liveBg : AliveStudioStyle.CardBg;

                    // Subtle Play Mode dimming of non-active branches so the live execution path pops cleanly!
                    bool shouldDim = _hasAnyLiveActive && !isLiveActive && !sel;
                    cardSurface.EnableInClassList("alive-node-card--dimmed", shouldDim);
                }

                bool minimapDirty = activeHash != _lastLiveActiveHash;
                _lastLiveActiveHash = activeHash;
                RepaintEdgesOnly(includeMinimap: minimapDirty);
            }

            // ==================== PAN, MARQUEE BOX-SELECT, ZOOM & SHORTCUTS ====================

            private void OnViewportPointerDown(PointerDownEvent evt)
            {
                if (evt.button == 1 && evt.target == _viewport)
                {
                    ShowCanvasContextMenu(new Vector2(evt.position.x, evt.position.y));
                    evt.StopPropagation();
                    return;
                }

                bool isExplicitPan = evt.button == 2 || (evt.button == 0 && (evt.altKey || _spaceHeld));
                if (isExplicitPan)
                {
                    _isPanning = true;
                    _panPointerId = evt.pointerId;
                    _panStartMouse = evt.position;
                    _panStartOffset = Pan;
                    _viewport.CapturePointer(evt.pointerId);
                    _viewport.Focus();
                    evt.StopImmediatePropagation();
                    return;
                }

                // LMB drag on empty background starts clean Marquee multi-select!
                if (evt.button == 0 && evt.target == _viewport)
                {
                    _isMarqueeSelecting = true;
                    _marqueeHasMoved = false;
                    _marqueePointerId = evt.pointerId;
                    _marqueeStartViewport = _viewport.WorldToLocal(evt.position);
                    _marqueeCurrentViewport = _marqueeStartViewport;
                    _viewport.CapturePointer(evt.pointerId);
                    _viewport.Focus();
                    evt.StopPropagation();
                }
            }

            private void OnViewportPointerMove(PointerMoveEvent evt)
            {
                if (_wiringFromNode != null)
                {
                    _wireCurrentViewportPos = _viewport.WorldToLocal(evt.position);
                    var nextTarget = FindValidReParentTarget(_wireCurrentViewportPos, _wiringFromNode);
                    if (!ReferenceEquals(nextTarget, _wireDropTarget))
                    {
                        _wireDropTarget = nextTarget;
                        HighlightSelection();
                    }
                    else
                    {
                        RepaintEdgesOnly();
                    }

                    return;
                }

                if (_isPanning)
                {
                    if (evt.pressedButtons == 0)
                    {
                        EndPan(evt.pointerId, save: true);
                        return;
                    }

                    Vector2 delta = (Vector2)evt.position - _panStartMouse;
                    Pan = _panStartOffset + delta;
                    ApplyTransform();
                    RepaintAll();
                    evt.StopPropagation();
                    return;
                }

                if (_isMarqueeSelecting)
                {
                    if (evt.pressedButtons == 0)
                    {
                        EndMarquee(evt.pointerId);
                        return;
                    }

                    _marqueeCurrentViewport = _viewport.WorldToLocal(evt.position);
                    if (!_marqueeHasMoved && (_marqueeCurrentViewport - _marqueeStartViewport).sqrMagnitude >= 16f)
                    {
                        _marqueeHasMoved = true;
                        _marqueeOverlay.style.display = DisplayStyle.Flex;
                    }

                    if (_marqueeHasMoved)
                    {
                        Rect r = MakeNormalizedRect(_marqueeStartViewport, _marqueeCurrentViewport);
                        _marqueeOverlay.style.left = r.x;
                        _marqueeOverlay.style.top = r.y;
                        _marqueeOverlay.style.width = r.width;
                        _marqueeOverlay.style.height = r.height;
                    }

                    evt.StopPropagation();
                }
            }

            private void OnViewportPointerUp(PointerUpEvent evt)
            {
                if (_wiringFromNode != null && evt.pointerId == _wirePointerId)
                {
                    var from = _wiringFromNode;
                    var dropTarget = _wireDropTarget;
                    _wiringFromNode = null;
                    _wireDropTarget = null;
                    _wirePointerId = -1;
                    if (_viewport.HasPointerCapture(evt.pointerId)) _viewport.ReleasePointer(evt.pointerId);

                    if (dropTarget != null && TryReParentNode(from, dropTarget))
                    {
                        evt.StopPropagation();
                        return;
                    }

                    HighlightSelection();

                    float z = Mathf.Max(0.25f, Zoom);
                    Vector2 localViewport = _viewport.WorldToLocal(evt.position);
                    Vector2 canvasDropPos = (localViewport - Pan) / z - new Vector2(0f, PortCenterY);

                    OpenAddChildPalette(new Rect(evt.position.x, evt.position.y, 1f, 1f), from, canvasDropPos);
                    evt.StopPropagation();
                    return;
                }

                if (_isPanning)
                {
                    EndPan(evt.pointerId, save: true);
                    evt.StopPropagation();
                    return;
                }

                if (_isMarqueeSelecting)
                {
                    EndMarquee(evt.pointerId);
                    evt.StopPropagation();
                }
            }

            private TreeNodeInfo? FindValidReParentTarget(Vector2 viewportPos, TreeNodeInfo newParent)
            {
                float z = Mathf.Max(0.25f, Zoom);
                Vector2 canvasPos = (viewportPos - Pan) / z;

                for (int i = _entries.Count - 1; i >= 0; i--)
                {
                    var cand = _entries[i];
                    if (ReferenceEquals(cand, newParent)) continue;
                    if (cand.RemoveFromParent == null) continue;

                    float cardH = 72f;
                    if (_cardByKey.TryGetValue(cand.Key, out var w) && w.resolvedStyle.height > 20f)
                    {
                        cardH = w.resolvedStyle.height;
                    }

                    var rect = new Rect(cand.Position.x - 10f, cand.Position.y - 6f, NodeWidth + 20f, cardH + 12f);
                    if (!rect.Contains(canvasPos)) continue;

                    if (IsKeyInSubtree(cand.Key, newParent.Key)) continue;
                    if (_incomingEdgeByChildKey.TryGetValue(cand.Key, out var inc) && string.Equals(inc.ParentKey, newParent.Key, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    return cand;
                }

                return null;
            }

            private bool IsKeyInSubtree(string rootKey, string searchKey)
            {
                if (string.Equals(rootKey, searchKey, StringComparison.Ordinal)) return true;
                if (!_childrenKeysByParent.TryGetValue(rootKey, out var kids)) return false;
                for (int i = 0; i < kids.Count; i++)
                {
                    if (IsKeyInSubtree(kids[i], searchKey)) return true;
                }

                return false;
            }

            private bool TryReParentNode(TreeNodeInfo newParent, TreeNodeInfo child)
            {
                if (child.RemoveFromParent == null) return false;
                if (!newParent.PortAdapter.CanAcceptChildren(newParent.Model)) return false;

                Undo.RecordObject(_ctx.Asset, "Re-Parent Alive Node");
                if (!newParent.PortAdapter.TryAttachChild(newParent.Model, child.Model))
                {
                    _ctx.SetStatus($"'{newParent.Model.NodeId}' could not accept '{child.Model.NodeId}'.", isError: true);
                    return false;
                }

                child.RemoveFromParent();
                _ctx.Layout.SetCollapsed(newParent.Key, false);
                _ctx.Asset.InvalidateCompiledCache();
                _ctx.SaveAndRefresh(true);
                _ctx.SetStatus($"Re-parented '{child.Model.NodeId}' under '{newParent.Model.NodeId}'.", isError: false);
                return true;
            }

            private void EndMarquee(int pointerId)
            {
                bool hadDrag = _marqueeHasMoved;
                _isMarqueeSelecting = false;
                _marqueeHasMoved = false;
                _marqueePointerId = -1;
                _marqueeOverlay.style.display = DisplayStyle.None;
                if (_viewport.HasPointerCapture(pointerId)) _viewport.ReleasePointer(pointerId);

                if (!hadDrag)
                {
                    _selectedKeys.Clear();
                    _primarySelectedKey = null;
                    HighlightSelection();
                    _ctx.SelectNode(null, null);
                    return;
                }

                Rect screenRect = MakeNormalizedRect(_marqueeStartViewport, _marqueeCurrentViewport);
                float z = Mathf.Max(0.25f, Zoom);
                Vector2 cMin = (screenRect.min - Pan) / z;
                Vector2 cMax = (screenRect.max - Pan) / z;
                Rect canvasRect = Rect.MinMaxRect(cMin.x, cMin.y, cMax.x, cMax.y);

                _selectedKeys.Clear();
                TreeNodeInfo? first = null;
                for (int i = 0; i < _entries.Count; i++)
                {
                    var e = _entries[i];
                    var nodeRect = new Rect(e.Position.x, e.Position.y, NodeWidth, 72f);
                    if (canvasRect.Overlaps(nodeRect))
                    {
                        _selectedKeys.Add(e.Key);
                        first ??= e;
                    }
                }

                _primarySelectedKey = first?.Key;
                HighlightSelection();
                if (first != null)
                {
                    _ctx.SelectNode(first.Model, first.Key);
                    _ctx.SetStatus($"Selected {_selectedKeys.Count} node(s). Drag to move together or Right-Click to Align / Group.", isError: false);
                }
                else
                {
                    _ctx.SelectNode(null, null);
                }
            }

            private static Rect MakeNormalizedRect(Vector2 a, Vector2 b)
                => Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));

            private void OnViewportPointerLost(EventBase evt)
            {
                if (_isPanning)
                {
                    _isPanning = false;
                    _panPointerId = -1;
                    _ctx.SaveLayoutOnly();
                }

                if (_isMarqueeSelecting)
                {
                    _isMarqueeSelecting = false;
                    _marqueeHasMoved = false;
                    _marqueeOverlay.style.display = DisplayStyle.None;
                }

                if (_wiringFromNode != null)
                {
                    _wiringFromNode = null;
                    _wirePointerId = -1;
                    RepaintAll();
                }
            }

            private void EndPan(int pointerId, bool save)
            {
                _isPanning = false;
                _panPointerId = -1;
                if (_viewport.HasPointerCapture(pointerId)) _viewport.ReleasePointer(pointerId);
                if (save) _ctx.SaveLayoutOnly();
            }

            private void OnViewportWheel(WheelEvent evt)
            {
                if (_isPanning)
                {
                    evt.StopPropagation();
                    return;
                }

                float oldZoom = Zoom;
                float newZoom = Mathf.Clamp(oldZoom * (1f - evt.delta.y * 0.045f), 0.35f, 2.0f);
                if (Mathf.Approximately(oldZoom, newZoom)) return;

                Vector2 mouseLocal = _viewport.WorldToLocal(evt.mousePosition);
                Vector2 canvasPoint = (mouseLocal - Pan) / oldZoom;
                Pan = mouseLocal - canvasPoint * newZoom;
                Zoom = newZoom;

                ApplyTransform();
                RepaintAll();
                evt.StopPropagation();
            }

            private void OnViewportKeyDown(KeyDownEvent evt)
            {
                if (evt.keyCode == KeyCode.Space)
                {
                    _spaceHeld = true;
                    // Quick-add palette on Space tap when a container is selected
                    if (!evt.ctrlKey && _primarySelectedKey != null && _entryByKey.TryGetValue(_primarySelectedKey, out var sel) &&
                        !sel.IsPortal && sel.PortAdapter.CanAcceptChildren(sel.Model))
                    {
                        var anchor = _cardByKey.TryGetValue(sel.Key, out var w) ? w.worldBound : _viewport.worldBound;
                        OpenAddChildPalette(anchor, sel, null);
                        evt.StopPropagation();
                    }

                    return;
                }

                if (evt.keyCode == KeyCode.F && !evt.ctrlKey)
                {
                    FitAllNodes();
                    evt.StopPropagation();
                    return;
                }

                if (evt.keyCode == KeyCode.Delete && _selectedKeys.Count > 0)
                {
                    bool removedAny = false;
                    Undo.RecordObject(_ctx.Asset, "Delete Alive Node(s)");
                    foreach (var k in new List<string>(_selectedKeys))
                    {
                        if (_entryByKey.TryGetValue(k, out var info) && info.RemoveFromParent != null)
                        {
                            info.RemoveFromParent();
                            removedAny = true;
                        }
                    }

                    if (removedAny)
                    {
                        _selectedKeys.Clear();
                        _primarySelectedKey = null;
                        _ctx.SelectNode(null, null);
                        _ctx.SaveAndRefresh(true);
                        evt.StopPropagation();
                    }
                }
            }

            public void FitAllNodes()
            {
                if (_entries.Count == 0) return;
                float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
                for (int i = 0; i < _entries.Count; i++)
                {
                    var p = _entries[i].Position;
                    minX = Mathf.Min(minX, p.x);
                    minY = Mathf.Min(minY, p.y);
                    maxX = Mathf.Max(maxX, p.x + NodeWidth);
                    maxY = Mathf.Max(maxY, p.y + 88f);
                }

                float vw = Mathf.Max(420f, _viewport.resolvedStyle.width);
                float vh = Mathf.Max(320f, _viewport.resolvedStyle.height);
                float contentW = Mathf.Max(120f, maxX - minX + 110f);
                float contentH = Mathf.Max(120f, maxY - minY + 110f);
                float targetZoom = Mathf.Clamp(Mathf.Min(vw / contentW, vh / contentH), 0.45f, 1.05f);
                Vector2 center = new Vector2((minX + maxX) * 0.5f, (minY + maxY) * 0.5f);

                Zoom = targetZoom;
                Pan = new Vector2(vw * 0.5f, vh * 0.5f) - center * targetZoom;
                ApplyTransform();
                RepaintAll();
                _ctx.SaveLayoutOnly();
            }

            private void ApplyTransform()
            {
                Vector2 p = Pan;
                float z = Zoom;
                var tr = new Translate(p.x, p.y, 0f);
                var sc = new Scale(new Vector3(z, z, 1f));
                _groupsLayer.style.translate = tr;
                _groupsLayer.style.scale = sc;
                _nodesLayer.style.translate = tr;
                _nodesLayer.style.scale = sc;
                _edgeLabelsLayer.style.translate = tr;
                _edgeLabelsLayer.style.scale = sc;
                if (_zoomReadout != null) _zoomReadout.text = $"{Mathf.RoundToInt(z * 100f)}%";
            }

            private void RepaintEdgesOnly(bool includeMinimap = false)
            {
                _edgesLayer.MarkDirtyRepaint();
                if (includeMinimap && _ctx.Layout.showMinimap) _minimapCanvas.MarkDirtyRepaint();
            }

            private void RepaintAll()
            {
                _gridLayer.MarkDirtyRepaint();
                _edgesLayer.MarkDirtyRepaint();
                if (_ctx.Layout.showMinimap) _minimapCanvas.MarkDirtyRepaint();
            }

            // ==================== GPU-BATCHED DOT-MATRIX GRID & LAYERED WIRES ====================

            private void DrawGridLayer(MeshGenerationContext mgc)
            {
                float w = _gridLayer.resolvedStyle.width;
                float h = _gridLayer.resolvedStyle.height;
                if (w <= 2f || h <= 2f) return;
                AliveStudioStyle.DrawDotMatrixGrid(mgc, w, h, Pan, Mathf.Max(0.25f, Zoom));
            }

            private void DrawEdgesAndShadows(MeshGenerationContext mgc)
            {
                float w = _edgesLayer.resolvedStyle.width;
                float h = _edgesLayer.resolvedStyle.height;
                if (w <= 2f || h <= 2f) return;

                Vector2 pan = Pan;
                float zoom = Mathf.Max(0.25f, Zoom);

                // Soft grounded card shadows in ONE single GPU vertex batch (zero Painter2D overhead!)
                if (_entries.Count > 0)
                {
                    var mesh = mgc.Allocate(_entries.Count * 4, _entries.Count * 6);
                    Color32 shadowTint = AliveStudioStyle.CardShadow;
                    float sw = NodeWidth * zoom;
                    int vBase = 0;

                    for (int i = 0; i < _entries.Count; i++)
                    {
                        var e = _entries[i];
                        float cardH = 68f;
                        if (_cardByKey.TryGetValue(e.Key, out var wrapper) && wrapper.resolvedStyle.height > 20f)
                        {
                            cardH = wrapper.resolvedStyle.height;
                        }

                        float x0 = pan.x + (e.Position.x + 3f) * zoom;
                        float y0 = pan.y + (e.Position.y + 5f) * zoom;
                        float x1 = x0 + sw;
                        float y1 = y0 + cardH * zoom;

                        mesh.SetNextVertex(new Vertex { position = new Vector3(x0, y0, Vertex.nearZ), tint = shadowTint });
                        mesh.SetNextVertex(new Vertex { position = new Vector3(x1, y0, Vertex.nearZ), tint = shadowTint });
                        mesh.SetNextVertex(new Vertex { position = new Vector3(x1, y1, Vertex.nearZ), tint = shadowTint });
                        mesh.SetNextVertex(new Vertex { position = new Vector3(x0, y1, Vertex.nearZ), tint = shadowTint });

                        ushort b = (ushort)vBase;
                        mesh.SetNextIndex(b);
                        mesh.SetNextIndex((ushort)(b + 1));
                        mesh.SetNextIndex((ushort)(b + 2));
                        mesh.SetNextIndex(b);
                        mesh.SetNextIndex((ushort)(b + 2));
                        mesh.SetNextIndex((ushort)(b + 3));
                        vBase += 4;
                    }
                }

                var painter = mgc.painter2D;

                // Layered Bezier wires (subtle dark halo + clean stroke + live execution flow)
                for (int i = 0; i < _edges.Count; i++)
                {
                    var edge = _edges[i];
                    if (!_entryByKey.TryGetValue(edge.FromKey, out var from) || !_entryByKey.TryGetValue(edge.ToKey, out var to)) continue;

                    Vector2 p0 = pan + new Vector2(from.Position.x + NodeWidth, from.Position.y + PortCenterY) * zoom;
                    Vector2 p3 = pan + new Vector2(to.Position.x, to.Position.y + PortCenterY) * zoom;
                    bool hasLiveEdge = _liveEdgeColorByChildKey.TryGetValue(edge.ToKey, out Color liveEdgeCol);
                    bool highlighted = _selectedKeys.Contains(edge.FromKey) || _selectedKeys.Contains(edge.ToKey);

                    float width = hasLiveEdge ? 3.0f : (highlighted ? 2.4f : 1.85f);
                    Color wireColor = hasLiveEdge
                        ? liveEdgeCol
                        : (highlighted
                            ? AliveStudioStyle.SelectionGold
                            : (_hasAnyLiveActive ? new Color(0.32f, 0.40f, 0.54f, 0.42f) : new Color(0.42f, 0.56f, 0.78f, 0.72f)));

                    DrawBezierWire(painter, p0, p3, wireColor, zoom, animateFlow: hasLiveEdge, lineWidth: width);
                }

                if (_wiringFromNode != null)
                {
                    Vector2 start = pan + new Vector2(_wiringFromNode.Position.x + NodeWidth, _wiringFromNode.Position.y + PortCenterY) * zoom;
                    DrawBezierWire(painter, start, _wireCurrentViewportPos, AliveStudioStyle.LiveRunning, zoom, animateFlow: false, lineWidth: 2.2f);
                }
            }

        }
    }
}
