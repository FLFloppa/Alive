#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using Alive.Core;
using Alive.Unity;
using Alive.Unity.Editor;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Editor.Graph
{
    public sealed partial class AliveBlueprintGraphWindow
    {
        private readonly struct NodeSearchHit
        {
            public readonly ActivityNodeModel Node;
            public readonly List<BreadcrumbFrame> PathFrames;
            public readonly string Label;

            public NodeSearchHit(ActivityNodeModel node, List<BreadcrumbFrame> pathFrames, string label)
                => (Node, PathFrames, Label) = (node, pathFrames, label);
        }

        private void ShowSearchResultsMenu(string query)
        {
            if (_asset == null || _asset.RootNode == null)
            {
                SetStatus("Open a Blueprint to search nodes.", isError: false);
                return;
            }

            string q = (query ?? string.Empty).Trim();
            var hits = new List<NodeSearchHit>(16);
            var visited = new HashSet<ActivityNodeModel>();
            var rootFrames = new List<BreadcrumbFrame> { new BreadcrumbFrame(_asset.name, _asset.RootNode, "root") };

            void Walk(ActivityNodeModel node, List<BreadcrumbFrame> scopeFrames, string scopeKeyPrefix)
            {
                if (!visited.Add(node)) return;

                string disp = AliveGraphContributionRegistry.GetDisplayName(node.GetType());
                string badge = AliveGraphContributionRegistry.GetBadge(node.GetType());
                string sum = AliveGraphContributionRegistry.GetNodeSummary(node);
                string id = node.RawNodeId;

                bool matches = string.IsNullOrEmpty(q)
                    || id.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                    || disp.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                    || badge.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                    || sum.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;

                if (matches)
                {
                    string lbl = string.IsNullOrEmpty(sum) ? $"[{badge}] {disp} ({id})" : $"[{badge}] {disp} ({id}) — {sum}";
                    hits.Add(new NodeSearchHit(node, new List<BreadcrumbFrame>(scopeFrames), lbl));
                }

                var adapter = AliveGraphContributionRegistry.GetPortAdapter(node);
                var ports = new List<GraphChildPort>();
                adapter.CollectChildPorts(node, ports);

                bool pushesDedicatedScope = AliveGraphViewRegistry.HasDedicatedView(node) && !ReferenceEquals(node, scopeFrames[scopeFrames.Count - 1].ScopeRoot);
                List<BreadcrumbFrame> childScopeFrames = scopeFrames;
                if (pushesDedicatedScope)
                {
                    childScopeFrames = new List<BreadcrumbFrame>(scopeFrames)
                    {
                        new BreadcrumbFrame(string.IsNullOrWhiteSpace(id) ? disp : id, node, scopeKeyPrefix)
                    };
                }

                for (int i = 0; i < ports.Count; i++)
                {
                    string seg = !string.IsNullOrWhiteSpace(ports[i].Child.RawNodeId) ? ports[i].Child.RawNodeId : $"child_{i}";
                    Walk(ports[i].Child, childScopeFrames, $"{scopeKeyPrefix}/{seg}#{i}");
                }
            }

            Walk(_asset.RootNode, rootFrames, "root");

            if (hits.Count == 0)
            {
                SetStatus($"No nodes matching '{q}'.", isError: false);
                return;
            }

            if (hits.Count == 1)
            {
                JumpToSearchHit(hits[0]);
                return;
            }

            var menu = new GenericMenu();
            for (int i = 0; i < hits.Count; i++)
            {
                var captured = hits[i];
                menu.AddItem(new GUIContent(captured.Label.Replace('/', '›')), false, () => JumpToSearchHit(captured));
            }

            menu.ShowAsContext();
            SetStatus($"Found {hits.Count} node(s) matching '{q}'.", isError: false);
        }

        private void JumpToSearchHit(NodeSearchHit hit)
        {
            _breadcrumbs.Clear();
            _breadcrumbs.AddRange(hit.PathFrames);
            _selectedModel = hit.Node;
            _selectedLayoutKey = null;
            _customInspectorBuilder = null;
            SwitchSidebarTab(showLive: false);
            RebuildActiveScope();
            SetStatus($"Jumped to: {hit.Label}", isError: false);
        }


        private void BindToLiveHost(AliveAgentHost host)
        {
            _liveHost = host;
            if (host.BlueprintAsset != null && !ReferenceEquals(host.BlueprintAsset, _asset))
            {
                LoadAsset(host.BlueprintAsset);
            }

            TickLiveOverlay();
        }

        private void ShowLiveAgentPickerMenu()
        {
            if (!Application.isPlaying)
            {
                SetStatus("Enter Play Mode to pick a live AliveAgentHost.", isError: false);
                return;
            }

            var menu = new GenericMenu();
            var hosts = AliveDebugHub.Hosts;
            if (hosts.Count == 0)
            {
                menu.AddDisabledItem(new GUIContent("No active AliveAgentHosts in scene"));
            }
            else
            {
                for (int i = 0; i < hosts.Count; i++)
                {
                    var h = hosts[i];
                    if (h == null) continue;
                    string label = h.BlueprintAsset != null
                        ? $"{h.DisplayAgentId}  ({h.BlueprintAsset.name})"
                        : $"{h.DisplayAgentId}  (Code-first)";
                    bool isCur = ReferenceEquals(h, _liveHost);
                    var captured = h;
                    menu.AddItem(new GUIContent(label), isCur, () =>
                    {
                        Selection.activeGameObject = captured.gameObject;
                        BindToLiveHost(captured);
                    });
                }
            }

            menu.ShowAsContext();
        }


        private void BuildWelcomePrompt()
        {
            if (_canvasHost == null) return;

            var center = new VisualElement();
            center.style.flexGrow = 1;
            center.style.alignItems = Align.Center;
            center.style.justifyContent = Justify.Center;
            center.style.backgroundColor = AliveStudioStyle.CanvasBg;

            var card = new VisualElement();
            card.AddToClassList("alive-empty-card");

            var title = new Label("Alive Graph Studio");
            title.AddToClassList("alive-empty-title");
            card.Add(title);

            var desc = new Label("Author modular AI visually with zero raw strings — combine Utility AI, HFSM, Behavior Trees, GOAP, Smart Objects, and EQS in one graph.");
            desc.AddToClassList("alive-empty-desc");
            card.Add(desc);

            var newBtn = new Button(CreateNewBlueprintAsset) { text = "+ Create New Blueprint..." };
            newBtn.AddToClassList("alive-primary-btn");
            card.Add(newBtn);

            var sampleBtn = new Button(() => EditorApplication.ExecuteMenuItem("Tools/Alive/Samples/Blueprints/Multi-Paradigm Blueprint"))
            {
                text = "Open Sample Multi-Paradigm AI"
            };
            sampleBtn.AddToClassList("alive-secondary-btn");
            card.Add(sampleBtn);

            var goapBtn = new Button(() => EditorApplication.ExecuteMenuItem("Tools/Alive/Samples/Blueprints/GOAP Blueprint"))
            {
                text = "Open Sample GOAP Planner"
            };
            goapBtn.AddToClassList("alive-secondary-btn");
            card.Add(goapBtn);

            center.Add(card);
            _canvasHost.Add(center);
        }

        private void BuildEmptyRootPrompt()
        {
            if (_canvasHost == null || _asset == null) return;

            var center = new VisualElement();
            center.style.flexGrow = 1;
            center.style.alignItems = Align.Center;
            center.style.justifyContent = Justify.Center;
            center.style.backgroundColor = AliveStudioStyle.CanvasBg;

            var card = new VisualElement();
            card.AddToClassList("alive-empty-card");

            var title = new Label($"Start '{_asset.name}'");
            title.AddToClassList("alive-empty-title");
            card.Add(title);

            var desc = new Label("Pick a starting root paradigm — you can always nest any other paradigm inside later.");
            desc.AddToClassList("alive-empty-desc");
            card.Add(desc);

            void ApplyRootInstance(ActivityNodeModel inst)
            {
                Undo.RecordObject(_asset, "Set Alive Root Node");
                _asset.RootNode = inst;
                _asset.InvalidateCompiledCache();
                EditorUtility.SetDirty(_asset);
                _serializedAsset = new SerializedObject(_asset);
                _breadcrumbs.Clear();
                _breadcrumbs.Add(new BreadcrumbFrame(_asset.name, inst, "root"));
                RebuildActiveScope();
            }

            void SetRoot(Type type, string defaultId)
            {
                var inst = (ActivityNodeModel)Activator.CreateInstance(type);
                inst.RawNodeId = defaultId;
                ApplyRootInstance(inst);
            }

            var addRootBtn = new Button();
            addRootBtn.text = "+ Browse All Root Nodes...";
            addRootBtn.AddToClassList("alive-primary-btn");
            addRootBtn.clicked += () => OpenNodePalette(addRootBtn.worldBound, type => SetRoot(type, "root"));
            card.Add(addRootBtn);

            // Open Starter Templates (discovered dynamically via IAliveBlueprintTemplate!)
            var templates = AliveGraphContributionRegistry.GetAllTemplates();
            if (templates.Count > 0)
            {
                var tplHeader = new Label("Starter Templates");
                tplHeader.style.unityFontStyleAndWeight = FontStyle.Bold;
                tplHeader.style.fontSize = 11;
                tplHeader.style.color = new Color(0.68f, 0.80f, 0.96f);
                tplHeader.style.marginTop = 8;
                tplHeader.style.marginBottom = 4;
                card.Add(tplHeader);

                for (int i = 0; i < templates.Count; i++)
                {
                    var captured = templates[i];
                    var tBtn = new Button(() => ApplyRootInstance(captured.CreateRoot()))
                    {
                        text = $"[{captured.Badge}]  {captured.DisplayName}",
                        tooltip = captured.Description
                    };
                    tBtn.AddToClassList("alive-secondary-btn");
                    card.Add(tBtn);
                }
            }

            // Quick-start buttons discovered without hardcoding paradigm assemblies
            var allTypes = AliveGraphContributionRegistry.GetAllCreatableNodeModelTypes();
            string[] quickNames = { "Sequence", "Utility Selector", "State Machine (HFSM)", "BT Selector", "GOAP Planner", "Parallel" };
            for (int q = 0; q < quickNames.Length; q++)
            {
                string wanted = quickNames[q];
                for (int t = 0; t < allTypes.Count; t++)
                {
                    if (string.Equals(AliveGraphContributionRegistry.GetDisplayName(allTypes[t]), wanted, StringComparison.Ordinal))
                    {
                        var capturedType = allTypes[t];
                        string badge = AliveGraphContributionRegistry.GetBadge(capturedType);
                        var qBtn = new Button(() => SetRoot(capturedType, "root"))
                        {
                            text = $"[{badge}]  Start with {wanted}"
                        };
                        qBtn.AddToClassList("alive-secondary-btn");
                        card.Add(qBtn);
                        break;
                    }
                }
            }

            center.Add(card);
            _canvasHost.Add(center);
        }

        private void RebuildInspector()
        {
            if (_inspectorContainer == null) return;
            _inspectorContainer.Clear();

            if (_customInspectorBuilder != null)
            {
                _customInspectorBuilder(_inspectorContainer);
                return;
            }

            if (_asset == null || _selectedModel == null)
            {
                var hint = new Label("Select a node or transition arrow to inspect and edit its typed properties.");
                hint.style.whiteSpace = WhiteSpace.Normal;
                hint.style.color = new Color(0.70f, 0.74f, 0.80f);
                _inspectorContainer.Add(hint);
                return;
            }

            var nodeType = _selectedModel.GetType();
            Color accent = AliveGraphContributionRegistry.GetAccentColor(nodeType);
            string badge = AliveGraphContributionRegistry.GetBadge(nodeType);

            var headerCard = new VisualElement();
            headerCard.AddToClassList("alive-section-card");
            headerCard.style.borderLeftWidth = 3;
            headerCard.style.borderLeftColor = accent;

            var topRow = new VisualElement();
            topRow.style.flexDirection = FlexDirection.Row;
            topRow.style.alignItems = Align.Center;
            topRow.style.justifyContent = Justify.SpaceBetween;

            var titleWrap = new VisualElement();
            titleWrap.style.flexDirection = FlexDirection.Row;
            titleWrap.style.alignItems = Align.Center;
            titleWrap.style.flexShrink = 1;

            var badgeLbl = new Label(badge);
            badgeLbl.AddToClassList("alive-badge-pill");
            badgeLbl.style.color = accent;
            badgeLbl.style.backgroundColor = new Color(accent.r * 0.16f, accent.g * 0.16f, accent.b * 0.16f, 0.9f);
            badgeLbl.style.marginRight = 6;
            titleWrap.Add(badgeLbl);

            var header = new Label(AliveGraphContributionRegistry.GetDisplayName(nodeType));
            header.style.unityFontStyleAndWeight = FontStyle.Bold;
            header.style.fontSize = 12.5f;
            header.style.color = new Color(0.94f, 0.96f, 1f);
            titleWrap.Add(header);
            topRow.Add(titleWrap);

            var capturedModel = _selectedModel;
            var muteBtn = new Button(() =>
            {
                if (_asset == null) return;
                Undo.RecordObject(_asset, capturedModel.IsMuted ? "Unmute Alive Node" : "Mute Alive Node");
                capturedModel.IsMuted = !capturedModel.IsMuted;
                _asset.InvalidateCompiledCache();
                EditorUtility.SetDirty(_asset);
                RebuildActiveScope();
            })
            {
                text = capturedModel.IsMuted ? "Muted" : "Active",
                tooltip = "Toggle Mute / Bypass for Play Mode debugging (Ctrl+M)"
            };
            muteBtn.AddToClassList("alive-mini-btn");
            if (capturedModel.IsMuted) muteBtn.AddToClassList("alive-btn-warn");
            topRow.Add(muteBtn);
            headerCard.Add(topRow);

            string tip = AliveGraphContributionRegistry.GetTooltip(nodeType);
            if (!string.IsNullOrWhiteSpace(tip))
            {
                var tipLbl = new Label(tip);
                tipLbl.style.whiteSpace = WhiteSpace.Normal;
                tipLbl.style.fontSize = 10;
                tipLbl.style.color = new Color(0.60f, 0.66f, 0.76f);
                tipLbl.style.marginTop = 4;
                headerCard.Add(tipLbl);
            }

            _inspectorContainer.Add(headerCard);

            // Live Play Mode "Why Not?" diagnostics + What-If Live Scrubber
            AppendWhyNotAndWhatIfSection(_inspectorContainer);

            if (!string.IsNullOrEmpty(_selectedLayoutKey))
            {
                string existingNote = _layout.Find(_selectedLayoutKey!)?.note ?? string.Empty;
                var noteFold = new Foldout { text = "Designer Note", value = !string.IsNullOrWhiteSpace(existingNote) };
                noteFold.style.marginBottom = 6;
                var noteField = new TextField { multiline = true, value = existingNote };
                noteField.selectAllOnFocus = false;
                noteField.RegisterValueChangedCallback(evt =>
                {
                    _layout.SetNote(_selectedLayoutKey!, evt.newValue);
                    if (_asset != null) GraphLayoutSidecarStore.Save(_asset, _layout);
                });
                noteFold.Add(noteField);
                _inspectorContainer.Add(noteFold);
            }

            if (_serializedAsset == null) _serializedAsset = new SerializedObject(_asset);
            _serializedAsset.Update();
            var nodeProp = AliveGraphViewRegistry.FindSerializedProperty(_serializedAsset, _selectedModel);

            if (nodeProp != null)
            {
                if (AliveGraphContributionRegistry.TryGetCustomInspector(nodeType, out var customRenderer))
                {
                    var el = customRenderer.CreateInspector(_selectedModel, nodeProp, () =>
                    {
                        _serializedAsset.ApplyModifiedProperties();
                        EditorUtility.SetDirty(_asset);
                        RebuildActiveScope();
                    });
                    _inspectorContainer.Add(el);
                }
                else
                {
                    // Render child properties directly (ALWAYS expanded — never hidden behind a collapsed "▶ Properties" foldout!)
                    var propsCard = new VisualElement();
                    propsCard.AddToClassList("alive-section-card");

                    var iter = nodeProp.Copy();
                    var endProp = nodeProp.GetEndProperty();
                    int rootDepth = nodeProp.depth;
                    bool hasAny = false;

                    if (iter.NextVisible(true))
                    {
                        while (!SerializedProperty.EqualContents(iter, endProp) && iter.depth > rootDepth)
                        {
                            if (iter.depth == rootDepth + 1)
                            {
                                var pf = new PropertyField(iter.Copy());
                                pf.style.marginBottom = 3;
                                pf.Bind(_serializedAsset);
                                pf.RegisterCallback<SerializedPropertyChangeEvent>(_ =>
                                {
                                    if (_serializedAsset != null && _serializedAsset.ApplyModifiedProperties())
                                    {
                                        _asset?.InvalidateCompiledCache();
                                        EditorUtility.SetDirty(_asset);
                                    }
                                });
                                propsCard.Add(pf);
                                hasAny = true;
                            }

                            if (!iter.NextVisible(false)) break;
                        }
                    }

                    if (!hasAny)
                    {
                        var emptyLbl = new Label("No configurable parameters on this node.");
                        emptyLbl.style.color = new Color(0.56f, 0.62f, 0.72f);
                        emptyLbl.style.fontSize = 10.5f;
                        propsCard.Add(emptyLbl);
                    }

                    _inspectorContainer.Add(propsCard);
                }
            }
        }

        private void OpenNodePalette(Rect anchorRect, Action<Type> onSelected)
        {
            var dropdown = new AliveNodePaletteDropdown(new AdvancedDropdownState(), onSelected);
            dropdown.Show(anchorRect);
        }

    }
}
