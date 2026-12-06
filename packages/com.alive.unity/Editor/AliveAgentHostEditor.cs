#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Alive.Core;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Unity.Editor
{
    /// <summary>
    /// Extensible Auto-Fix contribution for missing Capabilities detected by AliveAgentHostEditor.
    /// Any official adapter or game project can implement this interface — discovered automatically via TypeCache.
    /// </summary>
    public interface IAliveCapabilityAutoFixer
    {
        Type CapabilityType { get; }
        string FriendlyTitle { get; }
        string GuidanceMessage { get; }
        string FixButtonLabel { get; }
        void ApplyFix(AliveAgentHost host);
    }

    public static class AliveAutoFixRegistry
    {
        private static Dictionary<string, IAliveCapabilityAutoFixer>? _byTypeName;

        public static bool TryFindFixerForDiagnostic(BindDiagnostic diagnostic, out IAliveCapabilityAutoFixer fixer)
        {
            EnsureDiscovered();
            if (diagnostic.RelatedType != null)
            {
                string key = diagnostic.RelatedType.FullName ?? diagnostic.RelatedType.Name;
                if (_byTypeName!.TryGetValue(key, out fixer!))
                {
                    return true;
                }
            }

            foreach (var kv in _byTypeName!)
            {
                if (diagnostic.Message.IndexOf(kv.Key, StringComparison.Ordinal) >= 0)
                {
                    fixer = kv.Value;
                    return true;
                }
            }

            fixer = null!;
            return false;
        }

        private static void EnsureDiscovered()
        {
            if (_byTypeName != null) return;
            _byTypeName = new Dictionary<string, IAliveCapabilityAutoFixer>(StringComparer.Ordinal);

            foreach (var t in TypeCache.GetTypesDerivedFrom<IAliveCapabilityAutoFixer>())
            {
                if (t.IsAbstract || t.IsInterface || t.IsGenericType || t.GetConstructor(Type.EmptyTypes) == null) continue;
                try
                {
                    if (Activator.CreateInstance(t) is IAliveCapabilityAutoFixer inst && inst.CapabilityType != null)
                    {
                        string key = inst.CapabilityType.FullName ?? inst.CapabilityType.Name;
                        _byTypeName[key] = inst;
                    }
                }
                catch { }
            }
        }
    }

    /// <summary>
    /// UI Toolkit Custom Inspector for AliveAgentHost with live Edit-Time Pre-Flight Validation,
    /// one-click "Fix Automatically" buttons for missing Capabilities, extensible
    /// polymorphic Initial/Scene Fact bindings, and live Play Mode status bar.
    /// </summary>
    [CustomEditor(typeof(AliveAgentHost))]
    public sealed class AliveAgentHostEditor : UnityEditor.Editor
    {
        private BindValidationReport? _lastReport;
        private string? _compileError;
        private bool _suppressCallbacks;

        private Button? _newBlueprintBtn;
        private Button? _openGraphBtn;
        private Button? _validateBtn;
        private VisualElement? _statusCard;
        private Foldout? _initialFactsFoldout;
        private VisualElement? _initialFactsList;
        private Foldout? _blueprintInputsFoldout;
        private VisualElement? _blueprintInputsList;

        public override VisualElement CreateInspectorGUI()
        {
            var host = (AliveAgentHost)target;

            var root = new VisualElement();
            AliveStudioStyle.ApplyTheme(root);
            root.AddToClassList("alive-inspector-root");

            // ===== 1. Blueprint & Scheduler Card =====
            var setupCard = new VisualElement();
            setupCard.AddToClassList("alive-section-card");

            var setupTitle = new Label("Alive Agent Host");
            setupTitle.AddToClassList("alive-section-title");
            setupTitle.style.fontSize = 12;
            setupCard.Add(setupTitle);

            var bpRow = new VisualElement();
            bpRow.style.flexDirection = FlexDirection.Row;
            bpRow.style.alignItems = Align.Center;
            bpRow.style.marginBottom = 3;

            var bpProp = serializedObject.FindProperty("blueprintAsset");
            var bpField = new PropertyField(bpProp, "Blueprint");
            bpField.style.flexGrow = 1;
            bpField.RegisterValueChangeCallback(_ =>
            {
                if (_suppressCallbacks || target == null) return;
                serializedObject.ApplyModifiedProperties();
                RefreshHeaderAndValidation(host);
                RebuildBlueprintInputsSection(host);
            });
            bpRow.Add(bpField);

            _newBlueprintBtn = new Button(() => CreateAndAssignBlueprint(host)) { text = "+ New", tooltip = "Create and assign a new Alive Blueprint asset" };
            _newBlueprintBtn.AddToClassList("alive-mini-btn");
            _newBlueprintBtn.style.marginLeft = 4;
            _newBlueprintBtn.style.marginRight = 0;
            bpRow.Add(_newBlueprintBtn);
            setupCard.Add(bpRow);

            var schedField = new PropertyField(serializedObject.FindProperty("scheduler"), "Scheduler");
            schedField.style.marginBottom = 6;
            setupCard.Add(schedField);

            // Quick Actions Row
            var actionsRow = new VisualElement();
            actionsRow.style.flexDirection = FlexDirection.Row;

            _openGraphBtn = new Button(() =>
            {
                if (host.BlueprintAsset == null) return;
                Selection.activeObject = host.BlueprintAsset;
                EditorApplication.ExecuteMenuItem("Window/Alive/Graph Studio");
            }) { text = "Open in Graph Studio" };
            _openGraphBtn.AddToClassList("alive-primary-btn");
            _openGraphBtn.style.flexGrow = 1;
            _openGraphBtn.style.marginRight = 4;
            _openGraphBtn.style.marginBottom = 0;
            actionsRow.Add(_openGraphBtn);

            if (!Application.isPlaying)
            {
                _validateBtn = new Button(() =>
                {
                    RunPreFlightValidation(host);
                    RefreshStatusCard(host);
                }) { text = "Validate" };
                _validateBtn.AddToClassList("alive-secondary-btn");
                _validateBtn.style.width = 76;
                _validateBtn.style.marginBottom = 0;
                actionsRow.Add(_validateBtn);
            }
            else
            {
                var dbgBtn = new Button(AliveLiveDebuggerWindow.ShowWindow) { text = "Debugger" };
                dbgBtn.AddToClassList("alive-secondary-btn");
                dbgBtn.style.width = 74;
                dbgBtn.style.marginRight = 4;
                dbgBtn.style.marginBottom = 0;
                actionsRow.Add(dbgBtn);

                var logBtn = new Button(AliveVisualLoggerWindow.ShowWindow) { text = "Logger" };
                logBtn.AddToClassList("alive-secondary-btn");
                logBtn.style.width = 64;
                logBtn.style.marginBottom = 0;
                actionsRow.Add(logBtn);
            }

            setupCard.Add(actionsRow);
            root.Add(setupCard);

            // ===== 2. Pre-Flight Validation / Live Play Mode Status Card =====
            _statusCard = new VisualElement();
            root.Add(_statusCard);

            // ===== 3. Initial & Scene Facts Card =====
            var factsCard = new VisualElement();
            factsCard.AddToClassList("alive-section-card");

            _initialFactsFoldout = new Foldout { text = "Initial & Scene Facts", value = true };
            _initialFactsList = new VisualElement();
            _initialFactsList.style.marginTop = 4;
            _initialFactsFoldout.Add(_initialFactsList);

            var addFactBtn = new Button(() => ShowAddBindingMenu(host)) { text = "+ Add Initial / Scene Fact ▾" };
            addFactBtn.AddToClassList("alive-secondary-btn");
            addFactBtn.style.marginTop = 4;
            addFactBtn.style.marginBottom = 0;
            _initialFactsFoldout.Add(addFactBtn);

            factsCard.Add(_initialFactsFoldout);
            root.Add(factsCard);

            // ===== 4. Smart Blueprint Inputs Discovery =====
            _blueprintInputsFoldout = new Foldout { text = "Blueprint Facts Available to Bind", value = false };
            _blueprintInputsList = new VisualElement();
            _blueprintInputsList.style.marginTop = 4;
            _blueprintInputsFoldout.Add(_blueprintInputsList);

            var inputsCard = new VisualElement { name = "alive-bp-inputs-card" };
            inputsCard.AddToClassList("alive-section-card");
            inputsCard.Add(_blueprintInputsFoldout);
            root.Add(inputsCard);

            // ===== 5. Advanced Runtime Settings =====
            var advCard = new VisualElement();
            advCard.AddToClassList("alive-section-card");
            advCard.style.marginBottom = 0;

            var advFoldout = new Foldout { text = "Advanced Runtime Settings", value = false };
            string[] advProps = { "agentId", "autoInitializeOnStart", "enableDebugTrace", "traceRingBufferCapacity", "deterministicSeed" };
            for (int i = 0; i < advProps.Length; i++)
            {
                var p = serializedObject.FindProperty(advProps[i]);
                if (p != null)
                {
                    var f = new PropertyField(p);
                    f.style.marginBottom = 2;
                    advFoldout.Add(f);
                }
            }

            advCard.Add(advFoldout);
            root.Add(advCard);

            // Bind static property fields
            _suppressCallbacks = true;
            root.Bind(serializedObject);
            _suppressCallbacks = false;

            // Populate dynamic cards
            RefreshHeaderAndValidation(host);
            RebuildInitialFactsSection(host);
            RebuildBlueprintInputsSection(host);

            if (Application.isPlaying)
            {
                root.schedule.Execute(() =>
                {
                    if (target != null) RefreshStatusCard((AliveAgentHost)target);
                }).Every(250);
            }

            Undo.UndoRedoCallback undoCb = () =>
            {
                if (target == null) return;
                serializedObject.Update();
                var h = (AliveAgentHost)target;
                RefreshHeaderAndValidation(h);
                RebuildInitialFactsSection(h);
                RebuildBlueprintInputsSection(h);
            };
            Undo.undoRedoPerformed += undoCb;
            root.RegisterCallback<DetachFromPanelEvent>(_ => Undo.undoRedoPerformed -= undoCb);

            return root;
        }

        private void RefreshHeaderAndValidation(AliveAgentHost host)
        {
            bool hasBp = host.BlueprintAsset != null;
            if (_newBlueprintBtn != null)
            {
                _newBlueprintBtn.style.display = hasBp ? DisplayStyle.None : DisplayStyle.Flex;
            }

            _openGraphBtn?.SetEnabled(hasBp);
            _validateBtn?.SetEnabled(hasBp);

            if (!Application.isPlaying && hasBp)
            {
                RunPreFlightValidation(host);
            }

            RefreshStatusCard(host);
        }

        private void RefreshStatusCard(AliveAgentHost host)
        {
            if (_statusCard == null) return;
            _statusCard.Clear();

            if (Application.isPlaying)
            {
                var rt = host.Runtime;
                if (rt == null) return;

                var card = new VisualElement();
                card.AddToClassList("alive-section-card");
                Color phaseColor = rt.RootPhase == ActivityPhase.Running
                    ? AliveStudioStyle.LiveRunning
                    : (rt.RootPhase == ActivityPhase.Stopping ? AliveStudioStyle.LiveStopping : new Color(0.64f, 0.70f, 0.80f));
                card.style.borderLeftWidth = 3;
                card.style.borderLeftColor = phaseColor;

                var line1 = new Label($"● Play Mode Active  ·  {rt.RootPhase}");
                line1.style.fontSize = 11;
                line1.style.unityFontStyleAndWeight = FontStyle.Bold;
                line1.style.color = phaseColor;
                card.Add(line1);

                var line2 = new Label($"Wake: {rt.NextWakeHint}   ·   Last Outcome: {rt.LastRootOutcome}");
                line2.style.fontSize = 10;
                line2.style.color = new Color(0.76f, 0.82f, 0.90f);
                line2.style.marginTop = 2;
                card.Add(line2);

                _statusCard.Add(card);
                return;
            }

            if (host.BlueprintAsset == null) return;

            if (!string.IsNullOrEmpty(_compileError))
            {
                var warn = new VisualElement();
                warn.AddToClassList("alive-section-card");
                warn.style.borderLeftWidth = 3;
                warn.style.borderLeftColor = AliveStudioStyle.LiveStopping;

                var lbl = new Label($"⚠ Blueprint issue: {_compileError}");
                lbl.style.whiteSpace = WhiteSpace.Normal;
                lbl.style.color = new Color(0.98f, 0.86f, 0.56f);
                warn.Add(lbl);
                _statusCard.Add(warn);
                return;
            }

            if (_lastReport == null) return;

            if (!_lastReport.HasErrors)
            {
                var ok = new VisualElement();
                ok.AddToClassList("alive-section-card");
                ok.style.backgroundColor = new Color(0.08f, 0.17f, 0.125f);
                ok.style.borderLeftWidth = 3;
                ok.style.borderLeftColor = AliveStudioStyle.LiveRunning;
                ok.style.borderTopColor = new Color(0.18f, 0.44f, 0.30f);
                ok.style.borderRightColor = new Color(0.18f, 0.44f, 0.30f);
                ok.style.borderBottomColor = new Color(0.18f, 0.44f, 0.30f);

                var lbl = new Label("✓ Ready to Play — all Capabilities valid");
                lbl.style.fontSize = 11;
                lbl.style.unityFontStyleAndWeight = FontStyle.Bold;
                lbl.style.color = AliveStudioStyle.LiveRunning;
                ok.Add(lbl);
                _statusCard.Add(ok);
                return;
            }

            for (int i = 0; i < _lastReport.Diagnostics.Count; i++)
            {
                var diag = _lastReport.Diagnostics[i];
                if (diag.Severity != DiagnosticSeverity.Error) continue;

                var errCard = new VisualElement();
                errCard.AddToClassList("alive-section-card");
                errCard.style.borderLeftWidth = 3;
                errCard.style.borderLeftColor = AliveStudioStyle.LiveFailed;

                if (AliveAutoFixRegistry.TryFindFixerForDiagnostic(diag, out var fixer))
                {
                    var tLbl = new Label($"⚠ {fixer.FriendlyTitle}");
                    tLbl.style.unityFontStyleAndWeight = FontStyle.Bold;
                    tLbl.style.color = new Color(0.98f, 0.72f, 0.68f);
                    errCard.Add(tLbl);

                    var msgLbl = new Label(fixer.GuidanceMessage);
                    msgLbl.style.fontSize = 10;
                    msgLbl.style.whiteSpace = WhiteSpace.Normal;
                    msgLbl.style.color = new Color(0.76f, 0.80f, 0.88f);
                    msgLbl.style.marginTop = 2;
                    msgLbl.style.marginBottom = 5;
                    errCard.Add(msgLbl);

                    var capturedFixer = fixer;
                    var fixBtn = new Button(() =>
                    {
                        capturedFixer.ApplyFix(host);
                        RunPreFlightValidation(host);
                        RefreshStatusCard(host);
                    }) { text = capturedFixer.FixButtonLabel };
                    fixBtn.AddToClassList("alive-btn-warn");
                    fixBtn.style.height = 24;
                    errCard.Add(fixBtn);
                }
                else
                {
                    var lbl = new Label($"✕ [{diag.Path}] {diag.Message}");
                    lbl.style.whiteSpace = WhiteSpace.Normal;
                    lbl.style.color = new Color(0.98f, 0.68f, 0.68f);
                    errCard.Add(lbl);
                }

                _statusCard.Add(errCard);
            }
        }

        private void RebuildInitialFactsSection(AliveAgentHost host)
        {
            if (_initialFactsList == null || _initialFactsFoldout == null) return;
            _initialFactsList.Clear();
            serializedObject.Update();

            var listProp = serializedObject.FindProperty("initialFacts");
            if (listProp == null) return;

            _initialFactsFoldout.text = $"Initial & Scene Facts ({listProp.arraySize})";

            for (int i = 0; i < listProp.arraySize; i++)
            {
                int capturedIdx = i;
                var elem = listProp.GetArrayElementAtIndex(i);
                var current = elem.managedReferenceValue as AliveFactBinding;

                var itemCard = new VisualElement();
                itemCard.style.backgroundColor = new Color(0.105f, 0.125f, 0.165f);
                itemCard.style.borderTopWidth = 1;
                itemCard.style.borderBottomWidth = 1;
                itemCard.style.borderLeftWidth = 1;
                itemCard.style.borderRightWidth = 1;
                itemCard.style.borderTopColor = new Color(0.17f, 0.20f, 0.27f);
                itemCard.style.borderBottomColor = new Color(0.17f, 0.20f, 0.27f);
                itemCard.style.borderLeftColor = new Color(0.17f, 0.20f, 0.27f);
                itemCard.style.borderRightColor = new Color(0.17f, 0.20f, 0.27f);
                itemCard.style.borderTopLeftRadius = 5;
                itemCard.style.borderTopRightRadius = 5;
                itemCard.style.borderBottomLeftRadius = 5;
                itemCard.style.borderBottomRightRadius = 5;
                itemCard.style.paddingLeft = 6;
                itemCard.style.paddingRight = 6;
                itemCard.style.paddingTop = 5;
                itemCard.style.paddingBottom = 5;
                itemCard.style.marginBottom = 4;

                var hdr = new VisualElement();
                hdr.style.flexDirection = FlexDirection.Row;
                hdr.style.alignItems = Align.Center;
                hdr.style.marginBottom = current != null ? 4 : 0;

                if (current == null)
                {
                    var pickBtn = new Button(() =>
                    {
                        serializedObject.Update();
                        var p = serializedObject.FindProperty("initialFacts").GetArrayElementAtIndex(capturedIdx);
                        AliveFactBindingDrawer.ShowBindingTypeMenu(p, null, () =>
                        {
                            RebuildInitialFactsSection(host);
                            RebuildBlueprintInputsSection(host);
                        });
                    }) { text = "Choose Fact Binding Type ▾" };
                    pickBtn.style.flexGrow = 1;
                    hdr.Add(pickBtn);
                }
                else
                {
                    var info = AliveFactBindingDiscovery.GetInfo(current.GetType());
                    string title = info != null ? info.DisplayName : ObjectNames.NicifyVariableName(current.GetType().Name);
                    if (info != null && !string.IsNullOrWhiteSpace(info.KeyTypeId))
                    {
                        var keyInfo = AliveKeyDiscovery.GetKeyTypeInfo(info.KeyTypeId);
                        var calm = AliveStudioStyle.HarmonizeAccent(keyInfo.Color);
                        itemCard.style.borderLeftWidth = 2;
                        itemCard.style.borderLeftColor = calm;

                        var badge = new Label(keyInfo.Badge);
                        badge.AddToClassList("alive-badge-pill");
                        badge.style.backgroundColor = new Color(calm.r, calm.g, calm.b, 0.16f);
                        badge.style.color = calm;
                        badge.style.marginRight = 5;
                        hdr.Add(badge);
                    }

                    var typeBtn = new Button(() =>
                    {
                        serializedObject.Update();
                        var p = serializedObject.FindProperty("initialFacts").GetArrayElementAtIndex(capturedIdx);
                        var cur = p.managedReferenceValue as AliveFactBinding;
                        AliveFactBindingDrawer.ShowBindingTypeMenu(p, cur != null ? AliveFactBindingDrawer.ExtractKeyRef(cur) : null, () =>
                        {
                            RebuildInitialFactsSection(host);
                            RebuildBlueprintInputsSection(host);
                        });
                    }) { text = $"{title} ▾" };
                    typeBtn.AddToClassList("alive-mini-btn");
                    typeBtn.style.flexGrow = 1;
                    typeBtn.style.unityTextAlign = TextAnchor.MiddleLeft;
                    hdr.Add(typeBtn);
                }

                var delBtn = new Button(() =>
                {
                    serializedObject.Update();
                    var arr = serializedObject.FindProperty("initialFacts");
                    if (arr != null && capturedIdx < arr.arraySize)
                    {
                        arr.DeleteArrayElementAtIndex(capturedIdx);
                        serializedObject.ApplyModifiedProperties();
                        EditorUtility.SetDirty(host);
                        RebuildInitialFactsSection(host);
                        RebuildBlueprintInputsSection(host);
                    }
                }) { text = "×", tooltip = "Remove initial fact binding" };
                delBtn.AddToClassList("alive-mini-btn");
                delBtn.style.width = 20;
                delBtn.style.paddingLeft = 0;
                delBtn.style.paddingRight = 0;
                delBtn.style.marginRight = 0;
                hdr.Add(delBtn);

                itemCard.Add(hdr);

                if (current != null)
                {
                    var iter = elem.Copy();
                    var end = elem.GetEndProperty();
                    bool enter = true;
                    while (iter.NextVisible(enter) && !SerializedProperty.EqualContents(iter, end))
                    {
                        enter = false;
                        var pf = new PropertyField(iter.Copy());
                        pf.style.marginBottom = 2;
                        pf.BindProperty(iter.Copy());
                        itemCard.Add(pf);
                    }
                }

                _initialFactsList.Add(itemCard);
            }
        }

        private void RebuildBlueprintInputsSection(AliveAgentHost host)
        {
            if (_blueprintInputsList == null || _blueprintInputsFoldout == null) return;
            _blueprintInputsList.Clear();

            var card = _blueprintInputsFoldout.parent;
            if (host.BlueprintAsset == null || host.BlueprintAsset.RootNode == null)
            {
                if (card != null) card.style.display = DisplayStyle.None;
                return;
            }

            var unbound = CollectUnboundBlueprintFacts(host);
            if (unbound.Count == 0)
            {
                if (card != null) card.style.display = DisplayStyle.None;
                return;
            }

            if (card != null) card.style.display = DisplayStyle.Flex;
            _blueprintInputsFoldout.text = $"Blueprint Facts Available to Bind ({unbound.Count})";

            for (int i = 0; i < unbound.Count; i++)
            {
                var keyRef = unbound[i];
                var bindings = AliveFactBindingDiscovery.GetBindingsForKeyType(keyRef.ExpectedKeyTypeId);
                if (bindings.Count == 0) continue;

                var row = new VisualElement();
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.Center;
                row.style.marginBottom = 3;

                var keyInfo = AliveKeyDiscovery.GetKeyTypeInfo(keyRef.ExpectedKeyTypeId);
                var calm = AliveStudioStyle.HarmonizeAccent(keyInfo.Color);
                var badge = new Label(keyInfo.Badge);
                badge.AddToClassList("alive-badge-pill");
                badge.style.width = 46;
                badge.style.unityTextAlign = TextAnchor.MiddleCenter;
                badge.style.backgroundColor = new Color(calm.r, calm.g, calm.b, 0.16f);
                badge.style.color = calm;
                badge.style.marginRight = 5;
                row.Add(badge);

                var lbl = new Label(keyRef.ShortLabel);
                lbl.style.flexGrow = 1;
                lbl.style.flexShrink = 1;
                lbl.style.fontSize = 10.5f;
                lbl.style.color = new Color(0.84f, 0.88f, 0.95f);
                row.Add(lbl);

                int directButtons = Mathf.Min(bindings.Count, 2);
                for (int b = 0; b < directButtons; b++)
                {
                    var capturedRef = keyRef;
                    var capturedBinding = bindings[b];
                    var btn = new Button(() => AddBoundInitialFact(host, capturedRef, capturedBinding))
                    {
                        text = capturedBinding.QuickBindLabel
                    };
                    btn.AddToClassList("alive-mini-btn");
                    row.Add(btn);
                }

                if (bindings.Count > 2)
                {
                    var capturedRef = keyRef;
                    var capturedBindings = bindings;
                    var moreBtn = new Button(() =>
                    {
                        var menu = new GenericMenu();
                        for (int b = 2; b < capturedBindings.Count; b++)
                        {
                            var cb = capturedBindings[b];
                            menu.AddItem(new GUIContent(cb.DisplayName), false, () =>
                                AddBoundInitialFact(host, capturedRef, cb));
                        }

                        menu.ShowAsContext();
                    }) { text = "▾" };
                    moreBtn.AddToClassList("alive-mini-btn");
                    moreBtn.style.marginRight = 0;
                    row.Add(moreBtn);
                }

                _blueprintInputsList.Add(row);
            }
        }

        private void ShowAddBindingMenu(AliveAgentHost host)
        {
            var menu = new GenericMenu();
            var all = AliveFactBindingDiscovery.GetAllBindings();

            for (int i = 0; i < all.Count; i++)
            {
                var captured = all[i];
                var keyInfo = !string.IsNullOrWhiteSpace(captured.KeyTypeId)
                    ? AliveKeyDiscovery.GetKeyTypeInfo(captured.KeyTypeId)
                    : null;
                string label = keyInfo != null
                    ? $"{keyInfo.Category}/{captured.DisplayName}"
                    : captured.DisplayName;

                menu.AddItem(new GUIContent(label), false, () =>
                {
                    serializedObject.Update();
                    var arr = serializedObject.FindProperty("initialFacts");
                    if (arr == null) return;
                    var inst = captured.CreateInstance();
                    if (inst == null) return;
                    int idx = arr.arraySize;
                    arr.InsertArrayElementAtIndex(idx);
                    arr.GetArrayElementAtIndex(idx).managedReferenceValue = inst;
                    serializedObject.ApplyModifiedProperties();
                    EditorUtility.SetDirty(host);
                    RebuildInitialFactsSection(host);
                    RebuildBlueprintInputsSection(host);
                });
            }

            menu.ShowAsContext();
        }

        private void CreateAndAssignBlueprint(AliveAgentHost host)
        {
            string defaultName = string.IsNullOrWhiteSpace(host.gameObject.name) ? "NewAliveBlueprint" : $"{host.gameObject.name}Blueprint";
            string path = EditorUtility.SaveFilePanelInProject(
                "Create Alive Blueprint Asset",
                defaultName,
                "asset",
                "Choose a location for the new Blueprint.");
            if (string.IsNullOrEmpty(path)) return;

            var created = ScriptableObject.CreateInstance<AliveBlueprintAsset>();
            AssetDatabase.CreateAsset(created, path);
            AssetDatabase.SaveAssets();

            Undo.RecordObject(host, "Assign New Alive Blueprint");
            host.BlueprintAsset = created;
            EditorUtility.SetDirty(host);
            serializedObject.Update();

            RefreshHeaderAndValidation(host);
            Selection.activeObject = created;
            EditorApplication.ExecuteMenuItem("Window/Alive/Graph Studio");
        }

        private void AddBoundInitialFact(AliveAgentHost host, AliveKeyRefBase sourceRef, AliveFactBindingInfo bindingInfo)
        {
            var binding = bindingInfo.CreateInstance();
            if (binding == null) return;

            binding.TryAssignKey(sourceRef);
            Undo.RecordObject(host, "Bind Blueprint Input Fact");
            host.InitialFacts.Add(binding);
            EditorUtility.SetDirty(host);
            serializedObject.Update();

            if (_initialFactsFoldout != null) _initialFactsFoldout.value = true;
            RebuildInitialFactsSection(host);
            RebuildBlueprintInputsSection(host);
        }

        private static List<AliveKeyRefBase> CollectUnboundBlueprintFacts(AliveAgentHost host)
        {
            var alreadyBound = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < host.InitialFacts.Count; i++)
            {
                var f = host.InitialFacts[i];
                if (f != null && !string.IsNullOrEmpty(f.BoundKeyId))
                {
                    alreadyBound.Add(f.BoundKeyId);
                }
            }

            var found = new List<AliveKeyRefBase>();
            var seenIds = new HashSet<string>(alreadyBound, StringComparer.Ordinal);
            var visitedObjs = new HashSet<object>();

            void Walk(object? obj, int depth)
            {
                if (obj == null || depth > 14) return;
                if (obj is AliveKeyRefBase kr)
                {
                    if (kr.IsAssigned
                        && AliveFactBindingDiscovery.GetBindingsForKeyType(kr.ExpectedKeyTypeId).Count > 0
                        && seenIds.Add(kr.KeyId))
                    {
                        found.Add(kr);
                    }

                    return;
                }

                var t = obj.GetType();
                if (t.IsPrimitive || t == typeof(string) || t.IsEnum || typeof(UnityEngine.Object).IsAssignableFrom(t)) return;
                if (!t.IsValueType && !visitedObjs.Add(obj)) return;

                if (obj is IEnumerable enumerable)
                {
                    foreach (var item in enumerable) Walk(item, depth + 1);
                    return;
                }

                while (t != null && t != typeof(object))
                {
                    var fields = t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                    for (int i = 0; i < fields.Length; i++)
                    {
                        var ft = fields[i].FieldType;
                        if (ft.IsPrimitive || ft == typeof(string) || ft.IsEnum) continue;
                        Walk(fields[i].GetValue(obj), depth + 1);
                    }

                    t = t.BaseType;
                }
            }

            Walk(host.BlueprintAsset!.RootNode, 0);
            return found;
        }

        private void RunPreFlightValidation(AliveAgentHost host)
        {
            _lastReport = null;
            _compileError = null;

            if (host.BlueprintAsset == null) return;

            try
            {
                var def = host.BlueprintAsset.Compile();
                if (def == null)
                {
                    _compileError = "Assigned Blueprint has no root node yet.";
                    return;
                }

                var opts = new AgentBuildOptions(def).WithAgentId(host.DisplayAgentId);
                AliveCapabilityCollector.CollectFromGameObject(host.gameObject, opts);

                _lastReport = AgentRuntime.Validate(opts);
            }
            catch (Exception ex)
            {
                _compileError = ex.Message;
            }
        }
    }
}
