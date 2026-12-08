#nullable enable
using System;
using System.Collections.Generic;
using Alive.Composition;
using Alive.Core;
using Alive.GOAP;
using Alive.Intents;
using Alive.Perception;
using Alive.SpatialQuery;
using Alive.Unity.Navigation;
using R3;
using UnityEngine;
using UnityEngine.AI;

namespace Alive.Unity.Authoring
{
    // ==================== PERCEPTION & SPATIAL QUERY (EQS) ====================

    [Serializable]
    [AliveNode("Perception/Vision Sensor (2D & 3D)", Badge = "VISION", AccentHex = "#F2D95C", Tooltip = "Detects targets in 2D or 3D field of view and line of sight, with configurable memory decay.")]
    public sealed class VisionSensorNodeModel : ActivityNodeModel
    {
        public float viewRadius = 14f;
        public float fovDegrees = 140f;
        public LayerMask targetMask = 1 << 2;
        public LayerMask occlusionMask = 1 << 0;
        [SerializeReference] public AliveSpatialPhysicsProvider? physicsProvider = new Physics3DSpatialProvider();
        public float memoryRetentionSeconds = 0f;
        public BoolFactRef hasTargetFact = new BoolFactRef();
        public Vector3FactRef targetPositionFact = new Vector3FactRef();
        public FloatFactRef targetDistanceFact = new FloatFactRef();
        public FloatFactRef optionalThreatFact = new FloatFactRef();

        public override IActivityDefinition Compile()
        {
            var physics = (physicsProvider ?? new Physics3DSpatialProvider()).CreateBackend();
            var sensor = new OpenVisionSensorDef(
                NodeId,
                physics,
                viewRadius,
                fovDegrees,
                targetMask,
                occlusionMask,
                memoryRetentionSeconds,
                hasTargetFact.ToFactKey(),
                targetPositionFact.ToFactKey(),
                targetDistanceFact.ToFactKey());

            if (!optionalThreatFact.IsAssigned)
            {
                return sensor;
            }

            return AliveCompose.Parallel(NodeId, ParallelCompletionPolicy.NeverComplete,
                sensor,
                new ThreatMirrorDef($"{NodeId}_threat", hasTargetFact.ToFactKey(), targetDistanceFact.ToFactKey(), optionalThreatFact.ToFactKey(), viewRadius));
        }

        private sealed class OpenVisionSensorDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly IAliveSpatialPhysics _physics;
            private readonly float _radius;
            private readonly float _fovDeg;
            private readonly float _halfFovCos;
            private readonly LayerMask _targetMask;
            private readonly LayerMask _occlusionMask;
            private readonly float _memorySeconds;
            private readonly FactKey<bool> _hasKey;
            private readonly FactKey<Vector3> _posKey;
            private readonly FactKey<float> _distKey;

            public OpenVisionSensorDef(NodeId id, IAliveSpatialPhysics physics, float radius, float fovDeg,
                LayerMask targetMask, LayerMask occlusionMask, float memorySeconds,
                FactKey<bool> hasKey, FactKey<Vector3> posKey, FactKey<float> distKey)
            {
                Id = id;
                _physics = physics;
                _radius = Mathf.Max(0.5f, radius);
                _fovDeg = fovDeg;
                _halfFovCos = Mathf.Cos(fovDeg * 0.5f * Mathf.Deg2Rad);
                _targetMask = targetMask;
                _occlusionMask = occlusionMask;
                _memorySeconds = Mathf.Max(0f, memorySeconds);
                _hasKey = hasKey;
                _posKey = posKey;
                _distKey = distKey;
            }

            public IActivityInstance Bind(IBindContext ctx)
            {
                ctx.Capabilities.TryResolve<PerceptionMemory<Vector3>>(out var sharedMem);
                return new Inst(
                    ctx.CurrentPath,
                    ctx.Capabilities.Require<IUnityTransformCapability>(),
                    _physics,
                    sharedMem,
                    ctx.Knowledge.BindWrite(_hasKey),
                    ctx.Knowledge.BindWrite(_posKey),
                    ctx.Knowledge.BindWrite(_distKey),
                    _radius, _fovDeg, _halfFovCos, _targetMask, _occlusionMask, _memorySeconds);
            }

