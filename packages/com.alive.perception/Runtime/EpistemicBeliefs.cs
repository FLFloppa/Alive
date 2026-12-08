#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;

// Subjective epistemic Belief<T> store and propagation hub.
namespace Alive.Perception
{
    /// <summary>
    /// Open identifier describing how an agent acquired a belief (direct sight, sound,
    /// gossip from another agent, deduction, refutation, or any custom game source).
    /// </summary>
    public readonly struct BeliefSource : IEquatable<BeliefSource>
    {
        public static readonly BeliefSource Unknown = new BeliefSource("unknown");
        public static readonly BeliefSource DirectObservation = new BeliefSource("direct");
        public static readonly BeliefSource Heard = new BeliefSource("heard");
        public static readonly BeliefSource Shared = new BeliefSource("shared");
        public static readonly BeliefSource Inferred = new BeliefSource("inferred");
        public static readonly BeliefSource Refuted = new BeliefSource("refuted");

        public string Value { get; }
        public bool IsValid => !string.IsNullOrEmpty(Value);

        public BeliefSource(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("BeliefSource value must not be empty.", nameof(value));
            }

            Value = value;
        }

        public static implicit operator BeliefSource(string value) => new BeliefSource(value);
        public bool Equals(BeliefSource other) => string.Equals(Value, other.Value, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is BeliefSource other && Equals(other);
        public override int GetHashCode() => Value != null ? StringComparer.Ordinal.GetHashCode(Value) : 0;
        public override string ToString() => Value ?? string.Empty;
        public static bool operator ==(BeliefSource left, BeliefSource right) => left.Equals(right);
        public static bool operator !=(BeliefSource left, BeliefSource right) => !left.Equals(right);
    }

    /// <summary>
    /// A subjective, epistemically grounded belief held by a single agent about any typed fact.
    /// Carries confidence, observation timestamp, provenance, hop count, and refutation tombstone state
    /// so stale rumors never overwrite newer direct observations or on-site refutations.
    /// </summary>
    public readonly struct Belief<T>
    {
        public T Value { get; }
        public float Confidence { get; }
        public double ObservedAtSeconds { get; }
        public double UpdatedAtSeconds { get; }
        public BeliefSource Source { get; }
        public AgentId OriginAgent { get; }
        public AgentId RelayedByAgent { get; }
        public int Hops { get; }
        public bool IsRefuted { get; }

        public bool IsActive => !IsRefuted && Confidence > 0.0001f;

        public Belief(
            T value,
            float confidence,
            double observedAtSeconds,
            double updatedAtSeconds,
            BeliefSource source,
            AgentId originAgent,
            AgentId relayedByAgent = default,
            int hops = 0,
            bool isRefuted = false)
        {
            Value = value;
            Confidence = isRefuted ? 0f : Clamp01(confidence);
            ObservedAtSeconds = observedAtSeconds;
            UpdatedAtSeconds = updatedAtSeconds;
            Source = source.IsValid ? source : BeliefSource.Unknown;
            OriginAgent = originAgent;
            RelayedByAgent = relayedByAgent;
            Hops = hops < 0 ? 0 : hops;
            IsRefuted = isRefuted;
        }

        public Belief<T> WithConfidence(float newConfidence, double nowSeconds)
            => new Belief<T>(Value, newConfidence, ObservedAtSeconds, nowSeconds, Source, OriginAgent, RelayedByAgent, Hops, IsRefuted);

        public Belief<T> CreateRelayed(AgentId sender, float confidenceRetention, double nowSeconds)
        {
            float retained = IsRefuted ? 0f : Confidence * Clamp01(confidenceRetention);
            var src = IsRefuted ? BeliefSource.Refuted : BeliefSource.Shared;
            return new Belief<T>(
                Value,
                retained,
                ObservedAtSeconds,
                nowSeconds,
                src,
                OriginAgent.IsValid ? OriginAgent : sender,
                sender,
                Hops + 1,
                IsRefuted);
        }

        public static Belief<T> CreateRefutation(T lastKnownValue, double refutedAtSeconds, AgentId refuter)
            => new Belief<T>(
                lastKnownValue,
                confidence: 0f,
                observedAtSeconds: refutedAtSeconds,
                updatedAtSeconds: refutedAtSeconds,
                source: BeliefSource.Refuted,
                originAgent: refuter,
                relayedByAgent: refuter,
                hops: 0,
                isRefuted: true);

        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
    }

