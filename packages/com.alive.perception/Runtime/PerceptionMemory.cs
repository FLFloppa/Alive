#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;

namespace Alive.Perception
{
    /// <summary>
    /// Subjective per-agent perception memory holding perceived entities, confidence buildup,
    /// and configurable decay/forgetting. Zero engine dependency and zero-alloc updates after warmup.
    /// </summary>
    public sealed class PerceptionMemory<TPayload> : IStimulusReceiver<TPayload>
    {
        private readonly IMemoryDecayPolicy _decayPolicy;
        private readonly IStimulusFusionPolicy _fusionPolicy;
        private readonly IStimulusPayloadFusionPolicy<TPayload> _payloadFusionPolicy;
        private readonly List<MutableEntry> _entries = new List<MutableEntry>(16);
        private readonly Dictionary<PerceivedEntityId, int> _indexById = new Dictionary<PerceivedEntityId, int>(16);
        private PerceivedRecord<TPayload>[] _snapshotBuffer = new PerceivedRecord<TPayload>[16];

        public int Count => _entries.Count;

        public PerceptionMemory(
            IMemoryDecayPolicy? decayPolicy = null,
            IStimulusFusionPolicy? fusionPolicy = null,
            IStimulusPayloadFusionPolicy<TPayload>? payloadFusionPolicy = null)
        {
            _decayPolicy = decayPolicy ?? new LinearMemoryDecayPolicy();
            _fusionPolicy = fusionPolicy ?? MaxOrAccumulateFusionPolicy.Instance;
            _payloadFusionPolicy = payloadFusionPolicy ?? LatestPayloadFusionPolicy<TPayload>.Instance;
        }

        public void ReportStimulus(in StimulusRecord<TPayload> stimulus)
        {
            if (!stimulus.EntityId.IsValid)
            {
                throw new ArgumentException("Stimulus EntityId must be valid.", nameof(stimulus));
            }

            if (_indexById.TryGetValue(stimulus.EntityId, out int idx))
            {
                var e = _entries[idx];
                var existingRecord = ToRecord(in e);
                var fused = _payloadFusionPolicy.Fuse(in existingRecord, in stimulus);
                e.LastKind = fused.Kind;
                e.LastPayload = fused.Payload;
                e.Confidence = _fusionPolicy.CombineConfidence(e.Confidence, stimulus.Strength, stimulus.Kind);
                e.LastSeenSeconds = fused.LastSeenSeconds;
                e.SensedThisStep = true;
                _entries[idx] = e;
            }
            else
            {
                int newIdx = _entries.Count;
                _entries.Add(new MutableEntry
                {
                    EntityId = stimulus.EntityId,
                    LastKind = stimulus.Kind,
                    LastPayload = stimulus.Payload,
                    Confidence = stimulus.Strength,
                    FirstSeenSeconds = stimulus.TimestampSeconds,
                    LastSeenSeconds = stimulus.TimestampSeconds,
                    SensedThisStep = true,
                    IsNew = true
                });
                _indexById.Add(stimulus.EntityId, newIdx);
            }
        }

        /// <summary>
        /// Returns a zero-allocation read-only snapshot of all currently remembered records without advancing decay.
        /// </summary>
        public ReadOnlySpan<PerceivedRecord<TPayload>> GetSnapshot()
        {
            int count = _entries.Count;
            if (_snapshotBuffer.Length < count)
            {
                _snapshotBuffer = new PerceivedRecord<TPayload>[Math.Max(count, _snapshotBuffer.Length * 2)];
            }

            for (int i = 0; i < count; i++)
            {
                _snapshotBuffer[i] = ToRecord(_entries[i]);
            }

            return new ReadOnlySpan<PerceivedRecord<TPayload>>(_snapshotBuffer, 0, count);
        }

        /// <summary>
        /// Selects a primary target directly from current memory using any open IPrimaryTargetSelector.
        /// </summary>
        public bool TrySelectPrimary(
            IPrimaryTargetSelector<TPayload> selector,
            out PerceivedRecord<TPayload> selected)
        {
            if (selector == null) throw new ArgumentNullException(nameof(selector));
            return selector.TrySelectPrimary(GetSnapshot(), out selected);
        }

