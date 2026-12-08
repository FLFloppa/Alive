#nullable enable
using System;
using System.Collections.Generic;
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
    /// <summary>
    /// Hierarchical Multi-Paradigm Node-Graph Studio Window for AliveBlueprintAsset.
    /// Features breadcrumb drill-down navigation (e.g. HunterRoot > Hunt [FSM] > Combat [BT]),
    /// pluggable IAliveGraphView canvases (Tree, FSM, GOAP, custom), Searchable Node Palette,
    /// Play Mode Live Execution Overlay + Live Facts &amp; Signals override panel,
    /// Bind validation, and sidecar ".alivegraph.json" layout persistence.
    /// </summary>
    public sealed partial class AliveBlueprintGraphWindow : EditorWindow
    {
        private AliveBlueprintAsset? _asset;
        private SerializedObject? _serializedAsset;
        private GraphLayoutMetadata _layout = new GraphLayoutMetadata();

        private readonly List<BreadcrumbFrame> _breadcrumbs = new List<BreadcrumbFrame>(8);
        private IAliveGraphView? _activeView;
        private VisualElement? _activeViewRoot;
        private ActivityNodeModel? _selectedModel;
        private string? _selectedLayoutKey;
        private Action<VisualElement>? _customInspectorBuilder;

        // Live Play Mode overlay state
        private bool _liveFollow = true;
        private bool _showLiveTab;
        private AliveAgentHost? _liveHost;
        private LiveGraphRuntimeSnapshot? _liveSnapshot;

        private ObjectField? _assetField;
        private ToolbarButton? _hotReloadBtn;
        private ToolbarSearchField? _nodeSearchField;
        private ToolbarToggle? _liveFollowToggle;
        private ToolbarButton? _liveAgentBtn;
        private ToolbarToggle? _heatmapToggle;
        private ToolbarToggle? _sidebarToggle;
        private TwoPaneSplitView? _splitView;
        private VisualElement? _inspectorSidebar;
        private bool _sidebarVisible = true;
        private bool _userOverrodeSidebar;
        private VisualElement? _breadcrumbBar;
        private VisualElement? _timeTravelBanner;
        private Label? _timeTravelLabel;
        private VisualElement? _canvasHost;
        private Button? _inspectorTabBtn;
        private Button? _liveTabBtn;
        private VisualElement? _inspectorContainer;
        private ScrollView? _livePanelScroll;
        private AliveLiveInspectorPanel? _livePanel;
        private Label? _statusLabel;
        private bool _editModeUiSynced;

        // Session clipboard for deep-cloning any [SerializeReference] ActivityNodeModel subtree
        private static string? _copiedNodeJson;

        [Serializable]
        private sealed class NodeClipboardWrapper
        {
            [SerializeReference] public ActivityNodeModel? node;
        }

        [MenuItem("Tools/Alive/Graph Studio", false, 1)]
        [MenuItem("Window/Alive/Graph Studio", false, 1)]
        public static void ShowWindow()
        {
            var win = GetWindow<AliveBlueprintGraphWindow>();
            win.titleContent = new GUIContent("Alive Graph Studio");
            win.minSize = new Vector2(980f, 600f);
            if (Selection.activeObject is AliveBlueprintAsset selected && !ReferenceEquals(win._asset, selected))
            {
                win.LoadAsset(selected);
            }

            win.Show();
        }

        public static void OpenAsset(AliveBlueprintAsset asset)
        {
            var win = GetWindow<AliveBlueprintGraphWindow>();
            win.titleContent = new GUIContent("Alive Graph Studio");
            win.minSize = new Vector2(980f, 600f);
            win.LoadAsset(asset);
            win.Show();
            win.Focus();
        }

        private void OnEnable()
        {
            Undo.undoRedoPerformed += OnUndoRedo;
            Selection.selectionChanged += OnSelectionChanged;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            AliveTimeTravelBridge.Changed += OnTimeTravelChanged;
            AliveGraphHeatmapBridge.Changed += OnHeatmapChanged;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedo;
            Selection.selectionChanged -= OnSelectionChanged;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            AliveTimeTravelBridge.Changed -= OnTimeTravelChanged;
            AliveGraphHeatmapBridge.Changed -= OnHeatmapChanged;
            if (_asset != null)
            {
                GraphLayoutSidecarStore.Save(_asset, _layout);
            }
        }

        public void CreateGUI()
        {
            var root = rootVisualElement;
            AliveStudioStyle.ApplyTheme(root);
            root.style.flexDirection = FlexDirection.Column;

            // 1. Main Toolbar — clean, grouped, studio chrome
            var toolbar = new Toolbar();
            toolbar.AddToClassList("alive-toolbar");

            var bpLbl = new Label("Blueprint");
            bpLbl.style.color = new Color(0.56f, 0.62f, 0.72f);
            bpLbl.style.fontSize = 11;
            bpLbl.style.marginRight = 6;
            toolbar.Add(bpLbl);

            _assetField = new ObjectField
            {
                objectType = typeof(AliveBlueprintAsset),
                allowSceneObjects = false,
                value = _asset
            };
            _assetField.AddToClassList("alive-no-label");
            _assetField.style.width = 208;
            _assetField.style.marginRight = 4;
            _assetField.RegisterValueChangedCallback(evt => LoadAsset(evt.newValue as AliveBlueprintAsset));
            toolbar.Add(_assetField);

            toolbar.Add(new ToolbarButton(CreateNewBlueprintAsset) { text = "+ New", tooltip = "Create a new AliveBlueprintAsset" });

            toolbar.Add(MakeToolbarSep());

            toolbar.Add(new ToolbarButton(ValidateBlueprint) { text = "✓ Validate", tooltip = "Compile & run Bind-phase Capability validation" });
            toolbar.Add(new ToolbarButton(() =>
            {
                if (AliveGraphHeatmapBridge.OpenSimulationLabHandler != null)
                {
                    AliveGraphHeatmapBridge.OpenSimulationLabHandler(_asset);
                }
                else
                {
                    EditorApplication.ExecuteMenuItem("Tools/Alive/Simulation Lab");
                }
            }) { text = "⚡ Simulate", tooltip = "Open Fast-Forward Simulation Lab to run headless coverage & thrashing checks" });

            toolbar.Add(new ToolbarButton(OpenPromptCompiler)
            {
                text = "✦ Prompt",
                tooltip = "Natural Language -> Native Zero-GC Blueprint Compiler (Ctrl+K)"
            });

            _heatmapToggle = new ToolbarToggle { text = "Heatmap", value = AliveGraphHeatmapBridge.IsOverlayVisible };
            _heatmapToggle.tooltip = "Toggle Simulation Lab coverage & dead-branch heatmap on graph cards";
            _heatmapToggle.style.display = AliveGraphHeatmapBridge.Current != null && ReferenceEquals(AliveGraphHeatmapBridge.Current.Asset, _asset)
                ? DisplayStyle.Flex
                : DisplayStyle.None;
            _heatmapToggle.RegisterValueChangedCallback(evt => AliveGraphHeatmapBridge.IsOverlayVisible = evt.newValue);
            toolbar.Add(_heatmapToggle);
            toolbar.Add(new ToolbarButton(() =>
            {
                if (_asset != null)
                {
                    _asset.InvalidateCompiledCache();
                    GraphLayoutSidecarStore.Save(_asset, _layout);
                    AssetDatabase.SaveAssets();
                    SetStatus("Saved Blueprint & layout.", isError: false);
                }
            }) { text = "Save", tooltip = "Save Blueprint asset & editor layout sidecar" });

            _hotReloadBtn = new ToolbarButton(HotReloadLiveAgents) { text = "⚡ Apply Live" };
            _hotReloadBtn.tooltip = "Hot-reload this Blueprint onto all live Play Mode agents while preserving Knowledge Facts!";
            _hotReloadBtn.AddToClassList("alive-btn-warn");
            _hotReloadBtn.style.marginLeft = 4;
            _hotReloadBtn.style.unityFontStyleAndWeight = FontStyle.Bold;
            _hotReloadBtn.style.display = Application.isPlaying ? DisplayStyle.Flex : DisplayStyle.None;
            toolbar.Add(_hotReloadBtn);

            toolbar.Add(MakeToolbarSep());

            _nodeSearchField = new ToolbarSearchField();
            _nodeSearchField.style.width = 132;
            _nodeSearchField.tooltip = "Search nodes by ID, name, or key (Ctrl+F) and press Enter to jump";
            _nodeSearchField.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
                {
                    ShowSearchResultsMenu(_nodeSearchField.value);
                    evt.StopPropagation();
                }
            });
            toolbar.Add(_nodeSearchField);

            var spacer = new ToolbarSpacer();
            spacer.style.flexGrow = 1;
            toolbar.Add(spacer);

            _liveFollowToggle = new ToolbarToggle { text = "Follow", value = _liveFollow };
            _liveFollowToggle.tooltip = "Follow the selected GameObject's AliveAgentHost in Play Mode.";
            _liveFollowToggle.RegisterValueChangedCallback(evt =>
            {
                _liveFollow = evt.newValue;
                if (_liveFollow) TryFollowSelectedGameObject();
            });
            toolbar.Add(_liveFollowToggle);

            _liveAgentBtn = new ToolbarButton(ShowLiveAgentPickerMenu) { text = "Edit Mode" };
            _liveAgentBtn.AddToClassList("alive-toolbar-pill");
            _liveAgentBtn.style.minWidth = 112;
            _liveAgentBtn.style.marginLeft = 4;
            toolbar.Add(_liveAgentBtn);

            toolbar.Add(MakeToolbarSep());

            _sidebarToggle = new ToolbarToggle { text = "◧ Inspector", value = _sidebarVisible };
            _sidebarToggle.tooltip = "Toggle Inspector / Live Facts sidebar";
            _sidebarToggle.RegisterValueChangedCallback(evt =>
            {
                _userOverrodeSidebar = true;
                SetSidebarVisible(evt.newValue);
            });
            toolbar.Add(_sidebarToggle);

            root.Add(toolbar);

            // 2. Breadcrumbs Navigation Bar
            _breadcrumbBar = new VisualElement();
            _breadcrumbBar.AddToClassList("alive-breadcrumbs");
            root.Add(_breadcrumbBar);

            // 2B. Time-Travel Scrubbing Banner (shown whenever Visual Logger scrubs historical events)
            _timeTravelBanner = new VisualElement();
            _timeTravelBanner.style.flexDirection = FlexDirection.Row;
            _timeTravelBanner.style.alignItems = Align.Center;
            _timeTravelBanner.style.justifyContent = Justify.SpaceBetween;
            _timeTravelBanner.style.backgroundColor = new Color(0.36f, 0.24f, 0.08f, 0.96f);
            _timeTravelBanner.style.borderBottomWidth = 1;
            _timeTravelBanner.style.borderBottomColor = new Color(0.95f, 0.72f, 0.22f);
            _timeTravelBanner.style.paddingLeft = 10;
            _timeTravelBanner.style.paddingRight = 10;
            _timeTravelBanner.style.paddingTop = 4;
            _timeTravelBanner.style.paddingBottom = 4;
            _timeTravelBanner.style.display = DisplayStyle.None;

            _timeTravelLabel = new Label("⏪ Time-Travel Mode");
            _timeTravelLabel.style.color = new Color(1.0f, 0.92f, 0.68f);
            _timeTravelLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            _timeTravelLabel.style.fontSize = 11;
            _timeTravelBanner.Add(_timeTravelLabel);

            var resumeBtn = new Button(AliveTimeTravelBridge.Clear) { text = "Resume Live" };
            resumeBtn.style.height = 20;
            resumeBtn.style.fontSize = 10;
            _timeTravelBanner.Add(resumeBtn);
            root.Add(_timeTravelBanner);

            // 3. Body: Resizable TwoPaneSplitView (Active Paradigm Canvas | Inspector / Live Facts)
            _splitView = new TwoPaneSplitView(fixedPaneIndex: 1, fixedPaneStartDimension: 356f, TwoPaneSplitViewOrientation.Horizontal);
            _splitView.style.flexGrow = 1;

            _canvasHost = new VisualElement();
            _canvasHost.style.flexGrow = 1;
            _canvasHost.style.minWidth = 360;
            _canvasHost.style.flexDirection = FlexDirection.Column;
            _splitView.Add(_canvasHost);

            _inspectorSidebar = new VisualElement();
            _inspectorSidebar.AddToClassList("alive-sidebar");

            // Sidebar Tabs: Inspector | Live Facts & Signals
            var tabsRow = new VisualElement();
            tabsRow.AddToClassList("alive-tabs-row");

            _inspectorTabBtn = new Button(() => SwitchSidebarTab(showLive: false)) { text = "Inspector" };
            _inspectorTabBtn.AddToClassList("alive-tab-btn");
            tabsRow.Add(_inspectorTabBtn);

            _liveTabBtn = new Button(() => SwitchSidebarTab(showLive: true)) { text = "Live Facts" };
            _liveTabBtn.AddToClassList("alive-tab-btn");
            tabsRow.Add(_liveTabBtn);
            _inspectorSidebar.Add(tabsRow);

            var inspScroll = new ScrollView();
            inspScroll.style.flexGrow = 1;
            _inspectorContainer = inspScroll;
            _inspectorSidebar.Add(inspScroll);

            _livePanelScroll = new ScrollView();
            _livePanelScroll.style.flexGrow = 1;
            _livePanel = new AliveLiveInspectorPanel();
            _livePanelScroll.Add(_livePanel.Root);
            _inspectorSidebar.Add(_livePanelScroll);

            _splitView.Add(_inspectorSidebar);
            root.Add(_splitView);

            // 4. Bottom Status Bar
            _statusLabel = new Label("Ready");
            _statusLabel.AddToClassList("alive-statusbar");
            root.Add(_statusLabel);

            SwitchSidebarTab(showLive: Application.isPlaying);

            if (_asset == null && Selection.activeObject is AliveBlueprintAsset selectedAsset)
            {
                LoadAsset(selectedAsset);
            }
            else if (Application.isPlaying)
            {
                TryFollowSelectedGameObject();
                RebuildActiveScope();
            }
            else
            {
                RebuildActiveScope();
            }

            // Keyboard shortcuts (Ctrl+C, Ctrl+V, Ctrl+F) when not typing inside a text field
            root.RegisterCallback<KeyDownEvent>(OnWindowKeyDown, TrickleDown.TrickleDown);

            // Smooth ~30 Hz live overlay tick in Play Mode (0-cost instant return in Edit Mode!)
            root.schedule.Execute(TickLiveOverlay).Every(33);
        }


        private void SetSidebarVisible(bool visible)
        {
            _sidebarVisible = visible;
            _sidebarToggle?.SetValueWithoutNotify(visible);
            if (_splitView == null) return;
            if (visible) _splitView.UnCollapse();
            else _splitView.CollapseChild(1);
        }


        private void SwitchSidebarTab(bool showLive)
        {
            _showLiveTab = showLive;
            if (_inspectorContainer != null) _inspectorContainer.style.display = showLive ? DisplayStyle.None : DisplayStyle.Flex;
            if (_livePanelScroll != null) _livePanelScroll.style.display = showLive ? DisplayStyle.Flex : DisplayStyle.None;

            if (_inspectorTabBtn != null)
            {
                _inspectorTabBtn.EnableInClassList("alive-tab-btn--active", !showLive);
            }

            if (_liveTabBtn != null)
            {
                _liveTabBtn.EnableInClassList("alive-tab-btn--live", showLive);
            }
        }

        private void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredPlayMode)
            {
                if (_liveFollow) TryFollowSelectedGameObject();
                TickLiveOverlay();
            }
            else if (state == PlayModeStateChange.ExitingPlayMode || state == PlayModeStateChange.EnteredEditMode)
            {
                _liveHost = null;
                _liveSnapshot = null;
                TickLiveOverlay();
            }
        }

        private void OnSelectionChanged()
        {
            if (Application.isPlaying && _liveFollow)
            {
                TryFollowSelectedGameObject();
            }
        }

        private void TryFollowSelectedGameObject()
        {
            if (!Application.isPlaying) return;
            var go = Selection.activeGameObject;
            if (go == null) return;
            var host = go.GetComponent<AliveAgentHost>();
            if (host == null) return;

            BindToLiveHost(host);
        }


        private void OnTimeTravelChanged()
        {
            TickLiveOverlay();
        }

        private void OnHeatmapChanged()
        {
            SyncHeatmapToolbar();
            PushLiveOverlayToActiveView();
            if (AliveGraphHeatmapBridge.IsActiveFor(_asset) && AliveGraphHeatmapBridge.Current != null)
            {
                SetStatus($"Heatmap: {AliveGraphHeatmapBridge.Current.SummaryLine}", isError: false);
            }
        }

        private void SyncHeatmapToolbar()
        {
            if (_heatmapToggle == null) return;
            bool hasForAsset = AliveGraphHeatmapBridge.Current != null && _asset != null &&
                               ReferenceEquals(AliveGraphHeatmapBridge.Current.Asset, _asset);
            _heatmapToggle.style.display = hasForAsset ? DisplayStyle.Flex : DisplayStyle.None;
            _heatmapToggle.SetValueWithoutNotify(AliveGraphHeatmapBridge.IsOverlayVisible);
        }

        private void TickLiveOverlay()
        {
            if (_hotReloadBtn != null)
            {
                _hotReloadBtn.style.display = Application.isPlaying ? DisplayStyle.Flex : DisplayStyle.None;
            }

            // Time-Travel Preview Mode from Visual Logger takes precedence (works in both Play Mode & Post-Mortem Edit Mode!)
            if (AliveTimeTravelBridge.IsActive && AliveTimeTravelBridge.CurrentFrame != null)
            {
                _editModeUiSynced = false;
                var frame = AliveTimeTravelBridge.CurrentFrame;
                _liveSnapshot = LiveGraphRuntimeSnapshot.FromTimeTravel(frame);

                if (_timeTravelBanner != null) _timeTravelBanner.style.display = DisplayStyle.Flex;
                if (_timeTravelLabel != null)
                {
                    _timeTravelLabel.text = $"⏪ Time-Travel  •  {frame.AgentId} @ t={frame.ElapsedSeconds:F2}s (Tick #{frame.TickIndex})  —  {frame.EventSummary}";
                }

                if (_liveAgentBtn != null)
                {
                    _liveAgentBtn.text = $"⏪ {frame.AgentId} @ {frame.ElapsedSeconds:F2}s";
                    _liveAgentBtn.style.color = new Color(1.0f, 0.78f, 0.30f);
                }

                PushLiveOverlayToActiveView();
                return;
            }

            if (_timeTravelBanner != null) _timeTravelBanner.style.display = DisplayStyle.None;

            if (!Application.isPlaying)
            {
                if (_editModeUiSynced && _liveSnapshot == null) return;
                _editModeUiSynced = true;

                if (_liveAgentBtn != null)
                {
                    _liveAgentBtn.text = "Edit Mode";
                    _liveAgentBtn.style.color = new Color(0.72f, 0.75f, 0.80f);
                }

                if (_liveTabBtn != null) _liveTabBtn.text = "Live Facts & Signals";

                if (_liveSnapshot != null)
                {
                    _liveSnapshot = null;
                    PushLiveOverlayToActiveView();
                }

                _livePanel?.Tick(null);
                return;
            }

            _editModeUiSynced = false;

            // Auto-attach to a matching live host if none is currently bound
            if (_liveHost == null || _liveHost.Runtime == null)
            {
                var hosts = AliveDebugHub.Hosts;
                AliveAgentHost? fallback = null;
                for (int i = 0; i < hosts.Count; i++)
                {
                    var h = hosts[i];
                    if (h == null || h.Runtime == null) continue;
                    if (_asset != null && ReferenceEquals(h.BlueprintAsset, _asset))
                    {
                        _liveHost = h;
                        break;
                    }

                    fallback ??= h;
                }

                if (_liveHost == null && _liveFollow && fallback != null)
                {
                    _liveHost = fallback;
                    if (_asset == null && fallback.BlueprintAsset != null)
                    {
                        LoadAsset(fallback.BlueprintAsset);
                    }
                }
            }

            _liveSnapshot = LiveGraphRuntimeSnapshot.Capture(_liveHost);

            if (_liveAgentBtn != null)
            {
                if (_liveSnapshot != null && _liveSnapshot.Host != null && _liveSnapshot.Runtime != null)
                {
                    _liveAgentBtn.text = $"● {_liveSnapshot.Host.DisplayAgentId} [{_liveSnapshot.Runtime.RootPhase}]";
                    _liveAgentBtn.style.color = _liveSnapshot.Runtime.RootPhase == ActivityPhase.Running
                        ? new Color(0.35f, 0.95f, 0.56f)
                        : new Color(1.0f, 0.78f, 0.35f);
                }
                else
                {
                    _liveAgentBtn.text = "○ Pick Live Agent...";
                    _liveAgentBtn.style.color = new Color(0.80f, 0.82f, 0.88f);
                }
            }

            if (_liveTabBtn != null)
            {
                _liveTabBtn.text = _liveSnapshot != null ? "● Live Facts & Signals" : "Live Facts & Signals";
            }

            PushLiveOverlayToActiveView();
            _livePanel?.Tick(_liveHost);
        }

        private void PushLiveOverlayToActiveView()
        {
            if (_activeView == null || _activeViewRoot == null || _asset == null || _breadcrumbs.Count == 0) return;
            var frame = _breadcrumbs[_breadcrumbs.Count - 1];
            var ctx = new ViewContextImpl(this, frame.ScopeRoot, frame.ScopeKeyPrefix);
            _activeView.UpdateLiveOverlay(_activeViewRoot, ctx);
        }

        private void LoadAsset(AliveBlueprintAsset? asset)
        {
            if (_asset != null && _asset != asset)
            {
                GraphLayoutSidecarStore.Save(_asset, _layout);
            }

            _asset = asset;
            _serializedAsset = asset != null ? new SerializedObject(asset) : null;
            _layout = asset != null ? GraphLayoutSidecarStore.Load(asset) : new GraphLayoutMetadata();
            _breadcrumbs.Clear();
            _selectedModel = null;
            _selectedLayoutKey = null;
            _customInspectorBuilder = null;

            if (_asset != null && _asset.RootNode != null)
            {
                _breadcrumbs.Add(new BreadcrumbFrame(_asset.name, _asset.RootNode, "root"));
            }

            if (_assetField != null && _assetField.value != asset)
            {
                _assetField.SetValueWithoutNotify(asset);
            }

            RebuildActiveScope();
            SyncHeatmapToolbar();
        }

        private void OnUndoRedo()
        {
            if (_asset == null) return;
            _serializedAsset = new SerializedObject(_asset);
            if (_asset.RootNode == null)
            {
                _breadcrumbs.Clear();
            }
            else if (_breadcrumbs.Count == 0)
            {
                _breadcrumbs.Add(new BreadcrumbFrame(_asset.name, _asset.RootNode, "root"));
            }

            RebuildActiveScope();
            SyncHeatmapToolbar();
        }

        private void RebuildActiveScope()
        {
            _canvasHost?.Clear();
            _activeViewRoot = null;
            RebuildBreadcrumbs();

            if (_asset == null)
            {
                _activeView = null;
                BuildWelcomePrompt();
                RebuildInspector();
                return;
            }

            if (_asset.RootNode == null)
            {
                _activeView = null;
                BuildEmptyRootPrompt();
                RebuildInspector();
                return;
            }

            if (_breadcrumbs.Count == 0)
            {
                _breadcrumbs.Add(new BreadcrumbFrame(_asset.name, _asset.RootNode, "root"));
                RebuildBreadcrumbs();
            }

            var currentFrame = _breadcrumbs[_breadcrumbs.Count - 1];
            _activeView = AliveGraphViewRegistry.ResolveView(currentFrame.ScopeRoot);
            var ctx = new ViewContextImpl(this, currentFrame.ScopeRoot, currentFrame.ScopeKeyPrefix);
            _activeViewRoot = _activeView.BuildView(ctx);
            _canvasHost?.Add(_activeViewRoot);

            if (!_userOverrodeSidebar)
            {
                SetSidebarVisible(!_activeView.PreferCollapsedSidebar);
            }

            RebuildInspector();
            SetStatus($"[{_activeView.ViewBadge}] {currentFrame.Label}  •  F: Fit  •  Right-Click: Wrap/Mute/Group  •  Shift+Drag: Move Subtree  •  Double-Click: Drill In", isError: false);
        }

        private void RebuildBreadcrumbs()
        {
            if (_breadcrumbBar == null) return;
            _breadcrumbBar.Clear();

            if (_asset == null)
            {
                var empty = new Label("Alive Graph Studio");
                empty.style.color = new Color(0.58f, 0.63f, 0.72f);
                empty.style.fontSize = 11;
                _breadcrumbBar.Add(empty);
                return;
            }

            for (int i = 0; i < _breadcrumbs.Count; i++)
            {
                int idx = i;
                var frame = _breadcrumbs[i];
                var view = AliveGraphViewRegistry.ResolveView(frame.ScopeRoot);

                if (i > 0)
                {
                    var sep = new Label("›");
                    sep.style.color = new Color(0.45f, 0.52f, 0.62f);
                    sep.style.marginLeft = 4;
                    sep.style.marginRight = 4;
                    _breadcrumbBar.Add(sep);
                }

                var btn = new Button(() => NavigateToBreadcrumb(idx))
                {
                    text = $"{frame.Label}  [{view.ViewBadge}]"
                };
                btn.AddToClassList("alive-breadcrumb-btn");
                if (i == _breadcrumbs.Count - 1) btn.AddToClassList("alive-breadcrumb-btn--active");
                _breadcrumbBar.Add(btn);
            }
        }

        private void NavigateToBreadcrumb(int index)
        {
            if (index < 0 || index >= _breadcrumbs.Count) return;
            if (index < _breadcrumbs.Count - 1)
            {
                _breadcrumbs.RemoveRange(index + 1, _breadcrumbs.Count - index - 1);
            }

            _selectedModel = null;
            _selectedLayoutKey = null;
            _customInspectorBuilder = null;
            RebuildActiveScope();
            SyncHeatmapToolbar();
        }

        private void DrillInto(ActivityNodeModel targetNode, string label, string childKeyPrefix)
        {
            _breadcrumbs.Add(new BreadcrumbFrame(label, targetNode, childKeyPrefix));
            _selectedModel = targetNode;
            _selectedLayoutKey = childKeyPrefix;
            _customInspectorBuilder = null;
            RebuildActiveScope();
            SyncHeatmapToolbar();
        }

    }
}
