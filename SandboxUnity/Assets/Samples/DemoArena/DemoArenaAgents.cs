#nullable enable
using System;
using System.Collections.Generic;
using Alive.BehaviorTree;
using Alive.Composition;
using Alive.Coordination;
using Alive.Core;
using Alive.FSM;
using Alive.Intents;
using Alive.Perception;
using Alive.SmartObjects;
using Alive.SpatialQuery;
using Alive.Unity;
using Alive.Unity.Navigation;
using Alive.Utility;
using UnityEngine;
using UnityEngine.AI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace Alive.Sandbox.DemoArena
{
    public static class DemoArenaFacts
    {
        public static readonly FactKey<float> ThreatLevel = new FactKey<float>("demo.threat_level");
        public static readonly FactKey<float> HealthRatio = new FactKey<float>("demo.health_ratio", FactPersistence.Persistent);
        public static readonly FactKey<bool> HasTarget = new FactKey<bool>("demo.has_target");
        public static readonly FactKey<Vector3> TargetPos = new FactKey<Vector3>("demo.target_pos");
        public static readonly FactKey<float> DistanceToTarget = new FactKey<float>("demo.target_distance");
        public static readonly FactKey<bool> IncomingGrenade = new FactKey<bool>("demo.incoming_grenade");
        public static readonly FactKey<Vector3> GrenadePos = new FactKey<Vector3>("demo.grenade_pos");
        public static readonly FactKey<string> VisualState = new FactKey<string>("demo.visual_state");

        public static readonly SignalKey<PerceivedRecord<Vector3>> TargetSpotted = new SignalKey<PerceivedRecord<Vector3>>("demo.signal.target_spotted");
        public static readonly SignalKey<PerceivedRecord<Vector3>> TargetForgotten = new SignalKey<PerceivedRecord<Vector3>>("demo.signal.target_forgotten");
        public static readonly SignalKey<int> StunnedSignal = new SignalKey<int>("demo.signal.stunned");
    }

    /// <summary>
    /// Interactive 3D arena controller &amp; live telemetry HUD for all Phases 1-4:
    /// WASD movement, Grenade reflex/noise [G], Damage -> Retreat/MedStation/EQS [H],
    /// Stun ForceAbort [K], Jam GOAP Beacon [B], Heal All [R].
    /// </summary>
    public sealed class DemoArenaController : MonoBehaviour
    {
        [SerializeField] private float moveSpeed = 7.5f;
        [SerializeField] private float grenadeRadius = 6.5f;
        [SerializeField] private float grenadeDuration = 3.0f;
        [SerializeField] private AliveSchedulerBehaviour? schedulerBehaviour = null;
        [SerializeField] private DemoSquadDirector? squadDirector = null;
        [SerializeField] private DemoGoapEngineer? goapEngineer = null;

        private readonly List<DemoMultiParadigmHunter> _hunters = new List<DemoMultiParadigmHunter>();
        private GameObject? _activeGrenadeVisual;
        private Vector3 _activeGrenadePos;
        private double _grenadeExpiresAt;
        private bool _autoOrbit = true;
        private float _orbitAngle;

        public Vector3 PlayerPosition => transform.position;
        public bool HasActiveGrenade => _activeGrenadeVisual != null && Time.timeAsDouble < _grenadeExpiresAt;
        public Vector3 ActiveGrenadePosition => _activeGrenadePos;
        public float GrenadeDangerRadius => grenadeRadius;

        public void RegisterHunter(DemoMultiParadigmHunter hunter)
        {
            if (!_hunters.Contains(hunter)) _hunters.Add(hunter);
        }

        public void SetScheduler(AliveSchedulerBehaviour scheduler) => schedulerBehaviour = scheduler;
        public void SetSquadDirector(DemoSquadDirector director) => squadDirector = director;
        public void SetGoapEngineer(DemoGoapEngineer engineer) => goapEngineer = engineer;

        private void Start()
        {
            if (squadDirector == null) squadDirector = FindAnyObjectByType<DemoSquadDirector>();
            if (goapEngineer == null) goapEngineer = FindAnyObjectByType<DemoGoapEngineer>();
        }

        private void Update()
        {
            HandleMovement();
            HandleHotkeys();

            if (_activeGrenadeVisual != null && Time.timeAsDouble >= _grenadeExpiresAt)
            {
                Destroy(_activeGrenadeVisual);
                _activeGrenadeVisual = null;
            }
        }

        private void HandleMovement()
        {
            Vector2 move = Vector2.zero;
#if ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.wKey.isPressed || kb.upArrowKey.isPressed) move.y += 1f;
                if (kb.sKey.isPressed || kb.downArrowKey.isPressed) move.y -= 1f;
                if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) move.x += 1f;
                if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) move.x -= 1f;
            }
#else
            move.x = Input.GetAxisRaw("Horizontal");
            move.y = Input.GetAxisRaw("Vertical");
