#nullable enable
using System;
using System.Collections.Generic;
using Alive.Composition;
using Alive.Coordination;
using Alive.Core;
using Alive.GOAP;
using Alive.Intents;
using Alive.SmartObjects;
using Alive.Unity;
using Alive.Unity.Navigation;
using UnityEngine;
using UnityEngine.AI;

namespace Alive.Sandbox.DemoArena
{
    public static class DemoPhase4Keys
    {
        public static readonly TokenKey LeapToken = new TokenKey("combat.leap");
        public static readonly TokenKey FlankToken = new TokenKey("combat.flank");

        public static readonly RoleKey AssaultRole = new RoleKey("assault");
        public static readonly RoleKey FlankerRole = new RoleKey("flanker");

        public static readonly SmartTag CampfireTag = new SmartTag("rest.campfire");
        public static readonly SmartTag MedStationTag = new SmartTag("heal.medstation");

        public static readonly FactKey<bool> SquadAlert = new FactKey<bool>("squad.alert");
        public static readonly FactKey<Vector3> SquadLastKnownTarget = new FactKey<Vector3>("squad.last_known_target");
        public static readonly FactKey<float> Fatigue = new FactKey<float>("demo.fatigue");
        public static readonly FactKey<float> Confidence = new FactKey<float>("demo.perception_confidence");
        public static readonly FactKey<Vector3> EqsTacticalSpot = new FactKey<Vector3>("demo.eqs_tactical_spot");
        public static readonly FactKey<ISmartObjectSlot> ReservedSmartSlot = new FactKey<ISmartObjectSlot>("demo.reserved_smart_slot");

        // GOAP Engineer world facts
        public static readonly FactKey<bool> GoapHasBattery = new FactKey<bool>("goap.has_battery");
        public static readonly FactKey<bool> GoapHasToolkit = new FactKey<bool>("goap.has_toolkit");
        public static readonly FactKey<bool> GoapBeaconRepaired = new FactKey<bool>("goap.beacon_repaired");
        public static readonly FactKey<bool> GoapBeaconCharged = new FactKey<bool>("goap.beacon_charged");
    }

    /// <summary>
    /// Shared world SmartObject slot exposing its 3D anchor position and visual status ring.
    /// </summary>
    public interface IDemoSmartStationCapability
    {
        Vector3 Position { get; }
        string StationName { get; }
        void SetActiveVisual(bool active);
    }

    public sealed class DemoSmartStation : MonoBehaviour, IDemoSmartStationCapability
    {
        [SerializeField] private string stationTag = "rest.campfire";
        [SerializeField] private bool isMedStation = false;

        private SmartObjectSlot? _slot;
        private Renderer? _statusRingRenderer;
        private bool _lastReserved;
        private bool _interactionActive;

        public Vector3 Position => transform.position;
        public string StationName => name;
        public ISmartObjectSlot? Slot => _slot;
        public bool IsMedStation => isMedStation;

        public void Configure(string tagValue, bool medStation, Renderer? statusRing)
        {
            stationTag = tagValue;
            isMedStation = medStation;
            _statusRingRenderer = statusRing;
        }

        public SmartObjectSlot EnsureSlotRegistered(ISmartObjectRegistry registry)
        {
            if (_slot != null)
            {
                return _slot;
            }

            if (_statusRingRenderer == null)
            {
                var ring = transform.Find("StatusRing");
                if (ring != null) _statusRingRenderer = ring.GetComponent<Renderer>();
            }

            var extraCaps = new CapabilityMap().Add<IDemoSmartStationCapability>(this);
            IActivityDefinition interaction = isMedStation
                ? (IActivityDefinition)new MedStationHealActivityDef($"{name}_heal")
                : new CampfireRestWithStandUpDef($"{name}_rest", standUpSeconds: 1.2);

            _slot = new SmartObjectSlot(
                slotId: $"{name}_slot",
                objectId: name,
                interactionActivity: interaction,
                tag: new SmartTag(stationTag),
                extraCapabilities: extraCaps);

            registry.Register(_slot);
            UpdateRingColor(reserved: false, active: false);
            return _slot;
        }

