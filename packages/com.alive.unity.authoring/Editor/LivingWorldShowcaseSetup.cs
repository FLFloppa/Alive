#nullable enable
using System.Collections.Generic;
using System.IO;
using Alive.Core;
using Alive.Editor.Graph;
using Alive.FSM;
using Alive.Unity;
using Alive.Unity.Authoring;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Alive.Unity.Authoring.Editor
{
    /// <summary>
    /// 1-click generator for the Living World &amp; Beliefs Showcase scene:
    /// demonstrates subjective Belief&lt;T&gt; gossip propagation &amp; refutation between 3 patrolling guards
    /// (with live 3D gossip arcs), plus a tuned multi-paradigm Utility + HFSM guard Blueprint ideal for
    /// "Why Not?" + What-If Live Scrubber and Fast-Forward Simulation Lab Heatmap demos.
    /// </summary>
    public static class LivingWorldShowcaseSetup
    {
        private const string RootFolder = "Assets/Samples/LivingWorldShowcase";
        private const string MatFolder = "Assets/Samples/LivingWorldShowcase/Materials";

        [MenuItem("Tools/Alive/Samples/Living World & Beliefs Showcase", false, 106)]
        public static void CreateShowcaseScene()
        {
            Directory.CreateDirectory(Path.Combine(Application.dataPath, "Samples/LivingWorldShowcase/Materials"));
            AssetDatabase.Refresh();

            var matGround = GetOrCreateMaterial("Mat_CourtyardFloor", new Color(0.15f, 0.18f, 0.22f));
            var matWall = GetOrCreateMaterial("Mat_StoneWall", new Color(0.25f, 0.28f, 0.34f));
            var matGuardNorth = GetOrCreateMaterial("Mat_GuardNorth", new Color(0.24f, 0.86f, 0.96f));
            var matGuardMid = GetOrCreateMaterial("Mat_GuardMid", new Color(0.32f, 0.90f, 0.56f));
            var matGuardSouth = GetOrCreateMaterial("Mat_GuardSouth", new Color(0.96f, 0.72f, 0.26f));
            var matBeacon = GetOrCreateMaterial("Mat_RumorMarker", new Color(0.95f, 0.34f, 0.42f));

            // 1. Key Library
            string libPath = $"{RootFolder}/LivingWorldKeyLibrary.asset";
            var lib = AssetDatabase.LoadAssetAtPath<AliveKeyLibraryAsset>(libPath);
            if (lib == null)
            {
                lib = ScriptableObject.CreateInstance<AliveKeyLibraryAsset>();
                lib.DomainName = "LivingWorld";
                AssetDatabase.CreateAsset(lib, libPath);
            }

            var kThreat = FindOrAdd(lib, "Threat Level", FloatFactRef.TypeId, "Combat", "lw.threat_level");
            var kRumorConf = FindOrAdd(lib, "Rumor Confidence", FloatFactRef.TypeId, "Beliefs", "lw.rumor_confidence");
            var kFatigue = FindOrAdd(lib, "Fatigue", FloatFactRef.TypeId, "Needs", "lw.fatigue");
            var kIntruderPos = FindOrAdd(lib, "Suspected Intruder Pos", Vector3FactRef.TypeId, "Beliefs", "lw.intruder_pos");
            var kHasTarget = FindOrAdd(lib, "Direct Visual Contact", BoolFactRef.TypeId, "Perception", "lw.has_target");
            EditorUtility.SetDirty(lib);

            // 2. Multi-Paradigm Guard Blueprint (Utility AI -> [Combat HFSM, Investigate Rumor + Gossip, Patrol, Rest])
            var guardBp = CreateOrUpdateBlueprint(
                $"{RootFolder}/LivingWorldGuardBlueprint.asset",
                BuildLivingGuardRoot(lib, kThreat, kRumorConf, kFatigue, kIntruderPos, kHasTarget));

            // 3. Courtyard Scene with BeliefPropagationHub + 3 Guards
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            if (Camera.main != null)
            {
                Camera.main.transform.position = new Vector3(0f, 12.5f, -15.5f);
                Camera.main.transform.LookAt(new Vector3(0f, 1.0f, 0f));
                Camera.main.backgroundColor = new Color(0.08f, 0.10f, 0.14f);
            }

            var sched = new GameObject("AliveScheduler").AddComponent<AliveSchedulerBehaviour>();
            var hubGo = new GameObject("AliveBeliefPropagationHub");
            var hubComp = hubGo.AddComponent<AliveBeliefHubComponent>();

            var envRoot = new GameObject("CourtyardGeometry");
            CreateBlock(envRoot.transform, "CourtyardFloor", new Vector3(0f, -0.5f, 0f), new Vector3(24f, 1f, 20f), matGround);
            CreateBlock(envRoot.transform, "NorthWall", new Vector3(0f, 1.5f, 9.5f), new Vector3(24f, 3f, 1f), matWall);
            CreateBlock(envRoot.transform, "WestCover", new Vector3(-4.5f, 0.8f, 2.0f), new Vector3(3.2f, 1.6f, 1.2f), matWall);
            CreateBlock(envRoot.transform, "EastCover", new Vector3(4.5f, 0.8f, -1.5f), new Vector3(3.2f, 1.6f, 1.2f), matWall);

            var rumorMarker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            rumorMarker.name = "SuspectedIntruderMarker";
            rumorMarker.transform.position = new Vector3(-6.5f, 0.8f, 6.0f);
            rumorMarker.transform.localScale = Vector3.one * 0.65f;
            rumorMarker.GetComponent<Renderer>().sharedMaterial = matBeacon;

            SpawnGuard("Guard_North_Scout", new Vector3(-5.0f, 0f, 4.0f), matGuardNorth, guardBp, hubComp, sched, lib, kThreat, kRumorConf, kFatigue, 0.72f, 0.90f, 0.25f);
            SpawnGuard("Guard_Mid_Relay", new Vector3(0.0f, 0f, 0.5f), matGuardMid, guardBp, hubComp, sched, lib, kThreat, kRumorConf, kFatigue, 0.38f, 0.62f, 0.35f);
            SpawnGuard("Guard_South_Captain", new Vector3(5.5f, 0f, -3.5f), matGuardSouth, guardBp, hubComp, sched, lib, kThreat, kRumorConf, kFatigue, 0.18f, 0.20f, 0.75f);

            string scenePath = $"{RootFolder}/LivingWorldShowcase.unity";
            EditorSceneManager.SaveScene(scene, scenePath);
            AssetDatabase.SaveAssets();

            Selection.activeObject = guardBp;
            AliveBlueprintGraphWindow.OpenAsset(guardBp);
            Debug.Log($"[Alive] Created Living World & Beliefs Showcase ({scenePath}) — try Play Mode + Why Not? / What-If Scrubber or click '⚡ Simulate' for Graph Heatmap!");
        }

        private static ActivityNodeModel BuildLivingGuardRoot(
            AliveKeyLibraryAsset lib,
            AliveKeyEntry kThreat,
            AliveKeyEntry kRumorConf,
            AliveKeyEntry kFatigue,
            AliveKeyEntry kIntruderPos,
            AliveKeyEntry kHasTarget)
        {
            // Combat HFSM: Alert -> Engage
            var alertState = new FsmStateEntryModel
            {
                displayName = "Alert",
                activity = new DelayNodeModel { RawNodeId = "scan_perimeter" }
            };
            var engageState = new FsmStateEntryModel
            {
                displayName = "Engage",
                activity = new DelayNodeModel { RawNodeId = "engage_intruder" }
            };
            var trToEngage = new BoolFactTriggerModel { expectedValue = true };
            trToEngage.fact.SetLibraryEntry(lib, kHasTarget);
            var trBackToAlert = new BoolFactTriggerModel { expectedValue = false };
            trBackToAlert.fact.SetLibraryEntry(lib, kHasTarget);

            var combatFsm = new FsmNodeModel
            {
                RawNodeId = "combat_hfsm",
                InitialStateGuid = alertState.stateGuid
            };
            combatFsm.States.Add(alertState);
            combatFsm.States.Add(engageState);
            combatFsm.Transitions.Add(new FsmTransitionEntryModel
            {
                fromStateGuid = alertState.stateGuid,
                toStateGuid = engageState.stateGuid,
                trigger = trToEngage
            });
            combatFsm.Transitions.Add(new FsmTransitionEntryModel
            {
                fromStateGuid = engageState.stateGuid,
                toStateGuid = alertState.stateGuid,
                trigger = trBackToAlert
            });

            // Investigate Rumor + Share Beliefs sequence (one-shot sync -> gossip -> search)
            var syncBelief = new SyncVector3BeliefNodeModel { RawNodeId = "sync_intruder_belief", continuous = false };
            syncBelief.beliefKey.SetLibraryEntry(lib, kIntruderPos);
            syncBelief.outputConfidenceFact.SetLibraryEntry(lib, kRumorConf);

            var shareBeliefs = new ShareBeliefsNodeModel { RawNodeId = "gossip_to_squad" };
            var investigateSeq = new SequenceNodeModel { RawNodeId = "investigate_rumor_seq" };
            investigateSeq.Children.Add(syncBelief);
            investigateSeq.Children.Add(shareBeliefs);
            investigateSeq.Children.Add(new DelayNodeModel { RawNodeId = "search_area" });

            var util = new UtilitySelectorNodeModel { RawNodeId = "guard_utility_brain" };

            var threatCons = new FloatFactCurveConsiderationModel
            {
                minInput = 0f,
                maxInput = 1f,
                responseCurve = new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.5f, 0.45f), new Keyframe(1f, 1f))
            };
            threatCons.fact.SetLibraryEntry(lib, kThreat);

            util.Options.Add(new UtilityOptionEntryModel
            {
                optionId = "Combat Alert",
                weight = 1.15f,
                inertiaBonus = 0.14f,
                minCommitSeconds = 0.75,
                considerations = new List<UtilityConsiderationModel> { threatCons },
                activity = combatFsm
            });

            var rumorCons = new FloatFactCurveConsiderationModel
            {
                minInput = 0f,
                maxInput = 1f,
                responseCurve = new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.4f, 0.55f), new Keyframe(1f, 0.95f))
            };
            rumorCons.fact.SetLibraryEntry(lib, kRumorConf);

            util.Options.Add(new UtilityOptionEntryModel
            {
                optionId = "Investigate Rumor",
                weight = 1.0f,
                inertiaBonus = 0.12f,
                minCommitSeconds = 0.5,
                considerations = new List<UtilityConsiderationModel> { rumorCons },
                activity = investigateSeq
            });

            var fatigueCons = new FloatFactCurveConsiderationModel
            {
                minInput = 0f,
                maxInput = 1f,
                responseCurve = new AnimationCurve(new Keyframe(0f, 0.05f), new Keyframe(0.7f, 0.65f), new Keyframe(1f, 0.95f))
            };
            fatigueCons.fact.SetLibraryEntry(lib, kFatigue);

            util.Options.Add(new UtilityOptionEntryModel
            {
                optionId = "Rest at Post",
                weight = 0.95f,
                inertiaBonus = 0.15f,
                minCommitSeconds = 1.0,
                considerations = new List<UtilityConsiderationModel> { fatigueCons },
                activity = new DelayNodeModel { RawNodeId = "rest_at_post" }
            });

            util.Options.Add(new UtilityOptionEntryModel
            {
                optionId = "Patrol Courtyard",
                weight = 0.85f,
                inertiaBonus = 0.10f,
                considerations = new List<UtilityConsiderationModel> { new ConstantConsiderationModel { score = 0.42f } },
                activity = new DelayNodeModel { RawNodeId = "patrol_step" }
            });

            return util;
        }

        private static void SpawnGuard(
            string name,
            Vector3 pos,
            Material mat,
            AliveBlueprintAsset bp,
            AliveBeliefHubComponent hub,
            AliveSchedulerBehaviour sched,
            AliveKeyLibraryAsset lib,
            AliveKeyEntry kThreat,
            AliveKeyEntry kRumorConf,
            AliveKeyEntry kFatigue,
            float initThreat,
            float initRumor,
            float initFatigue)
        {
            var go = new GameObject(name);
            go.transform.position = pos;

            var body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            body.name = "Body";
            body.transform.SetParent(go.transform, false);
            body.transform.localPosition = new Vector3(0f, 1.0f, 0f);
            body.GetComponent<Renderer>().sharedMaterial = mat;

            var beliefComp = go.AddComponent<AliveBeliefAgentComponent>();
            beliefComp.beliefHub = hub;
            beliefComp.faction = "guards";

            var host = go.AddComponent<AliveAgentHost>();
            host.BlueprintAsset = bp;

            var bThreat = new FloatFactBinding { value = initThreat };
            bThreat.key.SetLibraryEntry(lib, kThreat);
            host.InitialFacts.Add(bThreat);

            var bRumor = new FloatFactBinding { value = initRumor };
            bRumor.key.SetLibraryEntry(lib, kRumorConf);
            host.InitialFacts.Add(bRumor);

            var bFatigue = new FloatFactBinding { value = initFatigue };
            bFatigue.key.SetLibraryEntry(lib, kFatigue);
            host.InitialFacts.Add(bFatigue);

            sched.RegisterHost(host);
        }

        private static AliveBlueprintAsset CreateOrUpdateBlueprint(string assetPath, ActivityNodeModel root)
        {
            var bp = AssetDatabase.LoadAssetAtPath<AliveBlueprintAsset>(assetPath);
            bool isNew = bp == null;
            if (bp == null) bp = ScriptableObject.CreateInstance<AliveBlueprintAsset>();
            bp.RootNode = root;
            bp.InvalidateCompiledCache();
            if (isNew) AssetDatabase.CreateAsset(bp, assetPath);
            else EditorUtility.SetDirty(bp);
            return bp;
        }

        private static AliveKeyEntry FindOrAdd(AliveKeyLibraryAsset lib, string displayName, string keyTypeId, string group, string stableId)
        {
            var existing = lib.FindByStableId(stableId);
            if (existing != null) return existing;
            foreach (var e in lib.Entries)
            {
                if (e.DisplayName == displayName && e.KeyTypeId == keyTypeId) return e;
            }

            return lib.AddEntry(displayName, keyTypeId, group, string.Empty, FactPersistence.Transient, stableId);
        }

        private static Material GetOrCreateMaterial(string matName, Color color)
        {
            string path = $"{MatFolder}/{matName}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat != null) return mat;

            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            mat = new Material(shader) { color = color };
            AssetDatabase.CreateAsset(mat, path);
            return mat;
        }

        private static void CreateBlock(Transform parent, string name, Vector3 pos, Vector3 scale, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.position = pos;
            go.transform.localScale = scale;
            go.GetComponent<Renderer>().sharedMaterial = mat;
        }
    }
}
