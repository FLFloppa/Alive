#nullable enable
using Alive.Unity;
using Alive.Unity.Editor;
using Unity.AI.Navigation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;

namespace Alive.Sandbox.DemoArena.Editor
{
    public static class DemoArenaSceneBuilder
    {
        private const string ArenaRootName = "--- Alive Demo Arena ---";
        private const int IgnoreRaycastLayer = 2;

        [MenuItem("Tools/Alive/Samples/Demo Arena", false, 104)]
        public static void SetupDemoArena()
        {
            var existing = GameObject.Find(ArenaRootName);
            if (existing != null)
            {
                Object.DestroyImmediate(existing);
            }

            var root = new GameObject(ArenaRootName);
            var litShader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");

            // 1. Floor + Tactical Cover Blocks (on Default layer 0 so LOS Raycasts & EQS see Cover occlusion!)
            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
            floor.name = "ArenaFloor";
            floor.transform.SetParent(root.transform);
            floor.transform.localScale = new Vector3(4f, 1f, 4f);
            SetColor(floor, litShader, new Color(0.20f, 0.22f, 0.25f));

            Vector3[] coverPositions =
            {
                new Vector3(-7f, 1f, -5f),
                new Vector3(7f, 1f, -5f),
                new Vector3(-7f, 1f, 6f),
                new Vector3(7f, 1f, 6f),
                new Vector3(0f, 1f, -9.5f),
                new Vector3(0f, 1f, 8.5f)
            };

            for (int i = 0; i < coverPositions.Length; i++)
            {
                var cover = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cover.name = $"Cover_{i + 1}";
                cover.transform.SetParent(root.transform);
                cover.transform.position = coverPositions[i];
                cover.transform.localScale = new Vector3(3.4f, 2.2f, 1.3f);
                SetColor(cover, litShader, new Color(0.36f, 0.39f, 0.44f));
            }

            // Build NavMesh over Floor + Cover BEFORE spawning agents & stations
            var navSurface = floor.AddComponent<NavMeshSurface>();
            navSurface.collectObjects = CollectObjects.All;
            navSurface.BuildNavMesh();

            // 2. Scheduler (AI LOD + Time-Slicing)
            var schedulerGo = new GameObject("AliveScheduler");
            schedulerGo.transform.SetParent(root.transform);
            var scheduler = schedulerGo.AddComponent<AliveSchedulerBehaviour>();

            // 3. Virtual Squad Director (AliveAgentHost with zero body / NavMeshAgent!)
            var directorGo = new GameObject("SquadDirector_Alpha");
            directorGo.transform.SetParent(root.transform);
            var directorHost = directorGo.AddComponent<AliveAgentHost>();
            directorHost.SetScheduler(scheduler);
            var squadDirector = directorGo.AddComponent<DemoSquadDirector>();

            // 4. Smart Objects: 2 Campfires (rest.campfire + 1.2s Stopping stand-up) & 2 MedStations (heal.medstation)
            CreateSmartStation(root.transform, litShader, "Campfire_1", new Vector3(-11.5f, 0f, -4.5f),
                DemoPhase4Keys.CampfireTag.Value, isMed: false, new Color(0.95f, 0.45f, 0.1f));
            CreateSmartStation(root.transform, litShader, "Campfire_2", new Vector3(11.5f, 0f, -4.5f),
                DemoPhase4Keys.CampfireTag.Value, isMed: false, new Color(0.95f, 0.45f, 0.1f));
            CreateSmartStation(root.transform, litShader, "MedStation_1", new Vector3(-11.5f, 0f, 5.5f),
                DemoPhase4Keys.MedStationTag.Value, isMed: true, new Color(0.2f, 0.85f, 0.45f));
            CreateSmartStation(root.transform, litShader, "MedStation_2", new Vector3(11.5f, 0f, 5.5f),
                DemoPhase4Keys.MedStationTag.Value, isMed: true, new Color(0.2f, 0.85f, 0.45f));

            // 5. GOAP Engineer Stations & Agent (Alive.GOAP TimeSliced A* + OutcomeTag replanning on [B]!)
            var batteryRack = CreateStationProp(root.transform, litShader, "BatteryRack",
                new Vector3(-13.5f, 0.55f, 13.5f), new Vector3(1.5f, 1.1f, 1.5f), new Color(0.95f, 0.82f, 0.18f));
            var toolBench = CreateStationProp(root.transform, litShader, "ToolBench",
                new Vector3(13.5f, 0.55f, 13.5f), new Vector3(1.6f, 1.1f, 1.4f), new Color(0.95f, 0.52f, 0.15f));
            var energyBeacon = CreateStationProp(root.transform, litShader, "EnergyBeacon",
                new Vector3(0f, 1.4f, 14.5f), new Vector3(1.2f, 2.8f, 1.2f), new Color(0.4f, 0.45f, 0.55f));

            var engineerGo = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            engineerGo.name = "GoapEngineer_01";
            engineerGo.layer = IgnoreRaycastLayer;
            engineerGo.transform.SetParent(root.transform);
            engineerGo.transform.position = new Vector3(0f, 1f, 11.5f);
            SetColor(engineerGo, litShader, new Color(0.95f, 0.72f, 0.15f));

            var engNav = engineerGo.AddComponent<NavMeshAgent>();
            engNav.speed = 5.0f;
            engNav.angularSpeed = 360f;
            engNav.acceleration = 14f;

            var engHost = engineerGo.AddComponent<AliveAgentHost>();
            engHost.SetScheduler(scheduler);
            var goapEngineer = engineerGo.AddComponent<DemoGoapEngineer>();
            goapEngineer.ConfigureStations(batteryRack.transform, toolBench.transform, energyBeacon.transform);

            // 6. Interactive Player Target (layer Ignore Raycast so cover raycasts only hit Cover blocks!)
            var playerGo = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            playerGo.name = "DemoPlayer";
            playerGo.layer = IgnoreRaycastLayer;
            playerGo.transform.SetParent(root.transform);
            playerGo.transform.position = new Vector3(0f, 1f, 0f);
            playerGo.transform.localScale = new Vector3(0.9f, 1f, 0.9f);
            SetColor(playerGo, litShader, new Color(0.95f, 0.9f, 0.25f));
            var arenaCtrl = playerGo.AddComponent<DemoArenaController>();
            arenaCtrl.SetScheduler(scheduler);
            arenaCtrl.SetSquadDirector(squadDirector);
            arenaCtrl.SetGoapEngineer(goapEngineer);
            scheduler.ObserverTarget = playerGo.transform;

            // 7. Two Scenario-1 Dummies ("Walk in a circle and keep striking")
            Vector3[] dummySpots = { new Vector3(-15f, 1f, 0f), new Vector3(15f, 1f, 0f) };
            for (int i = 0; i < dummySpots.Length; i++)
            {
                var dummy = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                dummy.name = $"CircleDummy_{i + 1}";
                dummy.layer = IgnoreRaycastLayer;
                dummy.transform.SetParent(root.transform);
                dummy.transform.position = dummySpots[i];
                SetColor(dummy, litShader, new Color(0.25f, 0.8f, 0.9f));
                var host = dummy.AddComponent<AliveAgentHost>();
                host.SetScheduler(scheduler);
                dummy.AddComponent<DemoCircleDummyAgent>();
            }

            // 8. Six AAA Multi-Paradigm Hunters (Perception + Squad Tokens + SmartObjects + EQS + Utility -> HFSM -> BT)
            Vector3[] hunterSpots =
            {
                new Vector3(-13f, 1f, -13f),
                new Vector3(13f, 1f, -13f),
                new Vector3(-12f, 1f, 10f),
                new Vector3(12f, 1f, 10f),
                new Vector3(-4f, 1f, -15f),
                new Vector3(4f, 1f, -15f)
            };

            for (int i = 0; i < hunterSpots.Length; i++)
            {
                var hunterGo = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                hunterGo.name = $"Hunter_{i + 1:00}";
                hunterGo.layer = IgnoreRaycastLayer;
                hunterGo.transform.SetParent(root.transform);
                hunterGo.transform.position = hunterSpots[i];
                SetColor(hunterGo, litShader, new Color(0.2f, 0.45f, 0.95f));

                var nav = hunterGo.AddComponent<NavMeshAgent>();
                nav.speed = 4.5f;
                nav.angularSpeed = 360f;
                nav.acceleration = 14f;

                var host = hunterGo.AddComponent<AliveAgentHost>();
                host.SetScheduler(scheduler);

                var hunter = hunterGo.AddComponent<DemoMultiParadigmHunter>();
                hunter.ConfigureArena(arenaCtrl, squadDirector);
            }

            // 9. Position Main Camera for clean top-down tactical overview
            if (Camera.main != null)
            {
                Camera.main.transform.position = new Vector3(0f, 26f, -24f);
                Camera.main.transform.LookAt(new Vector3(0f, 0f, 1f));
            }

            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            Selection.activeGameObject = root;
            AliveLiveDebuggerWindow.ShowWindow();
            Debug.Log("[Alive] Phase 1-4 Demo Arena created: SquadDirector_Alpha (Tokens & Roles), 2 Campfires & 2 MedStations (SmartObjects), GoapEngineer_01 (A* GOAP + Beacon), 2 Circle Dummies, and 6 AAA Hunters (Perception + EQS). Press Play!");
        }

