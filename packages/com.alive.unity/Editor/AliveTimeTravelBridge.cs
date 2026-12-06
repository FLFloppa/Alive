#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using Alive.Core;
using UnityEditor;

namespace Alive.Unity.Editor
{
    /// <summary>
    /// Reconstructed historical state of an agent at a scrubbed timestamp in AliveVisualLoggerWindow.
    /// Consumed by AliveBlueprintGraphWindow to highlight historical active nodes, FSM transitions,
    /// and Utility choices directly on the graph canvas (even post-mortem after exiting Play Mode!).
    /// </summary>
    public sealed class AliveTimeTravelFrame
    {
        public string AgentId { get; }
        public double ElapsedSeconds { get; }
        public long TickIndex { get; }
        public string EventKind { get; }
        public string FocusedSourcePath { get; }
        public string EventSummary { get; }
        public IReadOnlyDictionary<string, ActivityPhase> NodePhases { get; }
        public IReadOnlyDictionary<string, ActivityOutcome> NodeOutcomes { get; }
        public IReadOnlyDictionary<string, Dictionary<string, string>> NodeDiagnostics { get; }

        public AliveTimeTravelFrame(
            string agentId,
            double elapsedSeconds,
            long tickIndex,
            string eventKind,
            string focusedSourcePath,
            string eventSummary,
            IReadOnlyDictionary<string, ActivityPhase> nodePhases,
            IReadOnlyDictionary<string, ActivityOutcome> nodeOutcomes,
            IReadOnlyDictionary<string, Dictionary<string, string>> nodeDiagnostics)
        {
            AgentId = agentId;
            ElapsedSeconds = elapsedSeconds;
            TickIndex = tickIndex;
            EventKind = eventKind;
            FocusedSourcePath = focusedSourcePath;
            EventSummary = eventSummary;
            NodePhases = nodePhases;
            NodeOutcomes = nodeOutcomes;
            NodeDiagnostics = nodeDiagnostics;
        }
    }

    /// <summary>
    /// Zero-coupling Editor bridge connecting AliveVisualLoggerWindow time-scrubbing
    /// to AliveBlueprintGraphWindow historical graph playback.
    /// </summary>
    public static class AliveTimeTravelBridge
    {
        public static AliveTimeTravelFrame? CurrentFrame { get; private set; }
        public static bool IsActive => CurrentFrame != null;
        public static event Action? Changed;

        public static void PublishFromTrace(IReadOnlyList<TraceRecord> allCaptured, in TraceRecord targetRecord)
        {
            string agentId = targetRecord.AgentId.Value;
            double targetTime = targetRecord.ElapsedSeconds;
            long targetTick = targetRecord.TickIndex;

            var phases = new Dictionary<string, ActivityPhase>(StringComparer.Ordinal);
            var outcomes = new Dictionary<string, ActivityOutcome>(StringComparer.Ordinal);
            var diags = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

            Dictionary<string, string> GetDiag(string path)
            {
                if (!diags.TryGetValue(path, out var d))
                {
                    d = new Dictionary<string, string>(StringComparer.Ordinal);
                    diags[path] = d;
                }

                return d;
            }

            void MarkPathAndAncestorsRunning(string fullPath)
            {
                if (string.IsNullOrEmpty(fullPath)) return;
                phases[fullPath] = ActivityPhase.Running;
                int idx = fullPath.LastIndexOf('/');
                while (idx > 0)
                {
                    string anc = fullPath.Substring(0, idx);
                    phases[anc] = ActivityPhase.Running;
                    idx = anc.LastIndexOf('/');
                }
            }

            for (int i = 0; i < allCaptured.Count; i++)
            {
                var r = allCaptured[i];
                if (!string.Equals(r.AgentId.Value, agentId, StringComparison.Ordinal)) continue;
                if (r.ElapsedSeconds > targetTime + 1e-6 || (Math.Abs(r.ElapsedSeconds - targetTime) < 1e-6 && r.TickIndex > targetTick))
                {
                    break;
                }

                string src = r.Source.FullPath;
                if (r.Payload is LifecycleTracePayload lc)
                {
                    phases[src] = lc.Phase;
                    outcomes[src] = lc.Outcome;
                    if (lc.Phase == ActivityPhase.Running || lc.Phase == ActivityPhase.Stopping)
                    {
                        MarkPathAndAncestorsRunning(src);
                    }
                }
                else
                {
                    MarkPathAndAncestorsRunning(src);
                    ExtractPayloadDiagnostics(r.Payload, GetDiag(src));
                }

                if (r.TickIndex == targetTick && Math.Abs(r.ElapsedSeconds - targetTime) < 1e-6 &&
                    string.Equals(src, targetRecord.Source.FullPath, StringComparison.Ordinal) &&
                    string.Equals(r.Payload.EventKind, targetRecord.Payload.EventKind, StringComparison.Ordinal))
                {
                    break;
                }
            }

            MarkPathAndAncestorsRunning(targetRecord.Source.FullPath);

            CurrentFrame = new AliveTimeTravelFrame(
                agentId,
                targetTime,
                targetTick,
                targetRecord.Payload.EventKind,
                targetRecord.Source.FullPath,
                AliveTraceFormatterRegistry.FormatPayload(targetRecord.Payload),
                phases,
                outcomes,
                diags);

            Changed?.Invoke();
        }

