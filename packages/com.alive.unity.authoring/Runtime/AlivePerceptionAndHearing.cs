#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;
using Alive.Perception;
using Alive.Unity.Navigation;
using UnityEngine;

namespace Alive.Unity.Authoring
{
    /// <summary>
    /// Drop-in per-agent PerceptionMemory&lt;Vector3&gt; capability contributor connecting Alive.Perception
    /// (confidence buildup &amp; decay / forgetting) to Unity Vision &amp; Hearing nodes so agents remember
    /// last known target positions instead of suffering instant LOS amnesia.
    /// </summary>
    public sealed class AlivePerceptionMemoryComponent : MonoBehaviour, IAliveCapabilityContributor
    {
        [SerializeField] private float decayRatePerSecond = 0.25f;
        [SerializeField] private float maxMemoryAgeSeconds = 8.0f;
        [SerializeField] private float forgetConfidenceThreshold = 0.05f;

        private PerceptionMemory<Vector3>? _memory;

        public PerceptionMemory<Vector3> Memory => _memory ??= CreateMemory();

        private PerceptionMemory<Vector3> CreateMemory()
            => new PerceptionMemory<Vector3>(
                new LinearMemoryDecayPolicy(decayRatePerSecond, forgetConfidenceThreshold, maxMemoryAgeSeconds));

        public void ContributeCapabilities(AgentBuildOptions options)
        {
            var mem = Memory;
            options.WithCapability<PerceptionMemory<Vector3>>(mem);
            options.WithCapability<IStimulusReceiver<Vector3>>(mem);
        }
    }

    public readonly struct AliveAcousticEvent
    {
        public readonly Vector3 Position;
        public readonly float Radius;
        public readonly float Loudness;
        public readonly string SourceId;
        public readonly string Tag;
        public readonly double TimestampSeconds;

        public AliveAcousticEvent(Vector3 position, float radius, float loudness, string sourceId, string tag, double timestampSeconds)
        {
            Position = position;
            Radius = Mathf.Max(0.1f, radius);
            Loudness = Mathf.Clamp01(loudness);
            SourceId = string.IsNullOrWhiteSpace(sourceId) ? "sound" : sourceId;
            Tag = tag ?? string.Empty;
            TimestampSeconds = timestampSeconds;
        }
    }

    /// <summary>
    /// Scene-scoped acoustic stimulus bus capability (zero global static singletons in Alive.Core).
    /// </summary>
    public interface IAliveAcousticBus
    {
        event Action<AliveAcousticEvent>? SoundEmitted;
        void EmitSound(Vector3 position, float radius, float loudness = 1f, string sourceId = "sound", string tag = "noise");
    }

    /// <summary>
    /// Drop-in scene acoustic hub. Any gameplay script (gunshots, footsteps, doors) calls EmitSound(...)
    /// and any agent running HearingSensorNodeModel within range perceives it immediately.
    /// </summary>
    public sealed class AliveAcousticWorldComponent : MonoBehaviour, IAliveCapabilityContributor, IAliveAcousticBus
    {
        public event Action<AliveAcousticEvent>? SoundEmitted;

        public void EmitSound(Vector3 position, float radius, float loudness = 1f, string sourceId = "sound", string tag = "noise")
        {
            SoundEmitted?.Invoke(new AliveAcousticEvent(position, radius, loudness, sourceId, tag, Time.timeAsDouble));
        }

        public void ContributeCapabilities(AgentBuildOptions options)
        {
            options.WithCapability<IAliveAcousticBus>(this);
        }
    }

    /// <summary>
    /// Bridges an AliveAgentHost to the scene's AliveAcousticWorldComponent automatically.
    /// </summary>
    public sealed class AliveHearingListenerComponent : MonoBehaviour, IAliveCapabilityContributor
    {
        [SerializeField] private AliveAcousticWorldComponent? acousticWorld = null;

        public void ContributeCapabilities(AgentBuildOptions options)
        {
            var world = acousticWorld != null ? acousticWorld : FindAnyObjectByType<AliveAcousticWorldComponent>();
            if (world != null)
            {
                options.WithCapability<IAliveAcousticBus>(world);
            }
        }
    }

    [Serializable]
    [AliveNode("Perception/Hearing Sensor", Badge = "HEAR", AccentHex = "#E6A85C", Tooltip = "Listens for nearby sound events within hearingRadius and updates agent memory and facts.")]
    public sealed class HearingSensorNodeModel : ActivityNodeModel
    {
        public float hearingRadius = 18f;
        public float minLoudness = 0.1f;
        public string requiredTag = string.Empty;
        public float alertDurationSeconds = 4.0f;
        public BoolFactRef heardSoundFact = new BoolFactRef();
        public Vector3FactRef soundPositionFact = new Vector3FactRef();
        public FloatFactRef optionalLoudnessFact = new FloatFactRef();

        public override string GetEditorSummary()
            => $"♪ r={hearingRadius:0.#}m → {heardSoundFact.ShortLabel}";

