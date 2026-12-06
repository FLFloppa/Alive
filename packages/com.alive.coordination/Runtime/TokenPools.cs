#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;

namespace Alive.Coordination
{
    /// <summary>
    /// Open typed identifier for a tactical token pool (e.g. "combat.melee", "combat.flank", "combat.grenade").
    /// </summary>
    public readonly struct TokenKey : IEquatable<TokenKey>
    {
        public string Value { get; }
        public bool IsValid => !string.IsNullOrEmpty(Value);

        public TokenKey(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("TokenKey value must not be empty.", nameof(value));
            }

            Value = value;
        }

        public static implicit operator TokenKey(string value) => new TokenKey(value);
        public bool Equals(TokenKey other) => string.Equals(Value, other.Value, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is TokenKey other && Equals(other);
        public override int GetHashCode() => Value != null ? StringComparer.Ordinal.GetHashCode(Value) : 0;
        public override string ToString() => Value ?? string.Empty;
        public static bool operator ==(TokenKey left, TokenKey right) => left.Equals(right);
        public static bool operator !=(TokenKey left, TokenKey right) => !left.Equals(right);
    }

    /// <summary>
    /// Open identifier for a squad/group role (e.g. "pointman", "flanker", "suppressor", "medic").
    /// Alive never imposes a closed SquadRole enum.
    /// </summary>
    public readonly struct RoleKey : IEquatable<RoleKey>
    {
        public static readonly RoleKey None = default;

        public string Value { get; }
        public bool IsValid => !string.IsNullOrEmpty(Value);

        public RoleKey(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("RoleKey value must not be empty.", nameof(value));
            }

            Value = value;
        }

        public static implicit operator RoleKey(string value) => new RoleKey(value);
        public bool Equals(RoleKey other) => string.Equals(Value, other.Value, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is RoleKey other && Equals(other);
        public override int GetHashCode() => Value != null ? StringComparer.Ordinal.GetHashCode(Value) : 0;
        public override string ToString() => Value ?? string.Empty;
        public static bool operator ==(RoleKey left, RoleKey right) => left.Equals(right);
        public static bool operator !=(RoleKey left, RoleKey right) => !left.Equals(right);
    }

    /// <summary>
    /// Exclusive lease on a tactical token with priority and optional preemption revocation.
    /// Idempotently releases the token back to its pool on Dispose/Release.
    /// </summary>
    public sealed class TokenLease : IDisposable
    {
        private readonly Action<TokenLease, double?, bool> _onRelease;
        private bool _released;

        public TokenKey Key { get; }
        public AgentId Holder { get; }
        public long LeaseId { get; }
        public float Priority { get; }
        public double AcquiredAtSeconds { get; }
        public double? ExpiresAtSeconds { get; }
        public bool IsRevoked { get; private set; }
        public bool IsActive => !_released && !IsRevoked;

        public event Action<TokenLease>? Revoked;

        internal TokenLease(
            TokenKey key,
            AgentId holder,
            long leaseId,
            float priority,
            double acquiredAtSeconds,
            double? expiresAtSeconds,
            Action<TokenLease, double?, bool> onRelease)
        {
            Key = key;
            Holder = holder;
            LeaseId = leaseId;
            Priority = priority;
            AcquiredAtSeconds = acquiredAtSeconds;
            ExpiresAtSeconds = expiresAtSeconds;
            _onRelease = onRelease;
        }

        public void Release(double? releasedAtSeconds = null)
        {
            if (_released) return;
            _released = true;
            _onRelease(this, releasedAtSeconds, false);
        }

        internal void Revoke(double? revokedAtSeconds = null)
        {
            if (_released) return;
            _released = true;
            IsRevoked = true;
            _onRelease(this, revokedAtSeconds, true);
            Revoked?.Invoke(this);
        }

        public void Dispose() => Release(null);
    }

