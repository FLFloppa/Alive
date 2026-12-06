#nullable enable
using System;
using System.Collections.Generic;
using Alive.Composition;
using Alive.Coordination;
using Alive.Core;
using Alive.Intents;
using Alive.SmartObjects;
using Alive.Unity.Navigation;
using UnityEngine;
using UnityEngine.AI;

namespace Alive.Unity.Authoring
{
    /// <summary>
    /// Drop-in zero-code locomotion &amp; look body contributor for any 3D Unity NavMesh agent.
    /// Automatically wires IUnityTransformCapability and IntentArbitrator (Locomotion + Look channels).
    /// </summary>
    [RequireComponent(typeof(NavMeshAgent))]
    public sealed class AliveNavMeshBodyComponent : MonoBehaviour, IAliveCapabilityContributor
    {
        public void ContributeCapabilities(AgentBuildOptions options)
        {
            var nav = GetComponent<NavMeshAgent>();
            if (nav == null) return;

            options.WithCapability<IUnityTransformCapability>(new UnityTransformCapability(transform));
            options.WithCapability<IPathfinderCapability>(new UnityNavMeshPathfinder(nav.areaMask));
            options.ConfigureIntentArbitrator(b => b
                .ChannelOrReplace(UnityNavigationChannels.Locomotion, new ExclusiveLeaseOrPriorityPolicy<UnityMoveIntent>(), new NavMeshChannelActuator(nav))
                .ChannelOrReplace(UnityNavigationChannels.Steering, new ExclusiveLeaseOrPriorityPolicy<UnitySteeringIntent>(), new NavMeshSteeringActuator(nav))
                .ChannelOrReplace(UnityNavigationChannels.Look, new WeightedBlendPolicy<UnityLookIntent>(new UnityLookIntentBlender()), new TransformLookActuator(transform)));
        }
    }

    /// <summary>
    /// Extensible [SerializeReference] pathfinder provider for AlivePathSteeringBodyComponent.
    /// Built-in NavMesh/Direct providers and custom game pathfinders (A* Grid, 3D Octree, Graph) are 100% equal.
    /// </summary>
    [Serializable]
    public abstract class AlivePathfinderProvider
    {
        public abstract IPathfinderCapability CreatePathfinder(GameObject owner);
    }

    [Serializable]
    public sealed class UnityNavMeshPathfinderProvider : AlivePathfinderProvider
    {
        public int areaMask = NavMesh.AllAreas;
        public override IPathfinderCapability CreatePathfinder(GameObject owner) => new UnityNavMeshPathfinder(areaMask);
    }

    [Serializable]
    public sealed class DirectPathfinderProvider : AlivePathfinderProvider
    {
        public override IPathfinderCapability CreatePathfinder(GameObject owner) => DirectPathfinder.Instance;
    }

    /// <summary>
    /// Extensible [SerializeReference] locomotion motor provider for AlivePathSteeringBodyComponent.
    /// Built-in CharacterController/Transform motors and custom game motors (KCC, Rigidbody, RootMotion) are 100% equal.
    /// </summary>
    [Serializable]
    public abstract class AliveLocomotionMotorProvider
    {
        public virtual bool IsPlanarXZ => true;
        public abstract IAliveLocomotionMotor? CreateMotor(GameObject owner);
    }

    [Serializable]
    public sealed class ReadOnlyMotorProvider : AliveLocomotionMotorProvider
    {
        public override IAliveLocomotionMotor? CreateMotor(GameObject owner) => null;
    }

    [Serializable]
    public sealed class CharacterControllerMotorProvider : AliveLocomotionMotorProvider
    {
        public float turnSpeedDegrees = 420f;
        public float gravity = -18f;

        public override IAliveLocomotionMotor? CreateMotor(GameObject owner)
            => new CharacterControllerMotor(owner.GetComponent<CharacterController>(), owner.transform, turnSpeedDegrees, gravity);
    }

    [Serializable]
    public sealed class DirectTransform3DMotorProvider : AliveLocomotionMotorProvider
    {
        public float turnSpeedDegrees = 420f;

        public override IAliveLocomotionMotor? CreateMotor(GameObject owner)
            => new DirectTransformMotor(owner.transform, turnSpeedDegrees, is2D: false);
    }

