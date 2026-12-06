#nullable enable
using System.Collections.Generic;
using System.IO;
using Alive.Unity;
using Alive.Unity.Authoring;
using Alive.Unity.Navigation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Alive.Samples.VerticalNavigationLab.Editor
{
    /// <summary>
    /// One-click generator for both:
    /// 1) VerticalNavigationLab.unity (3D: 6-DOF Wall/Ceiling Spider, 3D SVO Flying Drone, Parkour Runner,
    ///    and Tactical Human dynamically choosing between Elevator with Remote Button &amp; Live ETA vs Stairs vs Destructible Wall!)
    /// 2) Flying2DNavigationLab.unity (2D Physics2D Grid flying/top-down maze demo!)
    /// </summary>
    public static class VerticalNavigationLabBuilder
    {
        private const string Folder = "Assets/Samples/VerticalNavigationLab";

        [MenuItem("Tools/Alive/Samples/Vertical Navigation Lab (3D)", false, 102)]
        public static void SetupVerticalLab3D()
        {
            Directory.CreateDirectory(Path.Combine(Application.dataPath, "Samples/VerticalNavigationLab"));
            AssetDatabase.Refresh();

            // 1. Zero-string Key Library
            string libPath = $"{Folder}/VerticalNavKeyLibrary.asset";
            var lib = AssetDatabase.LoadAssetAtPath<AliveKeyLibraryAsset>(libPath);
            if (lib == null)
            {
                lib = ScriptableObject.CreateInstance<AliveKeyLibraryAsset>();
                lib.DomainName = "VerticalNavLab";
                AssetDatabase.CreateAsset(lib, libPath);
            }

            var kGoal = FindOrAdd(lib, "Goal Position", Vector3FactRef.TypeId, "Navigation");
            var kStealth = FindOrAdd(lib, "Is Stealth Mode", BoolFactRef.TypeId, "Navigation");
            var kSpiderLeapRange = FindOrAdd(lib, "Spider Jump Range", FloatFactRef.TypeId, "Navigation");
            var kAbilityElevator = FindOrAdd(lib, "Use Elevator", NavAbilityTagRef.TypeId, "Abilities", "nav.elevator");
            var kAbilityJump = FindOrAdd(lib, "Parkour Jump", NavAbilityTagRef.TypeId, "Abilities", "nav.parkour.jump");
            var kAbilityClimb = FindOrAdd(lib, "Parkour Climb", NavAbilityTagRef.TypeId, "Abilities", "nav.parkour.climb");
            var kAbilitySpiderLeap = FindOrAdd(lib, "Spider 3D Leap", NavAbilityTagRef.TypeId, "Abilities", "nav.spider.leap");
            var kAbilityBreach = FindOrAdd(lib, "Breach Wall", NavAbilityTagRef.TypeId, "Abilities", "nav.breach");
            var kAbilityFly = FindOrAdd(lib, "3D Flight", NavAbilityTagRef.TypeId, "Abilities", "nav.fly");
            EditorUtility.SetDirty(lib);

            // 2. Reusable Blueprints (100% Zero-Code!)
            var goalNavBp = CreateOrLoadBlueprint($"{Folder}/GoalNavigatorBlueprint.asset", BuildGoalNavigatorRoot(lib, kGoal));
            var wander3DBp = CreateOrLoadBlueprint($"{Folder}/MultiDomainWanderBlueprint.asset", BuildWanderRoot(lib, kGoal, is2D: false));

            // 3. New Scene
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            if (Camera.main != null)
            {
                Camera.main.transform.position = new Vector3(0f, 11f, -20f);
                Camera.main.transform.LookAt(new Vector3(0f, 3.5f, 0f));
            }

            var schedulerGo = new GameObject("AliveScheduler");
            var scheduler = schedulerGo.AddComponent<AliveSchedulerBehaviour>();

            // 4. Vertical Lab Architecture (2 Floors + Ramp/Stairs + Parkour Gap + Ceiling Bridge + Fragile Wall)
            var envRoot = new GameObject("Environment");
            CreateBlock(envRoot.transform, "Floor1_Base", new Vector3(0f, -0.5f, 0f), new Vector3(24f, 1f, 20f), new Color(0.24f, 0.27f, 0.31f));
            CreateBlock(envRoot.transform, "Floor2_Deck", new Vector3(0f, 4.0f, 5.5f), new Vector3(18f, 0.6f, 8f), new Color(0.30f, 0.36f, 0.42f));

            // Climbable wall, twin leap columns, and ceiling bridge for 360-degree Spider!
            CreateBlock(envRoot.transform, "Spider_WestWall", new Vector3(-11.5f, 4.0f, 0f), new Vector3(1f, 8f, 18f), new Color(0.22f, 0.34f, 0.42f));
            CreateBlock(envRoot.transform, "Spider_CeilingBridge", new Vector3(-3f, 8.0f, 0f), new Vector3(17f, 0.6f, 6f), new Color(0.36f, 0.24f, 0.44f));
            CreateBlock(envRoot.transform, "Spider_PillarA", new Vector3(-7.2f, 3.5f, 3.8f), new Vector3(1.6f, 7f, 1.6f), new Color(0.32f, 0.26f, 0.48f));
            CreateBlock(envRoot.transform, "Spider_PillarB", new Vector3(-2.6f, 3.5f, 3.8f), new Vector3(1.6f, 7f, 1.6f), new Color(0.32f, 0.26f, 0.48f));

            // Long stair ramp connecting Floor 1 -> Floor 2 (slower than fast elevator, faster than delayed elevator!)
            var ramp = CreateBlock(envRoot.transform, "Stairs_LongRamp", new Vector3(9.5f, 2.0f, -0.5f), new Vector3(3.0f, 0.5f, 11.5f), new Color(0.42f, 0.38f, 0.30f));
            ramp.transform.rotation = Quaternion.Euler(-22f, 0f, 0f);

            // Parkour islands & ledge step
            CreateBlock(envRoot.transform, "Parkour_LedgeStep", new Vector3(-6.5f, 1.0f, -5.0f), new Vector3(3.5f, 2.0f, 3.5f), new Color(0.35f, 0.48f, 0.36f));
            CreateBlock(envRoot.transform, "Parkour_JumpPlatform", new Vector3(-1.5f, 1.0f, -5.0f), new Vector3(3.2f, 2.0f, 3.5f), new Color(0.35f, 0.48f, 0.36f));

            // Central divider wall with Destructible Barrier breach shortcut
            CreateBlock(envRoot.transform, "Divider_Left", new Vector3(-4.0f, 1.5f, 0.5f), new Vector3(6f, 3f, 0.8f), new Color(0.32f, 0.32f, 0.36f));
            CreateBlock(envRoot.transform, "Divider_Right", new Vector3(4.5f, 1.5f, 0.5f), new Vector3(5f, 3f, 0.8f), new Color(0.32f, 0.32f, 0.36f));

            // 5. Navigation World (3D Surface Voxel + 3D SVO Air + Auto-Parkour + Surface<->Air Portals!)
            var navGo = new GameObject("AliveNavigationWorld");
            var navWorld = navGo.AddComponent<AliveNavigationWorldComponent>();
            navWorld.worldBounds = new Bounds(new Vector3(0f, 4.5f, 0f), new Vector3(26f, 11f, 22f));
            navWorld.domainProviders.Clear();
            navWorld.domainProviders.Add(new SurfaceVoxelDomainProvider { cellSize = 1.0f, chunkCells = 8, allowWallAndCeiling = true });
            navWorld.domainProviders.Add(new VolumetricOctreeDomainProvider { chunkSize = 8f, maxDepth = 3 });
            navWorld.autoLinkGenerators.Clear();

            var jumpGen = new JumpGapLinkGeneratorModel();
            jumpGen.requiredAbility.SetLibraryEntry(lib, kAbilityJump);
            var climbGen = new LedgeClimbLinkGeneratorModel();
            climbGen.requiredAbility.SetLibraryEntry(lib, kAbilityClimb);
            var spiderLeapGen = new SurfaceToSurfaceLeapGeneratorModel { minLeapDistance = 2.0f, maxLeapDistance = 7.5f };
            spiderLeapGen.requiredAbility.SetLibraryEntry(lib, kAbilitySpiderLeap);
            var airGen = new SurfaceAirPortalGeneratorModel();
            airGen.requiredAbility.SetLibraryEntry(lib, kAbilityFly);

            navWorld.autoLinkGenerators.Add(jumpGen);
            navWorld.autoLinkGenerators.Add(climbGen);
            navWorld.autoLinkGenerators.Add(spiderLeapGen);
            navWorld.autoLinkGenerators.Add(new DropDownLinkGeneratorModel());
            navWorld.autoLinkGenerators.Add(airGen);

            // 6. Smart Prefab A: Destructible Barrier
            var barrierGo = new GameObject("FragileWall_Shortcut");
            barrierGo.transform.position = new Vector3(0.5f, 1.5f, 0.5f);
            var barrierMesh = CreateBlock(barrierGo.transform, "CrackedConcrete", Vector3.zero, new Vector3(3.0f, 3.0f, 0.7f), new Color(0.86f, 0.38f, 0.24f));
            var sideA = CreateAnchor(barrierGo.transform, "SideA", new Vector3(0f, -1.2f, -1.6f));
            var sideB = CreateAnchor(barrierGo.transform, "SideB", new Vector3(0f, -1.2f, 1.6f));
            var barrier = barrierGo.AddComponent<AliveDestructibleBarrierComponent>();
            barrier.navigationWorld = navWorld;
            barrier.barrierVisualAndCollider = barrierMesh;
            barrier.sideAPoint = sideA;
            barrier.sideBPoint = sideB;
            barrier.requiredAbility.SetLibraryEntry(lib, kAbilityBreach);

            // 7. Smart Prefab B: Multi-Floor Elevator with Remote Call Button & Power Breaker
            var elevatorGo = new GameObject("SmartElevator");
            elevatorGo.transform.position = new Vector3(2.5f, 0f, 2.0f);
            var cabin = CreateBlock(elevatorGo.transform, "ElevatorCabin", new Vector3(0f, 0.1f, 0f), new Vector3(2.2f, 0.25f, 2.2f), new Color(0.95f, 0.78f, 0.22f));
            var stop1Landing = CreateAnchor(elevatorGo.transform, "Floor1_Landing", new Vector3(0f, 0.2f, -1.8f));
            var stop1Cabin = CreateAnchor(elevatorGo.transform, "Floor1_CabinStop", new Vector3(0f, 0.15f, 0f));
            var stop1Button = CreateAnchor(elevatorGo.transform, "Floor1_RemoteCallButton", new Vector3(-2.6f, 0.2f, -2.0f));
            CreateBlock(stop1Button, "ButtonPillar", new Vector3(0f, 0.6f, 0f), new Vector3(0.35f, 1.2f, 0.35f), new Color(0.2f, 0.9f, 0.4f));

            var stop2Landing = CreateAnchor(elevatorGo.transform, "Floor2_Landing", new Vector3(0f, 4.4f, 1.8f));
            var stop2Cabin = CreateAnchor(elevatorGo.transform, "Floor2_CabinStop", new Vector3(0f, 4.35f, 0f));
            var stop2Button = CreateAnchor(elevatorGo.transform, "Floor2_RemoteCallButton", new Vector3(-2.4f, 4.4f, 2.0f));
            CreateBlock(stop2Button, "ButtonPillar2", new Vector3(0f, 0.6f, 0f), new Vector3(0.35f, 1.2f, 0.35f), new Color(0.2f, 0.9f, 0.4f));

            var powerBreaker = CreateAnchor(envRoot.transform, "PowerBreakerSwitch", new Vector3(-5.5f, 0.2f, -1.8f));
            CreateBlock(powerBreaker, "BreakerBox", new Vector3(0f, 0.8f, 0f), new Vector3(0.5f, 1.4f, 0.4f), new Color(1f, 0.88f, 0.2f));

            var elevator = elevatorGo.AddComponent<AliveElevatorComponent>();
            elevator.navigationWorld = navWorld;
            elevator.cabinTransform = cabin.transform;
            elevator.powerBreakerHint = powerBreaker;
            elevator.requiredAbility.SetLibraryEntry(lib, kAbilityElevator);
            elevator.stops.Add(new ElevatorFloorStop { floorName = "Floor 1", landingPoint = stop1Landing, cabinStopPoint = stop1Cabin, remoteCallButtonPoint = stop1Button });
            elevator.stops.Add(new ElevatorFloorStop { floorName = "Floor 2", landingPoint = stop2Landing, cabinStopPoint = stop2Cabin, remoteCallButtonPoint = stop2Button });

            var goalF1 = CreateAnchor(envRoot.transform, "Goal_Floor1", new Vector3(0f, 0.2f, -7.5f));
            var goalF2 = CreateAnchor(envRoot.transform, "Goal_Floor2", new Vector3(0f, 4.4f, 7.5f));

            // 8. Bake Navigation World into Compact Asset
            string bakedPath = $"{Folder}/VerticalNavLab_NavData.asset";
            var bakedAsset = AssetDatabase.LoadAssetAtPath<AliveNavWorldDataAsset>(bakedPath);
            if (bakedAsset == null)
            {
                bakedAsset = ScriptableObject.CreateInstance<AliveNavWorldDataAsset>();
                AssetDatabase.CreateAsset(bakedAsset, bakedPath);
            }

            navWorld.bakedDataAsset = bakedAsset;
            navWorld.BakeIntoAsset(bakedAsset);
            EditorUtility.SetDirty(bakedAsset);

            // 9. Spawn 4 Contrasting Agents!
            var human = SpawnAgent("Human_Tactician", new Vector3(0f, 0.5f, -7.5f), new Color(0.25f, 0.65f, 1f),
                goalNavBp, scheduler, navWorld, new FloorOnlyPolicyModel(), new[] { (lib, kAbilityElevator), (lib, kAbilityBreach) });
            var stealthMod = new BoolFactAbilityPenaltyModifierModel { costMultiplier = 12f };
            stealthMod.conditionFact.SetLibraryEntry(lib, kStealth);
            stealthMod.affectedAbility.SetLibraryEntry(lib, kAbilityBreach);
            human.GetComponent<AliveSurfaceNavAgentComponent>().costModifiers.Add(stealthMod);
            var precond = human.gameObject.AddComponent<AliveWorldPreconditionResolverComponent>();
            precond.switches.Add(new WorldPreconditionSwitchEntry { preconditionId = "elevator.power", switchLocation = powerBreaker, elevatorToPower = elevator });
            var initGoal = new Vector3FactBinding { value = goalF2.position };
            initGoal.key.SetLibraryEntry(lib, kGoal);
            human.InitialFacts.Add(initGoal);

            var spider = SpawnAgent("Spider_6DOF_WallCeiling", new Vector3(-9.5f, 0.4f, 0f), new Color(0.88f, 0.25f, 0.95f),
                wander3DBp, scheduler, navWorld, new AllSurfacesSpiderPolicyModel(), new[] { (lib, kAbilitySpiderLeap) });
            spider.transform.localScale = new Vector3(0.75f, 0.4f, 0.95f);
            var spiderRangeMod = new AbilityLinkRangeModifierModel { maxDistance = 7.5f };
            spiderRangeMod.affectedAbility.SetLibraryEntry(lib, kAbilitySpiderLeap);
            spiderRangeMod.optionalDynamicRangeFact.SetLibraryEntry(lib, kSpiderLeapRange);
            spider.GetComponent<AliveSurfaceNavAgentComponent>().costModifiers.Add(spiderRangeMod);
            var initRange = new FloatFactBinding { value = 7.5f };
            initRange.key.SetLibraryEntry(lib, kSpiderLeapRange);
            spider.InitialFacts.Add(initRange);

            var parkour = SpawnAgent("Runner_Parkour", new Vector3(-6.5f, 2.3f, -5.0f), new Color(0.25f, 0.95f, 0.45f),
                wander3DBp, scheduler, navWorld, new FloorOnlyPolicyModel(), new[] { (lib, kAbilityJump), (lib, kAbilityClimb) });

            var drone = SpawnAgent("Drone_3D_AirSVO", new Vector3(0f, 6.2f, -3f), new Color(0.25f, 0.92f, 1.0f),
                wander3DBp, scheduler, navWorld, new AirVolumeOnlyPolicyModel(), new[] { (lib, kAbilityFly) });
            drone.transform.localScale = new Vector3(0.7f, 0.35f, 0.7f);

            // 10. Interactive HUD Controller
            var hudGo = new GameObject("VerticalLabController");
            var ctrl = hudGo.AddComponent<VerticalNavigationLabController>();
            ctrl.navWorld = navWorld;
            ctrl.elevator = elevator;
            ctrl.destructibleBarrier = barrier;
            ctrl.humanAgent = human;
            ctrl.spiderAgent = spider;
            ctrl.parkourAgent = parkour;
            ctrl.droneAgent = drone;
            ctrl.goalFact.SetLibraryEntry(lib, kGoal);
            ctrl.stealthFact.SetLibraryEntry(lib, kStealth);
            ctrl.spiderJumpRangeFact.SetLibraryEntry(lib, kSpiderLeapRange);
            ctrl.floor1GoalPoint = goalF1;
            ctrl.floor2GoalPoint = goalF2;

            string scenePath = $"{Folder}/VerticalNavigationLab.unity";
            EditorSceneManager.SaveScene(scene, scenePath);
            AssetDatabase.SaveAssets();
            Debug.Log($"[Alive.Navigation] VerticalNavigationLab ready at '{scenePath}'! Domains={navWorld.World.Domains.Count}, Links={navWorld.World.Links.Count}. Press Play to test Spider, 3D Drone, Parkour, Elevator ETA & Destructible Wall!");
        }

        [MenuItem("Tools/Alive/Samples/2D Flying Navigation Lab", false, 103)]
        public static void SetupFlying2DMiniLab()
        {
            Directory.CreateDirectory(Path.Combine(Application.dataPath, "Samples/VerticalNavigationLab"));
            AssetDatabase.Refresh();

            string libPath = $"{Folder}/VerticalNavKeyLibrary.asset";
            var lib = AssetDatabase.LoadAssetAtPath<AliveKeyLibraryAsset>(libPath);
            if (lib == null)
            {
                lib = ScriptableObject.CreateInstance<AliveKeyLibraryAsset>();
                lib.DomainName = "VerticalNavLab";
                AssetDatabase.CreateAsset(lib, libPath);
            }

            var kGoal = FindOrAdd(lib, "Goal Position", Vector3FactRef.TypeId, "Navigation");
            var wander2DBp = CreateOrLoadBlueprint($"{Folder}/Flying2DWanderBlueprint.asset", BuildWanderRoot(lib, kGoal, is2D: true));

            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            if (Camera.main != null)
            {
                Camera.main.orthographic = true;
                Camera.main.orthographicSize = 9f;
                Camera.main.transform.position = new Vector3(0f, 0f, -15f);
            }

            var scheduler = new GameObject("AliveScheduler").AddComponent<AliveSchedulerBehaviour>();

            // 2D Walls (BoxCollider2D maze)
            Create2DWall("Border_Bottom", new Vector2(0f, -7.5f), new Vector2(22f, 1f));
            Create2DWall("Border_Top", new Vector2(0f, 7.5f), new Vector2(22f, 1f));
            Create2DWall("Border_Left", new Vector2(-10.5f, 0f), new Vector2(1f, 16f));
            Create2DWall("Border_Right", new Vector2(10.5f, 0f), new Vector2(1f, 16f));
            Create2DWall("Obstacle_WallA", new Vector2(-3.5f, 1.5f), new Vector2(1.2f, 8f));
            Create2DWall("Obstacle_WallB", new Vector2(3.5f, -1.5f), new Vector2(1.2f, 8f));

            var navGo = new GameObject("AliveNavigationWorld_2D");
            var navWorld = navGo.AddComponent<AliveNavigationWorldComponent>();
            navWorld.worldBounds = new Bounds(Vector3.zero, new Vector3(22f, 16f, 2f));
            navWorld.domainProviders.Clear();
            navWorld.domainProviders.Add(new Grid2DDomainProvider { cellSize = 0.75f, emitAsVolumetricAir = true });
            navWorld.autoLinkGenerators.Clear();
            navWorld.InitializeWorld(forceRebuildFromScene: true);

            var flyerGo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            flyerGo.name = "Flying2D_Bat";
            Object.DestroyImmediate(flyerGo.GetComponent<Collider>());
            flyerGo.transform.position = new Vector3(-7f, 0f, 0f);
            flyerGo.transform.localScale = new Vector3(0.75f, 0.75f, 0.25f);
            SetColor(flyerGo, new Color(0.95f, 0.45f, 0.25f));

            var host = flyerGo.AddComponent<AliveAgentHost>();
            host.BlueprintAsset = wander2DBp;
            var so = new SerializedObject(host);
            so.FindProperty("scheduler").objectReferenceValue = scheduler;
            so.ApplyModifiedPropertiesWithoutUndo();

            var motor = flyerGo.AddComponent<AliveSurfaceNavAgentComponent>();
            motor.navigationWorld = navWorld;
            motor.surfacePolicy = new AirVolumeOnlyPolicyModel();
            motor.constrain2DXY = true;
            motor.moveSpeed = 5.5f;

            string scenePath = $"{Folder}/Flying2DNavigationLab.unity";
            EditorSceneManager.SaveScene(scene, scenePath);
            AssetDatabase.SaveAssets();
            Debug.Log($"[Alive.Navigation] 2D Flying Navigation Mini-Lab ready at '{scenePath}'! Press Play to watch 2D flyer weave through Physics2D obstacles.");
        }

        private static ActivityNodeModel BuildGoalNavigatorRoot(AliveKeyLibraryAsset lib, AliveKeyEntry goalEntry)
        {
            var nav = new NavigateToFactNodeModel { RawNodeId = "navigate_multi_domain", completeOnArrival = false, arrivalRadius = 0.65f };
            nav.destinationFact.SetLibraryEntry(lib, goalEntry);
            return new RepeatForeverNodeModel { RawNodeId = "goal_loop", Child = nav };
        }

        private static ActivityNodeModel BuildWanderRoot(AliveKeyLibraryAsset lib, AliveKeyEntry goalEntry, bool is2D)
        {
            var sample = new SampleNavDomainPointNodeModel
            {
                RawNodeId = "sample_domain_pt",
                minRadius = 4f,
                maxRadius = 11f,
                verticalSpan = is2D ? 0f : 5f,
                sample2DXY = is2D
            };
            sample.outputPointFact.SetLibraryEntry(lib, goalEntry);

            var nav = new NavigateToFactNodeModel { RawNodeId = "navigate_to_sample", completeOnArrival = true, arrivalRadius = 0.75f };
            nav.destinationFact.SetLibraryEntry(lib, goalEntry);

            var seq = new SequenceNodeModel { RawNodeId = "wander_seq" };
            seq.Children.Add(sample);
            seq.Children.Add(nav);
            seq.Children.Add(new DelayNodeModel { RawNodeId = "pause_at_point" });

            return new RepeatForeverNodeModel { RawNodeId = "wander_loop", Child = seq };
        }

        private static AliveAgentHost SpawnAgent(
            string name,
            Vector3 pos,
            Color color,
            AliveBlueprintAsset bp,
            AliveSchedulerBehaviour scheduler,
            AliveNavigationWorldComponent navWorld,
            AliveSurfacePolicyModel policy,
            (AliveKeyLibraryAsset Lib, AliveKeyEntry Entry)[] abilities)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            go.name = name;
            go.transform.position = pos;
            go.transform.localScale = new Vector3(0.7f, 0.75f, 0.7f);
            Object.DestroyImmediate(go.GetComponent<Collider>());
            SetColor(go, color);

            var host = go.AddComponent<AliveAgentHost>();
            host.BlueprintAsset = bp;
            var so = new SerializedObject(host);
            so.FindProperty("scheduler").objectReferenceValue = scheduler;
            so.ApplyModifiedPropertiesWithoutUndo();

            var motor = go.AddComponent<AliveSurfaceNavAgentComponent>();
            motor.navigationWorld = navWorld;
            motor.surfacePolicy = policy;
            motor.agentRadius = 0.35f;
            motor.moveSpeed = 4.8f;

            for (int i = 0; i < abilities.Length; i++)
            {
                var ab = new NavAbilityTagRef();
                ab.SetLibraryEntry(abilities[i].Lib, abilities[i].Entry);
                motor.abilities.Add(ab);
            }

            return host;
        }

        private static AliveBlueprintAsset CreateOrLoadBlueprint(string path, ActivityNodeModel root)
        {
            var bp = AssetDatabase.LoadAssetAtPath<AliveBlueprintAsset>(path);
            if (bp == null)
            {
                bp = ScriptableObject.CreateInstance<AliveBlueprintAsset>();
                AssetDatabase.CreateAsset(bp, path);
            }

            bp.RootNode = root;
            EditorUtility.SetDirty(bp);
            return bp;
        }

        private static AliveKeyEntry FindOrAdd(AliveKeyLibraryAsset lib, string displayName, string typeId, string group, string? explicitId = null)
        {
            for (int i = 0; i < lib.Entries.Count; i++)
            {
                if (lib.Entries[i].DisplayName == displayName && lib.Entries[i].KeyTypeId == typeId) return lib.Entries[i];
            }

            return lib.AddEntry(displayName, typeId, group, string.Empty, Alive.Core.FactPersistence.Transient, explicitId);
        }

        private static GameObject CreateBlock(Transform parent, string name, Vector3 localPos, Vector3 scale, Color color)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = scale;
            SetColor(go, color);
            return go;
        }

        private static void Create2DWall(string name, Vector2 pos, Vector2 size)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            Object.DestroyImmediate(go.GetComponent<Collider>());
            go.transform.position = new Vector3(pos.x, pos.y, 0f);
            go.transform.localScale = new Vector3(size.x, size.y, 0.4f);
            go.AddComponent<BoxCollider2D>();
            SetColor(go, new Color(0.28f, 0.33f, 0.40f));
        }

        private static Transform CreateAnchor(Transform parent, string name, Vector3 localPos)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            return go.transform;
        }

        private static void SetColor(GameObject go, Color c)
        {
            var rend = go.GetComponent<Renderer>();
            if (rend == null) return;
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            if (shader == null) return;
            var mat = new Material(shader) { color = c };
            rend.sharedMaterial = mat;
        }
    }
}