        /// <summary>
        /// Propagates remembered entities from this agent's subjective memory to a squadmate's memory
        /// (e.g. radio callouts, shout alerts, hive-mind sync). Incoming records flow through the recipient's
        /// own IStimulusFusionPolicy and IStimulusPayloadFusionPolicy so direct live vision is never degraded by stale intel.
        /// </summary>
        public int ShareMemoryWith(
            PerceptionMemory<TPayload> recipient,
            double nowSeconds,
            float confidenceScale = 0.75f,
            float minConfidenceToShare = 0.1f,
            StimulusKind? overrideKind = null)
        {
            if (recipient == null) throw new ArgumentNullException(nameof(recipient));
            if (ReferenceEquals(this, recipient)) return 0;

            float scale = confidenceScale < 0f ? 0f : (confidenceScale > 1f ? 1f : confidenceScale);
            int sharedCount = 0;
            for (int i = 0; i < _entries.Count; i++)
            {
                var e = _entries[i];
                if (e.Confidence < minConfidenceToShare)
                {
                    continue;
                }

                float strength = e.Confidence * scale;
                if (strength <= 0f)
                {
                    continue;
                }

                var kind = overrideKind.HasValue && overrideKind.Value.IsValid ? overrideKind.Value : e.LastKind;
                var stimulus = new StimulusRecord<TPayload>(e.EntityId, kind, e.LastPayload, strength, nowSeconds);
                recipient.ReportStimulus(in stimulus);
                sharedCount++;
            }

            return sharedCount;
        }

        public bool TryGetRecord(PerceivedEntityId entityId, out PerceivedRecord<TPayload> record)
        {
            if (_indexById.TryGetValue(entityId, out int idx))
            {
                record = ToRecord(_entries[idx]);
                return true;
            }

            record = default;
            return false;
        }

        public void Clear()
        {
            _entries.Clear();
            _indexById.Clear();
        }

        /// <summary>
        /// Advances confidence decay, collects newly spotted and forgotten entities,
        /// and returns a reusable span of currently remembered records.
        /// </summary>
        public ReadOnlySpan<PerceivedRecord<TPayload>> AdvanceAndSnapshot(
            in SimulationTime time,
            List<PerceivedRecord<TPayload>>? newlySpottedOut = null,
            List<PerceivedRecord<TPayload>>? forgottenOut = null)
        {
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                var e = _entries[i];
                if (e.IsNew)
                {
                    e.IsNew = false;
                    newlySpottedOut?.Add(ToRecord(e));
                }

                if (!e.SensedThisStep)
                {
                    double age = Math.Max(0.0, time.ElapsedSeconds - e.LastSeenSeconds);
                    e.Confidence = _decayPolicy.DecayConfidence(e.LastKind, e.Confidence, age, time.DeltaSeconds);

                    if (_decayPolicy.ShouldForget(e.LastKind, e.Confidence, age))
                    {
                        forgottenOut?.Add(ToRecord(e));
                        RemoveAtSwapBack(i);
                        continue;
                    }
                }

                e.WasSensedLastStep = e.SensedThisStep;
                e.SensedThisStep = false;
                _entries[i] = e;
            }

            int count = _entries.Count;
            if (_snapshotBuffer.Length < count)
            {
                _snapshotBuffer = new PerceivedRecord<TPayload>[Math.Max(count, _snapshotBuffer.Length * 2)];
            }

            for (int i = 0; i < count; i++)
            {
                _snapshotBuffer[i] = ToRecord(_entries[i]);
            }

            return new ReadOnlySpan<PerceivedRecord<TPayload>>(_snapshotBuffer, 0, count);
        }

        private void RemoveAtSwapBack(int index)
        {
            int last = _entries.Count - 1;
            var removedId = _entries[index].EntityId;
            if (index != last)
            {
                var moved = _entries[last];
                _entries[index] = moved;
                _indexById[moved.EntityId] = index;
            }

            _entries.RemoveAt(last);
            _indexById.Remove(removedId);
        }

        private static PerceivedRecord<TPayload> ToRecord(in MutableEntry e)
            => new PerceivedRecord<TPayload>(
                e.EntityId,
                e.LastKind,
                e.LastPayload,
                e.Confidence,
                e.FirstSeenSeconds,
                e.LastSeenSeconds,
                e.SensedThisStep || e.WasSensedLastStep);

