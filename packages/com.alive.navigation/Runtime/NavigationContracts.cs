#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;
using Alive.Intents;

namespace Alive.Navigation
{
    // ==================== DYNAMIC GRAVITY FIELDS & SURFACE POLICIES (OPEN, ZERO-ENUM) ====================

    /// <summary>
    /// Open gravity-direction provider supporting dynamic gravity shifts (90-degree flips, zero-G)
    /// and spherical planets (up = normalize(pos - planetCenter)).
    /// </summary>
    public interface IGravityFieldProvider
    {
        NavVec3 GetGravityUp(in NavVec3 worldPosition);
    }

    public sealed class ConstantGravityField : IGravityFieldProvider
    {
        public NavVec3 UpDirection { get; set; }
        public ConstantGravityField(NavVec3 upDirection) => UpDirection = upDirection.Normalized;
        public NavVec3 GetGravityUp(in NavVec3 worldPosition) => UpDirection;
    }

    public sealed class SphericalPlanetGravityField : IGravityFieldProvider
    {
        public NavVec3 PlanetCenter { get; set; }
        public SphericalPlanetGravityField(NavVec3 planetCenter) => PlanetCenter = planetCenter;

        public NavVec3 GetGravityUp(in NavVec3 worldPosition)
        {
            var radial = worldPosition - PlanetCenter;
            return radial.LengthSquared > 1e-6f ? radial.Normalized : NavVec3.Up;
        }
    }

    /// <summary>
    /// Open moving reference frame (ship, train, rotating station, giant elevator deck) allowing ANY
    /// INavigationDomain to move and rotate in world space with 0ms rebake overhead!
    /// </summary>
    public interface INavigationReferenceFrame
    {
        NavVec3 FrameVelocity { get; }
        NavVec3 WorldToLocalPoint(in NavVec3 worldPoint);
        NavVec3 LocalToWorldPoint(in NavVec3 localPoint);
        NavVec3 WorldToLocalDirection(in NavVec3 worldDirection);
        NavVec3 LocalToWorldDirection(in NavVec3 localDirection);
    }

    /// <summary>
    /// Open predicate defining which navigable poses an agent can physically occupy
    /// (e.g. gravity floor up to 45 deg, any wall/ceiling normal for spiders, air-only for drones, or hybrid).
    /// </summary>
    public interface ISurfaceAcceptancePolicy
    {
        bool Accepts(in NavPose pose);
    }

    public sealed class GravityFloorSurfacePolicy : ISurfaceAcceptancePolicy
    {
        private readonly IGravityFieldProvider _gravityField;
        private readonly float _minUpDot;

        public GravityFloorSurfacePolicy(float maxSlopeDegrees = 45f, NavVec3? gravityUp = null)
            : this(maxSlopeDegrees, new ConstantGravityField((gravityUp ?? NavVec3.Up).Normalized))
        {
        }

        public GravityFloorSurfacePolicy(float maxSlopeDegrees, IGravityFieldProvider gravityField)
        {
            _gravityField = gravityField ?? throw new ArgumentNullException(nameof(gravityField));
            float clamped = Math.Clamp(maxSlopeDegrees, 0f, 89.9f);
            _minUpDot = MathF.Cos(clamped * (MathF.PI / 180f));
        }

        public bool Accepts(in NavPose pose)
        {
            if (!pose.HasSurfaceNormal) return false;
            var up = _gravityField.GetGravityUp(in pose.Position);
            return up.LengthSquared > 0.01f && NavVec3.Dot(in pose.Normal, in up) >= _minUpDot;
        }
    }

    public sealed class AnySurfaceNormalPolicy : ISurfaceAcceptancePolicy
    {
        public static readonly AnySurfaceNormalPolicy Instance = new AnySurfaceNormalPolicy();
        public bool Accepts(in NavPose pose) => pose.HasSurfaceNormal;
    }

    public sealed class AirVolumeOnlyPolicy : ISurfaceAcceptancePolicy
    {
        public static readonly AirVolumeOnlyPolicy Instance = new AirVolumeOnlyPolicy();
        public bool Accepts(in NavPose pose) => !pose.HasSurfaceNormal;
    }

    public sealed class AnySurfaceOrVolumePolicy : ISurfaceAcceptancePolicy
    {
        public static readonly AnySurfaceOrVolumePolicy Instance = new AnySurfaceOrVolumePolicy();
        public bool Accepts(in NavPose pose) => true;
    }

