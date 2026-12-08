#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using Alive.Core;
using Alive.Editor.Graph;
using Alive.FSM;
using Alive.Simulation;
using Alive.Unity;
using Alive.Unity.Editor;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Unity.Authoring.Editor
{
    /// <summary>
    /// Puppeteer Studio: record live designer demonstrations (play as the NPC using action slots 1..6)
    /// and synthesize transparent, editable Utility AI response curves or HFSM threshold rules
    /// directly into an AliveBlueprintAsset opened in Graph Studio.
    /// </summary>
    public sealed class AlivePuppeteerStudioWindow : EditorWindow
    {
        private sealed class TrackedFeatureConfig
        {
            public string FactId = string.Empty;
            public string DisplayName = string.Empty;
            public AliveKeyEntry? LibraryEntry;
            public bool IsBool;
            public bool Enabled = true;
            public float MinValue = 0f;
            public float MaxValue = 1f;
        }

        private sealed class PuppetActionSlot
        {
            public string ActionId = "Patrol";
            public AliveBlueprintAsset? SubBlueprint;
        }

        private AliveAgentHost? _targetHost;
        private AliveKeyLibraryAsset? _keyLibrary;
        private readonly List<TrackedFeatureConfig> _features = new List<TrackedFeatureConfig>();
        private readonly List<PuppetActionSlot> _slots = new List<PuppetActionSlot>
        {
            new PuppetActionSlot { ActionId = "Patrol" },
            new PuppetActionSlot { ActionId = "Attack" },
            new PuppetActionSlot { ActionId = "Heal" }
        };

        private DemonstrationTrack? _track;
        private SynthesizedUtilityBlueprint? _lastUtilityPreview;
        private SynthesizedFsmBlueprint? _lastFsmPreview;
        private AlivePuppeteerRecorderComponent? _activeRecorder;
        private int _activeSlotIndex;

        private ObjectField? _hostField;
        private ObjectField? _keyLibField;
        private VisualElement? _featuresContainer;
        private VisualElement? _slotsContainer;
        private VisualElement? _liveButtonsContainer;
        private VisualElement? _previewContainer;
        private Label? _recStatsLabel;
        private Label? _statusLabel;

        [MenuItem("Tools/Alive/Puppeteer Studio", false, 6)]
        [MenuItem("Window/Alive/Puppeteer Studio", false, 6)]
        public static void ShowWindow()
        {
            var win = GetWindow<AlivePuppeteerStudioWindow>();
            win.titleContent = new GUIContent("Alive Puppeteer Studio");
            win.minSize = new Vector2(840f, 560f);
            win.Show();
        }

        public void CreateGUI()
        {
            var root = rootVisualElement;
            AliveStudioStyle.ApplyTheme(root);
            root.style.flexDirection = FlexDirection.Column;

            // Toolbar
            var toolbar = new Toolbar();
            toolbar.AddToClassList("alive-toolbar");

            var recBtn = new ToolbarButton(ToggleRecording) { text = "● Record / Stop", tooltip = "Start or stop recording demonstrations from the selected Play Mode AliveAgentHost" };
            recBtn.AddToClassList("alive-btn-warn");
            recBtn.style.unityFontStyleAndWeight = FontStyle.Bold;
            toolbar.Add(recBtn);

            var demoBtn = new ToolbarButton(LoadBuiltInDemoTrack)
            {
                text = "Load Demo Track",
                tooltip = "Load a realistic 3-action guard demonstration (Patrol / Attack / Heal + Noise) to preview synthesis immediately in Edit Mode"
            };
            demoBtn.style.marginLeft = 6;
            toolbar.Add(demoBtn);

            var utilBtn = new ToolbarButton(SynthesizeAndSaveUtility)
            {
                text = "★ Synthesize Utility Blueprint",
                tooltip = "Fit editable Utility AI response curves, discard noise facts, compute inertia, and open in Graph Studio"
            };
            utilBtn.style.marginLeft = 8;
            toolbar.Add(utilBtn);

            var fsmBtn = new ToolbarButton(SynthesizeAndSaveFsm)
            {
                text = "◈ Synthesize FSM Blueprint",
                tooltip = "Extract cleanest transition thresholds between observed states and open in Graph Studio"
            };
            fsmBtn.style.marginLeft = 4;
            toolbar.Add(fsmBtn);

            root.Add(toolbar);

            // Body Split
            var split = new TwoPaneSplitView(fixedPaneIndex: 0, fixedPaneStartDimension: 360f, TwoPaneSplitViewOrientation.Horizontal);
            split.style.flexGrow = 1;

            var left = new ScrollView();
            left.style.paddingLeft = 10;
            left.style.paddingRight = 10;
            left.style.paddingTop = 10;
            left.style.paddingBottom = 10;
            BuildSetupPane(left);
            split.Add(left);

            var right = new ScrollView();
            right.style.paddingLeft = 12;
            right.style.paddingRight = 12;
            right.style.paddingTop = 10;
            right.style.paddingBottom = 10;
            BuildLiveAndPreviewPane(right);
            split.Add(right);

            root.Add(split);

            _statusLabel = new Label("Load a Demo Track or enter Play Mode with an AliveAgentHost to record behavior by demonstration.");
            _statusLabel.AddToClassList("alive-statusbar");
            root.Add(_statusLabel);

            root.RegisterCallback<KeyDownEvent>(OnKeyDown);
            root.schedule.Execute(PollRecorder).Every(100);

            RebuildFeaturesUi();
            RebuildSlotsUi();
            RebuildLiveButtonsUi();
            RenderPreview();
        }

        private void BuildSetupPane(VisualElement parent)
        {
            var targetCard = new VisualElement();
            targetCard.AddToClassList("alive-section-card");
            targetCard.style.marginBottom = 8;

            var title = new Label("1. AGENT & TRACKED FACTS");
            title.style.fontSize = 10.5f;
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.color = new Color(0.68f, 0.82f, 0.98f);
            title.style.marginBottom = 6;
            targetCard.Add(title);

            _hostField = new ObjectField("Live Agent Host")
            {
                objectType = typeof(AliveAgentHost),
                allowSceneObjects = true,
                value = _targetHost
            };
            _hostField.RegisterValueChangedCallback(evt => _targetHost = evt.newValue as AliveAgentHost);
            targetCard.Add(_hostField);

            _keyLibField = new ObjectField("Key Library")
            {
                objectType = typeof(AliveKeyLibraryAsset),
                allowSceneObjects = false,
                value = _keyLibrary
            };
            _keyLibField.style.marginTop = 4;
            _keyLibField.RegisterValueChangedCallback(evt =>
            {
                _keyLibrary = evt.newValue as AliveKeyLibraryAsset;
                PopulateFeaturesFromKeyLibrary();
            });
            targetCard.Add(_keyLibField);

            _featuresContainer = new VisualElement();
            _featuresContainer.style.marginTop = 6;
            targetCard.Add(_featuresContainer);
            parent.Add(targetCard);

            // Action Slots
            var slotsCard = new VisualElement();
            slotsCard.AddToClassList("alive-section-card");

            var slotHeader = new VisualElement();
            slotHeader.style.flexDirection = FlexDirection.Row;
            slotHeader.style.justifyContent = Justify.SpaceBetween;
            slotHeader.style.alignItems = Align.Center;
            slotHeader.style.marginBottom = 6;

            var sTitle = new Label("2. PUPPET ACTION SLOTS (KEYS 1–6)");
            sTitle.style.fontSize = 10.5f;
            sTitle.style.unityFontStyleAndWeight = FontStyle.Bold;
            sTitle.style.color = new Color(0.56f, 0.88f, 0.72f);
            slotHeader.Add(sTitle);

            var addSlotBtn = new Button(() =>
            {
                if (_slots.Count >= 6) return;
                _slots.Add(new PuppetActionSlot { ActionId = $"Action_{_slots.Count + 1}" });
                RebuildSlotsUi();
                RebuildLiveButtonsUi();
            }) { text = "+ Slot" };
            addSlotBtn.AddToClassList("alive-mini-btn");
            slotHeader.Add(addSlotBtn);
            slotsCard.Add(slotHeader);

            _slotsContainer = new VisualElement();
            slotsCard.Add(_slotsContainer);
            parent.Add(slotsCard);
        }

        private void BuildLiveAndPreviewPane(VisualElement parent)
        {
            var liveCard = new VisualElement();
            liveCard.AddToClassList("alive-section-card");
            liveCard.style.marginBottom = 8;

            var lTitle = new Label("LIVE PUPPET DECK (CLICK OR PRESS 1–6 WHILE RECORDING)");
            lTitle.style.fontSize = 10.5f;
            lTitle.style.unityFontStyleAndWeight = FontStyle.Bold;
            lTitle.style.color = new Color(0.98f, 0.76f, 0.38f);
            lTitle.style.marginBottom = 6;
            liveCard.Add(lTitle);

            _liveButtonsContainer = new VisualElement();
            _liveButtonsContainer.style.flexDirection = FlexDirection.Row;
            _liveButtonsContainer.style.flexWrap = Wrap.Wrap;
            liveCard.Add(_liveButtonsContainer);

            _recStatsLabel = new Label("Idle • 0 samples recorded");
            _recStatsLabel.style.fontSize = 10.5f;
            _recStatsLabel.style.color = new Color(0.72f, 0.78f, 0.88f);
            _recStatsLabel.style.marginTop = 6;
            liveCard.Add(_recStatsLabel);
            parent.Add(liveCard);

            var prevHeader = new Label("SYNTHESIS PREVIEW (TRANSPARENT CURVES & THRESHOLDS)");
            prevHeader.style.fontSize = 10.5f;
            prevHeader.style.unityFontStyleAndWeight = FontStyle.Bold;
            prevHeader.style.color = new Color(0.56f, 0.82f, 0.98f);
            prevHeader.style.marginBottom = 4;
            parent.Add(prevHeader);

            _previewContainer = new VisualElement();
            parent.Add(_previewContainer);
        }

        private void PopulateFeaturesFromKeyLibrary()
        {
            _features.Clear();
            if (_keyLibrary != null)
            {
                var entries = _keyLibrary.Entries;
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    bool isFloat = string.Equals(e.KeyTypeId, FloatFactRef.TypeId, StringComparison.Ordinal);
                    bool isBool = string.Equals(e.KeyTypeId, BoolFactRef.TypeId, StringComparison.Ordinal);
                    if (!isFloat && !isBool) continue;

                    _features.Add(new TrackedFeatureConfig
                    {
                        FactId = e.StableId,
                        DisplayName = e.DisplayName,
                        LibraryEntry = e,
                        IsBool = isBool,
                        MinValue = 0f,
                        MaxValue = 1f
                    });
                }
            }

            RebuildFeaturesUi();
        }

        private void RebuildFeaturesUi()
        {
            if (_featuresContainer == null) return;
            _featuresContainer.Clear();

            if (_features.Count == 0)
            {
                var hint = new Label("Assign an AliveKeyLibraryAsset to pick tracked Float/Bool facts, or click 'Load Demo Track'.");
                hint.style.whiteSpace = WhiteSpace.Normal;
                hint.style.fontSize = 10f;
                hint.style.color = new Color(0.60f, 0.66f, 0.76f);
                _featuresContainer.Add(hint);
                return;
            }

            for (int i = 0; i < _features.Count; i++)
            {
                var f = _features[i];
                var row = new VisualElement();
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.Center;
                row.style.justifyContent = Justify.SpaceBetween;
                row.style.marginBottom = 3;

                var t = new Toggle($"{f.DisplayName} ({(f.IsBool ? "Bool" : "Float")})") { value = f.Enabled };
                t.RegisterValueChangedCallback(evt => f.Enabled = evt.newValue);
                row.Add(t);

                if (!f.IsBool)
                {
                    var rng = new VisualElement { style = { flexDirection = FlexDirection.Row } };
                    var minF = new FloatField { value = f.MinValue, style = { width = 46 } };
                    minF.RegisterValueChangedCallback(evt => f.MinValue = evt.newValue);
                    var maxF = new FloatField { value = f.MaxValue, style = { width = 46, marginLeft = 3 } };
                    maxF.RegisterValueChangedCallback(evt => f.MaxValue = evt.newValue);
                    rng.Add(minF);
                    rng.Add(maxF);
                    row.Add(rng);
                }

                _featuresContainer.Add(row);
            }
        }

        private void RebuildSlotsUi()
        {
            if (_slotsContainer == null) return;
            _slotsContainer.Clear();

            for (int i = 0; i < _slots.Count; i++)
            {
                int idx = i;
                var slot = _slots[i];
                var row = new VisualElement();
                row.style.marginBottom = 5;
                row.style.paddingLeft = 6;
                row.style.paddingRight = 6;
                row.style.paddingTop = 4;
                row.style.paddingBottom = 4;
                row.style.backgroundColor = new Color(0.11f, 0.13f, 0.17f, 0.9f);
                row.style.borderTopLeftRadius = 4;
                row.style.borderTopRightRadius = 4;
                row.style.borderBottomLeftRadius = 4;
                row.style.borderBottomRightRadius = 4;

                var top = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
                var keyLbl = new Label($"[{idx + 1}]");
                keyLbl.style.width = 24;
                keyLbl.style.unityFontStyleAndWeight = FontStyle.Bold;
                keyLbl.style.color = new Color(0.95f, 0.78f, 0.36f);
                top.Add(keyLbl);

                var nameF = new TextField { value = slot.ActionId, style = { flexGrow = 1 } };
                nameF.RegisterValueChangedCallback(evt =>
                {
                    slot.ActionId = evt.newValue;
                    RebuildLiveButtonsUi();
                });
                top.Add(nameF);

                if (_slots.Count > 2)
                {
                    var remBtn = new Button(() =>
                    {
                        _slots.RemoveAt(idx);
                        RebuildSlotsUi();
                        RebuildLiveButtonsUi();
                    }) { text = "×" };
                    remBtn.AddToClassList("alive-mini-btn");
                    remBtn.style.marginLeft = 4;
                    top.Add(remBtn);
                }

                row.Add(top);

                var subField = new ObjectField("Action Sub-Blueprint (optional)")
                {
                    objectType = typeof(AliveBlueprintAsset),
                    allowSceneObjects = false,
                    value = slot.SubBlueprint
                };
                subField.style.marginTop = 3;
                subField.RegisterValueChangedCallback(evt => slot.SubBlueprint = evt.newValue as AliveBlueprintAsset);
                row.Add(subField);

                _slotsContainer.Add(row);
            }
        }

        private void RebuildLiveButtonsUi()
        {
            if (_liveButtonsContainer == null) return;
            _liveButtonsContainer.Clear();

            for (int i = 0; i < _slots.Count; i++)
            {
                int idx = i;
                var slot = _slots[i];
                var btn = new Button(() => SelectPuppetSlot(idx))
                {
                    text = $"[{idx + 1}]  {slot.ActionId}"
                };
                btn.style.height = 30;
                btn.style.marginRight = 6;
                btn.style.marginBottom = 4;
                btn.style.paddingLeft = 10;
                btn.style.paddingRight = 10;
                btn.style.unityFontStyleAndWeight = FontStyle.Bold;
                if (idx == _activeSlotIndex)
                {
                    btn.style.backgroundColor = new Color(0.16f, 0.44f, 0.28f);
                    btn.style.color = Color.white;
                }

                _liveButtonsContainer.Add(btn);
            }
        }

        private void SelectPuppetSlot(int index)
        {
            if (index < 0 || index >= _slots.Count) return;
            _activeSlotIndex = index;
            _activeRecorder?.SetActiveAction(_slots[index].ActionId);
            RebuildLiveButtonsUi();
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            int digit = evt.keyCode switch
            {
                KeyCode.Alpha1 => 0,
                KeyCode.Alpha2 => 1,
                KeyCode.Alpha3 => 2,
                KeyCode.Alpha4 => 3,
                KeyCode.Alpha5 => 4,
                KeyCode.Alpha6 => 5,
                _ => -1
            };

            if (digit >= 0 && digit < _slots.Count && _activeRecorder != null && _activeRecorder.IsRecording)
            {
                SelectPuppetSlot(digit);
                evt.StopPropagation();
            }
        }

        private void ToggleRecording()
        {
            if (_activeRecorder != null && _activeRecorder.IsRecording)
            {
                _activeRecorder.StopRecording();
                FinalizeRecordedTrack();
                SetStatus($"Stopped recording — captured {_track?.Samples.Count ?? 0} samples. Ready to synthesize!", isError: false);
                return;
            }

            if (!Application.isPlaying)
            {
                SetStatus("Enter Play Mode with an AliveAgentHost to record live, or click 'Load Demo Track' to try synthesis right now.", isError: false);
                return;
            }

            if (_targetHost == null)
            {
                var hosts = AliveDebugHub.Hosts;
                if (hosts.Count > 0)
                {
                    _targetHost = hosts[0];
                    _hostField?.SetValueWithoutNotify(_targetHost);
                }
            }

            if (_targetHost == null || _targetHost.Runtime == null)
            {
                SetStatus("No active Play Mode AliveAgentHost found.", isError: true);
                return;
            }

            var activeFeatures = GetEnabledFeatures();
            if (activeFeatures.Count == 0)
            {
                // Auto-pull float/bool facts directly from the live agent's Knowledge Scope
                foreach (var slot in _targetHost.Runtime.Knowledge.EnumerateSlots(includeAncestors: true))
                {
                    if (slot.Key.ValueType == typeof(float) || slot.Key.ValueType == typeof(bool))
                    {
                        _features.Add(new TrackedFeatureConfig
                        {
                            FactId = slot.Key.Id,
                            DisplayName = slot.Key.Id,
                            IsBool = slot.Key.ValueType == typeof(bool)
                        });
                    }
                }

                RebuildFeaturesUi();
                activeFeatures = GetEnabledFeatures();
            }

            if (activeFeatures.Count == 0)
            {
                SetStatus("No Float or Bool facts found on agent or Key Library.", isError: true);
                return;
            }

            _activeRecorder = _targetHost.GetComponent<AlivePuppeteerRecorderComponent>();
            if (_activeRecorder == null)
            {
                _activeRecorder = _targetHost.gameObject.AddComponent<AlivePuppeteerRecorderComponent>();
            }

            _activeRecorder.TargetHost = _targetHost;
            var spec = new List<(string, bool)>(activeFeatures.Count);
            for (int i = 0; i < activeFeatures.Count; i++) spec.Add((activeFeatures[i].FactId, activeFeatures[i].IsBool));

            string startAct = _slots[Mathf.Clamp(_activeSlotIndex, 0, _slots.Count - 1)].ActionId;
            _activeRecorder.BeginRecording(spec, startAct);
            SetStatus($"● Recording '{_targetHost.DisplayAgentId}' — press 1–{_slots.Count} to puppet actions!", isError: false);
        }

        private void PollRecorder()
        {
            if (_recStatsLabel == null) return;
            if (_activeRecorder != null && _activeRecorder.IsRecording)
            {
                _recStatsLabel.text = $"● RECORDING  •  Active: [{_activeRecorder.ActiveActionId}]  •  {_activeRecorder.Samples.Count} samples";
                _recStatsLabel.style.color = new Color(1f, 0.48f, 0.42f);
            }
            else if (_track != null)
            {
                _recStatsLabel.text = $"Track ready  •  {_track.Samples.Count} samples  •  {_track.ActionIds.Count} actions  •  {_track.Features.Count} features";
                _recStatsLabel.style.color = AliveStudioStyle.LiveRunning;
            }
        }

        private void FinalizeRecordedTrack()
        {
            if (_activeRecorder == null) return;
            var enabled = GetEnabledFeatures();
            if (enabled.Count == 0) return;

            var descriptors = new List<FeatureDescriptor>(enabled.Count);
            for (int i = 0; i < enabled.Count; i++)
            {
                descriptors.Add(new FeatureDescriptor(enabled[i].FactId, enabled[i].DisplayName, enabled[i].MinValue, enabled[i].MaxValue, enabled[i].IsBool));
            }

            _track = new DemonstrationTrack(descriptors);
            var recorded = _activeRecorder.Samples;
            for (int i = 0; i < recorded.Count; i++)
            {
                _track.RecordSample(recorded[i].TimestampSeconds, recorded[i].Values, recorded[i].ActionId);
            }

            RunPreviews();
        }

        private void LoadBuiltInDemoTrack()
        {
            _features.Clear();
            _features.Add(new TrackedFeatureConfig { FactId = "demo.threat", DisplayName = "Threat Level", MinValue = 0f, MaxValue = 1f });
            _features.Add(new TrackedFeatureConfig { FactId = "demo.health", DisplayName = "Health", MinValue = 0f, MaxValue = 1f });
            _features.Add(new TrackedFeatureConfig { FactId = "demo.wind_noise", DisplayName = "Ambient Noise (Irrelevant)", MinValue = 0f, MaxValue = 1f });
            RebuildFeaturesUi();

            var descs = new[]
            {
                new FeatureDescriptor("demo.threat", "Threat Level", 0f, 1f),
                new FeatureDescriptor("demo.health", "Health", 0f, 1f),
                new FeatureDescriptor("demo.wind_noise", "Ambient Noise (Irrelevant)", 0f, 1f)
            };

            _track = new DemonstrationTrack(descs);
            var rng = new DeterministicRandom(42);
            double t = 0.0;
            for (int i = 0; i < 360; i++)
            {
                float threat = (MathF.Sin(i * 0.09f) + 1f) * 0.5f;
                float health = (MathF.Cos(i * 0.055f) + 1f) * 0.5f;
                float noise = rng.NextFloat();
                string action = health < 0.32f ? "Heal" : (threat > 0.55f ? "Attack" : "Patrol");
                _track.RecordSample(t, new[] { threat, health, noise }, action);
                t += 0.1;
            }

            RunPreviews();
            SetStatus("Loaded 360-sample Demo Track (Patrol / Attack / Heal + Noise) — preview curves & thresholds below!", isError: false);
        }

        private void RunPreviews()
        {
            if (_track == null || _track.Samples.Count == 0) return;
            _lastUtilityPreview = new UtilityCurveSynthesizer().Synthesize(_track);
            _lastFsmPreview = new FsmThresholdSynthesizer().Synthesize(_track);
            RenderPreview();
        }

        private void RenderPreview()
        {
            if (_previewContainer == null) return;
            _previewContainer.Clear();

            if (_track == null || _track.Samples.Count == 0)
            {
                var empty = new Label("No demonstration track loaded yet. Click 'Load Demo Track' or record live in Play Mode.");
                empty.style.whiteSpace = WhiteSpace.Normal;
                empty.style.color = new Color(0.66f, 0.72f, 0.80f);
                _previewContainer.Add(empty);
                return;
            }

            if (_lastUtilityPreview != null)
            {
                var u = _lastUtilityPreview;
                var card = new VisualElement();
                card.AddToClassList("alive-section-card");
                card.style.marginBottom = 8;
                card.style.borderLeftWidth = 3;
                card.style.borderLeftColor = new Color(0.32f, 0.88f, 0.52f);

                var hdr = new Label(string.Format(CultureInfo.InvariantCulture, "UTILITY AI SYNTHESIS  •  Replay Accuracy: {0:F1}%", u.ReplayAccuracy));
                hdr.style.unityFontStyleAndWeight = FontStyle.Bold;
                hdr.style.fontSize = 11.5f;
                hdr.style.color = AliveStudioStyle.LiveRunning;
                card.Add(hdr);

                if (u.DiscardedNoiseFeatures.Count > 0)
                {
                    var noiseLbl = new Label($"Auto-discarded noise features: {string.Join(", ", u.DiscardedNoiseFeatures)}");
                    noiseLbl.style.fontSize = 10f;
                    noiseLbl.style.color = new Color(0.95f, 0.76f, 0.36f);
                    noiseLbl.style.marginTop = 2;
                    card.Add(noiseLbl);
                }

                for (int i = 0; i < u.Options.Count; i++)
                {
                    var opt = u.Options[i];
                    var optLbl = new Label($"• {opt.ActionId} ({opt.SampleCount} samples, Inertia +{opt.InertiaBonus:0.00}, MinCommit {opt.MinCommitSeconds:0.00}s)");
                    optLbl.style.unityFontStyleAndWeight = FontStyle.Bold;
                    optLbl.style.fontSize = 10.5f;
                    optLbl.style.marginTop = 5;
                    optLbl.style.color = new Color(0.92f, 0.95f, 1f);
                    card.Add(optLbl);

                    for (int c = 0; c < opt.Considerations.Count; c++)
                    {
                        var cons = opt.Considerations[c];
                        var pts = new List<string>(cons.CurvePoints.Length);
                        for (int p = 0; p < cons.CurvePoints.Length; p++)
                        {
                            pts.Add($"{cons.CurvePoints[p].Y:0.00}");
                        }

                        var cLbl = new Label($"    ↳ {cons.Feature.DisplayName} (imp {cons.Importance:0.00}): [{string.Join(" → ", pts)}]");
                        cLbl.style.fontSize = 10f;
                        cLbl.style.color = new Color(0.72f, 0.80f, 0.90f);
                        card.Add(cLbl);
                    }
                }

                _previewContainer.Add(card);
            }

            if (_lastFsmPreview != null)
            {
                var f = _lastFsmPreview;
                var card = new VisualElement();
                card.AddToClassList("alive-section-card");
                card.style.borderLeftWidth = 3;
                card.style.borderLeftColor = new Color(0.42f, 0.72f, 0.98f);

                var hdr = new Label(string.Format(CultureInfo.InvariantCulture, "FSM THRESHOLD SYNTHESIS  •  Replay Accuracy: {0:F1}%  (Start: {1})", f.ReplayAccuracy, f.InitialStateId));
                hdr.style.unityFontStyleAndWeight = FontStyle.Bold;
                hdr.style.fontSize = 11.5f;
                hdr.style.color = new Color(0.56f, 0.84f, 1f);
                card.Add(hdr);

                for (int i = 0; i < f.Transitions.Count; i++)
                {
                    var tr = f.Transitions[i];
                    var tLbl = new Label($"• {tr.FromState}  →  {tr.ToState}   when   {tr.FormatRule()}   ({tr.Confidence:0.#}% fit, {tr.ObservedTransitions}×)");
                    tLbl.style.fontSize = 10.5f;
                    tLbl.style.color = new Color(0.84f, 0.90f, 0.96f);
                    tLbl.style.marginTop = 3;
                    card.Add(tLbl);
                }

                _previewContainer.Add(card);
            }
        }

        private void SynthesizeAndSaveUtility()
        {
            if (_track == null || _track.Samples.Count == 0)
            {
                SetStatus("Record a track or click 'Load Demo Track' first.", isError: true);
                return;
            }

            var synth = new UtilityCurveSynthesizer().Synthesize(_track);
            _lastUtilityPreview = synth;
            RenderPreview();

            string path = EditorUtility.SaveFilePanelInProject(
                "Save Synthesized Utility Blueprint",
                "PuppeteerUtilityAI",
                "asset",
                "Choose where to save the synthesized editable Utility AI Blueprint.");
            if (string.IsNullOrEmpty(path)) return;

            var utilRoot = new UtilitySelectorNodeModel { RawNodeId = "puppeteer_utility_root" };
            for (int i = 0; i < synth.Options.Count; i++)
            {
                var opt = synth.Options[i];
                var entry = new UtilityOptionEntryModel
                {
                    optionId = opt.ActionId,
                    weight = opt.Weight,
                    inertiaBonus = opt.InertiaBonus,
                    minCommitSeconds = opt.MinCommitSeconds,
                    considerations = new List<UtilityConsiderationModel>(opt.Considerations.Count),
                    activity = CreateActionActivityNode(opt.ActionId)
                };

                for (int c = 0; c < opt.Considerations.Count; c++)
                {
                    var cons = opt.Considerations[c];
                    if (cons.Feature.IsBool)
                    {
                        var bModel = new BoolFactConsiderationModel
                        {
                            trueScore = cons.BoolTrueScore,
                            falseScore = cons.BoolFalseScore
                        };
                        AssignFactRef(bModel.fact, cons.Feature);
                        entry.considerations.Add(bModel);
                    }
                    else
                    {
                        var keys = new Keyframe[cons.CurvePoints.Length];
                        for (int k = 0; k < cons.CurvePoints.Length; k++)
                        {
                            keys[k] = new Keyframe(cons.CurvePoints[k].X, cons.CurvePoints[k].Y);
                        }

                        var fModel = new FloatFactCurveConsiderationModel
                        {
                            minInput = cons.Feature.MinValue,
                            maxInput = cons.Feature.MaxValue,
                            responseCurve = new AnimationCurve(keys)
                        };
                        AssignFactRef(fModel.fact, cons.Feature);
                        entry.considerations.Add(fModel);
                    }
                }

                utilRoot.Options.Add(entry);
            }

            SaveAndOpenBlueprint(path, utilRoot, string.Format(CultureInfo.InvariantCulture, "Synthesized Utility Blueprint ({0:F1}% replay fit) → {1}", synth.ReplayAccuracy, path));
        }

        private void SynthesizeAndSaveFsm()
        {
            if (_track == null || _track.Samples.Count == 0)
            {
                SetStatus("Record a track or click 'Load Demo Track' first.", isError: true);
                return;
            }

            var synth = new FsmThresholdSynthesizer().Synthesize(_track);
            _lastFsmPreview = synth;
            RenderPreview();

            string path = EditorUtility.SaveFilePanelInProject(
                "Save Synthesized FSM Blueprint",
                "PuppeteerFsmAI",
                "asset",
                "Choose where to save the synthesized editable HFSM Blueprint.");
            if (string.IsNullOrEmpty(path)) return;

            var fsmRoot = new FsmNodeModel { RawNodeId = "puppeteer_fsm_root" };
            var guidByState = new Dictionary<string, string>(StringComparer.Ordinal);

            for (int i = 0; i < synth.States.Count; i++)
            {
                string stName = synth.States[i];
                var st = new FsmStateEntryModel
                {
                    displayName = stName,
                    activity = CreateActionActivityNode(stName)
                };
                st.EnsureGuid();
                guidByState[stName] = st.stateGuid;
                fsmRoot.States.Add(st);
            }

            if (guidByState.TryGetValue(synth.InitialStateId, out var initGuid))
            {
                fsmRoot.InitialStateGuid = initGuid;
            }

            for (int i = 0; i < synth.Transitions.Count; i++)
            {
                var tr = synth.Transitions[i];
                if (!guidByState.TryGetValue(tr.FromState, out var fromGuid) ||
                    !guidByState.TryGetValue(tr.ToState, out var toGuid))
                {
                    continue;
                }

                FsmTransitionTriggerModel triggerModel;
                if (tr.Feature.IsBool)
                {
                    var bt = new BoolFactTriggerModel { expectedValue = tr.RuleKind == ThresholdRuleKind.BoolTrue };
                    AssignFactRef(bt.fact, tr.Feature);
                    triggerModel = bt;
                }
                else
                {
                    var ft = new FloatFactTriggerModel
                    {
                        comparison = tr.RuleKind == ThresholdRuleKind.GreaterOrEqual
                            ? AliveComparisonOp.GreaterOrEqual
                            : AliveComparisonOp.LessOrEqual,
                        threshold = tr.Threshold
                    };
                    AssignFactRef(ft.fact, tr.Feature);
                    triggerModel = ft;
                }

                fsmRoot.Transitions.Add(new FsmTransitionEntryModel
                {
                    fromStateGuid = fromGuid,
                    toStateGuid = toGuid,
                    trigger = triggerModel,
                    interruptMode = FsmInterruptMode.SoftStop
                });
            }

            SaveAndOpenBlueprint(path, fsmRoot, string.Format(CultureInfo.InvariantCulture, "Synthesized FSM Blueprint ({0:F1}% replay fit) → {1}", synth.ReplayAccuracy, path));
        }

        private ActivityNodeModel CreateActionActivityNode(string actionId)
        {
            for (int i = 0; i < _slots.Count; i++)
            {
                if (string.Equals(_slots[i].ActionId, actionId, StringComparison.Ordinal) && _slots[i].SubBlueprint != null)
                {
                    var sub = new SubBlueprintNodeModel { RawNodeId = SanitizeId(actionId) };
                    sub.SubBlueprint = _slots[i].SubBlueprint;
                    return sub;
                }
            }

            return new DelayNodeModel { RawNodeId = SanitizeId(actionId) };
        }

        private void AssignFactRef(AliveKeyRefBase keyRef, FeatureDescriptor feat)
        {
            for (int i = 0; i < _features.Count; i++)
            {
                if (string.Equals(_features[i].FactId, feat.FactId, StringComparison.Ordinal) &&
                    _keyLibrary != null && _features[i].LibraryEntry != null)
                {
                    keyRef.SetLibraryEntry(_keyLibrary, _features[i].LibraryEntry);
                    return;
                }
            }

            keyRef.SetCodeKey(feat.FactId, feat.DisplayName);
        }

        private void SaveAndOpenBlueprint(string assetPath, ActivityNodeModel rootNode, string successMsg)
        {
            var bp = AssetDatabase.LoadAssetAtPath<AliveBlueprintAsset>(assetPath);
            bool isNew = bp == null;
            if (bp == null) bp = CreateInstance<AliveBlueprintAsset>();
            bp.RootNode = rootNode;
            bp.InvalidateCompiledCache();

            if (isNew) AssetDatabase.CreateAsset(bp, assetPath);
            else EditorUtility.SetDirty(bp);

            AssetDatabase.SaveAssets();
            Selection.activeObject = bp;
            AliveBlueprintGraphWindow.OpenAsset(bp);
            SetStatus(successMsg, isError: false);
        }

        private List<TrackedFeatureConfig> GetEnabledFeatures()
        {
            var list = new List<TrackedFeatureConfig>(_features.Count);
            for (int i = 0; i < _features.Count; i++)
            {
                if (_features[i].Enabled) list.Add(_features[i]);
            }

            return list;
        }

        private static string SanitizeId(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "action";
            return raw.Trim().ToLowerInvariant().Replace(' ', '_');
        }

        private void SetStatus(string text, bool isError)
        {
            if (_statusLabel == null) return;
            _statusLabel.text = text;
            _statusLabel.style.color = isError ? new Color(1f, 0.45f, 0.4f) : new Color(0.75f, 0.92f, 0.78f);
        }
    }
}