    /// <summary>
    /// Replaceable policy controlling how a belief's confidence decays over simulation time.
    /// </summary>
    public interface IBeliefDecayPolicy
    {
        float ComputeConfidence(float currentConfidence, double ageSinceUpdateSeconds, double ageSinceObservedSeconds, BeliefSource source, int hops);
    }

    public sealed class LinearBeliefDecayPolicy : IBeliefDecayPolicy
    {
        public float DecayPerSecond { get; }
        public float MinActiveConfidence { get; }
        public double MaxAgeSeconds { get; }
        public float HopDecayPenaltyMultiplier { get; }

        public LinearBeliefDecayPolicy(
            float decayPerSecond = 0.04f,
            float minActiveConfidence = 0.05f,
            double maxAgeSeconds = 30.0,
            float hopDecayPenaltyMultiplier = 0.25f)
        {
            DecayPerSecond = MathF.Max(0f, decayPerSecond);
            MinActiveConfidence = MathF.Max(0f, minActiveConfidence);
            MaxAgeSeconds = Math.Max(0.1, maxAgeSeconds);
            HopDecayPenaltyMultiplier = MathF.Max(0f, hopDecayPenaltyMultiplier);
        }

        public float ComputeConfidence(
            float currentConfidence,
            double ageSinceUpdateSeconds,
            double ageSinceObservedSeconds,
            BeliefSource source,
            int hops)
        {
            if (ageSinceObservedSeconds >= MaxAgeSeconds)
            {
                return 0f;
            }

            float effectiveRate = DecayPerSecond * (1f + hops * HopDecayPenaltyMultiplier);
            float next = currentConfidence - effectiveRate * (float)Math.Max(0.0, ageSinceUpdateSeconds);
            return next < MinActiveConfidence ? 0f : next;
        }
    }

    /// <summary>
    /// Replaceable epistemic merge rule deciding whether an incoming belief replaces or refutes an existing one.
    /// </summary>
    public interface IBeliefMergePolicy
    {
        bool ShouldAdopt<T>(in Belief<T> existing, in Belief<T> incoming, out Belief<T> merged);
    }

    public sealed class DefaultBeliefMergePolicy : IBeliefMergePolicy
    {
        public static readonly DefaultBeliefMergePolicy Instance = new DefaultBeliefMergePolicy();

        private const double FreshnessEpsilon = 0.05;

        public bool ShouldAdopt<T>(in Belief<T> existing, in Belief<T> incoming, out Belief<T> merged)
        {
            // 1. Incoming refutation tombstones any older or same-age active belief
            if (incoming.IsRefuted)
            {
                if (existing.IsRefuted && existing.ObservedAtSeconds >= incoming.ObservedAtSeconds)
                {
                    merged = existing;
                    return false;
                }

                if (incoming.ObservedAtSeconds + FreshnessEpsilon >= existing.ObservedAtSeconds)
                {
                    merged = incoming;
                    return true;
                }

                merged = existing;
                return false;
            }

            // 2. Existing refutation blocks stale unrefuted rumors from before the refutation time
            if (existing.IsRefuted)
            {
                if (incoming.ObservedAtSeconds > existing.ObservedAtSeconds + FreshnessEpsilon && incoming.Confidence > 0.01f)
                {
                    merged = incoming;
                    return true;
                }

                merged = existing;
                return false;
            }

            // 3. Strictly fresher observation wins
            if (incoming.ObservedAtSeconds > existing.ObservedAtSeconds + FreshnessEpsilon)
            {
                merged = incoming;
                return true;
            }

            // 4. Stale gossip cannot degrade a fresher direct belief
            if (incoming.ObservedAtSeconds + FreshnessEpsilon < existing.ObservedAtSeconds)
            {
                merged = existing;
                return false;
            }

            // 5. Same observation window: higher confidence or fewer hops wins
            if (incoming.Confidence > existing.Confidence + 0.01f ||
                (MathF.Abs(incoming.Confidence - existing.Confidence) <= 0.01f && incoming.Hops < existing.Hops))
            {
                merged = incoming;
                return true;
            }

            merged = existing;
            return false;
        }
    }

