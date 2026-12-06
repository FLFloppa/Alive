#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;
using Alive.Navigation;
using Alive.Unity.Editor;
using Alive.Unity.Navigation;
using UnityEditor;
using UnityEditor.Overlays;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace Alive.Unity.Authoring.Editor
{
    /// <summary>
    /// Unity 6 native Scene View Overlay for Alive Studio:
    /// - Clean toggle chips for Agent Badges, Vision/EQS Gizmos, and Multi-Domain Nav layers
    /// - Interactive Edit-Mode 3D Path Probe with draggable Start/Goal handles, automatic multi-domain
    ///   route testing (Human Floor, Spider 360, 3D Flying Drone, Parkour+Links, or Selected Agent Profile),
    ///   and color-coded 3D surface/wall/ceiling/air/link trajectory visualization
    /// - Quick one-click launchers for Graph Studio, Visual Logger, and Live Debugger
    /// </summary>
    [Overlay(typeof(SceneView), "alive-scene-studio", "Alive Scene Studio", defaultDisplay = true)]
    public sealed class AliveSceneStudioOverlay : Overlay
    {
        private static readonly string[] ProfileLabels =
        {
            "Human Floor (45°)",
            "Spider 360° (Walls + Ceil)",
            "3D Flying Drone (Air)",
            "Parkour + All Links",
            "Selected Agent Profile"
        };

        // Shared probe state across SceneView duringSceneGui and panel instances
        private static bool s_probeEnabled;
        private static bool s_pinsInitialized;
        private static Vector3 s_probeStart = new Vector3(-3f, 0.5f, 0f);
        private static Vector3 s_probeGoal = new Vector3(3f, 0.5f, 0f);
        private static int s_profileIndex = 1; // Spider 360 by default to showcase multi-domain
        private static bool s_probeDirty = true;
        private static bool s_lastProbeSuccess;
        private static string s_lastProbeSummary = "Enable to place A / B pins";
        private static readonly BudgetedNavigationPlanner s_planner = new BudgetedNavigationPlanner();
        private static readonly NavigationRoute s_route = new NavigationRoute();
        private static GUIStyle? s_pinLabelStyle;

        private static event Action? OnProbeStateChanged;

        static AliveSceneStudioOverlay()
        {
            SceneView.duringSceneGui -= OnSceneGUI;
            SceneView.duringSceneGui += OnSceneGUI;
        }

        private Button? _badgesChip;
        private Button? _gizmosChip;
        private Button? _navSurfaceChip;
        private Button? _navAirChip;
        private Button? _navLinksChip;
        private Label? _sceneStatsLabel;
        private Button? _probeToggleBtn;
        private PopupField<string>? _profilePopup;
        private Label? _probeStatusLabel;
        private VisualElement? _missingNavBox;
        private VisualElement? _navQuickToolsRow;

        public override VisualElement CreatePanelContent()
        {
            var root = new VisualElement();
            AliveStudioStyle.ApplyTheme(root);
            root.AddToClassList("alive-overlay-root");

            // ===== Section 1: Scene Layers =====
            var layersCard = new VisualElement();
            layersCard.AddToClassList("alive-section-card");

            var layersHeader = new VisualElement();
            layersHeader.style.flexDirection = FlexDirection.Row;
            layersHeader.style.justifyContent = Justify.SpaceBetween;
            layersHeader.style.alignItems = Align.Center;
            layersHeader.style.marginBottom = 5;

            var layersTitle = new Label("Scene Layers");
            layersTitle.AddToClassList("alive-section-title");
            layersTitle.style.marginBottom = 0;
            layersHeader.Add(layersTitle);

            _sceneStatsLabel = new Label();
            _sceneStatsLabel.style.fontSize = 9.5f;
            _sceneStatsLabel.style.color = new Color(0.56f, 0.62f, 0.72f);
            layersHeader.Add(_sceneStatsLabel);
            layersCard.Add(layersHeader);

            var chipWrap = new VisualElement();
            chipWrap.style.flexDirection = FlexDirection.Row;
            chipWrap.style.flexWrap = Wrap.Wrap;

            _badgesChip = CreateLayerChip("Badges", AliveStudioStyle.LiveRunning, () =>
            {
                AliveAgentSceneOverlay.ShowAgentBadges = !AliveAgentSceneOverlay.ShowAgentBadges;
                RefreshLayerChips();
                SceneView.RepaintAll();
            });
            _gizmosChip = CreateLayerChip("Vision/EQS", AliveStudioStyle.RoleSense, () =>
            {
                AliveAgentSceneOverlay.ShowInstanceGizmos = !AliveAgentSceneOverlay.ShowInstanceGizmos;
                RefreshLayerChips();
                SceneView.RepaintAll();
            });
            _navSurfaceChip = CreateLayerChip("Nav Surface", AliveStudioStyle.RoleAction, () => ToggleNavWorldFlag(0));
            _navAirChip = CreateLayerChip("Nav Air", AliveStudioStyle.RoleFlow, () => ToggleNavWorldFlag(1));
            _navLinksChip = CreateLayerChip("Smart Links", AliveStudioStyle.RoleGuard, () => ToggleNavWorldFlag(2));

            chipWrap.Add(_badgesChip);
            chipWrap.Add(_gizmosChip);
            chipWrap.Add(_navSurfaceChip);
            chipWrap.Add(_navAirChip);
            chipWrap.Add(_navLinksChip);
            layersCard.Add(chipWrap);
            root.Add(layersCard);

            // ===== Section 2: Edit-Mode 3D Path Probe =====
            var probeCard = new VisualElement();
            probeCard.AddToClassList("alive-section-card");

            var probeTitle = new Label("3D Path Probe (Edit Mode)");
            probeTitle.AddToClassList("alive-section-title");
            probeCard.Add(probeTitle);

            _probeToggleBtn = new Button(ToggleProbe);
            _probeToggleBtn.style.height = 24;
            _probeToggleBtn.style.marginBottom = 5;
            probeCard.Add(_probeToggleBtn);

            _profilePopup = new PopupField<string>(new List<string>(ProfileLabels), Mathf.Clamp(s_profileIndex, 0, ProfileLabels.Length - 1));
            _profilePopup.AddToClassList("alive-no-label");
            _profilePopup.style.marginBottom = 5;
            _profilePopup.RegisterValueChangedCallback(evt =>
            {
                int idx = Array.IndexOf(ProfileLabels, evt.newValue);
                if (idx >= 0)
                {
                    s_profileIndex = idx;
                    s_probeDirty = true;
                    SceneView.RepaintAll();
                }
            });
            probeCard.Add(_profilePopup);

            var probeBtnRow = new VisualElement();
            probeBtnRow.style.flexDirection = FlexDirection.Row;
            probeBtnRow.style.marginBottom = 5;

            var runBtn = new Button(() =>
            {
                if (!s_probeEnabled) ToggleProbe();
                else
                {
                    s_probeDirty = true;
                    RunPathProbeNow();
                    SceneView.RepaintAll();
                }
            }) { text = "Probe Now" };
            runBtn.AddToClassList("alive-mini-btn");
            runBtn.style.flexGrow = 1;

            var swapBtn = new Button(() =>
            {
                var tmp = s_probeStart;
                s_probeStart = s_probeGoal;
                s_probeGoal = tmp;
                s_probeDirty = true;
                SceneView.RepaintAll();
            }) { text = "A↔B", tooltip = "Swap Start & Goal pins" };
            swapBtn.AddToClassList("alive-mini-btn");

            var resetBtn = new Button(() =>
            {
                ResetPinsToContext();
                s_probeDirty = true;
                SceneView.RepaintAll();
            }) { text = "Reset", tooltip = "Place pins inside active Nav World or Scene View" };
            resetBtn.AddToClassList("alive-mini-btn");
            resetBtn.style.marginRight = 0;

            probeBtnRow.Add(runBtn);
            probeBtnRow.Add(swapBtn);
            probeBtnRow.Add(resetBtn);
            probeCard.Add(probeBtnRow);

            _probeStatusLabel = new Label(s_lastProbeSummary);
            _probeStatusLabel.style.fontSize = 10;
            _probeStatusLabel.style.whiteSpace = WhiteSpace.Normal;
            _probeStatusLabel.style.paddingLeft = 6;
            _probeStatusLabel.style.paddingRight = 6;
            _probeStatusLabel.style.paddingTop = 4;
            _probeStatusLabel.style.paddingBottom = 4;
            _probeStatusLabel.style.borderTopLeftRadius = 4;
            _probeStatusLabel.style.borderTopRightRadius = 4;
            _probeStatusLabel.style.borderBottomLeftRadius = 4;
            _probeStatusLabel.style.borderBottomRightRadius = 4;
            _probeStatusLabel.style.backgroundColor = new Color(0.08f, 0.10f, 0.14f);
            probeCard.Add(_probeStatusLabel);

            // 1-click contextual setup when scene has no AliveNavigationWorldComponent yet!
            _missingNavBox = new VisualElement();
            _missingNavBox.style.marginTop = 5;
            _missingNavBox.style.paddingTop = 5;
            _missingNavBox.style.borderTopWidth = 1;
            _missingNavBox.style.borderTopColor = new Color(1f, 1f, 1f, 0.06f);

            var create3DBtn = new Button(() => CreateNavWorldAndProbe(is2D: false))
            {
                text = "+ Create 3D Nav World (Auto-Fit)",
                tooltip = "Creates AliveNavigationWorld_3D fitted to scene colliders with 6-DOF Surface + 3D Air + Auto-Links and immediately runs Path Probe"
            };
            create3DBtn.AddToClassList("alive-primary-btn");
            create3DBtn.style.height = 23;
            create3DBtn.style.fontSize = 10.5f;
            create3DBtn.style.marginBottom = 4;
            _missingNavBox.Add(create3DBtn);

            var secondaryCreateRow = new VisualElement();
            secondaryCreateRow.style.flexDirection = FlexDirection.Row;

            var create2DBtn = new Button(() => CreateNavWorldAndProbe(is2D: true))
            {
                text = "+ 2D Nav World",
                tooltip = "Creates AliveNavigationWorld_2D (Grid2D) fitted to scene geometry"
            };
            create2DBtn.AddToClassList("alive-mini-btn");
            create2DBtn.style.flexGrow = 1;

            var addSpiderBtn = new Button(CreateSpiderAtPinA)
            {
                text = "+ 6-DOF Spider",
                tooltip = "Spawns a ready-to-use 6-DOF Wall & Ceiling Spider agent near Start pin A"
            };
            addSpiderBtn.AddToClassList("alive-mini-btn");
            addSpiderBtn.style.flexGrow = 1;
            addSpiderBtn.style.marginRight = 0;

            secondaryCreateRow.Add(create2DBtn);
            secondaryCreateRow.Add(addSpiderBtn);
            _missingNavBox.Add(secondaryCreateRow);
            probeCard.Add(_missingNavBox);

            // Quick Rebuild / Select row when an AliveNavigationWorldComponent IS present in scene
            _navQuickToolsRow = new VisualElement();
            _navQuickToolsRow.style.flexDirection = FlexDirection.Row;
            _navQuickToolsRow.style.marginTop = 5;

            var rebuildNavBtn = new Button(() =>
            {
                var nav = FindActiveNavWorld();
                if (nav == null) return;
                nav.InitializeWorld(forceRebuildFromScene: true);
                s_probeDirty = true;
                if (s_probeEnabled) RunPathProbeNow();
                SceneView.RepaintAll();
            }) { text = "Rebuild Nav", tooltip = "Rebuild live multi-domain navigation preview from current scene colliders" };
            rebuildNavBtn.AddToClassList("alive-mini-btn");
            rebuildNavBtn.style.flexGrow = 1;

            var selectNavBtn = new Button(() =>
            {
                var nav = FindActiveNavWorld();
                if (nav != null)
                {
                    Selection.activeGameObject = nav.gameObject;
                    EditorGUIUtility.PingObject(nav.gameObject);
                }
            }) { text = "Select World", tooltip = "Select and inspect the active AliveNavigationWorldComponent" };
            selectNavBtn.AddToClassList("alive-mini-btn");
            selectNavBtn.style.flexGrow = 1;
            selectNavBtn.style.marginRight = 0;

            _navQuickToolsRow.Add(rebuildNavBtn);
            _navQuickToolsRow.Add(selectNavBtn);
            probeCard.Add(_navQuickToolsRow);

            root.Add(probeCard);

            // ===== Section 3: Studio Launchers =====
            var launchRow = new VisualElement();
            launchRow.style.flexDirection = FlexDirection.Row;

            var graphBtn = new Button(() => EditorApplication.ExecuteMenuItem("Window/Alive/Graph Studio")) { text = "Graph" };
            graphBtn.AddToClassList("alive-mini-btn");
            graphBtn.style.flexGrow = 1;
            graphBtn.style.height = 22;

            var loggerBtn = new Button(AliveVisualLoggerWindow.ShowWindow) { text = "Logger" };
            loggerBtn.AddToClassList("alive-mini-btn");
            loggerBtn.style.flexGrow = 1;
            loggerBtn.style.height = 22;

            var dbgBtn = new Button(AliveLiveDebuggerWindow.ShowWindow) { text = "Debugger" };
            dbgBtn.AddToClassList("alive-mini-btn");
            dbgBtn.style.flexGrow = 1;
            dbgBtn.style.height = 22;
            dbgBtn.style.marginRight = 0;

            launchRow.Add(graphBtn);
            launchRow.Add(loggerBtn);
            launchRow.Add(dbgBtn);
            root.Add(launchRow);

            Action syncCallback = RefreshAllUI;
            OnProbeStateChanged += syncCallback;
            root.RegisterCallback<DetachFromPanelEvent>(_ => OnProbeStateChanged -= syncCallback);
            root.schedule.Execute(RefreshAllUI).Every(600);

            RefreshAllUI();
            return root;
        }

        private static Button CreateLayerChip(string label, Color accent, Action onClick)
        {
            var btn = new Button(onClick) { text = label };
            btn.AddToClassList("alive-chip");
            btn.style.marginBottom = 4;
            btn.userData = accent;
            return btn;
        }

        private void RefreshAllUI()
        {
            RefreshLayerChips();
            RefreshProbeUI();
        }

        private void RefreshLayerChips()
        {
            var hosts = UnityEngine.Object.FindObjectsByType<AliveAgentHost>();
            var navWorlds = UnityEngine.Object.FindObjectsByType<AliveNavigationWorldComponent>();

            if (_sceneStatsLabel != null)
            {
                _sceneStatsLabel.text = $"{hosts.Length} agent{(hosts.Length == 1 ? "" : "s")} · {navWorlds.Length} nav";
            }

            SetChipActive(_badgesChip, AliveAgentSceneOverlay.ShowAgentBadges);
            SetChipActive(_gizmosChip, AliveAgentSceneOverlay.ShowInstanceGizmos);

            bool anySurf = false, anyAir = false, anyLinks = false;
            for (int i = 0; i < navWorlds.Length; i++)
            {
                if (navWorlds[i].drawSurfaceNodes) anySurf = true;
                if (navWorlds[i].drawOctreeAir) anyAir = true;
                if (navWorlds[i].drawTraversalLinks) anyLinks = true;
            }

            bool hasNav = navWorlds.Length > 0;
            _navSurfaceChip?.SetEnabled(hasNav);
            _navAirChip?.SetEnabled(hasNav);
            _navLinksChip?.SetEnabled(hasNav);
            SetChipActive(_navSurfaceChip, hasNav && anySurf);
            SetChipActive(_navAirChip, hasNav && anyAir);
            SetChipActive(_navLinksChip, hasNav && anyLinks);

            if (_missingNavBox != null)
            {
                _missingNavBox.style.display = hasNav ? DisplayStyle.None : DisplayStyle.Flex;
            }

            if (_navQuickToolsRow != null)
            {
                _navQuickToolsRow.style.display = hasNav ? DisplayStyle.Flex : DisplayStyle.None;
            }
        }

        private void CreateNavWorldAndProbe(bool is2D)
        {
            var go = new GameObject(is2D ? "AliveNavigationWorld_2D" : "AliveNavigationWorld_3D");
            var world = go.AddComponent<AliveNavigationWorldComponent>();
            world.worldBounds = ComputeAutoSceneBounds(is2D);

            if (is2D)
            {
                world.domainProviders.Clear();
                world.domainProviders.Add(new Grid2DDomainProvider());
            }
            else
            {
                world.autoLinkGenerators.Add(new JumpGapLinkGeneratorModel());
                world.autoLinkGenerators.Add(new LedgeClimbLinkGeneratorModel());
                world.autoLinkGenerators.Add(new DropDownLinkGeneratorModel());
                world.autoLinkGenerators.Add(new SurfaceToSurfaceLeapGeneratorModel());
                world.autoLinkGenerators.Add(new SurfaceAirPortalGeneratorModel());
            }

            Undo.RegisterCreatedObjectUndo(go, is2D ? "Create Alive 2D Navigation World" : "Create Alive 3D Navigation World");
            Selection.activeGameObject = go;

            world.InitializeWorld(forceRebuildFromScene: true);
            if (!s_pinsInitialized) ResetPinsToContext();
            if (!s_probeEnabled) s_probeEnabled = true;
            s_probeDirty = true;
            RunPathProbeNow();
            RefreshAllUI();
            SceneView.RepaintAll();
        }

        private static void CreateSpiderAtPinA()
        {
            AliveNavigationSceneMenus.CreateSpiderAgent();
            var go = Selection.activeGameObject;
            if (go != null)
            {
                if (!s_pinsInitialized) ResetPinsToContext();
                go.transform.position = s_probeStart + Vector3.up * 0.25f;
                EditorGUIUtility.PingObject(go);
                SceneView.RepaintAll();
            }
        }

        private static Bounds ComputeAutoSceneBounds(bool is2D)
        {
            var colliders = UnityEngine.Object.FindObjectsByType<Collider>();
            bool hasBounds = false;
            Bounds combined = new Bounds(Vector3.zero, Vector3.zero);

            for (int i = 0; i < colliders.Length; i++)
            {
                var col = colliders[i];
                if (col == null || !col.enabled || col.isTrigger) continue;
                if (col.GetComponentInParent<AliveAgentHost>() != null) continue;
                if (col.bounds.size.sqrMagnitude < 0.01f) continue;

                if (!hasBounds)
                {
                    combined = col.bounds;
                    hasBounds = true;
                }
                else
                {
                    combined.Encapsulate(col.bounds);
                }
            }

            if (!hasBounds)
            {
                Vector3 pivot = SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView.pivot : Vector3.zero;
                return is2D
                    ? new Bounds(pivot, new Vector3(30f, 20f, 2f))
                    : new Bounds(pivot + new Vector3(0f, 4f, 0f), new Vector3(30f, 12f, 30f));
            }

            Vector3 paddedSize = is2D
                ? new Vector3(Mathf.Clamp(combined.size.x + 4f, 8f, 64f), Mathf.Clamp(combined.size.y + 4f, 8f, 48f), 2f)
                : new Vector3(Mathf.Clamp(combined.size.x + 4f, 10f, 64f), Mathf.Clamp(combined.size.y + 6f, 8f, 28f), Mathf.Clamp(combined.size.z + 4f, 10f, 64f));

            Vector3 center = is2D
                ? combined.center
                : new Vector3(combined.center.x, combined.min.y + paddedSize.y * 0.5f - 0.5f, combined.center.z);

            return new Bounds(center, paddedSize);
        }

        private static void SetChipActive(Button? chip, bool active)
        {
            if (chip == null) return;
            chip.EnableInClassList("alive-chip--active", active);
            if (chip.userData is Color accent)
            {
                var c = AliveStudioStyle.HarmonizeAccent(accent);
                chip.style.borderLeftColor = active ? c : new Color(0.18f, 0.21f, 0.28f);
                chip.style.borderTopColor = active ? new Color(c.r, c.g, c.b, 0.55f) : new Color(0.18f, 0.21f, 0.28f);
                chip.style.borderRightColor = active ? new Color(c.r, c.g, c.b, 0.55f) : new Color(0.18f, 0.21f, 0.28f);
                chip.style.borderBottomColor = active ? new Color(c.r, c.g, c.b, 0.55f) : new Color(0.18f, 0.21f, 0.28f);
                chip.style.backgroundColor = active ? new Color(c.r, c.g, c.b, 0.18f) : new Color(0.11f, 0.13f, 0.18f);
                chip.style.color = active ? new Color(0.94f, 0.96f, 1f) : new Color(0.55f, 0.60f, 0.69f);
            }
        }

        private void ToggleNavWorldFlag(int which)
        {
            var navWorlds = UnityEngine.Object.FindObjectsByType<AliveNavigationWorldComponent>();
            if (navWorlds.Length == 0) return;

            bool nextState = false;
            for (int i = 0; i < navWorlds.Length; i++)
            {
                bool cur = which == 0 ? navWorlds[i].drawSurfaceNodes : (which == 1 ? navWorlds[i].drawOctreeAir : navWorlds[i].drawTraversalLinks);
                if (!cur) { nextState = true; break; }
            }

            for (int i = 0; i < navWorlds.Length; i++)
            {
                Undo.RecordObject(navWorlds[i], "Toggle Alive Nav Gizmo Layer");
                if (which == 0) navWorlds[i].drawSurfaceNodes = nextState;
                else if (which == 1) navWorlds[i].drawOctreeAir = nextState;
                else navWorlds[i].drawTraversalLinks = nextState;
                EditorUtility.SetDirty(navWorlds[i]);
            }

            RefreshLayerChips();
            SceneView.RepaintAll();
        }

        private void ToggleProbe()
        {
            s_probeEnabled = !s_probeEnabled;
            if (s_probeEnabled)
            {
                if (!s_pinsInitialized) ResetPinsToContext();
                s_probeDirty = true;
                RunPathProbeNow();
            }
            else
            {
                s_route.Clear();
                s_lastProbeSummary = "Enable to place A / B pins";
            }

            RefreshProbeUI();
            SceneView.RepaintAll();
        }

        private void RefreshProbeUI()
        {
            if (_probeToggleBtn != null)
            {
                _probeToggleBtn.text = s_probeEnabled ? "● Path Probe Active (Click to Hide)" : "Enable 3D Path Probe";
                _probeToggleBtn.EnableInClassList("alive-btn-success", s_probeEnabled);
                _probeToggleBtn.EnableInClassList("alive-secondary-btn", !s_probeEnabled);
            }

            if (_probeStatusLabel != null)
            {
                _probeStatusLabel.text = s_lastProbeSummary;
                if (!s_probeEnabled)
                {
                    _probeStatusLabel.style.color = new Color(0.56f, 0.62f, 0.72f);
                }
                else
                {
                    _probeStatusLabel.style.color = s_lastProbeSuccess
                        ? AliveStudioStyle.LiveRunning
                        : AliveStudioStyle.LiveFailed;
                }
            }
        }

        private static void ResetPinsToContext()
        {
            var nav = FindActiveNavWorld();
            if (nav != null)
            {
                var c = nav.worldBounds.center;
                float dx = Mathf.Clamp(nav.worldBounds.extents.x * 0.45f, 2f, 8f);
                float y = nav.worldBounds.min.y + 0.6f;
                s_probeStart = new Vector3(c.x - dx, y, c.z);
                s_probeGoal = new Vector3(c.x + dx, y, c.z);
            }
            else if (SceneView.lastActiveSceneView != null)
            {
                var pivot = SceneView.lastActiveSceneView.pivot;
                s_probeStart = pivot + new Vector3(-3f, 0.25f, 0f);
                s_probeGoal = pivot + new Vector3(3f, 0.25f, 0f);
            }

            s_pinsInitialized = true;
        }

        private static AliveNavigationWorldComponent? FindActiveNavWorld()
        {
            if (Selection.activeGameObject != null)
            {
                var sel = Selection.activeGameObject.GetComponentInParent<AliveNavigationWorldComponent>();
                if (sel != null) return sel;
            }

            return UnityEngine.Object.FindAnyObjectByType<AliveNavigationWorldComponent>();
        }

        private static NavigationAgentProfile BuildProbeProfile(AliveNavigationWorldComponent navWorld)
        {
            if (s_profileIndex == 4 && Selection.activeGameObject != null)
            {
                var agent = Selection.activeGameObject.GetComponentInParent<AliveSurfaceNavAgentComponent>();
                if (agent != null)
                {
                    var abs = new List<NavAbilityTag>(agent.abilities.Count);
                    for (int i = 0; i < agent.abilities.Count; i++)
                    {
                        if (agent.abilities[i] != null && agent.abilities[i].IsAssigned)
                        {
                            abs.Add(agent.abilities[i].ToAbilityTag());
                        }
                    }

                    var mods = new List<INavigationCostModifier>(agent.costModifiers.Count);
                    for (int i = 0; i < agent.costModifiers.Count; i++)
                    {
                        var m = agent.costModifiers[i]?.CreateModifier();
                        if (m != null) mods.Add(m);
                    }

                    return new NavigationAgentProfile(
                        agent.agentRadius,
                        agent.agentHeight,
                        agent.moveSpeed,
                        (agent.surfacePolicy ?? new FloorOnlyPolicyModel()).CreatePolicy(),
                        abs,
                        mods);
                }
            }

            if (s_profileIndex == 0)
            {
                return new NavigationAgentProfile(0.4f, 1.8f, 4.2f, new GravityFloorSurfacePolicy(45f));
            }

            if (s_profileIndex == 1)
            {
                // 360-degree Spider: crawls on all floors/walls/ceilings AND uses all discovered surface/leap/parkour links
                var spiderAbilities = new List<NavAbilityTag>();
                var worldLinks = navWorld.World.Links;
                for (int i = 0; i < worldLinks.Count; i++)
                {
                    var link = worldLinks[i];
                    if (link.LinkId.IndexOf("surface_air", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    var req = link.RequiredAbility;
                    if (req.IsValid && !spiderAbilities.Contains(req))
                    {
                        spiderAbilities.Add(req);
                    }
                }

                return new NavigationAgentProfile(0.35f, 0.8f, 5.2f, AnySurfaceNormalPolicy.Instance, spiderAbilities);
            }

            if (s_profileIndex == 2)
            {
                return new NavigationAgentProfile(0.45f, 0.8f, 6.0f, AirVolumeOnlyPolicy.Instance);
            }

            // Profile 3: Parkour + All discovered world Link abilities (zero hardcoded closed list!)
            var discoveredAbilities = new List<NavAbilityTag>();
            var links = navWorld.World.Links;
            for (int i = 0; i < links.Count; i++)
            {
                var req = links[i].RequiredAbility;
                if (req.IsValid && !discoveredAbilities.Contains(req))
                {
                    discoveredAbilities.Add(req);
                }
            }

            return new NavigationAgentProfile(0.4f, 1.8f, 5.0f, AnySurfaceOrVolumePolicy.Instance, discoveredAbilities);
        }

        private static void RunPathProbeNow()
        {
            s_probeDirty = false;
            s_route.Clear();

            var navWorld = FindActiveNavWorld();
            if (navWorld == null)
            {
                s_lastProbeSuccess = false;
                s_lastProbeSummary = "✕ No AliveNavigationWorld in scene";
                OnProbeStateChanged?.Invoke();
                return;
            }

            if (!navWorld.IsInitialized)
            {
                try
                {
                    navWorld.InitializeWorld(forceRebuildFromScene: false);
                }
                catch (Exception ex)
                {
                    s_lastProbeSuccess = false;
                    s_lastProbeSummary = $"✕ Nav init error: {ex.Message}";
                    OnProbeStateChanged?.Invoke();
                    return;
                }
            }

            var profile = BuildProbeProfile(navWorld);
            using var scope = new KnowledgeScope("alive_scene_probe");
            var query = new NavQueryContext(new AgentId("scene_probe"), profile, scope, new CapabilityMap(), default);

            bool ok = s_planner.TryPlanRoute(
                navWorld.World,
                s_probeStart.ToNav(),
                s_probeGoal.ToNav(),
                in query,
                s_route,
                sampleRadius: 6.5f,
                maxExpansions: 6144);

            s_lastProbeSuccess = ok && s_route.IsValid;
            if (s_lastProbeSuccess)
            {
                int linkCount = 0;
                for (int i = 0; i < s_route.SegmentCount; i++)
                {
                    if (s_route.Segments[i].IsLink) linkCount++;
                }

                Vector3 finalPos = s_route.Segments[s_route.SegmentCount - 1].TargetPose.Position.ToUnity();
                float goalGap = Vector3.Distance(finalPos, s_probeGoal);
                string linksPart = linkCount > 0 ? $" · {linkCount} link{(linkCount == 1 ? "" : "s")}" : string.Empty;
                s_lastProbeSummary = goalGap > 1.4f
                    ? $"⚠ {s_route.TotalEstimatedCost:0.0}s · {s_route.SegmentCount} segs ({goalGap:0.0}m from B)"
                    : $"✓ {s_route.TotalEstimatedCost:0.0}s · {s_route.SegmentCount} segs{linksPart}";
            }
            else
            {
                s_lastProbeSummary = $"✕ Unreachable ({ProfileLabels[Mathf.Clamp(s_profileIndex, 0, ProfileLabels.Length - 1)]})";
            }

            OnProbeStateChanged?.Invoke();
        }

        private static void OnSceneGUI(SceneView sceneView)
        {
            if (!s_probeEnabled) return;

            if (!s_pinsInitialized) ResetPinsToContext();

            EditorGUI.BeginChangeCheck();
            Vector3 newStart = Handles.PositionHandle(s_probeStart, Quaternion.identity);
            Vector3 newGoal = Handles.PositionHandle(s_probeGoal, Quaternion.identity);
            if (EditorGUI.EndChangeCheck())
            {
                s_probeStart = newStart;
                s_probeGoal = newGoal;
                s_probeDirty = true;
            }

            if (s_probeDirty)
            {
                RunPathProbeNow();
            }

            var prevZ = Handles.zTest;
            Handles.zTest = CompareFunction.Always;

            // Start & Goal markers
            Handles.color = AliveStudioStyle.LiveRunning;
            Handles.DrawSolidDisc(s_probeStart, sceneView.camera.transform.forward, 0.22f);
            Handles.Label(s_probeStart + Vector3.up * 0.55f, "A · Start", GetPinStyle());

            Handles.color = AliveStudioStyle.SelectionGold;
            Handles.DrawSolidDisc(s_probeGoal, sceneView.camera.transform.forward, 0.22f);
            Handles.Label(s_probeGoal + Vector3.up * 0.55f, "B · Goal", GetPinStyle());

            // Route segments color-coded by locomotion medium
            if (s_lastProbeSuccess && s_route.SegmentCount > 0)
            {
                Vector3 prev = s_probeStart;
                for (int i = 0; i < s_route.SegmentCount; i++)
                {
                    var seg = s_route.Segments[i];
                    Vector3 cur = seg.TargetPose.Position.ToUnity();

                    if (seg.IsLink)
                    {
                        Handles.color = AliveStudioStyle.SelectionGold;
                        Vector3 mid = (prev + cur) * 0.5f + Vector3.up * 0.65f;
                        Handles.DrawBezier(prev, cur, mid, mid, AliveStudioStyle.SelectionGold, null, 4.5f);
                        Handles.DrawSolidDisc(cur, sceneView.camera.transform.forward, 0.12f);

                        if (seg.HasPrerequisiteAnchor)
                        {
                            Vector3 prereq = seg.PrerequisiteAnchor.ToUnity();
                            Handles.color = new Color(0.95f, 0.55f, 0.30f, 0.9f);
                            Handles.DrawDottedLine(prev, prereq, 4f);
                            Handles.DrawWireDisc(prereq, Vector3.up, 0.35f);
                        }
                    }
                    else
                    {
                        Color segColor;
                        if (!seg.TargetPose.HasSurfaceNormal)
                        {
                            segColor = AliveStudioStyle.RoleFlow; // 3D volumetric air
                        }
                        else if (seg.TargetPose.Normal.Y > 0.65f)
                        {
                            segColor = AliveStudioStyle.LiveRunning; // Floor
                        }
                        else if (seg.TargetPose.Normal.Y < -0.55f)
                        {
                            segColor = new Color(0.76f, 0.44f, 0.94f); // Ceiling
                        }
                        else
                        {
                            segColor = AliveStudioStyle.RoleSense; // Wall
                        }

                        Handles.color = segColor;
                        Handles.DrawAAPolyLine(4.5f, prev, cur);

                        if (seg.TargetPose.HasSurfaceNormal)
                        {
                            Vector3 n = seg.TargetPose.Normal.ToUnity();
                            Handles.DrawAAPolyLine(2f, cur, cur + n * 0.38f);
                        }
                    }

                    prev = cur;
                }

                // Visual gap warning if snapped goal node is far from pin B
                if (Vector3.Distance(prev, s_probeGoal) > 1.4f)
                {
                    Handles.color = new Color(AliveStudioStyle.LiveStopping.r, AliveStudioStyle.LiveStopping.g, AliveStudioStyle.LiveStopping.b, 0.85f);
                    Handles.DrawDottedLine(prev, s_probeGoal, 4f);
                }
            }
            else
            {
                Handles.color = new Color(AliveStudioStyle.LiveFailed.r, AliveStudioStyle.LiveFailed.g, AliveStudioStyle.LiveFailed.b, 0.72f);
                Handles.DrawDottedLine(s_probeStart, s_probeGoal, 5f);
            }

            Handles.zTest = prevZ;
        }

        private static GUIStyle GetPinStyle()
        {
            if (s_pinLabelStyle != null) return s_pinLabelStyle;
            var bg = new Texture2D(1, 1);
            bg.SetPixel(0, 0, new Color(0.08f, 0.10f, 0.14f, 0.88f));
            bg.Apply();

            s_pinLabelStyle = new GUIStyle(EditorStyles.boldLabel)
            {
                fontSize = 10,
                alignment = TextAnchor.MiddleCenter,
                padding = new RectOffset(6, 6, 2, 2)
            };
            s_pinLabelStyle.normal.textColor = new Color(0.94f, 0.96f, 1f);
            s_pinLabelStyle.normal.background = bg;
            return s_pinLabelStyle;
        }
    }
}