        public override IActivityDefinition Compile()
            => new Def(
                NodeId,
                hearingRadius,
                minLoudness,
                requiredTag,
                alertDurationSeconds,
                heardSoundFact.ToFactKey(),
                soundPositionFact.ToFactKey(),
                optionalLoudnessFact.IsAssigned ? optionalLoudnessFact.ToFactKey() : null);

        private sealed class Def : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly float _radius;
            private readonly float _minLoudness;
            private readonly string _tag;
            private readonly float _duration;
            private readonly FactKey<bool> _heardKey;
            private readonly FactKey<Vector3> _posKey;
            private readonly FactKey<float>? _loudKey;

            public Def(NodeId id, float radius, float minLoudness, string tag, float duration,
                FactKey<bool> heardKey, FactKey<Vector3> posKey, FactKey<float>? loudKey)
                => (Id, _radius, _minLoudness, _tag, _duration, _heardKey, _posKey, _loudKey)
                 = (id, Mathf.Max(0.5f, radius), minLoudness, tag ?? string.Empty, Mathf.Max(0.1f, duration), heardKey, posKey, loudKey);

            public IActivityInstance Bind(IBindContext ctx)
            {
                ctx.Capabilities.TryResolve<IAliveAcousticBus>(out var bus);
                ctx.Capabilities.TryResolve<IStimulusReceiver<Vector3>>(out var memory);
                return new Inst(
                    ctx.CurrentPath,
                    ctx.Capabilities.Require<IUnityTransformCapability>(),
                    bus,
                    memory,
                    ctx.Knowledge.BindWrite(_heardKey),
                    ctx.Knowledge.BindWrite(_posKey),
                    _loudKey != null ? ctx.Knowledge.BindWrite(_loudKey) : default,
                    _radius, _minLoudness, _tag, _duration);
            }

            private sealed class Inst : ActivityInstanceBase
            {
                private static readonly StimulusKind HearingKind = new StimulusKind("hearing");

                private readonly IUnityTransformCapability _body;
                private readonly IAliveAcousticBus? _bus;
                private readonly IStimulusReceiver<Vector3>? _memory;
                private readonly FactWriter<bool> _heard;
                private readonly FactWriter<Vector3> _pos;
                private readonly FactWriter<float> _loud;
                private readonly float _radius;
                private readonly float _minLoudness;
                private readonly string _tag;
                private readonly float _duration;

                private bool _hasAlert;
                private double _alertExpiresAt;
                private Vector3 _lastPos;
                private float _lastLoudness;

                public Inst(
                    NodePath path,
                    IUnityTransformCapability body,
                    IAliveAcousticBus? bus,
                    IStimulusReceiver<Vector3>? memory,
                    FactWriter<bool> heard,
                    FactWriter<Vector3> pos,
                    FactWriter<float> loud,
                    float radius,
                    float minLoudness,
                    string tag,
                    float duration) : base(path)
                {
                    _body = body;
                    _bus = bus;
                    _memory = memory;
                    _heard = heard;
                    _pos = pos;
                    _loud = loud;
                    _radius = radius;
                    _minLoudness = minLoudness;
                    _tag = tag;
                    _duration = duration;

                    if (_bus != null) _bus.SoundEmitted += OnSound;
                }

                private void OnSound(AliveAcousticEvent evt)
                {
                    if (!string.IsNullOrEmpty(_tag) && !string.Equals(evt.Tag, _tag, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }

                    float dist = Vector3.Distance(_body.Position, evt.Position);
                    float effectiveRange = Mathf.Min(_radius, evt.Radius);
                    if (dist > effectiveRange) return;

                    float attenuated = evt.Loudness * (1f - dist / Mathf.Max(0.1f, effectiveRange));
                    if (attenuated < _minLoudness) return;

                    _hasAlert = true;
                    _lastPos = evt.Position;
                    _lastLoudness = attenuated;
                    _alertExpiresAt = evt.TimestampSeconds + _duration;

                    _heard.Set(true);
                    _pos.Set(evt.Position);
                    if (_loud.IsBound) _loud.Set(attenuated);

                    _memory?.ReportStimulus(new StimulusRecord<Vector3>(
                        new PerceivedEntityId(evt.SourceId),
                        HearingKind,
                        evt.Position,
                        attenuated,
                        evt.TimestampSeconds));
                }

                protected override ActivityStatus OnEnter(in TickContext tick) => Step(in tick);
                protected override ActivityStatus OnTick(in TickContext tick) => Step(in tick);

                private ActivityStatus Step(in TickContext tick)
                {
                    if (_hasAlert && tick.Time.ElapsedSeconds >= _alertExpiresAt)
                    {
                        _hasAlert = false;
                        _heard.Set(false);
                        if (_loud.IsBound) _loud.Set(0f);
                    }
                    else if (_hasAlert)
                    {
                        tick.RequestWake(WakeHint.At(_alertExpiresAt));
                    }
                    else
                    {
                        tick.RequestWake(WakeHint.UntilSignal);
                    }

                    return ActivityStatus.Running;
                }

                protected override void OnDispose()
                {
                    if (_bus != null) _bus.SoundEmitted -= OnSound;
                }
            }
        }
    }
}
