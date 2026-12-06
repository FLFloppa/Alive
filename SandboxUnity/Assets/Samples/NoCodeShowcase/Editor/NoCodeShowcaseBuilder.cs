#nullable enable
using System.IO;
using Alive.Core;
using Alive.Editor.Graph;
using Alive.FSM;
using Alive.Unity;
using Alive.Unity.Authoring;
using Unity.AI.Navigation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;

namespace Alive.Sandbox.NoCodeShowcase.Editor
{
    /// <summary>
    /// Generates a 100% No-Code Designer Showcase under Assets/Samples/NoCodeShowcase/:
    /// - ShowcaseKeyLibrary.asset (zero-string typed keys)
    /// - CampfireRestBlueprint.asset (SmartObject interaction)
    /// - NoCodeGuardBlueprint.asset (Parallel: Vision + Fatigue + Utility[Patrol, Campfire SmartObject, Engage HFSM -> BT + EQS + Squad Token + Retreat])
    /// - Playable 3D scene where EVERY agent uses ONLY standard Alive components and ZERO custom C# agent scripts!
    /// </summary>
    public static class NoCodeShowcaseBuilder
    {
        private const string FolderPath = "Assets/Samples/NoCodeShowcase";
        private const string KeyLibPath = FolderPath + "/ShowcaseKeyLibrary.asset";
        private const string CampfireBpPath = FolderPath + "/CampfireRestBlueprint.asset";
        private const string GuardBpPath = FolderPath + "/NoCodeGuardBlueprint.asset";
        private const string ShowcaseRootName = "--- Alive 100% No-Code Designer Showcase ---";

        private const int DefaultOcclusionLayer = 0;
        private const int AgentBodyLayer = 2; // Ignore Raycast (clickable in Scene View, does not block LOS)
        private const int TargetLayer = 4;    // Built-in Unity Water layer (clean target separation without custom TagManager edits)

