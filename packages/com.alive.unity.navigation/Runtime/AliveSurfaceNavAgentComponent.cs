#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;
using Alive.Intents;
using Alive.Navigation;
using UnityEngine;

namespace Alive.Unity.Navigation
{
    // ==================== OPEN SURFACE ACCEPTANCE POLICY MODELS ====================

    /// <summary>
    /// Extensible [SerializeReference] surface policy model configured on AliveSurfaceNavAgentComponent.
    /// </summary>
    [Serializable]
    public abstract class AliveSurfacePolicyModel
    {
        public abstract ISurfaceAcceptancePolicy CreatePolicy();
    }

    [Serializable]
    public sealed class FloorOnlyPolicyModel : AliveSurfacePolicyModel
    {
        [Range(5f, 85f)] public float maxSlopeDegrees = 48f;
        public override ISurfaceAcceptancePolicy CreatePolicy() => new GravityFloorSurfacePolicy(maxSlopeDegrees);
    }

    [Serializable]
    public sealed class AllSurfacesSpiderPolicyModel : AliveSurfacePolicyModel
    {
        public override ISurfaceAcceptancePolicy CreatePolicy() => AnySurfaceNormalPolicy.Instance;
    }

    [Serializable]
    public sealed class AirVolumeOnlyPolicyModel : AliveSurfacePolicyModel
    {
        public override ISurfaceAcceptancePolicy CreatePolicy() => AirVolumeOnlyPolicy.Instance;
    }

    [Serializable]
    public sealed class HybridSurfaceAndAirPolicyModel : AliveSurfacePolicyModel
    {
        public override ISurfaceAcceptancePolicy CreatePolicy() => AnySurfaceOrVolumePolicy.Instance;
    }

    /// <summary>
    /// Spherical-planet or dynamic gravity-field floor acceptance policy (e.g. Super Mario Galaxy planetoids,
    /// asteroids, or rotating space-station rings). Uses AliveSphericalGravityFieldComponent if assigned,
    /// or radial outward gravity around planetCenter.
    /// </summary>
    [Serializable]
    public sealed class SphericalPlanetFloorPolicyModel : AliveSurfacePolicyModel
    {
        public AliveSphericalGravityFieldComponent? gravityFieldComponent = null;
        public Transform? planetCenter = null;
        [Range(5f, 85f)] public float maxSlopeDegrees = 48f;

        public override ISurfaceAcceptancePolicy CreatePolicy()
        {
            if (gravityFieldComponent != null)
            {
                return new GravityFloorSurfacePolicy(maxSlopeDegrees, gravityFieldComponent);
            }

            Vector3 center = planetCenter != null ? planetCenter.position : Vector3.zero;
            return new GravityFloorSurfacePolicy(maxSlopeDegrees, new SphericalPlanetGravityField(center.ToNav()));
        }
    }

    // ==================== OPEN DYNAMIC COST MODIFIER MODELS ====================

    /// <summary>
    /// Extensible [SerializeReference] cost modifier model plugged into NavigationAgentProfile.
    /// Built-in modifiers (SurfaceTag multiplier, BoolFact stealth/penalty on Ability links) and custom game modifiers are equal.
    /// </summary>
    [Serializable]
    public abstract class AliveNavCostModifierModel
    {
        public abstract INavigationCostModifier? CreateModifier();
    }

    [Serializable]
    public sealed class SurfaceTagCostModifierModel : AliveNavCostModifierModel
    {
        public NavSurfaceTagRef surfaceTag = new NavSurfaceTagRef();
        public float costMultiplier = 2.0f;

        public override INavigationCostModifier? CreateModifier()
            => surfaceTag.IsAssigned ? new SurfaceTagCostModifier(surfaceTag.ToSurfaceTag(), costMultiplier) : null;
    }

    [Serializable]
    public sealed class BoolFactAbilityPenaltyModifierModel : AliveNavCostModifierModel
    {
        public BoolFactRef conditionFact = new BoolFactRef();
        public bool expectedFactValue = true;
        public NavAbilityTagRef affectedAbility = new NavAbilityTagRef();
        public float costMultiplier = 10.0f;
        public bool forbidCompletely = false;