    // ==================== DYNAMIC COST MODIFIERS & AGENT PROFILE ====================

    /// <summary>
    /// Open modifier allowing agent-specific or knowledge-driven cost adjustments during A*
    /// (e.g. stealth mode penalizing breachable walls, low stamina penalizing parkour or flight).
    /// Returning float.PositiveInfinity or <= 0 rejects the edge/link dynamically.
    /// </summary>
    public interface INavigationCostModifier
    {
        float ModifyEdgeCost(in NavPose from, in NavPose to, float baseCost, in NavQueryContext query);
        float ModifyLinkCost(INavigationLink link, in TraversalEstimate estimate, float currentCost, in NavQueryContext query);
    }

    public sealed class SurfaceTagCostModifier : INavigationCostModifier
    {
        private readonly NavSurfaceTag _surfaceTag;
        private readonly float _multiplier;

        public SurfaceTagCostModifier(NavSurfaceTag surfaceTag, float multiplier)
        {
            _surfaceTag = surfaceTag;
            _multiplier = multiplier;
        }

        public float ModifyEdgeCost(in NavPose from, in NavPose to, float baseCost, in NavQueryContext query)
            => to.SurfaceTag == _surfaceTag ? baseCost * _multiplier : baseCost;

        public float ModifyLinkCost(INavigationLink link, in TraversalEstimate estimate, float currentCost, in NavQueryContext query)
            => currentCost;
    }

    /// <summary>
    /// Open cost modifier enforcing per-agent or live KnowledgeScope distance limits and disable-flags
    /// on any ability-gated traversal link (e.g. spider column leap range 4m vs 9m, injured leg debuff, fatigue).
    /// Returns float.PositiveInfinity when the link exceeds the agent's live range or is dynamically disabled.
    /// </summary>
    public sealed class AbilityLinkDistanceLimitModifier : INavigationCostModifier
    {
        private readonly NavAbilityTag _ability;
        private readonly float _fallbackMaxDistance;
        private readonly FactKey<float>? _dynamicRangeFact;
        private readonly FactKey<bool>? _disableWhenTrueFact;
        private readonly float _costMultiplier;

        public AbilityLinkDistanceLimitModifier(
            NavAbilityTag ability,
            float fallbackMaxDistance,
            FactKey<float>? dynamicRangeFact = null,
            FactKey<bool>? disableWhenTrueFact = null,
            float costMultiplier = 1.0f)
        {
            _ability = ability;
            _fallbackMaxDistance = MathF.Max(0f, fallbackMaxDistance);
            _dynamicRangeFact = dynamicRangeFact;
            _disableWhenTrueFact = disableWhenTrueFact;
            _costMultiplier = MathF.Max(0.01f, costMultiplier);
        }

        public float ModifyEdgeCost(in NavPose from, in NavPose to, float baseCost, in NavQueryContext query) => baseCost;

        public float ModifyLinkCost(INavigationLink link, in TraversalEstimate estimate, float currentCost, in NavQueryContext query)
        {
            if (link.RequiredAbility != _ability) return currentCost;

            if (_disableWhenTrueFact != null && query.Knowledge.BindRead(_disableWhenTrueFact).GetOrDefault())
            {
                return float.PositiveInfinity;
            }

            float maxDist = _fallbackMaxDistance;
            if (_dynamicRangeFact != null && query.Knowledge.BindRead(_dynamicRangeFact).TryGet(out var liveRange))
            {
                maxDist = liveRange;
            }

            float linkDist = NavVec3.Distance(link.EntryPose.Position, link.ExitPose.Position);
            if (linkDist > maxDist)
            {
                return float.PositiveInfinity;
            }

            return currentCost * _costMultiplier;
        }
    }

    /// <summary>
    /// Optional capability allowing an agent to dynamically swap its entire NavigationAgentProfile at runtime
    /// (e.g. shapeshifting from human to flying bat, entering a vehicle, or losing a limb) without rebuilding AgentRuntime!
    /// </summary>
    public interface INavigationProfileProvider
    {
        NavigationAgentProfile GetActiveProfile(AgentId agentId, IKnowledgeScope knowledge);
    }

