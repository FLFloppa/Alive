#nullable enable
using System;
using System.Collections.Generic;
using Alive.Composition;
using Alive.Core;
using Alive.Perception;
using UnityEngine;

namespace Alive.Unity.Authoring
{
    /// <summary>
    /// Scene-scoped epistemic propagation hub connecting nearby or same-faction agents
    /// so subjective beliefs and on-site refutations spread naturally instead of via hive-mind telepathy.
    /// Draws live 3D gossip and refutation arcs in the Scene View.
    /// </summary>
    public sealed class AliveBeliefHubComponent : MonoBehaviour, IAliveCapabilityContributor
    {
        [SerializeField] private bool drawGossipArcs = true;
        [SerializeField] private float arcLifetimeSeconds = 2.8f;

        private struct VisualArc
        {
            public Vector3 From;
            public Vector3 To;
            public float Confidence;
            public bool IsRefutation;
            public double ExpiresAt;
        }

        private readonly BeliefPropagationHub _hub = new BeliefPropagationHub();
        private readonly List<VisualArc> _recentArcs = new List<VisualArc>(32);

        public BeliefPropagationHub Hub => _hub;

        private void OnEnable()
        {
            _hub.BeliefPropagated += OnBeliefPropagated;
        }

        private void OnDisable()
        {
            _hub.BeliefPropagated -= OnBeliefPropagated;
        }

        private void OnBeliefPropagated(BeliefPropagationEvent evt)
        {
            if (!drawGossipArcs) return;
            if (!_hub.TryGetPosition(evt.SenderId, out var pA) || !_hub.TryGetPosition(evt.RecipientId, out var pB))
            {
                return;
            }

            if (_recentArcs.Count >= 64) _recentArcs.RemoveAt(0);
            _recentArcs.Add(new VisualArc
            {
                From = new Vector3(pA.X, pA.Y + 1.45f, pA.Z),
                To = new Vector3(pB.X, pB.Y + 1.45f, pB.Z),
                Confidence = evt.TransferredConfidence,
                IsRefutation = evt.IsRefutation,
                ExpiresAt = Time.timeAsDouble + Mathf.Max(0.4f, arcLifetimeSeconds)
            });
        }

        public void ContributeCapabilities(AgentBuildOptions options)
        {
            options.WithCapability<BeliefPropagationHub>(_hub);
        }

        private void OnDrawGizmos()
        {
            if (!drawGossipArcs || _recentArcs.Count == 0) return;

            double now = Application.isPlaying ? Time.timeAsDouble : 0.0;
            for (int i = _recentArcs.Count - 1; i >= 0; i--)
            {
                var arc = _recentArcs[i];
                if (Application.isPlaying && now > arc.ExpiresAt)
                {
                    _recentArcs.RemoveAt(i);
                    continue;
                }

                float alpha = Application.isPlaying
                    ? Mathf.Clamp01((float)((arc.ExpiresAt - now) / Mathf.Max(0.2f, arcLifetimeSeconds)))
                    : 0.9f;

                Gizmos.color = arc.IsRefutation
                    ? new Color(1.0f, 0.24f, 0.36f, alpha)
                    : new Color(0.28f, 0.88f, 0.96f, alpha);

                Vector3 mid = (arc.From + arc.To) * 0.5f + Vector3.up * Mathf.Clamp(Vector3.Distance(arc.From, arc.To) * 0.18f, 0.6f, 2.8f);
                const int steps = 12;
                Vector3 prev = arc.From;
                for (int s = 1; s <= steps; s++)
                {
                    float t = s / (float)steps;
                    float omt = 1f - t;
                    Vector3 pt = omt * omt * arc.From + 2f * omt * t * mid + t * t * arc.To;
                    Gizmos.DrawLine(prev, pt);
                    prev = pt;
                }

                Gizmos.DrawSphere(arc.To, 0.14f);
            }
        }
    }