        public override INavigationCostModifier? CreateModifier()
            => conditionFact.IsAssigned && affectedAbility.IsAssigned
                ? new Impl(conditionFact.ToFactKey(), expectedFactValue, affectedAbility.ToAbilityTag(), forbidCompletely ? float.PositiveInfinity : costMultiplier)
                : null;

        private sealed class Impl : INavigationCostModifier
        {
            private readonly FactKey<bool> _fact;
            private readonly bool _expected;
            private readonly NavAbilityTag _ability;
            private readonly float _mult;

            public Impl(FactKey<bool> fact, bool expected, NavAbilityTag ability, float mult)
                => (_fact, _expected, _ability, _mult) = (fact, expected, ability, mult);

            public float ModifyEdgeCost(in NavPose from, in NavPose to, float baseCost, in NavQueryContext query) => baseCost;

            public float ModifyLinkCost(INavigationLink link, in TraversalEstimate estimate, float currentCost, in NavQueryContext query)
            {
                if (link.RequiredAbility == _ability && query.Knowledge.BindRead(_fact).GetOrDefault() == _expected)
                {
                    return currentCost * _mult;
                }

                return currentCost;
            }
        }
    }

    /// <summary>
    /// Designer-configurable open modifier enforcing static or live KnowledgeScope maximum link distance
    /// (e.g. per-spider leap range between columns, dynamically reduced when injured or fatigued!).
    /// </summary>
    [Serializable]
    public sealed class AbilityLinkRangeModifierModel : AliveNavCostModifierModel
    {
        public NavAbilityTagRef affectedAbility = new NavAbilityTagRef();
        public float maxDistance = 6.5f;
        public FloatFactRef optionalDynamicRangeFact = new FloatFactRef();
        public BoolFactRef optionalDisableWhenTrueFact = new BoolFactRef();
        public float costMultiplier = 1.0f;

        public override INavigationCostModifier? CreateModifier()
            => affectedAbility.IsAssigned
                ? new AbilityLinkDistanceLimitModifier(
                    affectedAbility.ToAbilityTag(),
                    maxDistance,
                    optionalDynamicRangeFact.IsAssigned ? optionalDynamicRangeFact.ToFactKey() : null,
                    optionalDisableWhenTrueFact.IsAssigned ? optionalDisableWhenTrueFact.ToFactKey() : null,
                    costMultiplier)
                : null;
    }

    // ==================== 6-DOF SURFACE, 3D FLIGHT & 2D MOTOR COMPONENT ====================

