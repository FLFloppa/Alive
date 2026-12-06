#nullable enable
using System;
using System.Collections.Generic;
using Alive.Composition;
using Alive.Core;
using Alive.GOAP;
using Alive.Intents;
using Alive.Perception;
using Alive.SpatialQuery;
using Alive.Unity.Navigation;
using R3;
using UnityEngine;
using UnityEngine.AI;

namespace Alive.Unity.Authoring
{
    // ==================== KNOWLEDGE & SIGNALS ====================

    [Serializable]
    [AliveNode("Knowledge/Set Bool Fact", Badge = "BOOL", AccentHex = "#E87070", Tooltip = "Sets a typed Bool fact in Local or Ancestor (Squad) Knowledge Scope.")]
    public sealed class SetBoolFactNodeModel : ActivityNodeModel
    {
        public BoolFactRef targetFact = new BoolFactRef();
        public bool value = true;
        public ScopeLookup writeScope = ScopeLookup.LocalOnly;

        public override IActivityDefinition Compile() => new Def(NodeId, targetFact.ToFactKey(), value, writeScope);

        private sealed class Def : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly FactKey<bool> _key;
            private readonly bool _val;
            private readonly ScopeLookup _scope;
            public Def(NodeId id, FactKey<bool> key, bool val, ScopeLookup scope) => (Id, _key, _val, _scope) = (id, key, val, scope);
            public IActivityInstance Bind(IBindContext ctx) => new Inst(ctx.CurrentPath, ctx.Knowledge.BindWrite(_key, _scope), _val);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly FactWriter<bool> _w;
                private readonly bool _val;
                public Inst(NodePath p, FactWriter<bool> w, bool val) : base(p) => (_w, _val) = (w, val);
                protected override ActivityStatus OnEnter(in TickContext tick) { _w.Set(_val); return ActivityStatus.Succeeded(); }
                protected override ActivityStatus OnTick(in TickContext tick) => ActivityStatus.Succeeded();
            }
        }
    }

    [Serializable]
    [AliveNode("Knowledge/Set or Add Float Fact", Badge = "FLOAT", AccentHex = "#57CC82", Tooltip = "Assigns or increments a Float fact in Local or Ancestor (Squad) Scope.")]
    public sealed class SetFloatFactNodeModel : ActivityNodeModel
    {
        public FloatFactRef targetFact = new FloatFactRef();
        public float value = 1.0f;
        public bool addAsDelta = false;
        public bool continuousPerSecond = false;
        public bool clamp01 = true;
        public ScopeLookup writeScope = ScopeLookup.LocalOnly;

        public override IActivityDefinition Compile()
            => new Def(NodeId, targetFact.ToFactKey(), value, addAsDelta, continuousPerSecond, clamp01, writeScope);

        private sealed class Def : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly FactKey<float> _key;
            private readonly float _val;
            private readonly bool _delta;
            private readonly bool _perSec;
            private readonly bool _clamp;
            private readonly ScopeLookup _scope;

            public Def(NodeId id, FactKey<float> key, float val, bool delta, bool perSec, bool clamp, ScopeLookup scope)
                => (Id, _key, _val, _delta, _perSec, _clamp, _scope) = (id, key, val, delta, perSec, clamp, scope);

            public IActivityInstance Bind(IBindContext ctx)
                => new Inst(ctx.CurrentPath, ctx.Knowledge.BindWrite(_key, _scope), _val, _delta, _perSec, _clamp);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly FactWriter<float> _w;
                private readonly float _val;
                private readonly bool _delta;
                private readonly bool _perSec;
                private readonly bool _clamp;

                public Inst(NodePath p, FactWriter<float> w, float val, bool delta, bool perSec, bool clamp) : base(p)
                    => (_w, _val, _delta, _perSec, _clamp) = (w, val, delta, perSec, clamp);

                protected override ActivityStatus OnEnter(in TickContext tick) => Apply(tick.Time.DeltaSeconds);
                protected override ActivityStatus OnTick(in TickContext tick) => Apply(tick.Time.DeltaSeconds);

                private ActivityStatus Apply(float dt)
                {
                    float next;
                    if (_perSec)
                    {
                        float cur = _w.TryGet(out var c) ? c : 0f;
                        next = cur + _val * dt;
                    }
                    else if (_delta)
                    {
                        float cur = _w.TryGet(out var c) ? c : 0f;
                        next = cur + _val;
                    }
                    else
                    {
                        next = _val;
                    }

                    if (_clamp) next = Mathf.Clamp01(next);
                    _w.Set(next);
                    return _perSec ? ActivityStatus.Running : ActivityStatus.Succeeded();
                }
            }
        }
    }

    [Serializable]
    [AliveNode("Knowledge/Set String Fact", Badge = "STR", AccentHex = "#D98AE0", Tooltip = "Writes a label/status string fact in Local or Ancestor (Squad) Scope.")]
    public sealed class SetStringFactNodeModel : ActivityNodeModel
    {
        public StringFactRef targetFact = new StringFactRef();
        public string value = string.Empty;
        public ScopeLookup writeScope = ScopeLookup.LocalOnly;

        public override IActivityDefinition Compile() => new Def(NodeId, targetFact.ToFactKey(), value ?? string.Empty, writeScope);

        private sealed class Def : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly FactKey<string> _key;
            private readonly string _val;
            private readonly ScopeLookup _scope;
            public Def(NodeId id, FactKey<string> key, string val, ScopeLookup scope) => (Id, _key, _val, _scope) = (id, key, val, scope);
            public IActivityInstance Bind(IBindContext ctx) => new Inst(ctx.CurrentPath, ctx.Knowledge.BindWrite(_key, _scope), _val);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly FactWriter<string> _w;
                private readonly string _val;
                public Inst(NodePath p, FactWriter<string> w, string val) : base(p) => (_w, _val) = (w, val);
                protected override ActivityStatus OnEnter(in TickContext tick) { _w.Set(_val); return ActivityStatus.Succeeded(); }
                protected override ActivityStatus OnTick(in TickContext tick) => ActivityStatus.Succeeded();
            }
        }
    }

    [Serializable]
    [AliveNode("Signals/Send Signal", Badge = "SIG", AccentHex = "#B37BF5", Tooltip = "Publishes a typed Int Signal impulse to the Agent's Signal Bus.")]
    public sealed class SendIntSignalNodeModel : ActivityNodeModel
    {
        public IntSignalRef signal = new IntSignalRef();
        public int payloadValue = 1;

        public override IActivityDefinition Compile() => new Def(NodeId, signal.ToSignalKey(), payloadValue);

        private sealed class Def : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly SignalKey<int> _key;
            private readonly int _payload;
            public Def(NodeId id, SignalKey<int> key, int payload) => (Id, _key, _payload) = (id, key, payload);
            public IActivityInstance Bind(IBindContext ctx) => new Inst(ctx.CurrentPath, ctx.Signals, _key, _payload);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly ISignalBus _bus;
                private readonly SignalKey<int> _key;
                private readonly int _payload;
                public Inst(NodePath p, ISignalBus bus, SignalKey<int> key, int payload) : base(p) => (_bus, _key, _payload) = (bus, key, payload);
                protected override ActivityStatus OnEnter(in TickContext tick) { _bus.Publish(_key, _payload); return ActivityStatus.Succeeded(); }
                protected override ActivityStatus OnTick(in TickContext tick) => ActivityStatus.Succeeded();
            }
        }
    }

    [Serializable]
    [AliveNode("Signals/Wait For Signal", Badge = "WAIT", AccentHex = "#9B6EF3", Tooltip = "Waits until the selected signal arrives.")]
    public sealed class WaitIntSignalNodeModel : ActivityNodeModel
    {
        public IntSignalRef signal = new IntSignalRef();

        public override IActivityDefinition Compile() => new Def(NodeId, signal.ToSignalKey());

        private sealed class Def : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly SignalKey<int> _key;
            public Def(NodeId id, SignalKey<int> key) => (Id, _key) = (id, key);
            public IActivityInstance Bind(IBindContext ctx) => new Inst(ctx.CurrentPath, ctx.Signals, _key);

            private sealed class Inst : ActivityInstanceBase
            {
                private bool _received;

                public Inst(NodePath p, ISignalBus bus, SignalKey<int> key) : base(p)
                {
                    AddBindSubscription(bus.Observe(key).Subscribe(_ => _received = true));
                }

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    _received = false;
                    tick.RequestWake(WakeHint.UntilSignal);
                    return ActivityStatus.Running;
                }

                protected override ActivityStatus OnTick(in TickContext tick)
                {
                    if (_received) return ActivityStatus.Succeeded();
                    tick.RequestWake(WakeHint.UntilSignal);
                    return ActivityStatus.Running;
                }
            }
        }
    }


    // ==================== UNITY EFFECTS ====================

    [Serializable]
    [AliveNode("Effects/Play Animator Trigger", Badge = "ANIM", AccentHex = "#F28D52", Tooltip = "Triggers an Animator parameter on the agent.")]
    public sealed class PlayAnimatorTriggerNodeModel : ActivityNodeModel
    {
        public string triggerName = "Attack";

        public override IActivityDefinition Compile() => new Def(NodeId, triggerName);

        private sealed class Def : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly string _trigger;
            public Def(NodeId id, string trigger) => (Id, _trigger) = (id, trigger);
            public IActivityInstance Bind(IBindContext ctx) => new Inst(ctx.CurrentPath, ctx.Capabilities.Require<IAliveAnimatorCapability>(), _trigger);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IAliveAnimatorCapability _anim;
                private readonly string _trigger;
                public Inst(NodePath p, IAliveAnimatorCapability a, string t) : base(p) => (_anim, _trigger) = (a, t);
                protected override ActivityStatus OnEnter(in TickContext tick) { if (!string.IsNullOrEmpty(_trigger)) _anim.SetTrigger(_trigger); return ActivityStatus.Succeeded(); }
                protected override ActivityStatus OnTick(in TickContext tick) => ActivityStatus.Succeeded();
            }
        }
    }

    [Serializable]
    [AliveNode("Effects/Play Audio Clip", Badge = "SFX", AccentHex = "#E69F38", Tooltip = "Plays a one-shot AudioClip on the agent.")]
    public sealed class PlayAudioClipNodeModel : ActivityNodeModel
    {
        public AudioClip? clip = null;
        [Range(0f, 1f)] public float volume = 1f;

        public override IActivityDefinition Compile() => new Def(NodeId, clip, volume);

        private sealed class Def : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly AudioClip? _clip;
            private readonly float _vol;
            public Def(NodeId id, AudioClip? clip, float vol) => (Id, _clip, _vol) = (id, clip, vol);
            public IActivityInstance Bind(IBindContext ctx) => new Inst(ctx.CurrentPath, ctx.Capabilities.Require<IAliveAudioCapability>(), _clip, _vol);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IAliveAudioCapability _audio;
                private readonly AudioClip? _clip;
                private readonly float _vol;
                public Inst(NodePath p, IAliveAudioCapability a, AudioClip? c, float v) : base(p) => (_audio, _clip, _vol) = (a, c, v);
                protected override ActivityStatus OnEnter(in TickContext tick) { if (_clip != null) _audio.PlayOneShot(_clip, _vol); return ActivityStatus.Succeeded(); }
                protected override ActivityStatus OnTick(in TickContext tick) => ActivityStatus.Succeeded();
            }
        }
    }

}