        [MenuItem("Tools/Alive/Samples/No-Code Designer Showcase", false, 101)]
        public static void SetupShowcase()
        {
            EnsureFolder(FolderPath);

            // 1. Build or update zero-string Key Library & Blueprints
            var keyLib = CreateOrUpdateKeyLibrary(
                out var kHasTarget,
                out var kTargetPos,
                out var kTargetDist,
                out var kThreat,
                out var kFatigue,
                out var kHealth,
                out var kTacticalSpot,
                out var kCampfireTag,
                out var kFlankToken,
                out var kAlertSignal);

            var campfireBp = CreateOrUpdateCampfireBlueprint(keyLib, kFatigue, kHealth);
            var guardBp = CreateOrUpdateGuardBlueprint(
                keyLib,
                kHasTarget,
                kTargetPos,
                kTargetDist,
                kThreat,
                kFatigue,
                kHealth,
                kTacticalSpot,
                kCampfireTag,
                kFlankToken,
                kAlertSignal);

            AssetDatabase.SaveAssets();

            // 2. Build clean 3D Showcase Arena in active scene (leaves DemoArena untouched if built separately)
            var existing = GameObject.Find(ShowcaseRootName);
            if (existing != null) Object.DestroyImmediate(existing);

            var root = new GameObject(ShowcaseRootName);
            var litShader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");

            // Ground
            var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.name = "ShowcaseGround";
            ground.layer = DefaultOcclusionLayer;
            ground.transform.SetParent(root.transform);
            ground.transform.localScale = new Vector3(3.6f, 1f, 3.6f);
            SetColor(ground, litShader, new Color(0.18f, 0.21f, 0.24f));

            // 4 Cover Walls (on Default layer for honest Vision LOS & EQS cover/flank occlusion)
            Vector3[] coverSpots =
            {
                new Vector3(-6.5f, 1.0f, -4.5f),
                new Vector3(6.5f, 1.0f, -4.5f),
                new Vector3(-6.5f, 1.0f, 5.0f),
                new Vector3(6.5f, 1.0f, 5.0f)
            };

            for (int i = 0; i < coverSpots.Length; i++)
            {
                var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
                wall.name = $"CoverWall_{i + 1}";
                wall.layer = DefaultOcclusionLayer;
                wall.transform.SetParent(root.transform);
                wall.transform.position = coverSpots[i];
                wall.transform.localScale = new Vector3(3.2f, 2.0f, 1.2f);
                SetColor(wall, litShader, new Color(0.34f, 0.38f, 0.43f));
            }

            // Bake NavMesh
            var navSurface = ground.AddComponent<NavMeshSurface>();
            navSurface.collectObjects = CollectObjects.All;
            navSurface.BuildNavMesh();

            // Scheduler (AI LOD + Time-Slicing)
            var schedGo = new GameObject("AliveScheduler");
            schedGo.transform.SetParent(root.transform);
            var scheduler = schedGo.AddComponent<AliveSchedulerBehaviour>();

            // Smart Object World + 2 Campfires (100% no-code AliveSmartObjectComponent!)
            var worldGo = new GameObject("AliveSmartObjectWorld");
            worldGo.transform.SetParent(root.transform);
            worldGo.AddComponent<AliveSmartObjectWorldComponent>();

            CreateCampfire(root.transform, litShader, "Campfire_West", new Vector3(-11f, 0f, 0f), keyLib, kCampfireTag, campfireBp);
            CreateCampfire(root.transform, litShader, "Campfire_East", new Vector3(11f, 0f, 0f), keyLib, kCampfireTag, campfireBp);

            // Virtual Squad Host (100% no-code AliveSquadHostComponent with Flank Token pool!)
            var squadGo = new GameObject("GuardSquad_Alpha");
            squadGo.transform.SetParent(root.transform);
            var squadHost = squadGo.AddComponent<AliveSquadHostComponent>();
            var flankCfg = new SquadTokenPoolConfigEntry { capacity = 2, cooldownSeconds = 1.5 };
            flankCfg.token.SetLibraryEntry(keyLib, kFlankToken);
            squadHost.TokenPoolConfigs.Add(flankCfg);
            EditorUtility.SetDirty(squadHost);

            // Interactive Target Marker (move it in Scene View with the Move tool in Play Mode!)
            var targetGo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            targetGo.name = "InteractiveTarget (Move Me In Play Mode)";
            targetGo.layer = TargetLayer;
            targetGo.transform.SetParent(root.transform);
            targetGo.transform.position = new Vector3(0f, 1.0f, 11.5f);
            targetGo.transform.localScale = new Vector3(1.1f, 1.1f, 1.1f);
            SetColor(targetGo, litShader, new Color(1.0f, 0.85f, 0.20f));
            scheduler.ObserverTarget = targetGo.transform;

            // 4 No-Code Guards — ZERO custom C# agent scripts!
            Vector3[] guardSpots =
            {
                new Vector3(-9.5f, 1f, -9.5f),
                new Vector3(9.5f, 1f, -9.5f),
                new Vector3(-9.5f, 1f, 8.5f),
                new Vector3(9.5f, 1f, 8.5f)
            };

            GameObject? firstGuard = null;
            for (int i = 0; i < guardSpots.Length; i++)
            {
                var guardGo = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                guardGo.name = $"NoCodeGuard_{i + 1:00}";
                guardGo.layer = AgentBodyLayer;
                guardGo.transform.SetParent(root.transform);
                guardGo.transform.position = guardSpots[i];
                SetColor(guardGo, litShader, new Color(0.22f, 0.50f, 0.88f));

                // Clean forward visor so LookAtFact & movement facing read clearly in 3D
                var visor = GameObject.CreatePrimitive(PrimitiveType.Cube);
                visor.name = "Visor";
                visor.layer = AgentBodyLayer;
                Object.DestroyImmediate(visor.GetComponent<Collider>());
                visor.transform.SetParent(guardGo.transform);
                visor.transform.localPosition = new Vector3(0f, 0.36f, 0.44f);
                visor.transform.localScale = new Vector3(0.58f, 0.20f, 0.24f);
                SetColor(visor, litShader, new Color(0.55f, 0.92f, 1.0f));

                var nav = guardGo.AddComponent<NavMeshAgent>();
                nav.speed = 4.2f;
                nav.angularSpeed = 360f;
                nav.acceleration = 14f;

                var host = guardGo.AddComponent<AliveAgentHost>();
                host.BlueprintAsset = guardBp;
                host.SetScheduler(scheduler);

                // Seed Initial Knowledge Facts via open polymorphic AliveFactBinding list!
                var healthInit = new FloatFactBinding { value = 1.0f };
                healthInit.key.SetLibraryEntry(keyLib, kHealth);
                host.InitialFacts.Add(healthInit);

                var fatigueInit = new FloatFactBinding { value = i == 0 ? 0.68f : 0.15f + i * 0.14f };
                fatigueInit.key.SetLibraryEntry(keyLib, kFatigue);
                host.InitialFacts.Add(fatigueInit);

                guardGo.AddComponent<AliveNavMeshBodyComponent>();
                guardGo.AddComponent<AliveSmartObjectUserComponent>();
                var squadMember = guardGo.AddComponent<AliveSquadMemberComponent>();
                squadMember.SquadHost = squadHost;

                EditorUtility.SetDirty(host);
                EditorUtility.SetDirty(squadMember);
                firstGuard ??= guardGo;
            }

            // Position Main Camera for a crisp overview if present
            if (Camera.main != null)
            {
                Camera.main.transform.position = new Vector3(0f, 18f, -19f);
                Camera.main.transform.LookAt(new Vector3(0f, 0f, 1f));
            }

            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());

