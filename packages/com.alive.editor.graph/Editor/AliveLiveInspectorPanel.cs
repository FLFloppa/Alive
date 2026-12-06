#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Alive.Core;
using Alive.Unity;
using Alive.Unity.Editor;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Editor.Graph
{
    /// <summary>
    /// Extensible Play Mode editor widget for any FactKey&lt;T&gt; value type.
    /// Built-in types (bool, float, int, string, Vector3, Color, Enum, UnityEngine.Object)
    /// and custom game structs are discovered equally via TypeCache.
    /// </summary>
    public interface IAliveLiveFactFieldContributor
    {
        int Priority => 0;
        bool CanHandle(Type valueType);
        VisualElement CreateField(IFactSlotView slot, out Action? updater);
    }

    /// <summary>
    /// Extensible Play Mode signal payload UI &amp; publisher for any SignalKey&lt;T&gt; type.
    /// Built-in signal types and custom game signals are discovered equally via TypeCache.
    /// </summary>
    public interface IAliveLiveSignalEditor
    {
        string KeyTypeId { get; }
        VisualElement CreatePayloadField();
        void Publish(ISignalBus bus, string stableKeyId, VisualElement payloadField);
    }

    internal static class AliveLiveInspectorRegistry
    {
        private static List<IAliveLiveFactFieldContributor>? _factContributors;
        private static Dictionary<string, IAliveLiveSignalEditor>? _signalEditors;

        public static IReadOnlyList<IAliveLiveFactFieldContributor> FactContributors
        {
            get
            {
                if (_factContributors != null) return _factContributors;
                _factContributors = new List<IAliveLiveFactFieldContributor>(12);
                foreach (var t in TypeCache.GetTypesDerivedFrom<IAliveLiveFactFieldContributor>())
                {
                    if (t.IsAbstract || t.IsInterface || t.IsGenericType || t.GetConstructor(Type.EmptyTypes) == null) continue;
                    try
                    {
                        if (Activator.CreateInstance(t) is IAliveLiveFactFieldContributor c)
                        {
                            _factContributors.Add(c);
                        }
                    }
                    catch { }
                }

                _factContributors.Sort((a, b) => b.Priority.CompareTo(a.Priority));
                return _factContributors;
            }
        }

        public static bool TryGetSignalEditor(string keyTypeId, out IAliveLiveSignalEditor editor)
        {
            if (_signalEditors == null)
            {
                _signalEditors = new Dictionary<string, IAliveLiveSignalEditor>(StringComparer.Ordinal);
                foreach (var t in TypeCache.GetTypesDerivedFrom<IAliveLiveSignalEditor>())
                {
                    if (t.IsAbstract || t.IsInterface || t.IsGenericType || t.GetConstructor(Type.EmptyTypes) == null) continue;
                    try
                    {
                        if (Activator.CreateInstance(t) is IAliveLiveSignalEditor e && !string.IsNullOrWhiteSpace(e.KeyTypeId))
                        {
                            _signalEditors[e.KeyTypeId] = e;
                        }
                    }
                    catch { }
                }
            }

            return _signalEditors.TryGetValue(keyTypeId, out editor!);
        }

        public static bool IsFocused(VisualElement el)
        {
            var focused = el.focusController?.focusedElement as VisualElement;
            while (focused != null)
            {
                if (ReferenceEquals(focused, el)) return true;
                focused = focused.parent;
            }

            return false;
        }
    }

    // ==================== BUILT-IN LIVE FACT EDITORS ====================

    internal sealed class BoolLiveFactFieldContributor : IAliveLiveFactFieldContributor
    {
        public bool CanHandle(Type valueType) => valueType == typeof(bool);

        public VisualElement CreateField(IFactSlotView slot, out Action? updater)
        {
            bool cur = slot.HasValue && slot.GetBoxedValueOrNull() is bool b && b;
            var toggle = new Toggle(cur ? "True" : "False") { value = cur };
            toggle.AddToClassList("alive-compact-field");
            toggle.RegisterValueChangedCallback(evt =>
            {
                toggle.label = evt.newValue ? "True" : "False";
                slot.TrySetBoxedValue(evt.newValue);
            });
            updater = () =>
            {
                if (AliveLiveInspectorRegistry.IsFocused(toggle)) return;
                bool next = slot.HasValue && slot.GetBoxedValueOrNull() is bool nb && nb;
                toggle.SetValueWithoutNotify(next);
                toggle.label = next ? "True" : "False";
            };
            return toggle;
        }
    }

    internal sealed class FloatLiveFactFieldContributor : IAliveLiveFactFieldContributor
    {
        public bool CanHandle(Type valueType) => valueType == typeof(float);

        public VisualElement CreateField(IFactSlotView slot, out Action? updater)
        {
            float cur = slot.HasValue && slot.GetBoxedValueOrNull() is float f ? f : 0f;
            bool isNormalized = cur >= -0.001f && cur <= 1.001f;
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;

            var slider = new Slider(0f, 1f) { value = Mathf.Clamp01(cur) };
            slider.style.flexGrow = 1;
            slider.style.marginRight = 6;
            slider.style.display = isNormalized ? DisplayStyle.Flex : DisplayStyle.None;

            var numField = new FloatField { value = (float)Math.Round(cur, 3) };
            numField.AddToClassList("alive-no-label");
            numField.style.width = isNormalized ? 64 : 112;

            slider.RegisterValueChangedCallback(evt =>
            {
                numField.SetValueWithoutNotify((float)Math.Round(evt.newValue, 3));
                slot.TrySetBoxedValue(evt.newValue);
            });
            numField.RegisterValueChangedCallback(evt =>
            {
                bool norm = evt.newValue >= -0.001f && evt.newValue <= 1.001f;
                slider.style.display = norm ? DisplayStyle.Flex : DisplayStyle.None;
                numField.style.width = norm ? 64 : 112;
                if (norm) slider.SetValueWithoutNotify(Mathf.Clamp01(evt.newValue));
                slot.TrySetBoxedValue(evt.newValue);
            });

            row.Add(slider);
            row.Add(numField);
            updater = () =>
            {
                if (AliveLiveInspectorRegistry.IsFocused(numField) || AliveLiveInspectorRegistry.IsFocused(slider)) return;
                float next = slot.HasValue && slot.GetBoxedValueOrNull() is float nf ? nf : 0f;
                bool norm = next >= -0.001f && next <= 1.001f;
                slider.style.display = norm ? DisplayStyle.Flex : DisplayStyle.None;
                numField.style.width = norm ? 64 : 112;
                numField.SetValueWithoutNotify((float)Math.Round(next, 3));
                if (norm) slider.SetValueWithoutNotify(Mathf.Clamp01(next));
            };
            return row;
        }
    }

    internal sealed class IntLiveFactFieldContributor : IAliveLiveFactFieldContributor
    {
        public bool CanHandle(Type valueType) => valueType == typeof(int);

        public VisualElement CreateField(IFactSlotView slot, out Action? updater)
        {
            int cur = slot.HasValue && slot.GetBoxedValueOrNull() is int iv ? iv : 0;
            var field = new IntegerField("Value") { value = cur };
            field.RegisterValueChangedCallback(evt => slot.TrySetBoxedValue(evt.newValue));
            updater = () =>
            {
                if (AliveLiveInspectorRegistry.IsFocused(field)) return;
                int next = slot.HasValue && slot.GetBoxedValueOrNull() is int ni ? ni : 0;
                field.SetValueWithoutNotify(next);
            };
            return field;
        }
    }

    internal sealed class StringLiveFactFieldContributor : IAliveLiveFactFieldContributor
    {
        public bool CanHandle(Type valueType) => valueType == typeof(string);

        public VisualElement CreateField(IFactSlotView slot, out Action? updater)
        {
            string cur = slot.HasValue ? slot.GetBoxedValueOrNull() as string ?? string.Empty : string.Empty;
            var field = new TextField("Value") { value = cur };
            field.RegisterValueChangedCallback(evt => slot.TrySetBoxedValue(evt.newValue ?? string.Empty));
            updater = () =>
            {
                if (AliveLiveInspectorRegistry.IsFocused(field)) return;
                string next = slot.HasValue ? slot.GetBoxedValueOrNull() as string ?? string.Empty : string.Empty;
                field.SetValueWithoutNotify(next);
            };
            return field;
        }
    }

    internal sealed class Vector3LiveFactFieldContributor : IAliveLiveFactFieldContributor
    {
        public bool CanHandle(Type valueType) => valueType == typeof(Vector3);

        public VisualElement CreateField(IFactSlotView slot, out Action? updater)
        {
            Vector3 cur = slot.HasValue && slot.GetBoxedValueOrNull() is Vector3 v ? v : Vector3.zero;
            var field = new Vector3Field { value = cur };
            field.RegisterValueChangedCallback(evt => slot.TrySetBoxedValue(evt.newValue));
            updater = () =>
            {
                if (AliveLiveInspectorRegistry.IsFocused(field)) return;
                Vector3 next = slot.HasValue && slot.GetBoxedValueOrNull() is Vector3 nv ? nv : Vector3.zero;
                field.SetValueWithoutNotify(next);
            };
            return field;
        }
    }

    internal sealed class ColorLiveFactFieldContributor : IAliveLiveFactFieldContributor
    {
        public bool CanHandle(Type valueType) => valueType == typeof(Color);

        public VisualElement CreateField(IFactSlotView slot, out Action? updater)
        {
            Color cur = slot.HasValue && slot.GetBoxedValueOrNull() is Color c ? c : Color.white;
            var field = new ColorField("Value") { value = cur };
            field.RegisterValueChangedCallback(evt => slot.TrySetBoxedValue(evt.newValue));
            updater = () =>
            {
                if (AliveLiveInspectorRegistry.IsFocused(field)) return;
                Color next = slot.HasValue && slot.GetBoxedValueOrNull() is Color nc ? nc : Color.white;
                field.SetValueWithoutNotify(next);
            };
            return field;
        }
    }

    internal sealed class EnumLiveFactFieldContributor : IAliveLiveFactFieldContributor
    {
        public int Priority => -10;
        public bool CanHandle(Type valueType) => valueType.IsEnum;

        public VisualElement CreateField(IFactSlotView slot, out Action? updater)
        {
            var defaultVal = (Enum)Activator.CreateInstance(slot.Key.ValueType)!;
            var cur = slot.HasValue && slot.GetBoxedValueOrNull() is Enum e ? e : defaultVal;
            var field = new EnumField("Value", cur);
            field.RegisterValueChangedCallback(evt =>
            {
                if (evt.newValue != null) slot.TrySetBoxedValue(evt.newValue);
            });
            updater = () =>
            {
                if (AliveLiveInspectorRegistry.IsFocused(field)) return;
                var next = slot.HasValue && slot.GetBoxedValueOrNull() is Enum ne ? ne : defaultVal;
                field.SetValueWithoutNotify(next);
            };
            return field;
        }
    }

    internal sealed class UnityObjectLiveFactFieldContributor : IAliveLiveFactFieldContributor
    {
        public int Priority => -10;
        public bool CanHandle(Type valueType) => typeof(UnityEngine.Object).IsAssignableFrom(valueType);

        public VisualElement CreateField(IFactSlotView slot, out Action? updater)
        {
            var field = new ObjectField("Value")
            {
                objectType = slot.Key.ValueType,
                allowSceneObjects = true,
                value = slot.HasValue ? slot.GetBoxedValueOrNull() as UnityEngine.Object : null
            };
            field.RegisterValueChangedCallback(evt => slot.TrySetBoxedValue(evt.newValue));
            updater = () =>
            {
                if (AliveLiveInspectorRegistry.IsFocused(field)) return;
                var next = slot.HasValue ? slot.GetBoxedValueOrNull() as UnityEngine.Object : null;
                field.SetValueWithoutNotify(next);
            };
            return field;
        }
    }

    // ==================== BUILT-IN LIVE SIGNAL EDITORS ====================

    internal sealed class IntLiveSignalEditor : IAliveLiveSignalEditor
    {
        public string KeyTypeId => IntSignalRef.TypeId;
        public VisualElement CreatePayloadField() => new IntegerField("Int Payload") { value = 1 };
        public void Publish(ISignalBus bus, string stableKeyId, VisualElement payloadField)
        {
            int val = payloadField is IntegerField f ? f.value : 1;
            bus.Publish(new SignalKey<int>(stableKeyId), val);
        }
    }

    internal sealed class Vector3LiveSignalEditor : IAliveLiveSignalEditor
    {
        public string KeyTypeId => Vector3SignalRef.TypeId;
        public VisualElement CreatePayloadField() => new Vector3Field("Vector3 Payload") { value = Vector3.zero };
        public void Publish(ISignalBus bus, string stableKeyId, VisualElement payloadField)
        {
            Vector3 val = payloadField is Vector3Field f ? f.value : Vector3.zero;
            bus.Publish(new SignalKey<Vector3>(stableKeyId), val);
        }
    }

    internal sealed class StringLiveSignalEditor : IAliveLiveSignalEditor
    {
        public string KeyTypeId => StringSignalRef.TypeId;
        public VisualElement CreatePayloadField() => new TextField("String Payload") { value = string.Empty };
        public void Publish(ISignalBus bus, string stableKeyId, VisualElement payloadField)
        {
            string val = payloadField is TextField f ? f.value ?? string.Empty : string.Empty;
            bus.Publish(new SignalKey<string>(stableKeyId), val);
        }
    }

    /// <summary>
    /// Live Play Mode side panel for inspecting and overriding an Agent's Knowledge Facts
    /// and firing typed Signals in real time without restarting Play Mode or typing raw strings.
    /// 100% open &amp; extensible via TypeCache contributors.
    /// </summary>
    internal sealed class AliveLiveInspectorPanel
    {
        private readonly VisualElement _root;
        private readonly Label _agentHeader;
        private readonly Label _agentMeta;
        private readonly VisualElement _controlsRow;
        private readonly VisualElement _factsList;
        private readonly VisualElement _signalSection;

        private AliveAgentHost? _boundHost;
        private string _lastSlotSignature = string.Empty;
        private readonly List<FactRowBinding> _rowBindings = new List<FactRowBinding>(16);

        // Open signal firing state
        private readonly List<DiscoveredAliveKey> _discoveredSignals = new List<DiscoveredAliveKey>();
        private DropdownField? _signalDropdown;
        private VisualElement? _signalPayloadHost;
        private IAliveLiveSignalEditor? _activeSignalEditor;
        private VisualElement? _activeSignalPayloadField;

        public VisualElement Root => _root;

        public AliveLiveInspectorPanel()
        {
            _root = new VisualElement();
            _root.style.flexDirection = FlexDirection.Column;

            _agentHeader = new Label("Not in Play Mode");
            _agentHeader.style.unityFontStyleAndWeight = FontStyle.Bold;
            _agentHeader.style.fontSize = 12;
            _agentHeader.style.marginBottom = 2;
            _root.Add(_agentHeader);

            _agentMeta = new Label("Enter Play Mode and select any GameObject with AliveAgentHost.");
            _agentMeta.style.whiteSpace = WhiteSpace.Normal;
            _agentMeta.style.fontSize = 10;
            _agentMeta.style.color = new Color(0.70f, 0.74f, 0.80f);
            _agentMeta.style.marginBottom = 6;
            _root.Add(_agentMeta);

            // Runtime quick buttons
            _controlsRow = new VisualElement();
            _controlsRow.style.flexDirection = FlexDirection.Row;
            _controlsRow.style.flexWrap = Wrap.Wrap;
            _controlsRow.style.marginBottom = 8;
            _controlsRow.style.display = DisplayStyle.None;

            _controlsRow.Add(MakeSmallBtn("Ping GO", () =>
            {
                if (_boundHost != null)
                {
                    Selection.activeGameObject = _boundHost.gameObject;
                    EditorGUIUtility.PingObject(_boundHost.gameObject);
                }
            }));
            var softStopBtn = MakeSmallBtn("Soft Stop", () => _boundHost?.RequestSoftStop("graph.live_soft_stop"));
            softStopBtn.AddToClassList("alive-btn-warn");
            _controlsRow.Add(softStopBtn);

            var abortBtn = MakeSmallBtn("Force Abort", () => _boundHost?.TriggerForceAbort("graph.live_force_abort"));
            abortBtn.AddToClassList("alive-btn-danger");
            _controlsRow.Add(abortBtn);

            _controlsRow.Add(MakeSmallBtn("Logger", AliveVisualLoggerWindow.ShowWindow));
            _root.Add(_controlsRow);

            // Facts section
            var factsHeader = new Label("Live Knowledge Facts (Edit In-Place)");
            factsHeader.style.unityFontStyleAndWeight = FontStyle.Bold;
            factsHeader.style.fontSize = 11;
            factsHeader.style.color = new Color(0.45f, 0.90f, 0.65f);
            factsHeader.style.marginBottom = 4;
            _root.Add(factsHeader);

            _factsList = new VisualElement();
            _factsList.style.marginBottom = 10;
            _root.Add(_factsList);

            // Signal trigger section
            _signalSection = new VisualElement();
            _signalSection.style.borderTopWidth = 1;
            _signalSection.style.borderTopColor = new Color(0.25f, 0.27f, 0.32f);
            _signalSection.style.paddingTop = 8;
            _signalSection.style.display = DisplayStyle.None;
            BuildSignalTriggerSection();
            _root.Add(_signalSection);
        }

        public void Tick(AliveAgentHost? host)
        {
            if (!Application.isPlaying || host == null || host.Runtime == null)
            {
                if (_boundHost != null || _rowBindings.Count > 0)
                {
                    _boundHost = null;
                    _lastSlotSignature = string.Empty;
                    _rowBindings.Clear();
                    _factsList.Clear();
                }

                _agentHeader.text = Application.isPlaying ? "No Active Agent Selected" : "Play Mode Inactive";
                _agentHeader.style.color = new Color(0.75f, 0.78f, 0.84f);
                _agentMeta.text = Application.isPlaying
                    ? "Click any AliveAgentHost GameObject in Hierarchy or Scene View (with Live Follow ON)."
                    : "Enter Play Mode to see live graph execution, Utility scores, FSM arrows, and override Facts & Signals.";
                _controlsRow.style.display = DisplayStyle.None;
                _signalSection.style.display = DisplayStyle.None;
                return;
            }

            bool hostChanged = !ReferenceEquals(_boundHost, host);
            _boundHost = host;
            var rt = host.Runtime;

            _agentHeader.text = $"● {host.DisplayAgentId}  [{rt.RootPhase}]";
            _agentHeader.style.color = rt.RootPhase == ActivityPhase.Running
                ? new Color(0.35f, 0.95f, 0.56f)
                : new Color(1.0f, 0.78f, 0.35f);
            _agentMeta.text = $"Wake: {rt.NextWakeHint}  •  Last: {rt.LastRootOutcome}  •  Inbox: {rt.AsyncInbox.PendingCount}";
            _controlsRow.style.display = DisplayStyle.Flex;
            _signalSection.style.display = DisplayStyle.Flex;

            if (hostChanged)
            {
                RefreshSignalChoices();
            }

            var slots = rt.Knowledge.EnumerateSlots(includeAncestors: true);
            string sig = ComputeSlotSignature(slots);
            if (hostChanged || !string.Equals(sig, _lastSlotSignature, StringComparison.Ordinal))
            {
                _lastSlotSignature = sig;
                RebuildFactRows(slots);
            }
            else
            {
                UpdateFactRowValues();
            }
        }

        private void RebuildFactRows(IReadOnlyCollection<IFactSlotView> slots)
        {
            _factsList.Clear();
            _rowBindings.Clear();

            if (slots.Count == 0)
            {
                var empty = new Label("No Knowledge Facts bound on this agent yet.");
                empty.style.fontSize = 10;
                empty.style.color = new Color(0.65f, 0.69f, 0.76f);
                _factsList.Add(empty);
                return;
            }

            var ordered = new List<IFactSlotView>(slots);
            ordered.Sort((a, b) => string.CompareOrdinal(
                AliveKeyDiscovery.ResolveFriendlyName(a.Key.Id),
                AliveKeyDiscovery.ResolveFriendlyName(b.Key.Id)));

            Foldout? internalFold = null;
            int internalCount = 0;

            for (int i = 0; i < ordered.Count; i++)
            {
                var slot = ordered[i];
                bool isInternal = slot.Key.Id.StartsWith("alive.", StringComparison.Ordinal);
                var row = BuildFactRow(slot, out var updater);
                if (isInternal)
                {
                    if (internalFold == null)
                    {
                        internalFold = new Foldout { text = "Internal / System Facts", value = false };
                        internalFold.style.marginTop = 4;
                    }

                    internalCount++;
                    internalFold.text = $"Internal / System Facts ({internalCount})";
                    internalFold.Add(row);
                }
                else
                {
                    _factsList.Add(row);
                }

                if (updater != null)
                {
                    _rowBindings.Add(new FactRowBinding(slot, updater));
                }
            }

            if (internalFold != null)
            {
                _factsList.Add(internalFold);
            }
        }

        private VisualElement BuildFactRow(IFactSlotView slot, out Action? updater)
        {
            updater = null;
            string friendly = AliveKeyDiscovery.ResolveFriendlyName(slot.Key.Id);
            int slash = friendly.LastIndexOf('/');
            string shortName = slash >= 0 && slash + 1 < friendly.Length ? friendly.Substring(slash + 1) : friendly;

            var card = new VisualElement();
            card.AddToClassList("alive-section-card");
            card.style.paddingTop = 5;
            card.style.paddingBottom = 5;
            card.style.marginBottom = 5;

            var top = new VisualElement();
            top.style.flexDirection = FlexDirection.Row;
            top.style.alignItems = Align.Center;
            top.style.justifyContent = Justify.SpaceBetween;
            top.style.marginBottom = 3;

            var nameLbl = new Label(shortName);
            nameLbl.tooltip = $"{friendly}\nId: {slot.Key.Id}\nType: {slot.Key.ValueType.Name}\nScope: {slot.OwnerScopeName}";
            nameLbl.style.unityFontStyleAndWeight = FontStyle.Bold;
            nameLbl.style.fontSize = 11;
            nameLbl.style.color = new Color(0.92f, 0.95f, 1f);
            top.Add(nameLbl);

            var scopeLbl = new Label(slot.OwnerScopeName);
            scopeLbl.style.fontSize = 9;
            scopeLbl.style.color = new Color(0.55f, 0.62f, 0.72f);
            top.Add(scopeLbl);
            card.Add(top);

            Type valType = slot.Key.ValueType;
            var contributors = AliveLiveInspectorRegistry.FactContributors;
            VisualElement? editorEl = null;
            for (int i = 0; i < contributors.Count; i++)
            {
                if (contributors[i].CanHandle(valType))
                {
                    editorEl = contributors[i].CreateField(slot, out updater);
                    break;
                }
            }

            if (editorEl != null)
            {
                card.Add(editorEl);
            }
            else
            {
                object? boxed = slot.HasValue ? slot.GetBoxedValueOrNull() : null;
                var ro = new Label(slot.HasValue ? (boxed?.ToString() ?? "null") : "<empty>");
                ro.style.fontSize = 10;
                ro.style.color = new Color(0.75f, 0.80f, 0.86f);
                card.Add(ro);
                updater = () => ro.text = slot.HasValue ? (slot.GetBoxedValueOrNull()?.ToString() ?? "null") : "<empty>";
            }

            return card;
        }

        private void UpdateFactRowValues()
        {
            for (int i = 0; i < _rowBindings.Count; i++)
            {
                _rowBindings[i].Updater();
            }
        }

        private void BuildSignalTriggerSection()
        {
            var title = new Label("Fire Signal Live");
            title.AddToClassList("alive-section-title");
            title.style.color = AliveStudioStyle.RoleParadigm;
            _signalSection.Add(title);

            _signalDropdown = new DropdownField("Signal", new List<string> { "<No Signals Found>" }, 0);
            _signalDropdown.AddToClassList("alive-compact-field");
            _signalDropdown.RegisterValueChangedCallback(_ => RebuildSignalPayloadField());
            _signalSection.Add(_signalDropdown);

            _signalPayloadHost = new VisualElement();
            _signalPayloadHost.style.marginTop = 3;
            _signalSection.Add(_signalPayloadHost);

            var fireBtn = new Button(FireSelectedSignal) { text = "⚡ Send Signal" };
            fireBtn.AddToClassList("alive-primary-btn");
            fireBtn.style.marginTop = 6;
            _signalSection.Add(fireBtn);

            RefreshSignalChoices();
        }

        private void RefreshSignalChoices()
        {
            if (_signalDropdown == null) return;
            _discoveredSignals.Clear();
            _discoveredSignals.AddRange(AliveKeyDiscovery.GetAllSignalKeys());

            var labels = new List<string>(_discoveredSignals.Count);
            for (int i = 0; i < _discoveredSignals.Count; i++)
            {
                var k = _discoveredSignals[i];
                labels.Add($"[{AliveKeyDiscovery.GetShortBadge(k.KeyTypeId)}] {k.DisplayName}");
            }

            if (labels.Count == 0)
            {
                labels.Add("<No Signals Found>");
            }

            _signalDropdown.choices = labels;
            _signalDropdown.index = 0;
            RebuildSignalPayloadField();
        }

        private void RebuildSignalPayloadField()
        {
            if (_signalDropdown == null || _signalPayloadHost == null) return;
            _signalPayloadHost.Clear();
            _activeSignalEditor = null;
            _activeSignalPayloadField = null;

            int idx = _signalDropdown.index;
            if (idx < 0 || idx >= _discoveredSignals.Count) return;

            var key = _discoveredSignals[idx];
            if (AliveLiveInspectorRegistry.TryGetSignalEditor(key.KeyTypeId, out var editor))
            {
                _activeSignalEditor = editor;
                _activeSignalPayloadField = editor.CreatePayloadField();
                _signalPayloadHost.Add(_activeSignalPayloadField);
            }
            else
            {
                var typeInfo = AliveKeyDiscovery.GetKeyTypeInfo(key.KeyTypeId);
                string payloadTypeName = typeInfo.RuntimeKeyType != null && typeInfo.RuntimeKeyType.IsGenericType
                    ? typeInfo.RuntimeKeyType.GetGenericArguments()[0].Name
                    : typeInfo.DisplayName;
                var hint = new Label($"Payload: {payloadTypeName} (fires default value — implement IAliveLiveSignalEditor for custom UI)");
                hint.style.whiteSpace = WhiteSpace.Normal;
                hint.style.fontSize = 9;
                hint.style.color = new Color(0.68f, 0.72f, 0.78f);
                _signalPayloadHost.Add(hint);
            }
        }

        private void FireSelectedSignal()
        {
            if (_boundHost == null || _boundHost.Runtime == null || _signalDropdown == null) return;
            int idx = _signalDropdown.index;
            if (idx < 0 || idx >= _discoveredSignals.Count) return;

            var key = _discoveredSignals[idx];
            var bus = _boundHost.Runtime.Signals;

            if (_activeSignalEditor != null && _activeSignalPayloadField != null)
            {
                _activeSignalEditor.Publish(bus, key.StableId, _activeSignalPayloadField);
                return;
            }

            // Open generic fallback for any custom user SignalKey<T> without a custom IAliveLiveSignalEditor
            var typeInfo = AliveKeyDiscovery.GetKeyTypeInfo(key.KeyTypeId);
            var rtKeyType = typeInfo.RuntimeKeyType;
            if (rtKeyType != null && rtKeyType.IsGenericType && rtKeyType.GetGenericTypeDefinition() == typeof(SignalKey<>))
            {
                try
                {
                    var payloadType = rtKeyType.GetGenericArguments()[0];
                    object? signalKeyObj = Activator.CreateInstance(rtKeyType, key.StableId);
                    object? defaultPayload = payloadType.IsValueType ? Activator.CreateInstance(payloadType) : null;
                    var publishMethod = typeof(ISignalBus).GetMethod(nameof(ISignalBus.Publish), BindingFlags.Public | BindingFlags.Instance);
                    if (publishMethod != null && signalKeyObj != null)
                    {
                        publishMethod.MakeGenericMethod(payloadType).Invoke(bus, new[] { signalKeyObj, defaultPayload });
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[Alive] Could not publish custom signal '{key.DisplayName}': {ex.Message}");
                }
            }
        }

        private static string ComputeSlotSignature(IReadOnlyCollection<IFactSlotView> slots)
        {
            var sb = new StringBuilder(slots.Count * 24);
            foreach (var s in slots)
            {
                sb.Append(s.Key.Id).Append('|').Append(s.OwnerScopeName).Append(';');
            }

            return sb.ToString();
        }

        private static Button MakeSmallBtn(string text, Action onClick)
        {
            var b = new Button(onClick) { text = text };
            b.style.height = 20;
            b.style.fontSize = 10;
            b.style.marginRight = 4;
            b.style.marginBottom = 3;
            return b;
        }

        private readonly struct FactRowBinding
        {
            public readonly IFactSlotView Slot;
            public readonly Action Updater;
            public FactRowBinding(IFactSlotView slot, Action updater) => (Slot, Updater) = (slot, updater);
        }
    }
}