    /// <summary>
    /// Capability interface for tactical token pools shared across a squad, faction, or encounter director.
    /// Supports both FIFO and priority-preemptable token bidding.
    /// </summary>
    public interface ITokenPoolSet
    {
        bool TryAcquire(
            TokenKey key,
            AgentId holder,
            double nowSeconds,
            out TokenLease lease,
            double? maxHoldSeconds = null,
            float priority = 0f,
            bool allowPreemption = false);

        int GetCapacity(TokenKey key);
        int GetActiveCount(TokenKey key, double nowSeconds);
        int GetAvailableCount(TokenKey key, double nowSeconds);
        bool IsOnCooldown(TokenKey key, double nowSeconds);
        void ReleaseAllFor(AgentId holder, double? nowSeconds = null);
    }

    /// <summary>
    /// Standard tactical token pool set with capacity limits, pool cooldowns, and automatic expiry cleanup.
    /// </summary>
    public sealed class TokenPoolSet : ITokenPoolSet
    {
        private readonly Dictionary<TokenKey, Pool> _pools = new Dictionary<TokenKey, Pool>();
        private long _nextLeaseId;

        public TokenPoolSet Add(TokenKey key, int capacity, double cooldownSeconds = 0.0)
        {
            if (!key.IsValid) throw new ArgumentException("TokenKey must be valid.", nameof(key));
            if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
            if (cooldownSeconds < 0.0) throw new ArgumentOutOfRangeException(nameof(cooldownSeconds));

            _pools[key] = new Pool(key, capacity, cooldownSeconds);
            return this;
        }

        public bool TryAcquire(
            TokenKey key,
            AgentId holder,
            double nowSeconds,
            out TokenLease lease,
            double? maxHoldSeconds = null,
            float priority = 0f,
            bool allowPreemption = false)
        {
            if (!_pools.TryGetValue(key, out var pool))
            {
                lease = null!;
                return false;
            }

            pool.PurgeExpired(nowSeconds);

            if (nowSeconds < pool.CooldownUntilSeconds)
            {
                lease = null!;
                return false;
            }

            if (pool.ActiveLeases.Count >= pool.Capacity)
            {
                if (!allowPreemption)
                {
                    lease = null!;
                    return false;
                }

                // Find lowest-priority active lease strictly outranked by this bidder
                TokenLease? victim = null;
                for (int i = 0; i < pool.ActiveLeases.Count; i++)
                {
                    var cur = pool.ActiveLeases[i];
                    if (cur.Holder == holder) continue;
                    if (cur.Priority < priority && (victim == null || cur.Priority < victim.Priority))
                    {
                        victim = cur;
                    }
                }

                if (victim == null)
                {
                    lease = null!;
                    return false;
                }

                victim.Revoke(nowSeconds);
            }

            double? expiresAt = maxHoldSeconds.HasValue && maxHoldSeconds.Value > 0.0
                ? nowSeconds + maxHoldSeconds.Value
                : (double?)null;

            long id = ++_nextLeaseId;
            lease = new TokenLease(key, holder, id, priority, nowSeconds, expiresAt, (releasedLease, releasedAt, wasPreempted) =>
            {
                pool.Release(releasedLease, releasedAt, applyCooldown: !wasPreempted);
            });

            pool.ActiveLeases.Add(lease);
            pool.LastKnownTime = nowSeconds;
            return true;
        }

        public int GetCapacity(TokenKey key) => _pools.TryGetValue(key, out var pool) ? pool.Capacity : 0;

        public int GetActiveCount(TokenKey key, double nowSeconds)
        {
            if (!_pools.TryGetValue(key, out var pool)) return 0;
            pool.PurgeExpired(nowSeconds);
            return pool.ActiveLeases.Count;
        }

        public int GetAvailableCount(TokenKey key, double nowSeconds)
        {
            if (!_pools.TryGetValue(key, out var pool)) return 0;
            pool.PurgeExpired(nowSeconds);
            if (nowSeconds < pool.CooldownUntilSeconds) return 0;
            return Math.Max(0, pool.Capacity - pool.ActiveLeases.Count);
        }

