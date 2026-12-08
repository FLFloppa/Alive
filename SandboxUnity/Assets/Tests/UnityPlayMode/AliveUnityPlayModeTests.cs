#nullable enable
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using Alive.Core;
using Alive.Navigation;
using Alive.Perception;
using Alive.Unity;
using Alive.Unity.Authoring;
using Alive.Unity.Navigation;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Alive.Unity.Tests.PlayMode
{
    public sealed class AliveUnityPlayModeTests
    {
        private readonly List<UnityEngine.Object> _created = new List<UnityEngine.Object>();

        [TearDown]
        public void TearDown()
        {
            for (int i = _created.Count - 1; i >= 0; i--)
            {
                if (_created[i] != null) UnityEngine.Object.Destroy(_created[i]);
            }

            _created.Clear();
        }

        private GameObject CreateBox(string name, Vector3 pos, Vector3 size)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.layer = 0;
            go.transform.position = pos;
            go.transform.localScale = size;
            _created.Add(go);
            return go;
        }

        [UnityTest]
        public IEnumerator AliveAgentHost_Lifecycle_HotReloadPreservesKnowledge_AndPoolReset()
        {
            var scoreKey = new FactKey<float>("test.playmode.score", FactPersistence.Persistent);

            var bpA = ScriptableObject.CreateInstance<AliveBlueprintAsset>();
            _created.Add(bpA);
            var seqA = new SequenceNodeModel { RawNodeId = "seq_a" };
            var setScore = new SetFloatFactNodeModel { RawNodeId = "set_score", value = 42f, clamp01 = false };
            setScore.targetFact.SetCodeKey(scoreKey.Id, "Score");
            seqA.Children.Add(setScore);
            seqA.Children.Add(new DelayNodeModel { RawNodeId = "hold_a" });
            bpA.RootNode = seqA;

            var bpB = ScriptableObject.CreateInstance<AliveBlueprintAsset>();
            _created.Add(bpB);
            bpB.RootNode = new RepeatForeverNodeModel
            {
                RawNodeId = "loop_b",
                Child = new DelayNodeModel { RawNodeId = "wait_b" }
            };

            var go = new GameObject("TestHost_Lifecycle");
            _created.Add(go);
            var host = go.AddComponent<AliveAgentHost>();
            host.BlueprintAsset = bpA;

            yield return null;
            yield return null;

            Assert.IsNotNull(host.Runtime);
            Assert.AreEqual(ActivityPhase.Running, host.Runtime!.RootPhase);
            Assert.AreEqual(42f, host.Runtime.Knowledge.BindRead(scoreKey).GetOrDefault(), 0.01f);

            // Live Blueprint Hot-Reload must preserve KnowledgeScope facts!
            host.BlueprintAsset = bpB;
            Assert.IsTrue(host.HotReloadBlueprint());
            yield return null;

            Assert.AreEqual(42f, host.Runtime.Knowledge.BindRead(scoreKey).GetOrDefault(), 0.01f,
                "HotReloadBlueprint must preserve live KnowledgeScope facts.");

            // SoftStop -> ForceAbort -> ResetForPool
            host.RequestSoftStop("test.stop");
            yield return null;
            host.TriggerForceAbort("test.abort");
            host.ResetForPool(reapplyInitialFacts: false, clearPersistentFacts: true);
            yield return null;

            Assert.AreEqual(0f, host.Runtime.Knowledge.BindRead(scoreKey).GetOrDefault(), 0.01f,
                "ResetForPool(clearPersistentFacts: true) must clear persistent facts cleanly.");
        }

        [UnityTest]
        public IEnumerator SixDofSpiderAgent_CrawlsWallAndAlignsSurfaceNormal_InPlayMode()
        {
            CreateBox("SpiderFloor", new Vector3(0f, -0.5f, 0f), new Vector3(14f, 1f, 14f));
            CreateBox("SpiderWall", new Vector3(3.5f, 2.5f, 0f), new Vector3(1.5f, 5.0f, 6.0f));
            Physics.SyncTransforms();

            var navGo = new GameObject("PlayNavWorld_Spider");
            _created.Add(navGo);
            var nav = navGo.AddComponent<AliveNavigationWorldComponent>();
            nav.autoInitializeOnAwake = false;
            nav.worldBounds = new Bounds(new Vector3(1f, 2.5f, 0f), new Vector3(14f, 7f, 14f));
            nav.domainProviders.Clear();
            nav.domainProviders.Add(new SurfaceVoxelDomainProvider { cellSize = 0.8f, allowWallAndCeiling = true });
            nav.autoLinkGenerators.Add(new SurfaceToSurfaceLeapGeneratorModel());
            nav.InitializeWorld(forceRebuildFromScene: true);

            var destKey = new FactKey<Vector3>("test.spider.goal");
            var bp = ScriptableObject.CreateInstance<AliveBlueprintAsset>();
            _created.Add(bp);
            var navNode = new NavigateToFactNodeModel
            {
                RawNodeId = "spider_climb",
                arrivalRadius = 0.65f,
                sampleRadius = 2.5f,
                completeOnArrival = true
            };
            navNode.destinationFact.SetCodeKey(destKey.Id, "Goal");
            bp.RootNode = navNode;

            var spiderGo = new GameObject("PlaySpiderAgent");
            _created.Add(spiderGo);
            spiderGo.transform.position = new Vector3(0.5f, 0.25f, 0f);

            var motor = spiderGo.AddComponent<AliveSurfaceNavAgentComponent>();
            motor.navigationWorld = nav;
            motor.agentRadius = 0.35f;
            motor.moveSpeed = 8.0f;
            motor.surfacePolicy = new AllSurfacesSpiderPolicyModel();
            motor.orientToSurfaceNormal = true;
            var leapAbility = new NavAbilityTagRef();
            leapAbility.SetCodeKey("nav.spider.leap", "Spider Leap");
            motor.abilities.Add(leapAbility);

            var host = spiderGo.AddComponent<AliveAgentHost>();
            host.BlueprintAsset = bp;

            yield return null;
            Assert.IsNotNull(host.Runtime);

            // Set goal high up on the vertical wall face!
            host.Runtime!.Knowledge.BindWrite(destKey).Set(new Vector3(2.65f, 3.6f, 0f));

            float maxYReached = spiderGo.transform.position.y;
            float minUpY = spiderGo.transform.up.y;
            float spiderDeadline = Time.time + 3.5f;
            int spiderFrames = 0;
            while (Time.time < spiderDeadline && spiderFrames++ < 2000)
            {
                yield return null;
                if (spiderGo.transform.position.y > maxYReached) maxYReached = spiderGo.transform.position.y;
                if (spiderGo.transform.up.y < minUpY) minUpY = spiderGo.transform.up.y;
                if (maxYReached > 2.4f && minUpY < 0.65f) break;
            }

            Assert.Greater(maxYReached, 1.8f, $"6-DOF spider should physically climb the vertical wall (maxY={maxYReached:F2}).");
            Assert.Less(minUpY, 0.85f, $"Spider transform.up should tilt toward the vertical wall normal (minUpY={minUpY:F2}).");
        }

        [UnityTest]
        public IEnumerator ThreeDFlyingDrone_NavigatesVolumetricOctree_InPlayMode()
        {
            CreateBox("DroneBarrier", new Vector3(0f, 3.0f, 0f), new Vector3(1.2f, 4.5f, 4.5f));
            Physics.SyncTransforms();

            var navGo = new GameObject("PlayNavWorld_Drone");
            _created.Add(navGo);
            var nav = navGo.AddComponent<AliveNavigationWorldComponent>();
            nav.autoInitializeOnAwake = false;
            nav.worldBounds = new Bounds(new Vector3(0f, 3.5f, 0f), new Vector3(14f, 8f, 14f));
            nav.domainProviders.Clear();
            nav.domainProviders.Add(new VolumetricOctreeDomainProvider { chunkSize = 7f, maxDepth = 3 });
            nav.InitializeWorld(forceRebuildFromScene: true);

            var destKey = new FactKey<Vector3>("test.drone.goal");
            var bp = ScriptableObject.CreateInstance<AliveBlueprintAsset>();
            _created.Add(bp);
            var navNode = new NavigateToFactNodeModel
            {
                RawNodeId = "drone_fly",
                arrivalRadius = 0.85f,
                sampleRadius = 3.0f,
                completeOnArrival = true
            };
            navNode.destinationFact.SetCodeKey(destKey.Id, "Goal");
            bp.RootNode = navNode;

            var droneGo = new GameObject("PlayDroneAgent");
            _created.Add(droneGo);
            droneGo.transform.position = new Vector3(-4.5f, 3.0f, 0f);

            var motor = droneGo.AddComponent<AliveSurfaceNavAgentComponent>();
            motor.navigationWorld = nav;
            motor.agentRadius = 0.4f;
            motor.moveSpeed = 10.0f;
            motor.surfacePolicy = new AirVolumeOnlyPolicyModel();
            motor.orientToSurfaceNormal = false;

            var host = droneGo.AddComponent<AliveAgentHost>();
            host.BlueprintAsset = bp;

            yield return null;
            Vector3 goal = new Vector3(4.5f, 3.0f, 0f);
            host.Runtime!.Knowledge.BindWrite(destKey).Set(goal);

            float droneDeadline = Time.time + 3.5f;
            int droneFrames = 0;
            while (Time.time < droneDeadline && droneFrames++ < 2000)
            {
                yield return null;
                if (Vector3.Distance(droneGo.transform.position, goal) < 1.5f) break;
            }

            Assert.Less(Vector3.Distance(droneGo.transform.position, goal), 2.0f,
                $"3D flying drone should fly around barrier and reach air goal (final pos={droneGo.transform.position}).");
        }

        [UnityTest]
        public IEnumerator HundredAgents_AiLodScheduler_PlayModeScaleAndStability()
        {
            var schedGo = new GameObject("TestScheduler_100");
            _created.Add(schedGo);
            var sched = schedGo.AddComponent<AliveSchedulerBehaviour>();

            var sharedBp = ScriptableObject.CreateInstance<AliveBlueprintAsset>();
            _created.Add(sharedBp);
            var counterKey = new FactKey<float>("test.scale.tick");
            var setStep = new SetFloatFactNodeModel { RawNodeId = "inc", value = 1f, addAsDelta = true, continuousPerSecond = true, clamp01 = false };
            setStep.targetFact.SetCodeKey(counterKey.Id, "TickAcc");
            sharedBp.RootNode = new RepeatForeverNodeModel { RawNodeId = "scale_loop", Child = setStep };

            const int agentCount = 100;
            var hosts = new List<AliveAgentHost>(agentCount);
            for (int i = 0; i < agentCount; i++)
            {
                var go = new GameObject($"ScaleAgent_{i:000}");
                go.transform.position = new Vector3((i % 10) * 2.5f, 0f, (i / 10) * 2.5f);
                _created.Add(go);

                var h = go.AddComponent<AliveAgentHost>();
                h.BlueprintAsset = sharedBp;
                sched.RegisterHost(h);
                hosts.Add(h);
            }

            // Warm-up frames
            yield return null;
            yield return null;

            var sw = Stopwatch.StartNew();
            const int measuredFrames = 30;
            for (int f = 0; f < measuredFrames; f++)
            {
                yield return null;
            }
            sw.Stop();

            int activeRunning = 0;
            for (int i = 0; i < hosts.Count; i++)
            {
                if (hosts[i].Runtime != null && hosts[i].Runtime!.RootPhase == ActivityPhase.Running)
                {
                    activeRunning++;
                }
            }

            Assert.AreEqual(agentCount, activeRunning, "All 100 pooled/scheduled agents must be Running cleanly.");
            double avgFrameMs = sw.Elapsed.TotalMilliseconds / measuredFrames;
            UnityEngine.Debug.Log($"[Alive.PlayModeScale] 100 agents × {measuredFrames} frames: avg frame time = {avgFrameMs:F2} ms");
            Assert.Less(avgFrameMs, 50.0, "100 scheduled agents must stay responsive well within frame budget.");
        }

        [UnityTest]
        public IEnumerator BeliefPropagationHub_SpreadsRumorAndRefutationBetweenSceneAgents_InPlayMode()
        {
            var hubGo = new GameObject("PlayTest_BeliefHub");
            _created.Add(hubGo);
            var hubComp = hubGo.AddComponent<AliveBeliefHubComponent>();

            var guardAGo = new GameObject("PlayTest_GuardA");
            guardAGo.transform.position = new Vector3(0f, 0f, 0f);
            _created.Add(guardAGo);
            var beliefA = guardAGo.AddComponent<AliveBeliefAgentComponent>();
            beliefA.beliefHub = hubComp;
            beliefA.faction = "guards";
            beliefA.hopDecayPenalty = 0.25f;

            var guardBGo = new GameObject("PlayTest_GuardB");
            guardBGo.transform.position = new Vector3(4f, 0f, 0f);
            _created.Add(guardBGo);
            var beliefB = guardBGo.AddComponent<AliveBeliefAgentComponent>();
            beliefB.beliefHub = hubComp;
            beliefB.faction = "guards";
            beliefB.hopDecayPenalty = 0.25f;

            yield return null;

            beliefA.EnsureRegistered();
            beliefB.EnsureRegistered();

            var intruderKey = new FactKey<Vector3>("test.playmode.intruder_pos");
            double t0 = Time.timeAsDouble;
            beliefA.Store.Observe(intruderKey, new Vector3(10f, 0f, 5f), confidence: 1.0f, nowSeconds: t0);

            int sent = hubComp.Hub.PropagateFrom(beliefA.Store.OwnerId, nowSeconds: t0 + 0.1, radius: 10f, confidenceRetention: 0.75f, maxHops: 2);
            Assert.GreaterOrEqual(sent, 1, "Guard A should gossip the sighting to nearby Guard B.");
            Assert.IsTrue(beliefB.Store.TryGet(intruderKey, out var heard), "Guard B must hold the relayed belief.");
            Assert.AreEqual(1, heard.Hops);
            Assert.Less(heard.Confidence, 0.99f, "Relayed belief confidence must decay by hop penalty.");
            Assert.IsFalse(heard.IsRefuted);

            // Guard B investigates the site and refutes the false rumor at t0 + 1.0
            beliefB.Store.Refute(intruderKey, t0 + 1.0);
            int refuted = hubComp.Hub.PropagateFrom(beliefB.Store.OwnerId, nowSeconds: t0 + 1.1, radius: 10f, confidenceRetention: 0.75f, maxHops: 2);
            Assert.GreaterOrEqual(refuted, 1);
            Assert.IsTrue(beliefA.Store.TryGet(intruderKey, out var afterRefute));
            Assert.IsTrue(afterRefute.IsRefuted, "Refutation tombstone should propagate back to Guard A.");
        }
    }
}