    /// <summary>
    /// Structured trace payload emitted when an agent observes, receives, or refutes a belief.
    /// </summary>
    public sealed class BeliefTracePayload : ITracePayload
    {
        public string EventKind { get; }
        public string FactId { get; }
        public float Confidence { get; }
        public string Source { get; }
        public int Hops { get; }
        public bool IsRefuted { get; }
        public string Summary { get; }

        public BeliefTracePayload(
            string eventKind,
            string factId,
            float confidence,
            string source,
            int hops,
            bool isRefuted,
            string summary)
        {
            EventKind = eventKind;
            FactId = factId;
            Confidence = confidence;
            Source = source;
            Hops = hops;
            IsRefuted = isRefuted;
            Summary = summary;
        }
    }

    /// <summary>
    /// Per-agent subjective belief store holding typed <see cref="Belief{T}"/> entries keyed by <see cref="FactKey{T}"/>.
    /// Supports zero-boxing reads, configurable decay, tombstone refutations, and type-preserving propagation
    /// across any built-in or user-defined fact type.
    /// </summary>
    public sealed class BeliefStore
    {
        internal interface IBeliefSlot
        {
            string FactId { get; }
            float Confidence { get; }
            bool IsRefuted { get; }
            int Hops { get; }
            double ObservedAtSeconds { get; }
            double UpdatedAtSeconds { get; }
            void AdvanceDecay(double nowSeconds, IBeliefDecayPolicy decayPolicy, double refutationRetentionSeconds);
            bool CanPropagate(float minConfidence, int maxHops, double nowSeconds, double refutationBroadcastWindow);
            bool PropagateTo(BeliefStore recipient, AgentId sender, float confidenceRetention, double nowSeconds);
            void Clear();
        }

        private sealed class TypedSlot<T> : IBeliefSlot
        {
            public readonly FactKey<T> Key;
            public bool HasEntry;
            public Belief<T> Current;

            public string FactId => Key.Id;
            public float Confidence => HasEntry ? Current.Confidence : 0f;
            public bool IsRefuted => HasEntry && Current.IsRefuted;
            public int Hops => HasEntry ? Current.Hops : 0;
            public double ObservedAtSeconds => HasEntry ? Current.ObservedAtSeconds : 0.0;
            public double UpdatedAtSeconds => HasEntry ? Current.UpdatedAtSeconds : 0.0;

            public TypedSlot(FactKey<T> key) => Key = key;

            public void AdvanceDecay(double nowSeconds, IBeliefDecayPolicy decayPolicy, double refutationRetentionSeconds)
            {
                if (!HasEntry) return;

                if (Current.IsRefuted)
                {
                    if (nowSeconds - Current.ObservedAtSeconds >= refutationRetentionSeconds)
                    {
                        HasEntry = false;
                        Current = default;
                    }

                    return;
                }

                double dtUpdate = Math.Max(0.0, nowSeconds - Current.UpdatedAtSeconds);
                double ageObs = Math.Max(0.0, nowSeconds - Current.ObservedAtSeconds);
                float next = decayPolicy.ComputeConfidence(Current.Confidence, dtUpdate, ageObs, Current.Source, Current.Hops);
                if (next <= 0f)
                {
                    HasEntry = false;
                    Current = default;
                }
                else
                {
                    Current = Current.WithConfidence(next, nowSeconds);
                }
            }

