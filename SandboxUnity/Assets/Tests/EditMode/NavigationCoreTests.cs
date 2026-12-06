#nullable enable
using System;
using Alive.Composition;
using Alive.Core;
using Alive.Intents;
using Alive.Navigation;
using NUnit.Framework;

namespace Alive.Integration.Tests
{
    /// <summary>
    /// End-to-end Pure .NET verification of Alive.Navigation:
    /// 1. Dynamic Smart Traversal Link cost (elevator with remote call button &amp; live wait ETA vs stairs)
    /// 2. 6-DOF Surface Navigation (spider walking floor -> wall -> ceiling vs human floor-only policy)
    /// 3. Destructible barrier + live KnowledgeScope stealth cost modifier + WorldVersion auto-replanning
    /// 4. Cross-domain Surface &lt;-&gt; Air flight + ITraversalPreconditionResolver unlock + clean ForceAbort mid-link
    /// 5. Tangent-plane wall avoidance, 3D air avoidance, and pooled zero-GC route replanning
    /// </summary>
    public sealed class NavigationCoreTests
    {
        private static readonly FactKey<NavVec3> GoalFact = new FactKey<NavVec3>("nav.test.goal");
        private static readonly FactKey<bool> StealthModeFact = new FactKey<bool>("nav.test.stealth");
        private static readonly NavAbilityTag ElevatorAbility = new NavAbilityTag("nav.elevator");
        private static readonly NavAbilityTag BreachAbility = new NavAbilityTag("nav.breach");
        private static readonly NavAbilityTag FlightAbility = new NavAbilityTag("nav.fly");