        public bool IsOnCooldown(TokenKey key, double nowSeconds)
        {
            if (!_pools.TryGetValue(key, out var pool)) return false;
            pool.PurgeExpired(nowSeconds);
            return nowSeconds < pool.CooldownUntilSeconds;
        }

        public void ReleaseAllFor(AgentId holder, double? nowSeconds = null)
        {
            foreach (var pool in _pools.Values)
            {
                for (int i = pool.ActiveLeases.Count - 1; i >= 0; i--)
                {
                    if (pool.ActiveLeases[i].Holder == holder)
                    {
                        pool.ActiveLeases[i].Release(nowSeconds);
                    }
                }
            }
        }

        private sealed class Pool
        {
            public readonly TokenKey Key;
            public readonly int Capacity;
            public readonly double CooldownSeconds;
            public readonly List<TokenLease> ActiveLeases = new List<TokenLease>(4);
            public double CooldownUntilSeconds;
            public double LastKnownTime;

            public Pool(TokenKey key, int capacity, double cooldownSeconds)
            {
                Key = key;
                Capacity = capacity;
                CooldownSeconds = cooldownSeconds;
            }

            public void PurgeExpired(double nowSeconds)
            {
                LastKnownTime = Math.Max(LastKnownTime, nowSeconds);
                for (int i = ActiveLeases.Count - 1; i >= 0; i--)
                {
                    var l = ActiveLeases[i];
                    if (l.ExpiresAtSeconds.HasValue && nowSeconds >= l.ExpiresAtSeconds.Value)
                    {
                        l.Release(nowSeconds);
                    }
                }
            }

            public void Release(TokenLease lease, double? releasedAtSeconds, bool applyCooldown = true)
            {
                if (ActiveLeases.Remove(lease) && applyCooldown && CooldownSeconds > 0.0)
                {
                    double t = releasedAtSeconds ?? LastKnownTime;
                    CooldownUntilSeconds = Math.Max(CooldownUntilSeconds, t + CooldownSeconds);
                }
            }
        }
    }

    public sealed class TokenTracePayload : ITracePayload
    {
        public string EventKind { get; }
        public TokenKey TokenKey { get; }
        public string Detail { get; }

        public TokenTracePayload(string eventKind, TokenKey tokenKey, string detail)
        {
            EventKind = eventKind;
            TokenKey = tokenKey;
            Detail = detail;
        }
    }

    /// <summary>
    /// Activity decorator that acquires a tactical TokenLease from ITokenPoolSet before running its child.
    /// Guarantees immediate lease release on completion, Soft Stop finish, Force Abort (e.g. death), or Dispose.
    /// </summary>
    public sealed class AcquireTokenScopeDefinition : IActivityDefinition
    {
        public static readonly OutcomeTag TokenUnavailableTag = new OutcomeTag("coordination.token_unavailable");
        public static readonly OutcomeTag TokenRevokedTag = new OutcomeTag("coordination.token_revoked");

        public NodeId Id { get; }
        public TokenKey TokenKey { get; }
        public double? MaxHoldSeconds { get; }
        public float Priority { get; }
        public bool AllowPreemption { get; }
        private readonly IActivityDefinition _child;

        public AcquireTokenScopeDefinition(
            NodeId id,
            TokenKey tokenKey,
            IActivityDefinition child,
            double? maxHoldSeconds = null,
            float priority = 0f,
            bool allowPreemption = false)
        {
            if (!tokenKey.IsValid) throw new ArgumentException("TokenKey must be valid.", nameof(tokenKey));
            Id = id;
            TokenKey = tokenKey;
            _child = child ?? throw new ArgumentNullException(nameof(child));
            MaxHoldSeconds = maxHoldSeconds;
            Priority = priority;
            AllowPreemption = allowPreemption;
        }

        public IActivityInstance Bind(IBindContext context)
        {
            var pools = context.Capabilities.Require<ITokenPoolSet>();
            var child = context.BindChild(_child);
            return new Instance(context.CurrentPath, pools, TokenKey, MaxHoldSeconds, Priority, AllowPreemption, child);
        }