    /// <summary>
    /// Per-agent subjective belief store component. Registers with the scene's <see cref="AliveBeliefHubComponent"/>,
    /// decays confidence over time, and contributes <see cref="BeliefStore"/> and <see cref="BeliefPropagationHub"/>.
    /// </summary>
    public sealed class AliveBeliefAgentComponent : MonoBehaviour, IAliveCapabilityContributor
    {
        public AliveBeliefHubComponent? beliefHub = null;
        public string faction = "guards";
        [Min(0f)] public float decayPerSecond = 0.035f;
        [Min(1f)] public float maxBeliefAgeSeconds = 25f;
        [Range(0f, 1f)] public float hopDecayPenalty = 0.25f;

        private BeliefStore? _store;
        private AliveBeliefHubComponent? _registeredHub;
        private AgentId _registeredAgentId;

        public BeliefStore Store => _store ??= CreateStore();

        private BeliefStore CreateStore()
        {
            var host = GetComponent<AliveAgentHost>();
            var id = host != null ? host.DisplayAgentId : new AgentId(name);
            return new BeliefStore(
                id,
                new LinearBeliefDecayPolicy(decayPerSecond, 0.05f, maxBeliefAgeSeconds, hopDecayPenalty));
        }

        private void OnEnable() => EnsureRegistered();

        private void OnDisable()
        {
            if (_registeredHub != null && _registeredAgentId.IsValid)
            {
                _registeredHub.Hub.Unregister(_registeredAgentId);
                _registeredHub = null;
            }
        }

        private void Update()
        {
            if (_store != null)
            {
                _store.AdvanceDecay(Time.timeAsDouble);
            }
        }

        public void EnsureRegistered()
        {
            var hubComp = beliefHub != null ? beliefHub : FindAnyObjectByType<AliveBeliefHubComponent>();
            if (hubComp == null) return;

            var store = Store;
            _registeredAgentId = store.OwnerId;
            _registeredHub = hubComp;
            hubComp.Hub.Register(
                store.OwnerId,
                store,
                () =>
                {
                    var p = transform.position;
                    return (p.x, p.y, p.z);
                },
                faction);
        }

        public void ContributeCapabilities(AgentBuildOptions options)
        {
            EnsureRegistered();
            options.WithCapability<BeliefStore>(Store);
            var hubComp = beliefHub != null ? beliefHub : FindAnyObjectByType<AliveBeliefHubComponent>();
            if (hubComp != null)
            {
                options.WithCapability<BeliefPropagationHub>(hubComp.Hub);
            }
        }
    }

    // ==================== BELIEF AUTHORING NODES & CONDITIONS ====================

    [Serializable]
    [AliveNode("Perception/Observe Position Belief", Badge = "BELIEF", AccentHex = "#3BC9DB", Tooltip = "Records a first-hand position observation into the agent's BeliefStore with confidence and timestamp.")]
    public sealed class ObserveVector3BeliefNodeModel : AliveActionNodeModel<ObserveVector3BeliefNodeModel.State>
    {
        public Vector3FactRef positionFact = new Vector3FactRef();
        public BoolFactRef optionalGateFact = new BoolFactRef();
        public FloatFactRef optionalConfidenceOutputFact = new FloatFactRef();
        [Range(0.05f, 1f)] public float confidence = 1.0f;
        public string sourceKind = "direct";
        public bool continuous = false;

        public override string GetEditorSummary()
            => $"👁 {positionFact.ShortLabel} ({confidence:0.##})";

        public struct State
        {
            public BeliefStore? Store;
            public FactKey<Vector3> Key;
            public FactReader<Vector3> PosReader;
            public bool HasGate;
            public FactReader<bool> GateReader;
            public bool HasConfOut;
            public FactWriter<float> ConfWriter;
            public BeliefSource Source;
        }

