#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Alive.Core;
using Alive.Navigation;
using Alive.Unity;
using Alive.Unity.Authoring;
using Alive.Unity.Editor;
using Alive.Unity.Navigation;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Alive.Unity.Tests.EditMode
{
    public sealed class AliveUnityEditModeTests
    {
        private static readonly Vector3 TestOrigin = new Vector3(400f, 0f, 400f);
        private readonly List<UnityEngine.Object> _createdObjects = new List<UnityEngine.Object>();
        private readonly List<string> _createdAssetPaths = new List<string>();

        [TearDown]
        public void TearDown()
        {
            for (int i = _createdObjects.Count - 1; i >= 0; i--)
            {
                if (_createdObjects[i] != null)
                {
                    UnityEngine.Object.DestroyImmediate(_createdObjects[i]);
                }
            }

            _createdObjects.Clear();

            for (int i = 0; i < _createdAssetPaths.Count; i++)
            {
                AssetDatabase.DeleteAsset(_createdAssetPaths[i]);
            }

            _createdAssetPaths.Clear();
            Physics.SyncTransforms();
        }

        private GameObject CreateBox(string name, Vector3 localPos, Vector3 size)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.layer = 0;
            go.transform.position = TestOrigin + localPos;
            go.transform.localScale = size;
            _createdObjects.Add(go);
            return go;
        }

        private T TrackAsset<T>(T obj) where T : UnityEngine.Object
        {
            _createdObjects.Add(obj);
            return obj;
        }

        [Test]
        public void SurfaceVoxelNavDomain_SamplesAllBlockHeights_NoBlindBand()
        {
            // Floor + blocks at 1.2m, 2.0m, 3.3m + floating elevated block at 2.32..4.32m
            CreateBox("TestFloor", new Vector3(0f, -0.5f, 0f), new Vector3(16f, 1f, 16f));
            CreateBox("Block_12", new Vector3(-4f, 0.6f, 0f), new Vector3(2.4f, 1.2f, 2.4f));
            CreateBox("Block_20", new Vector3(0f, 1.0f, 0f), new Vector3(2.4f, 2.0f, 2.4f));
            CreateBox("Block_Float", new Vector3(4f, 3.32f, 0f), new Vector3(2.8f, 2.0f, 2.8f));

            var bounds = new Bounds(TestOrigin + new Vector3(0f, 3.2f, 0f), new Vector3(18f, 8.6f, 18f));
            var domain = new SurfaceVoxelNavDomain("test.surface", bounds, 1 << 0, cellSize: 0.85f, allowWallAndCeiling: true);
            domain.BuildAllChunks();

            bool hasTop12 = domain.RawNodes.Any(n => n.Alive && n.Pose.Normal.Y > 0.7f && Mathf.Abs(n.Pose.Position.Y - 1.32f) < 0.2f);
            bool hasTop20 = domain.RawNodes.Any(n => n.Alive && n.Pose.Normal.Y > 0.7f && Mathf.Abs(n.Pose.Position.Y - 2.12f) < 0.2f);
            bool hasTopFloat = domain.RawNodes.Any(n => n.Alive && n.Pose.Normal.Y > 0.7f && Mathf.Abs(n.Pose.Position.Y - 4.44f) < 0.25f);
            bool hasWalls = domain.RawNodes.Any(n => n.Alive && Mathf.Abs(n.Pose.Normal.Y) < 0.3f && n.Pose.Position.Y > 2.5f);
            bool hasCeiling = domain.RawNodes.Any(n => n.Alive && n.Pose.Normal.Y < -0.7f && n.Pose.Position.Y > 1.8f);

            Assert.IsTrue(hasTop12, "Expected 6-DOF surface nodes on 1.2m block top.");
            Assert.IsTrue(hasTop20, "Expected 6-DOF surface nodes on 2.0m block top (no periodic blind band).");
            Assert.IsTrue(hasTopFloat, "Expected 6-DOF surface nodes on floating 4.32m block top.");
            Assert.IsTrue(hasWalls, "Expected 6-DOF wall nodes on elevated block sides.");
            Assert.IsTrue(hasCeiling, "Expected 6-DOF ceiling nodes underneath floating block.");
        }

        [Test]
        public void SurfaceVoxelNavDomain_NeverBridgesAirGap_BetweenDetachedBlocks()
        {
            // Two floating platforms separated by a 1.3m empty air gap (within CellSize*1.65 raw distance)
            CreateBox("PlatA", new Vector3(-2.15f, 3.0f, 0f), new Vector3(3.0f, 0.5f, 3.0f));
            CreateBox("PlatB", new Vector3(2.15f, 3.0f, 0f), new Vector3(3.0f, 0.5f, 3.0f));

            var bounds = new Bounds(TestOrigin + new Vector3(0f, 3.0f, 0f), new Vector3(12f, 5f, 8f));
            var domain = new SurfaceVoxelNavDomain("test.gap", bounds, 1 << 0, cellSize: 0.85f, allowWallAndCeiling: true);
            domain.BuildAllChunks();

            var world = new NavigationWorld();
            world.RegisterDomain(domain);
            var planner = new BudgetedNavigationPlanner();
            var profile = new NavigationAgentProfile(0.35f, 0.8f, 5f, AnySurfaceNormalPolicy.Instance);
            using var scope = new KnowledgeScope("gap_test");
            var query = new NavQueryContext(new AgentId("spider"), profile, scope, new CapabilityMap(), default);
            var route = new NavigationRoute();

            bool bridgedAir = planner.TryPlanRoute(
                world,
                (TestOrigin + new Vector3(-2.15f, 3.4f, 0f)).ToNav(),
                (TestOrigin + new Vector3(2.15f, 3.4f, 0f)).ToNav(),
                in query,
                route,
                sampleRadius: 1.5f);

            Assert.IsFalse(bridgedAir, "SurfaceVoxelNavDomain must NOT connect two detached blocks with a walking edge across empty air!");
        }

        [Test]
        public void SurfaceVoxelNavDomain_BakeAndImport_RoundTripsTopology()
        {
            CreateBox("BakeFloor", new Vector3(0f, -0.5f, 0f), new Vector3(10f, 1f, 10f));
            CreateBox("BakeWall", new Vector3(0f, 1.0f, 0f), new Vector3(1.2f, 2.0f, 4.0f));

            var bounds = new Bounds(TestOrigin + new Vector3(0f, 1.5f, 0f), new Vector3(12f, 5f, 12f));
            var src = new SurfaceVoxelNavDomain("test.bake", bounds, 1 << 0, cellSize: 0.85f, allowWallAndCeiling: true);
            src.BuildAllChunks();
            var baked = src.ExportBakedData();

            var dst = new SurfaceVoxelNavDomain("test.bake", bounds, 1 << 0, cellSize: 0.85f, allowWallAndCeiling: true);
            dst.ImportBakedData(baked);

            Assert.AreEqual(src.ActiveNodeCount, dst.ActiveNodeCount);
            Assert.Greater(dst.ActiveNodeCount, 40);
        }

        [Test]
        public void SurfaceVoxelNavDomain_InvalidateBounds_RebuildsAfterWallRemoval()
        {
            CreateBox("DynFloor", new Vector3(0f, -0.5f, 0f), new Vector3(12f, 1f, 6f));
            var wall = CreateBox("BlockingWall", new Vector3(0f, 1.5f, 0f), new Vector3(1.0f, 3.0f, 7.0f));

            var bounds = new Bounds(TestOrigin + new Vector3(0f, 1.5f, 0f), new Vector3(14f, 5f, 8f));
            var domain = new SurfaceVoxelNavDomain("test.dyn", bounds, 1 << 0, cellSize: 0.8f, allowWallAndCeiling: false);
            domain.BuildAllChunks();

            var world = new NavigationWorld();
            world.RegisterDomain(domain);
            var planner = new BudgetedNavigationPlanner();
            var profile = new NavigationAgentProfile(0.35f, 1.6f, 4f, new GravityFloorSurfacePolicy(45f));
            using var scope = new KnowledgeScope("dyn_test");
            var query = new NavQueryContext(new AgentId("human"), profile, scope, new CapabilityMap(), default);
            var route = new NavigationRoute();

            Vector3 start = TestOrigin + new Vector3(-4.0f, 0.2f, 0f);
            Vector3 goal = TestOrigin + new Vector3(4.0f, 0.2f, 0f);

            Assert.IsFalse(planner.TryPlanRoute(world, start.ToNav(), goal.ToNav(), in query, route, sampleRadius: 1.5f),
                "Wall must block floor-only route before destruction.");

            var wallBounds = wall.GetComponent<Collider>().bounds;
            wall.SetActive(false);
            domain.InvalidateBounds(wallBounds.ToNav());
            int rebuilt = domain.ProcessDirtyChunks(32);

            Assert.Greater(rebuilt, 0);
            Assert.IsTrue(planner.TryPlanRoute(world, start.ToNav(), goal.ToNav(), in query, route, sampleRadius: 1.5f),
                "After removing wall + InvalidateBounds + ProcessDirtyChunks, floor route must pass straight through!");
        }

        [Test]
        public void ParkourLinkGenerators_SpatialHash_SpiderLeapsOntoElevatedBlock()
        {
            CreateBox("ArenaFloor", new Vector3(0f, -0.5f, 0f), new Vector3(16f, 1f, 16f));
            CreateBox("LowBlock", new Vector3(-2.5f, 1.0f, 0f), new Vector3(2.2f, 2.0f, 3.0f));
            CreateBox("FloatingBlock", new Vector3(2.2f, 3.3f, 0f), new Vector3(3.0f, 2.0f, 3.0f));

            var navGo = new GameObject("TestNavWorld_Spider");
            _createdObjects.Add(navGo);
            var nav = navGo.AddComponent<AliveNavigationWorldComponent>();
            nav.autoInitializeOnAwake = false;
            nav.worldBounds = new Bounds(TestOrigin + new Vector3(0f, 3.2f, 0f), new Vector3(18f, 8.6f, 18f));
            nav.domainProviders.Clear();
            nav.domainProviders.Add(new SurfaceVoxelDomainProvider { cellSize = 0.85f, allowWallAndCeiling = true });
            nav.autoLinkGenerators.Add(new SurfaceToSurfaceLeapGeneratorModel());
            nav.autoLinkGenerators.Add(new LedgeClimbLinkGeneratorModel());
            nav.InitializeWorld(forceRebuildFromScene: true);

            Assert.Greater(nav.World.Links.Count, 0, "Expected O(N*K) spatial-hash leap/climb links to be generated.");

            var abilities = nav.World.Links.Select(l => l.RequiredAbility).Where(a => a.IsValid).Distinct().ToList();
            var profile = new NavigationAgentProfile(0.35f, 0.8f, 5.2f, AnySurfaceNormalPolicy.Instance, abilities);
            using var scope = new KnowledgeScope("spider_leap");
            var query = new NavQueryContext(new AgentId("spider"), profile, scope, new CapabilityMap(), default);
            var route = new NavigationRoute();

            Vector3 start = TestOrigin + new Vector3(-6.0f, 0.25f, 0f);
            Vector3 goal = TestOrigin + new Vector3(2.2f, 4.45f, 0f);

            bool ok = nav.Planner.TryPlanRoute(nav.World, start.ToNav(), goal.ToNav(), in query, route, sampleRadius: 2.5f);
            Assert.IsTrue(ok && route.IsValid, "Spider 360 must find a valid route onto the elevated floating block.");

            Vector3 finalPos = route.Segments[route.SegmentCount - 1].TargetPose.Position.ToUnity();
            Assert.Less(Vector3.Distance(finalPos, goal), 1.4f, $"Spider route must reach the top of the floating block (got {finalPos}, goal {goal}).");
            Assert.IsTrue(route.Segments.Any(s => s.IsLink), "Route onto detached elevated block must use a real traversal/leap link.");
        }

        [Test]
        public void VolumetricOctreeNavDomain_AndSurfaceAirPortal_RoutesFlyingDroneAroundObstacle()
        {
            CreateBox("AirFloor", new Vector3(0f, -0.5f, 0f), new Vector3(14f, 1f, 14f));
            CreateBox("TallBarrier", new Vector3(0f, 2.5f, 0f), new Vector3(1.2f, 5.0f, 6.0f));

            var navGo = new GameObject("TestNavWorld_Air");
            _createdObjects.Add(navGo);
            var nav = navGo.AddComponent<AliveNavigationWorldComponent>();
            nav.autoInitializeOnAwake = false;
            nav.worldBounds = new Bounds(TestOrigin + new Vector3(0f, 4.0f, 0f), new Vector3(16f, 9f, 16f));
            nav.domainProviders.Clear();
            nav.domainProviders.Add(new SurfaceVoxelDomainProvider { cellSize = 1.0f });
            nav.domainProviders.Add(new VolumetricOctreeDomainProvider { chunkSize = 8f, maxDepth = 3 });
            nav.autoLinkGenerators.Add(new SurfaceAirPortalGeneratorModel { portalSpacing = 3.5f });
            nav.InitializeWorld(forceRebuildFromScene: true);

            Assert.IsTrue(nav.World.Links.Any(l => l.LinkId.StartsWith("surface_air_", StringComparison.Ordinal)),
                "Expected Surface <-> Air takeoff/land portals.");

            var droneProfile = new NavigationAgentProfile(0.4f, 0.8f, 6f, AirVolumeOnlyPolicy.Instance);
            using var scope = new KnowledgeScope("drone_test");
            var query = new NavQueryContext(new AgentId("drone"), droneProfile, scope, new CapabilityMap(), default);
            var route = new NavigationRoute();

            bool ok = nav.Planner.TryPlanRoute(
                nav.World,
                (TestOrigin + new Vector3(-5f, 2.5f, 0f)).ToNav(),
                (TestOrigin + new Vector3(5f, 2.5f, 0f)).ToNav(),
                in query,
                route,
                sampleRadius: 3.0f);

            Assert.IsTrue(ok && route.IsValid, "3D flying drone must route around/over barrier through VolumetricOctreeNavDomain.");
        }

        [Test]
        public void SubBlueprintNodeModel_CompilesNested_AndDetectsCyclicReference()
        {
            var leafBp = TrackAsset(ScriptableObject.CreateInstance<AliveBlueprintAsset>());
            leafBp.name = "LeafSubBp";
            leafBp.RootNode = new DelayNodeModel { RawNodeId = "leaf_wait" };

            var parentBp = TrackAsset(ScriptableObject.CreateInstance<AliveBlueprintAsset>());
            parentBp.name = "ParentBp";
            var subNode = new SubBlueprintNodeModel { RawNodeId = "nested_sub", SubBlueprint = leafBp };
            parentBp.RootNode = subNode;

            var compiled = parentBp.Compile(forceRecompile: true);
            Assert.IsNotNull(compiled);
            Assert.AreEqual("nested_sub", compiled!.Id.Value, "SubBlueprintNodeModel must preserve its own NodeId wrapper for live graph highlighting.");

            // Create a cycle: leafBp -> parentBp -> leafBp
            leafBp.RootNode = new SubBlueprintNodeModel { RawNodeId = "back_cycle", SubBlueprint = parentBp };
            var ex = Assert.Throws<InvalidOperationException>(() => parentBp.Compile(forceRecompile: true));
            StringAssert.Contains("Cyclic Sub-Blueprint", ex!.Message);
        }

        [Test]
        public void AliveProjectValidator_DetectsOrphanKeyRef_InTemporaryAsset()
        {
            string tempPath = "Assets/Temp_AliveValidatorOrphanTest.asset";
            var bp = ScriptableObject.CreateInstance<AliveBlueprintAsset>();
            var setFact = new SetBoolFactNodeModel { RawNodeId = "orphan_setter" };
            setFact.targetFact.SetCodeKey("definitely.nonexistent.orphan_key_9999", "BrokenKey");
            bp.RootNode = setFact;
            AssetDatabase.CreateAsset(bp, tempPath);
            AssetDatabase.SaveAssets();
            _createdAssetPaths.Add(tempPath);

            var report = AliveProjectValidator.ValidateProjectForCI();
            Assert.IsTrue(
                report.Issues.Any(i => i.IsError && i.TargetName == "Temp_AliveValidatorOrphanTest" && i.Message.Contains("orphan_key_9999")),
                "AliveProjectValidator must detect orphan Stable ID references in Blueprints.");
        }

        [Test]
        public void PolymorphicDomainProvider_DescribeStats_WorksWithoutHardcodedSwitches()
        {
            CreateBox("PolyFloor", new Vector3(0f, -0.5f, 0f), new Vector3(8f, 1f, 8f));
            var navGo = new GameObject("TestNavWorld_Poly");
            _createdObjects.Add(navGo);
            var nav = navGo.AddComponent<AliveNavigationWorldComponent>();
            nav.autoInitializeOnAwake = false;
            nav.worldBounds = new Bounds(TestOrigin + new Vector3(0f, 1.5f, 0f), new Vector3(10f, 4f, 10f));
            nav.InitializeWorld(forceRebuildFromScene: true);

            Assert.AreEqual(2, nav.ActiveDomains.Count);
            var s0 = nav.ActiveDomains[0].Provider.DescribeStats(nav.ActiveDomains[0].Domain);
            var s1 = nav.ActiveDomains[1].Provider.DescribeStats(nav.ActiveDomains[1].Domain);
            Assert.AreEqual("6-DOF", s0.Badge);
            Assert.AreEqual("3D AIR", s1.Badge);
        }
    }
}