            if (firstGuard != null)
            {
                Selection.activeGameObject = firstGuard;
            }

            AliveBlueprintGraphWindow.OpenAsset(guardBp);
            Debug.Log(
                "[Alive] 100% No-Code Designer Showcase ready! Press Play, click any NoCodeGuard_01..04 to watch Live Graph Overlay + Utility Score Bars + FSM arrows, drag Health/Fatigue sliders in 'Live Facts & Signals', or drag 'InteractiveTarget' in Scene View!");
        }

        private static AliveKeyLibraryAsset CreateOrUpdateKeyLibrary(
            out AliveKeyEntry hasTarget,
            out AliveKeyEntry targetPos,
            out AliveKeyEntry targetDist,
            out AliveKeyEntry threat,
            out AliveKeyEntry fatigue,
            out AliveKeyEntry health,
            out AliveKeyEntry tacticalSpot,
            out AliveKeyEntry campfireTag,
            out AliveKeyEntry flankToken,
            out AliveKeyEntry alertSignal)
        {
            var lib = AssetDatabase.LoadAssetAtPath<AliveKeyLibraryAsset>(KeyLibPath);
            bool isNew = lib == null;
            if (lib == null)
            {
                lib = ScriptableObject.CreateInstance<AliveKeyLibraryAsset>();
                lib.DomainName = "Showcase";
            }

            AliveKeyEntry FindOrAdd(string name, string keyTypeId, string group, string desc)
            {
                for (int i = 0; i < lib.Entries.Count; i++)
                {
                    if (lib.Entries[i].DisplayName == name && lib.Entries[i].KeyTypeId == keyTypeId)
                    {
                        return lib.Entries[i];
                    }
                }

                return lib.AddEntry(name, keyTypeId, group, desc);
            }

            hasTarget = FindOrAdd("Has Target", BoolFactRef.TypeId, "Perception", "True while InteractiveTarget is visible");
            targetPos = FindOrAdd("Target Position", Vector3FactRef.TypeId, "Perception", "Last seen target world position");
            targetDist = FindOrAdd("Target Distance", FloatFactRef.TypeId, "Perception", "Distance to visible target");
            threat = FindOrAdd("Threat Level", FloatFactRef.TypeId, "Combat", "0..1 perceived danger level");
            fatigue = FindOrAdd("Fatigue", FloatFactRef.TypeId, "Needs", "0..1 tiredness driving Campfire Rest");
            health = FindOrAdd("Health", FloatFactRef.TypeId, "Vitals", "0..1 health (<0.3 triggers ForceAbort Retreat)");
            tacticalSpot = FindOrAdd("Tactical Spot", Vector3FactRef.TypeId, "Tactics", "EQS chosen flank position");
            campfireTag = FindOrAdd("Campfire Rest", SmartTagRef.TypeId, "World", "Rest & warm up Smart Object");
            flankToken = FindOrAdd("Flank Token", TokenRef.TypeId, "Squad", "Squad flanking attack token");
            alertSignal = FindOrAdd("Alert Pulse", IntSignalRef.TypeId, "Signals", "Manual or scripted alert impulse");

            if (isNew) AssetDatabase.CreateAsset(lib, KeyLibPath);
            else EditorUtility.SetDirty(lib);
            return lib;
        }