            public bool CanPropagate(float minConfidence, int maxHops, double nowSeconds, double refutationBroadcastWindow)
            {
                if (!HasEntry || Current.Hops >= maxHops) return false;
                if (Current.IsRefuted)
                {
                    return (nowSeconds - Current.ObservedAtSeconds) <= refutationBroadcastWindow;
                }

                return Current.Confidence >= minConfidence;
            }

            public bool PropagateTo(BeliefStore recipient, AgentId sender, float confidenceRetention, double nowSeconds)
            {
                if (!HasEntry) return false;
                var relayed = Current.CreateRelayed(sender, confidenceRetention, nowSeconds);
                return recipient.ReceiveBelief(Key, in relayed);
            }

            public void Clear()
            {
                HasEntry = false;
                Current = default;
            }
        }

        private readonly Dictionary<string, IBeliefSlot> _slots = new Dictionary<string, IBeliefSlot>(16, StringComparer.Ordinal);
        private readonly List<IBeliefSlot> _slotList = new List<IBeliefSlot>(16);
        private readonly IBeliefDecayPolicy _decayPolicy;
        private readonly IBeliefMergePolicy _mergePolicy;
        private readonly double _refutationRetentionSeconds;

        public AgentId OwnerId { get; }
        public int SlotCount => _slotList.Count;

        public BeliefStore(
            AgentId ownerId,
            IBeliefDecayPolicy? decayPolicy = null,
            IBeliefMergePolicy? mergePolicy = null,
            double refutationRetentionSeconds = 20.0)
        {
            OwnerId = ownerId;
            _decayPolicy = decayPolicy ?? new LinearBeliefDecayPolicy();
            _mergePolicy = mergePolicy ?? DefaultBeliefMergePolicy.Instance;
            _refutationRetentionSeconds = Math.Max(1.0, refutationRetentionSeconds);
        }

        /// <summary>
        /// Records a first-hand observation (or inferred belief) for the given typed fact key.
        /// </summary>
        public bool Observe<T>(
            FactKey<T> key,
            T value,
            float confidence,
            double nowSeconds,
            BeliefSource? source = null)
        {
            var incoming = new Belief<T>(
                value,
                confidence,
                observedAtSeconds: nowSeconds,
                updatedAtSeconds: nowSeconds,
                source: source ?? BeliefSource.DirectObservation,
                originAgent: OwnerId,
                relayedByAgent: OwnerId,
                hops: 0,
                isRefuted: false);

            return ReceiveBelief(key, in incoming);
        }