        private sealed class Instance : ActivityInstanceBase, IActivityHierarchy, IDiagnosticInspectable
        {
            private readonly ITokenPoolSet _pools;
            private readonly TokenKey _tokenKey;
            private readonly double? _maxHoldSeconds;
            private readonly float _priority;
            private readonly bool _allowPreemption;
            private readonly IActivityInstance _child;
            private TokenLease? _lease;

            public int ChildCount => 1;
            public IActivityInstance GetChild(int index) => index == 0 ? _child : throw new ArgumentOutOfRangeException(nameof(index));

            public Instance(
                NodePath path,
                ITokenPoolSet pools,
                TokenKey tokenKey,
                double? maxHoldSeconds,
                float priority,
                bool allowPreemption,
                IActivityInstance child)
                : base(path)
            {
                _pools = pools;
                _tokenKey = tokenKey;
                _maxHoldSeconds = maxHoldSeconds;
                _priority = priority;
                _allowPreemption = allowPreemption;
                _child = child;
            }

            protected override ActivityStatus OnEnter(in TickContext tick)
            {
                ReleaseLease(tick.Time.ElapsedSeconds);

                if (!_pools.TryAcquire(_tokenKey, tick.AgentId, tick.Time.ElapsedSeconds, out var lease, _maxHoldSeconds, _priority, _allowPreemption))
                {
                    RecordTrace(in tick, "coordination.token_denied", "unavailable");
                    return ActivityStatus.Failed(TokenUnavailableTag);
                }

                _lease = lease;
                RecordTrace(in tick, "coordination.token_acquired", $"lease#{lease.LeaseId} prio={_priority:0.#}");

                return _child.Enter(in tick);
            }

            protected override ActivityStatus OnTick(in TickContext tick)
            {
                if (_lease != null && _lease.IsRevoked)
                {
                    RecordTrace(in tick, "coordination.token_revoked", $"lease#{_lease.LeaseId}");
                    _lease = null;
                    if (_child.Phase is ActivityPhase.Running or ActivityPhase.Stopping)
                    {
                        var stop = _child.RequestStop(in tick, TokenRevokedTag);
                        if (stop.IsActive) return stop;
                    }

                    return ActivityStatus.Stopped(TokenRevokedTag);
                }

                return _child.Tick(in tick);
            }

            protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
                // Keep lease held while child finishes its Stopping commit window!
                => _child.RequestStop(in tick, reason);

            protected override void OnExit(in TickContext tick, ActivityOutcome outcome)
            {
                if (ReleaseLease(tick.Time.ElapsedSeconds))
                {
                    RecordTrace(in tick, "coordination.token_released", outcome.ToString());
                }
            }

            protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
            {
                _child.ForceAbort(in tick, reason);
                if (ReleaseLease(tick.Time.ElapsedSeconds))
                {
                    RecordTrace(in tick, "coordination.token_aborted", reason.ToString());
                }
            }

            protected override void OnDispose()
            {
                ReleaseLease(null);
                _child.Dispose();
            }

            public void WriteDiagnostics(IDiagnosticWriter writer)
            {
                writer.WriteField("TokenKey", _tokenKey.Value);
                writer.WriteField("HoldingLease", (_lease != null && _lease.IsActive).ToString());
            }

            private bool ReleaseLease(double? nowSeconds)
            {
                if (_lease != null)
                {
                    _lease.Release(nowSeconds);
                    _lease = null;
                    return true;
                }

                return false;
            }

            private void RecordTrace(in TickContext tick, string eventKind, string detail)
            {
                if (tick.Trace is { IsEnabled: true } trace)
                {
                    trace.Record(new TraceRecord(
                        tick.AgentId,
                        tick.Time.TickIndex,
                        tick.Time.ElapsedSeconds,
                        Path,
                        new TokenTracePayload(eventKind, _tokenKey, detail)));
                }
            }
        }
    }
}