        private static DemoSmartStation CreateSmartStation(
            Transform parent,
            Shader shader,
            string stationName,
            Vector3 position,
            string tagValue,
            bool isMed,
            Color coreColor)
        {
            var go = new GameObject(stationName);
            go.layer = IgnoreRaycastLayer;
            go.transform.SetParent(parent);
            go.transform.position = position;

            var core = GameObject.CreatePrimitive(isMed ? PrimitiveType.Cube : PrimitiveType.Cylinder);
            core.name = "Core";
            core.layer = IgnoreRaycastLayer;
            core.transform.SetParent(go.transform, false);
            core.transform.localPosition = new Vector3(0f, 0.45f, 0f);
            core.transform.localScale = isMed ? new Vector3(1.1f, 0.9f, 1.1f) : new Vector3(0.95f, 0.45f, 0.95f);
            Object.DestroyImmediate(core.GetComponent<Collider>());
            SetColor(core, shader, coreColor);

            var ring = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            ring.name = "StatusRing";
            ring.layer = IgnoreRaycastLayer;
            ring.transform.SetParent(go.transform, false);
            ring.transform.localPosition = new Vector3(0f, 0.05f, 0f);
            ring.transform.localScale = new Vector3(2.2f, 0.04f, 2.2f);
            Object.DestroyImmediate(ring.GetComponent<Collider>());
            SetColor(ring, shader, isMed ? new Color(0.15f, 0.55f, 0.35f) : new Color(0.25f, 0.55f, 0.85f));

            var station = go.AddComponent<DemoSmartStation>();
            station.Configure(tagValue, isMed, ring.GetComponent<Renderer>());
            return station;
        }

        private static GameObject CreateStationProp(
            Transform parent,
            Shader shader,
            string propName,
            Vector3 position,
            Vector3 scale,
            Color color)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = propName;
            go.layer = IgnoreRaycastLayer;
            go.transform.SetParent(parent);
            go.transform.position = position;
            go.transform.localScale = scale;
            Object.DestroyImmediate(go.GetComponent<Collider>());
            SetColor(go, shader, color);
            return go;
        }

        private static void SetColor(GameObject go, Shader shader, Color color)
        {
            var r = go.GetComponent<Renderer>();
            if (r != null)
            {
                var mat = new Material(shader) { color = color };
                r.sharedMaterial = mat;
            }
        }
    }
}
