#nullable enable
using Alive.Unity.Editor;
using Alive.Unity.Navigation;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Unity.Authoring.Editor
{
    // ==================== POLYMORPHIC DRAWERS FOR OPEN NAVIGATION TYPES ====================

    [CustomPropertyDrawer(typeof(AliveNavDomainProvider), useForChildren: true)]
    public sealed class AliveNavDomainProviderDrawer : AlivePolymorphicRefDrawer<AliveNavDomainProvider>
    {
        protected override string NullLabel => "<Pick Navigation Domain>";
        protected override string TypeSuffixToStrip => "DomainProvider";
        protected override Color AccentColor => AliveStudioStyle.RoleSense;
    }

    [CustomPropertyDrawer(typeof(AliveNavLinkGeneratorModel), useForChildren: true)]
    public sealed class AliveNavLinkGeneratorDrawer : AlivePolymorphicRefDrawer<AliveNavLinkGeneratorModel>
    {
        protected override string NullLabel => "<Pick Auto-Link Generator>";
        protected override string TypeSuffixToStrip => "GeneratorModel";
        protected override Color AccentColor => AliveStudioStyle.RoleWorld;
    }

    [CustomPropertyDrawer(typeof(AliveSurfacePolicyModel), useForChildren: true)]
    public sealed class AliveSurfacePolicyDrawer : AlivePolymorphicRefDrawer<AliveSurfacePolicyModel>
    {
        protected override string NullLabel => "<Pick Surface Policy>";
        protected override string TypeSuffixToStrip => "PolicyModel";
        protected override Color AccentColor => AliveStudioStyle.RoleFlow;
    }

    [CustomPropertyDrawer(typeof(AliveNavCostModifierModel), useForChildren: true)]
    public sealed class AliveNavCostModifierDrawer : AlivePolymorphicRefDrawer<AliveNavCostModifierModel>
    {
        protected override string NullLabel => "<Pick Cost Modifier>";
        protected override string TypeSuffixToStrip => "CostModifierModel";
        protected override Color AccentColor => AliveStudioStyle.RoleGuard;
    }

    // ==================== NAVIGATION WORLD UITK INSPECTOR WITH 1-CLICK BAKE ====================

    [CustomEditor(typeof(AliveNavigationWorldComponent))]
    public sealed class AliveNavigationWorldEditor : UnityEditor.Editor
    {
        private Label? _statusPill;
        private VisualElement? _statsContainer;

        public override VisualElement CreateInspectorGUI()
        {
            var comp = (AliveNavigationWorldComponent)target;

            var root = new VisualElement();
            AliveStudioStyle.ApplyTheme(root);
            root.AddToClassList("alive-inspector-root");

            // ===== Header & Bake Action Card =====
            var headerCard = new VisualElement();
            headerCard.AddToClassList("alive-section-card");

            var titleRow = new VisualElement();
            titleRow.style.flexDirection = FlexDirection.Row;
            titleRow.style.justifyContent = Justify.SpaceBetween;
            titleRow.style.alignItems = Align.Center;
            titleRow.style.marginBottom = 6;

            var title = new Label("Multi-Domain Navigation World");
            title.AddToClassList("alive-section-title");
            title.style.marginBottom = 0;
            title.style.fontSize = 12;
            titleRow.Add(title);

            _statusPill = new Label();
            _statusPill.AddToClassList("alive-badge-pill");
            titleRow.Add(_statusPill);
            headerCard.Add(titleRow);

            var actionRow = new VisualElement();
            actionRow.style.flexDirection = FlexDirection.Row;
            actionRow.style.marginBottom = 4;

            var bakeBtn = new Button(() =>
            {
                BakeAsset(comp);
                RefreshStats(comp);
            }) { text = "Bake Into Asset" };
            bakeBtn.AddToClassList("alive-primary-btn");
            bakeBtn.style.flexGrow = 1;
            bakeBtn.style.marginRight = 4;
            bakeBtn.style.marginBottom = 0;

            var rebuildBtn = new Button(() =>
            {
                comp.InitializeWorld(forceRebuildFromScene: true);
                SceneView.RepaintAll();
                RefreshStats(comp);
            }) { text = "Rebuild Live Preview" };
            rebuildBtn.AddToClassList("alive-secondary-btn");
            rebuildBtn.style.flexGrow = 1;
            rebuildBtn.style.marginBottom = 0;

            actionRow.Add(bakeBtn);
            actionRow.Add(rebuildBtn);
            headerCard.Add(actionRow);

            _statsContainer = new VisualElement();
            _statsContainer.style.marginTop = 4;
            headerCard.Add(_statsContainer);
            root.Add(headerCard);

            // ===== World Bounds & Baked Data =====
            AddPropertyCard(root, "World Bounds & Baked Data",
                "worldBounds", "bakedDataAsset", "movingReferenceFrame", "autoInitializeOnAwake", "maxDirtyChunksPerFrame");

            // ===== Navigation Domains =====
            AddPropertyCard(root, "Navigation Domains", "domainProviders");

            // ===== Auto-Link Generators =====
            AddPropertyCard(root, "Auto-Link Generators", "autoLinkGenerators");

            // ===== Scene View Gizmos =====
            AddPropertyCard(root, "Scene View Gizmo Visualization",
                "drawBoundsGizmo", "drawSurfaceNodes", "drawOctreeAir", "draw2DGrid", "drawTraversalLinks", "maxGizmoNodes");

            root.Bind(serializedObject);
            RefreshStats(comp);
            return root;
        }

        private void AddPropertyCard(VisualElement root, string heading, params string[] propNames)
        {
            var card = new VisualElement();
            card.AddToClassList("alive-section-card");

            var title = new Label(heading);
            title.AddToClassList("alive-section-title");
            card.Add(title);

            for (int i = 0; i < propNames.Length; i++)
            {
                var p = serializedObject.FindProperty(propNames[i]);
                if (p == null) continue;
                var field = new PropertyField(p);
                field.style.marginBottom = 2;
                card.Add(field);
            }

            root.Add(card);
        }

        private void RefreshStats(AliveNavigationWorldComponent comp)
        {
            if (_statusPill == null || _statsContainer == null) return;
            _statsContainer.Clear();

            if (!comp.IsInitialized)
            {
                _statusPill.text = "NOT BUILT";
                _statusPill.style.backgroundColor = new Color(0.18f, 0.21f, 0.27f);
                _statusPill.style.color = new Color(0.64f, 0.70f, 0.80f);

                var hint = new Label("Click 'Rebuild Live Preview' to inspect 6-DOF Surface Normals, 3D SVO Air & Smart Links in Scene View, or 'Bake Into Asset' for instant scene load.");
                hint.style.fontSize = 10;
                hint.style.whiteSpace = WhiteSpace.Normal;
                hint.style.color = new Color(0.56f, 0.62f, 0.72f);
                _statsContainer.Add(hint);
                return;
            }

            var w = comp.World;
            _statusPill.text = $"READY v{w.WorldVersion}";
            _statusPill.style.backgroundColor = AliveStudioStyle.LiveRunningBg;
            _statusPill.style.color = AliveStudioStyle.LiveRunning;

            var summary = new Label($"Domains: {w.Domains.Count}   ·   Smart Traversal Links: {w.Links.Count}");
            summary.style.fontSize = 10.5f;
            summary.style.unityFontStyleAndWeight = FontStyle.Bold;
            summary.style.color = new Color(0.84f, 0.89f, 0.96f);
            summary.style.marginBottom = 4;
            _statsContainer.Add(summary);

            var activeDomains = comp.ActiveDomains;
            for (int i = 0; i < activeDomains.Count; i++)
            {
                var (provider, d) = activeDomains[i];
                var (badgeText, rawAccent, detail) = provider != null
                    ? provider.DescribeStats(d)
                    : ("DOM", AliveStudioStyle.RoleSense, $"v{d.TopologyVersion}");
                Color badgeCol = AliveStudioStyle.HarmonizeAccent(rawAccent);

                var row = new VisualElement();
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.Center;
                row.style.paddingLeft = 6;
                row.style.paddingRight = 6;
                row.style.paddingTop = 3;
                row.style.paddingBottom = 3;
                row.style.marginBottom = 2;
                row.style.backgroundColor = new Color(0.08f, 0.10f, 0.14f);
                row.style.borderTopLeftRadius = 4;
                row.style.borderTopRightRadius = 4;
                row.style.borderBottomLeftRadius = 4;
                row.style.borderBottomRightRadius = 4;

                var badge = new Label(badgeText);
                badge.AddToClassList("alive-badge-pill");
                badge.style.backgroundColor = new Color(badgeCol.r, badgeCol.g, badgeCol.b, 0.18f);
                badge.style.color = badgeCol;
                badge.style.marginRight = 6;
                row.Add(badge);

                var idLbl = new Label(d.Id.ToString());
                idLbl.style.fontSize = 10.5f;
                idLbl.style.unityFontStyleAndWeight = FontStyle.Bold;
                idLbl.style.color = new Color(0.88f, 0.92f, 0.98f);
                idLbl.style.marginRight = 6;
                row.Add(idLbl);

                var detLbl = new Label(detail);
                detLbl.style.fontSize = 10;
                detLbl.style.color = new Color(0.62f, 0.68f, 0.78f);
                detLbl.style.flexShrink = 1;
                row.Add(detLbl);

                _statsContainer.Add(row);
            }
        }

        private static void BakeAsset(AliveNavigationWorldComponent comp)
        {
            var asset = comp.bakedDataAsset;
            if (asset == null)
            {
                string path = EditorUtility.SaveFilePanelInProject(
                    "Save Alive Navigation World Data",
                    $"{comp.gameObject.name}_NavData",
                    "asset",
                    "Choose where to save the baked multi-domain navigation data asset.");
                if (string.IsNullOrEmpty(path)) return;

                asset = ScriptableObject.CreateInstance<AliveNavWorldDataAsset>();
                AssetDatabase.CreateAsset(asset, path);
                comp.bakedDataAsset = asset;
                EditorUtility.SetDirty(comp);
            }

            comp.BakeIntoAsset(asset);
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
            SceneView.RepaintAll();
            Debug.Log($"[Alive.Navigation] Baked {comp.World.Domains.Count} domain(s) and {comp.World.Links.Count} link(s) into '{AssetDatabase.GetAssetPath(asset)}'.");
        }
    }

    // ==================== QUICK SCENE CREATION MENUS ====================

    public static class AliveNavigationSceneMenus
    {
        [MenuItem("GameObject/Alive/Navigation World (3D)", false, 30)]
        public static void Create3DNavigationWorld()
        {
            var go = new GameObject("AliveNavigationWorld_3D");
            var world = go.AddComponent<AliveNavigationWorldComponent>();
            world.autoLinkGenerators.Add(new JumpGapLinkGeneratorModel());
            world.autoLinkGenerators.Add(new LedgeClimbLinkGeneratorModel());
            world.autoLinkGenerators.Add(new DropDownLinkGeneratorModel());
            world.autoLinkGenerators.Add(new SurfaceToSurfaceLeapGeneratorModel());
            world.autoLinkGenerators.Add(new SurfaceAirPortalGeneratorModel());
            Undo.RegisterCreatedObjectUndo(go, "Create Alive 3D Navigation World");
            Selection.activeGameObject = go;
        }

        [MenuItem("GameObject/Alive/Navigation World (2D)", false, 31)]
        public static void Create2DNavigationWorld()
        {
            var go = new GameObject("AliveNavigationWorld_2D");
            var world = go.AddComponent<AliveNavigationWorldComponent>();
            world.worldBounds = new Bounds(Vector3.zero, new Vector3(30f, 20f, 2f));
            world.domainProviders.Clear();
            world.domainProviders.Add(new Grid2DDomainProvider());
            Undo.RegisterCreatedObjectUndo(go, "Create Alive 2D Navigation World");
            Selection.activeGameObject = go;
        }

        [MenuItem("GameObject/Alive/6-DOF Spider Agent", false, 13)]
        public static void CreateSpiderAgent()
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = "AliveSpiderAgent";
            go.transform.localScale = new Vector3(0.75f, 0.45f, 0.9f);
            go.AddComponent<AliveAgentHost>();
            var motor = go.AddComponent<AliveSurfaceNavAgentComponent>();
            motor.agentRadius = 0.35f;
            motor.moveSpeed = 5.2f;
            motor.surfacePolicy = new AllSurfacesSpiderPolicyModel();
            motor.orientToSurfaceNormal = true;
            Undo.RegisterCreatedObjectUndo(go, "Create Alive Spider Agent");
            Selection.activeGameObject = go;
        }

        [MenuItem("GameObject/Alive/3D Flying Drone Agent", false, 14)]
        public static void CreateFlyingDroneAgent()
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = "AliveFlyingDrone";
            go.transform.localScale = new Vector3(0.65f, 0.35f, 0.65f);
            go.transform.position = new Vector3(0f, 4f, 0f);
            go.AddComponent<AliveAgentHost>();
            var motor = go.AddComponent<AliveSurfaceNavAgentComponent>();
            motor.agentRadius = 0.45f;
            motor.moveSpeed = 6.0f;
            motor.surfacePolicy = new AirVolumeOnlyPolicyModel();
            motor.orientToSurfaceNormal = false;
            Undo.RegisterCreatedObjectUndo(go, "Create Alive Flying Drone Agent");
            Selection.activeGameObject = go;
        }
    }
}