        [Test]
        public void ElevatorWithRemoteButtonAndLiveEta_SwitchesBetweenStairsAndElevator_AndExecutesDynamicActivity()
        {
            var world = new NavigationWorld();
            var floor = new SimpleGraphNavDomain("surface.floor");

            var lobby = floor.AddNode(NavPose.Floor(new NavVec3(0f, 0f, 0f)));
            var elevatorEntry = floor.AddNode(NavPose.Floor(new NavVec3(2f, 0f, 0f)));
            var stairsMid = floor.AddNode(NavPose.Floor(new NavVec3(0f, 2f, 12f)));
            var floor2 = floor.AddNode(NavPose.Floor(new NavVec3(2f, 4f, 0f)));

            floor.Connect(lobby, elevatorEntry, baseCost: 1f);
            // Stairs route takes 9 seconds total
            floor.Connect(lobby, stairsMid, baseCost: 4.5f);
            floor.Connect(stairsMid, floor2, baseCost: 4.5f);
            world.RegisterDomain(floor);

            var elevatorLink = new MockElevatorLink(
                "elevator_main",
                elevatorEntry,
                floor2,
                new NavPose(new NavVec3(2f, 0f, 0f), NavVec3.Up),
                new NavPose(new NavVec3(2f, 4f, 0f), NavVec3.Up),
                callButtonPos: new NavVec3(4f, 0f, 0f),
                rideSeconds: 2.0f)
            {
                CurrentWaitSeconds = 15.0f // Elevator is currently far away on floor 5!
            };
            world.RegisterLink(elevatorLink);

            var profile = new NavigationAgentProfile(radius: 0.4f, moveSpeed: 4f)
                .WithAbility(ElevatorAbility);
            var planner = new BudgetedNavigationPlanner();
            var route = new NavigationRoute();
            using var knowledge = new KnowledgeScope("human");
            var caps = new CapabilityMap();
            var query = new NavQueryContext(new AgentId("human"), profile, knowledge, caps, new SimulationTime(0, 0.1f, 0));

            // 1. Elevator wait is 15s -> A* must choose stairs (total cost 9s)!
            Assert.That(planner.TryPlanRoute(world, new NavVec3(0, 0, 0), new NavVec3(2, 4, 0), in query, route), Is.True);
            Assert.That(route.TotalEstimatedCost, Is.EqualTo(9f).Within(0.05f));
            Assert.That(HasLink(route, "elevator_main"), Is.False);

            // 2. Elevator arrives nearby (wait = 1s -> total cost = 1 + 0.5 button detour + 1 + 2 = 4.5s < 9s) -> A* picks Elevator!
            elevatorLink.CurrentWaitSeconds = 1.0f;
            Assert.That(planner.TryPlanRoute(world, new NavVec3(0, 0, 0), new NavVec3(2, 4, 0), in query, route), Is.True);
            Assert.That(HasLink(route, "elevator_main"), Is.True);

            // 3. Execute live NavigateAlongRouteDefinition: agent walks to entry -> remote button -> mounts elevator activity -> arrives!
            var body = new Simulated6DofBody(new NavVec3(0f, 0f, 0f), NavVec3.Up);
            var navAct = new NavigateAlongRouteDefinition("go_floor2", GoalFact, arrivalRadius: 0.4f);

            var options = new AgentBuildOptions(navAct)
                .WithAgentId("human_rider")
                .WithCapability<INavigationWorld>(world)
                .WithCapability<INavigationPlanner>(planner)
                .WithCapability(profile)
                .WithCapability<INavigationBodyCapability>(body);

            options.ConfigureIntentArbitrator(b =>
                b.ChannelOrReplace(NavigationChannels.SurfaceMovement, new HighestPriorityPolicy<NavSurfaceMoveIntent>(), body));

            using var agent = AgentRuntime.Create(options);
            agent.Knowledge.BindWrite(GoalFact).Set(new NavVec3(2f, 4f, 0f));

            var time = new SimulationTime(0.0, 0.25f, 0);
            bool arrived = false;
            for (int step = 0; step < 80; step++)
            {
                var status = agent.Step(time);
                time = time.Advance(0.25f);
                if (status.IsCompleted && status.Outcome.IsSucceeded)
                {
                    arrived = true;
                    break;
                }
            }

            Assert.That(arrived, Is.True, $"Human agent should reach floor 2 via elevator. pos={body.Position}, visitedBtn={body.VisitedCallButton}");
            Assert.That(elevatorLink.TimesMounted, Is.EqualTo(1), $"pos={body.Position}, visitedBtn={body.VisitedCallButton}, segCount={route.SegmentCount}");
            Assert.That(body.VisitedCallButton, Is.True, "Agent should detour to the remote call button before mounting elevator.");
            Assert.That(NavVec3.Distance(body.Position, new NavVec3(2f, 4f, 0f)), Is.LessThan(0.6f));
        }

