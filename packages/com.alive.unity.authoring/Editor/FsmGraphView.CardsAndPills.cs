#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;
using Alive.Editor.Graph;
using Alive.FSM;
using Alive.Unity;
using Alive.Unity.Editor;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Unity.Authoring.Editor
{
    public sealed partial class FsmGraphView
    {
        private sealed partial class FsmCanvasController
        {
            private VisualElement CreateSpecialCard(
                string title,
                string subtitle,
                Color accent,
                string key,
                Func<Vector2> getPos,
                Action<Vector2> setPos,
                bool hasOutputPort,
                string? wiringGuid)
            {
                accent = AliveStudioStyle.HarmonizeAccent(accent);
                Vector2 initPos = getPos();
                var card = new VisualElement();
                card.style.position = Position.Absolute;
                card.style.left = initPos.x;
                card.style.top = initPos.y;
                card.style.width = SpecialWidth;
                card.style.height = SpecialHeight;
                card.style.backgroundColor = new Color(accent.r * 0.16f, accent.g * 0.16f, accent.b * 0.16f, 0.94f);
                card.style.borderTopWidth = 1.5f;
                card.style.borderBottomWidth = 1.5f;
                card.style.borderLeftWidth = 1.5f;
                card.style.borderRightWidth = 1.5f;
                Color border = new Color(accent.r, accent.g, accent.b, 0.72f);
                card.style.borderTopColor = border;
                card.style.borderBottomColor = border;
                card.style.borderLeftColor = border;
                card.style.borderRightColor = border;
                card.style.borderTopLeftRadius = 10;
                card.style.borderTopRightRadius = 10;
                card.style.borderBottomLeftRadius = 10;
                card.style.borderBottomRightRadius = 10;
                card.style.justifyContent = Justify.Center;
                card.style.paddingLeft = 12;
                card.style.paddingRight = 10;

                var titleLbl = new Label(title);
                titleLbl.style.unityFontStyleAndWeight = FontStyle.Bold;
                titleLbl.style.fontSize = 12;
                titleLbl.style.color = Color.white;
                card.Add(titleLbl);

                var subLbl = new Label(subtitle);
                subLbl.style.fontSize = 10;
                subLbl.style.color = new Color(0.80f, 0.90f, 0.92f);
                card.Add(subLbl);

                if (hasOutputPort && wiringGuid != null)
                {
                    var outPort = CreateTransitionPort(accent);
                    outPort.tooltip = "Drag onto any state to create an AnyState interrupt transition";
                    outPort.RegisterCallback<PointerDownEvent>(evt =>
                    {
                        if (evt.button != 0 || evt.altKey) return;
                        _wiringFromGuid = wiringGuid;
                        _wirePointerId = evt.pointerId;
                        _wireMouseViewportPos = _viewport.WorldToLocal(evt.position);
                        _viewport.CapturePointer(evt.pointerId);
                        _gridAndArrows.MarkDirtyRepaint();
                        evt.StopPropagation();
                    });
                    card.Add(outPort);
                }

                bool dragArmed = false;
                bool hasMoved = false;
                Vector2 startMouse = Vector2.zero;
                Vector2 startPos = Vector2.zero;

                card.RegisterCallback<PointerDownEvent>(evt =>
                {
                    if (evt.button != 0 || evt.altKey) return;
                    dragArmed = true;
                    hasMoved = false;
                    startMouse = evt.position;
                    startPos = getPos();
                    card.CapturePointer(evt.pointerId);
                    evt.StopPropagation();
                });

                card.RegisterCallback<PointerMoveEvent>(evt =>
                {
                    if (!dragArmed) return;
                    if ((evt.pressedButtons & 1) == 0)
                    {
                        dragArmed = false;
                        if (card.HasPointerCapture(evt.pointerId)) card.ReleasePointer(evt.pointerId);
                        return;
                    }

                    Vector2 delta = (Vector2)evt.position - startMouse;
                    if (!hasMoved)
                    {
                        if (delta.sqrMagnitude < DragThresholdPx * DragThresholdPx) return;
                        hasMoved = true;
                    }

                    float z = Mathf.Max(0.25f, Zoom);
                    Vector2 next = startPos + delta / z;
                    setPos(next);
                    card.style.left = next.x;
                    card.style.top = next.y;
                    _ctx.Layout.SetPosition(key, next);
                    RebuildTransitionPills();
                    _gridAndArrows.MarkDirtyRepaint();
                    evt.StopPropagation();
                });

                card.RegisterCallback<PointerUpEvent>(evt =>
                {
                    if (!dragArmed) return;
                    bool moved = hasMoved;
                    dragArmed = false;
                    hasMoved = false;
                    if (card.HasPointerCapture(evt.pointerId)) card.ReleasePointer(evt.pointerId);
                    if (moved) _ctx.SaveLayoutOnly();
                    evt.StopPropagation();
                });

                card.RegisterCallback<PointerCaptureOutEvent>(_ =>
                {
                    if (dragArmed && hasMoved) _ctx.SaveLayoutOnly();
                    dragArmed = false;
                    hasMoved = false;
                });

                card.RegisterCallback<PointerCancelEvent>(_ =>
                {
                    dragArmed = false;
                    hasMoved = false;
                });

                return card;
            }

            private VisualElement CreateStateCard(FsmStateEntryModel st, string stateKey)
            {
                bool isInitial = string.Equals(_fsm.InitialStateGuid, st.stateGuid, StringComparison.Ordinal) ||
                                 (string.IsNullOrEmpty(_fsm.InitialStateGuid) && _fsm.States.Count > 0 && ReferenceEquals(_fsm.States[0], st));

                Color accent = AliveStudioStyle.HarmonizeAccent(isInitial
                    ? AliveStudioStyle.RoleAction
                    : (st.isTerminal ? new Color(0.88f, 0.44f, 0.44f) : AliveStudioStyle.RoleGuard));

                Vector2 pos = _statePos[st.stateGuid];

                var card = new VisualElement();
                card.AddToClassList("alive-node-card");
                card.style.position = Position.Absolute;
                card.style.left = pos.x;
                card.style.top = pos.y;
                card.style.width = StateWidth;
                card.style.minHeight = StateHeight;
                card.style.overflow = Overflow.Visible;
                card.style.backgroundColor = AliveStudioStyle.CardBg;
                card.style.borderTopWidth = 1;
                card.style.borderBottomWidth = 1;
                card.style.borderLeftWidth = 1;
                card.style.borderRightWidth = 1;
                card.style.borderTopColor = AliveStudioStyle.CardBorder;
                card.style.borderBottomColor = AliveStudioStyle.CardBorder;
                card.style.borderLeftColor = AliveStudioStyle.CardBorder;
                card.style.borderRightColor = AliveStudioStyle.CardBorder;
                card.style.borderTopLeftRadius = 8;
                card.style.borderTopRightRadius = 8;
                card.style.borderBottomLeftRadius = 8;
                card.style.borderBottomRightRadius = 8;

                // Clipped inner shell so top accent stripe never creates sharp corner spikes while outside port stays visible!
                var innerClip = new VisualElement();
                innerClip.style.borderTopLeftRadius = 7;
                innerClip.style.borderTopRightRadius = 7;
                innerClip.style.borderBottomLeftRadius = 7;
                innerClip.style.borderBottomRightRadius = 7;
                innerClip.style.overflow = Overflow.Hidden;

                var stripe = new VisualElement();
                stripe.style.height = 3;
                stripe.style.backgroundColor = accent;
                innerClip.Add(stripe);

                // Header
                var header = new VisualElement();
                header.style.flexDirection = FlexDirection.Row;
                header.style.alignItems = Align.Center;
                header.style.justifyContent = Justify.SpaceBetween;
                header.style.backgroundColor = new Color(accent.r * 0.17f, accent.g * 0.17f, accent.b * 0.17f, 0.88f);
                header.style.paddingLeft = 10;
                header.style.paddingRight = 8;
                header.style.paddingTop = 5;
                header.style.paddingBottom = 5;

                string titlePrefix = isInitial ? "★ " : string.Empty;
                var nameLbl = new Label($"{titlePrefix}{(string.IsNullOrWhiteSpace(st.displayName) ? "Unnamed State" : st.displayName)}");
                nameLbl.style.unityFontStyleAndWeight = FontStyle.Bold;
                nameLbl.style.fontSize = 11.5f;
                nameLbl.style.color = new Color(0.94f, 0.96f, 1f);
                header.Add(nameLbl);

                string badgeText = st.activity != null
                    ? AliveGraphContributionRegistry.GetBadge(st.activity.GetType())
                    : "EMPTY";
                if (st.isTerminal) badgeText += " · END";

                var badgeLbl = new Label(badgeText);
                badgeLbl.AddToClassList("alive-badge-pill");
                badgeLbl.style.color = accent;
                badgeLbl.style.backgroundColor = new Color(accent.r * 0.14f, accent.g * 0.14f, accent.b * 0.14f, 0.88f);
                header.Add(badgeLbl);
                innerClip.Add(header);
                card.Add(innerClip);

                // Body
                var body = new VisualElement();
                body.style.paddingLeft = 10;
                body.style.paddingRight = 14;
                body.style.paddingTop = 5;
                body.style.paddingBottom = 7;

                string actDesc;
                if (st.activity != null)
                {
                    string sum = AliveGraphContributionRegistry.GetNodeSummary(st.activity);
                    actDesc = !string.IsNullOrWhiteSpace(sum)
                        ? $"{AliveGraphContributionRegistry.GetDisplayName(st.activity.GetType())} · {sum}"
                        : AliveGraphContributionRegistry.GetDisplayName(st.activity.GetType());
                }
                else
                {
                    actDesc = "Double-click to assign activity";
                }

                var actLbl = new Label(actDesc);
                actLbl.AddToClassList("alive-node-pill");
                body.Add(actLbl);

                var livePill = new Label();
                livePill.style.display = DisplayStyle.None;
                livePill.style.fontSize = 9;
                livePill.style.unityFontStyleAndWeight = FontStyle.Bold;
                livePill.style.color = Color.white;
                livePill.style.paddingLeft = 5;
                livePill.style.paddingRight = 5;
                livePill.style.paddingTop = 1;
                livePill.style.paddingBottom = 1;
                livePill.style.marginTop = 3;
                livePill.style.alignSelf = Align.FlexStart;
                livePill.style.borderTopLeftRadius = 4;
                livePill.style.borderTopRightRadius = 4;
                livePill.style.borderBottomLeftRadius = 4;
                livePill.style.borderBottomRightRadius = 4;
                body.Add(livePill);
                _stateLiveBadges[st.stateGuid] = livePill;

                // Actions row
                var actions = new VisualElement();
                actions.style.flexDirection = FlexDirection.Row;
                actions.style.marginTop = 6;

                var openBtn = MakeMiniBtn(st.activity != null ? "Open ↗" : "+ Activity", () => OpenOrAssignStateActivity(st, stateKey, card.worldBound));
                actions.Add(openBtn);

                if (!isInitial)
                {
                    actions.Add(MakeMiniBtn("★ Initial", () =>
                    {
                        Undo.RecordObject(_ctx.Asset, "Set Initial FSM State");
                        _fsm.InitialStateGuid = st.stateGuid;
                        EditorUtility.SetDirty(_ctx.Asset);
                        _ctx.SerializedAsset.Update();
                        RebuildCanvas();
                    }));
                }

                actions.Add(MakeMiniBtn("×", () => DeleteState(st)));
                body.Add(actions);
                innerClip.Add(body);

                // Draggable Transition Output Port (right edge)
                var outPort = CreateTransitionPort(AliveStudioStyle.RoleGuard);
                outPort.tooltip = "Drag onto another state to create a transition arrow";
                outPort.RegisterCallback<PointerDownEvent>(evt =>
                {
                    if (evt.button != 0 || evt.altKey) return;
                    _wiringFromGuid = st.stateGuid;
                    _wirePointerId = evt.pointerId;
                    _wireMouseViewportPos = _viewport.WorldToLocal(evt.position);
                    _viewport.CapturePointer(evt.pointerId);
                    _gridAndArrows.MarkDirtyRepaint();
                    evt.StopPropagation();
                });
                card.Add(outPort);

                // Card Drag (5px threshold) + Select + Native Double-Click Drill-Down
                bool dragArmed = false;
                bool hasMoved = false;
                Vector2 startMouse = Vector2.zero;
                Vector2 startPos = Vector2.zero;

                card.RegisterCallback<PointerDownEvent>(evt =>
                {
                    if (evt.button != 0 || evt.altKey) return;
                    if (IsInsideButton(evt.target as VisualElement)) return;

                    double now = EditorApplication.timeSinceStartup;
                    bool isDoubleClick = evt.clickCount >= 2 ||
                                         (string.Equals(_lastClickStateGuid, st.stateGuid, StringComparison.Ordinal) && now - _lastClickTime < 0.45);

                    if (isDoubleClick)
                    {
                        _lastClickStateGuid = null;
                        _lastClickTime = 0.0;
                        dragArmed = false;
                        hasMoved = false;
                        OpenOrAssignStateActivity(st, stateKey, card.worldBound);
                        evt.StopPropagation();
                        return;
                    }

                    _lastClickStateGuid = st.stateGuid;
                    _lastClickTime = now;
                    SelectState(st, forceInspectorRebuild: false);

                    dragArmed = true;
                    hasMoved = false;
                    startMouse = evt.position;
                    startPos = _statePos[st.stateGuid];
                    card.CapturePointer(evt.pointerId);
                    evt.StopPropagation();
                });

                card.RegisterCallback<PointerMoveEvent>(evt =>
                {
                    if (!dragArmed) return;
                    if ((evt.pressedButtons & 1) == 0)
                    {
                        dragArmed = false;
                        if (card.HasPointerCapture(evt.pointerId)) card.ReleasePointer(evt.pointerId);
                        return;
                    }

                    Vector2 delta = (Vector2)evt.position - startMouse;
                    if (!hasMoved)
                    {
                        if (delta.sqrMagnitude < DragThresholdPx * DragThresholdPx) return;
                        hasMoved = true;
                    }

                    float z = Mathf.Max(0.25f, Zoom);
                    Vector2 next = startPos + delta / z;
                    _statePos[st.stateGuid] = next;
                    card.style.left = next.x;
                    card.style.top = next.y;
                    _ctx.Layout.SetPosition(stateKey, next);
                    RebuildTransitionPills();
                    _gridAndArrows.MarkDirtyRepaint();
                    evt.StopPropagation();
                });

                card.RegisterCallback<PointerUpEvent>(evt =>
                {
                    if (!dragArmed) return;
                    bool moved = hasMoved;
                    dragArmed = false;
                    hasMoved = false;
                    if (card.HasPointerCapture(evt.pointerId)) card.ReleasePointer(evt.pointerId);
                    if (moved) _ctx.SaveLayoutOnly();
                    evt.StopPropagation();
                });

                card.RegisterCallback<PointerCaptureOutEvent>(_ =>
                {
                    if (dragArmed && hasMoved) _ctx.SaveLayoutOnly();
                    dragArmed = false;
                    hasMoved = false;
                });

                card.RegisterCallback<PointerCancelEvent>(_ =>
                {
                    dragArmed = false;
                    hasMoved = false;
                });

                return card;
            }

            private void OpenOrAssignStateActivity(FsmStateEntryModel st, string stateKey, Rect anchorRect)
            {
                if (st.activity != null)
                {
                    _ctx.DrillInto(st.activity, st.displayName, stateKey);
                    return;
                }

                _ctx.OpenNodePalette(anchorRect, type =>
                {
                    Undo.RecordObject(_ctx.Asset, "Assign FSM State Activity");
                    var created = (ActivityNodeModel)Activator.CreateInstance(type);
                    created.RawNodeId = $"{st.displayName.ToLowerInvariant().Replace(' ', '_')}_act";
                    st.activity = created;
                    EditorUtility.SetDirty(_ctx.Asset);
                    _ctx.SerializedAsset.Update();
                    _ctx.DrillInto(created, st.displayName, stateKey);
                });
            }

            private void DeleteState(FsmStateEntryModel st)
            {
                Undo.RecordObject(_ctx.Asset, "Delete FSM State");
                _fsm.States.Remove(st);
                _fsm.Transitions.RemoveAll(t =>
                    string.Equals(t.fromStateGuid, st.stateGuid, StringComparison.Ordinal) ||
                    string.Equals(t.toStateGuid, st.stateGuid, StringComparison.Ordinal));
                if (string.Equals(_fsm.InitialStateGuid, st.stateGuid, StringComparison.Ordinal))
                {
                    _fsm.InitialStateGuid = _fsm.States.Count > 0 ? _fsm.States[0].stateGuid : string.Empty;
                }

                _selectedStateGuid = null;
                _selectedTransitionIndex = -1;
                EditorUtility.SetDirty(_ctx.Asset);
                _ctx.SerializedAsset.Update();
                _ctx.SelectNode(null, null);
                RebuildCanvas();
            }

            private void SelectState(FsmStateEntryModel st, bool forceInspectorRebuild)
            {
                if (!forceInspectorRebuild &&
                    string.Equals(_selectedStateGuid, st.stateGuid, StringComparison.Ordinal) &&
                    _selectedTransitionIndex == -1)
                {
                    return;
                }

                _selectedStateGuid = st.stateGuid;
                _selectedTransitionIndex = -1;
                HighlightSelection();
                _ctx.SelectNode(_fsm, StateKey(_ctx.ScopeKeyPrefix, st.stateGuid), container => BuildStateInspector(container, st));
            }

            private void SelectTransition(int index)
            {
                if (index < 0 || index >= _fsm.Transitions.Count) return;
                _selectedStateGuid = null;
                _selectedTransitionIndex = index;
                HighlightSelection();
                _ctx.SelectNode(_fsm, null, container => BuildTransitionInspector(container, index));
            }


            private void RebuildTransitionPills()
            {
                _pillsLayer.Clear();
                _pillButtons.Clear();

                for (int i = 0; i < _fsm.Transitions.Count; i++)
                {
                    if (!TryComputeTransitionCurve(i, out _, out _, out _, out Vector2 mid)) continue;

                    var tr = _fsm.Transitions[i];
                    int capturedIdx = i;
                    bool selected = i == _selectedTransitionIndex;

                    var pill = new Button(() => SelectTransition(capturedIdx))
                    {
                        text = FormatTriggerPill(tr)
                    };
                    pill.style.position = Position.Absolute;
                    pill.style.left = mid.x - 56f;
                    pill.style.top = mid.y - 11f;
                    pill.style.minWidth = 96f;
                    pill.style.height = 20f;
                    pill.style.fontSize = 10;
                    pill.style.paddingLeft = 7;
                    pill.style.paddingRight = 7;
                    pill.style.borderTopLeftRadius = 10;
                    pill.style.borderTopRightRadius = 10;
                    pill.style.borderBottomLeftRadius = 10;
                    pill.style.borderBottomRightRadius = 10;
                    StylePill(pill, tr.interruptMode, selected);

                    _pillButtons[i] = pill;
                    _pillsLayer.Add(pill);
                }
            }

            private static void StylePill(Button pill, FsmInterruptMode mode, bool selected)
            {
                Color accent = selected
                    ? new Color(1.0f, 0.88f, 0.35f)
                    : (mode == FsmInterruptMode.ForceAbort ? new Color(0.95f, 0.42f, 0.40f) : new Color(0.95f, 0.72f, 0.28f));

                pill.style.backgroundColor = selected ? new Color(0.28f, 0.25f, 0.14f, 0.98f) : new Color(0.14f, 0.15f, 0.19f, 0.95f);
                pill.style.color = selected ? new Color(1.0f, 0.95f, 0.70f) : new Color(0.90f, 0.93f, 0.98f);
                pill.style.borderTopWidth = selected ? 2 : 1;
                pill.style.borderBottomWidth = selected ? 2 : 1;
                pill.style.borderLeftWidth = selected ? 2 : 1;
                pill.style.borderRightWidth = selected ? 2 : 1;
                pill.style.borderTopColor = accent;
                pill.style.borderBottomColor = accent;
                pill.style.borderLeftColor = accent;
                pill.style.borderRightColor = accent;
            }

            private static string FormatTriggerPill(FsmTransitionEntryModel tr)
                => tr.trigger != null ? tr.trigger.FormatPillLabel() : "<No Trigger>";

        }
    }
}