        private struct MutableEntry
        {
            public PerceivedEntityId EntityId;
            public StimulusKind LastKind;
            public TPayload LastPayload;
            public float Confidence;
            public double FirstSeenSeconds;
            public double LastSeenSeconds;
            public bool SensedThisStep;
            public bool WasSensedLastStep;
            public bool IsNew;
        }
    }

    /// <summary>
    /// Activity that ticks an agent's PerceptionMemory&lt;TPayload&gt; capability,
    /// decays forgotten stimuli, projects primary target into typed Knowledge facts,
    /// and emits Spotted/Forgotten Signals.
    /// </summary>
    public sealed class PerceptionProjectorDefinition<TPayload> : IActivityDefinition
    {
        public NodeId Id { get; }
        private readonly FactKey<bool>? _hasTargetFact;
        private readonly FactKey<PerceivedRecord<TPayload>>? _primaryRecordFact;
        private readonly FactKey<TPayload>? _primaryPayloadFact;
        private readonly FactKey<float>? _primaryConfidenceFact;
        private readonly SignalKey<PerceivedRecord<TPayload>>? _spottedSignal;
        private readonly SignalKey<PerceivedRecord<TPayload>>? _forgottenSignal;
        private readonly IPrimaryTargetSelector<TPayload> _selector;

        public PerceptionProjectorDefinition(
            NodeId id,
            FactKey<bool>? hasTargetFact = null,
            FactKey<PerceivedRecord<TPayload>>? primaryRecordFact = null,
            FactKey<TPayload>? primaryPayloadFact = null,
            FactKey<float>? primaryConfidenceFact = null,
            SignalKey<PerceivedRecord<TPayload>>? spottedSignal = null,
            SignalKey<PerceivedRecord<TPayload>>? forgottenSignal = null,
            IPrimaryTargetSelector<TPayload>? selector = null)
        {
            Id = id;
            _hasTargetFact = hasTargetFact;
            _primaryRecordFact = primaryRecordFact;
            _primaryPayloadFact = primaryPayloadFact;
            _primaryConfidenceFact = primaryConfidenceFact;
            _spottedSignal = spottedSignal;
            _forgottenSignal = forgottenSignal;
            _selector = selector ?? HighestConfidenceTargetSelector<TPayload>.Instance;
        }

        public IActivityInstance Bind(IBindContext context)
        {
            var memory = context.Capabilities.Require<PerceptionMemory<TPayload>>();
            return new Instance(
                context.CurrentPath,
                memory,
                context.Signals,
                _selector,
                _hasTargetFact != null ? context.Knowledge.BindWrite(_hasTargetFact) : default,
                _primaryRecordFact != null ? context.Knowledge.BindWrite(_primaryRecordFact) : default,
                _primaryPayloadFact != null ? context.Knowledge.BindWrite(_primaryPayloadFact) : default,
                _primaryConfidenceFact != null ? context.Knowledge.BindWrite(_primaryConfidenceFact) : default,
                _spottedSignal,
                _forgottenSignal);
        }

        private sealed class Instance : ActivityInstanceBase, IDiagnosticInspectable
        {
            private readonly PerceptionMemory<TPayload> _memory;
            private readonly ISignalBus _signals;
            private readonly IPrimaryTargetSelector<TPayload> _selector;
            private readonly FactWriter<bool> _hasTarget;
            private readonly FactWriter<PerceivedRecord<TPayload>> _primaryRecord;
            private readonly FactWriter<TPayload> _primaryPayload;
            private readonly FactWriter<float> _primaryConfidence;
            private readonly SignalKey<PerceivedRecord<TPayload>>? _spottedSignal;
            private readonly SignalKey<PerceivedRecord<TPayload>>? _forgottenSignal;
            private readonly List<PerceivedRecord<TPayload>> _spottedScratch = new List<PerceivedRecord<TPayload>>(4);
            private readonly List<PerceivedRecord<TPayload>> _forgottenScratch = new List<PerceivedRecord<TPayload>>(4);
            private bool _hasLastPrimary;
            private PerceivedRecord<TPayload> _lastPrimary;

            public Instance(
                NodePath path,
                PerceptionMemory<TPayload> memory,
                ISignalBus signals,
                IPrimaryTargetSelector<TPayload> selector,
                FactWriter<bool> hasTarget,
                FactWriter<PerceivedRecord<TPayload>> primaryRecord,
                FactWriter<TPayload> primaryPayload,
                FactWriter<float> primaryConfidence,
                SignalKey<PerceivedRecord<TPayload>>? spottedSignal,
                SignalKey<PerceivedRecord<TPayload>>? forgottenSignal)
                : base(path)
            {
                _memory = memory;
                _signals = signals;
                _selector = selector;
                _hasTarget = hasTarget;
                _primaryRecord = primaryRecord;
                _primaryPayload = primaryPayload;
                _primaryConfidence = primaryConfidence;
                _spottedSignal = spottedSignal;
                _forgottenSignal = forgottenSignal;
            }

            protected override ActivityStatus OnEnter(in TickContext tick) => Project(in tick);
            protected override ActivityStatus OnTick(in TickContext tick) => Project(in tick);

            public void WriteDiagnostics(IDiagnosticWriter writer)
            {
                writer.WriteField("MemoryCount", _memory.Count.ToString());
                if (_hasLastPrimary)
                {
                    writer.WriteField("PrimaryEntity", _lastPrimary.EntityId.Value);
                    writer.WriteField("PrimaryConfidence", _lastPrimary.Confidence.ToString("F2"));
                }
            }

            private ActivityStatus Project(in TickContext tick)
            {
                _spottedScratch.Clear();
                _forgottenScratch.Clear();

                var time = tick.Time;
                var active = _memory.AdvanceAndSnapshot(in time, _spottedScratch, _forgottenScratch);

                bool traceEnabled = tick.Trace is { IsEnabled: true };
                for (int i = 0; i < _spottedScratch.Count; i++)
                {
                    var rec = _spottedScratch[i];
                    if (_spottedSignal != null)
                    {
                        _signals.Publish(_spottedSignal, in rec);
                    }

                    if (traceEnabled)
                    {
                        tick.Trace!.Record(new TraceRecord(
                            tick.AgentId, time.TickIndex, time.ElapsedSeconds, Path,
                            new PerceptionTracePayload("perception.spotted", rec.EntityId, rec.LastKind, rec.Confidence)));
                    }
                }

                for (int i = 0; i < _forgottenScratch.Count; i++)
                {
                    var rec = _forgottenScratch[i];
                    if (_forgottenSignal != null)
                    {
                        _signals.Publish(_forgottenSignal, in rec);
                    }

                    if (traceEnabled)
                    {
                        tick.Trace!.Record(new TraceRecord(
                            tick.AgentId, time.TickIndex, time.ElapsedSeconds, Path,
                            new PerceptionTracePayload("perception.forgotten", rec.EntityId, rec.LastKind, rec.Confidence)));
                    }
                }

                if (_selector.TrySelectPrimary(active, out var primary))
                {
                    _hasLastPrimary = true;
                    _lastPrimary = primary;

                    if (_hasTarget.IsBound) _hasTarget.Set(true);
                    if (_primaryRecord.IsBound) _primaryRecord.Set(in primary);
                    if (_primaryPayload.IsBound)
                    {
                        var p = primary.LastPayload;
                        _primaryPayload.Set(in p);
                    }
                    if (_primaryConfidence.IsBound) _primaryConfidence.Set(primary.Confidence);
                }
                else
                {
                    _hasLastPrimary = false;
                    _lastPrimary = default;

                    if (_hasTarget.IsBound) _hasTarget.Set(false);
                    if (_primaryRecord.IsBound) _primaryRecord.Clear();
                    if (_primaryPayload.IsBound) _primaryPayload.Clear();
                    if (_primaryConfidence.IsBound) _primaryConfidence.Set(0f);
                }

                return ActivityStatus.Running;
            }
        }
    }

    public sealed class PerceptionModule : IAliveModule
    {
        public string ModuleId => "com.alive.perception";

        public void Register(IAliveCatalogBuilder builder)
        {
            builder
                .RegisterType<BeliefStore>("alive.perception.belief_store", "Subjective Belief Store")
                .RegisterType<BeliefPropagationHub>("alive.perception.belief_hub", "Belief Propagation Hub");
        }
    }
}
