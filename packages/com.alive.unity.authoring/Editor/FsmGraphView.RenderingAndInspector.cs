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
            private void BuildStateInspector(VisualElement container, FsmStateEntryModel st)
            {
                var title = new Label("FSM State");
                title.style.unityFontStyleAndWeight = FontStyle.Bold;
                title.style.fontSize = 13;
                title.style.marginBottom = 6;
                container.Add(title);

                var nameField = new TextField("State Name") { value = st.displayName };
                nameField.RegisterValueChangedCallback(evt =>
                {
                    Undo.RecordObject(_ctx.Asset, "Rename FSM State");
                    st.displayName = evt.newValue;
                    EditorUtility.SetDirty(_ctx.Asset);
                    _ctx.SerializedAsset.Update();
                    RebuildCanvas();
                });
                container.Add(nameField);

                var termToggle = new Toggle("Is Terminal State") { value = st.isTerminal };
                termToggle.RegisterValueChangedCallback(evt =>
                {
                    Undo.RecordObject(_ctx.Asset, "Toggle FSM Terminal State");
                    st.isTerminal = evt.newValue;
                    EditorUtility.SetDirty(_ctx.Asset);
                    _ctx.SerializedAsset.Update();
                    RebuildCanvas();
                });
                container.Add(termToggle);

                bool isInit = string.Equals(_fsm.InitialStateGuid, st.stateGuid, StringComparison.Ordinal);
                var initBtn = new Button(() =>
                {
                    Undo.RecordObject(_ctx.Asset, "Set FSM Initial State");
                    _fsm.InitialStateGuid = st.stateGuid;
                    EditorUtility.SetDirty(_ctx.Asset);
                    _ctx.SerializedAsset.Update();
                    RebuildCanvas();
                    SelectState(st, forceInspectorRebuild: true);
                }) { text = isInit ? "★ Initial State" : "Set As Initial State" };
                initBtn.SetEnabled(!isInit);
                initBtn.style.marginTop = 4;
                container.Add(initBtn);

                // Nested activity controls
                var actHeader = new Label("Nested Activity");
                actHeader.style.unityFontStyleAndWeight = FontStyle.Bold;
                actHeader.style.marginTop = 10;
                actHeader.style.marginBottom = 4;
                container.Add(actHeader);

                string actLabel = st.activity != null
                    ? $"{AliveGraphContributionRegistry.GetDisplayName(st.activity.GetType())} ({st.activity.NodeId.Value})"
                    : "<None assigned>";
                var actInfo = new Label(actLabel);
                actInfo.style.color = new Color(0.76f, 0.84f, 0.94f);
                actInfo.style.marginBottom = 4;
                container.Add(actInfo);

                var actRow = new VisualElement();
                actRow.style.flexDirection = FlexDirection.Row;

                var openBtn = new Button(() =>
                    OpenOrAssignStateActivity(st, StateKey(_ctx.ScopeKeyPrefix, st.stateGuid), container.worldBound))
                {
                    text = st.activity != null ? "Open Activity Graph ↗" : "+ Choose Activity..."
                };
                openBtn.style.flexGrow = 1;
                actRow.Add(openBtn);

                var replaceBtn = new Button();
                replaceBtn.text = "Replace...";
                replaceBtn.clicked += () => _ctx.OpenNodePalette(replaceBtn.worldBound, type =>
                {
                    Undo.RecordObject(_ctx.Asset, "Replace FSM State Activity");
                    var created = (ActivityNodeModel)Activator.CreateInstance(type);
                    created.RawNodeId = $"{st.displayName.ToLowerInvariant().Replace(' ', '_')}_act";
                    st.activity = created;
                    EditorUtility.SetDirty(_ctx.Asset);
                    _ctx.SerializedAsset.Update();
                    RebuildCanvas();
                    SelectState(st, forceInspectorRebuild: true);
                });
                actRow.Add(replaceBtn);
                container.Add(actRow);

                // Outgoing transitions quick list
                var trHeader = new Label("Outgoing Transitions");
                trHeader.style.unityFontStyleAndWeight = FontStyle.Bold;
                trHeader.style.marginTop = 12;
                trHeader.style.marginBottom = 4;
                container.Add(trHeader);

                int count = 0;
                for (int i = 0; i < _fsm.Transitions.Count; i++)
                {
                    var tr = _fsm.Transitions[i];
                    if (!string.Equals(tr.fromStateGuid, st.stateGuid, StringComparison.Ordinal)) continue;
                    count++;
                    int capturedIdx = i;
                    var btn = new Button(() => SelectTransition(capturedIdx))
                    {
                        text = $"→ {_fsm.GetStateDisplayName(tr.toStateGuid)}  ({FormatTriggerPill(tr)})"
                    };
                    btn.style.unityTextAlign = TextAnchor.MiddleLeft;
                    btn.style.marginBottom = 2;
                    container.Add(btn);
                }

                if (count == 0)
                {
                    var none = new Label("No outgoing transitions. Drag the orange '→' port on this state onto another state.");
                    none.style.whiteSpace = WhiteSpace.Normal;
                    none.style.fontSize = 10;
                    none.style.color = new Color(0.65f, 0.70f, 0.76f);
                    container.Add(none);
                }
            }

            private void BuildTransitionInspector(VisualElement container, int transitionIndex)
            {
                if (transitionIndex < 0 || transitionIndex >= _fsm.Transitions.Count) return;
                var tr = _fsm.Transitions[transitionIndex];

                var title = new Label("FSM Transition");
                title.style.unityFontStyleAndWeight = FontStyle.Bold;
                title.style.fontSize = 13;
                title.style.marginBottom = 6;
                container.Add(title);

                var stateGuids = new List<string>();
                var stateLabels = new List<string>();
                for (int i = 0; i < _fsm.States.Count; i++)
                {
                    _fsm.States[i].EnsureGuid();
                    stateGuids.Add(_fsm.States[i].stateGuid);
                    stateLabels.Add(string.IsNullOrWhiteSpace(_fsm.States[i].displayName) ? $"State {i + 1}" : _fsm.States[i].displayName);
                }

                var fromGuids = new List<string> { string.Empty };
                var fromLabels = new List<string> { "[Any State]" };
                fromGuids.AddRange(stateGuids);
                fromLabels.AddRange(stateLabels);

                int fromIdx = Mathf.Max(0, fromGuids.IndexOf(tr.fromStateGuid));
                var fromDrop = new DropdownField("From State", fromLabels, fromIdx);
                fromDrop.RegisterValueChangedCallback(evt =>
                {
                    int idx = fromLabels.IndexOf(evt.newValue);
                    if (idx >= 0)
                    {
                        Undo.RecordObject(_ctx.Asset, "Change Transition Source");
                        tr.fromStateGuid = fromGuids[idx];
                        EditorUtility.SetDirty(_ctx.Asset);
                        _ctx.SerializedAsset.Update();
                        RebuildTransitionPills();
                        _gridAndArrows.MarkDirtyRepaint();
                    }
                });
                container.Add(fromDrop);

                if (stateLabels.Count > 0)
                {
                    int toIdx = Mathf.Max(0, stateGuids.IndexOf(tr.toStateGuid));
                    var toDrop = new DropdownField("To State", stateLabels, toIdx);
                    toDrop.RegisterValueChangedCallback(evt =>
                    {
                        int idx = stateLabels.IndexOf(evt.newValue);
                        if (idx >= 0)
                        {
                            Undo.RecordObject(_ctx.Asset, "Change Transition Target");
                            tr.toStateGuid = stateGuids[idx];
                            EditorUtility.SetDirty(_ctx.Asset);
                            _ctx.SerializedAsset.Update();
                            RebuildTransitionPills();
                            _gridAndArrows.MarkDirtyRepaint();
                        }
                    });
                    container.Add(toDrop);
                }

                // Open polymorphic trigger selector (auto-discovered via TypeCache!)
                var triggers = FsmTriggerDiscovery.GetAll();
                var trigLabels = new List<string>(triggers.Count);
                int curTrigIdx = 0;
                for (int t = 0; t < triggers.Count; t++)
                {
                    trigLabels.Add(triggers[t].DisplayName);
                    if (tr.trigger != null && tr.trigger.GetType() == triggers[t].Type)
                    {
                        curTrigIdx = t;
                    }
                }

                if (trigLabels.Count > 0)
                {
                    var triggerDrop = new DropdownField("Trigger", trigLabels, curTrigIdx);
                    triggerDrop.RegisterValueChangedCallback(evt =>
                    {
                        int nextIdx = trigLabels.IndexOf(evt.newValue);
                        if (nextIdx < 0 || nextIdx >= triggers.Count) return;
                        var nextType = triggers[nextIdx].Type;
                        if (tr.trigger != null && tr.trigger.GetType() == nextType) return;
                        Undo.RecordObject(_ctx.Asset, "Change Transition Trigger");
                        tr.trigger = Activator.CreateInstance(nextType) as FsmTransitionTriggerModel;
                        EditorUtility.SetDirty(_ctx.Asset);
                        _ctx.SerializedAsset.Update();
                        RebuildTransitionPills();
                        _gridAndArrows.MarkDirtyRepaint();
                        SelectTransition(transitionIndex);
                    });
                    container.Add(triggerDrop);
                }

                // Generic SerializedProperty fields for ANY built-in or user FsmTransitionTriggerModel
                var so = _ctx.SerializedAsset;
                so.Update();
                var fsmProp = AliveGraphViewRegistry.FindSerializedProperty(so, _fsm);
                var transitionsProp = fsmProp?.FindPropertyRelative("transitions");
                var trProp = transitionsProp != null && transitionIndex < transitionsProp.arraySize
                    ? transitionsProp.GetArrayElementAtIndex(transitionIndex)
                    : null;

                if (trProp != null)
                {
                    FsmTriggerDiscovery.BindTriggerChildFields(
                        container,
                        so,
                        trProp.FindPropertyRelative("trigger"),
                        () =>
                        {
                            EditorUtility.SetDirty(_ctx.Asset);
                            RebuildTransitionPills();
                            _gridAndArrows.MarkDirtyRepaint();
                        });
                }

                var interruptDrop = new EnumField("Interrupt Mode", tr.interruptMode);
                interruptDrop.RegisterValueChangedCallback(evt =>
                {
                    var nextMode = (FsmInterruptMode)evt.newValue;
                    if (nextMode == tr.interruptMode) return;
                    Undo.RecordObject(_ctx.Asset, "Change Transition Interrupt Mode");
                    tr.interruptMode = nextMode;
                    EditorUtility.SetDirty(_ctx.Asset);
                    _ctx.SerializedAsset.Update();
                    RebuildTransitionPills();
                    _gridAndArrows.MarkDirtyRepaint();
                });
                container.Add(interruptDrop);

                var delBtn = new Button(() =>
                {
                    if (transitionIndex >= 0 && transitionIndex < _fsm.Transitions.Count)
                    {
                        Undo.RecordObject(_ctx.Asset, "Delete FSM Transition");
                        _fsm.Transitions.RemoveAt(transitionIndex);
                        _selectedTransitionIndex = -1;
                        EditorUtility.SetDirty(_ctx.Asset);
                        _ctx.SerializedAsset.Update();
                        _ctx.SelectNode(null, null);
                        RebuildTransitionPills();
                        _gridAndArrows.MarkDirtyRepaint();
                    }
                }) { text = "Delete Transition" };
                delBtn.style.marginTop = 10;
                delBtn.style.backgroundColor = new Color(0.55f, 0.22f, 0.22f);
                container.Add(delBtn);
            }


            private bool TryComputeTransitionCurve(int index, out Vector2 start, out Vector2 control, out Vector2 end, out Vector2 midpoint)
            {
                start = control = end = midpoint = Vector2.zero;
                var tr = _fsm.Transitions[index];
                if (!TryGetSourceRect(tr.fromStateGuid, out var fromRect)) return false;
                if (!_statePos.TryGetValue(tr.toStateGuid, out var toPos)) return false;
                var toRect = new Rect(toPos.x, toPos.y, StateWidth, StateHeight);

                int sameDirIndex = 0;
                bool hasReverse = false;
                for (int i = 0; i < _fsm.Transitions.Count; i++)
                {
                    var other = _fsm.Transitions[i];
                    if (string.Equals(other.fromStateGuid, tr.fromStateGuid, StringComparison.Ordinal) &&
                        string.Equals(other.toStateGuid, tr.toStateGuid, StringComparison.Ordinal))
                    {
                        if (i < index) sameDirIndex++;
                    }
                    else if (!string.IsNullOrEmpty(tr.fromStateGuid) &&
                             string.Equals(other.fromStateGuid, tr.toStateGuid, StringComparison.Ordinal) &&
                             string.Equals(other.toStateGuid, tr.fromStateGuid, StringComparison.Ordinal))
                    {
                        hasReverse = true;
                    }
                }

                Vector2 c0 = fromRect.center;
                Vector2 c1 = toRect.center;

                if (!string.IsNullOrEmpty(tr.fromStateGuid) && string.Equals(tr.fromStateGuid, tr.toStateGuid, StringComparison.Ordinal))
                {
                    float lift = 64f + sameDirIndex * 28f;
                    start = new Vector2(fromRect.xMin + 40f, fromRect.yMin);
                    end = new Vector2(fromRect.xMax - 40f, fromRect.yMin);
                    control = new Vector2(c0.x, fromRect.yMin - lift);
                    midpoint = EvalQuadratic(start, control, end, 0.5f);
                    return true;
                }

                Vector2 dir = (c1 - c0).normalized;
                if (dir.sqrMagnitude < 1e-4f) dir = Vector2.right;
                Vector2 perp = new Vector2(-dir.y, dir.x);

                float bend = (hasReverse ? 42f : 16f) + sameDirIndex * 34f;
                Vector2 rawMid = (c0 + c1) * 0.5f + perp * bend;

                start = ClipRayToRect(fromRect, (rawMid - c0).normalized);
                end = ClipRayToRect(toRect, (rawMid - c1).normalized);
                control = rawMid;
                midpoint = EvalQuadratic(start, control, end, 0.5f);
                return true;
            }

            private static Vector2 ClipRayToRect(Rect rect, Vector2 dir)
            {
                Vector2 center = rect.center;
                float halfW = rect.width * 0.5f + 4f;
                float halfH = rect.height * 0.5f + 4f;

                float tx = Mathf.Abs(dir.x) > 1e-4f ? halfW / Mathf.Abs(dir.x) : float.MaxValue;
                float ty = Mathf.Abs(dir.y) > 1e-4f ? halfH / Mathf.Abs(dir.y) : float.MaxValue;
                float t = Mathf.Min(tx, ty);
                return center + dir * t;
            }

            private static Vector2 EvalQuadratic(Vector2 a, Vector2 b, Vector2 c, float t)
            {
                float u = 1f - t;
                return u * u * a + 2f * u * t * b + t * t * c;
            }

            private void DrawGridLayer(MeshGenerationContext mgc)
            {
                float w = _gridLayer.resolvedStyle.width;
                float h = _gridLayer.resolvedStyle.height;
                if (w <= 2f || h <= 2f) return;
                AliveStudioStyle.DrawDotMatrixGrid(mgc, w, h, Pan, Mathf.Max(0.25f, Zoom));
            }

            private void DrawGridAndArrows(MeshGenerationContext mgc)
            {
                var painter = mgc.painter2D;
                float w = _gridAndArrows.resolvedStyle.width;
                float h = _gridAndArrows.resolvedStyle.height;
                if (w <= 2f || h <= 2f) return;

                float zoom = Mathf.Max(0.25f, Zoom);
                Vector2 pan = Pan;

                // 1. Entry -> Initial State arrow (green)
                var initialState = _fsm.FindStateByGuid(_fsm.InitialStateGuid) ?? (_fsm.States.Count > 0 ? _fsm.States[0] : null);
                if (initialState != null && _statePos.TryGetValue(initialState.stateGuid, out var initPos))
                {
                    var entryRect = new Rect(_entryPos.x, _entryPos.y, SpecialWidth, SpecialHeight);
                    var targetRect = new Rect(initPos.x, initPos.y, StateWidth, StateHeight);
                    Vector2 dir = (targetRect.center - entryRect.center).normalized;
                    if (dir.sqrMagnitude < 1e-4f) dir = Vector2.right;
                    Vector2 s = pan + ClipRayToRect(entryRect, dir) * zoom;
                    Vector2 e = pan + ClipRayToRect(targetRect, -dir) * zoom;
                    Vector2 ctrl = (s + e) * 0.5f + new Vector2(0f, -14f * zoom);
                    DrawCurvedArrow(painter, s, ctrl, e, new Color(0.32f, 0.88f, 0.52f), 2.5f, zoom);
                }

                // 2. All FSM transitions
                for (int i = 0; i < _fsm.Transitions.Count; i++)
                {
                    if (!TryComputeTransitionCurve(i, out var sC, out var cC, out var eC, out _)) continue;
                    var tr = _fsm.Transitions[i];
                    bool selected = i == _selectedTransitionIndex;
                    bool lastFired = i == _liveLastTransitionIndex;

                    Color col = selected
                        ? new Color(1.0f, 0.88f, 0.35f)
                        : (lastFired
                            ? new Color(0.24f, 0.92f, 0.56f)
                            : (tr.interruptMode == FsmInterruptMode.ForceAbort
                                ? new Color(0.95f, 0.42f, 0.40f, 0.92f)
                                : new Color(0.95f, 0.72f, 0.28f, 0.90f)));

                    float width = (selected || lastFired) ? 3.4f : 2.1f;
                    DrawCurvedArrow(painter, pan + sC * zoom, pan + cC * zoom, pan + eC * zoom, col, width, zoom, animateFlow: lastFired);
                }

                // 3. Live drag-to-connect wire preview
                if (_wiringFromGuid != null && TryGetSourceRect(_wiringFromGuid, out var fromRect))
                {
                    Vector2 start = pan + new Vector2(fromRect.xMax, fromRect.center.y) * zoom;
                    Vector2 end = _wireMouseViewportPos;
                    Vector2 ctrl = (start + end) * 0.5f + new Vector2(0f, -20f * zoom);
                    DrawCurvedArrow(painter, start, ctrl, end, new Color(0.40f, 0.96f, 0.72f), 2.6f, zoom);
                }
            }

            private static void DrawCurvedArrow(Painter2D painter, Vector2 start, Vector2 control, Vector2 end, Color color, float width, float zoom, bool animateFlow = false)
            {
                painter.strokeColor = color;
                painter.lineWidth = width;
                painter.BeginPath();
                painter.MoveTo(start);
                painter.QuadraticCurveTo(control, end);
                painter.Stroke();

                if (animateFlow)
                {
                    float phase = (float)((EditorApplication.timeSinceStartup * 0.85) % 1.0);
                    float radius = 3.8f * Mathf.Clamp(zoom, 0.7f, 1.25f);
                    painter.fillColor = Color.Lerp(color, Color.white, 0.55f);
                    Vector2 pt = EvalQuadratic(start, control, end, phase);
                    painter.BeginPath();
                    painter.Arc(pt, radius, 0f, 360f);
                    painter.Fill();
                }

                Vector2 tangent = (end - control).normalized;
                if (tangent.sqrMagnitude < 1e-4f) tangent = (end - start).normalized;
                if (tangent.sqrMagnitude < 1e-4f) return;

                Vector2 perp = new Vector2(-tangent.y, tangent.x);
                float headLen = 11f * Mathf.Clamp(zoom, 0.7f, 1.3f);
                float headHalfW = 5.5f * Mathf.Clamp(zoom, 0.7f, 1.3f);

                Vector2 tip = end;
                Vector2 left = end - tangent * headLen + perp * headHalfW;
                Vector2 right = end - tangent * headLen - perp * headHalfW;

                painter.fillColor = color;
                painter.BeginPath();
                painter.MoveTo(tip);
                painter.LineTo(left);
                painter.LineTo(right);
                painter.ClosePath();
                painter.Fill();
            }

        }
    }
}