        [Test]
        public void SixDofSurfaceNavigation_SpiderWalksWallAndCeiling_WhileHumanDetoursFloorOnly()
        {
            var world = new NavigationWorld();
            var surface = new SimpleGraphNavDomain("surface.voxel");

            var floorStart = surface.AddNode(new NavPose(new NavVec3(0, 0, 0), NavVec3.Up, clearance: 1.0f));
            var wallMid = surface.AddNode(new NavPose(new NavVec3(0, 3, 0), new NavVec3(1, 0, 0), clearance: 0.6f));
            var ceiling = surface.AddNode(new NavPose(new NavVec3(4, 5, 0), NavVec3.Down, clearance: 0.6f));
            var floorGoal = surface.AddNode(new NavPose(new NavVec3(8, 0, 0), NavVec3.Up, clearance: 1.0f));
            var floorDetour = surface.AddNode(new NavPose(new NavVec3(4, 0, 12), NavVec3.Up, clearance: 1.0f));

            // Short path goes up the wall and across the ceiling (cost 3)
            surface.Connect(floorStart, wallMid, baseCost: 1f);
            surface.Connect(wallMid, ceiling, baseCost: 1f);
            surface.Connect(ceiling, floorGoal, baseCost: 1f);

            // Long floor detour (cost 10)
            surface.Connect(floorStart, floorDetour, baseCost: 5f);
            surface.Connect(floorDetour, floorGoal, baseCost: 5f);
            world.RegisterDomain(surface);

            var planner = new BudgetedNavigationPlanner();
            var route = new NavigationRoute();
            using var knowledge = new KnowledgeScope("test");
            var caps = new CapabilityMap();

            // Human (GravityFloorSurfacePolicy 45 deg): rejects wall/ceiling, takes floor detour (cost 10)
            var humanProfile = new NavigationAgentProfile(radius: 0.4f, surfacePolicy: new GravityFloorSurfacePolicy(45f));
            var humanQuery = new NavQueryContext(new AgentId("human"), humanProfile, knowledge, caps, new SimulationTime(0, 0.1f, 0));
            Assert.That(planner.TryPlanRoute(world, new NavVec3(0, 0, 0), new NavVec3(8, 0, 0), in humanQuery, route), Is.True);
            Assert.That(route.TotalEstimatedCost, Is.EqualTo(10f).Within(0.05f));

            // Spider (AnySurfaceNormalPolicy): crawls straight up wall & across ceiling (cost 3)
            var spiderProfile = new NavigationAgentProfile(radius: 0.3f, surfacePolicy: AnySurfaceNormalPolicy.Instance);
            var spiderQuery = new NavQueryContext(new AgentId("spider"), spiderProfile, knowledge, caps, new SimulationTime(0, 0.1f, 0));
            Assert.That(planner.TryPlanRoute(world, new NavVec3(0, 0, 0), new NavVec3(8, 0, 0), in spiderQuery, route), Is.True);
            Assert.That(route.TotalEstimatedCost, Is.EqualTo(3f).Within(0.05f));
            Assert.That(route.Segments[1].TargetPose.Normal, Is.EqualTo(NavVec3.Down));
        }

        [Test]
        public void DestructibleWall_StealthKnowledgeModifier_AndDynamicWorldInvalidationReplan()
        {
            var world = new NavigationWorld();
            var surface = new SimpleGraphNavDomain("surface.rooms");

            var roomA = surface.AddNode(NavPose.Floor(new NavVec3(0, 0, 0)));
            var roomB = surface.AddNode(NavPose.Floor(new NavVec3(4, 0, 0)));
            var hallway = surface.AddNode(NavPose.Floor(new NavVec3(2, 0, 8)));

            surface.Connect(roomA, hallway, baseCost: 5f);
            surface.Connect(hallway, roomB, baseCost: 5f); // Quiet hallway = 10s
            world.RegisterDomain(surface);

            var breachWall = new SimplePassLink("fragile_wall", roomA, roomB, NavPose.Floor(new NavVec3(0, 0, 0)), NavPose.Floor(new NavVec3(4, 0, 0)), cost: 2.5f, BreachAbility);
            world.RegisterLink(breachWall);

            var stealthMod = new StealthNoisePenaltyModifier(BreachAbility, StealthModeFact, multiplier: 10f);
            var profile = new NavigationAgentProfile(radius: 0.4f)
                .WithAbility(BreachAbility)
                .WithCostModifier(stealthMod);

            var planner = new BudgetedNavigationPlanner();
            var route = new NavigationRoute();
            using var knowledge = new KnowledgeScope("breacher");
            var caps = new CapabilityMap();
            var stealthWriter = knowledge.BindWrite(StealthModeFact);

            // Loud mode -> breaches fragile wall (cost 2.5 < 10)
            stealthWriter.Set(false);
            var query = new NavQueryContext(new AgentId("breacher"), profile, knowledge, caps, new SimulationTime(0, 0.1f, 0));
            Assert.That(planner.TryPlanRoute(world, new NavVec3(0, 0, 0), new NavVec3(4, 0, 0), in query, route), Is.True);
            Assert.That(HasLink(route, "fragile_wall"), Is.True);

            // Stealth mode -> breach becomes 25s -> agent silently takes hallway (cost 10)!
            stealthWriter.Set(true);
            Assert.That(planner.TryPlanRoute(world, new NavVec3(0, 0, 0), new NavVec3(4, 0, 0), in query, route), Is.True);
            Assert.That(HasLink(route, "fragile_wall"), Is.False);
            Assert.That(route.TotalEstimatedCost, Is.EqualTo(10f).Within(0.05f));

            // Dynamic world invalidation increments WorldVersion cleanly
            long beforeVersion = world.WorldVersion;
            bool notified = false;
            world.BoundsInvalidated += _ => notified = true;
            world.InvalidateBounds(NavBounds.FromCenterSize(new NavVec3(2, 1, 0), new NavVec3(4, 4, 4)));
            Assert.That(notified, Is.True);
            Assert.That(world.WorldVersion, Is.GreaterThan(beforeVersion));
        }

