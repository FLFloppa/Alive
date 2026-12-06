#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;

namespace Alive.Perception
{
    /// <summary>
    /// Open identifier for a sensory modality (e.g. "vision", "hearing", "damage", "magic_aura").
    /// Alive never imposes a closed SensorType enum.
    /// </summary>
    public readonly struct StimulusKind : IEquatable<StimulusKind>
    {
        public string Value { get; }
        public bool IsValid => !string.IsNullOrEmpty(Value);

        public StimulusKind(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("StimulusKind value must not be empty.", nameof(value));
            }

            Value = value;
        }

        public static implicit operator StimulusKind(string value) => new StimulusKind(value);
        public bool Equals(StimulusKind other) => string.Equals(Value, other.Value, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is StimulusKind other && Equals(other);
        public override int GetHashCode() => Value != null ? StringComparer.Ordinal.GetHashCode(Value) : 0;
        public override string ToString() => Value ?? string.Empty;
        public static bool operator ==(StimulusKind left, StimulusKind right) => left.Equals(right);
        public static bool operator !=(StimulusKind left, StimulusKind right) => !left.Equals(right);
    }

    /// <summary>
    /// Open stable identifier for a perceived entity/source in the world.
    /// </summary>
    public readonly struct PerceivedEntityId : IEquatable<PerceivedEntityId>
    {
        public string Value { get; }
        public bool IsValid => !string.IsNullOrEmpty(Value);

        public PerceivedEntityId(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("PerceivedEntityId value must not be empty.", nameof(value));
            }

            Value = value;
        }

        public static implicit operator PerceivedEntityId(string value) => new PerceivedEntityId(value);
        public bool Equals(PerceivedEntityId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is PerceivedEntityId other && Equals(other);
        public override int GetHashCode() => Value != null ? StringComparer.Ordinal.GetHashCode(Value) : 0;
        public override string ToString() => Value ?? string.Empty;
        public static bool operator ==(PerceivedEntityId left, PerceivedEntityId right) => left.Equals(right);
        public static bool operator !=(PerceivedEntityId left, PerceivedEntityId right) => !left.Equals(right);
    }

    /// <summary>
    /// Generic sensory stimulus observation delivered by any engine or domain sensor.
    /// Payload is completely open (e.g. Vector3 position, StealthTargetInfo, RadarContact).
    /// </summary>
    public readonly struct StimulusRecord<TPayload>
    {
        public PerceivedEntityId EntityId { get; }
        public StimulusKind Kind { get; }
        public TPayload Payload { get; }
        public float Strength { get; }
        public double TimestampSeconds { get; }

        public StimulusRecord(
            PerceivedEntityId entityId,
            StimulusKind kind,
            TPayload payload,
            float strength,
            double timestampSeconds)
        {
            EntityId = entityId;
            Kind = kind;
            Payload = payload;
            Strength = strength < 0f ? 0f : (strength > 1f ? 1f : strength);
            TimestampSeconds = timestampSeconds;
        }
    }

    /// <summary>
    /// Subjective memory record for a perceived entity.
    /// </summary>
    public readonly struct PerceivedRecord<TPayload>
    {
        public PerceivedEntityId EntityId { get; }
        public StimulusKind LastKind { get; }
        public TPayload LastPayload { get; }
        public float Confidence { get; }
        public double FirstSeenSeconds { get; }
        public double LastSeenSeconds { get; }
        public bool IsCurrentlySensed { get; }

        public PerceivedRecord(
            PerceivedEntityId entityId,
            StimulusKind lastKind,
            TPayload lastPayload,
            float confidence,
            double firstSeenSeconds,
            double lastSeenSeconds,
            bool isCurrentlySensed)
        {
            EntityId = entityId;
            LastKind = lastKind;
            LastPayload = lastPayload;
            Confidence = confidence;
            FirstSeenSeconds = firstSeenSeconds;
            LastSeenSeconds = lastSeenSeconds;
            IsCurrentlySensed = isCurrentlySensed;
        }
    }

