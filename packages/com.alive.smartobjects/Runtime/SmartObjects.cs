#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;

namespace Alive.SmartObjects
{
    /// <summary>
    /// Open tag identifying a Smart Object affordance (e.g. "rest.bed", "craft.anvil", "cover.high", "guard.post").
    /// </summary>
    public readonly struct SmartTag : IEquatable<SmartTag>
    {
        public string Value { get; }
        public bool IsValid => !string.IsNullOrEmpty(Value);

        public SmartTag(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("SmartTag value must not be empty.", nameof(value));
            }

            Value = value;
        }

        public static implicit operator SmartTag(string value) => new SmartTag(value);
        public bool Equals(SmartTag other) => string.Equals(Value, other.Value, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is SmartTag other && Equals(other);
        public override int GetHashCode() => Value != null ? StringComparer.Ordinal.GetHashCode(Value) : 0;
        public override string ToString() => Value ?? string.Empty;
        public static bool operator ==(SmartTag left, SmartTag right) => left.Equals(right);
        public static bool operator !=(SmartTag left, SmartTag right) => !left.Equals(right);
    }

    public sealed class ReservationLease : IDisposable
    {
        private readonly Action<ReservationLease> _onRelease;
        private bool _released;

        public ISmartObjectSlot Slot { get; }
        public AgentId Holder { get; }
        public long LeaseId { get; }
        public bool IsActive => !_released;

        internal ReservationLease(ISmartObjectSlot slot, AgentId holder, long leaseId, Action<ReservationLease> onRelease)
        {
            Slot = slot;
            Holder = holder;
            LeaseId = leaseId;
            _onRelease = onRelease;
        }

        public void Release()
        {
            if (_released)
            {
                return;
            }

            _released = true;
            _onRelease(this);
        }

        public void Dispose() => Release();
    }

    /// <summary>
    /// World-owned interaction slot advertising its tags, reservation state, optional object-local Capabilities,
    /// and the ready-to-mount IActivityDefinition describing how any Agent interacts with it.
    /// </summary>
    public interface ISmartObjectSlot
    {
        string SlotId { get; }
        string ObjectId { get; }
        bool IsEnabled { get; }
        bool IsReserved { get; }
        AgentId ReservedBy { get; }
        IActivityDefinition InteractionActivity { get; }
        ICapabilityResolver? ExtraCapabilities { get; }

        bool HasTag(SmartTag tag);
        bool CanUse(AgentId agentId, IKnowledgeScope agentKnowledge);
        bool TryReserve(AgentId agentId, out ReservationLease lease);
    }

    public sealed class SmartObjectSlot : ISmartObjectSlot
    {
        private static long _globalLeaseSeq;
        private readonly HashSet<SmartTag> _tags;
        private readonly Func<AgentId, IKnowledgeScope, bool>? _predicate;
        private ReservationLease? _activeLease;

        public string SlotId { get; }
        public string ObjectId { get; }
        public bool IsEnabled { get; set; } = true;
        public bool IsReserved => _activeLease != null && _activeLease.IsActive;
        public AgentId ReservedBy => IsReserved ? _activeLease!.Holder : default;
        public IActivityDefinition InteractionActivity { get; }
        public ICapabilityResolver? ExtraCapabilities { get; }

        public SmartObjectSlot(
            string slotId,
            string objectId,
            IActivityDefinition interactionActivity,
            IEnumerable<SmartTag> tags,
            ICapabilityResolver? extraCapabilities = null,
            Func<AgentId, IKnowledgeScope, bool>? canUsePredicate = null)
        {
            if (string.IsNullOrWhiteSpace(slotId)) throw new ArgumentException("SlotId must not be empty.", nameof(slotId));
            if (string.IsNullOrWhiteSpace(objectId)) throw new ArgumentException("ObjectId must not be empty.", nameof(objectId));

            SlotId = slotId;
            ObjectId = objectId;
            InteractionActivity = interactionActivity ?? throw new ArgumentNullException(nameof(interactionActivity));
            _tags = new HashSet<SmartTag>(tags ?? throw new ArgumentNullException(nameof(tags)));
            ExtraCapabilities = extraCapabilities;
            _predicate = canUsePredicate;
        }