        [Test]
        public void CrossDomainSurfaceToAir_PreconditionUnlock_AndForceAbortDuringTraversal()
        {
            var world = new NavigationWorld();
            var surface = new SimpleGraphNavDomain("surface.ground");
            var air = new SimpleGraphNavDomain("volumetric.svo");

            var ledgeA = surface.AddNode(NavPose.Floor(new NavVec3(0, 0, 0)));
            var air1 = air.AddNode(NavPose.Air(new NavVec3(0, 4, 0), clearance: 1.5f));
            var air2 = air.AddNode(NavPose.Air(new NavVec3(10, 4, 0), clearance: 1.5f));
            var ledgeB = surface.AddNode(NavPose.Floor(new NavVec3(10, 0, 0)));
            var lockedRoom = surface.AddNode(NavPose.Floor(new NavVec3(14, 0, 0)));

            air.Connect(air1, air2, baseCost: 2f);
            world.RegisterDomain(surface);
            world.RegisterDomain(air);

            // Surface <-> Air portals for hybrid flying creature
            world.RegisterLink(new SimplePassLink("takeoff_a", ledgeA, air1, NavPose.Floor(new NavVec3(0, 0, 0)), NavPose.Air(new NavVec3(0, 4, 0)), cost: 1f, FlightAbility));
            world.RegisterLink(new SimplePassLink("land_b", air2, ledgeB, NavPose.Air(new NavVec3(10, 4, 0)), NavPose.Floor(new NavVec3(10, 0, 0)), cost: 1f, FlightAbility));

            // Locked door requiring precondition unlock!
            bool doorUnlocked = false;
            bool traversalAborted = false;
            var lockedDoor = new LockedDoorLink("sec_door", ledgeB, lockedRoom,
                NavPose.Floor(new NavVec3(10, 0, 0)), NavPose.Floor(new NavVec3(14, 0, 0)),
                () => doorUnlocked,
                () => traversalAborted = true);
            world.RegisterLink(lockedDoor);

            var precondResolver = new MockPreconditionResolver("door.power", () => doorUnlocked = true);
            var hybridProfile = new NavigationAgentProfile(radius: 0.4f, surfacePolicy: AnySurfaceOrVolumePolicy.Instance)
                .WithAbility(FlightAbility);

            var body = new Simulated6DofBody(new NavVec3(0, 0, 0), NavVec3.Up);
            var navAct = new NavigateAlongRouteDefinition("hybrid_flight_and_unlock", GoalFact, arrivalRadius: 0.5f);

            var options = new AgentBuildOptions(navAct)
                .WithAgentId("harpy")
                .WithCapability<INavigationWorld>(world)
                .WithCapability(hybridProfile)
                .WithCapability<INavigationBodyCapability>(body)
                .WithCapability<ITraversalPreconditionResolver>(precondResolver);

            options.ConfigureIntentArbitrator(b =>
                b.ChannelOrReplace(NavigationChannels.SurfaceMovement, new HighestPriorityPolicy<NavSurfaceMoveIntent>(), body));

            using var agent = AgentRuntime.Create(options);
            agent.Knowledge.BindWrite(GoalFact).Set(new NavVec3(14, 0, 0));

            var time = new SimulationTime(0, 0.5f, 0);
            // Step until locked door unlocks and traversal starts (multi-tick link)
            for (int i = 0; i < 40 && !lockedDoor.InTraversal; i++)
            {
                agent.Step(time);
                time = time.Advance(0.5f);
            }

            Assert.That(doorUnlocked, Is.True, "Precondition unlock activity must run before entering locked link.");
            Assert.That(lockedDoor.InTraversal, Is.True, "Agent should now be mid-traversal inside door link.");

            // Instant ForceAbort (e.g. grenade reflex / death) must cleanly abort the mounted traversal activity!
            agent.ForceAbort(time, new OutcomeTag("reflex.grenade"));
            Assert.That(traversalAborted, Is.True, "ForceAbort must propagate into mounted link TraversalActivity.");
        }