    /// <summary>
    /// Replaceable policy controlling how perceived confidence decays over time and when a record is forgotten.
    /// </summary>
    public interface IMemoryDecayPolicy
    {
        float DecayConfidence(
            StimulusKind lastKind,
            float currentConfidence,
            double ageSinceLastStimulusSeconds,
            float deltaSeconds);

        bool ShouldForget(StimulusKind lastKind, float confidence, double ageSinceLastStimulusSeconds);
    }

    public sealed class LinearMemoryDecayPolicy : IMemoryDecayPolicy
    {
        public double GraceSeconds { get; }
        public float DecayPerSecond { get; }
        public float ForgetThreshold { get; }

        public LinearMemoryDecayPolicy(
            double graceSeconds = 1.0,
            float decayPerSecond = 0.25f,
            float forgetThreshold = 0.01f)
        {
            GraceSeconds = graceSeconds < 0.0 ? 0.0 : graceSeconds;
            DecayPerSecond = decayPerSecond < 0f ? 0f : decayPerSecond;
            ForgetThreshold = forgetThreshold < 0f ? 0f : forgetThreshold;
        }

        public float DecayConfidence(
            StimulusKind lastKind,
            float currentConfidence,
            double ageSinceLastStimulusSeconds,
            float deltaSeconds)
        {
            if (ageSinceLastStimulusSeconds <= GraceSeconds || deltaSeconds <= 0f)
            {
                return currentConfidence;
            }

            float next = currentConfidence - (DecayPerSecond * deltaSeconds);
            return next < 0f ? 0f : next;
        }

        public bool ShouldForget(StimulusKind lastKind, float confidence, double ageSinceLastStimulusSeconds)
            => confidence <= ForgetThreshold && ageSinceLastStimulusSeconds > GraceSeconds;
    }

    public sealed class ExponentialMemoryDecayPolicy : IMemoryDecayPolicy
    {
        public double GraceSeconds { get; }
        public double HalfLifeSeconds { get; }
        public float ForgetThreshold { get; }

        public ExponentialMemoryDecayPolicy(
            double graceSeconds = 0.5,
            double halfLifeSeconds = 3.0,
            float forgetThreshold = 0.02f)
        {
            GraceSeconds = graceSeconds < 0.0 ? 0.0 : graceSeconds;
            HalfLifeSeconds = halfLifeSeconds <= 0.001 ? 0.001 : halfLifeSeconds;
            ForgetThreshold = forgetThreshold < 0f ? 0f : forgetThreshold;
        }

        public float DecayConfidence(
            StimulusKind lastKind,
            float currentConfidence,
            double ageSinceLastStimulusSeconds,
            float deltaSeconds)
        {
            if (ageSinceLastStimulusSeconds <= GraceSeconds || deltaSeconds <= 0f)
            {
                return currentConfidence;
            }

            double factor = Math.Pow(0.5, deltaSeconds / HalfLifeSeconds);
            return (float)(currentConfidence * factor);
        }

        public bool ShouldForget(StimulusKind lastKind, float confidence, double ageSinceLastStimulusSeconds)
            => confidence <= ForgetThreshold && ageSinceLastStimulusSeconds > GraceSeconds;
    }

    /// <summary>
    /// Replaceable confidence accumulation rule when a new stimulus hits an existing memory entry.
    /// </summary>
    public interface IStimulusFusionPolicy
    {
        float CombineConfidence(float existingConfidence, float incomingStrength, StimulusKind kind);
    }

    public sealed class MaxOrAccumulateFusionPolicy : IStimulusFusionPolicy
    {
        public static readonly MaxOrAccumulateFusionPolicy Instance = new MaxOrAccumulateFusionPolicy();
        private MaxOrAccumulateFusionPolicy() { }