        private static AliveBlueprintAsset CreateOrUpdateCampfireBlueprint(
            AliveKeyLibraryAsset lib,
            AliveKeyEntry kFatigue,
            AliveKeyEntry kHealth)
        {
            var restDelay = new DelayNodeModel { RawNodeId = "warm_up_at_fire" };
            var resetFatigue = new SetFloatFactNodeModel { RawNodeId = "restore_stamina", value = 0.0f, addAsDelta = false, clamp01 = true };
            resetFatigue.targetFact.SetLibraryEntry(lib, kFatigue);
            var healFull = new SetFloatFactNodeModel { RawNodeId = "restore_health", value = 1.0f, addAsDelta = false, clamp01 = true };
            healFull.targetFact.SetLibraryEntry(lib, kHealth);

            var seq = new SequenceNodeModel { RawNodeId = "campfire_rest_sequence" };
            seq.Children.Add(restDelay);
            seq.Children.Add(resetFatigue);
            seq.Children.Add(healFull);

            var bp = AssetDatabase.LoadAssetAtPath<AliveBlueprintAsset>(CampfireBpPath);
            bool isNew = bp == null;
            if (bp == null) bp = ScriptableObject.CreateInstance<AliveBlueprintAsset>();
            bp.RootNode = seq;

            if (isNew) AssetDatabase.CreateAsset(bp, CampfireBpPath);
            else EditorUtility.SetDirty(bp);
            return bp;
        }