        [Test]
        public void LocalAvoidance_ProjectsOnWallTangentPlane_AndOperatesIn3DAirVolume()
        {
            var solver = new TangentAndVolumeAvoidanceSolver();

            // 1. Spider on a vertical wall (normal = +X): neighbor directly ahead along +Z
            var wallNormal = new NavVec3(1f, 0f, 0f);
            var wallQuery = new LocalAvoidanceQuery(
                new AgentId("spider_1"),
                new NavVec3(0f, 3f, 0f),
                new NavVec3(0f, 0f, 3f),
                wallNormal,
                selfRadius: 0.4f,
                preferredVelocity: new NavVec3(0f, 0f, 4f),
                maxSpeed: 4f);

            var wallNeighbors = new[]
            {
                new LocalAvoidanceNeighbor(new NavVec3(0f, 3.05f, 0.9f), new NavVec3(0f, 0f, -2f), 0.4f)
            };

            var wallVel = solver.ResolveVelocity(in wallQuery, wallNeighbors);
            Assert.That(MathF.Abs(NavVec3.Dot(in wallVel, in wallNormal)), Is.LessThan(0.001f),
                "Surface-bound avoidance velocity must stay strictly in the wall tangent plane.");
            Assert.That(MathF.Abs(wallVel.Y), Is.GreaterThan(0.1f), "Spider should steer vertically along the wall to avoid oncoming neighbor.");

            // 2. Drone in 3D air (normal = Zero): neighbor slightly below in Y -> steers upward in 3D!
            var airQuery = new LocalAvoidanceQuery(
                new AgentId("drone_1"),
                new NavVec3(0f, 5f, 0f),
                new NavVec3(0f, 0f, 4f),
                NavVec3.Zero,
                selfRadius: 0.5f,
                preferredVelocity: new NavVec3(0f, 0f, 4f),
                maxSpeed: 5f);

            var airNeighbors = new[]
            {
                new LocalAvoidanceNeighbor(new NavVec3(0f, 4.7f, 1.0f), new NavVec3(0f, 0f, -2f), 0.5f)
            };

            var airVel = solver.ResolveVelocity(in airQuery, airNeighbors);
            Assert.That(airVel.Y, Is.GreaterThan(0.2f), "3D air drone should steer vertically away in full 3D space.");
        }