    /// <summary>
    /// Agent physical dimensions, surface acceptance, open traversal abilities, and dynamic cost modifiers.
    /// Supports live runtime updates (e.g. shapeshifting, vehicle boarding, temporary debuffs).
    /// </summary>
    public sealed class NavigationAgentProfile
    {
        private readonly HashSet<NavAbilityTag> _abilities = new HashSet<NavAbilityTag>();
        private readonly List<INavigationCostModifier> _costModifiers = new List<INavigationCostModifier>();

        public float Radius { get; private set; }
        public float Height { get; private set; }
        public float MoveSpeed { get; private set; }
        public ISurfaceAcceptancePolicy SurfacePolicy { get; private set; }
        public IReadOnlyList<INavigationCostModifier> CostModifiers => _costModifiers;

        public NavigationAgentProfile(
            float radius = 0.4f,
            float height = 1.8f,
            float moveSpeed = 4.0f,
            ISurfaceAcceptancePolicy? surfacePolicy = null,
            IEnumerable<NavAbilityTag>? abilities = null,
            IEnumerable<INavigationCostModifier>? costModifiers = null)
        {
            Radius = MathF.Max(0.05f, radius);
            Height = MathF.Max(0.1f, height);
            MoveSpeed = MathF.Max(0.1f, moveSpeed);
            SurfacePolicy = surfacePolicy ?? new GravityFloorSurfacePolicy(45f);

            if (abilities != null)
            {
                foreach (var a in abilities)
                {
                    if (a.IsValid) _abilities.Add(a);
                }
            }

            if (costModifiers != null)
            {
                foreach (var m in costModifiers)
                {
                    if (m != null) _costModifiers.Add(m);
                }
            }
        }

        public bool HasAbility(NavAbilityTag ability) => !ability.IsValid || _abilities.Contains(ability);

        public NavigationAgentProfile SetDimensions(float radius, float height)
        {
            Radius = MathF.Max(0.05f, radius);
            Height = MathF.Max(0.1f, height);
            return this;
        }

        public NavigationAgentProfile SetMoveSpeed(float moveSpeed)
        {
            MoveSpeed = MathF.Max(0.1f, moveSpeed);
            return this;
        }

        public NavigationAgentProfile SetSurfacePolicy(ISurfaceAcceptancePolicy surfacePolicy)
        {
            SurfacePolicy = surfacePolicy ?? throw new ArgumentNullException(nameof(surfacePolicy));
            return this;
        }

        public NavigationAgentProfile WithAbility(NavAbilityTag ability)
        {
            if (ability.IsValid) _abilities.Add(ability);
            return this;
        }

        public bool RemoveAbility(NavAbilityTag ability) => ability.IsValid && _abilities.Remove(ability);
        public void ClearAbilities() => _abilities.Clear();

        public NavigationAgentProfile WithCostModifier(INavigationCostModifier modifier)
        {
            if (modifier != null) _costModifiers.Add(modifier);
            return this;
        }

        public bool RemoveCostModifier(INavigationCostModifier modifier) => modifier != null && _costModifiers.Remove(modifier);

        public bool AcceptsPose(in NavPose pose)
            => pose.Clearance >= Radius && SurfacePolicy.Accepts(in pose);
    }

    /// <summary>
    /// Live query context passed to domains, traversal links, and cost modifiers during A*.
    /// </summary>
    public readonly struct NavQueryContext
    {
        public readonly AgentId AgentId;
        public readonly NavigationAgentProfile Profile;
        public readonly IKnowledgeScope Knowledge;
        public readonly ICapabilityResolver Capabilities;
        public readonly SimulationTime Time;
        public readonly ITraversalPreconditionResolver? PreconditionResolver;

        public NavQueryContext(
            AgentId agentId,
            NavigationAgentProfile profile,
            IKnowledgeScope knowledge,
            ICapabilityResolver capabilities,
            in SimulationTime time,
            ITraversalPreconditionResolver? preconditionResolver = null)
        {
            AgentId = agentId;
            Profile = profile ?? throw new ArgumentNullException(nameof(profile));
            Knowledge = knowledge ?? throw new ArgumentNullException(nameof(knowledge));
            Capabilities = capabilities ?? throw new ArgumentNullException(nameof(capabilities));
            Time = time;
            PreconditionResolver = preconditionResolver;
        }
    }

    // ==================== SMART TRAVERSAL LINKS & PRECONDITION HOOK ====================

    /// <summary>
    /// Open contract describing why a link is currently blocked (e.g. locked door, unpowered elevator).
    /// Handled by any registered ITraversalPreconditionResolver (such as a GOAP or SmartObjects adapter).
    /// </summary>
    public interface ITraversalPrecondition
    {
        string PreconditionId { get; }
    }

