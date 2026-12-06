#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Alive.Core;
using R3;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Unity.Editor
{
    /// <summary>
    /// Swimlane Time-Scrubbing Visual Logger capturing structured TraceRecords across all AliveAgentHosts.
    /// Features:
    /// - 5 color-coded Domain Swimlanes (Brain, Lifecycle, Navigation/World, Sensing/Tokens, Intents)
    /// - One-click Domain Filter Chips (with noisy per-tick Intents hidden by default)
    /// - Clean tabular event rows (Time | Domain Badge | Agent | Concise Node &amp; Summary)
    /// - Resizable TwoPaneSplitView + Time-Travel sync directly into Alive Graph Studio
    /// - Post-mortem history preserved after exiting Play Mode + JSON export
    /// </summary>
    public sealed class AliveVisualLoggerWindow : EditorWindow
    {
        private const int MaxCapturedRecords = 10000;
        private const string AllAgentsOption = "All Agents (Squad)";

        private static readonly string[] LaneNames = { "Brain", "Lifecycle", "Nav / World", "Sensing", "Intents" };
        private static readonly Color[] LaneColors =
        {
            AliveStudioStyle.RoleParadigm,  // 0: FSM / Utility / GOAP / LLM
            AliveStudioStyle.RoleFlow,      // 1: Lifecycle
            AliveStudioStyle.RoleWorld,     // 2: Navigation / SmartObjects / SpatialQuery
            AliveStudioStyle.RoleSense,     // 3: Perception / Coordination Tokens
            new Color(0.76f, 0.50f, 0.72f)  // 4: Intents
        };

        private readonly List<TraceRecord> _captured = new List<TraceRecord>(1024);
        private readonly List<TraceRecord> _filtered = new List<TraceRecord>(512);
        private readonly List<string> _agentNames = new List<string> { AllAgentsOption };
        private readonly Dictionary<AliveAgentHost, IDisposable> _liveSubscriptions = new Dictionary<AliveAgentHost, IDisposable>();
        private readonly bool[] _laneEnabled = { true, true, true, true, false }; // Intents muted by default to avoid noise!

        [NonSerialized] private bool _isRecording = true;
        [NonSerialized] private bool _followLive = true;
        [NonSerialized] private string _selectedAgent = AllAgentsOption;
        [NonSerialized] private string _filterText = string.Empty;
        [NonSerialized] private double _scrubTime;
        [NonSerialized] private int _selectedEventIndex = -1;
        [NonSerialized] private bool _dirty;

        private Button? _recordButton;
        private Button? _followButton;
        private Button[]? _laneChips;
        private DropdownField? _agentDropdown;
        private TextField? _filterField;
        private Label? _statsLabel;
        private VisualElement? _timelineTrack;
        private Slider? _scrubSlider;
        private ListView? _eventListView;
        private Label? _detailHeader;
        private Label? _detailMeta;
        private Label? _detailBody;

        [MenuItem("Tools/Alive/Visual Logger", false, 3)]
        [MenuItem("Window/Alive/Visual Logger", false, 3)]
        public static void ShowWindow()
        {
            var win = GetWindow<AliveVisualLoggerWindow>();
            win.titleContent = new GUIContent("Alive Visual Logger");
            win.minSize = new Vector2(900f, 540f);
            win.Show();
        }

        private void OnEnable()
        {
            AliveDebugHub.HostsChanged += SyncHostSubscriptions;
            SyncHostSubscriptions();
        }

        private void OnDisable()
        {
            AliveDebugHub.HostsChanged -= SyncHostSubscriptions;
            foreach (var sub in _liveSubscriptions.Values) sub.Dispose();
            _liveSubscriptions.Clear();
        }

        public void CreateGUI()
        {
            var root = rootVisualElement;
            AliveStudioStyle.ApplyTheme(root);
            root.style.flexDirection = FlexDirection.Column;
            root.style.paddingLeft = 10;
            root.style.paddingRight = 10;
            root.style.paddingTop = 8;
            root.style.paddingBottom = 8;

            // 1. Primary Action Bar
            var toolbar = new VisualElement();
            toolbar.style.flexDirection = FlexDirection.Row;
            toolbar.style.alignItems = Align.Center;
            toolbar.style.marginBottom = 6;

            _recordButton = new Button(ToggleRecording) { text = "● Recording" };
            _recordButton.style.width = 102;
            _recordButton.style.marginRight = 4;
            toolbar.Add(_recordButton);

            _followButton = new Button(ToggleFollowLive) { text = "Follow: ON" };
            _followButton.style.width = 92;
            _followButton.style.marginRight = 4;
            toolbar.Add(_followButton);

            var clearBtn = new Button(ClearHistory) { text = "Clear" };
            clearBtn.style.marginRight = 4;
            toolbar.Add(clearBtn);

            var exportBtn = new Button(ExportJson) { text = "Export JSON…" };
            exportBtn.style.marginRight = 10;
            toolbar.Add(exportBtn);

            if (string.IsNullOrEmpty(_selectedAgent) || !_agentNames.Contains(_selectedAgent))
            {
                _selectedAgent = AllAgentsOption;
            }

            _agentDropdown = new DropdownField(_agentNames, Mathf.Max(0, _agentNames.IndexOf(_selectedAgent)));
            _agentDropdown.AddToClassList("alive-no-label");
            _agentDropdown.style.width = 186;
            _agentDropdown.style.marginRight = 8;
            _agentDropdown.RegisterValueChangedCallback(evt =>
            {
                _selectedAgent = evt.newValue ?? AllAgentsOption;
                RebuildFilteredView(preserveSelection: false);
            });
            toolbar.Add(_agentDropdown);

            var filterLbl = new Label("Filter");
            filterLbl.style.color = new Color(0.58f, 0.65f, 0.76f);
            filterLbl.style.marginRight = 6;
            toolbar.Add(filterLbl);

            _filterField = new TextField();
            _filterField.AddToClassList("alive-no-label");
            _filterField.style.flexGrow = 1;
            _filterField.tooltip = "Filter by event kind, node name, agent, or payload text";
            _filterField.RegisterValueChangedCallback(evt =>
            {
                _filterText = evt.newValue ?? string.Empty;
                RebuildFilteredView(preserveSelection: false);
            });
            toolbar.Add(_filterField);
            root.Add(toolbar);

            // 2. Domain Filter Chips & Scrubber Nav
            var chipsRow = new VisualElement();
            chipsRow.style.flexDirection = FlexDirection.Row;
            chipsRow.style.alignItems = Align.Center;
            chipsRow.style.marginBottom = 6;

            var prevBtn = new Button(() => StepEvent(-1)) { text = "◀" };
            prevBtn.AddToClassList("alive-mini-btn");
            prevBtn.tooltip = "Previous event";
            chipsRow.Add(prevBtn);

            var nextBtn = new Button(() => StepEvent(+1)) { text = "▶" };
            nextBtn.AddToClassList("alive-mini-btn");
            nextBtn.style.marginRight = 10;
            nextBtn.tooltip = "Next event";
            chipsRow.Add(nextBtn);

            _laneChips = new Button[LaneNames.Length];
            for (int i = 0; i < LaneNames.Length; i++)
            {
                int laneIdx = i;
                var chip = new Button(() =>
                {
                    _laneEnabled[laneIdx] = !_laneEnabled[laneIdx];
                    UpdateLaneChipVisuals();
                    RebuildFilteredView(preserveSelection: false);
                })
                {
                    text = LaneNames[i],
                    tooltip = $"Toggle {LaneNames[i]} events in timeline & list"
                };
                chip.AddToClassList("alive-chip");
                _laneChips[i] = chip;
                chipsRow.Add(chip);
            }

            UpdateLaneChipVisuals();

            var flexSpacer = new VisualElement();
            flexSpacer.style.flexGrow = 1;
            chipsRow.Add(flexSpacer);

            _statsLabel = new Label("0 events (enter Play Mode to record)");
            _statsLabel.style.fontSize = 10.5f;
            _statsLabel.style.color = new Color(0.62f, 0.68f, 0.78f);
            chipsRow.Add(_statsLabel);
            root.Add(chipsRow);

            // 3. Multi-Lane Swimlane Timeline (Left lane labels + Painter2D Swimlane Canvas)
            var swimCard = new VisualElement();
            swimCard.AddToClassList("alive-section-card");
            swimCard.style.paddingLeft = 0;
            swimCard.style.paddingRight = 0;
            swimCard.style.paddingTop = 0;
            swimCard.style.paddingBottom = 0;
            swimCard.style.overflow = Overflow.Hidden;
            swimCard.style.marginBottom = 4;

            var swimRow = new VisualElement();
            swimRow.style.flexDirection = FlexDirection.Row;
            swimRow.style.height = 84;

            var laneLegend = new VisualElement();
            laneLegend.style.width = 92;
            laneLegend.style.backgroundColor = new Color(0.09f, 0.11f, 0.15f);
            laneLegend.style.borderRightWidth = 1;
            laneLegend.style.borderRightColor = new Color(0.18f, 0.22f, 0.29f);
            laneLegend.style.justifyContent = Justify.SpaceAround;
            laneLegend.style.paddingLeft = 7;

            for (int i = 0; i < LaneNames.Length; i++)
            {
                var l = new Label(LaneNames[i]);
                l.style.fontSize = 9;
                l.style.color = LaneColors[i];
                l.style.unityFontStyleAndWeight = FontStyle.Bold;
                laneLegend.Add(l);
            }

            swimRow.Add(laneLegend);

            _timelineTrack = new VisualElement();
            _timelineTrack.style.flexGrow = 1;
            _timelineTrack.style.backgroundColor = new Color(0.075f, 0.090f, 0.120f);
            _timelineTrack.generateVisualContent += DrawSwimlaneTimeline;
            _timelineTrack.RegisterCallback<PointerDownEvent>(OnTimelinePointer);
            _timelineTrack.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if ((evt.pressedButtons & 1) != 0) OnTimelinePointer(evt);
            });
            swimRow.Add(_timelineTrack);
            swimCard.Add(swimRow);
            root.Add(swimCard);

            _scrubSlider = new Slider(0f, 1f);
            _scrubSlider.style.marginBottom = 6;
            _scrubSlider.RegisterValueChangedCallback(evt =>
            {
                if (_filtered.Count == 0) return;
                _followLive = false;
                UpdateToolbarLabels();
                SetScrubNormalized(evt.newValue);
            });
            root.Add(_scrubSlider);

            // 4. Resizable TwoPaneSplitView: Tabular Event Feed | Rich Detail Inspector
            var split = new TwoPaneSplitView(fixedPaneIndex: 1, fixedPaneStartDimension: 330f, TwoPaneSplitViewOrientation.Horizontal);
            split.style.flexGrow = 1;

            var listCard = new VisualElement();
            listCard.AddToClassList("alive-section-card");
            listCard.style.flexGrow = 1;
            listCard.style.paddingLeft = 0;
            listCard.style.paddingRight = 0;
            listCard.style.paddingTop = 0;
            listCard.style.paddingBottom = 0;
            listCard.style.marginBottom = 0;
            listCard.style.marginRight = 4;
            listCard.style.overflow = Overflow.Hidden;

            _eventListView = new ListView
            {
                itemsSource = _filtered,
                fixedItemHeight = 23,
                makeItem = MakeEventRow,
                bindItem = BindEventRow
            };
            _eventListView.style.flexGrow = 1;
            _eventListView.selectedIndicesChanged += indices =>
            {
                foreach (int idx in indices)
                {
                    if (idx >= 0 && idx < _filtered.Count)
                    {
                        _selectedEventIndex = idx;
                        _scrubTime = _filtered[idx].ElapsedSeconds;
                        _followLive = false;
                        UpdateToolbarLabels();
                        RefreshDetailCard();
                        _timelineTrack?.MarkDirtyRepaint();
                        AliveTimeTravelBridge.PublishFromTrace(_captured, _filtered[idx]);
                        break;
                    }
                }
            };
            listCard.Add(_eventListView);
            split.Add(listCard);

            var detailPane = new VisualElement();
            detailPane.AddToClassList("alive-section-card");
            detailPane.style.minWidth = 240;
            detailPane.style.marginBottom = 0;
            detailPane.style.marginLeft = 4;
            detailPane.style.paddingLeft = 10;
            detailPane.style.paddingRight = 10;
            detailPane.style.paddingTop = 8;
            detailPane.style.paddingBottom = 8;

            _detailHeader = new Label("No event selected");
            _detailHeader.style.unityFontStyleAndWeight = FontStyle.Bold;
            _detailHeader.style.fontSize = 12;
            _detailHeader.style.color = new Color(0.94f, 0.96f, 1f);
            _detailHeader.style.marginBottom = 3;
            detailPane.Add(_detailHeader);

            _detailMeta = new Label("Enter Play Mode to record AI decisions, or scrub the timeline to inspect past events.");
            _detailMeta.style.whiteSpace = WhiteSpace.Normal;
            _detailMeta.style.fontSize = 10;
            _detailMeta.style.color = new Color(0.58f, 0.65f, 0.76f);
            _detailMeta.style.marginBottom = 8;
            detailPane.Add(_detailMeta);

            var detailScroll = new ScrollView();
            detailScroll.style.flexGrow = 1;
            _detailBody = new Label();
            _detailBody.style.whiteSpace = WhiteSpace.Normal;
            _detailBody.style.fontSize = 11;
            _detailBody.style.color = new Color(0.84f, 0.89f, 0.96f);
            detailScroll.Add(_detailBody);
            detailPane.Add(detailScroll);

            split.Add(detailPane);
            root.Add(split);

            UpdateToolbarLabels();
            SyncHostSubscriptions();
            RebuildFilteredView(preserveSelection: false);

            root.schedule.Execute(() =>
            {
                SyncHostSubscriptions();
                if (_dirty)
                {
                    _dirty = false;
                    RebuildFilteredView(preserveSelection: !_followLive);
                }
            }).Every(120);
        }

        private static VisualElement MakeEventRow()
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.paddingLeft = 6;
            row.style.paddingRight = 6;
            row.style.borderBottomWidth = 1;
            row.style.borderBottomColor = new Color(0.14f, 0.17f, 0.22f, 0.65f);

            var timeLbl = new Label { name = "time" };
            timeLbl.style.width = 52;
            timeLbl.style.fontSize = 10;
            timeLbl.style.color = new Color(0.56f, 0.62f, 0.72f);
            timeLbl.style.flexShrink = 0;
            row.Add(timeLbl);

            var badgeLbl = new Label { name = "badge" };
            badgeLbl.AddToClassList("alive-badge-pill");
            badgeLbl.style.width = 62;
            badgeLbl.style.unityTextAlign = TextAnchor.MiddleCenter;
            badgeLbl.style.marginRight = 6;
            badgeLbl.style.flexShrink = 0;
            row.Add(badgeLbl);

            var agentLbl = new Label { name = "agent" };
            agentLbl.style.width = 108;
            agentLbl.style.fontSize = 10.5f;
            agentLbl.style.color = new Color(0.80f, 0.86f, 0.94f);
            agentLbl.style.overflow = Overflow.Hidden;
            agentLbl.style.textOverflow = TextOverflow.Ellipsis;
            agentLbl.style.whiteSpace = WhiteSpace.NoWrap;
            agentLbl.style.marginRight = 6;
            agentLbl.style.flexShrink = 0;
            row.Add(agentLbl);

            var msgLbl = new Label { name = "msg" };
            msgLbl.style.flexGrow = 1;
            msgLbl.style.fontSize = 10.5f;
            msgLbl.style.overflow = Overflow.Hidden;
            msgLbl.style.textOverflow = TextOverflow.Ellipsis;
            msgLbl.style.whiteSpace = WhiteSpace.NoWrap;
            row.Add(msgLbl);

            return row;
        }

        private void BindEventRow(VisualElement ve, int index)
        {
            if (index < 0 || index >= _filtered.Count) return;
            var r = _filtered[index];
            int lane = ClassifyLane(r.Payload.EventKind);
            Color c = LaneColors[lane];

            ve.Q<Label>("time").text = $"{r.ElapsedSeconds:F2}s";

            var badge = ve.Q<Label>("badge");
            badge.text = ShortDomainBadge(r.Payload.EventKind);
            badge.style.color = c;
            badge.style.backgroundColor = new Color(c.r * 0.16f, c.g * 0.16f, c.b * 0.16f, 0.9f);

            ve.Q<Label>("agent").text = r.AgentId.Value;

            string nodeLeaf = ShortNodeLeaf(r.Source.FullPath);
            string summary = AliveTraceFormatterRegistry.FormatPayload(r.Payload);
            var msg = ve.Q<Label>("msg");
            msg.text = string.IsNullOrEmpty(nodeLeaf) ? summary : $"{nodeLeaf}  ·  {summary}";
            msg.style.color = new Color(0.86f, 0.90f, 0.96f);
        }

        private static int ClassifyLane(string kind)
        {
            if (string.IsNullOrEmpty(kind)) return 1;
            if (kind.StartsWith("intents.", StringComparison.OrdinalIgnoreCase)) return 4;
            if (kind.StartsWith("fsm.", StringComparison.OrdinalIgnoreCase) ||
                kind.StartsWith("utility.", StringComparison.OrdinalIgnoreCase) ||
                kind.StartsWith("goap.", StringComparison.OrdinalIgnoreCase) ||
                kind.StartsWith("llm.", StringComparison.OrdinalIgnoreCase)) return 0;
            if (kind.StartsWith("nav.", StringComparison.OrdinalIgnoreCase) ||
                kind.StartsWith("smart", StringComparison.OrdinalIgnoreCase) ||
                kind.StartsWith("spatial.", StringComparison.OrdinalIgnoreCase)) return 2;
            if (kind.StartsWith("perception.", StringComparison.OrdinalIgnoreCase) ||
                kind.StartsWith("token", StringComparison.OrdinalIgnoreCase) ||
                kind.StartsWith("coord", StringComparison.OrdinalIgnoreCase)) return 3;
            return 1;
        }

        private static string ShortDomainBadge(string kind)
        {
            if (string.IsNullOrEmpty(kind)) return "TRACE";
            int dot = kind.IndexOf('.');
            string prefix = dot > 0 ? kind.Substring(0, dot) : kind;
            return prefix.Length > 7 ? prefix.Substring(0, 7).ToUpperInvariant() : prefix.ToUpperInvariant();
        }

        private static string ShortNodeLeaf(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) return string.Empty;
            int slash = fullPath.LastIndexOf('/');
            return slash >= 0 && slash + 1 < fullPath.Length ? fullPath.Substring(slash + 1) : fullPath;
        }

        private void UpdateLaneChipVisuals()
        {
            if (_laneChips == null) return;
            for (int i = 0; i < _laneChips.Length; i++)
            {
                bool on = _laneEnabled[i];
                _laneChips[i].EnableInClassList("alive-chip--active", on);
                Color c = LaneColors[i];
                _laneChips[i].style.borderTopColor = on ? c : new Color(0.18f, 0.21f, 0.28f);
                _laneChips[i].style.borderBottomColor = on ? c : new Color(0.18f, 0.21f, 0.28f);
                _laneChips[i].style.borderLeftColor = on ? c : new Color(0.18f, 0.21f, 0.28f);
                _laneChips[i].style.borderRightColor = on ? c : new Color(0.18f, 0.21f, 0.28f);
                _laneChips[i].style.color = on ? Color.Lerp(c, Color.white, 0.55f) : new Color(0.48f, 0.54f, 0.64f);
            }
        }

        private void SyncHostSubscriptions()
        {
            var activeHosts = AliveDebugHub.Hosts;
            for (int i = 0; i < activeHosts.Count; i++)
            {
                var host = activeHosts[i];
                if (host == null || _liveSubscriptions.ContainsKey(host)) continue;

                var sink = host.DebugTraceSink;
                if (sink == null) continue;

                var existing = new List<TraceRecord>(sink.Count);
                sink.CopyChronologicalTo(existing);
                for (int r = 0; r < existing.Count; r++) CaptureRecord(existing[r]);

                var sub = sink.LiveRecords.Subscribe(rec =>
                {
                    if (_isRecording) CaptureRecord(rec);
                });
                _liveSubscriptions[host] = sub;
            }

            var stale = new List<AliveAgentHost>();
            foreach (var kv in _liveSubscriptions)
            {
                if (kv.Key == null || kv.Key.DebugTraceSink == null)
                {
                    kv.Value.Dispose();
                    stale.Add(kv.Key!);
                }
            }

            for (int i = 0; i < stale.Count; i++) _liveSubscriptions.Remove(stale[i]);
        }

        private void CaptureRecord(in TraceRecord record)
        {
            if (_captured.Count >= MaxCapturedRecords)
            {
                _captured.RemoveRange(0, MaxCapturedRecords / 10);
            }

            _captured.Add(record);

            string id = record.AgentId.Value;
            if (!string.IsNullOrEmpty(id) && !_agentNames.Contains(id))
            {
                _agentNames.Add(id);
                if (_agentDropdown != null) _agentDropdown.choices = new List<string>(_agentNames);
            }

            _dirty = true;
        }

        private void RebuildFilteredView(bool preserveSelection)
        {
            if (string.IsNullOrEmpty(_selectedAgent) || !_agentNames.Contains(_selectedAgent))
            {
                _selectedAgent = AllAgentsOption;
                _agentDropdown?.SetValueWithoutNotify(AllAgentsOption);
            }

            _filtered.Clear();
            bool allAgents = string.Equals(_selectedAgent, AllAgentsOption, StringComparison.Ordinal);

            for (int i = 0; i < _captured.Count; i++)
            {
                var rec = _captured[i];
                int lane = ClassifyLane(rec.Payload.EventKind);
                if (!_laneEnabled[lane]) continue;

                if (!allAgents && !string.Equals(rec.AgentId.Value, _selectedAgent, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(_filterText))
                {
                    string summary = AliveTraceFormatterRegistry.FormatPayload(rec.Payload);
                    bool match =
                        rec.Payload.EventKind.IndexOf(_filterText, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        rec.Source.FullPath.IndexOf(_filterText, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        rec.AgentId.Value.IndexOf(_filterText, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        summary.IndexOf(_filterText, StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!match) continue;
                }

                _filtered.Add(rec);
            }

            if (_filtered.Count == 0)
            {
                _selectedEventIndex = -1;
                _scrubTime = 0.0;
            }
            else if (_followLive || !preserveSelection || _selectedEventIndex < 0 || _selectedEventIndex >= _filtered.Count)
            {
                _selectedEventIndex = _filtered.Count - 1;
                _scrubTime = _filtered[_selectedEventIndex].ElapsedSeconds;
                _scrubSlider?.SetValueWithoutNotify(1f);
            }

            _eventListView?.RefreshItems();
            if (_followLive && _selectedEventIndex >= 0)
            {
                _eventListView?.ScrollToItem(_selectedEventIndex);
            }

            UpdateStatsLabel();
            RefreshDetailCard();
            _timelineTrack?.MarkDirtyRepaint();
        }

        private void OnTimelinePointer(IPointerEvent evt)
        {
            if (_timelineTrack == null || _filtered.Count == 0) return;
            float width = _timelineTrack.resolvedStyle.width;
            if (width <= 1f) return;

            float norm = Mathf.Clamp01(evt.localPosition.x / width);
            _followLive = false;
            UpdateToolbarLabels();
            _scrubSlider?.SetValueWithoutNotify(norm);
            SetScrubNormalized(norm);
        }

        private void SetScrubNormalized(float norm)
        {
            if (_filtered.Count == 0) return;
            double tMin = _filtered[0].ElapsedSeconds;
            double tMax = _filtered[_filtered.Count - 1].ElapsedSeconds;
            _scrubTime = tMin + (tMax - tMin) * Mathf.Clamp01(norm);

            int best = 0;
            for (int i = 0; i < _filtered.Count; i++)
            {
                if (_filtered[i].ElapsedSeconds <= _scrubTime + 1e-6) best = i;
                else break;
            }

            SelectEventIndex(best);
        }

        private void StepEvent(int delta)
        {
            if (_filtered.Count == 0) return;
            _followLive = false;
            UpdateToolbarLabels();
            SelectEventIndex(Mathf.Clamp(_selectedEventIndex + delta, 0, _filtered.Count - 1));
        }

        private void SelectEventIndex(int index)
        {
            if (index < 0 || index >= _filtered.Count) return;
            _selectedEventIndex = index;
            _scrubTime = _filtered[index].ElapsedSeconds;

            double tMin = _filtered[0].ElapsedSeconds;
            double tMax = _filtered[_filtered.Count - 1].ElapsedSeconds;
            float norm = tMax > tMin ? (float)((_scrubTime - tMin) / (tMax - tMin)) : 1f;
            _scrubSlider?.SetValueWithoutNotify(Mathf.Clamp01(norm));

            _eventListView?.SetSelectionWithoutNotify(new[] { index });
            _eventListView?.ScrollToItem(index);
            UpdateStatsLabel();
            RefreshDetailCard();
            _timelineTrack?.MarkDirtyRepaint();
            AliveTimeTravelBridge.PublishFromTrace(_captured, _filtered[index]);
        }

        private void DrawSwimlaneTimeline(MeshGenerationContext mgc)
        {
            if (_timelineTrack == null) return;
            float w = _timelineTrack.resolvedStyle.width;
            float h = _timelineTrack.resolvedStyle.height;
            if (w <= 4f || h <= 4f) return;

            int laneCount = LaneNames.Length;
            float laneH = h / laneCount;

            // GPU-batched single-draw-call rendering via MeshWriteData (60+ FPS even at 10,000 captured records!)
            int stripeCount = laneCount / 2;
            int sepCount = laneCount - 1;
            int markerCount = _filtered.Count;
            int markerStride = markerCount > 10000 ? Mathf.CeilToInt(markerCount / 10000f) : 1;
            int drawnMarkers = markerCount > 0 ? (markerCount + markerStride - 1) / markerStride : 0;
            int playheadCount = markerCount > 0 ? 1 : 0;

            int totalQuads = stripeCount + sepCount + drawnMarkers + playheadCount;
            if (totalQuads <= 0) return;

            var mesh = mgc.Allocate(totalQuads * 4, totalQuads * 6);
            int vBase = 0;

            static void EmitQuad(MeshWriteData m, ref int vb, float x0, float y0, float x1, float y1, Color32 tint)
            {
                m.SetNextVertex(new Vertex { position = new Vector3(x0, y0, Vertex.nearZ), tint = tint });
                m.SetNextVertex(new Vertex { position = new Vector3(x1, y0, Vertex.nearZ), tint = tint });
                m.SetNextVertex(new Vertex { position = new Vector3(x1, y1, Vertex.nearZ), tint = tint });
                m.SetNextVertex(new Vertex { position = new Vector3(x0, y1, Vertex.nearZ), tint = tint });

                ushort b = (ushort)vb;
                m.SetNextIndex(b);
                m.SetNextIndex((ushort)(b + 1));
                m.SetNextIndex((ushort)(b + 2));
                m.SetNextIndex(b);
                m.SetNextIndex((ushort)(b + 2));
                m.SetNextIndex((ushort)(b + 3));
                vb += 4;
            }

            // 1. Subtle alternating lane stripes & horizontal separators
            Color32 stripeCol = new Color(1f, 1f, 1f, 0.024f);
            Color32 sepCol = new Color(0.16f, 0.19f, 0.26f, 0.7f);
            for (int l = 0; l < laneCount; l++)
            {
                if (l % 2 == 1)
                {
                    EmitQuad(mesh, ref vBase, 0f, l * laneH, w, (l + 1) * laneH, stripeCol);
                }

                if (l > 0)
                {
                    float y = l * laneH;
                    EmitQuad(mesh, ref vBase, 0f, y, w, y + 1f, sepCol);
                }
            }

            if (markerCount == 0) return;

            double tMin = _filtered[0].ElapsedSeconds;
            double tMax = _filtered[markerCount - 1].ElapsedSeconds;
            double span = Math.Max(0.001, tMax - tMin);

            // 2. Event markers positioned cleanly inside their semantic swimlane
            for (int i = 0; i < markerCount; i += markerStride)
            {
                var rec = _filtered[i];
                int lane = ClassifyLane(rec.Payload.EventKind);
                float x = (float)((rec.ElapsedSeconds - tMin) / span) * (w - 6f) + 3f;
                float y0 = lane * laneH + 3f;
                float y1 = (lane + 1) * laneH - 3f;
                EmitQuad(mesh, ref vBase, x - 1.1f, y0, x + 1.1f, y1, LaneColors[lane]);
            }

            // 3. Crisp playhead needle
            float playheadX = (float)((_scrubTime - tMin) / span) * (w - 6f) + 3f;
            EmitQuad(mesh, ref vBase, playheadX - 1f, 0f, playheadX + 1f, h, new Color(0.98f, 0.42f, 0.36f));
        }

        private void RefreshDetailCard()
        {
            if (_detailHeader == null || _detailMeta == null || _detailBody == null) return;
            if (_selectedEventIndex < 0 || _selectedEventIndex >= _filtered.Count)
            {
                _detailHeader.text = "No event selected";
                _detailMeta.text = "Enter Play Mode to record AI decisions, or scrub the timeline to inspect past events.";
                _detailBody.text = string.Empty;
                return;
            }

            var rec = _filtered[_selectedEventIndex];
            int lane = ClassifyLane(rec.Payload.EventKind);
            _detailHeader.text = $"{rec.Payload.EventKind}  @ {rec.ElapsedSeconds:F3}s";
            _detailHeader.style.color = Color.Lerp(LaneColors[lane], Color.white, 0.35f);
            _detailMeta.text = $"Agent: {rec.AgentId.Value}  •  Tick #{rec.TickIndex}\nPath: {rec.Source.FullPath}";
            _detailBody.text = AliveTraceFormatterRegistry.FormatDetail(rec.Payload);
        }

        private void UpdateStatsLabel()
        {
            if (_statsLabel == null) return;
            if (_filtered.Count == 0)
            {
                _statsLabel.text = _captured.Count == 0
                    ? "0 events (enter Play Mode to record)"
                    : $"0 shown ({_captured.Count} captured — check lane filters)";
                return;
            }

            double tMin = _filtered[0].ElapsedSeconds;
            double tMax = _filtered[_filtered.Count - 1].ElapsedSeconds;
            _statsLabel.text = $"{_filtered.Count}/{_captured.Count} events  •  {tMin:F1}s..{tMax:F1}s  •  Scrub {(_scrubTime):F2}s";
        }

        private void ToggleRecording()
        {
            _isRecording = !_isRecording;
            UpdateToolbarLabels();
        }

        private void ToggleFollowLive()
        {
            _followLive = !_followLive;
            if (_followLive && _filtered.Count > 0)
            {
                SelectEventIndex(_filtered.Count - 1);
            }

            UpdateToolbarLabels();
        }

        private void UpdateToolbarLabels()
        {
            if (_recordButton != null)
            {
                _recordButton.text = _isRecording ? "● Recording" : "❚❚ Paused";
                _recordButton.EnableInClassList("alive-btn-danger", _isRecording);
            }

            if (_followButton != null)
            {
                _followButton.text = _followLive ? "Follow: ON" : "Follow: OFF";
                _followButton.EnableInClassList("alive-hud-btn--active", _followLive);
            }
        }

        private void ClearHistory()
        {
            _captured.Clear();
            _filtered.Clear();
            _selectedEventIndex = -1;
            _scrubTime = 0.0;
            AliveTimeTravelBridge.Clear();
            RebuildFilteredView(preserveSelection: false);
        }

        private void ExportJson()
        {
            if (_filtered.Count == 0)
            {
                EditorUtility.DisplayDialog("Alive Visual Logger", "No captured events to export.", "OK");
                return;
            }

            string path = EditorUtility.SaveFilePanel("Export Alive Trace Log", "", "alive_trace_log.json", "json");
            if (string.IsNullOrEmpty(path)) return;

            var sb = new StringBuilder(_filtered.Count * 160);
            sb.AppendLine("[");
            for (int i = 0; i < _filtered.Count; i++)
            {
                var r = _filtered[i];
                string summary = EscapeJson(AliveTraceFormatterRegistry.FormatPayload(r.Payload));
                sb.Append("  {");
                sb.Append($"\"tick\":{r.TickIndex},");
                sb.Append($"\"time\":{r.ElapsedSeconds.ToString("F4", System.Globalization.CultureInfo.InvariantCulture)},");
                sb.Append($"\"agent\":\"{EscapeJson(r.AgentId.Value)}\",");
                sb.Append($"\"source\":\"{EscapeJson(r.Source.FullPath)}\",");
                sb.Append($"\"kind\":\"{EscapeJson(r.Payload.EventKind)}\",");
                sb.Append($"\"detail\":\"{summary}\"");
                sb.Append(i < _filtered.Count - 1 ? "},\n" : "}\n");
            }

            sb.AppendLine("]");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            Debug.Log($"[Alive] Exported {_filtered.Count} trace records to {path}");
        }

        private static string EscapeJson(string s)
            => string.IsNullOrEmpty(s) ? string.Empty : s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", string.Empty);
    }
}