    [Serializable]
    public sealed class DirectTransform2DMotorProvider : AliveLocomotionMotorProvider
    {
        public override bool IsPlanarXZ => false;

        public override IAliveLocomotionMotor? CreateMotor(GameObject owner)
            => new DirectTransformMotor(owner.transform, turnSpeed: 0f, is2D: true);
    }

    internal sealed class DirectTransformMotor : IAliveLocomotionMotor
    {
        private readonly Transform _transform;
        private readonly float _turnSpeed;
        private readonly bool _is2D;

        public DirectTransformMotor(Transform transform, float turnSpeed, bool is2D)
            => (_transform, _turnSpeed, _is2D) = (transform, turnSpeed, is2D);

        public void ApplyLocomotion(in UnitySteeringState state, float deltaTime)
        {
            float dt = Mathf.Max(0.0001f, deltaTime);
            if (_is2D)
            {
                Vector3 delta = new Vector3(state.DesiredVelocity.x, state.DesiredVelocity.y, 0f) * dt;
                _transform.position += delta;
            }
            else
            {
                Vector3 flatVel = new Vector3(state.DesiredVelocity.x, 0f, state.DesiredVelocity.z);
                _transform.position += flatVel * dt;
                if (flatVel.sqrMagnitude > 0.001f)
                {
                    var targetRot = Quaternion.LookRotation(flatVel.normalized, Vector3.up);
                    _transform.rotation = Quaternion.RotateTowards(_transform.rotation, targetRot, _turnSpeed * dt);
                }
            }
        }

        public void OnLocomotionIdle(float deltaTime) { }
    }

    internal sealed class CharacterControllerMotor : IAliveLocomotionMotor
    {
        private readonly CharacterController? _cc;
        private readonly Transform _transform;
        private readonly float _turnSpeed;
        private readonly float _gravity;

        public CharacterControllerMotor(CharacterController? cc, Transform transform, float turnSpeed, float gravity)
            => (_cc, _transform, _turnSpeed, _gravity) = (cc, transform, turnSpeed, gravity);

        public void ApplyLocomotion(in UnitySteeringState state, float deltaTime)
        {
            if (_cc == null || !_cc.enabled) return;
            float dt = Mathf.Max(0.0001f, deltaTime);
            Vector3 vel = new Vector3(state.DesiredVelocity.x, _cc.isGrounded ? -1f : _gravity * dt, state.DesiredVelocity.z);
            _cc.Move(vel * dt);

            Vector3 flatDir = new Vector3(state.DesiredDirection.x, 0f, state.DesiredDirection.z);
            if (flatDir.sqrMagnitude > 0.001f)
            {
                var targetRot = Quaternion.LookRotation(flatDir.normalized, Vector3.up);
                _transform.rotation = Quaternion.RotateTowards(_transform.rotation, targetRot, _turnSpeed * dt);
            }
        }

        public void OnLocomotionIdle(float deltaTime)
        {
            if (_cc != null && _cc.enabled && !_cc.isGrounded)
            {
                _cc.Move(new Vector3(0f, _gravity * Mathf.Max(0.0001f, deltaTime), 0f));
            }
        }
    }

    /// <summary>
    /// Zero-NavMeshAgent decoupled locomotion body for games with custom character controllers
    /// (CharacterController, Rigidbody, KCC, Root Motion, 2D, or flying units).
    /// Resolves IPathfinderCapability and IAliveLocomotionMotor via local MonoBehaviour components first,
    /// falling back to open [SerializeReference] providers (zero closed enums).
    /// </summary>
    public sealed class AlivePathSteeringBodyComponent : MonoBehaviour, IAliveCapabilityContributor
    {
        [SerializeReference] private AlivePathfinderProvider? pathfinderProvider = new UnityNavMeshPathfinderProvider();
        [SerializeReference] private AliveLocomotionMotorProvider? motorProvider = new ReadOnlyMotorProvider();
        [SerializeField] private float cornerReachRadius = 0.45f;
        [SerializeField] private float repathIntervalSeconds = 0.35f;

        private PathFollowingSteeringActuator? _actuator;

