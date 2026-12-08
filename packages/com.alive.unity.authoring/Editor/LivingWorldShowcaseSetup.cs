#nullable enable
using System.Collections.Generic;
using System.IO;
using Alive.Core;
using Alive.Editor.Graph;
using Alive.FSM;
using Alive.Unity;
using Alive.Unity.Authoring;
using Alive.Unity.Navigation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Alive.Unity.Authoring.Editor
{
    /// <summary>
    /// 1-click generator for the Living World &amp; Beliefs Showcase scene:
    /// spawns a live moving Intruder and 3 patrolling/chasing/gossiping Guards on a baked Alive courtyard nav world.
    /// Demonstrates real 3D line-of-sight perception, subjective Belief&lt;T&gt; gossip arcs (cyan) &amp; on-site
    /// refutation arcs (crimson) visible in both Game View and Scene View, plus multi-paradigm Utility + HFSM
    /// brains ready for "Why Not?" + What-If Scrubber and Fast-Forward Simulation Lab Heatmap.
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
            var matVisor = GetOrCreateMaterial("Mat_GuardVisor", new Color(0.07f, 0.09f, 0.13f));
            var matBeacon = GetOrCreateMaterial("Mat_RumorMarker", new Color(0.95f, 0.28f, 0.38f));

            // 1. Key Library (zero magic strings)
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
            var kRumorPos = FindOrAdd(lib, "Rumored Intruder Pos", Vector3FactRef.TypeId, "Beliefs", "lw.rumor_pos");
            var kPatrolPos = FindOrAdd(lib, "Patrol Waypoint", Vector3FactRef.TypeId, "Navigation", "lw.patrol_pos");
            var kTargetDist = FindOrAdd(lib, "Intruder Distance", FloatFactRef.TypeId, "Perception", "lw.target_dist");
            var kHasTarget = FindOrAdd(lib, "Direct Visual Contact", BoolFactRef.TypeId, "Perception", "lw.has_target");
            EditorUtility.SetDirty(lib);

            // 2. Blueprints: Multi-Paradigm Guard + Moving Courtyard Intruder
            var guardBp = CreateOrUpdateBlueprint(
                $"{RootFolder}/LivingWorldGuardBlueprint.asset",
                BuildLivingGuardRoot(lib, kThreat, kRumorConf, kFatigue, kIntruderPos, kRumorPos, kPatrolPos, kTargetDist, kHasTarget));

            var intruderBp = CreateOrUpdateBlueprint(
                $"{RootFolder}/LivingWorldIntruderBlueprint.asset",
                BuildIntruderRoot(lib, kPatrolPos));

            // 3. Courtyard Scene with Navigation World, BeliefPropagationHub, Intruder & 3 Guards
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            if (Camera.main != null)
            {
                Camera.main.transform.position = new Vector3(0f, 13.5f, -15.0f);
                Camera.main.transform.LookAt(new Vector3(0f, 0.8f, 1.0f));
                Camera.main.backgroundColor = new Color(0.08f, 0.10f, 0.14f);
            }

            var sched = new GameObject("AliveScheduler").AddComponent<AliveSchedulerBehaviour>();
            var hubGo = new GameObject("AliveBeliefPropagationHub");
            var hubComp = hubGo.AddComponent<AliveBeliefHubComponent>();

            var envRoot = new GameObject("CourtyardGeometry");
            CreateBlock(envRoot.transform, "CourtyardFloor", new Vector3(0f, -0.5f, 0f), new Vector3(24f, 1f, 20f), matGround);
            CreateBlock(envRoot.transform, "NorthWall", new Vector3(0f, 1.5f, 9.5f), new Vector3(24f, 3f, 1f), matWall);
            CreateBlock(envRoot.transform, "WestCover", new Vector3(-4.5f, 1.0f, 1.8f), new Vector3(3.2f, 2.0f, 1.2f), matWall);
            CreateBlock(envRoot.transform, "EastCover", new Vector3(4.5f, 1.0f, -1.2f), new Vector3(3.2f, 2.0f, 1.2f), matWall);
            CreateBlock(envRoot.transform, "CenterPillar", new Vector3(0.0f, 1.1f, 3.8f), new Vector3(1.8f, 2.2f, 1.8f), matWall);

            Physics.SyncTransforms();

            // 4. Baked Courtyard Floor Navigation World (zero NavMesh bake needed)
            var navGo = new GameObject("AliveCourtyardNavWorld");
            var navWorld = navGo.AddComponent<AliveNavigationWorldComponent>();
            navWorld.worldBounds = new Bounds(new Vector3(0f, 1.4f, 0f), new Vector3(22f, 4.0f, 18f));
            navWorld.domainProviders.Clear();
            navWorld.domainProviders.Add(new SurfaceVoxelDomainProvider { cellSize = 0.85f, chunkCells = 8, allowWallAndCeiling = false });
            navWorld.autoLinkGenerators.Clear();

            string bakedPath = $"{RootFolder}/LivingWorldShowcase_NavData.asset";
            var bakedAsset = AssetDatabase.LoadAssetAtPath<AliveNavWorldDataAsset>(bakedPath);
            if (bakedAsset == null)
            {
                bakedAsset = ScriptableObject.CreateInstance<AliveNavWorldDataAsset>();
                AssetDatabase.CreateAsset(bakedAsset, bakedPath);
            }

            navWorld.bakedDataAsset = bakedAsset;
            navWorld.BakeIntoAsset(bakedAsset);
            EditorUtility.SetDirty(bakedAsset);

            // 5. Moving Intruder Agent (Layer 2 = Ignore Raycast -> VisionSensor default targetMask!)
            SpawnIntruder(new Vector3(-1.8f, 0f, 6.2f), matBeacon, matVisor, intruderBp, navWorld, sched);

            // 6. Three Patrol/Gossip/Refutation Guards
            SpawnGuard(
                "Guard_North_Scout",
                new Vector3(-5.5f, 0f, 4.2f),
                new Vector3(-1.8f, 0f, 6.2f),
                matGuardNorth,
                matVisor,
                guardBp,
                hubComp,
                navWorld,
                sched,
                lib,
                kThreat,
                kRumorConf,
                kFatigue,
                initThreat: 0.15f,
                initRumor: 0.0f,
                initFatigue: 0.15f,
                moveSpeed: 3.6f);

            SpawnGuard(
                "Guard_Mid_Relay",
                new Vector3(0.5f, 0f, 0.4f),
                new Vector3(-3.0f, 0f, 4.0f),
                matGuardMid,
                matVisor,
                guardBp,
                hubComp,
                navWorld,
                sched,
                lib,
                kThreat,
                kRumorConf,
                kFatigue,
                initThreat: 0.05f,
                initRumor: 0.0f,
                initFatigue: 0.25f,
                moveSpeed: 3.4f);

            SpawnGuard(
                "Guard_South_Captain",
                new Vector3(5.5f, 0f, -3.5f),
                new Vector3(0.5f, 0f, 0.4f),
                matGuardSouth,
                matVisor,
                guardBp,
                hubComp,
                navWorld,
                sched,
                lib,
                kThreat,
                kRumorConf,
                kFatigue,
                initThreat: 0.05f,
                initRumor: 0.0f,
                initFatigue: 0.55f,
                moveSpeed: 3.1f);

            string scenePath = $"{RootFolder}/LivingWorldShowcase.unity";
            EditorSceneManager.SaveScene(scene, scenePath);
            AssetDatabase.SaveAssets();

            Selection.activeObject = guardBp;
            AliveBlueprintGraphWindow.OpenAsset(guardBp);
            Debug.Log($"[Alive] Created Living World & Beliefs Showcase ({scenePath}) — press Play to watch guards spot the intruder, share cyan gossip arcs, investigate rumors, and broadcast crimson refutations! Open Graph Studio for Why Not? / What-If Scrubber or click '⚡ Simulate'.");
        }

        private static ActivityNodeModel BuildIntruderRoot(AliveKeyLibraryAsset lib, AliveKeyEntry kPatrolPos)
        {
            var sample = new SampleNavDomainPointNodeModel
            {
                RawNodeId = "intruder_pick_hideout",
                minRadius = 5.5f,
                maxRadius = 11.5f,
                verticalSpan = 1.5f,
                sample2DXY = false
            };
            sample.outputPointFact.SetLibraryEntry(lib, kPatrolPos);

            var nav = new NavigateToFactNodeModel
            {
                RawNodeId = "intruder_sneak_to_cover",
                arrivalRadius = 0.85f,
                sampleRadius = 3.0f,
                completeOnArrival = true
            };
            nav.destinationFact.SetLibraryEntry(lib, kPatrolPos);

            var seq = new SequenceNodeModel { RawNodeId = "intruder_evade_seq" };
            seq.Children.Add(sample);
            seq.Children.Add(nav);
            seq.Children.Add(new DelayNodeModel { RawNodeId = "intruder_peek_pause" });

            return new RepeatForeverNodeModel
            {
                RawNodeId = "intruder_loop",
                Child = seq
            };
        }

        private static ActivityNodeModel BuildLivingGuardRoot(
            AliveKeyLibraryAsset lib,
            AliveKeyEntry kThreat,
            AliveKeyEntry kRumorConf,
            AliveKeyEntry kFatigue,
            AliveKeyEntry kIntruderPos,
            AliveKeyEntry kRumorPos,
            AliveKeyEntry kPatrolPos,
            AliveKeyEntry kTargetDist,
            AliveKeyEntry kHasTarget)
        {
            // Branch A: Continuous 3D Vision Sensor + First-hand Belief Observation + Subjective Belief Sync
            var vision = new VisionSensorNodeModel
            {
                RawNodeId = "guard_vision",
                viewRadius = 8.5f,
                fovDegrees = 125f,
                targetMask = 1 << 2,
                occlusionMask = 1 << 0,
                memoryRetentionSeconds = 0.25f
            };
            vision.hasTargetFact.SetLibraryEntry(lib, kHasTarget);
            vision.targetPositionFact.SetLibraryEntry(lib, kIntruderPos);
            vision.targetDistanceFact.SetLibraryEntry(lib, kTargetDist);
            vision.optionalThreatFact.SetLibraryEntry(lib, kThreat);

            var observeBelief = new ObserveVector3BeliefNodeModel
            {
                RawNodeId = "observe_intruder_belief",
                confidence = 1.0f,
                sourceKind = "direct",
                continuous = true
            };
            observeBelief.positionFact.SetLibraryEntry(lib, kIntruderPos);
            observeBelief.optionalGateFact.SetLibraryEntry(lib, kHasTarget);

            var syncBelief = new SyncVector3BeliefNodeModel
            {
                RawNodeId = "sync_intruder_belief",
                minActiveConfidence = 0.12f,
                continuous = true
            };
            syncBelief.beliefKey.SetLibraryEntry(lib, kIntruderPos);
            syncBelief.outputPositionFact.SetLibraryEntry(lib, kRumorPos);
            syncBelief.outputConfidenceFact.SetLibraryEntry(lib, kRumorConf);

            var sensorBank = new ParallelNodeModel { RawNodeId = "sensors_and_beliefs" };
            sensorBank.Children.Add(vision);
            sensorBank.Children.Add(observeBelief);
            sensorBank.Children.Add(syncBelief);

            // Branch B: Multi-Paradigm Utility Selector -> [Combat HFSM, Investigate Rumor & Refute, Patrol, Rest]
            var alertMove = new NavigateToFactNodeModel
            {
                RawNodeId = "alert_pursue_last_known",
                arrivalRadius = 1.1f,
                sampleRadius = 3.0f,
                completeOnArrival = false
            };
            alertMove.destinationFact.SetLibraryEntry(lib, kRumorPos);

            var alertGossip = new ShareBeliefsNodeModel
            {
                RawNodeId = "alert_broadcast_gossip",
                shareRadius = 14.5f,
                confidenceRetention = 0.80f,
                repeatIntervalSeconds = 1.2f,
                continuous = true
            };

            var alertPar = new ParallelNodeModel { RawNodeId = "alert_chase_and_gossip" };
            alertPar.Children.Add(alertMove);
            alertPar.Children.Add(alertGossip);

            var engageMove = new NavigateToFactNodeModel
            {
                RawNodeId = "engage_pursue_intruder",
                arrivalRadius = 1.4f,
                sampleRadius = 3.0f,
                completeOnArrival = false
            };
            engageMove.destinationFact.SetLibraryEntry(lib, kIntruderPos);

            var engageGossip = new ShareBeliefsNodeModel
            {
                RawNodeId = "engage_broadcast_gossip",
                shareRadius = 14.5f,
                confidenceRetention = 0.85f,
                repeatIntervalSeconds = 1.0f,
                continuous = true
            };

            var engagePar = new ParallelNodeModel { RawNodeId = "engage_chase_and_call" };
            engagePar.Children.Add(engageMove);
            engagePar.Children.Add(engageGossip);

            var alertState = new FsmStateEntryModel { displayName = "Alert", activity = alertPar };
            var engageState = new FsmStateEntryModel { displayName = "Engage", activity = engagePar };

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

            // Investigate Rumor: relay gossip -> walk to rumored point -> search -> refute if empty
            var shareRumor = new ShareBeliefsNodeModel
            {
                RawNodeId = "gossip_to_squad",
                shareRadius = 14.5f,
                confidenceRetention = 0.78f,
                continuous = false
            };

            var moveToRumor = new NavigateToFactNodeModel
            {
                RawNodeId = "move_to_rumor",
                arrivalRadius = 1.15f,
                sampleRadius = 3.0f,
                completeOnArrival = true
            };
            moveToRumor.destinationFact.SetLibraryEntry(lib, kRumorPos);

            var refuteRumor = new RefuteVector3BeliefNodeModel
            {
                RawNodeId = "refute_empty_spot",
                broadcastRefutation = true,
                broadcastRadius = 18.0f
            };
            refuteRumor.beliefKey.SetLibraryEntry(lib, kIntruderPos);
            refuteRumor.optionalCancelIfTrueFact.SetLibraryEntry(lib, kHasTarget);

            var investigateSeq = new SequenceNodeModel { RawNodeId = "investigate_rumor_seq" };
            investigateSeq.Children.Add(shareRumor);
            investigateSeq.Children.Add(moveToRumor);
            investigateSeq.Children.Add(new DelayNodeModel { RawNodeId = "search_area" });
            investigateSeq.Children.Add(refuteRumor);

            // Patrol Courtyard: pick random floor point -> walk -> brief pause
            var samplePatrol = new SampleNavDomainPointNodeModel
            {
                RawNodeId = "pick_patrol_point",
                minRadius = 3.5f,
                maxRadius = 8.5f,
                verticalSpan = 1.5f,
                sample2DXY = false
            };
            samplePatrol.outputPointFact.SetLibraryEntry(lib, kPatrolPos);

            var walkPatrol = new NavigateToFactNodeModel
            {
                RawNodeId = "walk_patrol_route",
                arrivalRadius = 0.9f,
                sampleRadius = 3.0f,
                completeOnArrival = true
            };
            walkPatrol.destinationFact.SetLibraryEntry(lib, kPatrolPos);

            var patrolSeq = new SequenceNodeModel { RawNodeId = "patrol_courtyard_seq" };
            patrolSeq.Children.Add(samplePatrol);
            patrolSeq.Children.Add(walkPatrol);
            patrolSeq.Children.Add(new DelayNodeModel { RawNodeId = "patrol_step" });

            var util = new UtilitySelectorNodeModel { RawNodeId = "guard_utility_brain" };

            var threatCons = new FloatFactCurveConsiderationModel
            {
                minInput = 0f,
                maxInput = 1f,
                responseCurve = new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.45f, 0.50f), new Keyframe(1f, 1f))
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
                responseCurve = new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.35f, 0.58f), new Keyframe(1f, 0.96f))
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
                activity = patrolSeq
            });

            var root = new ParallelNodeModel { RawNodeId = "guard_living_brain" };
            root.Children.Add(sensorBank);
            root.Children.Add(util);
            return root;
        }

        private static void SpawnIntruder(
            Vector3 pos,
            Material bodyMat,
            Material visorMat,
            AliveBlueprintAsset bp,
            AliveNavigationWorldComponent navWorld,
            AliveSchedulerBehaviour sched)
        {
            var go = new GameObject("SuspectedIntruder")
            {
                layer = 2 // Ignore Raycast — matches VisionSensorNodeModel default targetMask (1 << 2)
            };
            go.transform.position = pos;

            var trigger = go.AddComponent<SphereCollider>();
            trigger.isTrigger = true;
            trigger.center = new Vector3(0f, 0.95f, 0f);
            trigger.radius = 0.55f;

            var body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            body.name = "Body";
            Object.DestroyImmediate(body.GetComponent<Collider>());
            body.transform.SetParent(go.transform, false);
            body.transform.localPosition = new Vector3(0f, 0.85f, 0f);
            body.transform.localScale = new Vector3(0.75f, 0.85f, 0.75f);
            body.GetComponent<Renderer>().sharedMaterial = bodyMat;

            var beacon = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            beacon.name = "AlertBeacon";
            Object.DestroyImmediate(beacon.GetComponent<Collider>());
            beacon.transform.SetParent(go.transform, false);
            beacon.transform.localPosition = new Vector3(0f, 2.05f, 0f);
            beacon.transform.localScale = Vector3.one * 0.34f;
            beacon.GetComponent<Renderer>().sharedMaterial = bodyMat;

            var visor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            visor.name = "Visor";
            Object.DestroyImmediate(visor.GetComponent<Collider>());
            visor.transform.SetParent(go.transform, false);
            visor.transform.localPosition = new Vector3(0f, 1.30f, 0.30f);
            visor.transform.localScale = new Vector3(0.42f, 0.16f, 0.18f);
            visor.GetComponent<Renderer>().sharedMaterial = visorMat;

            var motor = go.AddComponent<AliveSurfaceNavAgentComponent>();
            motor.navigationWorld = navWorld;
            motor.surfacePolicy = new FloorOnlyPolicyModel();
            motor.orientToSurfaceNormal = true;
            motor.agentRadius = 0.42f;
            motor.moveSpeed = 5.6f;

            var host = go.AddComponent<AliveAgentHost>();
            host.BlueprintAsset = bp;
            AssignScheduler(host, sched);
        }

        private static void SpawnGuard(
            string name,
            Vector3 pos,
            Vector3 lookAtPos,
            Material mat,
            Material visorMat,
            AliveBlueprintAsset bp,
            AliveBeliefHubComponent hub,
            AliveNavigationWorldComponent navWorld,
            AliveSchedulerBehaviour sched,
            AliveKeyLibraryAsset lib,
            AliveKeyEntry kThreat,
            AliveKeyEntry kRumorConf,
            AliveKeyEntry kFatigue,
            float initThreat,
            float initRumor,
            float initFatigue,
            float moveSpeed)
        {
            var go = new GameObject(name);
            go.transform.position = pos;
            Vector3 flatLook = new Vector3(lookAtPos.x, pos.y, lookAtPos.z);
            if ((flatLook - pos).sqrMagnitude > 0.01f)
            {
                go.transform.LookAt(flatLook);
            }

            var body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            body.name = "Body";
            Object.DestroyImmediate(body.GetComponent<Collider>());
            body.transform.SetParent(go.transform, false);
            body.transform.localPosition = new Vector3(0f, 1.0f, 0f);
            body.GetComponent<Renderer>().sharedMaterial = mat;

            var visor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            visor.name = "Visor";
            Object.DestroyImmediate(visor.GetComponent<Collider>());
            visor.transform.SetParent(go.transform, false);
            visor.transform.localPosition = new Vector3(0f, 1.48f, 0.38f);
            visor.transform.localScale = new Vector3(0.52f, 0.18f, 0.22f);
            visor.GetComponent<Renderer>().sharedMaterial = visorMat;

            var beliefComp = go.AddComponent<AliveBeliefAgentComponent>();
            beliefComp.beliefHub = hub;
            beliefComp.faction = "guards";

            var motor = go.AddComponent<AliveSurfaceNavAgentComponent>();
            motor.navigationWorld = navWorld;
            motor.surfacePolicy = new FloorOnlyPolicyModel();
            motor.orientToSurfaceNormal = true;
            motor.agentRadius = 0.45f;
            motor.moveSpeed = moveSpeed;

            var host = go.AddComponent<AliveAgentHost>();
            host.BlueprintAsset = bp;
            AssignScheduler(host, sched);

            var bThreat = new FloatFactBinding { value = initThreat };
            bThreat.key.SetLibraryEntry(lib, kThreat);
            host.InitialFacts.Add(bThreat);

            var bRumor = new FloatFactBinding { value = initRumor };
            bRumor.key.SetLibraryEntry(lib, kRumorConf);
            host.InitialFacts.Add(bRumor);

            var bFatigue = new FloatFactBinding { value = initFatigue };
            bFatigue.key.SetLibraryEntry(lib, kFatigue);
            host.InitialFacts.Add(bFatigue);
        }

        private static void AssignScheduler(AliveAgentHost host, AliveSchedulerBehaviour scheduler)
        {
            var so = new SerializedObject(host);
            var prop = so.FindProperty("scheduler");
            if (prop != null)
            {
                prop.objectReferenceValue = scheduler;
                so.ApplyModifiedPropertiesWithoutUndo();
            }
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
