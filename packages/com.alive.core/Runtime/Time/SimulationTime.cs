#nullable enable
using System;

namespace Alive.Core
{
    /// <summary>
    /// Explicit immutable clock snapshot for a single simulation step.
    /// Completely decoupled from UnityEngine.Time and wall-clock system time.
    /// </summary>
    public readonly struct SimulationTime : IEquatable<SimulationTime>
    {
        public double ElapsedSeconds { get; }
        public float DeltaSeconds { get; }
        public long TickIndex { get; }

        public SimulationTime(double elapsedSeconds, float deltaSeconds, long tickIndex)
        {
            if (deltaSeconds < 0f)
            {
                throw new ArgumentOutOfRangeException(nameof(deltaSeconds), "DeltaSeconds cannot be negative.");
            }

            ElapsedSeconds = elapsedSeconds;
            DeltaSeconds = deltaSeconds;
            TickIndex = tickIndex;
        }

        public SimulationTime Advance(float deltaSeconds)
            => new SimulationTime(ElapsedSeconds + deltaSeconds, deltaSeconds, TickIndex + 1);

        public bool Equals(SimulationTime other)
            => ElapsedSeconds.Equals(other.ElapsedSeconds) &&
               DeltaSeconds.Equals(other.DeltaSeconds) &&
               TickIndex == other.TickIndex;

        public override bool Equals(object? obj) => obj is SimulationTime other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(ElapsedSeconds, DeltaSeconds, TickIndex);
        public override string ToString() => $"Tick#{TickIndex} (t={ElapsedSeconds:F3}s, dt={DeltaSeconds:F4}s)";
    }

    public interface IRandomSource
    {
        /// <summary>Returns a uniformly distributed float in [0, 1).</summary>
        float NextFloat();

        /// <summary>Returns a uniformly distributed int in [minInclusive, maxExclusive).</summary>
        int NextInt(int minInclusive, int maxExclusive);
    }

    /// <summary>
    /// Fast, zero-allocation, cross-platform deterministic PRNG (xoshiro128** seeded via SplitMix64).
    /// Guarantees identical sequences across Unity, .NET 8/9/10, and headless servers.
    /// </summary>
    public sealed class DeterministicRandom : IRandomSource
    {
        private uint _s0;
        private uint _s1;
        private uint _s2;
        private uint _s3;

        public DeterministicRandom(ulong seed = 0xA11FE5EED0000001UL)
        {
            ulong x = seed;
            _s0 = (uint)NextSplitMix64(ref x);
            _s1 = (uint)NextSplitMix64(ref x);
            _s2 = (uint)NextSplitMix64(ref x);
            _s3 = (uint)NextSplitMix64(ref x);
            if ((_s0 | _s1 | _s2 | _s3) == 0)
            {
                _s0 = 1u;
            }
        }

        public float NextFloat()
        {
            // 24 bits of mantissa precision in [0, 1)
            return (NextUInt32() >> 8) * (1.0f / 16777216.0f);
        }

        public int NextInt(int minInclusive, int maxExclusive)
        {
            if (maxExclusive <= minInclusive)
            {
                throw new ArgumentOutOfRangeException(nameof(maxExclusive),
                    "maxExclusive must be greater than minInclusive.");
            }

            uint range = (uint)((long)maxExclusive - minInclusive);
            uint limit = uint.MaxValue - (uint.MaxValue % range);
            uint value;
            do
            {
                value = NextUInt32();
            } while (value >= limit);

            return (int)(minInclusive + (value % range));
        }

        private uint NextUInt32()
        {
            uint result = RotateLeft(_s1 * 5u, 7) * 9u;
            uint t = _s1 << 9;

            _s2 ^= _s0;
            _s3 ^= _s1;
            _s1 ^= _s2;
            _s0 ^= _s3;
            _s2 ^= t;
            _s3 = RotateLeft(_s3, 11);

            return result;
        }

        private static uint RotateLeft(uint x, int k) => (x << k) | (x >> (32 - k));