    public sealed class SimpleTraversalPrecondition : ITraversalPrecondition
    {
        public string PreconditionId { get; }
        public NavVec3 SuggestedActivatorPosition { get; }
        public bool HasSuggestedActivatorPosition { get; }

        public SimpleTraversalPrecondition(string preconditionId, NavVec3? suggestedActivatorPosition = null)
        {
            PreconditionId = string.IsNullOrWhiteSpace(preconditionId) ? "precondition" : preconditionId;
            HasSuggestedActivatorPosition = suggestedActivatorPosition.HasValue;
            SuggestedActivatorPosition = suggestedActivatorPosition ?? NavVec3.Zero;
        }
    }

    public readonly struct PreconditionResolution
    {
        public readonly bool CanResolve;
        public readonly float EstimatedCost;
        public readonly IActivityDefinition? UnlockActivity;

        public PreconditionResolution(bool canResolve, float estimatedCost, IActivityDefinition? unlockActivity)
        {
            CanResolve = canResolve;
            EstimatedCost = estimatedCost;
            UnlockActivity = unlockActivity;
        }

        public static PreconditionResolution Unresolvable => default;
    }

    /// <summary>
    /// Open extension seam (zero privileges) letting GOAP, SmartObjects, or custom game logic
    /// estimate and synthesize unlock sub-activities for blocked Smart Traversal Links.
    /// </summary>
    public interface ITraversalPreconditionResolver
    {
        PreconditionResolution Resolve(ITraversalPrecondition precondition, INavigationLink link, in NavQueryContext query);
    }

    /// <summary>
    /// Chains multiple open ITraversalPreconditionResolver implementations (e.g. direct world button resolvers
    /// plus a GOAP multi-step sub-goal planner) and returns the lowest-cost resolvable plan.
    /// </summary>
    public sealed class CompositeTraversalPreconditionResolver : ITraversalPreconditionResolver
    {
        private readonly List<ITraversalPreconditionResolver> _resolvers = new List<ITraversalPreconditionResolver>(4);

        public CompositeTraversalPreconditionResolver(params ITraversalPreconditionResolver[] resolvers)
        {
            if (resolvers != null)
            {
                for (int i = 0; i < resolvers.Length; i++)
                {
                    if (resolvers[i] != null) _resolvers.Add(resolvers[i]);
                }
            }
        }

        public CompositeTraversalPreconditionResolver Add(ITraversalPreconditionResolver resolver)
        {
            if (resolver != null) _resolvers.Add(resolver);
            return this;
        }

        public PreconditionResolution Resolve(ITraversalPrecondition precondition, INavigationLink link, in NavQueryContext query)
        {
            PreconditionResolution best = PreconditionResolution.Unresolvable;
            for (int i = 0; i < _resolvers.Count; i++)
            {
                var candidate = _resolvers[i].Resolve(precondition, link, in query);
                if (!candidate.CanResolve) continue;
                if (!best.CanResolve || candidate.EstimatedCost < best.EstimatedCost)
                {
                    best = candidate;
                }
            }

            return best;
        }
    }

    /// <summary>
    /// Live cost and feasibility evaluation returned by an INavigationLink for a specific querying agent.
    /// </summary>
    public readonly struct TraversalEstimate
    {
        public readonly bool CanTraverse;
        public readonly float Cost;
        public readonly float EstimatedWaitSeconds;
        public readonly bool HasPrerequisiteAnchor;
        public readonly NavVec3 PrerequisiteAnchor;
        public readonly ITraversalPrecondition? BlockedPrecondition;

        public TraversalEstimate(
            bool canTraverse,
            float cost,
            float estimatedWaitSeconds = 0f,
            bool hasPrerequisiteAnchor = false,
            NavVec3 prerequisiteAnchor = default,
            ITraversalPrecondition? blockedPrecondition = null)
        {
            CanTraverse = canTraverse;
            Cost = cost;
            EstimatedWaitSeconds = estimatedWaitSeconds;
            HasPrerequisiteAnchor = hasPrerequisiteAnchor;
            PrerequisiteAnchor = prerequisiteAnchor;
            BlockedPrecondition = blockedPrecondition;
        }

        public static TraversalEstimate Impassable => default;

        public static TraversalEstimate Passable(
            float cost,
            float estimatedWaitSeconds = 0f,
            NavVec3? prerequisiteAnchor = null)
            => new TraversalEstimate(
                canTraverse: true,
                cost: MathF.Max(0.001f, cost),
                estimatedWaitSeconds: MathF.Max(0f, estimatedWaitSeconds),
                hasPrerequisiteAnchor: prerequisiteAnchor.HasValue,
                prerequisiteAnchor: prerequisiteAnchor ?? NavVec3.Zero);

        public static TraversalEstimate BlockedBy(ITraversalPrecondition precondition, float baseTraversalCost)
            => new TraversalEstimate(
                canTraverse: false,
                cost: MathF.Max(0.001f, baseTraversalCost),
                blockedPrecondition: precondition);
    }