        public AlivePathfinderProvider? PathfinderProvider { get => pathfinderProvider; set => pathfinderProvider = value; }
        public AliveLocomotionMotorProvider? MotorProvider { get => motorProvider; set => motorProvider = value; }
        public UnitySteeringState CurrentState => _actuator != null ? _actuator.CurrentState : UnitySteeringState.Idle;
        public ReadOnlySpan<Vector3> ActiveCorners => _actuator != null ? _actuator.ActiveCorners : ReadOnlySpan<Vector3>.Empty;
        public Vector3 DesiredVelocity => CurrentState.DesiredVelocity;
        public Vector3 NextCorner => CurrentState.NextCorner;
        public bool IsMoving => CurrentState.IsMoving;

        public void ContributeCapabilities(AgentBuildOptions options)
        {
            var bodyCap = new UnityTransformCapability(transform);

            IPathfinderCapability pathfinder = GetComponent<IPathfinderCapability>()
                ?? pathfinderProvider?.CreatePathfinder(gameObject)
                ?? DirectPathfinder.Instance;

            IAliveLocomotionMotor? motor = GetComponent<IAliveLocomotionMotor>()
                ?? motorProvider?.CreateMotor(gameObject);

            bool planarXZ = motorProvider == null || motorProvider.IsPlanarXZ;

            _actuator = new PathFollowingSteeringActuator(
                bodyCap,
                pathfinder,
                motor,
                maxCorners: 64,
                cornerReachRadius: cornerReachRadius,
                repathIntervalSeconds: repathIntervalSeconds,
                planarXZ: planarXZ);

            options.WithCapability<IUnityTransformCapability>(bodyCap);
            options.WithCapability<IPathfinderCapability>(pathfinder);
            options.ConfigureIntentArbitrator(b => b
                .ChannelOrReplace(UnityNavigationChannels.Locomotion, new ExclusiveLeaseOrPriorityPolicy<UnityMoveIntent>(), _actuator)
                .ChannelOrReplace(UnityNavigationChannels.Steering, new ExclusiveLeaseOrPriorityPolicy<UnitySteeringIntent>(), _actuator)
                .ChannelOrReplace(UnityNavigationChannels.Look, new WeightedBlendPolicy<UnityLookIntent>(new UnityLookIntentBlender()), new TransformLookActuator(transform)));
        }

        private void OnDrawGizmosSelected()
        {
            if (_actuator == null) return;
            var corners = _actuator.ActiveCorners;
            if (corners.Length < 2) return;

            Gizmos.color = new Color(0.25f, 0.92f, 0.65f, 0.9f);
            for (int i = 0; i < corners.Length - 1; i++)
            {
                Gizmos.DrawLine(corners[i] + Vector3.up * 0.12f, corners[i + 1] + Vector3.up * 0.12f);
                Gizmos.DrawSphere(corners[i + 1] + Vector3.up * 0.12f, 0.12f);
            }
        }
    }

    /// <summary>
    /// Drop-in zero-code Animator &amp; AudioSource capability bridge for PlayAnimatorTrigger and PlayAudioClip nodes.
    /// </summary>
    public sealed class AliveActorEffectsComponent : MonoBehaviour, IAliveCapabilityContributor
    {
        [SerializeField] private Animator? animator = null;
        [SerializeField] private AudioSource? audioSource = null;

        public void ContributeCapabilities(AgentBuildOptions options)
        {
            var anim = animator != null ? animator : GetComponentInChildren<Animator>();
            var audio = audioSource != null ? audioSource : GetComponent<AudioSource>();

            if (anim != null) options.WithCapability<IAliveAnimatorCapability>(new AnimatorAdapter(anim));
            if (audio != null) options.WithCapability<IAliveAudioCapability>(new AudioAdapter(audio));
        }

        private sealed class AnimatorAdapter : IAliveAnimatorCapability
        {
            private readonly Animator _anim;
            public AnimatorAdapter(Animator anim) => _anim = anim;
            public void SetTrigger(string triggerName) { if (_anim != null) _anim.SetTrigger(triggerName); }
            public void SetBool(string paramName, bool value) { if (_anim != null) _anim.SetBool(paramName, value); }
        }