        private static ulong NextSplitMix64(ref ulong state)
        {
            ulong z = state += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    public enum WakeMode : byte
    {
        Immediate = 0,
        AtTime = 1,
        UntilSignal = 2
    }

    /// <summary>
    /// Scheduling hint reported by an Agent to an external Scheduler.
    /// </summary>
    public readonly struct WakeHint : IEquatable<WakeHint>
    {
        public WakeMode Mode { get; }
        public double WakeAtElapsedSeconds { get; }

        private WakeHint(WakeMode mode, double wakeAtElapsedSeconds)
        {
            Mode = mode;
            WakeAtElapsedSeconds = wakeAtElapsedSeconds;
        }

        public static WakeHint Immediate => new WakeHint(WakeMode.Immediate, 0.0);
        public static WakeHint UntilSignal => new WakeHint(WakeMode.UntilSignal, double.PositiveInfinity);
        public static WakeHint At(double elapsedSeconds) => new WakeHint(WakeMode.AtTime, elapsedSeconds);

        /// <summary>
        /// Combines two wake hints by choosing whichever requires waking the Agent earlier.
        /// </summary>
        public static WakeHint Min(WakeHint a, WakeHint b)
        {
            if (a.Mode == WakeMode.Immediate || b.Mode == WakeMode.Immediate)
            {
                return Immediate;
            }

            if (a.Mode == WakeMode.UntilSignal)
            {
                return b;
            }

            if (b.Mode == WakeMode.UntilSignal)
            {
                return a;
            }

            return a.WakeAtElapsedSeconds <= b.WakeAtElapsedSeconds ? a : b;
        }

        public bool Equals(WakeHint other)
            => Mode == other.Mode && WakeAtElapsedSeconds.Equals(other.WakeAtElapsedSeconds);

        public override bool Equals(object? obj) => obj is WakeHint other && Equals(other);
        public override int GetHashCode() => HashCode.Combine((int)Mode, WakeAtElapsedSeconds);

        public override string ToString() => Mode switch
        {
            WakeMode.Immediate => "Immediate",
            WakeMode.AtTime => $"At({WakeAtElapsedSeconds:F3}s)",
            WakeMode.UntilSignal => "UntilSignal",
            _ => Mode.ToString()
        };
    }

    /// <summary>
    /// Reusable zero-allocation WakeHint collector supporting nested child scopes
    /// (so e.g. Parallel(WalkCircle, Delay) resolves to Immediate rather than sleeping).
    /// </summary>
    public sealed class WakeHintCollector
    {
        private WakeHint _current;
        private bool _hasExplicitHint;

        public void Reset()
        {
            _current = WakeHint.UntilSignal;
            _hasExplicitHint = false;
        }

        public void Request(WakeHint hint)
        {
            if (!_hasExplicitHint)
            {
                _current = hint;
                _hasExplicitHint = true;
            }
            else
            {
                _current = WakeHint.Min(_current, hint);
            }
        }

        public WakeHint ResolveOrImmediate() => _hasExplicitHint ? _current : WakeHint.Immediate;

        internal WakeScopeState PushScope()
        {
            var saved = new WakeScopeState(_current, _hasExplicitHint);
            Reset();
            return saved;
        }

        internal WakeHint PopScope(WakeScopeState saved)
        {
            var childHint = ResolveOrImmediate();
            _current = saved.PreviousHint;
            _hasExplicitHint = saved.PreviousHasHint;
            return childHint;
        }
    }

    public readonly struct WakeScopeState
    {
        internal WakeHint PreviousHint { get; }
        internal bool PreviousHasHint { get; }

        internal WakeScopeState(WakeHint previousHint, bool previousHasHint)
        {
            PreviousHint = previousHint;
            PreviousHasHint = previousHasHint;
        }
    }

    /// <summary>
    /// Value-type context passed by 'in' on every hot-path step (Enter/Tick/RequestStop/ForceAbort).
    /// Intentionally excludes ICapabilityResolver to prevent Service Locator abuse on the hot path.
    /// </summary>
    public readonly struct TickContext
    {
        private readonly WakeHintCollector? _wakeCollector;

        public AgentId AgentId { get; }
        public SimulationTime Time { get; }
        public IRandomSource Random { get; }
        public ITraceSink? Trace { get; }

        public TickContext(
            AgentId agentId,
            SimulationTime time,
            IRandomSource random,
            ITraceSink? trace = null,
            WakeHintCollector? wakeCollector = null)
        {
            AgentId = agentId;
            Time = time;
            Random = random ?? throw new ArgumentNullException(nameof(random));
            Trace = trace;
            _wakeCollector = wakeCollector;
        }

        public void RequestWake(WakeHint hint)
        {
            _wakeCollector?.Request(hint);
        }

        /// <summary>
        /// Isolates a child step's wake hint so composite nodes (like Parallel) can compute
        /// the earliest wake across all active children without losing implicit Immediate hints.
        /// </summary>
        public WakeScopeState PushWakeScope()
            => _wakeCollector != null ? _wakeCollector.PushScope() : default;

        public WakeHint PopWakeScope(WakeScopeState saved)
            => _wakeCollector != null ? _wakeCollector.PopScope(saved) : WakeHint.Immediate;
    }
}