            private sealed class Inst : ActivityInstanceBase, IAliveVisionDebugView
            {
                private static readonly StimulusKind VisionKind = new StimulusKind("vision");

                private readonly IUnityTransformCapability _body;
                private readonly IAliveSpatialPhysics _physics;
                private readonly PerceptionMemory<Vector3>? _memory;
                private readonly FactWriter<bool> _hasTarget;
                private readonly FactWriter<Vector3> _targetPos;
                private readonly FactWriter<float> _targetDist;
                private readonly float _radius;
                private readonly float _fovDeg;
                private readonly float _halfFovCos;
                private readonly LayerMask _targetMask;
                private readonly LayerMask _occlusionMask;
                private readonly AliveSpatialContact[] _contacts = new AliveSpatialContact[24];
                private bool _spotted;
                private Vector3 _lastSeenPos;

                public Vector3 EyePosition => _physics.ApplyEyeHeight(_body.Position, 0.9f);
                public Vector3 Forward => _physics.GetForwardDirection(_body.Transform);
                public float ViewRadius => _radius;
                public float FovDegrees => _fovDeg;
                public bool HasSpottedTarget => _spotted;
                public Vector3 LastSeenPosition => _lastSeenPos;

                public Inst(
                    NodePath path,
                    IUnityTransformCapability body,
                    IAliveSpatialPhysics physics,
                    PerceptionMemory<Vector3>? sharedMemory,
                    FactWriter<bool> hasTarget,
                    FactWriter<Vector3> targetPos,
                    FactWriter<float> targetDist,
                    float radius,
                    float fovDeg,
                    float halfFovCos,
                    LayerMask targetMask,
                    LayerMask occlusionMask,
                    float memorySeconds) : base(path)
                {
                    _body = body;
                    _physics = physics;
                    _memory = sharedMemory ?? (memorySeconds > 0.01f
                        ? new PerceptionMemory<Vector3>(new LinearMemoryDecayPolicy(1f / memorySeconds, 0.05f, memorySeconds))
                        : null);
                    _hasTarget = hasTarget;
                    _targetPos = targetPos;
                    _targetDist = targetDist;
                    _radius = radius;
                    _fovDeg = fovDeg;
                    _halfFovCos = halfFovCos;
                    _targetMask = targetMask;
                    _occlusionMask = occlusionMask;
                }

                protected override ActivityStatus OnEnter(in TickContext tick) => Scan(in tick);
                protected override ActivityStatus OnTick(in TickContext tick) => Scan(in tick);