    /// <summary>
    /// Drop-in zero-NavMeshAgent 6-DOF locomotion &amp; navigation component for:
    /// - Wall &amp; ceiling crawling enemies (smoothly aligns transform.up to SurfaceNormal!)
    /// - 3D flying drones / harpies (full 3D movement through VolumetricOctreeNavDomain)
    /// - 2D flying / top-down agents (XY plane via Grid2DNavDomain)
    /// - Humans / parkour runners / breachers using Smart Traversal Links (elevators, doors, destructible walls)
    /// Composes cleanly with any other Intent channels via options.ConfigureIntentArbitrator(...).
    /// </summary>
    public sealed class AliveSurfaceNavAgentComponent : MonoBehaviour,
        IAliveCapabilityContributor,
        IAliveNavCrowdAgent,
        IChannelActuator<NavSurfaceMoveIntent>,
        IAliveGizmoContributor
    {
        [Header("World & Profile")]
        public AliveNavigationWorldComponent? navigationWorld = null;
        public float agentRadius = 0.4f;
        public float agentHeight = 1.6f;
        public float moveSpeed = 4.5f;
        [SerializeReference] public AliveSurfacePolicyModel? surfacePolicy = new FloorOnlyPolicyModel();
        public List<NavAbilityTagRef> abilities = new List<NavAbilityTagRef>();
        [SerializeReference] public List<AliveNavCostModifierModel> costModifiers = new List<AliveNavCostModifierModel>();

        [Header("6-DOF Motion & Avoidance")]
        public bool orientToSurfaceNormal = true;
        public float rotationSpeedDegrees = 420f;
        public bool constrain2DXY = false;
        public bool enableLocalAvoidance = true;
        public float lookTurnSpeedDegrees = 360f;

        private AliveNavigationWorldComponent? _resolvedWorld;
        private UnityNavigationBodyCapability? _bodyCap;
        private NavigationAgentProfile? _liveProfile;
        private AgentId _agentId;
        private Vector3 _lastTargetPos;
        private Vector3 _currentNormal = Vector3.up;
        private Vector3 _velocity;
        private bool _isMoving;

        public AgentId CrowdAgentId => _agentId;
        public Vector3 CrowdPosition => transform.position;
        public Vector3 CrowdVelocity => _velocity;
        public float CrowdRadius => _liveProfile != null ? _liveProfile.Radius : agentRadius;
        public Vector3 CurrentSurfaceNormal => _currentNormal;
        public bool IsMoving => _isMoving;
        public NavigationAgentProfile? LiveProfile => _liveProfile;

        /// <summary>
        /// Dynamically swaps surface policy at runtime without rebuilding AgentRuntime (e.g. shapeshifting human -> flying bat).
        /// </summary>
        public void SetSurfacePolicy(ISurfaceAcceptancePolicy policy) => _liveProfile?.SetSurfacePolicy(policy);

        public void GrantAbility(NavAbilityTag ability) => _liveProfile?.WithAbility(ability);
        public void RevokeAbility(NavAbilityTag ability) => _liveProfile?.RemoveAbility(ability);
        public void SetMoveSpeed(float speed) { moveSpeed = speed; _liveProfile?.SetMoveSpeed(speed); }
        public void SetDimensions(float radius, float height) { agentRadius = radius; agentHeight = height; _liveProfile?.SetDimensions(radius, height); }

        private void OnEnable()
        {
            _resolvedWorld = navigationWorld != null ? navigationWorld : FindAnyObjectByType<AliveNavigationWorldComponent>();
            _resolvedWorld?.RegisterCrowdAgent(this);
        }

        private void OnDisable()
        {
            _resolvedWorld?.UnregisterCrowdAgent(this);
        }

        public void ContributeCapabilities(AgentBuildOptions options)
        {
            _resolvedWorld = navigationWorld != null ? navigationWorld : FindAnyObjectByType<AliveNavigationWorldComponent>();
            _agentId = options.AgentId;
            _currentNormal = surfacePolicy is AirVolumeOnlyPolicyModel ? Vector3.zero : transform.up;
            _bodyCap = new UnityNavigationBodyCapability(transform, _currentNormal);

            var abilityList = new List<NavAbilityTag>(abilities.Count);
            for (int i = 0; i < abilities.Count; i++)
            {
                if (abilities[i] != null && abilities[i].IsAssigned)
                {
                    abilityList.Add(abilities[i].ToAbilityTag());
                }
            }

            var modList = new List<INavigationCostModifier>(costModifiers.Count);
            for (int i = 0; i < costModifiers.Count; i++)
            {
                var compiled = costModifiers[i]?.CreateModifier();
                if (compiled != null) modList.Add(compiled);
            }

            _liveProfile = new NavigationAgentProfile(
                agentRadius,
                agentHeight,
                moveSpeed,
                (surfacePolicy ?? new FloorOnlyPolicyModel()).CreatePolicy(),
                abilityList,
                modList);

            options.WithCapability<IUnityTransformCapability>(new UnityTransformCapability(transform));
            options.WithCapability<INavigationBodyCapability>(_bodyCap);
            options.WithCapability(_liveProfile);

            if (_resolvedWorld != null)
            {
                options.WithCapability<INavigationWorld>(_resolvedWorld.NavigationWorld);
                options.WithCapability<INavigationPlanner>(_resolvedWorld.Planner);
                options.WithCapability<INavigationCrowdObserver>(_resolvedWorld);
                _resolvedWorld.RegisterCrowdAgent(this);
            }

            if (enableLocalAvoidance)
            {
                options.WithCapability<ILocalAvoidanceSolver>(new TangentAndVolumeAvoidanceSolver());
            }

            options.ConfigureIntentArbitrator(builder =>
            {
                builder.ChannelOrReplace(NavigationChannels.SurfaceMovement, new HighestPriorityPolicy<NavSurfaceMoveIntent>(), this);
                builder.ChannelOrReplace(UnityNavigationChannels.Look, new WeightedBlendPolicy<UnityLookIntent>(new UnityLookIntentBlender()), new TransformLookActuator(transform));
            });
        }

        public void Apply(in NavSurfaceMoveIntent intent, in SimulationTime time)
        {
            float dt = Mathf.Max(0.0001f, time.DeltaSeconds);
            if (intent.StopImmediately || intent.Speed <= 0.001f)
            {
                OnIdle(in time);
                return;
            }

            _isMoving = true;
            Vector3 targetPos = intent.TargetPosition.ToUnity();
            if (constrain2DXY) targetPos.z = transform.position.z;
            _lastTargetPos = targetPos;

            Vector3 dir = intent.DesiredDirection.ToUnity();
            if (constrain2DXY) dir.z = 0f;
            if (dir.sqrMagnitude < 1e-5f) dir = (targetPos - transform.position);
            if (constrain2DXY) dir.z = 0f;

            float dist = Vector3.Distance(transform.position, targetPos);
            float step = intent.Speed * dt;
            Vector3 prevPos = transform.position;

            if (dist <= step && dir.sqrMagnitude > 1e-5f)
            {
                transform.position = targetPos;
            }
            else if (dir.sqrMagnitude > 1e-5f)
            {
                transform.position += dir.normalized * step;
            }

            _velocity = (transform.position - prevPos) / dt;
            _bodyCap?.UpdateVelocity(dt);

            // 6-DOF rotation: align to surface normal on floors/walls/ceilings, or flight heading in 3D air!
            if (intent.HasSurfaceNormal && orientToSurfaceNormal && !constrain2DXY)
            {
                Vector3 targetNorm = intent.TargetNormal.ToUnity().normalized;
                _currentNormal = Vector3.Slerp(_currentNormal.sqrMagnitude > 0.01f ? _currentNormal : transform.up, targetNorm, Mathf.Clamp01(dt * 12f)).normalized;
                _bodyCap?.SetSurfaceNormal(_currentNormal);

                Vector3 moveFwd = Vector3.ProjectOnPlane(dir, _currentNormal);
                if (moveFwd.sqrMagnitude > 1e-4f)
                {
                    Quaternion desiredRot = Quaternion.LookRotation(moveFwd.normalized, _currentNormal);
                    transform.rotation = Quaternion.RotateTowards(transform.rotation, desiredRot, rotationSpeedDegrees * dt);
                }
            }
            else if (constrain2DXY)
            {
                _currentNormal = Vector3.zero;
                _bodyCap?.SetSurfaceNormal(Vector3.zero);
                if (dir.sqrMagnitude > 1e-4f)
                {
                    float angle = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg - 90f;
                    transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.Euler(0f, 0f, angle), rotationSpeedDegrees * dt);
                }
            }
            else
            {
                // 3D volumetric flight orientation
                _currentNormal = Vector3.zero;
                _bodyCap?.SetSurfaceNormal(Vector3.zero);
                if (dir.sqrMagnitude > 1e-4f)
                {
                    Quaternion desiredRot = Quaternion.LookRotation(dir.normalized, Vector3.up);
                    transform.rotation = Quaternion.RotateTowards(transform.rotation, desiredRot, rotationSpeedDegrees * dt);
                }
            }
        }

        public void OnIdle(in SimulationTime time)
        {
            _isMoving = false;
            _velocity = Vector3.zero;
            _bodyCap?.UpdateVelocity(Mathf.Max(0.001f, time.DeltaSeconds));
        }

        public void DrawAliveGizmos(AgentRuntime runtime, bool selected)
        {
            if (!_isMoving) return;
            Gizmos.color = _currentNormal.sqrMagnitude > 0.01f
                ? new Color(0.25f, 0.95f, 0.72f, 0.9f)
                : new Color(0.40f, 0.80f, 1.0f, 0.9f);
            Gizmos.DrawLine(transform.position, _lastTargetPos);
            Gizmos.DrawSphere(_lastTargetPos, 0.12f);

            if (_currentNormal.sqrMagnitude > 0.01f)
            {
                Gizmos.color = Color.magenta;
                Gizmos.DrawLine(transform.position, transform.position + _currentNormal * 0.7f);
            }
        }
    }
}
