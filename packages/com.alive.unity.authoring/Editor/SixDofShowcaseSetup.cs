#nullable enable
using System.IO;
using Alive.Core;
using Alive.Unity;
using Alive.Unity.Authoring;
using Alive.Unity.Navigation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Alive.Unity.Authoring.Editor
{
    /// <summary>
    /// Built-in 1-click generator for the clean 6-DOF Spider &amp; 3D Flying Drone Showcase scene:
    /// showcases SurfaceVoxelNavDomain (360-degree wall/ceiling crawling + floating platforms +
    /// O(N*K) Surface-to-Surface Leap links), VolumetricOctreeNavDomain (3D SVO flight with sub-cell
    /// goal precision), AbilityLinkRangeModifierModel (live Jump Range &amp; Stunned facts), and
    /// reusable SubBlueprintNodeModel authoring — Project Validator clean.
    /// </summary>
    public static class SixDofShowcaseSetup
    {
        private const string RootFolder = "Assets/Samples/SixDofShowcase";
        private const string MatFolder = "Assets/Samples/SixDofShowcase/Materials";

        [MenuItem("Tools/Alive/Samples/6-DOF Spider & Drone Showcase", false, 100)]
        public static void CreateShowcaseScene()
        {
            Directory.CreateDirectory(Path.Combine(Application.dataPath, "Samples/SixDofShowcase/Materials"));
            AssetDatabase.Refresh();

            // 1. Persistent URP/Standard Materials (zero missing-material warnings on scene reload)
            var matFloor = GetOrCreateMaterial("Mat_ArenaFloor", new Color(0.16f, 0.19f, 0.24f));
            var matPillar = GetOrCreateMaterial("Mat_ClimbPillar", new Color(0.24f, 0.30f, 0.40f));
            var matFloatBlock = GetOrCreateMaterial("Mat_FloatingPlatform", new Color(0.34f, 0.26f, 0.48f));
            var matCeiling = GetOrCreateMaterial("Mat_CeilingArch", new Color(0.20f, 0.34f, 0.44f));
            var matBarrier = GetOrCreateMaterial("Mat_AirBarrier", new Color(0.46f, 0.28f, 0.24f));
            var matSpider = GetOrCreateMaterial("Mat_SpiderBody", new Color(0.84f, 0.28f, 0.96f));
            var matSpiderEye = GetOrCreateMaterial("Mat_SpiderEyes", new Color(0.22f, 0.96f, 0.84f));
            var matDrone = GetOrCreateMaterial("Mat_DroneBody", new Color(0.20f, 0.86f, 1.00f));
            var matDroneRing = GetOrCreateMaterial("Mat_DroneRotor", new Color(0.98f, 0.78f, 0.24f));

            // 2. Zero-String Key Library with unique stable IDs
            string libPath = $"{RootFolder}/SixDofShowcaseKeyLibrary.asset";
            var lib = AssetDatabase.LoadAssetAtPath<AliveKeyLibraryAsset>(libPath);
            if (lib == null)
            {
                lib = ScriptableObject.CreateInstance<AliveKeyLibraryAsset>();
                lib.DomainName = "SixDofShowcase";
                AssetDatabase.CreateAsset(lib, libPath);
            }

            var kGoalPos = FindOrAdd(lib, "Showcase Goal Position", Vector3FactRef.TypeId, "Navigation", "sixdof.goal_pos");
            var kLeapRange = FindOrAdd(lib, "Spider Leap Range", FloatFactRef.TypeId, "Abilities", "sixdof.spider_leap_range");
            var kIsStunned = FindOrAdd(lib, "Spider Is Stunned", BoolFactRef.TypeId, "State", "sixdof.is_stunned");
            var kAbLeap = FindOrAdd(lib, "Spider 3D Leap", NavAbilityTagRef.TypeId, "Abilities", "sixdof.ability.spider_leap");
            var kAbClimb = FindOrAdd(lib, "Ledge Climb", NavAbilityTagRef.TypeId, "Abilities", "sixdof.ability.ledge_climb");
            var kAbJump = FindOrAdd(lib, "Parkour Jump", NavAbilityTagRef.TypeId, "Abilities", "sixdof.ability.parkour_jump");
            var kAbFly = FindOrAdd(lib, "3D SVO Flight", NavAbilityTagRef.TypeId, "Abilities", "sixdof.ability.fly");
            EditorUtility.SetDirty(lib);

            // 3. Shared Sub-Blueprint (reusable SubBlueprintNodeModel)
            var subNavigateBp = CreateOrUpdateBlueprint(
                $"{RootFolder}/Sub_PickAndNavigate3D.asset",
                BuildPickAndNavigateSubRoot(lib, kGoalPos));

            var spiderBp = CreateOrUpdateBlueprint(
                $"{RootFolder}/SpiderHunterBlueprint.asset",
                BuildOuterPatrolRoot("spider_patrol_loop", "spider_sub_nav", subNavigateBp, lib, kLeapRange, 8.2f));

            var droneBp = CreateOrUpdateBlueprint(
                $"{RootFolder}/FlyingDroneBlueprint.asset",
                BuildOuterPatrolRoot("drone_patrol_loop", "drone_sub_nav", subNavigateBp, lib, null, 0f));

            // 4. Clean 3D Arena Scene
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            if (Camera.main != null)
            {
                Camera.main.transform.position = new Vector3(-13.5f, 11.5f, -15.5f);
                Camera.main.transform.LookAt(new Vector3(0.5f, 3.0f, 0.5f));
                Camera.main.backgroundColor = new Color(0.08f, 0.10f, 0.14f);
            }

            var scheduler = new GameObject("AliveScheduler").AddComponent<AliveSchedulerBehaviour>();

            var envRoot = new GameObject("ArenaGeometry");
            CreateBlock(envRoot.transform, "ArenaFloor", new Vector3(0f, -0.5f, 0f), new Vector3(22f, 1f, 22f), matFloor);

            // 3 tall climbable pillars for 360-degree wall climbing & wall-to-wall spider leaps
            CreateBlock(envRoot.transform, "Pillar_NorthWest", new Vector3(-6.2f, 3.6f, 4.2f), new Vector3(2.2f, 7.2f, 2.2f), matPillar);
            CreateBlock(envRoot.transform, "Pillar_NorthEast", new Vector3(5.8f, 3.6f, 4.2f), new Vector3(2.2f, 7.2f, 2.2f), matPillar);
            CreateBlock(envRoot.transform, "Pillar_SouthWest", new Vector3(-5.8f, 2.5f, -4.5f), new Vector3(2.4f, 5.0f, 2.4f), matPillar);

            // Overhead ceiling arch linking NorthWest & NorthEast pillars (Spider crawls upside-down!)
            CreateBlock(envRoot.transform, "CeilingArch_Span", new Vector3(-0.2f, 7.45f, 4.2f), new Vector3(14.6f, 0.7f, 3.0f), matCeiling);

            // 2 floating elevated platforms reachable via O(N*K) Surface-to-Surface Leap links
            CreateBlock(envRoot.transform, "FloatingBlock_Alpha", new Vector3(0.2f, 3.3f, -4.2f), new Vector3(3.4f, 1.8f, 3.2f), matFloatBlock);
            CreateBlock(envRoot.transform, "FloatingBlock_Beta", new Vector3(6.2f, 4.6f, -3.5f), new Vector3(3.2f, 1.8f, 3.2f), matFloatBlock);

            // Mid-arena air barrier & ramp step for dramatic 3D drone flight curves
            CreateBlock(envRoot.transform, "CentralAirBarrier", new Vector3(0f, 3.2f, 0.2f), new Vector3(1.1f, 4.6f, 5.2f), matBarrier);
            CreateBlock(envRoot.transform, "LowStep_Block", new Vector3(-2.6f, 0.85f, -1.8f), new Vector3(2.4f, 1.7f, 2.4f), matPillar);

            Physics.SyncTransforms();

            // 5. Multi-Domain 3D Navigation World (6-DOF Surface + 3D Air SVO + Auto Parkour/Leap/Air Links)
            var navGo = new GameObject("AliveNavigationWorld_3D");
            var navWorld = navGo.AddComponent<AliveNavigationWorldComponent>();
            navWorld.worldBounds = new Bounds(new Vector3(0f, 4.2f, 0f), new Vector3(24f, 10.5f, 24f));
            navWorld.domainProviders.Clear();
            navWorld.domainProviders.Add(new SurfaceVoxelDomainProvider { cellSize = 0.85f, chunkCells = 8, allowWallAndCeiling = true });
            navWorld.domainProviders.Add(new VolumetricOctreeDomainProvider { chunkSize = 8f, maxDepth = 3 });
            navWorld.autoLinkGenerators.Clear();

            var leapGen = new SurfaceToSurfaceLeapGeneratorModel { minLeapDistance = 1.15f, maxLeapDistance = 8.5f, minLinkSpacing = 2.6f };
            leapGen.requiredAbility.SetLibraryEntry(lib, kAbLeap);
            var climbGen = new LedgeClimbLinkGeneratorModel();
            climbGen.requiredAbility.SetLibraryEntry(lib, kAbClimb);
            var jumpGen = new JumpGapLinkGeneratorModel();
            jumpGen.requiredAbility.SetLibraryEntry(lib, kAbJump);
            var airGen = new SurfaceAirPortalGeneratorModel { portalSpacing = 4.5f };
            airGen.requiredAbility.SetLibraryEntry(lib, kAbFly);

            navWorld.autoLinkGenerators.Add(leapGen);
            navWorld.autoLinkGenerators.Add(climbGen);
            navWorld.autoLinkGenerators.Add(jumpGen);
            navWorld.autoLinkGenerators.Add(new DropDownLinkGeneratorModel());
            navWorld.autoLinkGenerators.Add(airGen);

            string bakedPath = $"{RootFolder}/SixDofShowcase_NavData.asset";
            var bakedAsset = AssetDatabase.LoadAssetAtPath<AliveNavWorldDataAsset>(bakedPath);
            if (bakedAsset == null)
            {
                bakedAsset = ScriptableObject.CreateInstance<AliveNavWorldDataAsset>();
                AssetDatabase.CreateAsset(bakedAsset, bakedPath);
            }

            navWorld.bakedDataAsset = bakedAsset;
            navWorld.BakeIntoAsset(bakedAsset);
            EditorUtility.SetDirty(bakedAsset);

            // 6. Spawn 6-DOF Spider Hunter (crawls walls & ceiling + leaps onto floating platforms!)
            var spiderGo = CreateSpiderVisual("AliveSpiderHunter", new Vector3(-7.5f, 0.35f, -1.5f), matSpider, matSpiderEye);
            var spiderHost = spiderGo.AddComponent<AliveAgentHost>();
            spiderHost.BlueprintAsset = spiderBp;
            AssignScheduler(spiderHost, scheduler);

            var initRange = new FloatFactBinding { value = 8.2f };
            initRange.key.SetLibraryEntry(lib, kLeapRange);
            var initStunned = new BoolFactBinding { value = false };
            initStunned.key.SetLibraryEntry(lib, kIsStunned);
            spiderHost.InitialFacts.Add(initRange);
            spiderHost.InitialFacts.Add(initStunned);

            var spiderMotor = spiderGo.AddComponent<AliveSurfaceNavAgentComponent>();
            spiderMotor.navigationWorld = navWorld;
            spiderMotor.surfacePolicy = new AllSurfacesSpiderPolicyModel();
            spiderMotor.orientToSurfaceNormal = true;
            spiderMotor.agentRadius = 0.35f;
            spiderMotor.moveSpeed = 5.4f;
            AddAbility(spiderMotor, lib, kAbLeap);
            AddAbility(spiderMotor, lib, kAbClimb);
            AddAbility(spiderMotor, lib, kAbJump);

            var leapMod = new AbilityLinkRangeModifierModel { maxDistance = 8.5f };
            leapMod.affectedAbility.SetLibraryEntry(lib, kAbLeap);
            leapMod.optionalDynamicRangeFact.SetLibraryEntry(lib, kLeapRange);
            leapMod.optionalDisableWhenTrueFact.SetLibraryEntry(lib, kIsStunned);
            spiderMotor.costModifiers.Add(leapMod);

            // 7. Spawn 3D Flying Drone (navigates VolumetricOctreeNavDomain around CentralAirBarrier!)
            var droneGo = CreateDroneVisual("AliveFlyingDrone", new Vector3(-6.0f, 5.2f, 0.2f), matDrone, matDroneRing);
            var droneHost = droneGo.AddComponent<AliveAgentHost>();
            droneHost.BlueprintAsset = droneBp;
            AssignScheduler(droneHost, scheduler);

            var droneMotor = droneGo.AddComponent<AliveSurfaceNavAgentComponent>();
            droneMotor.navigationWorld = navWorld;
            droneMotor.surfacePolicy = new AirVolumeOnlyPolicyModel();
            droneMotor.orientToSurfaceNormal = false;
            droneMotor.agentRadius = 0.42f;
            droneMotor.moveSpeed = 6.2f;
            AddAbility(droneMotor, lib, kAbFly);

            string scenePath = $"{RootFolder}/SixDofShowcase.unity";
            EditorSceneManager.SaveScene(scene, scenePath);
            AssetDatabase.SaveAssets();

            Selection.activeGameObject = navGo;
            Debug.Log($"[Alive.Showcase] 6-DOF Spider & Drone Showcase ready at '{scenePath}'! Domains={navWorld.World.Domains.Count}, Links={navWorld.World.Links.Count}. Open SpiderHunterBlueprint to inspect Sub-Blueprint authoring or press Play!");
        }

        private static ActivityNodeModel BuildPickAndNavigateSubRoot(AliveKeyLibraryAsset lib, AliveKeyEntry goalEntry)
        {
            var sample = new SampleNavDomainPointNodeModel
            {
                RawNodeId = "sample_3d_target",
                minRadius = 4.5f,
                maxRadius = 11.5f,
                verticalSpan = 6.0f,
                sample2DXY = false
            };
            sample.outputPointFact.SetLibraryEntry(lib, goalEntry);

            var navigate = new NavigateToFactNodeModel
            {
                RawNodeId = "navigate_3d_route",
                arrivalRadius = 0.7f,
                sampleRadius = 2.6f,
                completeOnArrival = true
            };
            navigate.destinationFact.SetLibraryEntry(lib, goalEntry);

            var seq = new SequenceNodeModel { RawNodeId = "pick_and_go_seq" };
            seq.Children.Add(sample);
            seq.Children.Add(navigate);
            seq.Children.Add(new DelayNodeModel { RawNodeId = "brief_pause" });
            return seq;
        }

        private static ActivityNodeModel BuildOuterPatrolRoot(
            string loopId,
            string subId,
            AliveBlueprintAsset subBlueprint,
            AliveKeyLibraryAsset lib,
            AliveKeyEntry? overrideFloatKey,
            float overrideFloatValue)
        {
            var sub = new SubBlueprintNodeModel
            {
                RawNodeId = subId,
                SubBlueprint = subBlueprint
            };

            if (overrideFloatKey != null)
            {
                var binding = new FloatFactBinding { value = overrideFloatValue };
                binding.key.SetLibraryEntry(lib, overrideFloatKey);
                sub.InputOverrides.Add(binding);
            }

            return new RepeatForeverNodeModel
            {
                RawNodeId = loopId,
                Child = sub
            };
        }

        private static GameObject CreateSpiderVisual(string name, Vector3 pos, Material bodyMat, Material eyeMat)
        {
            var root = new GameObject(name);
            root.transform.position = pos;

            var body = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            body.name = "Body";
            Object.DestroyImmediate(body.GetComponent<Collider>());
            body.transform.SetParent(root.transform, false);
            body.transform.localScale = new Vector3(0.85f, 0.36f, 1.05f);
            body.GetComponent<Renderer>().sharedMaterial = bodyMat;

            var eyeL = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            eyeL.name = "Eye_L";
            Object.DestroyImmediate(eyeL.GetComponent<Collider>());
            eyeL.transform.SetParent(root.transform, false);
            eyeL.transform.localPosition = new Vector3(-0.16f, 0.08f, 0.45f);
            eyeL.transform.localScale = new Vector3(0.14f, 0.14f, 0.14f);
            eyeL.GetComponent<Renderer>().sharedMaterial = eyeMat;

            var eyeR = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            eyeR.name = "Eye_R";
            Object.DestroyImmediate(eyeR.GetComponent<Collider>());
            eyeR.transform.SetParent(root.transform, false);
            eyeR.transform.localPosition = new Vector3(0.16f, 0.08f, 0.45f);
            eyeR.transform.localScale = new Vector3(0.14f, 0.14f, 0.14f);
            eyeR.GetComponent<Renderer>().sharedMaterial = eyeMat;

            return root;
        }

        private static GameObject CreateDroneVisual(string name, Vector3 pos, Material bodyMat, Material ringMat)
        {
            var root = new GameObject(name);
            root.transform.position = pos;

            var core = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            core.name = "Chassis";
            Object.DestroyImmediate(core.GetComponent<Collider>());
            core.transform.SetParent(root.transform, false);
            core.transform.localScale = new Vector3(0.75f, 0.38f, 0.90f);
            core.GetComponent<Renderer>().sharedMaterial = bodyMat;

            var wingL = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            wingL.name = "Rotor_L";
            Object.DestroyImmediate(wingL.GetComponent<Collider>());
            wingL.transform.SetParent(root.transform, false);
            wingL.transform.localPosition = new Vector3(-0.55f, 0.08f, 0f);
            wingL.transform.localScale = new Vector3(0.45f, 0.05f, 0.45f);
            wingL.GetComponent<Renderer>().sharedMaterial = ringMat;

            var wingR = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            wingR.name = "Rotor_R";
            Object.DestroyImmediate(wingR.GetComponent<Collider>());
            wingR.transform.SetParent(root.transform, false);
            wingR.transform.localPosition = new Vector3(0.55f, 0.08f, 0f);
            wingR.transform.localScale = new Vector3(0.45f, 0.05f, 0.45f);
            wingR.GetComponent<Renderer>().sharedMaterial = ringMat;

            return root;
        }

        private static GameObject CreateBlock(Transform parent, string name, Vector3 localPos, Vector3 scale, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = scale;
            go.GetComponent<Renderer>().sharedMaterial = mat;
            return go;
        }

        private static Material GetOrCreateMaterial(string name, Color color)
        {
            string path = $"{MatFolder}/{name}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, path);
            }

            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            else mat.color = color;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static AliveBlueprintAsset CreateOrUpdateBlueprint(string path, ActivityNodeModel root)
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

        private static AliveKeyEntry FindOrAdd(AliveKeyLibraryAsset lib, string displayName, string typeId, string group, string explicitId)
        {
            for (int i = 0; i < lib.Entries.Count; i++)
            {
                if (lib.Entries[i].StableId == explicitId) return lib.Entries[i];
            }

            return lib.AddEntry(displayName, typeId, group, string.Empty, FactPersistence.Transient, explicitId);
        }

        private static void AssignScheduler(AliveAgentHost host, AliveSchedulerBehaviour scheduler)
        {
            var so = new SerializedObject(host);
            so.FindProperty("scheduler").objectReferenceValue = scheduler;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void AddAbility(AliveSurfaceNavAgentComponent motor, AliveKeyLibraryAsset lib, AliveKeyEntry entry)
        {
            var ab = new NavAbilityTagRef();
            ab.SetLibraryEntry(lib, entry);
            motor.abilities.Add(ab);
        }
    }
}