        /// <summary>
        /// Adopts an externally supplied or relayed belief according to <see cref="IBeliefMergePolicy"/>.
        /// </summary>
        public bool ReceiveBelief<T>(FactKey<T> key, in Belief<T> incoming)
        {
            var slot = GetOrCreateSlot(key);
            if (!slot.HasEntry)
            {
                slot.Current = incoming;
                slot.HasEntry = true;
                return true;
            }

            if (_mergePolicy.ShouldAdopt(in slot.Current, in incoming, out var merged))
            {
                slot.Current = merged;
                slot.HasEntry = true;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Refutes an active belief (for example after arriving at a rumored target position and finding nobody there).
        /// Leaves a timed tombstone so stale rumors from allies cannot revive the false belief.
        /// </summary>
        public bool Refute<T>(FactKey<T> key, double nowSeconds, T? fallbackValue = default)
        {
            var slot = GetOrCreateSlot(key);
            T val = slot.HasEntry ? slot.Current.Value : fallbackValue!;
            var refutation = Belief<T>.CreateRefutation(val, nowSeconds, OwnerId);
            return ReceiveBelief(key, in refutation);
        }

        public bool TryGet<T>(FactKey<T> key, out Belief<T> belief)
        {
            if (_slots.TryGetValue(key.Id, out var raw) && raw is TypedSlot<T> typed && typed.HasEntry)
            {
                belief = typed.Current;
                return true;
            }

            belief = default;
            return false;
        }

        /// <summary>
        /// Returns confidence (0 if missing or refuted) for any belief key ID without needing its generic type parameter.
        /// </summary>
        public float GetConfidenceById(string factId, out bool isRefuted)
        {
            if (!string.IsNullOrEmpty(factId) && _slots.TryGetValue(factId, out var slot))
            {
                isRefuted = slot.IsRefuted;
                return slot.Confidence;
            }

            isRefuted = false;
            return 0f;
        }

        public void AdvanceDecay(double nowSeconds)
        {
            for (int i = 0; i < _slotList.Count; i++)
            {
                _slotList[i].AdvanceDecay(nowSeconds, _decayPolicy, _refutationRetentionSeconds);
            }
        }

        /// <summary>
        /// Shares eligible beliefs (including recent refutations) with a recipient store.
        /// Returns the number of beliefs adopted by the recipient.
        /// </summary>
        public int PropagateTo(
            BeliefStore recipient,
            double nowSeconds,
            float confidenceRetention = 0.78f,
            int maxHops = 3,
            float minConfidence = 0.15f,
            double refutationBroadcastWindow = 10.0,
            List<BeliefPropagationEvent>? eventLog = null)
        {
            if (recipient == null) throw new ArgumentNullException(nameof(recipient));
            if (ReferenceEquals(this, recipient)) return 0;

            int adopted = 0;
            for (int i = 0; i < _slotList.Count; i++)
            {
                var slot = _slotList[i];
                if (!slot.CanPropagate(minConfidence, maxHops, nowSeconds, refutationBroadcastWindow))
                {
                    continue;
                }

                if (slot.PropagateTo(recipient, OwnerId, confidenceRetention, nowSeconds))
                {
                    adopted++;
                    eventLog?.Add(new BeliefPropagationEvent(
                        OwnerId,
                        recipient.OwnerId,
                        slot.FactId,
                        slot.IsRefuted ? 0f : slot.Confidence * confidenceRetention,
                        slot.Hops + 1,
                        slot.IsRefuted,
                        nowSeconds));
                }
            }

            return adopted;
        }

        public void ClearAll()
        {
            for (int i = 0; i < _slotList.Count; i++)
            {
                _slotList[i].Clear();
            }
        }

        private TypedSlot<T> GetOrCreateSlot<T>(FactKey<T> key)
        {
            if (_slots.TryGetValue(key.Id, out var existing))
            {
                if (existing is TypedSlot<T> typed) return typed;
                throw new InvalidOperationException($"Belief slot '{key.Id}' was already bound with a different value type.");
            }

            var created = new TypedSlot<T>(key);
            _slots[key.Id] = created;
            _slotList.Add(created);
            return created;
        }
    }

    public readonly struct BeliefPropagationEvent
    {
        public AgentId SenderId { get; }
        public AgentId RecipientId { get; }
        public string FactId { get; }
        public float TransferredConfidence { get; }
        public int HopCount { get; }
        public bool IsRefutation { get; }
        public double TimestampSeconds { get; }

        public BeliefPropagationEvent(
            AgentId senderId,
            AgentId recipientId,
            string factId,
            float transferredConfidence,
            int hopCount,
            bool isRefutation,
            double timestampSeconds)
        {
            SenderId = senderId;
            RecipientId = recipientId;
            FactId = factId;
            TransferredConfidence = transferredConfidence;
            HopCount = hopCount;
            IsRefutation = isRefutation;
            TimestampSeconds = timestampSeconds;
        }
    }

    /// <summary>
    /// Explicit world-scoped epistemic propagation hub (no global static singletons).
    /// Relays beliefs and refutations between nearby or same-faction agents while preserving provenance and hop decay.
    /// </summary>
    public sealed class BeliefPropagationHub
    {
        private sealed class Participant
        {
            public readonly AgentId AgentId;
            public readonly BeliefStore Store;
            public readonly Func<(float X, float Y, float Z)> PositionProvider;
            public string Faction;

            public Participant(AgentId agentId, BeliefStore store, Func<(float X, float Y, float Z)> positionProvider, string faction)
            {
                AgentId = agentId;
                Store = store;
                PositionProvider = positionProvider;
                Faction = faction;
            }
        }

        private readonly List<Participant> _participants = new List<Participant>(32);
        private readonly Dictionary<AgentId, Participant> _byId = new Dictionary<AgentId, Participant>(32);
        private readonly List<BeliefPropagationEvent> _scratchEvents = new List<BeliefPropagationEvent>(16);

        public event Action<BeliefPropagationEvent>? BeliefPropagated;
        public int ParticipantCount => _participants.Count;

        public void Register(
            AgentId agentId,
            BeliefStore store,
            Func<(float X, float Y, float Z)> positionProvider,
            string faction = "default")
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (positionProvider == null) throw new ArgumentNullException(nameof(positionProvider));

            if (_byId.TryGetValue(agentId, out var existing))
            {
                Unregister(agentId);
            }

            var p = new Participant(agentId, store, positionProvider, faction ?? string.Empty);
            _participants.Add(p);
            _byId[agentId] = p;
        }

        public void Unregister(AgentId agentId)
        {
            if (!_byId.Remove(agentId)) return;
            for (int i = _participants.Count - 1; i >= 0; i--)
            {
                if (_participants[i].AgentId.Equals(agentId))
                {
                    _participants.RemoveAt(i);
                    break;
                }
            }
        }

        public bool TryGetPosition(AgentId agentId, out (float X, float Y, float Z) position)
        {
            if (_byId.TryGetValue(agentId, out var p))
            {
                position = p.PositionProvider();
                return true;
            }

            position = default;
            return false;
        }

        /// <summary>
        /// Broadcasts eligible beliefs and refutations from <paramref name="senderId"/> to matching peers.
        /// Set <paramref name="radius"/> &lt;= 0 for unlimited radio range within the matching faction.
        /// </summary>
        public int PropagateFrom(
            AgentId senderId,
            double nowSeconds,
            float radius = 12f,
            float confidenceRetention = 0.78f,
            int maxHops = 3,
            float minConfidence = 0.15f,
            bool sameFactionOnly = true)
        {
            if (!_byId.TryGetValue(senderId, out var sender)) return 0;

            var origin = sender.PositionProvider();
            float radiusSq = radius > 0f ? radius * radius : float.PositiveInfinity;
            int totalAdopted = 0;

            for (int i = 0; i < _participants.Count; i++)
            {
                var peer = _participants[i];
                if (peer.AgentId.Equals(senderId)) continue;
                if (sameFactionOnly && !string.Equals(sender.Faction, peer.Faction, StringComparison.Ordinal)) continue;

                if (!float.IsPositiveInfinity(radiusSq))
                {
                    var pos = peer.PositionProvider();
                    float dx = pos.X - origin.X;
                    float dy = pos.Y - origin.Y;
                    float dz = pos.Z - origin.Z;
                    if (dx * dx + dy * dy + dz * dz > radiusSq) continue;
                }

                _scratchEvents.Clear();
                int count = sender.Store.PropagateTo(
                    peer.Store,
                    nowSeconds,
                    confidenceRetention,
                    maxHops,
                    minConfidence,
                    eventLog: _scratchEvents);

                totalAdopted += count;
                for (int e = 0; e < _scratchEvents.Count; e++)
                {
                    BeliefPropagated?.Invoke(_scratchEvents[e]);
                }
            }

            return totalAdopted;
        }
    }
}