        private static AliveBlueprintAsset CreateOrUpdateGuardBlueprint(
            AliveKeyLibraryAsset lib,
            AliveKeyEntry kHasTarget,
            AliveKeyEntry kTargetPos,
            AliveKeyEntry kTargetDist,
            AliveKeyEntry kThreat,
            AliveKeyEntry kFatigue,
            AliveKeyEntry kHealth,
            AliveKeyEntry kTacticalSpot,
            AliveKeyEntry kCampfireTag,
            AliveKeyEntry kFlankToken,
            AliveKeyEntry kAlertSignal)
        {
            // 1. Background 3D Vision Sensor
            var vision = new VisionSensorNodeModel
            {
                RawNodeId = "vision_3d_sensor",
                viewRadius = 15f,
                fovDegrees = 160f,
                targetMask = 1 << TargetLayer,
                occlusionMask = 1 << DefaultOcclusionLayer
            };
            vision.hasTargetFact.SetLibraryEntry(lib, kHasTarget);
            vision.targetPositionFact.SetLibraryEntry(lib, kTargetPos);
            vision.targetDistanceFact.SetLibraryEntry(lib, kTargetDist);
            vision.optionalThreatFact.SetLibraryEntry(lib, kThreat);

            // 2. Background Fatigue Accumulation
            var fatigueGain = new SetFloatFactNodeModel
            {
                RawNodeId = "fatigue_tick",
                value = 0.035f,
                continuousPerSecond = true,
                clamp01 = true
            };
            fatigueGain.targetFact.SetLibraryEntry(lib, kFatigue);

            // 3A. Utility Option: Patrol Area
            var patrolNode = new PatrolAroundHomeNodeModel
            {
                RawNodeId = "patrol_home",
                patrolRadius = 7.5f,
                speed = 3.2f,
                waitAtPointSeconds = 1.0f,
                intentPriority = 10f
            };
            var patrolOpt = new UtilityOptionEntryModel
            {
                optionId = "Patrol Area",
                considerations = new System.Collections.Generic.List<UtilityConsiderationModel>
                {
                    new ConstantConsiderationModel { score = 0.34f }
                },
                inertiaBonus = 0.05f,
                activity = patrolNode
            };

            // 3B. Utility Option: Rest at Campfire (Smart Object + Native AnimationCurve!)
            var campfireUse = new UseSmartObjectNodeModel { RawNodeId = "use_campfire_slot" };
            campfireUse.SmartTag.SetLibraryEntry(lib, kCampfireTag);

            var restCurve = new AnimationCurve(
                new Keyframe(0.0f, 0.0f),
                new Keyframe(0.50f, 0.12f),
                new Keyframe(0.75f, 0.72f),
                new Keyframe(1.0f, 0.92f));

            var restConsideration = new FloatFactCurveConsiderationModel { responseCurve = restCurve };
            restConsideration.fact.SetLibraryEntry(lib, kFatigue);
            var restOpt = new UtilityOptionEntryModel
            {
                optionId = "Rest at Campfire",
                considerations = new System.Collections.Generic.List<UtilityConsiderationModel> { restConsideration },
                inertiaBonus = 0.16f,
                cooldownSeconds = 2.0,
                activity = campfireUse
            };

            // 3C. Utility Option: Engage Threat (HFSM -> Investigate ⇄ Combat [BT: Token + EQS Flank / Direct Chase] + AnyState Retreat!)
            // Investigate State
            var invMove = new MoveToFactNodeModel
            {
                RawNodeId = "move_to_last_seen",
                speed = 4.0f,
                stoppingDistance = 1.2f,
                intentPriority = 28f,
                completeOnArrival = true
            };
            invMove.destinationFact.SetLibraryEntry(lib, kTargetPos);

            var invSeq = new SequenceNodeModel { RawNodeId = "investigate_seq" };
            invSeq.Children.Add(invMove);
            invSeq.Children.Add(new DelayNodeModel { RawNodeId = "scan_area" });

            // Combat State (Behavior Tree with Composable Atomic EQS Flank under Squad Token + Direct Chase fallback)
            var eqsGen = new NavMeshRingGeneratorModel
            {
                innerRadius = 3.5f,
                outerRadius = 7.5f,
                rings = 2,
                pointsPerRing = 10
            };
            eqsGen.optionalAnchorFact.SetLibraryEntry(lib, kTargetPos);

            var eqsLosFilter = new LineOfSightSpatialFilterModel
            {
                occlusionMask = 1 << DefaultOcclusionLayer,
                requireBlockedLos = false
            };
            eqsLosFilter.referenceTargetFact.SetLibraryEntry(lib, kTargetPos);

            var eqsDistScorer = new DistanceToFactScorerModel
            {
                maxDistance = 14f,
                preferCloser = true,
                weight = 0.65f
            };
            eqsDistScorer.referenceTargetFact.SetLibraryEntry(lib, kTargetPos);

            var eqsFlankScorer = new FlankAngleScorerModel { weight = 1.0f };
            eqsFlankScorer.referenceTargetFact.SetLibraryEntry(lib, kTargetPos);

            var eqsFlank = new SpatialQueryNodeModel
            {
                RawNodeId = "eqs_find_flank",
                generator = eqsGen,
                filters = new System.Collections.Generic.List<SpatialFilterModel> { eqsLosFilter },
                scorers = new System.Collections.Generic.List<SpatialScorerModel> { eqsDistScorer, eqsFlankScorer },
                maxEvaluationsPerTick = 8,
                topKRandomPool = 3
            };
            eqsFlank.outputSpotFact.SetLibraryEntry(lib, kTacticalSpot);

            var moveToFlank = new MoveToFactNodeModel
            {
                RawNodeId = "move_to_flank_spot",
                speed = 5.2f,
                stoppingDistance = 0.9f,
                intentPriority = 40f,
                completeOnArrival = true
            };
            moveToFlank.destinationFact.SetLibraryEntry(lib, kTacticalSpot);

            var lookFlank = new LookAtFactNodeModel { RawNodeId = "aim_at_target", turnSpeedDegrees = 420f, intentPriority = 35f };
            lookFlank.targetPositionFact.SetLibraryEntry(lib, kTargetPos);

            var flankSeq = new SequenceNodeModel { RawNodeId = "flank_maneuver_seq" };
            flankSeq.Children.Add(eqsFlank);
            flankSeq.Children.Add(moveToFlank);
            flankSeq.Children.Add(new DelayNodeModel { RawNodeId = "hold_flank_fire" });

            var flankPar = new ParallelNodeModel { RawNodeId = "flank_and_aim" };
            flankPar.Children.Add(flankSeq);
            flankPar.Children.Add(lookFlank);

            var tokenBranch = new AcquireTokenNodeModel
            {
                RawNodeId = "claim_flank_token",
                Child = flankPar
            };
            tokenBranch.Token.SetLibraryEntry(lib, kFlankToken);

            var chaseMove = new MoveToFactNodeModel
            {
                RawNodeId = "direct_chase",
                speed = 4.8f,
                stoppingDistance = 2.4f,
                intentPriority = 32f,
                completeOnArrival = false
            };
            chaseMove.destinationFact.SetLibraryEntry(lib, kTargetPos);

            var chaseLook = new LookAtFactNodeModel { RawNodeId = "track_target", turnSpeedDegrees = 360f, intentPriority = 25f };
            chaseLook.targetPositionFact.SetLibraryEntry(lib, kTargetPos);

            var chaseFallback = new ParallelNodeModel { RawNodeId = "press_target_fallback" };
            chaseFallback.Children.Add(chaseMove);
            chaseFallback.Children.Add(chaseLook);

            var combatBt = new BtSelectorNodeModel { RawNodeId = "combat_bt" };
            combatBt.Children.Add(tokenBranch);
            combatBt.Children.Add(chaseFallback);

            // Retreat State (Flee from target when Health < 0.30!)
            var retreatFlee = new FleeFromFactNodeModel
            {
                RawNodeId = "retreat_flee",
                fleeDistance = 10f,
                speed = 5.8f,
                intentPriority = 55f
            };
            retreatFlee.threatPositionFact.SetLibraryEntry(lib, kTargetPos);

            // Assemble HFSM with deterministic stateGuids so sidecar layout stays stable across rebuilds
            var stInvestigate = new FsmStateEntryModel { stateGuid = "sc_inv01", displayName = "Investigate", activity = invSeq };
            var stCombat = new FsmStateEntryModel { stateGuid = "sc_cmb02", displayName = "Combat", activity = combatBt };
            var stRetreat = new FsmStateEntryModel { stateGuid = "sc_ret03", displayName = "Retreat", activity = retreatFlee };

            var trigInvToCombat = new BoolFactTriggerModel { expectedValue = true };
            trigInvToCombat.fact.SetLibraryEntry(lib, kHasTarget);
            var trInvToCombat = new FsmTransitionEntryModel
            {
                fromStateGuid = stInvestigate.stateGuid,
                toStateGuid = stCombat.stateGuid,
                trigger = trigInvToCombat,
                interruptMode = FsmInterruptMode.SoftStop
            };

            var trigCombatToInv = new BoolFactTriggerModel { expectedValue = false };
            trigCombatToInv.fact.SetLibraryEntry(lib, kHasTarget);
            var trCombatToInv = new FsmTransitionEntryModel
            {
                fromStateGuid = stCombat.stateGuid,
                toStateGuid = stInvestigate.stateGuid,
                trigger = trigCombatToInv,
                interruptMode = FsmInterruptMode.SoftStop
            };

            var trigAnyToRetreat = new FloatFactTriggerModel
            {
                comparison = AliveComparisonOp.LessThan,
                threshold = 0.30f
            };
            trigAnyToRetreat.fact.SetLibraryEntry(lib, kHealth);
            var trAnyToRetreat = new FsmTransitionEntryModel
            {
                fromStateGuid = string.Empty, // AnyState!
                toStateGuid = stRetreat.stateGuid,
                trigger = trigAnyToRetreat,
                interruptMode = FsmInterruptMode.ForceAbort
            };

            var trigRetreatToInv = new FloatFactTriggerModel
            {
                comparison = AliveComparisonOp.GreaterOrEqual,
                threshold = 0.55f
            };
            trigRetreatToInv.fact.SetLibraryEntry(lib, kHealth);
            var trRetreatToInv = new FsmTransitionEntryModel
            {
                fromStateGuid = stRetreat.stateGuid,
                toStateGuid = stInvestigate.stateGuid,
                trigger = trigRetreatToInv,
                interruptMode = FsmInterruptMode.SoftStop
            };

            var trigAlertSignal = new IntSignalTriggerModel();
            trigAlertSignal.signal.SetLibraryEntry(lib, kAlertSignal);
            var trAlertSignal = new FsmTransitionEntryModel
            {
                fromStateGuid = stInvestigate.stateGuid,
                toStateGuid = stCombat.stateGuid,
                trigger = trigAlertSignal,
                interruptMode = FsmInterruptMode.ForceAbort
            };

            var engageFsm = new FsmNodeModel
            {
                RawNodeId = "engage_hfsm",
                InitialStateGuid = stInvestigate.stateGuid
            };
            engageFsm.States.Add(stInvestigate);
            engageFsm.States.Add(stCombat);
            engageFsm.States.Add(stRetreat);
            engageFsm.Transitions.Add(trInvToCombat);
            engageFsm.Transitions.Add(trCombatToInv);
            engageFsm.Transitions.Add(trAnyToRetreat);
            engageFsm.Transitions.Add(trRetreatToInv);
            engageFsm.Transitions.Add(trAlertSignal);

            var threatConsideration = new FloatFactCurveConsiderationModel
            {
                responseCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f)
            };
            threatConsideration.fact.SetLibraryEntry(lib, kThreat);
            var engageOpt = new UtilityOptionEntryModel
            {
                optionId = "Engage Threat",
                considerations = new System.Collections.Generic.List<UtilityConsiderationModel> { threatConsideration },
                weight = 1.15f,
                inertiaBonus = 0.14f,
                activity = engageFsm
            };