        [Test]
        public void Spider360ColumnLeap_RespectsIndividualJumpRange_AndDynamicDebuffFact()
        {
            var leapAbility = new NavAbilityTag("nav.spider.leap");
            var jumpRangeFact = new FactKey<float>("spider.jump_range");
            var stunnedFact = new FactKey<bool>("spider.cannot_leap");

            var world = new NavigationWorld();
            var surface = new SimpleGraphNavDomain("surface.voxel");

            // Two vertical columns 5m apart, also connected by a long ceiling detour (cost 12)
            var pillarA = surface.AddNode(new NavPose(new NavVec3(0f, 3f, 0f), new NavVec3(1f, 0f, 0f), clearance: 0.6f));
            var pillarB = surface.AddNode(new NavPose(new NavVec3(5f, 3f, 0f), new NavVec3(-1f, 0f, 0f), clearance: 0.6f));
            var ceilingDetour = surface.AddNode(new NavPose(new NavVec3(2.5f, 8f, 0f), NavVec3.Down, clearance: 0.6f));

            surface.Connect(pillarA, ceilingDetour, baseCost: 6f);
            surface.Connect(ceilingDetour, pillarB, baseCost: 6f);
            world.RegisterDomain(surface);

            // 5m wall-to-wall leap link between facing column surfaces (cost 1.5s)
            world.RegisterLink(new SimplePassLink(
                "column_leap_5m",
                pillarA,
                pillarB,
                new NavPose(new NavVec3(0f, 3f, 0f), new NavVec3(1f, 0f, 0f)),
                new NavPose(new NavVec3(5f, 3f, 0f), new NavVec3(-1f, 0f, 0f)),
                cost: 1.5f,
                leapAbility));

            var rangeMod = new AbilityLinkDistanceLimitModifier(leapAbility, fallbackMaxDistance: 7.0f, jumpRangeFact, stunnedFact);
            var spiderProfile = new NavigationAgentProfile(radius: 0.35f, surfacePolicy: AnySurfaceNormalPolicy.Instance)
                .WithAbility(leapAbility)
                .WithCostModifier(rangeMod);

            var planner = new BudgetedNavigationPlanner();
            var route = new NavigationRoute();
            using var knowledge = new KnowledgeScope("spider");
            var caps = new CapabilityMap();
            var rangeWriter = knowledge.BindWrite(jumpRangeFact);
            var disableWriter = knowledge.BindWrite(stunnedFact);
            var query = new NavQueryContext(new AgentId("spider"), spiderProfile, knowledge, caps, new SimulationTime(0, 0.1f, 0));

            // 1. Healthy spider (range 7m >= 5m) -> leaps directly between columns!
            rangeWriter.Set(7.0f);
            Assert.That(planner.TryPlanRoute(world, new NavVec3(0f, 3f, 0f), new NavVec3(5f, 3f, 0f), in query, route), Is.True);
            Assert.That(HasLink(route, "column_leap_5m"), Is.True);
            Assert.That(route.TotalEstimatedCost, Is.EqualTo(1.5f).Within(0.05f));

            // 2. Injured leg reduces live jump range to 3.5m (< 5m) -> A* rejects leap and crawls across ceiling (cost 12)!
            rangeWriter.Set(3.5f);
            Assert.That(planner.TryPlanRoute(world, new NavVec3(0f, 3f, 0f), new NavVec3(5f, 3f, 0f), in query, route), Is.True);
            Assert.That(HasLink(route, "column_leap_5m"), Is.False);
            Assert.That(route.TotalEstimatedCost, Is.EqualTo(12f).Within(0.05f));

            // 3. Restored range 7m, but temporary cannot_leap debuff active -> still crawls across ceiling!
            rangeWriter.Set(7.0f);
            disableWriter.Set(true);
            Assert.That(planner.TryPlanRoute(world, new NavVec3(0f, 3f, 0f), new NavVec3(5f, 3f, 0f), in query, route), Is.True);
            Assert.That(HasLink(route, "column_leap_5m"), Is.False);
        }

        // ==================== TEST HELPERS ====================

        private static bool HasLink(NavigationRoute route, string linkId)
        {
            for (int i = 0; i < route.SegmentCount; i++)
            {
                if (route.Segments[i].IsLink && route.Segments[i].Link!.LinkId == linkId) return true;
            }

            return false;
        }

        private sealed class Simulated6DofBody : INavigationBodyCapability, IChannelActuator<NavSurfaceMoveIntent>
        {
            public NavVec3 Position { get; set; }
            public NavVec3 SurfaceNormal { get; set; }
            public NavVec3 Velocity { get; private set; }
            public bool VisitedCallButton { get; private set; }

            public Simulated6DofBody(NavVec3 startPos, NavVec3 startNormal)
            {
                Position = startPos;
                SurfaceNormal = startNormal;
            }

            public void Apply(in NavSurfaceMoveIntent intent, in SimulationTime time)
            {
                if (intent.StopImmediately)
                {
                    Velocity = NavVec3.Zero;
                    return;
                }

                float step = intent.Speed * time.DeltaSeconds;
                float dist = NavVec3.Distance(Position, in intent.TargetPosition);
                if (dist <= step)
                {
                    Position = intent.TargetPosition;
                }
                else
                {
                    Position = Position + intent.DesiredDirection * step;
                }

                Velocity = intent.DesiredDirection * intent.Speed;
                if (intent.HasSurfaceNormal) SurfaceNormal = intent.TargetNormal;
                if (NavVec3.Distance(Position, new NavVec3(4f, 0f, 0f)) < 0.6f) VisitedCallButton = true;
            }