    public readonly struct NavTraversalExecutionRequest
    {
        public readonly AgentId AgentId;
        public readonly NavPose FromPose;
        public readonly NavPose ToPose;
        public readonly bool ReverseDirection;
        public readonly IKnowledgeScope Knowledge;
        public readonly ICapabilityResolver Capabilities;

        public NavTraversalExecutionRequest(
            AgentId agentId,
            in NavPose fromPose,
            in NavPose toPose,
            bool reverseDirection,
            IKnowledgeScope knowledge,
            ICapabilityResolver capabilities)
        {
            AgentId = agentId;
            FromPose = fromPose;
            ToPose = toPose;
            ReverseDirection = reverseDirection;
            Knowledge = knowledge;
            Capabilities = capabilities;
        }
    }

    /// <summary>
    /// Open cross-domain or intra-domain transition edge (parkour jump, ledge climb, elevator with call button,
    /// destructible barrier, locked door, Surface <-> Air takeoff/land portal).
    /// Evaluates dynamic cost in A* and supplies a full Alive IActivityDefinition mounted via IDynamicActivityHost.
    /// </summary>
    public interface INavigationLink
    {
        string LinkId { get; }
        NavNodeRef EntryNode { get; }
        NavNodeRef ExitNode { get; }
        NavPose EntryPose { get; }
        NavPose ExitPose { get; }
        bool IsBidirectional { get; }
        bool IsEnabled { get; }
        NavAbilityTag RequiredAbility { get; }

        TraversalEstimate EvaluateTraversal(in NavQueryContext query, bool reverseDirection);
        IActivityDefinition CreateTraversalActivity(in NavTraversalExecutionRequest request);
    }

    // ==================== NAVIGATION DOMAINS ====================

    /// <summary>
    /// Pluggable navigable medium (3D Surface Voxel, 3D SVO Air, 2D Grid, Unity NavMesh, or custom game graph).
    /// </summary>
    public interface INavigationDomain
    {
        NavDomainId Id { get; }
        long TopologyVersion { get; }
        bool TrySampleNearest(in NavVec3 position, in NavQueryContext query, float maxRadius, out NavNodeRef node, out NavPose snappedPose);
        bool TryGetNodePose(int localNodeId, out NavPose pose);
        void CollectNeighbors(int localNodeId, in NavQueryContext query, IList<NavEdge> output);
        float EstimateHeuristic(in NavPose from, in NavPose to, in NavQueryContext query);
        void InvalidateBounds(in NavBounds bounds);
    }

    /// <summary>
    /// Optional domain capability that smooths contiguous intra-domain waypoints (e.g. surface string-pulling or 3D air LOS).
    /// </summary>
    public interface IRouteSmootherDomain
    {
        bool HasDirectLineOfTravel(in NavPose from, in NavPose to, in NavQueryContext query);
    }

    /// <summary>
    /// Optional domain capability advertising coarse chunk/region portal connectivity for long-range hierarchical routing.
    /// </summary>
    public interface IHierarchicalNavDomain
    {
        bool AreNodesInConnectedRegion(int fromLocalNodeId, int toLocalNodeId, in NavQueryContext query);
    }

    // ==================== BODY PORT, 6-DOF INTENTS & LOCAL AVOIDANCE ====================

    /// <summary>
    /// Engine-agnostic agent body pose capability for navigation activities (Position + SurfaceNormal + Velocity).
    /// </summary>
    public interface INavigationBodyCapability
    {
        NavVec3 Position { get; }
        NavVec3 SurfaceNormal { get; }
        NavVec3 Velocity { get; }
    }

