#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;
using UnityEngine;

namespace Alive.Unity.Authoring
{
    /// <summary>
    /// Optional Play Mode demonstration recorder attached to an AliveAgentHost.
    /// Captures live Knowledge Scope float/bool facts at a configurable rate while the designer
    /// puppets the agent's active behavior slot, feeding Puppeteer Studio's blueprint synthesizer.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Alive/Puppeteer Recorder")]
    public sealed class AlivePuppeteerRecorderComponent : MonoBehaviour
    {
        public readonly struct RecordedSample
        {
            public readonly double TimestampSeconds;
            public readonly float[] Values;
            public readonly string ActionId;

            public RecordedSample(double timestampSeconds, float[] values, string actionId)
                => (TimestampSeconds, Values, ActionId) = (timestampSeconds, values, actionId);
        }

        [SerializeField] private AliveAgentHost? targetHost = null;
        [SerializeField] private float sampleRateHz = 10f;

        private readonly List<RecordedSample> _samples = new List<RecordedSample>(256);
        private readonly List<(string FactId, bool IsBool)> _trackedFacts = new List<(string, bool)>();
        private string _activeActionId = string.Empty;
        private bool _isRecording;
        private double _recordingStartTime;
        private double _nextSampleTime;

        public bool IsRecording => _isRecording;
        public string ActiveActionId => _activeActionId;
        public IReadOnlyList<RecordedSample> Samples => _samples;
        public AliveAgentHost? TargetHost
        {
            get => targetHost != null ? targetHost : GetComponent<AliveAgentHost>();
            set => targetHost = value;
        }

        public void BeginRecording(IReadOnlyList<(string FactId, bool IsBool)> trackedFacts, string initialActionId)
        {
            _trackedFacts.Clear();
            for (int i = 0; i < trackedFacts.Count; i++)
            {
                _trackedFacts.Add(trackedFacts[i]);
            }

            _samples.Clear();
            _activeActionId = initialActionId ?? string.Empty;
            _recordingStartTime = Time.timeAsDouble;
            _nextSampleTime = _recordingStartTime;
            _isRecording = true;
            CaptureSampleNow();
        }

        public void SetActiveAction(string actionId)
        {
            if (string.IsNullOrWhiteSpace(actionId)) return;
            bool changed = !string.Equals(_activeActionId, actionId, StringComparison.Ordinal);
            _activeActionId = actionId;
            if (_isRecording && changed)
            {
                CaptureSampleNow();
            }
        }

        public void StopRecording()
        {
            _isRecording = false;
        }

        public void ClearSamples()
        {
            _samples.Clear();
        }

        private void Update()
        {
            if (!_isRecording || string.IsNullOrEmpty(_activeActionId)) return;
            double now = Time.timeAsDouble;
            if (now >= _nextSampleTime)
            {
                _nextSampleTime = now + (1.0 / Mathf.Max(1f, sampleRateHz));
                CaptureSampleNow();
            }
        }

        private void CaptureSampleNow()
        {
            var host = TargetHost;
            if (host == null || host.Runtime == null || _trackedFacts.Count == 0 || string.IsNullOrEmpty(_activeActionId))
            {
                return;
            }

            var scope = host.Runtime.Knowledge;
            var values = new float[_trackedFacts.Count];
            var slotMap = new Dictionary<string, IFactSlotView>(StringComparer.Ordinal);
            foreach (var slot in scope.EnumerateSlots(includeAncestors: true))
            {
                slotMap[slot.Key.Id] = slot;
            }

            for (int i = 0; i < _trackedFacts.Count; i++)
            {
                var (factId, isBool) = _trackedFacts[i];
                if (slotMap.TryGetValue(factId, out var slot) && slot.HasValue)
                {
                    object? boxed = slot.GetBoxedValueOrNull();
                    if (isBool)
                    {
                        values[i] = boxed is bool b && b ? 1f : 0f;
                    }
                    else if (boxed is float f)
                    {
                        values[i] = f;
                    }
                    else if (boxed is int iv)
                    {
                        values[i] = iv;
                    }
                }
            }

            _samples.Add(new RecordedSample(Time.timeAsDouble - _recordingStartTime, values, _activeActionId));
        }
    }
}