        public static void Clear()
        {
            if (CurrentFrame == null) return;
            CurrentFrame = null;
            Changed?.Invoke();
        }

        /// <summary>
        /// Zero-coupling reflection extraction of common diagnostic properties from any ITracePayload
        /// (works equally for FSM, Utility, GOAP, and custom game trace payloads).
        /// </summary>
        private static void ExtractPayloadDiagnostics(ITracePayload payload, Dictionary<string, string> diag)
        {
            var type = payload.GetType();
            var props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            for (int i = 0; i < props.Length; i++)
            {
                var p = props[i];
                if (p.GetIndexParameters().Length > 0 || p.Name == nameof(ITracePayload.EventKind)) continue;
                try
                {
                    var val = p.GetValue(payload);
                    if (val == null) continue;
                    string str = val.ToString() ?? string.Empty;
                    diag[p.Name] = str;

                    // Standardize common diagnostic field aliases without hardcoding paradigm assemblies
                    if (p.Name == "ToState") diag["CurrentState"] = str;
                    else if (p.Name == "FromState") diag["LastFromState"] = str;
                    else if (p.Name == "ChosenOptionId" || p.Name == "WinnerOptionId") diag["ActiveOption"] = str;
                    else if (p.Name == "ActionName") diag["ActiveAction"] = str;
                }
                catch { }
            }
        }
    }

    /// <summary>
    /// Extensible snapshot serializer bridge discovered via TypeCache by AliveLiveDebuggerWindow
    /// (keeps Alive.Unity independent of Newtonsoft.Json and MemoryPack).
    /// </summary>
    public interface IAliveSnapshotFileCodec
    {
        string DisplayName { get; }
        string FileExtension { get; }
        byte[] Serialize(AgentSnapshot snapshot);
        AgentSnapshot Deserialize(ReadOnlySpan<byte> bytes);
    }

    public static class AliveSnapshotCodecRegistry
    {
        private static IAliveSnapshotFileCodec? _default;
        private static bool _discovered;

        public static bool TryGetDefault(out IAliveSnapshotFileCodec codec)
        {
            if (!_discovered)
            {
                _discovered = true;
                foreach (var t in TypeCache.GetTypesDerivedFrom<IAliveSnapshotFileCodec>())
                {
                    if (t.IsAbstract || t.IsInterface || t.IsGenericType || t.GetConstructor(Type.EmptyTypes) == null) continue;
                    try
                    {
                        if (Activator.CreateInstance(t) is IAliveSnapshotFileCodec inst)
                        {
                            _default = inst;
                            break;
                        }
                    }
                    catch { }
                }
            }

            codec = _default!;
            return _default != null;
        }
    }
}