        public void SetActiveVisual(bool active)
        {
            _interactionActive = active;
            UpdateRingColor(_slot != null && _slot.IsReserved, active);
        }

        private void LateUpdate()
        {
            if (_slot == null) return;
            bool reserved = _slot.IsReserved;
            if (reserved != _lastReserved)
            {
                _lastReserved = reserved;
                if (!reserved) _interactionActive = false;
                UpdateRingColor(reserved, _interactionActive);
            }
        }

        private void UpdateRingColor(bool reserved, bool active)
        {
            if (_statusRingRenderer == null) return;
            if (active)
            {
                _statusRingRenderer.material.color = isMedStation
                    ? new Color(0.2f, 1f, 0.55f)
                    : new Color(1f, 0.65f, 0.1f);
            }
            else if (reserved)
            {
                _statusRingRenderer.material.color = new Color(1f, 0.25f, 0.25f);
            }
            else
            {
                _statusRingRenderer.material.color = isMedStation
                    ? new Color(0.15f, 0.55f, 0.35f)
                    : new Color(0.25f, 0.55f, 0.85f);
            }
        }

        private void OnDrawGizmos()
        {
            if (_slot == null) return;
            Gizmos.color = _slot.IsReserved ? Color.red : Color.green;
            Gizmos.DrawWireCube(transform.position + Vector3.up * 0.6f, new Vector3(1.4f, 1.2f, 1.4f));
        }

        /// <summary>
        /// Campfire SmartObject interaction with a 1.2s non-interruptible "stand up" Stopping commit window.
        /// SoftStop keeps ReservationLease locked while standing up; ForceAbort releases it in the same frame!
        /// </summary>
        private sealed class CampfireRestWithStandUpDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly double _standUpSeconds;

            public CampfireRestWithStandUpDef(NodeId id, double standUpSeconds)
                => (Id, _standUpSeconds) = (id, standUpSeconds);

            public IActivityInstance Bind(IBindContext ctx) => new Inst(
                ctx.CurrentPath,
                ctx.Capabilities.Require<IDemoSmartStationCapability>(),
                ctx.Knowledge.BindWrite(DemoPhase4Keys.Fatigue),
                ctx.Knowledge.BindWrite(DemoArenaFacts.VisualState),
                _standUpSeconds);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IDemoSmartStationCapability _station;
                private readonly FactWriter<float> _fatigue;
                private readonly FactWriter<string> _vis;
                private readonly double _standUpSeconds;
                private double _standUpEndsAt;
                private OutcomeTag _stopReason;

                public Inst(NodePath p, IDemoSmartStationCapability station, FactWriter<float> fatigue,
                    FactWriter<string> vis, double standUpSeconds) : base(p)
                    => (_station, _fatigue, _vis, _standUpSeconds) = (station, fatigue, vis, standUpSeconds);

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    _station.SetActiveVisual(true);
                    _vis.Set("Resting");
                    return ActivityStatus.Running;
                }

                protected override ActivityStatus OnTick(in TickContext tick)
                {
                    if (Phase == ActivityPhase.Stopping)
                    {
                        _vis.Set("StandingUp");
                        if (tick.Time.ElapsedSeconds >= _standUpEndsAt)
                        {
                            return ActivityStatus.Stopped(_stopReason);
                        }

                        return ActivityStatus.Stopping;
                    }

                    _vis.Set("Resting");
                    float f = _fatigue.TryGet(out var cur) ? cur : 0.8f;
                    f = Mathf.Max(0f, f - tick.Time.DeltaSeconds * 0.28f);
                    _fatigue.Set(f);

                    return f <= 0.05f ? ActivityStatus.Succeeded() : ActivityStatus.Running;
                }

                protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
                {
                    _stopReason = reason;
                    _standUpEndsAt = tick.Time.ElapsedSeconds + _standUpSeconds;
                    _vis.Set("StandingUp");
                    return ActivityStatus.Stopping;
                }

                protected override void OnExit(in TickContext tick, ActivityOutcome outcome)
                    => _station.SetActiveVisual(false);

                protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
                    => _station.SetActiveVisual(false);
            }
        }

        /// <summary>
        /// MedStation SmartObject interaction that restores an injured agent's HealthRatio back to 1.0.
        /// </summary>
        private sealed class MedStationHealActivityDef : IActivityDefinition
        {
            public NodeId Id { get; }
            public MedStationHealActivityDef(NodeId id) => Id = id;

            public IActivityInstance Bind(IBindContext ctx) => new Inst(
                ctx.CurrentPath,
                ctx.Capabilities.Require<IDemoSmartStationCapability>(),
                ctx.Knowledge.BindWrite(DemoArenaFacts.HealthRatio),
                ctx.Knowledge.BindWrite(DemoArenaFacts.VisualState));

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IDemoSmartStationCapability _station;
                private readonly FactWriter<float> _hp;
                private readonly FactWriter<string> _vis;

                public Inst(NodePath p, IDemoSmartStationCapability station, FactWriter<float> hp, FactWriter<string> vis)
                    : base(p) => (_station, _hp, _vis) = (station, hp, vis);

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    _station.SetActiveVisual(true);
                    _vis.Set("Healing");
                    return ActivityStatus.Running;
                }

                protected override ActivityStatus OnTick(in TickContext tick)
                {
                    _vis.Set("Healing");
                    float cur = _hp.TryGet(out var val) ? val : 0.2f;
                    cur = Mathf.Min(1f, cur + tick.Time.DeltaSeconds * 0.42f);
                    _hp.Set(cur);
                    return cur >= 0.99f ? ActivityStatus.Succeeded() : ActivityStatus.Running;
                }

                protected override void OnExit(in TickContext tick, ActivityOutcome outcome)
                    => _station.SetActiveVisual(false);

                protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
                    => _station.SetActiveVisual(false);
            }
        }
    }

    /// <summary>
    /// Virtual Squad Director Agent (an AliveAgentHost with ZERO body/NavMeshAgent!).
    /// Owns the shared squad KnowledgeScope, TokenPoolSet (combat.leap &amp; combat.flank),
    /// SquadRoster role assignments, and SmartObjectRegistry for the arena.
    /// </summary>
    [RequireComponent(typeof(AliveAgentHost))]
    public sealed class DemoSquadDirector : MonoBehaviour
    {
        private KnowledgeScope? _squadScope;
        private TokenPoolSet? _tokenPools;
        private SquadRoster? _roster;
        private SmartObjectRegistry? _smartRegistry;
        private FactWriter<bool> _squadAlertWriter;
        private FactWriter<Vector3> _squadLastKnownWriter;
        private AliveAgentHost? _host;
        private DemoSmartStation[] _cachedStations = Array.Empty<DemoSmartStation>();
        private bool _initialized;

        public KnowledgeScope SquadScope { get { EnsureInitialized(); return _squadScope!; } }
        public ITokenPoolSet TokenPools { get { EnsureInitialized(); return _tokenPools!; } }
        public ISquadRoster Roster { get { EnsureInitialized(); return _roster!; } }
        public ISmartObjectRegistry SmartObjects { get { EnsureInitialized(); return _smartRegistry!; } }

        private void Awake()
        {
            EnsureInitialized();
        }

        private void Start()
        {
            EnsureInitialized();
            RegisterSceneStations();
            InitializeDirectorRuntime();
        }

        public void EnsureInitialized()
        {
            if (_initialized) return;
            _initialized = true;

            _squadScope = new KnowledgeScope("squad_alpha");
            _squadAlertWriter = _squadScope.BindWrite(DemoPhase4Keys.SquadAlert);
            _squadLastKnownWriter = _squadScope.BindWrite(DemoPhase4Keys.SquadLastKnownTarget);
            _squadAlertWriter.Set(false);

            _tokenPools = new TokenPoolSet()
                .Add(DemoPhase4Keys.LeapToken, capacity: 2, cooldownSeconds: 1.8)
                .Add(DemoPhase4Keys.FlankToken, capacity: 2, cooldownSeconds: 1.0);

            _roster = new SquadRoster("squad_alpha");
            _smartRegistry = new SmartObjectRegistry();
        }

        public void RegisterSceneStations()
        {
            EnsureInitialized();
            _cachedStations = FindObjectsByType<DemoSmartStation>();
            for (int i = 0; i < _cachedStations.Length; i++)
            {
                _cachedStations[i].EnsureSlotRegistered(_smartRegistry!);
            }
        }

        public void RegisterMember(AgentRuntime runtime)
        {
            EnsureInitialized();
            _roster!.AddMember(runtime);
        }

        public void ReportEnemySighting(Vector3 position)
        {
            EnsureInitialized();
            _squadAlertWriter.Set(true);
            _squadLastKnownWriter.Set(position);
        }

        public void GetSmartObjectCounts(out int total, out int reserved)
        {
            EnsureInitialized();
            total = _cachedStations.Length;
            reserved = 0;
            for (int i = 0; i < _cachedStations.Length; i++)
            {
                if (_cachedStations[i] != null && _cachedStations[i].Slot != null && _cachedStations[i].Slot!.IsReserved)
                {
                    reserved++;
                }
            }
        }

        private void InitializeDirectorRuntime()
        {
            _host = GetComponent<AliveAgentHost>();
            if (_host.IsInitialized) return;

            var directorLogic = AliveCompose.Action("squad_director_tick",
                _ => StepDirector(),
                _ => StepDirector());

            _host.Initialize(directorLogic, opts => opts
                .WithKnowledgeScope(_squadScope!)
                .WithCapability<ISquadRoster>(_roster!)
                .WithCapability<ITokenPoolSet>(_tokenPools!));
        }

        private ActivityStatus StepDirector()
        {
            if (_roster == null) return ActivityStatus.Running;

            bool anyTargetSeen = false;
            var members = _roster.Members;
            for (int i = 0; i < members.Count; i++)
            {
                var m = members[i];
                if (!m.CurrentRole.IsValid)
                {
                    var role = (i % 2 == 0) ? DemoPhase4Keys.AssaultRole : DemoPhase4Keys.FlankerRole;
                    _roster.AssignRole(m.AgentId, role);
                }

                if (m.AgentKnowledge.BindRead(DemoArenaFacts.HasTarget, ScopeLookup.LocalOnly).GetOrDefault())
                {
                    anyTargetSeen = true;
                    if (m.AgentKnowledge.BindRead(DemoArenaFacts.TargetPos, ScopeLookup.LocalOnly).TryGet(out var pos))
                    {
                        _squadLastKnownWriter.Set(pos);
                    }
                }
            }

            _squadAlertWriter.Set(anyTargetSeen);
            return ActivityStatus.Running;
        }

        private void OnDestroy()
        {
            _squadScope?.Dispose();
        }
    }

    /// <summary>
    /// Live 3D GOAP Engineer (Alive.GOAP TimeSliced 64-bit A* planner) demonstrating dynamic planning
    /// and runtime OutcomeTag replanning:
    /// Default shortest plan: PickupBattery -> ChargeBeacon.
    /// When the user presses [B] to jam the Energy Beacon, ChargeBeacon returns Failed("beacon.jammed")
    /// and GOAP dynamically replans: PickupToolkit -> RepairBeacon -> ChargeBeacon!
    /// </summary>
    [RequireComponent(typeof(AliveAgentHost))]
    [RequireComponent(typeof(NavMeshAgent))]
    public sealed class DemoGoapEngineer : MonoBehaviour
    {
        [SerializeField] private Transform? batteryRack;
        [SerializeField] private Transform? toolBench;
        [SerializeField] private Transform? energyBeacon;

        private AliveAgentHost? _host;
        private Renderer? _beaconRenderer;
        private bool _beaconJammed;
        private string _currentPlanAction = "Idle";

        public static readonly OutcomeTag BeaconJammedTag = new OutcomeTag("beacon.jammed");
        public string CurrentStatus => _beaconJammed ? $"{_currentPlanAction} (BEACON JAMMED!)" : _currentPlanAction;
        public bool IsBeaconJammed => _beaconJammed;

        public void ConfigureStations(Transform battery, Transform tools, Transform beacon)
        {
            batteryRack = battery;
            toolBench = tools;
            energyBeacon = beacon;
        }

        public void JamBeacon()
        {
            _beaconJammed = true;
            if (_host?.Runtime != null)
            {
                _host.Runtime.Knowledge.BindWrite(DemoPhase4Keys.GoapBeaconRepaired).Set(false);
                _host.Runtime.Knowledge.BindWrite(DemoPhase4Keys.GoapBeaconCharged).Set(false);
            }

            UpdateBeaconColor();
        }

        private void Start()
        {
            _host = GetComponent<AliveAgentHost>();
            var nav = GetComponent<NavMeshAgent>();
            if (energyBeacon != null) _beaconRenderer = energyBeacon.GetComponent<Renderer>();

            var arbitrator = new IntentArbitratorBuilder()
                .Channel(UnityNavigationChannels.Locomotion, new HighestPriorityPolicy<UnityMoveIntent>(), new NavMeshChannelActuator(nav))
                .Build();

            var goapDef = BuildEngineerGoap();
            var root = AliveCompose.RepeatForever("engineer_loop",
                AliveCompose.Sequence("engineer_cycle",
                    goapDef,
                    AliveCompose.Delay("beacon_hold", 3.5),
                    AliveCompose.Action("reset_cycle", _ =>
                    {
                        var rt = _host.Runtime;
                        if (rt != null)
                        {
                            rt.Knowledge.BindWrite(DemoPhase4Keys.GoapHasBattery).Set(false);
                            rt.Knowledge.BindWrite(DemoPhase4Keys.GoapHasToolkit).Set(false);
                            rt.Knowledge.BindWrite(DemoPhase4Keys.GoapBeaconCharged).Set(false);
                        }

                        UpdateBeaconColor();
                        return ActivityStatus.Succeeded();
                    })));

            var runtime = _host.Initialize(root, opts =>
            {
                opts.WithCapability<IUnityTransformCapability>(new UnityTransformCapability(transform));
                opts.WithCapability(new EngineerWorldCapability(this));
                arbitrator.AttachTo(opts);
            });

            runtime.Knowledge.BindWrite(DemoPhase4Keys.GoapHasBattery).Set(false);
            runtime.Knowledge.BindWrite(DemoPhase4Keys.GoapHasToolkit).Set(false);
            runtime.Knowledge.BindWrite(DemoPhase4Keys.GoapBeaconRepaired).Set(true);
            runtime.Knowledge.BindWrite(DemoPhase4Keys.GoapBeaconCharged).Set(false);
            UpdateBeaconColor();
        }

        private void UpdateBeaconColor()
        {
            if (_beaconRenderer == null) return;
            bool charged = _host?.Runtime != null &&
                _host.Runtime.Knowledge.BindRead(DemoPhase4Keys.GoapBeaconCharged).GetOrDefault();
            if (_beaconJammed)
            {
                _beaconRenderer.material.color = new Color(1f, 0.2f, 0.1f);
            }
            else if (charged)
            {
                _beaconRenderer.material.color = new Color(0.25f, 1f, 0.9f);
            }
            else
            {
                _beaconRenderer.material.color = new Color(0.4f, 0.45f, 0.55f);
            }
        }

        private IActivityDefinition BuildEngineerGoap()
        {
            return GoapPlanner.Create("engineer_goap")
                .SenseBool("has_battery", DemoPhase4Keys.GoapHasBattery)
                .SenseBool("has_toolkit", DemoPhase4Keys.GoapHasToolkit)
                .SenseBool("beacon_repaired", DemoPhase4Keys.GoapBeaconRepaired)
                .SenseBool("beacon_charged", DemoPhase4Keys.GoapBeaconCharged)
                .Action("pickup_battery",
                    new WalkAndCompleteDef("walk_battery", EngineerTarget.BatteryRack, "Picking up Battery",
                        (eng, kb) => kb.BindWrite(DemoPhase4Keys.GoapHasBattery).Set(true)),
                    a => a.Effect("has_battery").Cost(1.0f))
                .Action("pickup_toolkit",
                    new WalkAndCompleteDef("walk_tools", EngineerTarget.ToolBench, "Fetching Repair Toolkit",
                        (eng, kb) => kb.BindWrite(DemoPhase4Keys.GoapHasToolkit).Set(true)),
                    a => a.Effect("has_toolkit").Cost(1.5f))
                .Action("repair_beacon",
                    new WalkAndCompleteDef("walk_repair", EngineerTarget.EnergyBeacon, "Repairing Beacon",
                        (eng, kb) =>
                        {
                            eng._beaconJammed = false;
                            kb.BindWrite(DemoPhase4Keys.GoapBeaconRepaired).Set(true);
                            eng.UpdateBeaconColor();
                        }),
                    a => a.Require("has_toolkit").Effect("beacon_repaired").Cost(1.5f))
                // Fast direct charge (cost 1) — fails with BeaconJammedTag if jammed, forcing GOAP replan!
                .Action("quick_charge_beacon",
                    new WalkAndCompleteDef("walk_quick_charge", EngineerTarget.EnergyBeacon, "Quick-Charging Beacon",
                        (eng, kb) =>
                        {
                            kb.BindWrite(DemoPhase4Keys.GoapBeaconCharged).Set(true);
                            eng.UpdateBeaconColor();
                        },
                        failIfJammed: true),
                    a => a.Require("has_battery").Effect("beacon_charged").Cost(1.0f))
                // Full safe charge requiring repaired beacon
                .Action("safe_charge_beacon",
                    new WalkAndCompleteDef("walk_safe_charge", EngineerTarget.EnergyBeacon, "Charging Repaired Beacon",
                        (eng, kb) =>
                        {
                            kb.BindWrite(DemoPhase4Keys.GoapBeaconCharged).Set(true);
                            eng.UpdateBeaconColor();
                        }),
                    a => a.Require("has_battery").Require("beacon_repaired").Effect("beacon_charged").Cost(2.5f))
                .Goal("power_beacon", g => g.Desire("beacon_charged").Priority(10f))
                .Mode(GoapPlanningMode.TimeSliced, maxNodesPerTick: 8)
                .WithFailurePolicy(new DefaultGoapFailurePolicy(defaultBackoffSeconds: 4.0))
                .Build();
        }

        private enum EngineerTarget : byte { BatteryRack, ToolBench, EnergyBeacon }

        private sealed class EngineerWorldCapability
        {
            public readonly DemoGoapEngineer Engineer;
            public EngineerWorldCapability(DemoGoapEngineer engineer) => Engineer = engineer;

            public Vector3 GetTargetPos(EngineerTarget t) => t switch
            {
                EngineerTarget.BatteryRack => Engineer.batteryRack != null ? Engineer.batteryRack.position : new Vector3(-14f, 0f, 0f),
                EngineerTarget.ToolBench => Engineer.toolBench != null ? Engineer.toolBench.position : new Vector3(14f, 0f, 0f),
                _ => Engineer.energyBeacon != null ? Engineer.energyBeacon.position : new Vector3(0f, 0f, 14f)
            };
        }

        private sealed class WalkAndCompleteDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly EngineerTarget _target;
            private readonly string _label;
            private readonly Action<DemoGoapEngineer, IKnowledgeScope> _onArrived;
            private readonly bool _failIfJammed;

            public WalkAndCompleteDef(
                NodeId id,
                EngineerTarget target,
                string label,
                Action<DemoGoapEngineer, IKnowledgeScope> onArrived,
                bool failIfJammed = false)
            {
                Id = id;
                _target = target;
                _label = label;
                _onArrived = onArrived;
                _failIfJammed = failIfJammed;
            }

            public IActivityInstance Bind(IBindContext ctx) => new Inst(
                ctx.CurrentPath,
                ctx.Capabilities.Require<IUnityTransformCapability>(),
                ctx.Capabilities.Require<EngineerWorldCapability>(),
                ctx.Capabilities.Require<IIntentSubmissionBus>().BindChannel(UnityNavigationChannels.Locomotion),
                ctx.Knowledge,
                _target,
                _label,
                _onArrived,
                _failIfJammed);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IUnityTransformCapability _body;
                private readonly EngineerWorldCapability _world;
                private readonly IntentChannelWriter<UnityMoveIntent> _move;
                private readonly IKnowledgeScope _knowledge;
                private readonly EngineerTarget _target;
                private readonly string _label;
                private readonly Action<DemoGoapEngineer, IKnowledgeScope> _onArrived;
                private readonly bool _failIfJammed;
                private double _workEndsAt;
                private bool _working;

                public Inst(NodePath p, IUnityTransformCapability body, EngineerWorldCapability world,
                    IntentChannelWriter<UnityMoveIntent> move, IKnowledgeScope knowledge,
                    EngineerTarget target, string label, Action<DemoGoapEngineer, IKnowledgeScope> onArrived, bool failIfJammed)
                    : base(p)
                {
                    _body = body; _world = world; _move = move; _knowledge = knowledge;
                    _target = target; _label = label; _onArrived = onArrived; _failIfJammed = failIfJammed;
                }

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    _working = false;
                    _world.Engineer._currentPlanAction = _label;
                    return Step(in tick);
                }

                protected override ActivityStatus OnTick(in TickContext tick) => Step(in tick);

                private ActivityStatus Step(in TickContext tick)
                {
                    _world.Engineer._currentPlanAction = _label;
                    Vector3 dest = _world.GetTargetPos(_target);
                    Vector3 flat = dest - _body.Position;
                    flat.y = 0f;

                    if (flat.sqrMagnitude > 2.25f)
                    {
                        _working = false;
                        _move.Submit(new UnityMoveIntent(dest, speed: 5.0f, stoppingDistance: 1.0f), priority: 30f, Path);
                        return ActivityStatus.Running;
                    }

                    if (!_working)
                    {
                        if (_failIfJammed && _world.Engineer._beaconJammed)
                        {
                            _world.Engineer._currentPlanAction = "QuickCharge FAILED (Jammed -> Replan!)";
                            return ActivityStatus.Failed(BeaconJammedTag);
                        }

                        _working = true;
                        _workEndsAt = tick.Time.ElapsedSeconds + 0.85;
                    }

                    _move.Submit(UnityMoveIntent.Halt, priority: 30f, Path);
                    if (tick.Time.ElapsedSeconds >= _workEndsAt)
                    {
                        _onArrived(_world.Engineer, _knowledge);
                        return ActivityStatus.Succeeded();
                    }

                    return ActivityStatus.Running;
                }
            }
        }
    }
}