                private ActivityStatus Scan(in TickContext tick)
                {
                    if (_body.Transform == null)
                    {
                        return ActivityStatus.Running;
                    }

                    Vector3 eye = EyePosition;
                    Vector3 fwd = Forward;
                    int count = _physics.OverlapRadius(eye, _radius, _targetMask, _body.Transform, _contacts);

                    bool found = false;
                    float bestDistSqr = float.MaxValue;
                    Vector3 bestPos = Vector3.zero;
                    string bestId = "target";

                    for (int i = 0; i < count; i++)
                    {
                        var c = _contacts[i];
                        Vector3 toTarget = c.Position - eye;
                        float distSqr = toTarget.sqrMagnitude;
                        if (distSqr >= bestDistSqr || distSqr < 0.0001f) continue;

                        float dist = Mathf.Sqrt(distSqr);
                        Vector3 dir = toTarget / dist;
                        if (Vector3.Dot(fwd, dir) < _halfFovCos) continue;
                        if (_physics.IsLineBlocked(eye, c.Position, _occlusionMask)) continue;

                        found = true;
                        bestDistSqr = distSqr;
                        bestPos = c.Position;
                        bestId = c.EntityId;
                    }

                    if (found && _memory != null)
                    {
                        _memory.ReportStimulus(new StimulusRecord<Vector3>(
                            new PerceivedEntityId(bestId),
                            VisionKind,
                            bestPos,
                            1f,
                            tick.Time.ElapsedSeconds));
                    }

                    if (_memory != null)
                    {
                        var remembered = _memory.AdvanceAndSnapshot(tick.Time);
                        if (!found && remembered.Length > 0)
                        {
                            // Keep strongest remembered stimulus position (no instant LOS amnesia!)
                            int bestIdx = 0;
                            for (int i = 1; i < remembered.Length; i++)
                            {
                                if (remembered[i].Confidence > remembered[bestIdx].Confidence) bestIdx = i;
                            }

                            found = true;
                            bestPos = remembered[bestIdx].LastPayload;
                            bestDistSqr = (bestPos - eye).sqrMagnitude;
                        }
                    }

                    _spotted = found;
                    _hasTarget.Set(found);
                    if (found)
                    {
                        _lastSeenPos = bestPos;
                        _targetPos.Set(bestPos);
                        _targetDist.Set(Mathf.Sqrt(bestDistSqr));
                    }

                    return ActivityStatus.Running;
                }
            }
        }

        private sealed class ThreatMirrorDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly FactKey<bool> _hasKey;
            private readonly FactKey<float> _distKey;
            private readonly FactKey<float> _threatKey;
            private readonly float _radius;

            public ThreatMirrorDef(NodeId id, FactKey<bool> hasKey, FactKey<float> distKey, FactKey<float> threatKey, float radius)
                => (Id, _hasKey, _distKey, _threatKey, _radius) = (id, hasKey, distKey, threatKey, Mathf.Max(1f, radius));

            public IActivityInstance Bind(IBindContext ctx)
            {
                ctx.Capabilities.TryResolve<IUnityTransformCapability>(out var body);
                return new Inst(
                    ctx.CurrentPath,
                    body,
                    ctx.Knowledge.BindRead(_hasKey),
                    ctx.Knowledge.BindRead(_distKey),
                    ctx.Knowledge.BindWrite(_threatKey),
                    _radius);
            }

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IUnityTransformCapability? _body;
                private readonly FactReader<bool> _has;
                private readonly FactReader<float> _dist;
                private readonly FactWriter<float> _threat;
                private readonly float _radius;

                public Inst(NodePath p, IUnityTransformCapability? body, FactReader<bool> h, FactReader<float> d, FactWriter<float> t, float r) : base(p)
                    => (_body, _has, _dist, _threat, _radius) = (body, h, d, t, r);

                protected override ActivityStatus OnEnter(in TickContext tick) => Step(tick.Time.DeltaSeconds);
                protected override ActivityStatus OnTick(in TickContext tick) => Step(tick.Time.DeltaSeconds);