        protected override State OnBind(IBindContext context)
        {
            var key = positionFact.ToFactKey();
            var st = new State
            {
                Key = key,
                PosReader = context.Knowledge.BindRead(key),
                Source = string.IsNullOrWhiteSpace(sourceKind) ? BeliefSource.DirectObservation : new BeliefSource(sourceKind)
            };

            if (context.Capabilities.TryResolve<BeliefStore>(out var store)) st.Store = store;
            if (optionalGateFact.IsAssigned)
            {
                st.HasGate = true;
                st.GateReader = context.Knowledge.BindRead(optionalGateFact.ToFactKey());
            }

            if (optionalConfidenceOutputFact.IsAssigned)
            {
                st.HasConfOut = true;
                st.ConfWriter = context.Knowledge.BindWrite(optionalConfidenceOutputFact.ToFactKey());
            }

            return st;
        }

        protected override ActivityStatus OnTick(ref State state, NodePath path, in TickContext tick)
        {
            if (state.Store != null && (!state.HasGate || state.GateReader.GetOrDefault()))
            {
                if (state.PosReader.TryGet(out var pos))
                {
                    bool updated = state.Store.Observe(state.Key, pos, confidence, tick.Time.ElapsedSeconds, state.Source);
                    if (state.HasConfOut) state.ConfWriter.Set(confidence);
                    if (updated && tick.Trace != null && tick.Trace.IsEnabled)
                    {
                        tick.Trace.Record(new TraceRecord(
                            tick.AgentId,
                            tick.Time.TickIndex,
                            tick.Time.ElapsedSeconds,
                            path,
                            new BeliefTracePayload("belief.observed", state.Key.Id, confidence, state.Source.Value, 0, false, $"Observed {positionFact.ShortLabel} @ ({pos.x:0.0},{pos.z:0.0})")));
                    }
                }
            }

            return continuous ? ActivityStatus.Running : ActivityStatus.Succeeded();
        }
    }

    [Serializable]
    [AliveNode("Perception/Sync Position Belief", Badge = "B:SYNC", AccentHex = "#4DABF7", Tooltip = "Projects an agent's subjective Belief<Vector3> (value, confidence, active flag) into regular facts for navigation and Utility scoring.")]
    public sealed class SyncVector3BeliefNodeModel : AliveActionNodeModel<SyncVector3BeliefNodeModel.State>
    {
        public Vector3FactRef beliefKey = new Vector3FactRef();
        public Vector3FactRef outputPositionFact = new Vector3FactRef();
        public FloatFactRef outputConfidenceFact = new FloatFactRef();
        public BoolFactRef outputHasActiveBeliefFact = new BoolFactRef();
        [Range(0.01f, 1f)] public float minActiveConfidence = 0.1f;
        public bool continuous = true;

        public override string GetEditorSummary()
            => $"⇄ {beliefKey.ShortLabel} → {outputConfidenceFact.ShortLabel}";

        public struct State
        {
            public BeliefStore? Store;
            public FactKey<Vector3> Key;
            public bool HasPosOut;
            public FactWriter<Vector3> PosOut;
            public bool HasConfOut;
            public FactWriter<float> ConfOut;
            public bool HasActiveOut;
            public FactWriter<bool> ActiveOut;
        }

        protected override State OnBind(IBindContext context)
        {
            var st = new State { Key = beliefKey.ToFactKey() };
            if (context.Capabilities.TryResolve<BeliefStore>(out var store)) st.Store = store;

            if (outputPositionFact.IsAssigned)
            {
                st.HasPosOut = true;
                st.PosOut = context.Knowledge.BindWrite(outputPositionFact.ToFactKey());
            }

            if (outputConfidenceFact.IsAssigned)
            {
                st.HasConfOut = true;
                st.ConfOut = context.Knowledge.BindWrite(outputConfidenceFact.ToFactKey());
            }

            if (outputHasActiveBeliefFact.IsAssigned)
            {
                st.HasActiveOut = true;
                st.ActiveOut = context.Knowledge.BindWrite(outputHasActiveBeliefFact.ToFactKey());
            }

            return st;
        }