        public float CombineConfidence(float existingConfidence, float incomingStrength, StimulusKind kind)
        {
            // Probabilistic OR fusion: repeated partial stimuli build up confidence smoothly toward 1.0
            float combined = 1f - ((1f - existingConfidence) * (1f - incomingStrength));
            return combined > 1f ? 1f : combined;
        }
    }

    /// <summary>
    /// Output of fusing an incoming stimulus payload/modality into an existing memory entry.
    /// </summary>
    public readonly struct FusedStimulusResult<TPayload>
    {
        public StimulusKind Kind { get; }
        public TPayload Payload { get; }
        public double LastSeenSeconds { get; }

        public FusedStimulusResult(StimulusKind kind, TPayload payload, double lastSeenSeconds)
        {
            Kind = kind;
            Payload = payload;
            LastSeenSeconds = lastSeenSeconds;
        }
    }

    /// <summary>
    /// Replaceable open policy deciding how incoming stimulus payload and modality kind merge
    /// with an existing memory entry (e.g. preventing noisy hearing from overwriting fresh vision).
    /// </summary>
    public interface IStimulusPayloadFusionPolicy<TPayload>
    {
        FusedStimulusResult<TPayload> Fuse(
            in PerceivedRecord<TPayload> existing,
            in StimulusRecord<TPayload> incoming);
    }

    /// <summary>
    /// Default backward-compatible policy: incoming stimulus always replaces payload, kind, and timestamp.
    /// </summary>
    public sealed class LatestPayloadFusionPolicy<TPayload> : IStimulusPayloadFusionPolicy<TPayload>
    {
        public static readonly LatestPayloadFusionPolicy<TPayload> Instance = new LatestPayloadFusionPolicy<TPayload>();
        private LatestPayloadFusionPolicy() { }

        public FusedStimulusResult<TPayload> Fuse(
            in PerceivedRecord<TPayload> existing,
            in StimulusRecord<TPayload> incoming)
            => new FusedStimulusResult<TPayload>(incoming.Kind, incoming.Payload, incoming.TimestampSeconds);
    }

    /// <summary>
    /// Keeps the existing payload/kind when incoming strength is weaker than existing confidence
    /// (unless the existing observation is older than StaleWindowSeconds).
    /// </summary>
    public sealed class HigherConfidencePayloadFusionPolicy<TPayload> : IStimulusPayloadFusionPolicy<TPayload>
    {
        public double StaleWindowSeconds { get; }

        public HigherConfidencePayloadFusionPolicy(double staleWindowSeconds = 2.0)
        {
            StaleWindowSeconds = staleWindowSeconds < 0.0 ? 0.0 : staleWindowSeconds;
        }

        public FusedStimulusResult<TPayload> Fuse(
            in PerceivedRecord<TPayload> existing,
            in StimulusRecord<TPayload> incoming)
        {
            double age = incoming.TimestampSeconds - existing.LastSeenSeconds;
            if (incoming.Strength >= existing.Confidence || age > StaleWindowSeconds)
            {
                return new FusedStimulusResult<TPayload>(incoming.Kind, incoming.Payload, incoming.TimestampSeconds);
            }

            return new FusedStimulusResult<TPayload>(
                existing.LastKind,
                existing.LastPayload,
                Math.Max(existing.LastSeenSeconds, incoming.TimestampSeconds));
        }
    }

    /// <summary>
    /// Open modality-priority fusion policy mapping arbitrary StimulusKind keys to integer priorities
    /// (e.g. "vision" = 10, "radio_intel" = 5, "hearing" = 2). A lower-priority modality cannot overwrite
    /// a higher-priority payload while the higher-priority observation is within PriorityHoldWindowSeconds.
    /// </summary>
    public sealed class StimulusKindPriorityPayloadFusionPolicy<TPayload> : IStimulusPayloadFusionPolicy<TPayload>
    {
        private readonly Dictionary<StimulusKind, int> _priorities;
        public double PriorityHoldWindowSeconds { get; }
        public int DefaultPriority { get; }