            public void OnIdle(in SimulationTime time) => Velocity = NavVec3.Zero;
        }

        private sealed class MockElevatorLink : INavigationLink
        {
            private readonly NavVec3 _callButtonPos;
            private readonly float _rideSeconds;

            public string LinkId { get; }
            public NavNodeRef EntryNode { get; }
            public NavNodeRef ExitNode { get; }
            public NavPose EntryPose { get; }
            public NavPose ExitPose { get; }
            public bool IsBidirectional => true;
            public bool IsEnabled => true;
            public NavAbilityTag RequiredAbility => ElevatorAbility;
            public float CurrentWaitSeconds { get; set; }
            public int TimesMounted { get; private set; }

            public MockElevatorLink(string id, NavNodeRef entry, NavNodeRef exit, NavPose entryPose, NavPose exitPose, NavVec3 callButtonPos, float rideSeconds)
            {
                LinkId = id;
                EntryNode = entry;
                ExitNode = exit;
                EntryPose = entryPose;
                ExitPose = exitPose;
                _callButtonPos = callButtonPos;
                _rideSeconds = rideSeconds;
            }

            public TraversalEstimate EvaluateTraversal(in NavQueryContext query, bool reverseDirection)
            {
                var entryPos = EntryPose.Position;
                float buttonDetour = NavVec3.Distance(in entryPos, in _callButtonPos) / query.Profile.MoveSpeed;
                float totalCost = buttonDetour + CurrentWaitSeconds + _rideSeconds;
                return TraversalEstimate.Passable(totalCost, CurrentWaitSeconds, prerequisiteAnchor: _callButtonPos);
            }

            public IActivityDefinition CreateTraversalActivity(in NavTraversalExecutionRequest request)
            {
                TimesMounted++;
                var dest = request.ToPose;
                var caps = request.Capabilities;
                return AliveCompose.Action("ride_elevator", () =>
                {
                    if (caps.TryResolve<INavigationBodyCapability>(out var b) && b is Simulated6DofBody sim)
                    {
                        sim.Position = dest.Position;
                        sim.SurfaceNormal = dest.Normal;
                    }
                });
            }
        }

        private sealed class SimplePassLink : INavigationLink
        {
            private readonly float _cost;
            public string LinkId { get; }
            public NavNodeRef EntryNode { get; }
            public NavNodeRef ExitNode { get; }
            public NavPose EntryPose { get; }
            public NavPose ExitPose { get; }
            public bool IsBidirectional => true;
            public bool IsEnabled => true;
            public NavAbilityTag RequiredAbility { get; }

            public SimplePassLink(string id, NavNodeRef entry, NavNodeRef exit, NavPose entryPose, NavPose exitPose, float cost, NavAbilityTag ability)
            {
                LinkId = id;
                EntryNode = entry;
                ExitNode = exit;
                EntryPose = entryPose;
                ExitPose = exitPose;
                _cost = cost;
                RequiredAbility = ability;
            }

            public TraversalEstimate EvaluateTraversal(in NavQueryContext query, bool reverseDirection)
                => TraversalEstimate.Passable(_cost);

            public IActivityDefinition CreateTraversalActivity(in NavTraversalExecutionRequest request)
            {
                var target = request.ToPose;
                var caps = request.Capabilities;
                return AliveCompose.Action($"traverse_{LinkId}", () =>
                {
                    if (caps.TryResolve<INavigationBodyCapability>(out var b) && b is Simulated6DofBody sim)
                    {
                        sim.Position = target.Position;
                        sim.SurfaceNormal = target.Normal;
                    }
                });
            }
        }