#endif

            if (move.sqrMagnitude > 0.01f)
            {
                _autoOrbit = false;
                Vector3 delta = new Vector3(move.x, 0f, move.y).normalized * (moveSpeed * Time.deltaTime);
                Vector3 next = transform.position + delta;
                next.x = Mathf.Clamp(next.x, -17f, 17f);
                next.z = Mathf.Clamp(next.z, -17f, 17f);
                transform.position = next;
            }
            else if (_autoOrbit)
            {
                _orbitAngle += 0.45f * Time.deltaTime;
                transform.position = new Vector3(Mathf.Cos(_orbitAngle) * 7f, 1f, Mathf.Sin(_orbitAngle) * 7f);
            }
        }

        private void HandleHotkeys()
        {
#if ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            if (kb == null) return;
            if (kb.gKey.wasPressedThisFrame) DropGrenadeNearNearestHunter();
            if (kb.hKey.wasPressedThisFrame) DamageNearestHunter();
            if (kb.kKey.wasPressedThisFrame) StunNearestHunter();
            if (kb.bKey.wasPressedThisFrame) JamGoapBeacon();
            if (kb.rKey.wasPressedThisFrame) HealAllHunters();
#endif
        }

        public void DropGrenadeNearNearestHunter()
        {
            var nearest = FindNearestHunter();
            Vector3 dropPos = nearest != null ? nearest.transform.position + Vector3.right * 0.5f : transform.position;
            dropPos.y = 0.35f;

            if (_activeGrenadeVisual != null) Destroy(_activeGrenadeVisual);
            _activeGrenadeVisual = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _activeGrenadeVisual.name = "DemoGrenade";
            _activeGrenadeVisual.layer = 2; // Ignore Raycast
            _activeGrenadeVisual.transform.position = dropPos;
            _activeGrenadeVisual.transform.localScale = Vector3.one * 0.7f;
            Destroy(_activeGrenadeVisual.GetComponent<Collider>());
            var rend = _activeGrenadeVisual.GetComponent<Renderer>();
            if (rend != null)
            {
                var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                rend.material = new Material(shader) { color = new Color(1f, 0.35f, 0.05f) };
            }

            _activeGrenadePos = dropPos;
            _grenadeExpiresAt = Time.timeAsDouble + grenadeDuration;

            // Emit hearing stimulus to nearby hunters via Alive.Perception!
            for (int i = 0; i < _hunters.Count; i++)
            {
                var h = _hunters[i];
                if (h != null && Vector3.Distance(h.transform.position, dropPos) <= 22f)
                {
                    h.ReportHearingStimulus(dropPos, strength: 0.75f);
                }
            }
        }

        public void DamageNearestHunter()
        {
            var nearest = FindNearestHunter();
            nearest?.SetHealthRatio(0.15f);
        }

        public void StunNearestHunter()
        {
            var nearest = FindNearestHunter();
            nearest?.TriggerStun();
        }

        public void JamGoapBeacon()
        {
            goapEngineer?.JamBeacon();
        }

        public void HealAllHunters()
        {
            for (int i = 0; i < _hunters.Count; i++)
            {
                if (_hunters[i] != null) _hunters[i].SetHealthRatio(1.0f);
            }
        }

        private DemoMultiParadigmHunter? FindNearestHunter()
        {
            DemoMultiParadigmHunter? best = null;
            float bestDist = float.MaxValue;
            for (int i = 0; i < _hunters.Count; i++)
            {
                var h = _hunters[i];
                if (h == null) continue;
                float d = (h.transform.position - transform.position).sqrMagnitude;
                if (d < bestDist)
                {
                    bestDist = d;
                    best = h;
                }
            }

            return best;
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(14f, 14f, 400f, 345f), "Alive 3D Sandbox Arena (Phases 1-4)", GUI.skin.window);
            GUILayout.Label("WASD: move player (hide behind blocks to break LOS!)");
            GUILayout.Label("Blue=Patrol | Cyan=Campfire | Yellow=Investigate | Red=Chase\nTeal=Flank(EQS) | Purple=Leap(Token+Commit) | Green=Heal/Cover");

            if (schedulerBehaviour != null)
            {
                var s = schedulerBehaviour.LastStats;
                GUILayout.Label($"Scheduler: {s.RegisteredCount} agents | Ticked: {s.TickedCount} | Sleeping: {s.SleepingCount}");
            }

            if (squadDirector != null)
            {
                double now = Time.timeAsDouble;
                int leapUsed = squadDirector.TokenPools.GetActiveCount(DemoPhase4Keys.LeapToken, now);
                int leapCap = squadDirector.TokenPools.GetCapacity(DemoPhase4Keys.LeapToken);
                int flankUsed = squadDirector.TokenPools.GetActiveCount(DemoPhase4Keys.FlankToken, now);
                int flankCap = squadDirector.TokenPools.GetCapacity(DemoPhase4Keys.FlankToken);
                squadDirector.GetSmartObjectCounts(out int totalSo, out int reservedSo);
                GUILayout.Label($"Squad Tokens: Leap {leapUsed}/{leapCap} | Flank {flankUsed}/{flankCap} | SmartObjects: {reservedSo}/{totalSo}");
            }

            if (goapEngineer != null)
            {
                GUILayout.Label($"GOAP Engineer: {goapEngineer.CurrentStatus}");
            }

            GUILayout.Space(5f);
            if (GUILayout.Button("[G] Drop Grenade (Hearing Stimulus + Reflex ForceAbort)")) DropGrenadeNearNearestHunter();
            if (GUILayout.Button("[H] Damage Nearest Hunter (Retreat -> MedStation / EQS Cover)")) DamageNearestHunter();
            if (GUILayout.Button("[K] Stun Nearest Hunter (ForceAbort -> Instant Lease Release)")) StunNearestHunter();
            if (GUILayout.Button("[B] Jam Energy Beacon (Trigger GOAP OutcomeTag Replan!)")) JamGoapBeacon();
            if (GUILayout.Button("[R] Heal All Hunters")) HealAllHunters();
            GUILayout.EndArea();
        }

        private void OnDrawGizmos()
        {
            if (HasActiveGrenade)
            {
                Gizmos.color = new Color(1f, 0.35f, 0f, 0.45f);
                Gizmos.DrawWireSphere(_activeGrenadePos, grenadeRadius);
            }
        }
    }

    /// <summary>
    /// Live 3D Scenario 1 ("walk in a circle and keep striking"):
    /// zero Knowledge Scope, zero Intents — pure Alive.Core + Alive.Composition.
    /// </summary>
    [RequireComponent(typeof(AliveAgentHost))]
    public sealed class DemoCircleDummyAgent : MonoBehaviour
    {
        [SerializeField] private float circleRadius = 2.5f;
        [SerializeField] private float angularSpeed = 1.6f;
        [SerializeField] private double strikeIntervalSeconds = 1.2;

        private Vector3 _center;
        private float _angle;
        private Renderer? _renderer;
        private float _flashTimer;
        private static IActivityDefinition? _sharedBlueprint;

        private interface IDummyMover { void StepCircle(float speed, float dt); }
        private interface IDummyStriker { void Strike(); }

        private void Start()
        {
            _center = transform.position;
            _renderer = GetComponentInChildren<Renderer>();

            _sharedBlueprint ??= AliveCompose.Parallel("dummy_root", ParallelCompletionPolicy.NeverComplete,
                new WalkCircleDef("walk_circle", angularSpeed),
                AliveCompose.RepeatForever("strike_loop",
                    AliveCompose.Sequence("strike_seq",
                        new StrikeDef("strike"),
                        AliveCompose.Delay("cooldown", strikeIntervalSeconds))));

            var host = GetComponent<AliveAgentHost>();
            var body = new BodyAdapter(this);
            host.Initialize(_sharedBlueprint, opts => opts
                .WithCapability<IDummyMover>(body)
                .WithCapability<IDummyStriker>(body));
        }

        private void Update()
        {
            if (_flashTimer > 0f)
            {
                _flashTimer -= Time.deltaTime;
                if (_renderer != null)
                {
                    _renderer.material.color = _flashTimer > 0f ? Color.white : new Color(0.25f, 0.8f, 0.9f);
                }
            }
        }

        private sealed class BodyAdapter : IDummyMover, IDummyStriker
        {
            private readonly DemoCircleDummyAgent _owner;
            public BodyAdapter(DemoCircleDummyAgent owner) => _owner = owner;

            public void StepCircle(float speed, float dt)
            {
                _owner._angle += speed * dt;
                Vector3 pos = _owner._center + new Vector3(
                    Mathf.Cos(_owner._angle) * _owner.circleRadius,
                    0f,
                    Mathf.Sin(_owner._angle) * _owner.circleRadius);
                _owner.transform.position = pos;
                _owner.transform.rotation = Quaternion.LookRotation(
                    new Vector3(-Mathf.Sin(_owner._angle), 0f, Mathf.Cos(_owner._angle)), Vector3.up);
            }

            public void Strike() => _owner._flashTimer = 0.22f;
        }

        private sealed class WalkCircleDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly float _speed;
            public WalkCircleDef(NodeId id, float speed) => (Id, _speed) = (id, speed);
            public IActivityInstance Bind(IBindContext ctx) => new Inst(ctx.CurrentPath, ctx.Capabilities.Require<IDummyMover>(), _speed);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IDummyMover _mover;
                private readonly float _speed;
                public Inst(NodePath p, IDummyMover m, float s) : base(p) => (_mover, _speed) = (m, s);
                protected override ActivityStatus OnEnter(in TickContext tick) { _mover.StepCircle(_speed, tick.Time.DeltaSeconds); return ActivityStatus.Running; }
                protected override ActivityStatus OnTick(in TickContext tick) { _mover.StepCircle(_speed, tick.Time.DeltaSeconds); return ActivityStatus.Running; }
            }
        }

        private sealed class StrikeDef : IActivityDefinition
        {
            public NodeId Id { get; }
            public StrikeDef(NodeId id) => Id = id;
            public IActivityInstance Bind(IBindContext ctx) => new Inst(ctx.CurrentPath, ctx.Capabilities.Require<IDummyStriker>());

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IDummyStriker _striker;
                public Inst(NodePath p, IDummyStriker s) : base(p) => _striker = s;
                protected override ActivityStatus OnEnter(in TickContext tick) { _striker.Strike(); return ActivityStatus.Succeeded(); }
                protected override ActivityStatus OnTick(in TickContext tick) => ActivityStatus.Succeeded();
            }
        }
    }

    /// <summary>
    /// Live 3D AAA Multi-Paradigm Hunter exercising Phases 1-4 simultaneously:
    /// - Alive.Perception (subjective memory + LOS vision behind Cover blocks + hearing + linear decay)
    /// - Alive.Coordination (child of Squad KnowledgeScope + tactical combat.leap &amp; combat.flank TokenLeases)
    /// - Alive.SmartObjects (Campfire rest with 1.2s Stopping stand-up + MedStation healing)
    /// - Alive.SpatialQuery (time-sliced NavMesh ring EQS for flanking &amp; blocked-LOS cover)
    /// - Utility -> HFSM -> BT -> LeapCommit + Grenade Reflex LayeredStack + Multi-channel Intents
    /// </summary>
    [RequireComponent(typeof(AliveAgentHost))]
    [RequireComponent(typeof(NavMeshAgent))]
    public sealed class DemoMultiParadigmHunter : MonoBehaviour, IAliveGizmoContributor
    {
        [SerializeField] private float detectionRadius = 15f;
        [SerializeField] private float patrolRadius = 6f;

        private DemoArenaController? _arena;
        private DemoSquadDirector? _squadDirector;
        private AliveAgentHost? _host;
        private Renderer? _renderer;
        private KnowledgeScope? _agentScope;
        private PerceptionMemory<Vector3>? _perceptionMemory;
        private Vector3 _homePos;
        private string _lastColorState = string.Empty;

        public void ConfigureArena(DemoArenaController arena, DemoSquadDirector? director = null)
        {
            _arena = arena;
            _squadDirector = director;
        }

        private void Start()
        {
            _homePos = transform.position;
            _renderer = GetComponentInChildren<Renderer>();
            _host = GetComponent<AliveAgentHost>();
            var nav = GetComponent<NavMeshAgent>();

            if (_arena == null) _arena = FindAnyObjectByType<DemoArenaController>();
            if (_squadDirector == null) _squadDirector = FindAnyObjectByType<DemoSquadDirector>();

            _arena?.RegisterHunter(this);

            _perceptionMemory = new PerceptionMemory<Vector3>(
                new LinearMemoryDecayPolicy(graceSeconds: 1.8, decayPerSecond: 0.30f, forgetThreshold: 0.05f));

            var arbitrator = new IntentArbitratorBuilder()
                .Channel(UnityNavigationChannels.Locomotion, new ExclusiveLeaseOrPriorityPolicy<UnityMoveIntent>(), new NavMeshChannelActuator(nav))
                .Channel(UnityNavigationChannels.Look, new WeightedBlendPolicy<UnityLookIntent>(new UnityLookIntentBlender()), new TransformLookActuator(transform))
                .Build();

            if (_squadDirector != null)
            {
                _squadDirector.EnsureInitialized();
                _squadDirector.RegisterSceneStations();
                _agentScope = (KnowledgeScope)_squadDirector.SquadScope.CreateChild(name);
            }
            else
            {
                _agentScope = new KnowledgeScope(name);
            }

            var rootBlueprint = BuildHunterBlueprint();

            var runtime = _host.Initialize(rootBlueprint, options =>
            {
                options.WithKnowledgeScope(_agentScope);
                options.WithCapability<IUnityTransformCapability>(new UnityTransformCapability(transform));
                options.WithCapability(new ArenaSenseCapability(this));
                options.WithCapability(_perceptionMemory);
                options.WithCapability<IStimulusReceiver<Vector3>>(_perceptionMemory);
                if (_squadDirector != null)
                {
                    options.WithCapability<ITokenPoolSet>(_squadDirector.TokenPools);
                    options.WithCapability<ISmartObjectRegistry>(_squadDirector.SmartObjects);
                }

                arbitrator.AttachTo(options);
            });

            _squadDirector?.RegisterMember(runtime);

            runtime.Knowledge.BindWrite(DemoArenaFacts.HealthRatio).Set(1.0f);
            runtime.Knowledge.BindWrite(DemoArenaFacts.ThreatLevel).Set(0.0f);
            runtime.Knowledge.BindWrite(DemoPhase4Keys.Fatigue).Set(UnityEngine.Random.Range(0.25f, 0.72f));
            runtime.Knowledge.BindWrite(DemoArenaFacts.VisualState).Set("Patrol");
        }

        private void OnDestroy()
        {
            _agentScope?.Dispose();
        }

        private void LateUpdate()
        {
            if (_host?.Runtime == null || _renderer == null) return;
            var state = _host.Runtime.Knowledge.BindRead(DemoArenaFacts.VisualState).GetOrDefault("Patrol");
            if (state == _lastColorState) return;
            _lastColorState = state;
            _renderer.material.color = state switch
            {
                "Patrol" => new Color(0.2f, 0.45f, 0.95f),
                "Resting" => new Color(0.25f, 0.85f, 0.95f),
                "StandingUp" => new Color(0.55f, 0.9f, 1.0f),
                "Investigate" => new Color(0.95f, 0.85f, 0.2f),
                "Combat" => new Color(0.9f, 0.2f, 0.2f),
                "FlankEqs" => new Color(0.1f, 0.78f, 0.72f),
                "LeapCommit" => new Color(0.75f, 0.25f, 0.95f),
                "Retreat" => new Color(0.2f, 0.85f, 0.35f),
                "Healing" => new Color(0.35f, 1.0f, 0.55f),
                "DiveGrenade" => new Color(1f, 0.5f, 0.05f),
                "Stunned" => new Color(0.45f, 0.45f, 0.45f),
                _ => Color.white
            };
        }

        public void SetHealthRatio(float hp)
        {
            _host?.Runtime?.Knowledge.BindWrite(DemoArenaFacts.HealthRatio).Set(Mathf.Clamp01(hp));
        }

        public void TriggerStun()
        {
            _host?.Runtime?.Signals.Publish(DemoArenaFacts.StunnedSignal, 1);
        }

        public void ReportHearingStimulus(Vector3 worldPos, float strength)
        {
            _perceptionMemory?.ReportStimulus(new StimulusRecord<Vector3>(
                "demo_player",
                "hearing",
                worldPos,
                strength,
                Time.timeAsDouble));
        }

        public void DrawAliveGizmos(AgentRuntime runtime, bool selected)
        {
            Gizmos.color = selected ? new Color(1f, 1f, 0f, 0.45f) : new Color(0.3f, 0.7f, 1f, 0.10f);
            Gizmos.DrawWireSphere(transform.position, detectionRadius);

            if (runtime.Knowledge.BindRead(DemoArenaFacts.HasTarget).GetOrDefault() &&
                runtime.Knowledge.BindRead(DemoArenaFacts.TargetPos).TryGet(out var targetPos))
            {
                float conf = runtime.Knowledge.BindRead(DemoPhase4Keys.Confidence).GetOrDefault(1f);
                Gizmos.color = Color.Lerp(Color.yellow, Color.red, conf);
                Gizmos.DrawLine(transform.position + Vector3.up, targetPos + Vector3.up);
            }

            if (runtime.Knowledge.BindRead(DemoPhase4Keys.EqsTacticalSpot).TryGet(out var eqsSpot))
            {
                Gizmos.color = new Color(0.1f, 0.95f, 0.85f, selected ? 0.95f : 0.45f);
                Gizmos.DrawLine(transform.position + Vector3.up * 0.4f, eqsSpot + Vector3.up * 0.4f);
                Gizmos.DrawWireSphere(eqsSpot + Vector3.up * 0.4f, 0.45f);
            }

            if (runtime.Knowledge.BindRead(DemoPhase4Keys.ReservedSmartSlot).TryGet(out var slot) &&
                slot != null &&
                slot.ExtraCapabilities != null &&
                slot.ExtraCapabilities.TryResolve<IDemoSmartStationCapability>(out var station))
            {
                Gizmos.color = new Color(1f, 0.8f, 0.15f, 0.9f);
                Gizmos.DrawLine(transform.position + Vector3.up * 0.8f, station.Position + Vector3.up * 0.8f);
            }
        }

        private IActivityDefinition BuildHunterBlueprint()
        {
            // Occlusion mask: Default layer (0) holds ArenaFloor & Cover blocks; Agents & Player are on layer 2 (Ignore Raycast)!
            LayerMask coverOcclusionMask = 1 << 0;

            // Level 4: LeapAttack with 0.75s non-interruptible mid-air commit window, gated by Squad TokenPool ("combat.leap")!
            var leapCommit = new AcquireTokenScopeDefinition("claim_leap_token", DemoPhase4Keys.LeapToken,
                AliveCompose.Cooldown("leap_cd", 4.0, new DemoLeapCommitDef("leap_attack_commit")));

            // Time-sliced EQS flank query (UnityNavMeshRingGenerator + Clear LOS + Ideal flank distance + Top-3 deterministic pick)
            var flankEqs = SpatialQueries.Query("eqs_flank_spot",
                    new UnityNavMeshRingGenerator(innerRadius: 4.5f, outerRadius: 7.5f, rings: 2, pointsPerRing: 10,
                        anchorFact: DemoArenaFacts.TargetPos),
                    DemoPhase4Keys.EqsTacticalSpot)
                .Filter(new UnityLineOfSightFilter(DemoArenaFacts.TargetPos, coverOcclusionMask, requireBlocked: false))
                .Scorer(new UnityDistanceToFactScorer(DemoArenaFacts.TargetPos, maxDistance: 12f, weight: 1.5f, preferCloser: false))
                .TimeSliced(maxEvaluationsPerTick: 8)
                .WinnerSelector(new TopKRandomWinnerSelector<Vector3>(3))
                .Build();

            var flankBranch = new AcquireTokenScopeDefinition("claim_flank_token", DemoPhase4Keys.FlankToken,
                Bt.Sequence("flank_sequence",
                    flankEqs,
                    new MoveToEqsSpotDef("move_to_flank", "FlankEqs", speed: 5.8f, holdSeconds: 2.2)));

            // Level 3: BehaviorTree inside FSM "combat" state
            var combatBt = Bt.Selector("combat_bt",
                Bt.Guard("leap_range_guard", DemoArenaFacts.DistanceToTarget, d => d >= 3.2f && d <= 7.2f, leapCommit),
                flankBranch,
                new DemoChaseDef("chase_target"));

            // Time-sliced EQS cover query for Retreat fallback (requireBlocked: true -> hides behind Cover blocks!)
            var coverEqs = SpatialQueries.Query("eqs_find_cover",
                    new UnityNavMeshRingGenerator(innerRadius: 4.0f, outerRadius: 10.0f, rings: 2, pointsPerRing: 12),
                    DemoPhase4Keys.EqsTacticalSpot)
                .Filter(new UnityLineOfSightFilter(DemoArenaFacts.TargetPos, coverOcclusionMask, requireBlocked: true))
                .Scorer(new UnityDistanceToFactScorer(DemoArenaFacts.TargetPos, maxDistance: 16f, weight: 2.0f, preferCloser: false))
                .TimeSliced(maxEvaluationsPerTick: 8)
                .WinnerSelector(new TopKRandomWinnerSelector<Vector3>(2))
                .Build();

            // Retreat: try MedStation SmartObject first; if all MedStations are busy, run EQS Cover Search; otherwise raw flee!
            var retreatBt = Bt.Selector("retreat_bt",
                new UseSmartObjectByTagDefinition("use_medstation", DemoPhase4Keys.MedStationTag,
                    approachActivity: new ApproachSmartSlotDef("approach_med", speed: 6.4f, visualState: "Retreat"),
                    reservedSlotFact: DemoPhase4Keys.ReservedSmartSlot),
                Bt.Sequence("retreat_to_eqs_cover",
                    coverEqs,
                    new MoveToEqsSpotDef("move_to_cover", "Retreat", speed: 6.2f, holdSeconds: 2.0)),
                new DemoRetreatDef("retreat_away"));

            // Level 2: HFSM inside Utility "hunt" option
            var huntFsm = Fsm.Machine("hunt_fsm", initialState: "investigate")
                .State("investigate", new DemoInvestigateDef("investigate_pos"))
                .State("combat", combatBt)
                .State("retreat", retreatBt)
                .State("stunned", AliveCompose.Sequence("stun_seq",
                    new SetVisualStateDef("set_stun", "Stunned"),
                    AliveCompose.Delay("stun_duration", 2.2)))
                .Transition("investigate", "combat", Fsm.WhenFact(DemoPhase4Keys.Confidence, c => c >= 0.45f))
                .Transition("combat", "retreat", Fsm.WhenFact(DemoArenaFacts.HealthRatio, hp => hp < 0.30f), FsmInterruptMode.SoftStop)
                .Transition("combat", "investigate", Fsm.WhenFact(DemoArenaFacts.HasTarget, has => !has))
                .Transition("retreat", "combat", Fsm.WhenFact(DemoArenaFacts.HealthRatio, hp => hp >= 0.70f))
                .Transition("stunned", "investigate", Fsm.OnCompleted(CompletionKind.Succeeded))
                .AnyStateTransition("stunned", Fsm.OnSignal(DemoArenaFacts.StunnedSignal), FsmInterruptMode.ForceAbort)
                .Build();

            // Campfire rest via Alive.SmartObjects (1.2s Stopping stand-up window!)
            var campfireRest = new UseSmartObjectByTagDefinition("use_campfire", DemoPhase4Keys.CampfireTag,
                approachActivity: new ApproachSmartSlotDef("approach_campfire", speed: 3.6f, visualState: "Patrol"),
                reservedSlotFact: DemoPhase4Keys.ReservedSmartSlot);

            // Level 1: Utility Selector choosing Patrol vs Rest(Campfire SmartObject) vs Hunt(HFSM)
            var mainUtility = UtilityAI.Selector("hunter_utility")
                .Option("patrol", new DemoPatrolDef("patrol_around_home", patrolRadius), UtilityAI.Constant(0.30f))
                .Option("rest_campfire", campfireRest, UtilityAI.FactFloat(DemoPhase4Keys.Fatigue, ResponseCurves.Polynomial(2f)),
                    inertiaBonus: 0.16f, cooldownSeconds: 6.0)
                .Option("hunt", huntFsm, UtilityAI.FactFloat(DemoArenaFacts.ThreatLevel, ResponseCurves.Linear()), inertiaBonus: 0.14f)
                .Build();

            // Perception layer: Stimulus emitter + Subjective Memory Projector (decay, Spotted/Forgotten Signals)
            var perceptionLayer = AliveCompose.Parallel("perception_layer", ParallelCompletionPolicy.NeverComplete,
                new DemoSenseStimuliDef("arena_stimuli", coverOcclusionMask),
                new PerceptionProjectorDefinition<Vector3>(
                    "perception_projector",
                    hasTargetFact: DemoArenaFacts.HasTarget,
                    primaryPayloadFact: DemoArenaFacts.TargetPos,
                    primaryConfidenceFact: DemoPhase4Keys.Confidence,
                    spottedSignal: DemoArenaFacts.TargetSpotted,
                    forgottenSignal: DemoArenaFacts.TargetForgotten));

            // Parallel Root: Perception + High-priority Reflex Layer + Main Utility Brain
            return AliveCompose.Parallel("hunter_root", ParallelCompletionPolicy.NeverComplete,
                perceptionLayer,
                AliveCompose.LayeredStack("reflex_stack",
                    AliveCompose.Layer(Conditions.FactTrue(DemoArenaFacts.IncomingGrenade),
                        new DemoDiveGrenadeDef("dive_grenade"),
                        LayerInterruptMode.ForceAbort)),
                mainUtility);
        }

        private sealed class ArenaSenseCapability
        {
            public readonly DemoMultiParadigmHunter Hunter;
            public Vector3 HomePosition => Hunter._homePos;
            public float DetectionRadius => Hunter.detectionRadius;
            public DemoArenaController? Arena => Hunter._arena;
            public ArenaSenseCapability(DemoMultiParadigmHunter hunter) => Hunter = hunter;
        }

        /// <summary>
        /// Feeds real LOS-checked vision stimuli (blocked by Cover blocks!) and close footstep hearing
        /// into Alive.Perception's IStimulusReceiver&lt;Vector3&gt;, plus tracks Distance, ThreatLevel, Fatigue, and Grenades.
        /// </summary>
        private sealed class DemoSenseStimuliDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly LayerMask _occlusionMask;
            public DemoSenseStimuliDef(NodeId id, LayerMask occlusionMask) => (Id, _occlusionMask) = (id, occlusionMask);

            public IActivityInstance Bind(IBindContext ctx) => new Inst(
                ctx.CurrentPath,
                ctx.Capabilities.Require<IUnityTransformCapability>(),
                ctx.Capabilities.Require<ArenaSenseCapability>(),
                ctx.Capabilities.Require<IStimulusReceiver<Vector3>>(),
                ctx.Knowledge.BindRead(DemoPhase4Keys.Confidence),
                ctx.Knowledge.BindRead(DemoPhase4Keys.SquadAlert),
                ctx.Knowledge.BindRead(DemoPhase4Keys.SquadLastKnownTarget),
                ctx.Knowledge.BindWrite(DemoArenaFacts.DistanceToTarget),
                ctx.Knowledge.BindWrite(DemoArenaFacts.ThreatLevel),
                ctx.Knowledge.BindWrite(DemoPhase4Keys.Fatigue),
                ctx.Knowledge.BindWrite(DemoArenaFacts.IncomingGrenade),
                ctx.Knowledge.BindWrite(DemoArenaFacts.GrenadePos),
                _occlusionMask);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IUnityTransformCapability _body;
                private readonly ArenaSenseCapability _sense;
                private readonly IStimulusReceiver<Vector3> _receiver;
                private readonly FactReader<float> _confidence;
                private readonly FactReader<bool> _squadAlert;
                private readonly FactReader<Vector3> _squadLastKnown;
                private readonly FactWriter<float> _distance;
                private readonly FactWriter<float> _threat;
                private readonly FactWriter<float> _fatigue;
                private readonly FactWriter<bool> _grenade;
                private readonly FactWriter<Vector3> _grenadePos;
                private readonly LayerMask _occlusionMask;
                private readonly RaycastHit[] _rayBuffer = new RaycastHit[2];

                public Inst(NodePath p, IUnityTransformCapability b, ArenaSenseCapability s,
                    IStimulusReceiver<Vector3> receiver, FactReader<float> confidence,
                    FactReader<bool> squadAlert, FactReader<Vector3> squadLastKnown,
                    FactWriter<float> d, FactWriter<float> th, FactWriter<float> fat,
                    FactWriter<bool> gr, FactWriter<Vector3> gp, LayerMask occlusionMask) : base(p)
                {
                    _body = b; _sense = s; _receiver = receiver; _confidence = confidence;
                    _squadAlert = squadAlert; _squadLastKnown = squadLastKnown;
                    _distance = d; _threat = th; _fatigue = fat; _grenade = gr; _grenadePos = gp;
                    _occlusionMask = occlusionMask;
                }

                protected override ActivityStatus OnEnter(in TickContext tick) => Sense(in tick);
                protected override ActivityStatus OnTick(in TickContext tick) => Sense(in tick);

                private ActivityStatus Sense(in TickContext tick)
                {
                    var arena = _sense.Arena;
                    if (arena == null) return ActivityStatus.Running;

                    Vector3 playerPos = arena.PlayerPosition;
                    Vector3 eye = _body.Position + Vector3.up * 0.9f;
                    Vector3 targetEye = playerPos + Vector3.up * 0.6f;
                    Vector3 toPlayer = targetEye - eye;
                    float dist = toPlayer.magnitude;
                    _distance.Set(dist);

                    // 1. Vision check with real Cover raycast occlusion!
                    if (dist <= _sense.DetectionRadius && dist > 0.05f)
                    {
                        Vector3 dir = toPlayer / dist;
                        bool inFov = dist <= 4.5f || Vector3.Dot(_body.Forward, new Vector3(dir.x, 0f, dir.z).normalized) >= -0.25f;
                        int blockers = Physics.RaycastNonAlloc(eye, dir, _rayBuffer, dist, _occlusionMask);
                        if (inFov && blockers == 0)
                        {
                            float strength = Mathf.Clamp01(0.45f + (1f - dist / _sense.DetectionRadius) * 0.55f);
                            _receiver.ReportStimulus(new StimulusRecord<Vector3>(
                                "demo_player", "vision", playerPos, strength, tick.Time.ElapsedSeconds));
                        }
                    }

                    // 2. Close-range footstep hearing even behind cover
                    if (dist <= 5.0f)
                    {
                        _receiver.ReportStimulus(new StimulusRecord<Vector3>(
                            "demo_player", "hearing", playerPos, 0.40f, tick.Time.ElapsedSeconds));
                    }

                    // 3. Squad radio alert propagates last-known target via inherited Squad KnowledgeScope!
                    if (_squadAlert.GetOrDefault() && _squadLastKnown.TryGet(out var squadPos))
                    {
                        float conf = _confidence.GetOrDefault(0f);
                        if (conf < 0.35f)
                        {
                            _receiver.ReportStimulus(new StimulusRecord<Vector3>(
                                "demo_player", "squad_radio", squadPos, 0.38f, tick.Time.ElapsedSeconds));
                        }
                    }

                    float currentConf = _confidence.GetOrDefault(0f);
                    _threat.Set(Mathf.Clamp01(currentConf * 1.15f));

                    // Accumulate mild fatigue when calm so hunters naturally take turns resting at campfires!
                    if (currentConf < 0.1f)
                    {
                        float f = _fatigue.TryGet(out var cur) ? cur : 0.3f;
                        _fatigue.Set(Mathf.Min(0.95f, f + tick.Time.DeltaSeconds * 0.035f));
                    }

                    bool danger = arena.HasActiveGrenade &&
                        Vector3.Distance(_body.Position, arena.ActiveGrenadePosition) <= arena.GrenadeDangerRadius;
                    _grenade.Set(danger);
                    if (danger) _grenadePos.Set(arena.ActiveGrenadePosition);

                    return ActivityStatus.Running;
                }
            }
        }

        private sealed class ApproachSmartSlotDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly float _speed;
            private readonly string _visualState;

            public ApproachSmartSlotDef(NodeId id, float speed, string visualState)
                => (Id, _speed, _visualState) = (id, speed, visualState);

            public IActivityInstance Bind(IBindContext ctx) => new Inst(
                ctx.CurrentPath,
                ctx.Capabilities.Require<IUnityTransformCapability>(),
                ctx.Capabilities.Require<IIntentSubmissionBus>().BindChannel(UnityNavigationChannels.Locomotion),
                ctx.Knowledge.BindRead(DemoPhase4Keys.ReservedSmartSlot),
                ctx.Knowledge.BindWrite(DemoArenaFacts.VisualState),
                _speed,
                _visualState);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IUnityTransformCapability _body;
                private readonly IntentChannelWriter<UnityMoveIntent> _move;
                private readonly FactReader<ISmartObjectSlot> _slotReader;
                private readonly FactWriter<string> _vis;
                private readonly float _speed;
                private readonly string _visualState;

                public Inst(NodePath p, IUnityTransformCapability body, IntentChannelWriter<UnityMoveIntent> move,
                    FactReader<ISmartObjectSlot> slotReader, FactWriter<string> vis, float speed, string visualState)
                    : base(p) => (_body, _move, _slotReader, _vis, _speed, _visualState) = (body, move, slotReader, vis, speed, visualState);

                protected override ActivityStatus OnEnter(in TickContext tick) => Step();
                protected override ActivityStatus OnTick(in TickContext tick) => Step();

                private ActivityStatus Step()
                {
                    if (!_slotReader.TryGet(out var slot) || slot == null ||
                        slot.ExtraCapabilities == null ||
                        !slot.ExtraCapabilities.TryResolve<IDemoSmartStationCapability>(out var station))
                    {
                        return ActivityStatus.Failed(new OutcomeTag("demo.smart_slot_missing"));
                    }

                    _vis.Set(_visualState);
                    Vector3 flat = station.Position - _body.Position;
                    flat.y = 0f;
                    if (flat.sqrMagnitude <= 2.4f)
                    {
                        _move.Submit(UnityMoveIntent.Halt, priority: 35f, Path);
                        return ActivityStatus.Succeeded();
                    }

                    _move.Submit(new UnityMoveIntent(station.Position, speed: _speed, stoppingDistance: 0.9f), priority: 35f, Path);
                    return ActivityStatus.Running;
                }
            }
        }

        private sealed class MoveToEqsSpotDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly string _visualState;
            private readonly float _speed;
            private readonly double _holdSeconds;

            public MoveToEqsSpotDef(NodeId id, string visualState, float speed, double holdSeconds)
                => (Id, _visualState, _speed, _holdSeconds) = (id, visualState, speed, holdSeconds);

            public IActivityInstance Bind(IBindContext ctx) => new Inst(
                ctx.CurrentPath,
                ctx.Capabilities.Require<IUnityTransformCapability>(),
                ctx.Capabilities.Require<IIntentSubmissionBus>().BindChannel(UnityNavigationChannels.Locomotion),
                ctx.Capabilities.Require<IIntentSubmissionBus>().BindChannel(UnityNavigationChannels.Look),
                ctx.Knowledge.BindRead(DemoPhase4Keys.EqsTacticalSpot),
                ctx.Knowledge.BindRead(DemoArenaFacts.TargetPos),
                ctx.Knowledge.BindWrite(DemoArenaFacts.VisualState),
                _visualState,
                _speed,
                _holdSeconds);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IUnityTransformCapability _body;
                private readonly IntentChannelWriter<UnityMoveIntent> _move;
                private readonly IntentChannelWriter<UnityLookIntent> _look;
                private readonly FactReader<Vector3> _spot;
                private readonly FactReader<Vector3> _target;
                private readonly FactWriter<string> _vis;
                private readonly string _visualState;
                private readonly float _speed;
                private readonly double _holdSeconds;
                private double _endsAt;

                public Inst(NodePath p, IUnityTransformCapability body, IntentChannelWriter<UnityMoveIntent> move,
                    IntentChannelWriter<UnityLookIntent> look, FactReader<Vector3> spot, FactReader<Vector3> target,
                    FactWriter<string> vis, string visualState, float speed, double holdSeconds) : base(p)
                {
                    _body = body; _move = move; _look = look; _spot = spot; _target = target;
                    _vis = vis; _visualState = visualState; _speed = speed; _holdSeconds = holdSeconds;
                }

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    _endsAt = tick.Time.ElapsedSeconds + _holdSeconds;
                    return Step(in tick);
                }

                protected override ActivityStatus OnTick(in TickContext tick) => Step(in tick);

                private ActivityStatus Step(in TickContext tick)
                {
                    if (!_spot.TryGet(out var dest))
                    {
                        return ActivityStatus.Failed(new OutcomeTag("demo.no_eqs_spot"));
                    }

                    _vis.Set(_visualState);
                    _move.Submit(new UnityMoveIntent(dest, speed: _speed, stoppingDistance: 0.7f), priority: 44f, Path);

                    if (_target.TryGet(out var enemy))
                    {
                        _look.Submit(new UnityLookIntent(enemy, 380f), priority: 35f, Path, weight: 2f);
                    }

                    Vector3 flat = dest - _body.Position;
                    flat.y = 0f;
                    if (flat.sqrMagnitude <= 1.5f || tick.Time.ElapsedSeconds >= _endsAt)
                    {
                        return ActivityStatus.Succeeded();
                    }

                    return ActivityStatus.Running;
                }
            }
        }

        private sealed class DemoPatrolDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly float _radius;
            public DemoPatrolDef(NodeId id, float radius) => (Id, _radius) = (id, radius);

            public IActivityInstance Bind(IBindContext ctx) => new Inst(
                ctx.CurrentPath,
                ctx.Capabilities.Require<IUnityTransformCapability>(),
                ctx.Capabilities.Require<ArenaSenseCapability>(),
                ctx.Capabilities.Require<IIntentSubmissionBus>().BindChannel(UnityNavigationChannels.Locomotion),
                ctx.Knowledge.BindWrite(DemoArenaFacts.VisualState),
                _radius);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IUnityTransformCapability _body;
                private readonly ArenaSenseCapability _sense;
                private readonly IntentChannelWriter<UnityMoveIntent> _move;
                private readonly FactWriter<string> _vis;
                private readonly float _radius;
                private Vector3 _waypoint;

                public Inst(NodePath p, IUnityTransformCapability b, ArenaSenseCapability s,
                    IntentChannelWriter<UnityMoveIntent> m, FactWriter<string> vis, float r) : base(p)
                    => (_body, _sense, _move, _vis, _radius) = (b, s, m, vis, r);

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    PickWaypoint(tick.Random);
                    _vis.Set("Patrol");
                    return Step();
                }

                protected override ActivityStatus OnTick(in TickContext tick)
                {
                    _vis.Set("Patrol");
                    if ((_body.Position - _waypoint).sqrMagnitude < 2.25f) PickWaypoint(tick.Random);
                    return Step();
                }

                private ActivityStatus Step()
                {
                    _move.Submit(new UnityMoveIntent(_waypoint, speed: 3.2f, stoppingDistance: 0.6f), priority: 10f, Path);
                    return ActivityStatus.Running;
                }

                private void PickWaypoint(IRandomSource rng)
                {
                    float angle = rng.NextFloat() * Mathf.PI * 2f;
                    float dist = 2f + rng.NextFloat() * _radius;
                    _waypoint = _sense.HomePosition + new Vector3(Mathf.Cos(angle) * dist, 0f, Mathf.Sin(angle) * dist);
                    _waypoint.x = Mathf.Clamp(_waypoint.x, -16f, 16f);
                    _waypoint.z = Mathf.Clamp(_waypoint.z, -16f, 16f);
                }
            }
        }

        private sealed class DemoInvestigateDef : IActivityDefinition
        {
            public NodeId Id { get; }
            public DemoInvestigateDef(NodeId id) => Id = id;

            public IActivityInstance Bind(IBindContext ctx) => new Inst(
                ctx.CurrentPath,
                ctx.Capabilities.Require<IIntentSubmissionBus>().BindChannel(UnityNavigationChannels.Locomotion),
                ctx.Capabilities.Require<IIntentSubmissionBus>().BindChannel(UnityNavigationChannels.Look),
                ctx.Knowledge.BindRead(DemoArenaFacts.TargetPos),
                ctx.Knowledge.BindWrite(DemoArenaFacts.VisualState));

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IntentChannelWriter<UnityMoveIntent> _move;
                private readonly IntentChannelWriter<UnityLookIntent> _look;
                private readonly FactReader<Vector3> _targetPos;
                private readonly FactWriter<string> _vis;

                public Inst(NodePath p, IntentChannelWriter<UnityMoveIntent> m, IntentChannelWriter<UnityLookIntent> l,
                    FactReader<Vector3> tp, FactWriter<string> vis) : base(p)
                    => (_move, _look, _targetPos, _vis) = (m, l, tp, vis);

                protected override ActivityStatus OnEnter(in TickContext tick) => Step();
                protected override ActivityStatus OnTick(in TickContext tick) => Step();

                private ActivityStatus Step()
                {
                    _vis.Set("Investigate");
                    if (_targetPos.TryGet(out var pos))
                    {
                        _move.Submit(new UnityMoveIntent(pos, speed: 4.0f, stoppingDistance: 1.0f), priority: 25f, Path);
                        _look.Submit(new UnityLookIntent(pos, 260f), priority: 20f, Path, weight: 1f);
                    }
                    return ActivityStatus.Running;
                }
            }
        }

        private sealed class DemoChaseDef : IActivityDefinition
        {
            public NodeId Id { get; }
            public DemoChaseDef(NodeId id) => Id = id;

            public IActivityInstance Bind(IBindContext ctx) => new Inst(
                ctx.CurrentPath,
                ctx.Capabilities.Require<IIntentSubmissionBus>().BindChannel(UnityNavigationChannels.Locomotion),
                ctx.Capabilities.Require<IIntentSubmissionBus>().BindChannel(UnityNavigationChannels.Look),
                ctx.Knowledge.BindRead(DemoArenaFacts.TargetPos),
                ctx.Knowledge.BindWrite(DemoArenaFacts.VisualState));

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IntentChannelWriter<UnityMoveIntent> _move;
                private readonly IntentChannelWriter<UnityLookIntent> _look;
                private readonly FactReader<Vector3> _targetPos;
                private readonly FactWriter<string> _vis;

                public Inst(NodePath p, IntentChannelWriter<UnityMoveIntent> m, IntentChannelWriter<UnityLookIntent> l,
                    FactReader<Vector3> tp, FactWriter<string> vis) : base(p)
                    => (_move, _look, _targetPos, _vis) = (m, l, tp, vis);

                protected override ActivityStatus OnEnter(in TickContext tick) => Step();
                protected override ActivityStatus OnTick(in TickContext tick) => Step();

                private ActivityStatus Step()
                {
                    _vis.Set("Combat");
                    if (_targetPos.TryGet(out var pos))
                    {
                        _move.Submit(new UnityMoveIntent(pos, speed: 5.5f, stoppingDistance: 2.0f), priority: 40f, Path);
                        _look.Submit(new UnityLookIntent(pos, 420f), priority: 40f, Path, weight: 2f);
                    }
                    return ActivityStatus.Running;
                }
            }
        }

        private sealed class DemoLeapCommitDef : IActivityDefinition
        {
            public NodeId Id { get; }
            public DemoLeapCommitDef(NodeId id) => Id = id;

            public IActivityInstance Bind(IBindContext ctx) => new Inst(
                ctx.CurrentPath,
                ctx.Capabilities.Require<IUnityTransformCapability>(),
                ctx.Capabilities.Require<IIntentSubmissionBus>().BindChannel(UnityNavigationChannels.Locomotion),
                ctx.Knowledge.BindRead(DemoArenaFacts.TargetPos),
                ctx.Knowledge.BindWrite(DemoArenaFacts.VisualState));

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IUnityTransformCapability _body;
                private readonly IntentChannelWriter<UnityMoveIntent> _move;
                private readonly FactReader<Vector3> _targetPos;
                private readonly FactWriter<string> _vis;
                private Vector3 _leapTarget;
                private double _endsAt;
                private OutcomeTag _stopReason;

                public Inst(NodePath p, IUnityTransformCapability b, IntentChannelWriter<UnityMoveIntent> m,
                    FactReader<Vector3> tp, FactWriter<string> vis) : base(p)
                    => (_body, _move, _targetPos, _vis) = (b, m, tp, vis);

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    _leapTarget = _targetPos.GetOrDefault(_body.Position + _body.Forward * 3f);
                    _endsAt = tick.Time.ElapsedSeconds + 0.75;
                    _stopReason = default;
                    _vis.Set("LeapCommit");
                    return Step(in tick);
                }

                protected override ActivityStatus OnTick(in TickContext tick) => Step(in tick);

                protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
                {
                    _stopReason = reason;
                    // Respect non-interruptible Leap commit window until landing!
                    return tick.Time.ElapsedSeconds < _endsAt ? ActivityStatus.Stopping : ActivityStatus.Stopped(reason);
                }

                private ActivityStatus Step(in TickContext tick)
                {
                    _vis.Set("LeapCommit");
                    _move.Submit(new UnityMoveIntent(_leapTarget, speed: 9.5f, stoppingDistance: 0.4f),
                        priority: 65f, Path, requestExclusiveLease: true);

                    if (tick.Time.ElapsedSeconds >= _endsAt)
                    {
                        return Phase == ActivityPhase.Stopping
                            ? ActivityStatus.Stopped(_stopReason)
                            : ActivityStatus.Succeeded();
                    }

                    return Phase == ActivityPhase.Stopping ? ActivityStatus.Stopping : ActivityStatus.Running;
                }
            }
        }

        private sealed class DemoRetreatDef : IActivityDefinition
        {
            public NodeId Id { get; }
            public DemoRetreatDef(NodeId id) => Id = id;

            public IActivityInstance Bind(IBindContext ctx) => new Inst(
                ctx.CurrentPath,
                ctx.Capabilities.Require<IUnityTransformCapability>(),
                ctx.Capabilities.Require<IIntentSubmissionBus>().BindChannel(UnityNavigationChannels.Locomotion),
                ctx.Knowledge.BindRead(DemoArenaFacts.TargetPos),
                ctx.Knowledge.BindWrite(DemoArenaFacts.VisualState));

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IUnityTransformCapability _body;
                private readonly IntentChannelWriter<UnityMoveIntent> _move;
                private readonly FactReader<Vector3> _targetPos;
                private readonly FactWriter<string> _vis;

                public Inst(NodePath p, IUnityTransformCapability b, IntentChannelWriter<UnityMoveIntent> m,
                    FactReader<Vector3> tp, FactWriter<string> vis) : base(p)
                    => (_body, _move, _targetPos, _vis) = (b, m, tp, vis);

                protected override ActivityStatus OnEnter(in TickContext tick) => Step();
                protected override ActivityStatus OnTick(in TickContext tick) => Step();

                private ActivityStatus Step()
                {
                    _vis.Set("Retreat");
                    Vector3 threatPos = _targetPos.GetOrDefault(Vector3.zero);
                    Vector3 away = (_body.Position - threatPos).normalized;
                    if (away.sqrMagnitude < 0.01f) away = Vector3.back;
                    Vector3 dest = _body.Position + away * 8f;
                    dest.x = Mathf.Clamp(dest.x, -16f, 16f);
                    dest.z = Mathf.Clamp(dest.z, -16f, 16f);
                    _move.Submit(new UnityMoveIntent(dest, speed: 6.2f, stoppingDistance: 0.5f), priority: 45f, Path);
                    return ActivityStatus.Running;
                }
            }
        }

        private sealed class DemoDiveGrenadeDef : IActivityDefinition
        {
            public NodeId Id { get; }
            public DemoDiveGrenadeDef(NodeId id) => Id = id;

            public IActivityInstance Bind(IBindContext ctx) => new Inst(
                ctx.CurrentPath,
                ctx.Capabilities.Require<IUnityTransformCapability>(),
                ctx.Capabilities.Require<IIntentSubmissionBus>().BindChannel(UnityNavigationChannels.Locomotion),
                ctx.Knowledge.BindRead(DemoArenaFacts.GrenadePos),
                ctx.Knowledge.BindWrite(DemoArenaFacts.VisualState));

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IUnityTransformCapability _body;
                private readonly IntentChannelWriter<UnityMoveIntent> _move;
                private readonly FactReader<Vector3> _grenadePos;
                private readonly FactWriter<string> _vis;

                public Inst(NodePath p, IUnityTransformCapability b, IntentChannelWriter<UnityMoveIntent> m,
                    FactReader<Vector3> gp, FactWriter<string> vis) : base(p)
                    => (_body, _move, _grenadePos, _vis) = (b, m, gp, vis);

                protected override ActivityStatus OnEnter(in TickContext tick) => Step();
                protected override ActivityStatus OnTick(in TickContext tick) => Step();

                private ActivityStatus Step()
                {
                    _vis.Set("DiveGrenade");
                    Vector3 gPos = _grenadePos.GetOrDefault(Vector3.zero);
                    Vector3 away = (_body.Position - gPos).normalized;
                    if (away.sqrMagnitude < 0.01f) away = Vector3.right;
                    Vector3 safePos = gPos + away * 9f;
                    safePos.x = Mathf.Clamp(safePos.x, -16f, 16f);
                    safePos.z = Mathf.Clamp(safePos.z, -16f, 16f);
                    _move.Submit(new UnityMoveIntent(safePos, speed: 9.0f, stoppingDistance: 0.4f),
                        priority: 100f, Path, requestExclusiveLease: true);
                    return ActivityStatus.Running;
                }
            }
        }

        private sealed class SetVisualStateDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly string _state;
            public SetVisualStateDef(NodeId id, string state) => (Id, _state) = (id, state);
            public IActivityInstance Bind(IBindContext ctx) => new Inst(ctx.CurrentPath, ctx.Knowledge.BindWrite(DemoArenaFacts.VisualState), _state);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly FactWriter<string> _writer;
                private readonly string _state;
                public Inst(NodePath p, FactWriter<string> w, string s) : base(p) => (_writer, _state) = (w, s);
                protected override ActivityStatus OnEnter(in TickContext tick) { _writer.Set(_state); return ActivityStatus.Succeeded(); }
                protected override ActivityStatus OnTick(in TickContext tick) => ActivityStatus.Succeeded();
            }
        }
    }
}
