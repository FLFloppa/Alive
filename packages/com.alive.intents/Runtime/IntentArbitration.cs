#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;

namespace Alive.Intents
{
    public interface IChannelKey
    {
        string Id { get; }
        Type IntentType { get; }
    }

    /// <summary>
    /// Open typed channel identifier (e.g. "humanoid.locomotion", "ship.turret_port", "npc.speech").
    /// Alive never hardcodes a closed BodyChannel enum.
    /// </summary>
    public sealed class ChannelKey<TIntent> : IChannelKey, IEquatable<ChannelKey<TIntent>>
    {
        public string Id { get; }
        public Type IntentType => typeof(TIntent);

        public ChannelKey(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new ArgumentException("ChannelKey id must not be empty.", nameof(id));
            }

            Id = id;
        }

        public bool Equals(ChannelKey<TIntent>? other)
            => other != null && string.Equals(Id, other.Id, StringComparison.Ordinal);

        public override bool Equals(object? obj) => obj is ChannelKey<TIntent> other && Equals(other);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Id);
        public override string ToString() => $"{Id}<{typeof(TIntent).Name}>";
    }

    public readonly struct IntentSubmission<TIntent>
    {
        public TIntent Payload { get; }
        public float Priority { get; }
        public float Weight { get; }
        public NodePath Source { get; }
        public bool RequestExclusiveLease { get; }

        public IntentSubmission(
            TIntent payload,
            float priority,
            NodePath source,
            float weight = 1f,
            bool requestExclusiveLease = false)
        {
            Payload = payload;
            Priority = priority;
            Weight = weight;
            Source = source;
            RequestExclusiveLease = requestExclusiveLease;
        }
    }

    public interface IArbitrationPolicy<TIntent>
    {
        bool TryResolve(
            ReadOnlySpan<IntentSubmission<TIntent>> submissions,
            in SimulationTime time,
            out TIntent resolved,
            out NodePath winnerSource);
    }

    public interface IIntentBlender<TIntent>
    {
        TIntent Blend(ReadOnlySpan<IntentSubmission<TIntent>> submissions);
    }

    public interface IChannelActuator<TIntent>
    {
        void Apply(in TIntent intent, in SimulationTime time);
        void OnIdle(in SimulationTime time);
    }

    /// <summary>
    /// Capability registered on an Agent to let activities bind zero-allocation typed channel writers,
    /// inspect the last arbitration winner, or temporarily push runtime actuator overrides (e.g. mounting a vehicle).
    /// </summary>
    public interface IIntentSubmissionBus
    {
        IntentChannelWriter<TIntent> BindChannel<TIntent>(ChannelKey<TIntent> key);
        bool TryGetLastWinner<TIntent>(ChannelKey<TIntent> key, out NodePath winnerSource, out long resolvedTickIndex);
        IDisposable PushActuatorOverride<TIntent>(ChannelKey<TIntent> key, IChannelActuator<TIntent> actuator);
    }

    public readonly struct IntentChannelWriter<TIntent>
    {
        private readonly IIntentSink<TIntent>? _sink;

        public bool IsBound => _sink != null;

        internal IntentChannelWriter(IIntentSink<TIntent> sink) => _sink = sink;

        public void Submit(
            in TIntent payload,
            float priority,
            NodePath source,
            float weight = 1f,
            bool requestExclusiveLease = false)
        {
            if (_sink == null)
            {
                throw new InvalidOperationException("IntentChannelWriter is not bound.");
            }

            _sink.Submit(new IntentSubmission<TIntent>(payload, priority, source, weight, requestExclusiveLease));
        }
    }

    internal interface IIntentSink<TIntent>
    {
        void Submit(in IntentSubmission<TIntent> submission);
    }

    public sealed class IntentArbitrationTracePayload : ITracePayload
    {
        public string EventKind => "intents.resolved";
        public string ChannelId { get; }
        public NodePath WinnerSource { get; }
        public int SubmissionCount { get; }

        public IntentArbitrationTracePayload(string channelId, NodePath winnerSource, int submissionCount)
        {
            ChannelId = channelId;
            WinnerSource = winnerSource;
            SubmissionCount = submissionCount;
        }
    }

    // --- Built-in replaceable arbitration policies ---

    public sealed class HighestPriorityPolicy<TIntent> : IArbitrationPolicy<TIntent>
    {
        public bool TryResolve(
            ReadOnlySpan<IntentSubmission<TIntent>> submissions,
            in SimulationTime time,
            out TIntent resolved,
            out NodePath winnerSource)
        {
            if (submissions.Length == 0)
            {
                resolved = default!;
                winnerSource = default;
                return false;
            }

            int best = 0;
            for (int i = 1; i < submissions.Length; i++)
            {
                if (submissions[i].Priority > submissions[best].Priority)
                {
                    best = i;
                }
            }

            resolved = submissions[best].Payload;
            winnerSource = submissions[best].Source;
            return true;
        }
    }

    public sealed class WeightedBlendPolicy<TIntent> : IArbitrationPolicy<TIntent>
    {
        private readonly IIntentBlender<TIntent> _blender;

        public WeightedBlendPolicy(IIntentBlender<TIntent> blender)
            => _blender = blender ?? throw new ArgumentNullException(nameof(blender));

        public bool TryResolve(
            ReadOnlySpan<IntentSubmission<TIntent>> submissions,
            in SimulationTime time,
            out TIntent resolved,
            out NodePath winnerSource)
        {
            if (submissions.Length == 0)
            {
                resolved = default!;
                winnerSource = default;
                return false;
            }

            resolved = _blender.Blend(submissions);
            int top = 0;
            for (int i = 1; i < submissions.Length; i++)
            {
                if (submissions[i].Weight > submissions[top].Weight)
                {
                    top = i;
                }
            }

            winnerSource = submissions[top].Source;
            return true;
        }
    }

    /// <summary>
    /// Holds an exclusive lease for whichever source sets RequestExclusiveLease=true
    /// as long as that source keeps submitting; releases immediately when the source stops or is ForceAborted.
    /// Falls back to HighestPriority when no lease is held.
    /// </summary>
    public sealed class ExclusiveLeaseOrPriorityPolicy<TIntent> : IArbitrationPolicy<TIntent>
    {
        private NodePath _leaseHolder;
        private bool _hasLease;

        public bool TryResolve(
            ReadOnlySpan<IntentSubmission<TIntent>> submissions,
            in SimulationTime time,
            out TIntent resolved,
            out NodePath winnerSource)
        {
            if (submissions.Length == 0)
            {
                _hasLease = false;
                _leaseHolder = default;
                resolved = default!;
                winnerSource = default;
                return false;
            }

            // If a lease is currently held and the holder is still requesting it, keep holding (unless outranked by higher-priority lease).
            int activeLeaseIndex = -1;
            int highestNewLeaseIndex = -1;
            int highestPriorityIndex = 0;

            for (int i = 0; i < submissions.Length; i++)
            {
                ref readonly var s = ref submissions[i];
                if (s.Priority > submissions[highestPriorityIndex].Priority)
                {
                    highestPriorityIndex = i;
                }

                if (s.RequestExclusiveLease)
                {
                    if (_hasLease && s.Source.Equals(_leaseHolder))
                    {
                        activeLeaseIndex = i;
                    }

                    if (highestNewLeaseIndex < 0 || s.Priority > submissions[highestNewLeaseIndex].Priority)
                    {
                        highestNewLeaseIndex = i;
                    }
                }
            }

            if (activeLeaseIndex >= 0)
            {
                // Allow a strictly higher-priority exclusive lease (e.g. emergency grenade dive) to override an existing lease.
                if (highestNewLeaseIndex >= 0 &&
                    submissions[highestNewLeaseIndex].Priority > submissions[activeLeaseIndex].Priority)
                {
                    _leaseHolder = submissions[highestNewLeaseIndex].Source;
                    _hasLease = true;
                    resolved = submissions[highestNewLeaseIndex].Payload;
                    winnerSource = _leaseHolder;
                    return true;
                }

                resolved = submissions[activeLeaseIndex].Payload;
                winnerSource = submissions[activeLeaseIndex].Source;
                return true;
            }

            if (highestNewLeaseIndex >= 0)
            {
                _leaseHolder = submissions[highestNewLeaseIndex].Source;
                _hasLease = true;
                resolved = submissions[highestNewLeaseIndex].Payload;
                winnerSource = _leaseHolder;
                return true;
            }

            _hasLease = false;
            _leaseHolder = default;
            resolved = submissions[highestPriorityIndex].Payload;
            winnerSource = submissions[highestPriorityIndex].Source;
            return true;
        }
    }

    /// <summary>
    /// FIFO queue arbitration (ideal for speech lines or sequential emotes that must not cut each other off).
    /// </summary>
    public sealed class QueueArbitrationPolicy<TIntent> : IArbitrationPolicy<TIntent>
    {
        private readonly Queue<IntentSubmission<TIntent>> _queue = new Queue<IntentSubmission<TIntent>>();
        private readonly Func<TIntent, double> _durationSelector;
        private bool _hasCurrent;
        private IntentSubmission<TIntent> _current;
        private double _currentEndsAtSeconds;

        public QueueArbitrationPolicy(Func<TIntent, double> durationSelector)
            => _durationSelector = durationSelector ?? throw new ArgumentNullException(nameof(durationSelector));

        public int QueuedCount => _queue.Count + (_hasCurrent ? 1 : 0);

        public void CompleteCurrentEarly() => _hasCurrent = false;

        public bool TryResolve(
            ReadOnlySpan<IntentSubmission<TIntent>> submissions,
            in SimulationTime time,
            out TIntent resolved,
            out NodePath winnerSource)
        {
            for (int i = 0; i < submissions.Length; i++)
            {
                _queue.Enqueue(submissions[i]);
            }

            if (_hasCurrent && time.ElapsedSeconds >= _currentEndsAtSeconds)
            {
                _hasCurrent = false;
            }

            if (!_hasCurrent && _queue.Count > 0)
            {
                _current = _queue.Dequeue();
                _hasCurrent = true;
                _currentEndsAtSeconds = time.ElapsedSeconds + Math.Max(0.0, _durationSelector(_current.Payload));
            }

            if (_hasCurrent)
            {
                resolved = _current.Payload;
                winnerSource = _current.Source;
                return true;
            }

            resolved = default!;
            winnerSource = default;
            return false;
        }
    }

    /// <summary>
    /// Coordinates all open channels on an Agent. Attaches to AgentRuntime as both
    /// an IIntentSubmissionBus Capability and an IPostStepHook.
    /// </summary>
    public sealed class IntentArbitrator : IIntentSubmissionBus, IPostStepHook
    {
        private readonly Dictionary<string, IChannelRuntime> _byId;
        private readonly IChannelRuntime[] _channels;

        internal IntentArbitrator(Dictionary<string, IChannelRuntime> byId, IChannelRuntime[] channels)
        {
            _byId = byId;
            _channels = channels;
        }

        public IntentChannelWriter<TIntent> BindChannel<TIntent>(ChannelKey<TIntent> key)
        {
            return new IntentChannelWriter<TIntent>(ResolveTypedChannel(key));
        }

        public bool TryGetLastWinner<TIntent>(ChannelKey<TIntent> key, out NodePath winnerSource, out long resolvedTickIndex)
        {
            var rt = ResolveTypedChannel(key);
            return rt.TryGetLastWinner(out winnerSource, out resolvedTickIndex);
        }

        /// <summary>
        /// Temporarily redirects a channel's actuator at runtime (e.g. soldier enters a vehicle or mech loses an arm)
        /// and restores the previous actuator automatically when the returned handle is disposed!
        /// </summary>
        public IDisposable PushActuatorOverride<TIntent>(ChannelKey<TIntent> key, IChannelActuator<TIntent> actuator)
        {
            if (actuator == null) throw new ArgumentNullException(nameof(actuator));
            var rt = ResolveTypedChannel(key);
            return rt.PushActuator(actuator);
        }

        private ChannelRuntime<TIntent> ResolveTypedChannel<TIntent>(ChannelKey<TIntent> key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));

            if (!_byId.TryGetValue(key.Id, out var raw))
            {
                throw new InvalidOperationException(
                    $"Intent channel '{key.Id}' is not registered in this IntentArbitrator.");
            }

            if (raw is ChannelRuntime<TIntent> typed)
            {
                return typed;
            }

            throw new InvalidOperationException(
                $"Intent channel '{key.Id}' type mismatch: registered '{raw.IntentType.FullName}', requested '{typeof(TIntent).FullName}'.");
        }

        public void OnAfterStep(in TickContext tick, ActivityStatus rootStatus)
        {
            Flush(in tick);
        }

        public void Flush(in TickContext tick)
        {
            for (int i = 0; i < _channels.Length; i++)
            {
                _channels[i].ResolveAndClear(in tick);
            }
        }

        public void AttachTo(AgentBuildOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            options.WithCapability<IIntentSubmissionBus>(this);
            options.WithPostStepHook(this);
        }

        internal interface IChannelRuntime
        {
            Type IntentType { get; }
            void ResolveAndClear(in TickContext tick);
        }

        internal sealed class ChannelRuntime<TIntent> : IChannelRuntime, IIntentSink<TIntent>
        {
            private readonly ChannelKey<TIntent> _key;
            private readonly IArbitrationPolicy<TIntent> _policy;
            private readonly List<IChannelActuator<TIntent>> _actuatorStack = new List<IChannelActuator<TIntent>>(2);
            private IntentSubmission<TIntent>[] _buffer;
            private int _count;
            private bool _hasLastWinner;
            private NodePath _lastWinnerSource;
            private long _lastResolvedTickIndex = -1;

            public Type IntentType => typeof(TIntent);

            public ChannelRuntime(
                ChannelKey<TIntent> key,
                IArbitrationPolicy<TIntent> policy,
                IChannelActuator<TIntent> actuator,
                int initialCapacity = 4)
            {
                _key = key;
                _policy = policy;
                _actuatorStack.Add(actuator);
                _buffer = new IntentSubmission<TIntent>[Math.Max(1, initialCapacity)];
            }

            public IDisposable PushActuator(IChannelActuator<TIntent> actuator)
            {
                _actuatorStack.Add(actuator);
                return new ActuatorOverrideHandle(this, actuator);
            }

            private void PopActuator(IChannelActuator<TIntent> actuator)
            {
                // Keep base actuator at index 0 intact
                for (int i = _actuatorStack.Count - 1; i >= 1; i--)
                {
                    if (ReferenceEquals(_actuatorStack[i], actuator))
                    {
                        _actuatorStack.RemoveAt(i);
                        break;
                    }
                }
            }

            public bool TryGetLastWinner(out NodePath winnerSource, out long resolvedTickIndex)
            {
                if (_hasLastWinner)
                {
                    winnerSource = _lastWinnerSource;
                    resolvedTickIndex = _lastResolvedTickIndex;
                    return true;
                }

                winnerSource = default;
                resolvedTickIndex = -1;
                return false;
            }

            public void Submit(in IntentSubmission<TIntent> submission)
            {
                if (_count == _buffer.Length)
                {
                    Array.Resize(ref _buffer, _buffer.Length * 2);
                }

                _buffer[_count++] = submission;
            }

            public void ResolveAndClear(in TickContext tick)
            {
                int submissionCount = _count;
                var span = new ReadOnlySpan<IntentSubmission<TIntent>>(_buffer, 0, submissionCount);
                var time = tick.Time;
                var activeActuator = _actuatorStack[_actuatorStack.Count - 1];

                if (_policy.TryResolve(span, in time, out var resolved, out var winner))
                {
                    bool winnerChanged = !_hasLastWinner || !winner.Equals(_lastWinnerSource);
                    _hasLastWinner = true;
                    _lastWinnerSource = winner;
                    _lastResolvedTickIndex = time.TickIndex;
                    activeActuator.Apply(in resolved, in time);
                    // Emit trace on winner transitions or multi-submission contention (prevents per-tick ring-buffer spam)
                    if ((winnerChanged || submissionCount > 1) && tick.Trace is { IsEnabled: true } trace)
                    {
                        trace.Record(new TraceRecord(
                            tick.AgentId,
                            time.TickIndex,
                            time.ElapsedSeconds,
                            winner,
                            new IntentArbitrationTracePayload(_key.Id, winner, submissionCount)));
                    }
                }
                else
                {
                    _hasLastWinner = false;
                    activeActuator.OnIdle(in time);
                }

                if (_count > 0)
                {
                    Array.Clear(_buffer, 0, _count);
                    _count = 0;
                }
            }

            private sealed class ActuatorOverrideHandle : IDisposable
            {
                private ChannelRuntime<TIntent>? _owner;
                private readonly IChannelActuator<TIntent> _actuator;

                public ActuatorOverrideHandle(ChannelRuntime<TIntent> owner, IChannelActuator<TIntent> actuator)
                    => (_owner, _actuator) = (owner, actuator);

                public void Dispose()
                {
                    var o = _owner;
                    if (o == null) return;
                    _owner = null;
                    o.PopActuator(_actuator);
                }
            }
        }
    }

    public sealed class IntentArbitratorBuilder
    {
        private readonly Dictionary<string, IntentArbitrator.IChannelRuntime> _byId
            = new Dictionary<string, IntentArbitrator.IChannelRuntime>(StringComparer.Ordinal);
        private readonly List<IntentArbitrator.IChannelRuntime> _list
            = new List<IntentArbitrator.IChannelRuntime>();

        public IntentArbitratorBuilder Channel<TIntent>(
            ChannelKey<TIntent> key,
            IArbitrationPolicy<TIntent> policy,
            IChannelActuator<TIntent> actuator)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (policy == null) throw new ArgumentNullException(nameof(policy));
            if (actuator == null) throw new ArgumentNullException(nameof(actuator));

            if (_byId.ContainsKey(key.Id))
            {
                throw new InvalidOperationException($"Channel '{key.Id}' has already been added.");
            }

            var rt = new IntentArbitrator.ChannelRuntime<TIntent>(key, policy, actuator);
            _byId.Add(key.Id, rt);
            _list.Add(rt);
            return this;
        }

        public IntentArbitratorBuilder ChannelOrReplace<TIntent>(
            ChannelKey<TIntent> key,
            IArbitrationPolicy<TIntent> policy,
            IChannelActuator<TIntent> actuator)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (policy == null) throw new ArgumentNullException(nameof(policy));
            if (actuator == null) throw new ArgumentNullException(nameof(actuator));

            var rt = new IntentArbitrator.ChannelRuntime<TIntent>(key, policy, actuator);
            if (_byId.TryGetValue(key.Id, out var existing))
            {
                int idx = _list.IndexOf(existing);
                if (idx >= 0) _list[idx] = rt;
                else _list.Add(rt);
                _byId[key.Id] = rt;
            }
            else
            {
                _byId.Add(key.Id, rt);
                _list.Add(rt);
            }

            return this;
        }

        public IntentArbitrator Build()
            => new IntentArbitrator(
                new Dictionary<string, IntentArbitrator.IChannelRuntime>(_byId, StringComparer.Ordinal),
                _list.ToArray());
    }

    public static class IntentArbitratorBuildOptionsExtensions
    {
        /// <summary>
        /// Composes channels from multiple independent components/modules into ONE shared IntentArbitrator
        /// on this Agent without overwriting previously registered channels.
        /// </summary>
        public static AgentBuildOptions ConfigureIntentArbitrator(
            this AgentBuildOptions options,
            Action<IntentArbitratorBuilder> configure)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (configure == null) throw new ArgumentNullException(nameof(configure));

            var builder = options.GetOrCreateSharedBuilder(
                static () => new IntentArbitratorBuilder(),
                static (b, opts) => b.Build().AttachTo(opts));
            configure(builder);
            return options;
        }
    }

    public sealed class IntentsModule : IAliveModule
    {
        public string ModuleId => "com.alive.intents";
        public void Register(IAliveCatalogBuilder builder) { }
    }
}