    /// <summary>
    /// Full 6-DOF movement intent carrying target position, desired surface normal (Zero for volumetric air/water),
    /// speed, and arrival radius.
    /// </summary>
    public readonly struct NavSurfaceMoveIntent
    {
        public readonly NavVec3 TargetPosition;
        public readonly NavVec3 TargetNormal;
        public readonly NavVec3 DesiredDirection;
        public readonly float Speed;
        public readonly float ArrivalRadius;
        public readonly bool StopImmediately;

        public bool HasSurfaceNormal => TargetNormal.LengthSquared > 0.01f;

        public NavSurfaceMoveIntent(
            in NavVec3 targetPosition,
            in NavVec3 targetNormal,
            in NavVec3 desiredDirection,
            float speed,
            float arrivalRadius = 0.35f,
            bool stopImmediately = false)
        {
            TargetPosition = targetPosition;
            TargetNormal = targetNormal;
            DesiredDirection = desiredDirection;
            Speed = speed;
            ArrivalRadius = arrivalRadius;
            StopImmediately = stopImmediately;
        }

        public static NavSurfaceMoveIntent Halt => new NavSurfaceMoveIntent(
            NavVec3.Zero, NavVec3.Zero, NavVec3.Zero, 0f, 0f, stopImmediately: true);
    }

    public static class NavigationChannels
    {
        public static readonly ChannelKey<NavSurfaceMoveIntent> SurfaceMovement = new ChannelKey<NavSurfaceMoveIntent>("alive.navigation.surface_move");
    }

    public readonly struct LocalAvoidanceNeighbor
    {
        public readonly NavVec3 Position;
        public readonly NavVec3 Velocity;
        public readonly float Radius;

        public LocalAvoidanceNeighbor(in NavVec3 position, in NavVec3 velocity, float radius)
        {
            Position = position;
            Velocity = velocity;
            Radius = radius;
        }
    }

    public readonly struct LocalAvoidanceQuery
    {
        public readonly AgentId SelfId;
        public readonly NavVec3 SelfPosition;
        public readonly NavVec3 SelfVelocity;
        public readonly NavVec3 SurfaceNormal;
        public readonly float SelfRadius;
        public readonly NavVec3 PreferredVelocity;
        public readonly float MaxSpeed;

        public bool IsSurfaceBound => SurfaceNormal.LengthSquared > 0.01f;

        public LocalAvoidanceQuery(
            AgentId selfId,
            in NavVec3 selfPosition,
            in NavVec3 selfVelocity,
            in NavVec3 surfaceNormal,
            float selfRadius,
            in NavVec3 preferredVelocity,
            float maxSpeed)
        {
            SelfId = selfId;
            SelfPosition = selfPosition;
            SelfVelocity = selfVelocity;
            SurfaceNormal = surfaceNormal;
            SelfRadius = selfRadius;
            PreferredVelocity = preferredVelocity;
            MaxSpeed = maxSpeed;
        }
    }

    /// <summary>
    /// Open local crowd-avoidance port supporting floor, wall/ceiling tangent planes, 3D air volumes, and 2D planes.
    /// </summary>
    public interface ILocalAvoidanceSolver
    {
        NavVec3 ResolveVelocity(in LocalAvoidanceQuery query, ReadOnlySpan<LocalAvoidanceNeighbor> neighbors);
    }

    /// <summary>
    /// Built-in zero-GC velocity-obstacle + separation solver that automatically projects avoidance forces
    /// onto the surface tangent plane when walking on walls/ceilings, or operates in full 3D when flying/swimming.
    /// </summary>
    public sealed class TangentAndVolumeAvoidanceSolver : ILocalAvoidanceSolver
    {
        private readonly float _timeHorizonSeconds;
        private readonly float _separationWeight;
        private readonly float _velocityObstacleWeight;

        public TangentAndVolumeAvoidanceSolver(
            float timeHorizonSeconds = 1.25f,
            float separationWeight = 1.75f,
            float velocityObstacleWeight = 1.25f)
        {
            _timeHorizonSeconds = MathF.Max(0.1f, timeHorizonSeconds);
            _separationWeight = MathF.Max(0f, separationWeight);
            _velocityObstacleWeight = MathF.Max(0f, velocityObstacleWeight);
        }