        public StimulusKindPriorityPayloadFusionPolicy(
            IReadOnlyDictionary<StimulusKind, int>? priorities = null,
            double priorityHoldWindowSeconds = 2.5,
            int defaultPriority = 0)
        {
            _priorities = new Dictionary<StimulusKind, int>();
            if (priorities != null)
            {
                foreach (var kv in priorities)
                {
                    _priorities[kv.Key] = kv.Value;
                }
            }

            PriorityHoldWindowSeconds = priorityHoldWindowSeconds < 0.0 ? 0.0 : priorityHoldWindowSeconds;
            DefaultPriority = defaultPriority;
        }

        public StimulusKindPriorityPayloadFusionPolicy<TPayload> WithPriority(StimulusKind kind, int priority)
        {
            _priorities[kind] = priority;
            return this;
        }

        public int GetPriority(StimulusKind kind)
            => _priorities.TryGetValue(kind, out int p) ? p : DefaultPriority;

        public FusedStimulusResult<TPayload> Fuse(
            in PerceivedRecord<TPayload> existing,
            in StimulusRecord<TPayload> incoming)
        {
            int existingPriority = GetPriority(existing.LastKind);
            int incomingPriority = GetPriority(incoming.Kind);
            double age = incoming.TimestampSeconds - existing.LastSeenSeconds;

            if (incomingPriority >= existingPriority || age > PriorityHoldWindowSeconds)
            {
                return new FusedStimulusResult<TPayload>(incoming.Kind, incoming.Payload, incoming.TimestampSeconds);
            }

            // Preserve higher-priority payload & modality, while keeping existing LastSeenSeconds so
            // the priority hold window expires naturally if high-priority modality stops arriving.
            return new FusedStimulusResult<TPayload>(
                existing.LastKind,
                existing.LastPayload,
                existing.LastSeenSeconds);
        }
    }

    /// <summary>
    /// Narrow Capability allowing any sensor activity to submit typed stimuli into the agent's perception memory.
    /// </summary>
    public interface IStimulusReceiver<TPayload>
    {
        void ReportStimulus(in StimulusRecord<TPayload> stimulus);
    }

    /// <summary>
    /// Replaceable primary-target selector operating over active subjective memory entries.
    /// </summary>
    public interface IPrimaryTargetSelector<TPayload>
    {
        bool TrySelectPrimary(
            ReadOnlySpan<PerceivedRecord<TPayload>> records,
            out PerceivedRecord<TPayload> selected);
    }

    public sealed class HighestConfidenceTargetSelector<TPayload> : IPrimaryTargetSelector<TPayload>
    {
        public static readonly HighestConfidenceTargetSelector<TPayload> Instance = new HighestConfidenceTargetSelector<TPayload>();
        private HighestConfidenceTargetSelector() { }

        public bool TrySelectPrimary(
            ReadOnlySpan<PerceivedRecord<TPayload>> records,
            out PerceivedRecord<TPayload> selected)
        {
            if (records.Length == 0)
            {
                selected = default;
                return false;
            }

            int best = 0;
            for (int i = 1; i < records.Length; i++)
            {
                if (records[i].Confidence > records[best].Confidence ||
                    (records[i].Confidence == records[best].Confidence &&
                     records[i].LastSeenSeconds > records[best].LastSeenSeconds))
                {
                    best = i;
                }
            }

            selected = records[best];
            return true;
        }
    }

    public sealed class PerceptionTracePayload : ITracePayload
    {
        public string EventKind { get; }
        public PerceivedEntityId EntityId { get; }
        public StimulusKind StimulusKind { get; }
        public float Confidence { get; }

        public PerceptionTracePayload(
            string eventKind,
            PerceivedEntityId entityId,
            StimulusKind stimulusKind,
            float confidence)
        {
            EventKind = eventKind;
            EntityId = entityId;
            StimulusKind = stimulusKind;
            Confidence = confidence;
        }
    }
}