                private ActivityStatus Step(float dt)
                {
                    if (_body != null && _body.Transform == null)
                    {
                        return ActivityStatus.Running;
                    }

                    if (_has.GetOrDefault())
                    {
                        float d = _dist.GetOrDefault(_radius);
                        _threat.Set(Mathf.Clamp01(1.1f - d / (_radius * 1.15f)));
                    }
                    else
                    {
                        float cur = _threat.TryGet(out var prev) ? prev : 0f;
                        _threat.Set(Mathf.Max(0f, cur - dt * 0.25f));
                    }

                    return ActivityStatus.Running;
                }
            }
        }
    }

    [Serializable]
    [AliveNode("Spatial Query/EQS Composable Query", Badge = "EQS", AccentHex = "#2BD9C8", Tooltip = "Runs a time-sliced spatial query (generator, filters, and scorers) to pick a tactical position.")]
    public sealed class SpatialQueryNodeModel : ActivityNodeModel
    {
        public Vector3FactRef outputSpotFact = new Vector3FactRef();
        [SerializeReference] public SpatialGeneratorModel? generator = new NavMeshRingGeneratorModel();
        [SerializeReference] public List<SpatialFilterModel> filters = new List<SpatialFilterModel>();
        [SerializeReference] public List<SpatialScorerModel> scorers = new List<SpatialScorerModel>();
        public int maxEvaluationsPerTick = 8;
        public int topKRandomPool = 3;
        [Tooltip("When enabled, filters out points claimed by other squadmates in ISpatialClaimRegistry<Vector3> and claims the chosen winner.")]
        public bool claimWinnerInSquadRegistry = false;
        public double claimHoldSeconds = 4.0;

        public override string GetEditorSummary()
        {
            string genName = generator != null ? generator.GetSummary() : "<Generator>";
            return $"⌖ {genName} ({filters.Count}F/{scorers.Count}S) → {outputSpotFact.ShortLabel}";
        }

        public override IActivityDefinition Compile()
        {
            var gen = (generator ?? new NavMeshRingGeneratorModel()).Compile();
            var builder = SpatialQueries.Query(NodeId, gen, outputSpotFact.ToFactKey());

            if (claimWinnerInSquadRegistry)
            {
                builder.Filter(new UnclaimedSpatialFilter<Vector3>());
                builder.ClaimWinner(claimHoldSeconds);
            }

            for (int i = 0; i < filters.Count; i++)
            {
                var compiledFilter = filters[i]?.Compile();
                if (compiledFilter != null) builder.Filter(compiledFilter);
            }

            for (int i = 0; i < scorers.Count; i++)
            {
                var compiledScorer = scorers[i]?.Compile();
                if (compiledScorer != null) builder.Scorer(compiledScorer);
            }

            if (maxEvaluationsPerTick > 0) builder.TimeSliced(maxEvaluationsPerTick);
            if (topKRandomPool > 1) builder.WinnerSelector(new TopKRandomWinnerSelector<Vector3>(topKRandomPool));

            return builder.Build();
        }
    }


    // ==================== GOAP AUTHORING MODEL ====================

    [Serializable]
    public sealed class GoapAtomValueEntryModel
    {
        public WorldAtomRef atom = new WorldAtomRef();
        public bool value = true;
    }

    [Serializable]
    public sealed class GoapSensorEntryModel
    {
        public WorldAtomRef atom = new WorldAtomRef();
        [SerializeReference] public ConditionNodeModel? condition = new BoolFactConditionModel();
    }

    [Serializable]
    public sealed class GoapGoalEntryModel
    {
        public string goalName = "Goal";
        public float priority = 10f;
        public List<GoapAtomValueEntryModel> desiredAtoms = new List<GoapAtomValueEntryModel>();
    }

    [Serializable]
    public sealed class GoapActionEntryModel
    {
        public string actionName = "Action";
        public float cost = 1f;
        public List<GoapAtomValueEntryModel> preconditions = new List<GoapAtomValueEntryModel>();
        [Tooltip("Optional live procedural precondition (e.g. numeric resource check or world availability). When false, A* excludes this action.")]
        [SerializeReference] public ConditionNodeModel? proceduralPrecondition = null;
        public List<GoapAtomValueEntryModel> effects = new List<GoapAtomValueEntryModel>();
        [SerializeReference] public ActivityNodeModel? activity = null;
    }

    [Serializable]
    [AliveNode("Paradigms/GOAP Planner", Badge = "GOAP", AccentHex = "#FF9E42", Tooltip = "Plans a sequence of actions toward a goal state using A* search, running each step as a nested activity.")]
    public sealed class GoapNodeModel : ActivityNodeModel
    {
        public GoapPlanningMode planningMode = GoapPlanningMode.TimeSliced;
        public int maxNodesPerTick = 16;
        public bool continuousExecution = true;
        public List<GoapSensorEntryModel> sensors = new List<GoapSensorEntryModel>();
        public List<GoapGoalEntryModel> goals = new List<GoapGoalEntryModel>();
        public List<GoapActionEntryModel> actions = new List<GoapActionEntryModel>();

        public override IActivityDefinition Compile()
        {
            var builder = GoapPlanner.Create(NodeId)
                .Mode(planningMode, maxNodesPerTick)
                .Continuous(continuousExecution);

            for (int i = 0; i < sensors.Count; i++)
            {
                var s = sensors[i];
                if (s.atom.IsAssigned && s.condition != null)
                {
                    builder.Sensor(new ConditionWorldAtomSensorDefinition(s.atom.ToWorldAtomKey(), s.condition.Compile()));
                }
            }

            for (int i = 0; i < goals.Count; i++)
            {
                var g = goals[i];
                if (string.IsNullOrWhiteSpace(g.goalName) || g.desiredAtoms.Count == 0) continue;
                var captured = g;
                builder.Goal(captured.goalName, gb =>
                {
                    gb.Priority(captured.priority);
                    for (int a = 0; a < captured.desiredAtoms.Count; a++)
                    {
                        if (captured.desiredAtoms[a].atom.IsAssigned)
                        {
                            gb.Desire(captured.desiredAtoms[a].atom.ToWorldAtomKey(), captured.desiredAtoms[a].value);
                        }
                    }
                });
            }

            for (int i = 0; i < actions.Count; i++)
            {
                var act = actions[i];
                if (string.IsNullOrWhiteSpace(act.actionName)) continue;
                var captured = act;
                var actDef = captured.activity != null
                    ? captured.activity.Compile()
                    : AliveCompose.Action($"{captured.actionName}_noop", () => { });

                builder.Action(captured.actionName, actDef, ab =>
                {
                    ab.Cost(captured.cost);
                    if (captured.proceduralPrecondition != null)
                    {
                        ab.When(new ConditionGoapActionCondition(captured.proceduralPrecondition.Compile()));
                    }

                    for (int p = 0; p < captured.preconditions.Count; p++)
                    {
                        if (captured.preconditions[p].atom.IsAssigned)
                        {
                            ab.Require(captured.preconditions[p].atom.ToWorldAtomKey(), captured.preconditions[p].value);
                        }
                    }

                    for (int e = 0; e < captured.effects.Count; e++)
                    {
                        if (captured.effects[e].atom.IsAssigned)
                        {
                            ab.Effect(captured.effects[e].atom.ToWorldAtomKey(), captured.effects[e].value);
                        }
                    }
                });
            }

            return builder.Build();
        }

        private sealed class ConditionWorldAtomSensorDefinition : IWorldAtomSensorDefinition
        {
            public WorldAtomKey Atom { get; }
            private readonly IConditionDefinition _condition;

            public ConditionWorldAtomSensorDefinition(WorldAtomKey atom, IConditionDefinition condition)
                => (Atom, _condition) = (atom, condition);

            public IWorldAtomSensorInstance Bind(IBindContext context) => new Inst(_condition.Bind(context));

            private sealed class Inst : IWorldAtomSensorInstance
            {
                private readonly IConditionInstance _inst;
                public Inst(IConditionInstance inst) => _inst = inst;
                public bool ReadValue(in TickContext tick) => _inst.Evaluate(in tick);
                public void Dispose() => _inst.Dispose();
            }
        }

        private sealed class ConditionGoapActionCondition : IGoapActionConditionDefinition
        {
            private readonly IConditionDefinition _condition;
            public ConditionGoapActionCondition(IConditionDefinition condition) => _condition = condition;
            public IGoapActionConditionInstance Bind(IBindContext context) => new Inst(_condition.Bind(context));

            private sealed class Inst : IGoapActionConditionInstance
            {
                private readonly IConditionInstance _inst;
                public Inst(IConditionInstance inst) => _inst = inst;
                public bool CanExecute(in TickContext tick) => _inst.Evaluate(in tick);
                public void Dispose() => _inst.Dispose();
            }
        }
    }
}