        public SmartObjectSlot(
            string slotId,
            string objectId,
            IActivityDefinition interactionActivity,
            SmartTag tag,
            ICapabilityResolver? extraCapabilities = null,
            Func<AgentId, IKnowledgeScope, bool>? canUsePredicate = null)
            : this(slotId, objectId, interactionActivity, new[] { tag }, extraCapabilities, canUsePredicate)
        {
        }

        public bool HasTag(SmartTag tag) => _tags.Contains(tag);

        public bool CanUse(AgentId agentId, IKnowledgeScope agentKnowledge)
            => IsEnabled && !IsReserved && (_predicate == null || _predicate(agentId, agentKnowledge));

        public bool TryReserve(AgentId agentId, out ReservationLease lease)
        {
            if (!IsEnabled || IsReserved)
            {
                lease = null!;
                return false;
            }

            long id = System.Threading.Interlocked.Increment(ref _globalLeaseSeq);
            lease = new ReservationLease(this, agentId, id, released =>
            {
                if (ReferenceEquals(_activeLease, released))
                {
                    _activeLease = null;
                }
            });

            _activeLease = lease;
            return true;
        }
    }

    /// <summary>
    /// Explicit world-level registry of Smart Object slots passed to Agents as a Capability (no global singleton).
    /// </summary>
    public interface ISmartObjectRegistry
    {
        int SlotCount { get; }
        void Register(ISmartObjectSlot slot);
        bool Unregister(ISmartObjectSlot slot);
        void FindMatchingSlots(SmartTag tag, AgentId agentId, IKnowledgeScope agentKnowledge, IList<ISmartObjectSlot> output);
        bool TryFindAndReserve(
            SmartTag tag,
            AgentId agentId,
            IKnowledgeScope agentKnowledge,
            out ReservationLease lease,
            Func<ISmartObjectSlot, float>? scorer = null);
    }

    public sealed class SmartObjectRegistry : ISmartObjectRegistry
    {
        private readonly List<ISmartObjectSlot> _slots = new List<ISmartObjectSlot>(32);

        public int SlotCount => _slots.Count;

        public void Register(ISmartObjectSlot slot)
        {
            if (slot == null) throw new ArgumentNullException(nameof(slot));
            if (!_slots.Contains(slot))
            {
                _slots.Add(slot);
            }
        }

        public bool Unregister(ISmartObjectSlot slot) => slot != null && _slots.Remove(slot);

        public void FindMatchingSlots(
            SmartTag tag,
            AgentId agentId,
            IKnowledgeScope agentKnowledge,
            IList<ISmartObjectSlot> output)
        {
            if (output == null) throw new ArgumentNullException(nameof(output));
            for (int i = 0; i < _slots.Count; i++)
            {
                var slot = _slots[i];
                if (slot.HasTag(tag) && slot.CanUse(agentId, agentKnowledge))
                {
                    output.Add(slot);
                }
            }
        }

        public bool TryFindAndReserve(
            SmartTag tag,
            AgentId agentId,
            IKnowledgeScope agentKnowledge,
            out ReservationLease lease,
            Func<ISmartObjectSlot, float>? scorer = null)
        {
            ISmartObjectSlot? best = null;
            float bestScore = float.NegativeInfinity;

            for (int i = 0; i < _slots.Count; i++)
            {
                var slot = _slots[i];
                if (!slot.HasTag(tag) || !slot.CanUse(agentId, agentKnowledge))
                {
                    continue;
                }

                if (scorer == null)
                {
                    best = slot;
                    break;
                }

                float score = scorer(slot);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = slot;
                }
            }

            if (best != null && best.TryReserve(agentId, out lease))
            {
                return true;
            }