        private sealed class AudioAdapter : IAliveAudioCapability
        {
            private readonly AudioSource _src;
            public AudioAdapter(AudioSource src) => _src = src;
            public void PlayOneShot(AudioClip clip, float volume) { if (_src != null && clip != null) _src.PlayOneShot(clip, volume); }
        }
    }

    /// <summary>
    /// Explicit scene-level SmartObjectRegistry host (no global static singleton in Alive.Core).
    /// </summary>
    public sealed class AliveSmartObjectWorldComponent : MonoBehaviour
    {
        private SmartObjectRegistry? _registry;
        public ISmartObjectRegistry Registry => _registry ??= new SmartObjectRegistry();
    }

    /// <summary>
    /// Turns any 3D GameObject (chair, campfire, medstation, anvil, cover post) into a no-code Alive Smart Object
    /// with a typed SmartTagRef and an authored AliveBlueprintAsset interaction.
    /// </summary>
    public sealed class AliveSmartObjectComponent : MonoBehaviour
    {
        [SerializeField] private SmartTagRef smartTag = new SmartTagRef();
        [SerializeField] private AliveBlueprintAsset? interactionBlueprint = null;
        [SerializeField] private Transform? interactionPoint = null;
        [SerializeField] private AliveSmartObjectWorldComponent? worldRegistry = null;

        private SmartObjectSlot? _slot;

        public SmartTagRef SmartTag => smartTag;
        public AliveBlueprintAsset? InteractionBlueprint { get => interactionBlueprint; set => interactionBlueprint = value; }
        public ISmartObjectSlot? Slot => _slot;

        private void Awake()
        {
            RegisterInWorld();
        }

        public void RegisterInWorld()
        {
            if (_slot != null || !smartTag.IsAssigned) return;

            var world = worldRegistry != null ? worldRegistry : FindAnyObjectByType<AliveSmartObjectWorldComponent>();
            if (world == null)
            {
                var go = new GameObject("AliveSmartObjectWorld");
                world = go.AddComponent<AliveSmartObjectWorldComponent>();
            }

            IActivityDefinition interaction = interactionBlueprint != null && interactionBlueprint.RootNode != null
                ? interactionBlueprint.Compile()!
                : AliveCompose.Delay($"{name}_use_delay", 2.0);

            var anchor = interactionPoint != null ? interactionPoint : transform;
            var extraCaps = new CapabilityMap()
                .Add<IUnityTransformCapability>(new UnityTransformCapability(anchor));

            _slot = new SmartObjectSlot(
                slotId: $"{name}_slot",
                objectId: name,
                interactionActivity: interaction,
                tag: smartTag.ToSmartTag(),
                extraCapabilities: extraCaps);

            world.Registry.Register(_slot);
        }

        private void OnDestroy()
        {
            if (_slot != null)
            {
                var world = worldRegistry != null ? worldRegistry : FindAnyObjectByType<AliveSmartObjectWorldComponent>();
                world?.Registry.Unregister(_slot);
                _slot = null;
            }
        }

        private void OnDrawGizmos()
        {
            Gizmos.color = _slot != null && _slot.IsReserved ? Color.red : new Color(0.25f, 0.9f, 0.5f, 0.85f);
            Gizmos.DrawWireCube(transform.position + Vector3.up * 0.5f, new Vector3(1.2f, 1.0f, 1.2f));
        }
    }

    /// <summary>
    /// Connects an AliveAgentHost to the scene's AliveSmartObjectWorldComponent so UseSmartObject nodes bind cleanly.
    /// </summary>
    public sealed class AliveSmartObjectUserComponent : MonoBehaviour, IAliveCapabilityContributor
    {
        [SerializeField] private AliveSmartObjectWorldComponent? worldRegistry = null;

        public void ContributeCapabilities(AgentBuildOptions options)
        {
            var world = worldRegistry != null ? worldRegistry : FindAnyObjectByType<AliveSmartObjectWorldComponent>();
            if (world != null)
            {
                options.WithCapability<ISmartObjectRegistry>(world.Registry);
            }
        }
    }

    [Serializable]
    public sealed class SquadTokenPoolConfigEntry
    {
        public TokenRef token = new TokenRef();
        public int capacity = 2;
        public double cooldownSeconds = 1.5;
    }

