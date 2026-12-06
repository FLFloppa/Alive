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
    /// <summary>
    /// Native HFSM State Machine Canvas for Alive Graph Studio (auto-discovered via TypeCache).
    /// Features:
    /// - Reliable TrickleDown panning (MMB / RMB / Alt+LMB anywhere, or LMB drag on background) &amp; cursor-anchored zoom
    /// - Entry &amp; AnyState nodes with directed curved transition arrows and arrowheads
    /// - Drag-from-port wire creation between states (or AnyState -> State)
    /// - Clickable human-readable trigger pills on every arrow opening a zero-string Transition Inspector
    /// - Reliable native double-click drill-down into nested Activity graphs via breadcrumbs
    /// - Stable sidecar layout that preserves manual placement unless "Arrange Circle" / "Auto Layout" is clicked
    /// </summary>
    public sealed partial class FsmGraphView : IAliveGraphView
    {
        private const float StateWidth = 216f;
        private const float StateHeight = 90f;
        private const float SpecialWidth = 148f;
        private const float SpecialHeight = 56f;
        private const float DragThresholdPx = 5f;

        public int Priority => 100;
        public string ViewBadge => "FSM";

        public bool CanHandle(ActivityNodeModel scopeRoot) => scopeRoot is FsmNodeModel;

        public VisualElement BuildView(IAliveGraphViewContext context)
        {
            var controller = new FsmCanvasController(context, (FsmNodeModel)context.ScopeRoot);
            controller.Root.userData = controller;
            controller.UpdateLiveOverlay(context.LiveSnapshot);
            return controller.Root;
        }

        public void UpdateLiveOverlay(VisualElement viewRoot, IAliveGraphViewContext context)
        {
            if (viewRoot.userData is FsmCanvasController controller)
            {
                controller.UpdateLiveOverlay(context.LiveSnapshot);
            }
        }

        public void AutoLayout(IAliveGraphViewContext context)
        {
            var fsm = (FsmNodeModel)context.ScopeRoot;
            ArrangeCircle(context.Layout, context.ScopeKeyPrefix, fsm, overwriteExisting: true);
            context.SaveLayoutOnly();
        }

        public void ResetCamera(IAliveGraphViewContext context)
        {
            context.Layout.SetPan(context.ScopeKeyPrefix, new Vector2(36f, 36f));
            context.Layout.SetZoom(context.ScopeKeyPrefix, 1.0f);
            context.SaveLayoutOnly();
        }

        private static string EntryKey(string prefix) => $"{prefix}/__entry";
        private static string AnyStateKey(string prefix) => $"{prefix}/__anystate";
        private static string StateKey(string prefix, string stateGuid) => $"{prefix}/state:{stateGuid}";

        private static bool ArrangeCircle(GraphLayoutMetadata layout, string prefix, FsmNodeModel fsm, bool overwriteExisting)
        {
            bool anyWritten = false;

            void PlaceIfNeeded(string key, Vector2 pos)
            {
                if (overwriteExisting || layout.Find(key) == null)
                {
                    layout.SetPosition(key, pos);
                    anyWritten = true;
                }
            }

            PlaceIfNeeded(EntryKey(prefix), new Vector2(44f, 80f));
            PlaceIfNeeded(AnyStateKey(prefix), new Vector2(44f, 220f));

            int count = fsm.States.Count;
            if (count == 0) return anyWritten;

            if (count == 1)
            {
                fsm.States[0].EnsureGuid();
                PlaceIfNeeded(StateKey(prefix, fsm.States[0].stateGuid), new Vector2(320f, 120f));
                return anyWritten;
            }

            if (count == 2)
            {
                fsm.States[0].EnsureGuid();
                fsm.States[1].EnsureGuid();
                PlaceIfNeeded(StateKey(prefix, fsm.States[0].stateGuid), new Vector2(280f, 80f));
                PlaceIfNeeded(StateKey(prefix, fsm.States[1].stateGuid), new Vector2(580f, 190f));
                return anyWritten;
            }

            float radiusX = Mathf.Max(210f, count * 52f);
            float radiusY = Mathf.Max(150f, count * 38f);
            Vector2 center = new Vector2(260f + radiusX, 80f + radiusY);

            for (int i = 0; i < count; i++)
            {
                fsm.States[i].EnsureGuid();
                float angle = -Mathf.PI * 0.5f + (2f * Mathf.PI * i) / count;
                Vector2 pos = new Vector2(
                    center.x + Mathf.Cos(angle) * radiusX - StateWidth * 0.5f,
                    center.y + Mathf.Sin(angle) * radiusY - StateHeight * 0.5f);
                PlaceIfNeeded(StateKey(prefix, fsm.States[i].stateGuid), pos);
            }

            return anyWritten;
        }

        private sealed partial class FsmCanvasController
        {
            private readonly IAliveGraphViewContext _ctx;
            private readonly FsmNodeModel _fsm;

            private readonly VisualElement _root;
            private readonly VisualElement _viewport;
            private readonly VisualElement _gridLayer;
            private readonly VisualElement _gridAndArrows;
            private readonly VisualElement _nodesLayer;
            private readonly VisualElement _pillsLayer;

            private readonly Dictionary<string, Vector2> _statePos = new Dictionary<string, Vector2>(StringComparer.Ordinal);
            private readonly Dictionary<string, VisualElement> _stateCards = new Dictionary<string, VisualElement>(StringComparer.Ordinal);
            private readonly Dictionary<string, Label> _stateLiveBadges = new Dictionary<string, Label>(StringComparer.Ordinal);
            private readonly Dictionary<int, Button> _pillButtons = new Dictionary<int, Button>();
            private readonly Dictionary<string, string> _diagScratch = new Dictionary<string, string>(StringComparer.Ordinal);

            private string? _liveActiveStateGuid;
            private bool _liveActiveStateStopping;
            private int _liveLastTransitionIndex = -1;

            private Vector2 _entryPos;
            private Vector2 _anyStatePos;

            private string? _selectedStateGuid;
            private int _selectedTransitionIndex = -1;
            private string? _lastClickStateGuid;
            private double _lastClickTime;

            // Pan state (TrickleDown)
            private bool _isPanning;
            private bool _panStartedFromBackgroundLmb;
            private bool _panHasMoved;
            private Vector2 _panStartMouse;
            private Vector2 _panStartOffset;

            // Drag-to-connect transition state (null = not wiring, "" = from AnyState, else stateGuid)
            private string? _wiringFromGuid;
            private int _wirePointerId = -1;
            private Vector2 _wireMouseViewportPos;

            public VisualElement Root => _root;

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

            public FsmCanvasController(IAliveGraphViewContext ctx, FsmNodeModel fsm)
            {
                _ctx = ctx;
                _fsm = fsm;

                _root = new VisualElement();
                _root.style.flexGrow = 1;
                _root.style.flexDirection = FlexDirection.Column;

                // Interactive viewport (no redundant top grey bar — actions live in floating bottom-left HUD!)
                _viewport = new VisualElement();
                _viewport.style.flexGrow = 1;
                _viewport.style.overflow = Overflow.Hidden;
                _viewport.style.backgroundColor = AliveStudioStyle.CanvasBg;
                _viewport.pickingMode = PickingMode.Position;
                _viewport.focusable = true;

                _gridLayer = new VisualElement();
                _gridLayer.style.position = Position.Absolute;
                _gridLayer.style.left = 0;
                _gridLayer.style.top = 0;
                _gridLayer.style.right = 0;
                _gridLayer.style.bottom = 0;
                _gridLayer.pickingMode = PickingMode.Ignore;
                _gridLayer.generateVisualContent += DrawGridLayer;
                _viewport.Add(_gridLayer);

                _gridAndArrows = new VisualElement();
                _gridAndArrows.style.position = Position.Absolute;
                _gridAndArrows.style.left = 0;
                _gridAndArrows.style.top = 0;
                _gridAndArrows.style.right = 0;
                _gridAndArrows.style.bottom = 0;
                _gridAndArrows.pickingMode = PickingMode.Ignore;
                _gridAndArrows.generateVisualContent += DrawGridAndArrows;
                _viewport.Add(_gridAndArrows);

                _nodesLayer = new VisualElement();
                _nodesLayer.style.position = Position.Absolute;
                _nodesLayer.style.left = 0;
                _nodesLayer.style.top = 0;
                _nodesLayer.style.transformOrigin = new TransformOrigin(0, 0, 0);
                _nodesLayer.pickingMode = PickingMode.Ignore;
                _viewport.Add(_nodesLayer);

                _pillsLayer = new VisualElement();
                _pillsLayer.style.position = Position.Absolute;
                _pillsLayer.style.left = 0;
                _pillsLayer.style.top = 0;
                _pillsLayer.style.transformOrigin = new TransformOrigin(0, 0, 0);
                _pillsLayer.pickingMode = PickingMode.Ignore;
                _viewport.Add(_pillsLayer);

                // Floating bottom-left FSM Canvas HUD (matches TreeGraphView studio aesthetic)
                var hud = new VisualElement();
                hud.AddToClassList("alive-canvas-hud");

                var addStateBtn = new Button(AddNewState) { text = "+ State", tooltip = "Add a new FSM state" };
                addStateBtn.AddToClassList("alive-hud-btn");
                addStateBtn.AddToClassList("alive-hud-btn--active");
                hud.Add(addStateBtn);

                var arrangeBtn = new Button(() =>
                {
                    ArrangeCircle(_ctx.Layout, _ctx.ScopeKeyPrefix, _fsm, overwriteExisting: true);
                    _ctx.SaveLayoutOnly();
                    RebuildCanvas();
                }) { text = "Arrange Circle", tooltip = "Arrange all states cleanly in a circle" };
                arrangeBtn.AddToClassList("alive-hud-btn");
                hud.Add(arrangeBtn);

                var hintSep = new VisualElement();
                hintSep.style.width = 1;
                hintSep.style.height = 14;
                hintSep.style.backgroundColor = new Color(0.22f, 0.26f, 0.34f);
                hintSep.style.marginLeft = 5;
                hintSep.style.marginRight = 6;
                hud.Add(hintSep);

                var hint = new Label("Drag '→' to connect  •  Double-click state to open");
                hint.style.fontSize = 10;
                hint.style.color = new Color(0.58f, 0.65f, 0.76f);
                hint.style.marginRight = 4;
                hud.Add(hint);
                _viewport.Add(hud);

                // TrickleDown panning so MMB / RMB / Alt+LMB always work regardless of hovered node or pill
                _viewport.RegisterCallback<PointerDownEvent>(OnViewportPointerDown, TrickleDown.TrickleDown);
                _viewport.RegisterCallback<PointerMoveEvent>(OnViewportPointerMove, TrickleDown.TrickleDown);
                _viewport.RegisterCallback<PointerUpEvent>(OnViewportPointerUp, TrickleDown.TrickleDown);
                _viewport.RegisterCallback<PointerCancelEvent>(OnViewportPointerLost);
                _viewport.RegisterCallback<PointerCaptureOutEvent>(OnViewportPointerLost);
                _viewport.RegisterCallback<WheelEvent>(OnViewportWheel, TrickleDown.TrickleDown);
                _viewport.RegisterCallback<KeyDownEvent>(OnViewportKeyDown);

                _root.Add(_viewport);

                RebuildCanvas();
            }

            private void AddNewState()
            {
                Undo.RecordObject(_ctx.Asset, "Add FSM State");
                int num = _fsm.States.Count + 1;
                var created = new FsmStateEntryModel
                {
                    displayName = $"State {num}",
                    activity = new DelayNodeModel { RawNodeId = $"state_{num}_action" }
                };
                created.EnsureGuid();
                _fsm.States.Add(created);
                if (string.IsNullOrEmpty(_fsm.InitialStateGuid) || _fsm.States.Count == 1)
                {
                    _fsm.InitialStateGuid = created.stateGuid;
                }

                Vector2 newPos = new Vector2(300f + ((num - 1) % 3) * 260f, 90f + ((num - 1) / 3) * 145f);
                _ctx.Layout.SetPosition(StateKey(_ctx.ScopeKeyPrefix, created.stateGuid), newPos);
                _selectedStateGuid = null;
                _selectedTransitionIndex = -1;

                EditorUtility.SetDirty(_ctx.Asset);
                _ctx.SerializedAsset.Update();
                _ctx.SaveLayoutOnly();
                RebuildCanvas();
                SelectState(created, forceInspectorRebuild: true);
            }

            private void RebuildCanvas()
            {
                _nodesLayer.Clear();
                _statePos.Clear();
                _stateCards.Clear();
                _stateLiveBadges.Clear();

                for (int i = 0; i < _fsm.States.Count; i++)
                {
                    _fsm.States[i].EnsureGuid();
                }

                // Fill ONLY missing positions — NEVER overwrite already placed state cards!
                if (ArrangeCircle(_ctx.Layout, _ctx.ScopeKeyPrefix, _fsm, overwriteExisting: false))
                {
                    _ctx.SaveLayoutOnly();
                }

                _entryPos = _ctx.Layout.GetOrCreate(EntryKey(_ctx.ScopeKeyPrefix), new Vector2(44f, 80f)).position;
                _anyStatePos = _ctx.Layout.GetOrCreate(AnyStateKey(_ctx.ScopeKeyPrefix), new Vector2(44f, 220f)).position;

                _nodesLayer.Add(CreateSpecialCard(
                    title: "Entry",
                    subtitle: "Initial state",
                    accent: new Color(0.30f, 0.85f, 0.48f),
                    key: EntryKey(_ctx.ScopeKeyPrefix),
                    getPos: () => _entryPos,
                    setPos: p => _entryPos = p,
                    hasOutputPort: false,
                    wiringGuid: null));

                _nodesLayer.Add(CreateSpecialCard(
                    title: "Any State",
                    subtitle: "Global interrupt",
                    accent: new Color(0.24f, 0.80f, 0.82f),
                    key: AnyStateKey(_ctx.ScopeKeyPrefix),
                    getPos: () => _anyStatePos,
                    setPos: p => _anyStatePos = p,
                    hasOutputPort: true,
                    wiringGuid: string.Empty));

                for (int i = 0; i < _fsm.States.Count; i++)
                {
                    var st = _fsm.States[i];
                    string sKey = StateKey(_ctx.ScopeKeyPrefix, st.stateGuid);
                    Vector2 pos = _ctx.Layout.GetOrCreate(sKey, new Vector2(300f + i * 240f, 120f)).position;
                    _statePos[st.stateGuid] = pos;

                    var card = CreateStateCard(st, sKey);
                    _stateCards[st.stateGuid] = card;
                    _nodesLayer.Add(card);
                }

                RebuildTransitionPills();
                HighlightSelection();
                ApplyTransform();
                _gridAndArrows.MarkDirtyRepaint();
            }


            public void UpdateLiveOverlay(LiveGraphRuntimeSnapshot? snapshot)
            {
                _liveActiveStateGuid = null;
                _liveActiveStateStopping = false;
                _liveLastTransitionIndex = -1;

                foreach (var kv in _stateLiveBadges)
                {
                    kv.Value.style.display = DisplayStyle.None;
                }

                if (snapshot != null)
                {
                    var inst = snapshot.FindInstance(_fsm.NodeId.Value);
                    if (inst != null && (inst.Phase == ActivityPhase.Running || inst.Phase == ActivityPhase.Stopping))
                    {
                        LiveGraphRuntimeSnapshot.ReadDiagnostics(inst, _diagScratch);

                        // Map compiled StateId names back to stateGuid
                        var guidByCompiledName = new Dictionary<string, string>(StringComparer.Ordinal);
                        var usedNames = new HashSet<string>(StringComparer.Ordinal);
                        for (int i = 0; i < _fsm.States.Count; i++)
                        {
                            var st = _fsm.States[i];
                            string baseName = string.IsNullOrWhiteSpace(st.displayName) ? $"state_{i}" : st.displayName.Trim();
                            string unique = usedNames.Add(baseName) ? baseName : $"{baseName}_{st.stateGuid}";
                            guidByCompiledName[unique] = st.stateGuid;
                        }

                        if (_diagScratch.TryGetValue("CurrentState", out var curName) &&
                            guidByCompiledName.TryGetValue(curName, out var curGuid))
                        {
                            _liveActiveStateGuid = curGuid;
                            _liveActiveStateStopping = _diagScratch.ContainsKey("PendingTransitionTarget") || inst.Phase == ActivityPhase.Stopping;

                            if (_stateLiveBadges.TryGetValue(curGuid, out var badge))
                            {
                                badge.style.display = DisplayStyle.Flex;
                                if (_liveActiveStateStopping)
                                {
                                    string pending = _diagScratch.TryGetValue("PendingTransitionTarget", out var pt) ? $" → {pt}" : string.Empty;
                                    badge.text = $"◐ STOPPING{pending}";
                                    badge.style.backgroundColor = new Color(0.60f, 0.40f, 0.08f);
                                }
                                else
                                {
                                    badge.text = "● ACTIVE STATE";
                                    badge.style.backgroundColor = new Color(0.14f, 0.48f, 0.26f);
                                }
                            }
                        }

                        if (_diagScratch.TryGetValue("LastToState", out var lastToName) &&
                            guidByCompiledName.TryGetValue(lastToName, out var lastToGuid))
                        {
                            bool wasAny = _diagScratch.TryGetValue("LastWasAnyState", out var anyStr) &&
                                          string.Equals(anyStr, "true", StringComparison.Ordinal);
                            string lastFromGuid = string.Empty;
                            if (!wasAny &&
                                _diagScratch.TryGetValue("LastFromState", out var lastFromName) &&
                                guidByCompiledName.TryGetValue(lastFromName, out var resolvedFrom))
                            {
                                lastFromGuid = resolvedFrom;
                            }

                            for (int i = 0; i < _fsm.Transitions.Count; i++)
                            {
                                var tr = _fsm.Transitions[i];
                                if (string.Equals(tr.toStateGuid, lastToGuid, StringComparison.Ordinal) &&
                                    string.Equals(tr.fromStateGuid, lastFromGuid, StringComparison.Ordinal))
                                {
                                    _liveLastTransitionIndex = i;
                                    break;
                                }
                            }
                        }
                    }
                }

                HighlightSelection();
            }

            private void HighlightSelection()
            {
                foreach (var kv in _stateCards)
                {
                    bool sel = string.Equals(kv.Key, _selectedStateGuid, StringComparison.Ordinal);
                    bool isLiveActive = string.Equals(kv.Key, _liveActiveStateGuid, StringComparison.Ordinal);
                    Color liveCol = _liveActiveStateStopping
                        ? AliveStudioStyle.LiveStopping
                        : AliveStudioStyle.LiveRunning;

                    Color c = isLiveActive
                        ? liveCol
                        : (sel ? AliveStudioStyle.SelectionGold : AliveStudioStyle.CardBorder);
                    int bw = (isLiveActive || sel) ? 2 : 1;
                    kv.Value.style.borderBottomColor = c;
                    kv.Value.style.borderLeftColor = c;
                    kv.Value.style.borderRightColor = c;
                    kv.Value.style.borderBottomWidth = bw;
                    kv.Value.style.borderLeftWidth = bw;
                    kv.Value.style.borderRightWidth = bw;
                    kv.Value.style.backgroundColor = isLiveActive
                        ? (_liveActiveStateStopping ? AliveStudioStyle.LiveStoppingBg : AliveStudioStyle.LiveRunningBg)
                        : AliveStudioStyle.CardBg;
                }

                foreach (var kv in _pillButtons)
                {
                    if (kv.Key >= 0 && kv.Key < _fsm.Transitions.Count)
                    {
                        bool isLastFired = kv.Key == _liveLastTransitionIndex;
                        StylePill(kv.Value, _fsm.Transitions[kv.Key].interruptMode, kv.Key == _selectedTransitionIndex);
                        if (isLastFired && kv.Key != _selectedTransitionIndex)
                        {
                            var glow = new Color(0.24f, 0.92f, 0.56f);
                            kv.Value.style.borderTopColor = glow;
                            kv.Value.style.borderBottomColor = glow;
                            kv.Value.style.borderLeftColor = glow;
                            kv.Value.style.borderRightColor = glow;
                            kv.Value.style.borderTopWidth = 2;
                            kv.Value.style.borderBottomWidth = 2;
                            kv.Value.style.borderLeftWidth = 2;
                            kv.Value.style.borderRightWidth = 2;
                            kv.Value.style.backgroundColor = new Color(0.12f, 0.32f, 0.22f, 0.98f);
                        }
                    }
                }

                _gridAndArrows.MarkDirtyRepaint();
            }

            private bool TryGetSourceRect(string fromGuid, out Rect rect)
            {
                if (string.IsNullOrEmpty(fromGuid))
                {
                    rect = new Rect(_anyStatePos.x, _anyStatePos.y, SpecialWidth, SpecialHeight);
                    return true;
                }

                if (_statePos.TryGetValue(fromGuid, out var p))
                {
                    rect = new Rect(p.x, p.y, StateWidth, StateHeight);
                    return true;
                }

                rect = default;
                return false;
            }


            private void OnViewportPointerDown(PointerDownEvent evt)
            {
                bool isExplicitPan = evt.button == 2 || evt.button == 1 || (evt.button == 0 && evt.altKey);
                bool isEmptyBackgroundLmb = evt.button == 0 && evt.target == _viewport;

                if (isExplicitPan || isEmptyBackgroundLmb)
                {
                    _isPanning = true;
                    _panStartedFromBackgroundLmb = isEmptyBackgroundLmb && !isExplicitPan;
                    _panHasMoved = false;
                    _panStartMouse = evt.position;
                    _panStartOffset = Pan;
                    _viewport.CapturePointer(evt.pointerId);
                    _viewport.Focus();

                    if (isExplicitPan)
                    {
                        evt.StopImmediatePropagation();
                    }
                    else
                    {
                        evt.StopPropagation();
                    }
                }
            }

            private void OnViewportPointerMove(PointerMoveEvent evt)
            {
                if (_wiringFromGuid != null)
                {
                    _wireMouseViewportPos = _viewport.WorldToLocal(evt.position);
                    _gridAndArrows.MarkDirtyRepaint();
                    return;
                }

                if (!_isPanning) return;

                if (evt.pressedButtons == 0)
                {
                    EndPan(evt.pointerId, save: _panHasMoved);
                    return;
                }

                Vector2 delta = (Vector2)evt.position - _panStartMouse;
                if (!_panHasMoved && delta.sqrMagnitude >= 9f)
                {
                    _panHasMoved = true;
                }

                if (!_panStartedFromBackgroundLmb || _panHasMoved)
                {
                    Pan = _panStartOffset + delta;
                    ApplyTransform();
                    _gridAndArrows.MarkDirtyRepaint();
                }

                evt.StopPropagation();
            }

            private void OnViewportPointerUp(PointerUpEvent evt)
            {
                if (_wiringFromGuid != null && evt.pointerId == _wirePointerId)
                {
                    string fromGuid = _wiringFromGuid;
                    _wiringFromGuid = null;
                    _wirePointerId = -1;
                    if (_viewport.HasPointerCapture(evt.pointerId)) _viewport.ReleasePointer(evt.pointerId);

                    float zoom = Mathf.Max(0.25f, Zoom);
                    Vector2 canvasDrop = (_viewport.WorldToLocal(evt.position) - Pan) / zoom;

                    FsmStateEntryModel? targetState = null;
                    for (int i = 0; i < _fsm.States.Count; i++)
                    {
                        var st = _fsm.States[i];
                        if (_statePos.TryGetValue(st.stateGuid, out var pos))
                        {
                            var rect = new Rect(pos.x, pos.y, StateWidth, StateHeight);
                            if (rect.Contains(canvasDrop))
                            {
                                targetState = st;
                                break;
                            }
                        }
                    }

                    if (targetState != null)
                    {
                        Undo.RecordObject(_ctx.Asset, "Create FSM Transition");
                        var created = new FsmTransitionEntryModel
                        {
                            fromStateGuid = fromGuid,
                            toStateGuid = targetState.stateGuid,
                            trigger = new BoolFactTriggerModel(),
                            interruptMode = string.IsNullOrEmpty(fromGuid) ? FsmInterruptMode.ForceAbort : FsmInterruptMode.SoftStop
                        };
                        _fsm.Transitions.Add(created);
                        EditorUtility.SetDirty(_ctx.Asset);
                        _ctx.SerializedAsset.Update();
                        RebuildTransitionPills();
                        SelectTransition(_fsm.Transitions.Count - 1);
                        _ctx.SetStatus($"Added transition: {_fsm.GetStateDisplayName(fromGuid)} → {targetState.displayName}. Pick its trigger in the Inspector.");
                    }

                    _gridAndArrows.MarkDirtyRepaint();
                    evt.StopPropagation();
                    return;
                }

                if (!_isPanning) return;

                bool wasBgClickWithoutDrag = _panStartedFromBackgroundLmb && !_panHasMoved;
                bool shouldSave = _panHasMoved;
                EndPan(evt.pointerId, save: shouldSave);

                if (wasBgClickWithoutDrag)
                {
                    _selectedStateGuid = null;
                    _selectedTransitionIndex = -1;
                    HighlightSelection();
                    _ctx.SelectNode(_fsm, null);
                }

                evt.StopPropagation();
            }

            private void OnViewportPointerLost(EventBase evt)
            {
                if (_isPanning)
                {
                    bool moved = _panHasMoved;
                    _isPanning = false;
                    _panStartedFromBackgroundLmb = false;
                    _panHasMoved = false;
                    if (moved) _ctx.SaveLayoutOnly();
                }

                if (_wiringFromGuid != null)
                {
                    _wiringFromGuid = null;
                    _wirePointerId = -1;
                    _gridAndArrows.MarkDirtyRepaint();
                }
            }

            private void EndPan(int pointerId, bool save)
            {
                _isPanning = false;
                _panStartedFromBackgroundLmb = false;
                _panHasMoved = false;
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
                Vector2 oldPan = Pan;
                Vector2 canvasPoint = (mouseLocal - oldPan) / oldZoom;
                Pan = mouseLocal - canvasPoint * newZoom;
                Zoom = newZoom;

                ApplyTransform();
                _gridAndArrows.MarkDirtyRepaint();
                evt.StopPropagation();
            }

            private void OnViewportKeyDown(KeyDownEvent evt)
            {
                if (evt.keyCode != KeyCode.Delete) return;

                if (_selectedTransitionIndex >= 0 && _selectedTransitionIndex < _fsm.Transitions.Count)
                {
                    Undo.RecordObject(_ctx.Asset, "Delete FSM Transition");
                    _fsm.Transitions.RemoveAt(_selectedTransitionIndex);
                    _selectedTransitionIndex = -1;
                    EditorUtility.SetDirty(_ctx.Asset);
                    _ctx.SerializedAsset.Update();
                    _ctx.SelectNode(null, null);
                    RebuildTransitionPills();
                    _gridAndArrows.MarkDirtyRepaint();
                    evt.StopPropagation();
                }
                else if (!string.IsNullOrEmpty(_selectedStateGuid))
                {
                    var st = _fsm.FindStateByGuid(_selectedStateGuid);
                    if (st != null)
                    {
                        DeleteState(st);
                        evt.StopPropagation();
                    }
                }
            }

            private void ApplyTransform()
            {
                Vector2 p = Pan;
                float z = Zoom;
                var tr = new Translate(p.x, p.y, 0f);
                var sc = new Scale(new Vector3(z, z, 1f));
                _nodesLayer.style.translate = tr;
                _nodesLayer.style.scale = sc;
                _pillsLayer.style.translate = tr;
                _pillsLayer.style.scale = sc;
                _gridLayer.MarkDirtyRepaint();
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

            private static VisualElement CreateTransitionPort(Color accent)
            {
                var dot = new VisualElement();
                dot.style.position = Position.Absolute;
                dot.style.right = -8;
                dot.style.top = 30;
                dot.style.width = 16;
                dot.style.height = 16;
                dot.style.borderTopLeftRadius = 8;
                dot.style.borderTopRightRadius = 8;
                dot.style.borderBottomLeftRadius = 8;
                dot.style.borderBottomRightRadius = 8;
                dot.style.backgroundColor = accent;
                dot.style.borderTopWidth = 2;
                dot.style.borderBottomWidth = 2;
                dot.style.borderLeftWidth = 2;
                dot.style.borderRightWidth = 2;
                dot.style.borderTopColor = Color.white;
                dot.style.borderBottomColor = Color.white;
                dot.style.borderLeftColor = Color.white;
                dot.style.borderRightColor = Color.white;
                dot.style.alignItems = Align.Center;
                dot.style.justifyContent = Justify.Center;

                var arrow = new Label("→");
                arrow.pickingMode = PickingMode.Ignore;
                arrow.style.fontSize = 10;
                arrow.style.unityFontStyleAndWeight = FontStyle.Bold;
                arrow.style.color = new Color(0.08f, 0.08f, 0.10f);
                dot.Add(arrow);
                return dot;
            }

            private static Button MakeMiniBtn(string text, Action onClick)
            {
                var b = new Button(onClick) { text = text };
                b.AddToClassList("alive-mini-btn");
                return b;
            }
        }
    }
}