            lease = null!;
            return false;
        }
    }

    public sealed class SmartObjectTracePayload : ITracePayload
    {
        public string EventKind { get; }
        public SmartTag Tag { get; }
        public string SlotId { get; }
        public string Detail { get; }

        public SmartObjectTracePayload(string eventKind, SmartTag tag, string slotId, string detail)
        {
            EventKind = eventKind;
            Tag = tag;
            SlotId = slotId;
            Detail = detail;
        }
    }

    /// <summary>
    /// Finds and reserves a free SmartObjectSlot by SmartTag, optionally runs an approach Activity,
    /// dynamically mounts the slot's InteractionActivity via IDynamicActivityHost, and guarantees
    /// ReservationLease release after SoftStop completion or immediately on ForceAbort/Dispose.
    /// </summary>
    public sealed class UseSmartObjectByTagDefinition : IActivityDefinition
    {
        public static readonly OutcomeTag NoAvailableSlotTag = new OutcomeTag("smartobjects.no_available_slot");
        public static readonly OutcomeTag MountFailedTag = new OutcomeTag("smartobjects.mount_failed");

        public NodeId Id { get; }
        public SmartTag Tag { get; }
        private readonly IActivityDefinition? _approachActivity;
        private readonly FactKey<ISmartObjectSlot>? _reservedSlotFact;
        private readonly Func<ISmartObjectSlot, float>? _slotScorer;

        public UseSmartObjectByTagDefinition(
            NodeId id,
            SmartTag tag,
            IActivityDefinition? approachActivity = null,
            FactKey<ISmartObjectSlot>? reservedSlotFact = null,
            Func<ISmartObjectSlot, float>? slotScorer = null)
        {
            if (!tag.IsValid) throw new ArgumentException("SmartTag must be valid.", nameof(tag));
            Id = id;
            Tag = tag;
            _approachActivity = approachActivity;
            _reservedSlotFact = reservedSlotFact;
            _slotScorer = slotScorer;
        }

        public IActivityInstance Bind(IBindContext context)
        {
            var registry = context.Capabilities.Require<ISmartObjectRegistry>();
            var approach = _approachActivity != null ? context.BindChild(_approachActivity) : null;
            var slotWriter = _reservedSlotFact != null ? context.Knowledge.BindWrite(_reservedSlotFact) : default;

            return new Instance(
                context.CurrentPath,
                Id,
                Tag,
                registry,
                context.Knowledge,
                context.DynamicHost,
                approach,
                slotWriter,
                _slotScorer);
        }

        private sealed class Instance : ActivityInstanceBase, IDiagnosticInspectable
        {
            private enum Stage : byte
            {
                None = 0,
                Approaching = 1,
                Interacting = 2
            }

            private readonly NodeId _mountSlotId;
            private readonly SmartTag _tag;
            private readonly ISmartObjectRegistry _registry;
            private readonly IKnowledgeScope _knowledge;
            private readonly IDynamicActivityHost _dynamicHost;
            private readonly IActivityInstance? _approach;
            private readonly FactWriter<ISmartObjectSlot> _reservedSlotWriter;
            private readonly Func<ISmartObjectSlot, float>? _slotScorer;

            private ReservationLease? _lease;
            private IActivityInstance? _mountedInteraction;
            private Stage _stage;

            public Instance(
                NodePath path,
                NodeId mountSlotId,
                SmartTag tag,
                ISmartObjectRegistry registry,
                IKnowledgeScope knowledge,
                IDynamicActivityHost dynamicHost,
                IActivityInstance? approach,
                FactWriter<ISmartObjectSlot> reservedSlotWriter,
                Func<ISmartObjectSlot, float>? slotScorer)
                : base(path)
            {
                _mountSlotId = mountSlotId;
                _tag = tag;
                _registry = registry;
                _knowledge = knowledge;
                _dynamicHost = dynamicHost;
                _approach = approach;
                _reservedSlotWriter = reservedSlotWriter;
                _slotScorer = slotScorer;
            }

            protected override ActivityStatus OnEnter(in TickContext tick)
            {
                CleanupReservationAndMount();

                if (!_registry.TryFindAndReserve(_tag, tick.AgentId, _knowledge, out var lease, _slotScorer))
                {
                    RecordTrace(in tick, "smartobjects.none_available", string.Empty, "no matching free slot");
                    return ActivityStatus.Failed(NoAvailableSlotTag);
                }

                _lease = lease;
                if (_reservedSlotWriter.IsBound)
                {
                    var slot = lease.Slot;
                    _reservedSlotWriter.Set(in slot);
                }

                RecordTrace(in tick, "smartobjects.reserved", lease.Slot.SlotId, $"lease#{lease.LeaseId}");

                if (_approach != null)
                {
                    _stage = Stage.Approaching;
                    var approachStatus = _approach.Enter(in tick);
                    if (approachStatus.IsActive || !approachStatus.Outcome.IsSucceeded)
                    {
                        return approachStatus;
                    }
                }

                return MountAndEnterInteraction(in tick);
            }

            protected override ActivityStatus OnTick(in TickContext tick)
            {
                if (_stage == Stage.Approaching && _approach != null)
                {
                    var status = _approach.Tick(in tick);
                    if (status.IsActive || !status.Outcome.IsSucceeded || Phase == ActivityPhase.Stopping)
                    {
                        return status;
                    }

                    return MountAndEnterInteraction(in tick);
                }

                if (_stage == Stage.Interacting && _mountedInteraction != null)
                {
                    return _mountedInteraction.Tick(in tick);
                }

                return ActivityStatus.Failed(MountFailedTag);
            }

            protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
            {
                if (_stage == Stage.Approaching && _approach != null)
                {
                    return _approach.RequestStop(in tick, reason);
                }

                if (_stage == Stage.Interacting && _mountedInteraction != null)
                {
                    // Keep ReservationLease held while mounted interaction plays out its Stopping exit (e.g. stand up from chair)!
                    return _mountedInteraction.RequestStop(in tick, reason);
                }

                return ActivityStatus.Stopped(reason);
            }

            protected override void OnExit(in TickContext tick, ActivityOutcome outcome)
            {
                string? releasedSlot = _lease?.Slot.SlotId;
                CleanupReservationAndMount();
                if (releasedSlot != null)
                {
                    RecordTrace(in tick, "smartobjects.released", releasedSlot, outcome.ToString());
                }
            }

            protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
            {
                string? abortedSlot = _lease?.Slot.SlotId;

                if (_stage == Stage.Approaching && _approach != null &&
                    (_approach.Phase == ActivityPhase.Running || _approach.Phase == ActivityPhase.Stopping))
                {
                    _approach.ForceAbort(in tick, reason);
                }

                if (_stage == Stage.Interacting && _mountedInteraction != null &&
                    (_mountedInteraction.Phase == ActivityPhase.Running || _mountedInteraction.Phase == ActivityPhase.Stopping))
                {
                    _mountedInteraction.ForceAbort(in tick, reason);
                }

                CleanupReservationAndMount();
                if (abortedSlot != null)
                {
                    RecordTrace(in tick, "smartobjects.aborted", abortedSlot, reason.ToString());
                }
            }

            protected override void OnDispose()
            {
                CleanupReservationAndMount();
                _approach?.Dispose();
            }

            public void WriteDiagnostics(IDiagnosticWriter writer)
            {
                writer.WriteField("Tag", _tag.Value);
                writer.WriteField("Stage", _stage.ToString());
                writer.WriteField("ReservedSlot", _lease != null ? _lease.Slot.SlotId : "<none>");
            }

            private ActivityStatus MountAndEnterInteraction(in TickContext tick)
            {
                if (_lease == null)
                {
                    return ActivityStatus.Failed(NoAvailableSlotTag);
                }

                var slot = _lease.Slot;
                try
                {
                    _mountedInteraction = _dynamicHost.Mount(
                        slot.InteractionActivity,
                        _mountSlotId,
                        localScopeOverride: null,
                        extraCapabilities: slot.ExtraCapabilities);
                }
                catch (Exception ex)
                {
                    RecordTrace(in tick, "smartobjects.mount_failed", slot.SlotId, ex.Message);
                    CleanupReservationAndMount();
                    return ActivityStatus.Failed(MountFailedTag);
                }

                _stage = Stage.Interacting;
                RecordTrace(in tick, "smartobjects.mounted", slot.SlotId, slot.InteractionActivity.Id.Value);

                var status = _mountedInteraction.Enter(in tick);
                if (status.IsCompleted)
                {
                    CleanupReservationAndMount();
                }

                return status;
            }

            private void CleanupReservationAndMount()
            {
                if (_mountedInteraction != null)
                {
                    _mountedInteraction.Dispose();
                    _mountedInteraction = null;
                }

                if (_lease != null)
                {
                    _lease.Release();
                    _lease = null;
                }

                if (_reservedSlotWriter.IsBound)
                {
                    _reservedSlotWriter.Clear();
                }

                _stage = Stage.None;
            }

            private void RecordTrace(in TickContext tick, string eventKind, string slotId, string detail)
            {
                if (tick.Trace is { IsEnabled: true } trace)
                {
                    trace.Record(new TraceRecord(
                        tick.AgentId,
                        tick.Time.TickIndex,
                        tick.Time.ElapsedSeconds,
                        Path,
                        new SmartObjectTracePayload(eventKind, _tag, slotId, detail)));
                }
            }
        }
    }

    // ==================== MULTI-SLOT COOPERATIVE SMART OBJECTS & SYNC BARRIER ====================

    /// <summary>
    /// Synchronization barrier enabling 2+ agents to meet at a multi-slot Smart Object
    /// (e.g. two-person conversation, buddy-boost over a wall, synchronized door breach, vehicle driver + gunner).
    /// </summary>
    public sealed class SmartObjectSyncBarrier
    {
        private readonly HashSet<AgentId> _arrived = new HashSet<AgentId>();
        public string BarrierId { get; }
        public int RequiredParticipants { get; }
        public int ArrivedCount => _arrived.Count;
        public bool IsReleased { get; private set; }
        public bool IsReady => !IsAborted && IsReleased;
        public bool IsAborted { get; private set; }

        public SmartObjectSyncBarrier(string barrierId, int requiredParticipants = 2)
        {
            BarrierId = string.IsNullOrWhiteSpace(barrierId) ? "sync_barrier" : barrierId;
            RequiredParticipants = Math.Max(1, requiredParticipants);
        }

        public bool MarkArrived(AgentId agentId)
        {
            if (IsAborted) return false;
            _arrived.Add(agentId);
            if (_arrived.Count >= RequiredParticipants)
            {
                IsReleased = true;
            }

            return IsReady;
        }

        public void MarkAborted(AgentId agentId)
        {
            _arrived.Remove(agentId);
            IsAborted = true;
            if (_arrived.Count == 0)
            {
                IsReleased = false;
            }
        }

        public void Leave(AgentId agentId)
        {
            _arrived.Remove(agentId);
            if (_arrived.Count == 0)
            {
                IsReleased = false;
                IsAborted = false;
            }
        }

        public void Reset()
        {
            _arrived.Clear();
            IsReleased = false;
            IsAborted = false;
        }
    }

    /// <summary>
    /// Groups multiple ISmartObjectSlots belonging to the same cooperative world object around a shared SmartObjectSyncBarrier.
    /// </summary>
    public sealed class SmartObjectGroup
    {
        public string GroupId { get; }
        public IReadOnlyList<ISmartObjectSlot> Slots { get; }
        public SmartObjectSyncBarrier Barrier { get; }

        public SmartObjectGroup(string groupId, IReadOnlyList<ISmartObjectSlot> slots, int? requiredParticipants = null)
        {
            GroupId = string.IsNullOrWhiteSpace(groupId) ? "group" : groupId;
            Slots = slots ?? throw new ArgumentNullException(nameof(slots));
            Barrier = new SmartObjectSyncBarrier(GroupId, requiredParticipants ?? Math.Max(1, slots.Count));
        }

        public void RegisterAll(ISmartObjectRegistry registry)
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            for (int i = 0; i < Slots.Count; i++) registry.Register(Slots[i]);
        }
    }

    /// <summary>
    /// Decorator Activity used inside a cooperative SmartObjectSlot's InteractionActivity:
    /// waits at the shared SmartObjectSyncBarrier until all partners arrive (with optional timeout),
    /// then synchronously launches the partner's activity — cleanly aborting the barrier on ForceAbort!
    /// </summary>
    public sealed class CooperativeSyncActivityDefinition : IActivityDefinition
    {
        public static readonly OutcomeTag PartnerAbortedTag = new OutcomeTag("smartobjects.coop_aborted");
        public static readonly OutcomeTag WaitTimedOutTag = new OutcomeTag("smartobjects.coop_timeout");

        public NodeId Id { get; }
        private readonly SmartObjectSyncBarrier _barrier;
        private readonly IActivityDefinition _syncedActivity;
        private readonly double _waitTimeoutSeconds;

        public CooperativeSyncActivityDefinition(
            NodeId id,
            SmartObjectSyncBarrier barrier,
            IActivityDefinition syncedActivity,
            double waitTimeoutSeconds = 10.0)
        {
            Id = id;
            _barrier = barrier ?? throw new ArgumentNullException(nameof(barrier));
            _syncedActivity = syncedActivity ?? throw new ArgumentNullException(nameof(syncedActivity));
            _waitTimeoutSeconds = Math.Max(0.0, waitTimeoutSeconds);
        }

        public IActivityInstance Bind(IBindContext context)
            => new Inst(context.CurrentPath, _barrier, context.BindChild(_syncedActivity), _waitTimeoutSeconds);

        private sealed class Inst : ActivityInstanceBase, IActivityHierarchy
        {
            private readonly SmartObjectSyncBarrier _barrier;
            private readonly IActivityInstance _inner;
            private readonly double _timeout;
            private double _enteredAt;
            private bool _joined;
            private bool _startedInner;
            private AgentId _agentId;

            public int ChildCount => 1;
            public IActivityInstance GetChild(int index) => _inner;

            public Inst(NodePath p, SmartObjectSyncBarrier barrier, IActivityInstance inner, double timeout) : base(p)
                => (_barrier, _inner, _timeout) = (barrier, inner, timeout);

            protected override ActivityStatus OnEnter(in TickContext tick)
            {
                _agentId = tick.AgentId;
                _enteredAt = tick.Time.ElapsedSeconds;
                _startedInner = false;
                _joined = true;
                _barrier.MarkArrived(_agentId);
                return Step(in tick);
            }

            protected override ActivityStatus OnTick(in TickContext tick) => Step(in tick);

            protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
            {
                if (_startedInner && _inner.Phase is ActivityPhase.Running or ActivityPhase.Stopping)
                {
                    return _inner.RequestStop(in tick, reason);
                }

                if (_joined) { _barrier.MarkAborted(_agentId); _joined = false; }
                return ActivityStatus.Stopped(reason);
            }

            protected override void OnExit(in TickContext tick, ActivityOutcome outcome)
            {
                if (_joined)
                {
                    _barrier.Leave(_agentId);
                    _joined = false;
                }
            }

            protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
            {
                if (_startedInner && _inner.Phase is ActivityPhase.Running or ActivityPhase.Stopping)
                {
                    _inner.ForceAbort(in tick, reason);
                }

                if (_joined)
                {
                    _barrier.MarkAborted(_agentId);
                    _joined = false;
                }
            }

            protected override void OnDispose()
            {
                if (_joined) { _barrier.Leave(_agentId); _joined = false; }
                _inner.Dispose();
            }

            private ActivityStatus Step(in TickContext tick)
            {
                if (_startedInner)
                {
                    if (_barrier.IsAborted)
                    {
                        if (_inner.Phase is ActivityPhase.Running or ActivityPhase.Stopping)
                        {
                            _inner.ForceAbort(in tick, PartnerAbortedTag);
                        }

                        return ActivityStatus.Failed(PartnerAbortedTag);
                    }

                    return _inner.Tick(in tick);
                }

                if (_barrier.IsAborted)
                {
                    return ActivityStatus.Failed(PartnerAbortedTag);
                }

                if (_barrier.IsReady)
                {
                    _startedInner = true;
                    return _inner.Enter(in tick);
                }

                if (_timeout > 0.0 && (tick.Time.ElapsedSeconds - _enteredAt) >= _timeout)
                {
                    _barrier.MarkAborted(_agentId);
                    _joined = false;
                    return ActivityStatus.Failed(WaitTimedOutTag);
                }

                return ActivityStatus.Running;
            }
        }
    }

    public sealed class SmartObjectsModule : IAliveModule
    {
        public string ModuleId => "com.alive.smartobjects";

        public void Register(IAliveCatalogBuilder builder)
        {
            builder.RegisterType<UseSmartObjectByTagDefinition>("alive.smartobjects.use_by_tag", "Use Smart Object By Tag");
        }
    }
}