        protected override ActivityStatus OnTick(ref State state, NodePath path, in TickContext tick)
        {
            bool active = false;
            float conf = 0f;
            if (state.Store != null && state.Store.TryGet(state.Key, out var belief) && !belief.IsRefuted && belief.Confidence >= minActiveConfidence)
            {
                active = true;
                conf = belief.Confidence;
                if (state.HasPosOut) state.PosOut.Set(belief.Value);
            }

            if (state.HasConfOut) state.ConfOut.Set(conf);
            if (state.HasActiveOut) state.ActiveOut.Set(active);

            return continuous ? ActivityStatus.Running : ActivityStatus.Succeeded();
        }
    }

    [Serializable]
    [AliveNode("Perception/Share Beliefs (Gossip)", Badge = "GOSSIP", AccentHex = "#63E6BE", Tooltip = "Shares active beliefs and recent refutations with nearby or same-faction allies.")]
    public sealed class ShareBeliefsNodeModel : AliveActionNodeModel<ShareBeliefsNodeModel.State>
    {
        public float shareRadius = 14f;
        public bool useRadioUnlimitedRange = false;
        public bool sameFactionOnly = true;
        [Range(0.1f, 1f)] public float confidenceRetention = 0.78f;
        [Range(1, 6)] public int maxHops = 3;
        [Range(0.05f, 1f)] public float minConfidenceToShare = 0.15f;
        public float repeatIntervalSeconds = 1.0f;
        public bool continuous = false;

        public override string GetEditorSummary()
            => useRadioUnlimitedRange ? $"📻 Radio ({confidenceRetention:0.##}×)" : $"💬 {shareRadius:0.#}m ({confidenceRetention:0.##}×)";

        public struct State
        {
            public BeliefPropagationHub? Hub;
            public BeliefStore? Store;
            public double NextShareTime;
        }

        protected override State OnBind(IBindContext context)
        {
            var st = new State();
            if (context.Capabilities.TryResolve<BeliefPropagationHub>(out var hub)) st.Hub = hub;
            if (context.Capabilities.TryResolve<BeliefStore>(out var store)) st.Store = store;
            return st;
        }

        protected override ActivityStatus OnTick(ref State state, NodePath path, in TickContext tick)
        {
            if (state.Hub != null && state.Store != null && (!continuous || tick.Time.ElapsedSeconds >= state.NextShareTime))
            {
                float radius = useRadioUnlimitedRange ? 0f : Mathf.Max(0.5f, shareRadius);
                int shared = state.Hub.PropagateFrom(
                    state.Store.OwnerId,
                    tick.Time.ElapsedSeconds,
                    radius,
                    confidenceRetention,
                    maxHops,
                    minConfidenceToShare,
                    sameFactionOnly);

                state.NextShareTime = tick.Time.ElapsedSeconds + Mathf.Max(0.1f, repeatIntervalSeconds);

                if (shared > 0 && tick.Trace != null && tick.Trace.IsEnabled)
                {
                    tick.Trace.Record(new TraceRecord(
                        tick.AgentId,
                        tick.Time.TickIndex,
                        tick.Time.ElapsedSeconds,
                        path,
                        new BeliefTracePayload("belief.shared", "*", confidenceRetention, BeliefSource.Shared.Value, 1, false, $"Shared {shared} belief(s) with allies")));
                }
            }

            if (continuous)
            {
                tick.RequestWake(WakeHint.At(state.NextShareTime));
                return ActivityStatus.Running;
            }

            return ActivityStatus.Succeeded();
        }
    }

    [Serializable]
    [AliveNode("Perception/Refute Position Belief", Badge = "REFUTE", AccentHex = "#FF6B6B", Tooltip = "Marks a rumored position belief as refuted after checking the site, and optionally broadcasts the correction to allies.")]
    public sealed class RefuteVector3BeliefNodeModel : AliveActionNodeModel<RefuteVector3BeliefNodeModel.State>
    {
        public Vector3FactRef beliefKey = new Vector3FactRef();
        public BoolFactRef optionalCancelIfTrueFact = new BoolFactRef();
        public bool broadcastRefutation = true;
        public float broadcastRadius = 18f;

