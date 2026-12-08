#nullable enable
using System;
using System.Collections.Generic;
using Alive.Composition;
using Alive.Core;
using Alive.Perception;
using UnityEngine;

namespace Alive.Unity.Authoring
{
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
            public bool HadBelief;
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
            if (state.Store != null && state.Store.TryGet(state.Key, out var belief))
            {
                state.HadBelief = true;
                bool active = !belief.IsRefuted && belief.Confidence >= minActiveConfidence;
                float conf = active ? belief.Confidence : 0f;
                if (active && state.HasPosOut) state.PosOut.Set(belief.Value);
                if (state.HasConfOut) state.ConfOut.Set(conf);
                if (state.HasActiveOut) state.ActiveOut.Set(active);
            }
            else if (state.HadBelief)
            {
                state.HadBelief = false;
                if (state.HasConfOut) state.ConfOut.Set(0f);
                if (state.HasActiveOut) state.ActiveOut.Set(false);
            }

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