        public NavVec3 ResolveVelocity(in LocalAvoidanceQuery query, ReadOnlySpan<LocalAvoidanceNeighbor> neighbors)
        {
            NavVec3 desired = query.PreferredVelocity;
            if (query.IsSurfaceBound)
            {
                desired = NavVec3.ProjectOnPlane(in desired, in query.SurfaceNormal);
            }

            if (neighbors.Length == 0 || query.MaxSpeed <= 0.001f)
            {
                return ClampSpeed(in desired, query.MaxSpeed);
            }

            NavVec3 steer = NavVec3.Zero;
            for (int i = 0; i < neighbors.Length; i++)
            {
                var n = neighbors[i];
                NavVec3 offset = query.SelfPosition - n.Position;
                if (query.IsSurfaceBound)
                {
                    offset = NavVec3.ProjectOnPlane(in offset, in query.SurfaceNormal);
                }

                float combinedRadius = query.SelfRadius + n.Radius;
                float distSq = offset.LengthSquared;
                float personalSpace = combinedRadius * 1.45f;

                if (distSq < personalSpace * personalSpace)
                {
                    float dist = MathF.Sqrt(MathF.Max(distSq, 1e-6f));
                    NavVec3 away = dist > 1e-4f
                        ? offset * (1f / dist)
                        : FallbackTangent(in query.SurfaceNormal, i);
                    float urgency = (personalSpace - dist) / personalSpace;
                    steer = steer + away * (urgency * query.MaxSpeed * _separationWeight);
                }

                // Predictive closest-point-of-approach (VO-lite)
                NavVec3 relPos = n.Position - query.SelfPosition;
                NavVec3 relVel = desired - n.Velocity;
                if (query.IsSurfaceBound)
                {
                    relPos = NavVec3.ProjectOnPlane(in relPos, in query.SurfaceNormal);
                    relVel = NavVec3.ProjectOnPlane(in relVel, in query.SurfaceNormal);
                }

                float relSpeedSq = relVel.LengthSquared;
                if (relSpeedSq > 1e-5f)
                {
                    float tCpa = Math.Clamp(NavVec3.Dot(in relPos, in relVel) / relSpeedSq, 0f, _timeHorizonSeconds);
                    NavVec3 futureSep = (query.SelfPosition + desired * tCpa) - (n.Position + n.Velocity * tCpa);
                    if (query.IsSurfaceBound)
                    {
                        futureSep = NavVec3.ProjectOnPlane(in futureSep, in query.SurfaceNormal);
                    }

                    float futureDistSq = futureSep.LengthSquared;
                    float safeRadius = combinedRadius * 1.15f;
                    if (futureDistSq < safeRadius * safeRadius)
                    {
                        float fDist = MathF.Sqrt(MathF.Max(futureDistSq, 1e-6f));
                        NavVec3 push = fDist > 1e-4f
                            ? futureSep * (1f / fDist)
                            : FallbackTangent(in query.SurfaceNormal, i + 1);
                        float weight = (1f - fDist / safeRadius) * (1f - tCpa / (_timeHorizonSeconds + 0.01f));
                        steer = steer + push * (weight * query.MaxSpeed * _velocityObstacleWeight);
                    }
                }
            }

            NavVec3 combined = desired + steer;
            if (query.IsSurfaceBound)
            {
                combined = NavVec3.ProjectOnPlane(in combined, in query.SurfaceNormal);
            }

            return ClampSpeed(in combined, query.MaxSpeed);
        }

        private static NavVec3 ClampSpeed(in NavVec3 v, float maxSpeed)
        {
            float sq = v.LengthSquared;
            if (sq <= maxSpeed * maxSpeed) return v;
            return v * (maxSpeed / MathF.Sqrt(sq));
        }

        private static NavVec3 FallbackTangent(in NavVec3 normal, int seed)
        {
            if (normal.LengthSquared < 0.01f)
            {
                return (seed & 1) == 0 ? NavVec3.Right : NavVec3.Forward;
            }

            NavVec3 refAxis = MathF.Abs(normal.Y) < 0.9f ? NavVec3.Up : NavVec3.Right;
            return NavVec3.Cross(in normal, in refAxis).Normalized;
        }
    }

    /// <summary>
    /// Optional capability exposing nearby dynamic agents for ILocalAvoidanceSolver.
    /// </summary>
    public interface INavigationCrowdObserver
    {
        int CollectNearbyNeighbors(AgentId selfId, in NavVec3 position, float searchRadius, Span<LocalAvoidanceNeighbor> buffer);
    }
}