            var brainUtility = new UtilitySelectorNodeModel { RawNodeId = "guard_brain_utility" };
            brainUtility.Options.Add(patrolOpt);
            brainUtility.Options.Add(restOpt);
            brainUtility.Options.Add(engageOpt);

            // Root Parallel combining Vision + Fatigue + Utility Brain
            var rootParallel = new ParallelNodeModel { RawNodeId = "nocode_guard_root" };
            rootParallel.Children.Add(vision);
            rootParallel.Children.Add(fatigueGain);
            rootParallel.Children.Add(brainUtility);

            var bp = AssetDatabase.LoadAssetAtPath<AliveBlueprintAsset>(GuardBpPath);
            bool isNew = bp == null;
            if (bp == null) bp = ScriptableObject.CreateInstance<AliveBlueprintAsset>();
            bp.RootNode = rootParallel;

            if (isNew) AssetDatabase.CreateAsset(bp, GuardBpPath);
            else EditorUtility.SetDirty(bp);
            return bp;
        }

        private static void CreateCampfire(
            Transform parent,
            Shader? litShader,
            string name,
            Vector3 position,
            AliveKeyLibraryAsset lib,
            AliveKeyEntry tagEntry,
            AliveBlueprintAsset interactionBp)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = name;
            go.layer = AgentBodyLayer;
            go.transform.SetParent(parent);
            go.transform.position = position + new Vector3(0f, 0.3f, 0f);
            go.transform.localScale = new Vector3(1.5f, 0.3f, 1.5f);
            SetColor(go, litShader, new Color(0.95f, 0.45f, 0.12f));

            var flame = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            flame.name = "FlameGlow";
            flame.layer = AgentBodyLayer;
            Object.DestroyImmediate(flame.GetComponent<Collider>());
            flame.transform.SetParent(go.transform);
            flame.transform.localPosition = new Vector3(0f, 1.4f, 0f);
            flame.transform.localScale = new Vector3(0.55f, 1.4f, 0.55f);
            SetColor(flame, litShader, new Color(1.0f, 0.78f, 0.22f));

            // Warm point light for inviting campfire atmosphere
            var lightGo = new GameObject("CampfireLight");
            lightGo.transform.SetParent(go.transform);
            lightGo.transform.localPosition = new Vector3(0f, 2.2f, 0f);
            var ptLight = lightGo.AddComponent<Light>();
            ptLight.type = LightType.Point;
            ptLight.color = new Color(1.0f, 0.62f, 0.22f);
            ptLight.intensity = 6.5f;
            ptLight.range = 9.5f;

            var smartObj = go.AddComponent<AliveSmartObjectComponent>();
            smartObj.SmartTag.SetLibraryEntry(lib, tagEntry);
            smartObj.InteractionBlueprint = interactionBp;
            EditorUtility.SetDirty(smartObj);
        }

        private static void EnsureFolder(string assetFolderPath)
        {
            if (AssetDatabase.IsValidFolder(assetFolderPath)) return;
            string parent = Path.GetDirectoryName(assetFolderPath)!.Replace('\\', '/');
            string leaf = Path.GetFileName(assetFolderPath);
            if (!AssetDatabase.IsValidFolder(parent)) EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, leaf);
        }

        private static void SetColor(GameObject go, Shader? shader, Color color)
        {
            var renderer = go.GetComponent<Renderer>();
            if (renderer == null || shader == null) return;
            var mat = new Material(shader);
            mat.color = color;
            renderer.sharedMaterial = mat;
        }
    }
}
