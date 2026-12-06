#nullable enable
using System.Collections.Generic;
using System.IO;
using Alive.Unity;
using Alive.Unity.Authoring;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Alive.Sandbox.PerformanceBenchmark.Editor
{
    /// <summary>
    /// Builds a 500-Agent Scale & Zero-GC Pooling Benchmark Scene sharing ONE cached AliveBlueprintAsset,
    /// driven by AliveSchedulerBehaviour with open DistanceLodPolicy and zero NavMeshAgent overhead.
    /// </summary>
    public static class AliveBenchmarkSceneBuilder
    {
        private const string FolderPath = "Assets/Samples/PerformanceBenchmark";
        private const string KeyLibPath = FolderPath + "/BenchmarkKeyLibrary.asset";
        private const string BlueprintPath = FolderPath + "/BenchmarkAgentBlueprint.asset";
        private const string RootName = "--- Alive 500-Agent Performance Benchmark ---";

        [MenuItem("Tools/Alive/Samples/500-Agent Benchmark", false, 105)]
        public static void SetupBenchmarkScene()
        {
            EnsureFolder(FolderPath);

            // 1. Key Library
            var keyLib = AssetDatabase.LoadAssetAtPath<AliveKeyLibraryAsset>(KeyLibPath);
            if (keyLib == null)
            {
                keyLib = ScriptableObject.CreateInstance<AliveKeyLibraryAsset>();
                keyLib.DomainName = "Benchmark";
                AssetDatabase.CreateAsset(keyLib, KeyLibPath);
            }

            AliveKeyEntry FindOrAdd(string name, string keyTypeId)
            {
                for (int i = 0; i < keyLib.Entries.Count; i++)
                {
                    if (keyLib.Entries[i].DisplayName == name && keyLib.Entries[i].KeyTypeId == keyTypeId)
                        return keyLib.Entries[i];
                }

                return keyLib.AddEntry(name, keyTypeId, "Benchmark");
            }

            var kEnergy = FindOrAdd("Energy", FloatFactRef.TypeId);
            var kAnchor = FindOrAdd("Orbit Anchor", Vector3FactRef.TypeId);

            // 2. Shared Cached Blueprint (1 compiled definition shared across all 500 agents!)
            var bp = AssetDatabase.LoadAssetAtPath<AliveBlueprintAsset>(BlueprintPath);
            bool isNewBp = bp == null;
            if (bp == null) bp = ScriptableObject.CreateInstance<AliveBlueprintAsset>();

            var orbit = new SteerRelativeToFactNodeModel
            {
                RawNodeId = "orbit_anchor",
                mode = RelativeSteerMode.OrbitClockwise,
                desiredOrbitRadius = 3.5f,
                speed = 3.2f,
                intentPriority = 10f
            };
            orbit.targetFact.SetLibraryEntry(keyLib, kAnchor);

            var drainEnergy = new SetFloatFactNodeModel
            {
                RawNodeId = "energy_drain",
                value = -0.05f,
                continuousPerSecond = true,
                clamp01 = true
            };
            drainEnergy.targetFact.SetLibraryEntry(keyLib, kEnergy);

            var restDelay = new DelayNodeModel { RawNodeId = "sleep_recharge" };
            var refill = new SetFloatFactNodeModel { RawNodeId = "refill_energy", value = 1.0f, clamp01 = true };
            refill.targetFact.SetLibraryEntry(keyLib, kEnergy);

            var restSeq = new SequenceNodeModel { RawNodeId = "rest_seq" };
            restSeq.Children.Add(restDelay);
            restSeq.Children.Add(refill);

            var energyLow = new FloatFactCurveConsiderationModel
            {
                responseCurve = AnimationCurve.Linear(0f, 1f, 1f, 0f)
            };
            energyLow.fact.SetLibraryEntry(keyLib, kEnergy);

            var workPar = new ParallelNodeModel { RawNodeId = "work_orbit" };
            workPar.Children.Add(orbit);
            workPar.Children.Add(drainEnergy);

            var util = new UtilitySelectorNodeModel { RawNodeId = "bench_utility" };
            util.Options.Add(new UtilityOptionEntryModel
            {
                optionId = "Orbit",
                considerations = new List<UtilityConsiderationModel> { new ConstantConsiderationModel { score = 0.45f } },
                inertiaBonus = 0.08f,
                activity = workPar
            });
            util.Options.Add(new UtilityOptionEntryModel
            {
                optionId = "Sleep",
                considerations = new List<UtilityConsiderationModel> { energyLow },
                inertiaBonus = 0.12f,
                activity = restSeq
            });

            bp.RootNode = util;
            if (isNewBp) AssetDatabase.CreateAsset(bp, BlueprintPath);
            else EditorUtility.SetDirty(bp);
            EditorUtility.SetDirty(keyLib);
            AssetDatabase.SaveAssets();

            // 3. Build Scene
            var existing = GameObject.Find(RootName);
            if (existing != null) Object.DestroyImmediate(existing);

            var root = new GameObject(RootName);
            var litShader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var sharedMat = litShader != null ? new Material(litShader) { color = new Color(0.28f, 0.72f, 0.96f) } : null;

            var schedGo = new GameObject("AliveBenchmarkScheduler");
            schedGo.transform.SetParent(root.transform);
            var scheduler = schedGo.AddComponent<AliveSchedulerBehaviour>();
            scheduler.LodPolicy = new DistanceLodPolicy
            {
                bands = new[]
                {
                    new DistanceLodBand { maxDistance = 24f, minTickIntervalSeconds = 0.0f, priority = 100 },
                    new DistanceLodBand { maxDistance = 55f, minTickIntervalSeconds = 0.1f, priority = 50 },
                    new DistanceLodBand { maxDistance = 110f, minTickIntervalSeconds = 0.4f, priority = 10 }
                },
                farTickIntervalSeconds = 0.8f
            };

            const int gridCols = 25;
            const int gridRows = 20;
            const float spacing = 4.2f;
            var hosts = new List<AliveAgentHost>(gridCols * gridRows);

            for (int r = 0; r < gridRows; r++)
            {
                for (int c = 0; c < gridCols; c++)
                {
                    int idx = r * gridCols + c;
                    var go = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                    go.name = $"BenchAgent_{idx + 1:000}";
                    Object.DestroyImmediate(go.GetComponent<Collider>());
                    go.transform.SetParent(root.transform);

                    Vector3 home = new Vector3((c - gridCols * 0.5f) * spacing, 1f, (r - gridRows * 0.5f) * spacing);
                    go.transform.position = home + new Vector3(1.5f, 0f, 0f);
                    if (sharedMat != null)
                    {
                        var rend = go.GetComponent<Renderer>();
                        if (rend != null) rend.sharedMaterial = sharedMat;
                    }

                    var body = go.AddComponent<AlivePathSteeringBodyComponent>();
                    body.PathfinderProvider = new DirectPathfinderProvider();
                    body.MotorProvider = new DirectTransform3DMotorProvider { turnSpeedDegrees = 360f };

                    var host = go.AddComponent<AliveAgentHost>();
                    host.BlueprintAsset = bp;
                    host.SetScheduler(scheduler);

                    var energyInit = new FloatFactBinding { value = 0.25f + (idx % 10) * 0.075f };
                    energyInit.key.SetLibraryEntry(keyLib, kEnergy);
                    host.InitialFacts.Add(energyInit);

                    var anchorInit = new Vector3FactBinding { value = home };
                    anchorInit.key.SetLibraryEntry(keyLib, kAnchor);
                    host.InitialFacts.Add(anchorInit);

                    hosts.Add(host);
                }
            }

            var hud = root.AddComponent<AliveBenchmarkHud>();
            hud.Configure(scheduler, hosts);

            if (Camera.main != null)
            {
                Camera.main.transform.position = new Vector3(0f, 38f, -52f);
                Camera.main.transform.LookAt(Vector3.zero);
                scheduler.ObserverTarget = Camera.main.transform;
            }

            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            Selection.activeGameObject = schedGo;
            Debug.Log("[Alive] 500-Agent Scale & Zero-GC Pool Benchmark ready! Press Play and watch FPS / AI ms / Zero-GC Pool Reset!");
        }

        private static void EnsureFolder(string assetFolderPath)
        {
            if (AssetDatabase.IsValidFolder(assetFolderPath)) return;
            string parent = Path.GetDirectoryName(assetFolderPath)!.Replace('\\', '/');
            string leaf = Path.GetFileName(assetFolderPath);
            if (!AssetDatabase.IsValidFolder(parent)) EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, leaf);
        }
    }
}