    /// <summary>
    /// No-code Squad / AI Director host owning a shared Group KnowledgeScope, TokenPoolSet, and SquadRoster.
    /// </summary>
    public sealed class AliveSquadHostComponent : MonoBehaviour, IAliveCapabilityContributor
    {
        [SerializeField] private string squadId = "squad_alpha";
        [SerializeField] private List<SquadTokenPoolConfigEntry> tokenPools = new List<SquadTokenPoolConfigEntry>();
        [SerializeReference] private List<AliveFactBinding> initialSquadFacts = new List<AliveFactBinding>();

        private KnowledgeScope? _squadScope;
        private TokenPoolSet? _poolSet;
        private SquadRoster? _roster;
        private readonly List<IAliveLiveFactSync> _liveSquadFactSyncs = new List<IAliveLiveFactSync>(4);
        private bool _initialized;

        public List<SquadTokenPoolConfigEntry> TokenPoolConfigs => tokenPools;
        public List<AliveFactBinding> InitialSquadFacts => initialSquadFacts;
        public KnowledgeScope SquadScope { get { EnsureInitialized(); return _squadScope!; } }
        public ITokenPoolSet TokenPools { get { EnsureInitialized(); return _poolSet!; } }
        public ISquadRoster Roster { get { EnsureInitialized(); return _roster!; } }

        private void Awake() => EnsureInitialized();

        private void Update()
        {
            for (int i = 0; i < _liveSquadFactSyncs.Count; i++)
            {
                _liveSquadFactSyncs[i].Sync();
            }
        }

        public void EnsureInitialized()
        {
            if (_initialized) return;
            _initialized = true;

            string id = string.IsNullOrWhiteSpace(squadId) ? name : squadId;
            _squadScope = new KnowledgeScope(id);
            _roster = new SquadRoster(id);
            _poolSet = new TokenPoolSet();

            for (int i = 0; i < tokenPools.Count; i++)
            {
                var cfg = tokenPools[i];
                if (cfg != null && cfg.token.IsAssigned && cfg.capacity > 0)
                {
                    _poolSet.Add(cfg.token.ToTokenKey(), cfg.capacity, Math.Max(0.0, cfg.cooldownSeconds));
                }
            }

            _liveSquadFactSyncs.Clear();
            for (int i = 0; i < initialSquadFacts.Count; i++)
            {
                var binding = initialSquadFacts[i];
                if (binding == null) continue;
                var liveSync = binding.CreateLiveSync(_squadScope);
                if (liveSync != null)
                {
                    _liveSquadFactSyncs.Add(liveSync);
                }
                else
                {
                    binding.ApplyTo(_squadScope);
                }
            }
        }

        public void ContributeCapabilities(AgentBuildOptions options)
        {
            EnsureInitialized();
            options.WithCapability<ITokenPoolSet>(_poolSet!);
            options.WithCapability<ISquadRoster>(_roster!);
            if (Application.isPlaying)
            {
                options.WithKnowledgeScope(_squadScope!);
            }
        }

        private void OnDestroy()
        {
            _squadScope?.Dispose();
        }
    }

    /// <summary>
    /// Connects an AliveAgentHost to an AliveSquadHostComponent so it inherits squad Knowledge and can acquire tactical tokens.
    /// </summary>
    public sealed class AliveSquadMemberComponent : MonoBehaviour, IAliveCapabilityContributor
    {
        [SerializeField] private AliveSquadHostComponent? squadHost = null;
        private KnowledgeScope? _memberScope;

        public AliveSquadHostComponent? SquadHost { get => squadHost; set => squadHost = value; }

        public void ContributeCapabilities(AgentBuildOptions options)
        {
            var host = squadHost != null ? squadHost : FindAnyObjectByType<AliveSquadHostComponent>();
            if (host == null) return;

            host.EnsureInitialized();
            options.WithCapability<ITokenPoolSet>(host.TokenPools);

            if (Application.isPlaying)
            {
                _memberScope?.Dispose();
                _memberScope = (KnowledgeScope)host.SquadScope.CreateChild(name);
                options.WithKnowledgeScope(_memberScope);
            }
        }

        private void OnDestroy()
        {
            _memberScope?.Dispose();
            _memberScope = null;
        }
    }
}