        public override string GetEditorSummary()
            => $"✕ Refute {beliefKey.ShortLabel}";

        public struct State
        {
            public BeliefStore? Store;
            public BeliefPropagationHub? Hub;
            public FactKey<Vector3> Key;
            public bool HasCancelGate;
            public FactReader<bool> CancelGate;
        }

        protected override State OnBind(IBindContext context)
        {
            var st = new State { Key = beliefKey.ToFactKey() };
            if (context.Capabilities.TryResolve<BeliefStore>(out var store)) st.Store = store;
            if (context.Capabilities.TryResolve<BeliefPropagationHub>(out var hub)) st.Hub = hub;
            if (optionalCancelIfTrueFact.IsAssigned)
            {
                st.HasCancelGate = true;
                st.CancelGate = context.Knowledge.BindRead(optionalCancelIfTrueFact.ToFactKey());
            }

            return st;
        }

        protected override ActivityStatus OnTick(ref State state, NodePath path, in TickContext tick)
        {
            if (state.HasCancelGate && state.CancelGate.GetOrDefault())
            {
                return ActivityStatus.Failed(new OutcomeTag("belief.still_present"));
            }

            if (state.Store != null)
            {
                state.Store.Refute(state.Key, tick.Time.ElapsedSeconds);
                if (tick.Trace != null && tick.Trace.IsEnabled)
                {
                    tick.Trace.Record(new TraceRecord(
                        tick.AgentId,
                        tick.Time.TickIndex,
                        tick.Time.ElapsedSeconds,
                        path,
                        new BeliefTracePayload("belief.refuted", state.Key.Id, 0f, BeliefSource.Refuted.Value, 0, true, $"Refuted stale belief '{beliefKey.ShortLabel}'")));
                }

                if (broadcastRefutation && state.Hub != null)
                {
                    state.Hub.PropagateFrom(state.Store.OwnerId, tick.Time.ElapsedSeconds, broadcastRadius);
                }
            }

            return ActivityStatus.Succeeded();
        }
    }

    [Serializable]
    public sealed class BeliefConfidenceConditionModel : ConditionNodeModel
    {
        public Vector3FactRef beliefKey = new Vector3FactRef();
        [Range(0f, 1f)] public float minConfidence = 0.2f;
        public bool invert = false;

        public override string GetSummary()
            => invert
                ? $"Belief({beliefKey.ShortLabel}) < {minConfidence:0.##}"
                : $"Belief({beliefKey.ShortLabel}) >= {minConfidence:0.##}";

        public override IConditionDefinition Compile()
            => new BeliefConfidenceConditionDefinition(beliefKey.KeyId, minConfidence, invert);

        private sealed class BeliefConfidenceConditionDefinition : IConditionDefinition
        {
            private readonly string _factId;
            private readonly float _minConf;
            private readonly bool _invert;

            public BeliefConfidenceConditionDefinition(string factId, float minConf, bool invert)
                => (_factId, _minConf, _invert) = (factId, minConf, invert);

            public IConditionInstance Bind(IBindContext context)
            {
                context.Capabilities.TryResolve<BeliefStore>(out var store);
                return new Instance(store, _factId, _minConf, _invert);
            }

            private sealed class Instance : IConditionInstance
            {
                private readonly BeliefStore? _store;
                private readonly string _factId;
                private readonly float _minConf;
                private readonly bool _invert;

                public Instance(BeliefStore? store, string factId, float minConf, bool invert)
                    => (_store, _factId, _minConf, _invert) = (store, factId, minConf, invert);

                public bool Evaluate(in TickContext tick)
                {
                    if (_store == null) return _invert;
                    float conf = _store.GetConfidenceById(_factId, out bool refuted);
                    bool pass = !refuted && conf >= _minConf;
                    return _invert ? !pass : pass;
                }

                public void Dispose() { }
            }
        }
    }
}