        private sealed class StealthNoisePenaltyModifier : INavigationCostModifier
        {
            private readonly NavAbilityTag _loudAbility;
            private readonly FactKey<bool> _stealthFact;
            private readonly float _multiplier;

            public StealthNoisePenaltyModifier(NavAbilityTag loudAbility, FactKey<bool> stealthFact, float multiplier)
                => (_loudAbility, _stealthFact, _multiplier) = (loudAbility, stealthFact, multiplier);

            public float ModifyEdgeCost(in NavPose from, in NavPose to, float baseCost, in NavQueryContext query) => baseCost;

            public float ModifyLinkCost(INavigationLink link, in TraversalEstimate estimate, float currentCost, in NavQueryContext query)
            {
                if (link.RequiredAbility == _loudAbility && query.Knowledge.BindRead(_stealthFact).GetOrDefault())
                {
                    return currentCost * _multiplier;
                }

                return currentCost;
            }
        }

        private sealed class LockedDoorLink : INavigationLink
        {
            private readonly Func<bool> _isUnlocked;
            private readonly Action _onAborted;
            private readonly SimpleTraversalPrecondition _precond = new SimpleTraversalPrecondition("door.power");

            public string LinkId { get; }
            public NavNodeRef EntryNode { get; }
            public NavNodeRef ExitNode { get; }
            public NavPose EntryPose { get; }
            public NavPose ExitPose { get; }
            public bool IsBidirectional => false;
            public bool IsEnabled => true;
            public NavAbilityTag RequiredAbility => NavAbilityTag.None;
            public bool InTraversal { get; private set; }

            public LockedDoorLink(string id, NavNodeRef entry, NavNodeRef exit, NavPose entryPose, NavPose exitPose, Func<bool> isUnlocked, Action onAborted)
            {
                LinkId = id;
                EntryNode = entry;
                ExitNode = exit;
                EntryPose = entryPose;
                ExitPose = exitPose;
                _isUnlocked = isUnlocked;
                _onAborted = onAborted;
            }

            public TraversalEstimate EvaluateTraversal(in NavQueryContext query, bool reverseDirection)
                => _isUnlocked() ? TraversalEstimate.Passable(1f) : TraversalEstimate.BlockedBy(_precond, 1f);

            public IActivityDefinition CreateTraversalActivity(in NavTraversalExecutionRequest request)
                => new SlowDoorDef(this);

            private sealed class SlowDoorDef : IActivityDefinition
            {
                public NodeId Id => "open_slow_door";
                private readonly LockedDoorLink _owner;
                public SlowDoorDef(LockedDoorLink owner) => _owner = owner;
                public IActivityInstance Bind(IBindContext context) => new Inst(context.CurrentPath, _owner);

                private sealed class Inst : ActivityInstanceBase
                {
                    private readonly LockedDoorLink _owner;
                    public Inst(NodePath p, LockedDoorLink owner) : base(p) => _owner = owner;
                    protected override ActivityStatus OnEnter(in TickContext tick) { _owner.InTraversal = true; return ActivityStatus.Running; }
                    protected override ActivityStatus OnTick(in TickContext tick) => ActivityStatus.Running;
                    protected override void OnForceAbort(in TickContext tick, OutcomeTag reason) { _owner.InTraversal = false; _owner._onAborted(); }
                }
            }
        }

        private sealed class MockPreconditionResolver : ITraversalPreconditionResolver
        {
            private readonly string _expectedId;
            private readonly Action _unlockAction;

            public MockPreconditionResolver(string expectedId, Action unlockAction)
                => (_expectedId, _unlockAction) = (expectedId, unlockAction);

            public PreconditionResolution Resolve(ITraversalPrecondition precondition, INavigationLink link, in NavQueryContext query)
            {
                if (precondition.PreconditionId != _expectedId) return PreconditionResolution.Unresolvable;
                return new PreconditionResolution(
                    canResolve: true,
                    estimatedCost: 2.0f,
                    unlockActivity: AliveCompose.Action("flip_breaker", () => _unlockAction()));
            }
        }
    }
}
