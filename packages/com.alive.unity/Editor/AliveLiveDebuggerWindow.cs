#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Alive.Core;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Unity.Editor
{
    /// <summary>
    /// Open Editor contribution seam for formatting custom paradigm ITracePayload records
    /// in AliveLiveDebuggerWindow without coupling the debugger to any specific paradigm.
    /// </summary>
    public interface IAliveTraceFormatter
    {
        bool CanFormat(ITracePayload payload);
        string Format(ITracePayload payload);
        bool TryGetEventColor(string eventKind, out Color color) { color = default; return false; }
    }

    /// <summary>
    /// Optional rich multi-line formatter for Visual Logger inspector cards (e.g. Utility score breakdowns, GOAP plans).
    /// </summary>
    public interface IAliveRichTraceFormatter : IAliveTraceFormatter
    {
        string FormatDetail(ITracePayload payload);
    }

    /// <summary>
    /// Built-in formatter for core LifecycleTracePayload records (auto-discovered via TypeCache).
    /// </summary>
    internal sealed class LifecycleTraceFormatter : IAliveTraceFormatter
    {
        public bool CanFormat(ITracePayload payload) => payload is LifecycleTracePayload;

        public string Format(ITracePayload payload)
        {
            var lc = (LifecycleTracePayload)payload;
            return $"{lc.EventKind} | phase={lc.Phase} outcome={lc.Outcome}";
        }
    }

    public static class AliveTraceFormatterRegistry
    {
        private static readonly List<IAliveTraceFormatter> Formatters = new List<IAliveTraceFormatter>();
        private static bool _discovered;

        public static void Register(IAliveTraceFormatter formatter)
        {
            EnsureDiscovered();
            if (formatter != null && !Formatters.Contains(formatter))
            {
                Formatters.Insert(0, formatter);
            }
        }

        private static void EnsureDiscovered()
        {
            if (_discovered) return;
            _discovered = true;

            var types = TypeCache.GetTypesDerivedFrom<IAliveTraceFormatter>();
            for (int i = 0; i < types.Count; i++)
            {
                var t = types[i];
                if (t.IsAbstract || t.IsInterface || t.IsGenericType) continue;
                if (t.GetConstructor(Type.EmptyTypes) == null) continue;
                try
                {
                    if (Activator.CreateInstance(t) is IAliveTraceFormatter inst)
                    {
                        Formatters.Add(inst);
                    }
                }
                catch
                {
                    // Ignore misbehaving user formatter constructors
                }
            }
        }

        public static string FormatPayload(ITracePayload payload)
        {
            EnsureDiscovered();
            for (int i = 0; i < Formatters.Count; i++)
            {
                if (Formatters[i].CanFormat(payload))
                {
                    return Formatters[i].Format(payload);
                }
            }

            return FormatReflectionSummary(payload, multiLine: false);
        }

        public static string FormatDetail(ITracePayload payload)
        {
            EnsureDiscovered();
            for (int i = 0; i < Formatters.Count; i++)
            {
                if (Formatters[i].CanFormat(payload))
                {
                    if (Formatters[i] is IAliveRichTraceFormatter rich)
                    {
                        return rich.FormatDetail(payload);
                    }

                    return Formatters[i].Format(payload);
                }
            }

            return FormatReflectionSummary(payload, multiLine: true);
        }

        public static Color GetColorForEventKind(string kind)
        {
            EnsureDiscovered();
            if (!string.IsNullOrEmpty(kind))
            {
                for (int i = 0; i < Formatters.Count; i++)
                {
                    if (Formatters[i].TryGetEventColor(kind, out var customColor))
                    {
                        return customColor;
                    }
                }

                // Unified calm semantic domain colors matching Visual Logger Swimlanes
                if (kind.StartsWith("fsm.", StringComparison.OrdinalIgnoreCase) ||
                    kind.StartsWith("utility.", StringComparison.OrdinalIgnoreCase) ||
                    kind.StartsWith("goap.", StringComparison.OrdinalIgnoreCase) ||
                    kind.StartsWith("llm.", StringComparison.OrdinalIgnoreCase))
                {
                    return Color.Lerp(AliveStudioStyle.RoleParadigm, Color.white, 0.22f);
                }

                if (kind.StartsWith("nav.", StringComparison.OrdinalIgnoreCase) ||
                    kind.StartsWith("smart", StringComparison.OrdinalIgnoreCase) ||
                    kind.StartsWith("spatial.", StringComparison.OrdinalIgnoreCase))
                {
                    return Color.Lerp(AliveStudioStyle.RoleWorld, Color.white, 0.16f);
                }

                if (kind.StartsWith("perception.", StringComparison.OrdinalIgnoreCase) ||
                    kind.StartsWith("token", StringComparison.OrdinalIgnoreCase) ||
                    kind.StartsWith("coord", StringComparison.OrdinalIgnoreCase))
                {
                    return Color.Lerp(AliveStudioStyle.RoleSense, Color.white, 0.16f);
                }

                if (kind.StartsWith("intents.", StringComparison.OrdinalIgnoreCase))
                {
                    return new Color(0.80f, 0.56f, 0.76f);
                }

                // Deterministic pleasant pastel hue for any open custom game event domain
                int dot = kind.IndexOf('.');
                string prefix = dot > 0 ? kind.Substring(0, dot) : kind;
                uint hash = 2166136261u;
                for (int i = 0; i < prefix.Length; i++)
                {
                    hash ^= prefix[i];
                    hash *= 16777619u;
                }

                float hue = (hash % 360u) / 360f;
                return Color.HSVToRGB(hue, 0.42f, 0.90f);
            }

            return new Color(0.9f, 0.9f, 0.9f);
        }

        private static string FormatReflectionSummary(ITracePayload payload, bool multiLine)
        {
            var props = payload.GetType().GetProperties();
            var sb = new StringBuilder(payload.EventKind);
            for (int i = 0; i < props.Length; i++)
            {
                var p = props[i];
                if (p.Name == nameof(ITracePayload.EventKind) || p.GetIndexParameters().Length > 0) continue;
                try
                {
                    var val = p.GetValue(payload);
                    if (val != null)
                    {
                        sb.Append(multiLine ? "\n  " : " | ").Append(p.Name).Append('=').Append(val);
                    }
                }
                catch
                {
                    // Ignore non-readable diagnostic properties
                }
            }

            return sb.ToString();
        }
    }

    /// <summary>
    /// UI Toolkit Live Debugger window for inspecting active AliveAgentHosts,
    /// their hierarchical Knowledge Scopes, WakeHints, and structured Trace timelines in Play Mode.
    /// </summary>
    public sealed class AliveLiveDebuggerWindow : EditorWindow
    {
        private ListView? _agentListView;
        private Label? _headerLabel;
        private Label? _statusLabel;
        private Button? _pingBtn;
        private Button? _softStopBtn;
        private Button? _forceAbortBtn;
        private Button? _clearTraceBtn;
        private Button? _saveSnapBtn;
        private Button? _loadSnapBtn;
        private Button? _hideIntentsChip;
        private ScrollView? _knowledgeScroll;
        private ScrollView? _traceScroll;
        private TextField? _traceFilterField;
        private readonly List<AliveAgentHost> _hostsSnapshot = new List<AliveAgentHost>();
        private readonly List<TraceRecord> _traceScratch = new List<TraceRecord>(256);
        private AliveAgentHost? _selectedHost;
        private string _traceFilter = string.Empty;
        private bool _hideIntents = true;

        [MenuItem("Tools/Alive/Live Debugger", false, 2)]
        [MenuItem("Window/Alive/Live Debugger", false, 2)]
        public static void ShowWindow()
        {
            var win = GetWindow<AliveLiveDebuggerWindow>();
            win.titleContent = new GUIContent("Alive Live Debugger");
            win.minSize = new Vector2(820f, 480f);
            win.Show();
        }

        public void CreateGUI()
        {
            var root = rootVisualElement;
            AliveStudioStyle.ApplyTheme(root);
            root.style.flexDirection = FlexDirection.Column;
            root.style.paddingLeft = 8;
            root.style.paddingRight = 8;
            root.style.paddingTop = 8;
            root.style.paddingBottom = 8;

            var split = new TwoPaneSplitView(fixedPaneIndex: 0, fixedPaneStartDimension: 224f, TwoPaneSplitViewOrientation.Horizontal);
            split.style.flexGrow = 1;

            // Left sidebar: active agents
            var leftPane = new VisualElement();
            leftPane.AddToClassList("alive-section-card");
            leftPane.style.minWidth = 180;
            leftPane.style.marginRight = 6;
            leftPane.style.marginBottom = 0;

            var leftTitle = new Label("Active Agents");
            leftTitle.AddToClassList("alive-section-title");
            leftPane.Add(leftTitle);

            _agentListView = new ListView
            {
                itemsSource = _hostsSnapshot,
                fixedItemHeight = 26,
                makeItem = () =>
                {
                    var row = new VisualElement();
                    row.style.flexDirection = FlexDirection.Row;
                    row.style.alignItems = Align.Center;
                    row.style.justifyContent = Justify.SpaceBetween;
                    row.style.paddingLeft = 6;
                    row.style.paddingRight = 6;

                    var name = new Label { name = "name" };
                    name.style.fontSize = 11;
                    name.style.color = new Color(0.88f, 0.92f, 0.98f);
                    row.Add(name);

                    var phase = new Label { name = "phase" };
                    phase.AddToClassList("alive-badge-pill");
                    row.Add(phase);
                    return row;
                },
                bindItem = (ve, index) =>
                {
                    if (index >= 0 && index < _hostsSnapshot.Count && _hostsSnapshot[index] != null)
                    {
                        var h = _hostsSnapshot[index];
                        var p = h.Runtime != null ? h.Runtime.RootPhase : ActivityPhase.Idle;
                        ve.Q<Label>("name").text = h.DisplayAgentId;
                        var pLbl = ve.Q<Label>("phase");
                        pLbl.text = p.ToString();
                        Color c = p == ActivityPhase.Running ? AliveStudioStyle.LiveRunning : AliveStudioStyle.LiveStopping;
                        pLbl.style.color = c;
                        pLbl.style.backgroundColor = new Color(c.r * 0.16f, c.g * 0.16f, c.b * 0.16f, 0.9f);
                    }
                }
            };
            _agentListView.style.flexGrow = 1;
            _agentListView.selectionChanged += objs =>
            {
                foreach (var obj in objs)
                {
                    if (obj is AliveAgentHost host)
                    {
                        _selectedHost = host;
                        RefreshDetails();
                        break;
                    }
                }
            };
            leftPane.Add(_agentListView);
            split.Add(leftPane);

            // Right pane: header + semantic controls + clean Knowledge cards + filtered Trace
            var rightPane = new VisualElement();
            rightPane.style.flexGrow = 1;
            rightPane.style.marginLeft = 4;
            rightPane.style.flexDirection = FlexDirection.Column;

            var headerCard = new VisualElement();
            headerCard.AddToClassList("alive-section-card");

            _headerLabel = new Label("Enter Play Mode to inspect live agents");
            _headerLabel.style.fontSize = 13;
            _headerLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            _headerLabel.style.color = new Color(0.94f, 0.96f, 1f);
            headerCard.Add(_headerLabel);

            _statusLabel = new Label("Select an AliveAgentHost in Play Mode or launch a sample scene under Alive → Setup.");
            _statusLabel.style.marginTop = 2;
            _statusLabel.style.marginBottom = 8;
            _statusLabel.style.fontSize = 10.5f;
            _statusLabel.style.color = new Color(0.60f, 0.67f, 0.78f);
            headerCard.Add(_statusLabel);

            var buttonRow = new VisualElement();
            buttonRow.style.flexDirection = FlexDirection.Row;
            buttonRow.style.flexWrap = Wrap.Wrap;

            _pingBtn = MakeActionBtn("Ping Object", () =>
            {
                if (_selectedHost != null)
                {
                    Selection.activeGameObject = _selectedHost.gameObject;
                    EditorGUIUtility.PingObject(_selectedHost.gameObject);
                }
            });
            buttonRow.Add(_pingBtn);

            _softStopBtn = MakeActionBtn("Soft Stop", () => _selectedHost?.RequestSoftStop("debugger.soft_stop"), "alive-btn-warn");
            buttonRow.Add(_softStopBtn);

            _forceAbortBtn = MakeActionBtn("Force Abort", () => _selectedHost?.TriggerForceAbort("debugger.force_abort"), "alive-btn-danger");
            buttonRow.Add(_forceAbortBtn);

            _clearTraceBtn = MakeActionBtn("Clear Trace", () => { _selectedHost?.DebugTraceSink?.Clear(); RefreshDetails(); });
            buttonRow.Add(_clearTraceBtn);

            buttonRow.Add(MakeActionBtn("Visual Logger", AliveVisualLoggerWindow.ShowWindow));

            _saveSnapBtn = MakeActionBtn("Save Snapshot…", SaveSelectedSnapshot);
            buttonRow.Add(_saveSnapBtn);

            _loadSnapBtn = MakeActionBtn("Load Snapshot…", LoadSelectedSnapshot);
            buttonRow.Add(_loadSnapBtn);

            headerCard.Add(buttonRow);
            rightPane.Add(headerCard);

            // Knowledge Scope Section
            var knowledgeCard = new VisualElement();
            knowledgeCard.AddToClassList("alive-section-card");
            knowledgeCard.style.height = 176;

            var knowledgeTitle = new Label("Knowledge (Agent & Shared)");
            knowledgeTitle.AddToClassList("alive-section-title");
            knowledgeCard.Add(knowledgeTitle);

            _knowledgeScroll = new ScrollView();
            _knowledgeScroll.style.flexGrow = 1;
            knowledgeCard.Add(_knowledgeScroll);
            rightPane.Add(knowledgeCard);

            // Decision Trace Section
            var traceCard = new VisualElement();
            traceCard.AddToClassList("alive-section-card");
            traceCard.style.flexGrow = 1;
            traceCard.style.marginBottom = 0;

            var traceHeaderRow = new VisualElement();
            traceHeaderRow.style.flexDirection = FlexDirection.Row;
            traceHeaderRow.style.alignItems = Align.Center;
            traceHeaderRow.style.marginBottom = 6;

            var traceTitle = new Label("Decision Trace");
            traceTitle.AddToClassList("alive-section-title");
            traceTitle.style.marginBottom = 0;
            traceTitle.style.marginRight = 10;
            traceHeaderRow.Add(traceTitle);

            _hideIntentsChip = new Button(() =>
            {
                _hideIntents = !_hideIntents;
                _hideIntentsChip?.EnableInClassList("alive-chip--active", _hideIntents);
                RefreshDetails();
            }) { text = "Hide Intents", tooltip = "Mute per-tick intents.resolved entries to keep decisions clean" };
            _hideIntentsChip.AddToClassList("alive-chip");
            _hideIntentsChip.AddToClassList("alive-chip--active");
            _hideIntentsChip.style.marginRight = 8;
            traceHeaderRow.Add(_hideIntentsChip);

            _traceFilterField = new TextField("Filter");
            _traceFilterField.AddToClassList("alive-compact-field");
            _traceFilterField.style.flexGrow = 1;
            _traceFilterField.RegisterValueChangedCallback(evt =>
            {
                _traceFilter = evt.newValue ?? string.Empty;
                RefreshDetails();
            });
            traceHeaderRow.Add(_traceFilterField);
            traceCard.Add(traceHeaderRow);

            _traceScroll = new ScrollView();
            _traceScroll.style.flexGrow = 1;
            _traceScroll.style.backgroundColor = new Color(0.075f, 0.09f, 0.12f);
            _traceScroll.style.borderTopLeftRadius = 5;
            _traceScroll.style.borderTopRightRadius = 5;
            _traceScroll.style.borderBottomLeftRadius = 5;
            _traceScroll.style.borderBottomRightRadius = 5;
            _traceScroll.style.paddingLeft = 6;
            _traceScroll.style.paddingRight = 6;
            _traceScroll.style.paddingTop = 4;
            traceCard.Add(_traceScroll);
            rightPane.Add(traceCard);

            split.Add(rightPane);
            root.Add(split);

            root.schedule.Execute(RefreshAll).Every(150);
            RefreshAll();
        }

        private static Button MakeActionBtn(string text, Action onClick, string? extraClass = null)
        {
            var b = new Button(onClick) { text = text };
            b.style.marginRight = 5;
            b.style.marginBottom = 3;
            if (!string.IsNullOrEmpty(extraClass)) b.AddToClassList(extraClass);
            return b;
        }

        private void RefreshAll()
        {
            _hostsSnapshot.Clear();
            var active = AliveDebugHub.Hosts;
            for (int i = 0; i < active.Count; i++)
            {
                if (active[i] != null) _hostsSnapshot.Add(active[i]);
            }

            if (_selectedHost == null && _hostsSnapshot.Count > 0)
            {
                _selectedHost = _hostsSnapshot[0];
            }
            else if (_selectedHost != null && !_hostsSnapshot.Contains(_selectedHost))
            {
                _selectedHost = _hostsSnapshot.Count > 0 ? _hostsSnapshot[0] : null;
            }

            _agentListView?.RefreshItems();
            RefreshDetails();
        }

        private void SaveSelectedSnapshot()
        {
            if (_selectedHost == null || _selectedHost.Runtime == null) return;
            if (!AliveSnapshotCodecRegistry.TryGetDefault(out var codec))
            {
                EditorUtility.DisplayDialog("Alive Snapshot", "No IAliveSnapshotFileCodec registered (install com.alive.unity.authoring or register a custom codec).", "OK");
                return;
            }

            string path = EditorUtility.SaveFilePanel(
                "Save Alive Agent Snapshot",
                "",
                $"{_selectedHost.DisplayAgentId}_snapshot.{codec.FileExtension}",
                codec.FileExtension);
            if (string.IsNullOrEmpty(path)) return;

            var snap = _selectedHost.Runtime.CaptureSnapshot(includeTransientFacts: true);
            byte[] bytes = codec.Serialize(snap);
            File.WriteAllBytes(path, bytes);
            Debug.Log($"[Alive] Saved snapshot ({bytes.Length} bytes, {snap.PersistentFacts.Count} facts) → {path}");
        }

        private void LoadSelectedSnapshot()
        {
            if (_selectedHost == null || _selectedHost.Runtime == null) return;
            if (!AliveSnapshotCodecRegistry.TryGetDefault(out var codec))
            {
                EditorUtility.DisplayDialog("Alive Snapshot", "No IAliveSnapshotFileCodec registered.", "OK");
                return;
            }

            string path = EditorUtility.OpenFilePanel("Restore Alive Agent Snapshot", "", codec.FileExtension);
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;

            byte[] bytes = File.ReadAllBytes(path);
            var snap = codec.Deserialize(bytes);
            var report = _selectedHost.Runtime.RestoreSnapshot(snap, SnapshotMismatchBehavior.ResetBranch);
            RefreshDetails();
            Debug.Log($"[Alive] Restored snapshot from {path}: {report.RestoredFactCount} facts, {report.RestoredNodeCount} nodes ({report.Warnings.Count} warnings).");
        }

        private void RefreshDetails()
        {
            if (_headerLabel == null || _statusLabel == null || _knowledgeScroll == null || _traceScroll == null) return;

            bool hasLive = _selectedHost != null && _selectedHost.Runtime != null;
            _pingBtn?.SetEnabled(hasLive);
            _softStopBtn?.SetEnabled(hasLive);
            _forceAbortBtn?.SetEnabled(hasLive);
            _clearTraceBtn?.SetEnabled(hasLive);
            _saveSnapBtn?.SetEnabled(hasLive);
            _loadSnapBtn?.SetEnabled(hasLive);

            if (!hasLive)
            {
                _headerLabel.text = Application.isPlaying
                    ? "No active AliveAgentHost found"
                    : "Play Mode Inactive";
                _statusLabel.text = "Enter Play Mode to inspect active agents, knowledge facts, and decision traces.";
                _knowledgeScroll.Clear();
                _traceScroll.Clear();
                var emptyNote = new Label("Waiting for Play Mode…");
                emptyNote.style.color = new Color(0.50f, 0.56f, 0.66f);
                emptyNote.style.marginTop = 6;
                _knowledgeScroll.Add(emptyNote);
                return;
            }

            var rt = _selectedHost!.Runtime!;
            _headerLabel.text = $"● {rt.Id.Value}  ({(_selectedHost.IsManagedByScheduler ? "Scheduled / AI LOD" : "Manual Update")})";
            _headerLabel.style.color = rt.RootPhase == ActivityPhase.Running ? AliveStudioStyle.LiveRunning : AliveStudioStyle.LiveStopping;
            _statusLabel.text = $"Phase: {rt.RootPhase}  •  Last: {rt.LastRootOutcome}  •  Wake: {rt.NextWakeHint}  •  Inbox: {rt.AsyncInbox.PendingCount}";

            _knowledgeScroll.Clear();
            var slots = rt.Knowledge.EnumerateSlots(includeAncestors: true);
            foreach (var slot in slots)
            {
                if (slot.Key.Id.StartsWith("alive.", StringComparison.Ordinal)) continue;
                string friendly = AliveKeyDiscovery.ResolveFriendlyName(slot.Key.Id);
                int slash = friendly.LastIndexOf('/');
                string shortName = slash >= 0 && slash + 1 < friendly.Length ? friendly.Substring(slash + 1) : friendly;

                string valStr = FormatFactValue(slot);

                var row = new VisualElement();
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.Center;
                row.style.justifyContent = Justify.SpaceBetween;
                row.style.paddingTop = 2;
                row.style.paddingBottom = 2;
                row.style.paddingLeft = 4;
                row.style.paddingRight = 4;
                row.style.borderBottomWidth = 1;
                row.style.borderBottomColor = new Color(0.16f, 0.19f, 0.25f, 0.7f);

                var nameLbl = new Label(shortName);
                nameLbl.style.fontSize = 11;
                nameLbl.style.color = new Color(0.86f, 0.90f, 0.96f);
                nameLbl.style.unityFontStyleAndWeight = FontStyle.Bold;
                nameLbl.tooltip = $"{friendly}\nScope: {slot.OwnerScopeName}  v{slot.Version}";
                row.Add(nameLbl);

                var rightWrap = new VisualElement();
                rightWrap.style.flexDirection = FlexDirection.Row;
                rightWrap.style.alignItems = Align.Center;

                var valLbl = new Label(valStr);
                valLbl.style.fontSize = 11;
                valLbl.style.color = slot.HasValue ? AliveStudioStyle.RoleSense : new Color(0.48f, 0.54f, 0.64f);
                valLbl.style.marginRight = 8;
                rightWrap.Add(valLbl);

                var tagLbl = new Label(slot.Key.Persistence == FactPersistence.Persistent ? "PERSIST" : "TEMP");
                tagLbl.AddToClassList("alive-badge-pill");
                tagLbl.style.fontSize = 8.5f;
                tagLbl.style.color = new Color(0.55f, 0.62f, 0.72f);
                tagLbl.style.backgroundColor = new Color(0.11f, 0.14f, 0.19f);
                rightWrap.Add(tagLbl);

                row.Add(rightWrap);
                _knowledgeScroll.Add(row);
            }

            _traceScroll.Clear();
            var sink = _selectedHost.DebugTraceSink;
            if (sink == null)
            {
                _traceScroll.Add(new Label("Trace sink disabled on this host."));
                return;
            }

            _traceScratch.Clear();
            sink.CopyChronologicalTo(_traceScratch);

            int shown = 0;
            for (int i = _traceScratch.Count - 1; i >= 0 && shown < 200; i--)
            {
                var rec = _traceScratch[i];
                if (_hideIntents && rec.Payload.EventKind.StartsWith("intents.", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var formatted = AliveTraceFormatterRegistry.FormatPayload(rec.Payload);
                string leaf = rec.Source.FullPath;
                int slash = leaf.LastIndexOf('/');
                if (slash >= 0 && slash + 1 < leaf.Length) leaf = leaf.Substring(slash + 1);

                var line = $"{rec.ElapsedSeconds:F2}s  [{leaf}]  {formatted}";
                if (!string.IsNullOrEmpty(_traceFilter) &&
                    line.IndexOf(_traceFilter, StringComparison.OrdinalIgnoreCase) < 0 &&
                    rec.Payload.EventKind.IndexOf(_traceFilter, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                var row = new Label(line);
                row.style.fontSize = 10.5f;
                row.style.marginBottom = 2;
                row.style.color = AliveStudioStyle.HarmonizeAccent(AliveTraceFormatterRegistry.GetColorForEventKind(rec.Payload.EventKind));
                _traceScroll.Add(row);
                shown++;
            }
        }

        private static string FormatFactValue(IFactSlotView slot)
        {
            if (!slot.HasValue) return "<empty>";
            object? val = slot.GetBoxedValueOrNull();
            if (val is float f) return f.ToString("0.###");
            if (val is double d) return d.ToString("0.###");
            if (val is Vector3 v) return $"({v.x:0.#}, {v.y:0.#}, {v.z:0.#})";
            return val?.ToString() ?? "null";
        }
    }
}
