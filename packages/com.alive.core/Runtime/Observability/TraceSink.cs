#nullable enable
using System;
using System.Collections.Generic;
using R3;

namespace Alive.Core
{
    /// <summary>
    /// Open structured diagnostic record emitted by any paradigm or custom module.
    /// Alive.Core imposes no closed TraceEventType enum.
    /// </summary>
    public interface ITracePayload
    {
        string EventKind { get; }
    }

    public readonly struct TraceRecord
    {
        public AgentId AgentId { get; }
        public long TickIndex { get; }
        public double ElapsedSeconds { get; }
        public NodePath Source { get; }
        public ITracePayload Payload { get; }

        public TraceRecord(
            AgentId agentId,
            long tickIndex,
            double elapsedSeconds,
            NodePath source,
            ITracePayload payload)
        {
            AgentId = agentId;
            TickIndex = tickIndex;
            ElapsedSeconds = elapsedSeconds;
            Source = source;
            Payload = payload ?? throw new ArgumentNullException(nameof(payload));
        }

        public override string ToString()
            => $"[t={ElapsedSeconds:F3} #{TickIndex}] {AgentId}/{Source}: {Payload.EventKind}";
    }

    public interface ITraceSink
    {
        bool IsEnabled { get; }
        void Record(in TraceRecord record);
    }

    public interface IDiagnosticWriter
    {
        void WriteField(string name, string value);
        void BeginSection(string name);
        void EndSection();
    }

    /// <summary>
    /// Opt-in live inspection contract for debuggers, gizmos, and tooling.
    /// </summary>
    public interface IDiagnosticInspectable
    {
        void WriteDiagnostics(IDiagnosticWriter writer);
    }

    /// <summary>
    /// Standard core trace payload for lifecycle transitions (optional, emitted only when Trace is enabled).
    /// </summary>
    public sealed class LifecycleTracePayload : ITracePayload
    {
        public string EventKind { get; }
        public ActivityPhase Phase { get; }
        public ActivityOutcome Outcome { get; }

        public LifecycleTracePayload(string eventKind, ActivityPhase phase, ActivityOutcome outcome = default)
        {
            EventKind = eventKind;
            Phase = phase;
            Outcome = outcome;
        }
    }

    /// <summary>
    /// Fixed-capacity ring buffer sink for time-scrubbing Visual Loggers and live R3 streaming.
    /// </summary>
    public sealed class RingBufferTraceSink : ITraceSink, IDisposable
    {
        private readonly TraceRecord[] _buffer;
        private Subject<TraceRecord>? _liveStream;
        private int _head;
        private int _count;

        public bool IsEnabled { get; set; } = true;
        public int Capacity => _buffer.Length;
        public int Count => _count;

        public Observable<TraceRecord> LiveRecords
        {
            get
            {
                _liveStream ??= new Subject<TraceRecord>();
                return _liveStream;
            }
        }

        public RingBufferTraceSink(int capacity = 1024)
        {
            if (capacity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity));
            }

            _buffer = new TraceRecord[capacity];
        }

        public void Record(in TraceRecord record)
        {
            if (!IsEnabled)
            {
                return;
            }

            _buffer[_head] = record;
            _head = (_head + 1) % _buffer.Length;
            if (_count < _buffer.Length)
            {
                _count++;
            }

            _liveStream?.OnNext(record);
        }

        public void CopyChronologicalTo(List<TraceRecord> destination)
        {
            if (destination == null)
            {
                throw new ArgumentNullException(nameof(destination));
            }

            int start = _count == _buffer.Length ? _head : 0;
            for (int i = 0; i < _count; i++)
            {
                destination.Add(_buffer[(start + i) % _buffer.Length]);
            }
        }

        public void Clear()
        {
            Array.Clear(_buffer, 0, _buffer.Length);
            _head = 0;
            _count = 0;
        }

        public void Dispose()
        {
            _liveStream?.OnCompleted();
            _liveStream?.Dispose();
            _liveStream = null;
        }
    }

    /// <summary>
    /// Simple recording sink designed for readable assertions in unit tests.
    /// </summary>
    public sealed class TestAssertionTraceSink : ITraceSink
    {
        private readonly List<TraceRecord> _records = new List<TraceRecord>();

        public bool IsEnabled { get; set; } = true;
        public IReadOnlyList<TraceRecord> Records => _records;

        public void Record(in TraceRecord record)
        {
            if (IsEnabled)
            {
                _records.Add(record);
            }
        }

        public void Clear() => _records.Clear();
    }
}
