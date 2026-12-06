#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Alive.Core;
using R3;

namespace Alive.LLM
{
    public sealed class LlmMessage
    {
        public string Role { get; }
        public string Content { get; }

        public LlmMessage(string role, string content)
        {
            Role = role ?? throw new ArgumentNullException(nameof(role));
            Content = content ?? string.Empty;
        }
    }

    public sealed class LlmToolDescriptor
    {
        public string Name { get; }
        public string Description { get; }
        public string ParametersJsonSchema { get; }

        public LlmToolDescriptor(string name, string description, string parametersJsonSchema = "{}")
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("Tool name must not be empty.", nameof(name));
            }

            Name = name;
            Description = description ?? string.Empty;
            ParametersJsonSchema = string.IsNullOrWhiteSpace(parametersJsonSchema) ? "{}" : parametersJsonSchema;
        }
    }

    public sealed class LlmToolCall
    {
        public string CallId { get; }
        public string ToolName { get; }
        public string ArgumentsJson { get; }

        public LlmToolCall(string callId, string toolName, string argumentsJson)
        {
            CallId = callId ?? string.Empty;
            ToolName = toolName ?? throw new ArgumentNullException(nameof(toolName));
            ArgumentsJson = argumentsJson ?? "{}";
        }
    }

    public sealed class LlmRequest
    {
        public string SystemPrompt { get; }
        public IReadOnlyList<LlmMessage> Messages { get; }
        public IReadOnlyList<LlmToolDescriptor> Tools { get; }

        public LlmRequest(
            string systemPrompt,
            IReadOnlyList<LlmMessage> messages,
            IReadOnlyList<LlmToolDescriptor>? tools = null)
        {
            SystemPrompt = systemPrompt ?? string.Empty;
            Messages = messages ?? Array.Empty<LlmMessage>();
            Tools = tools ?? Array.Empty<LlmToolDescriptor>();
        }
    }

    public sealed class LlmResponse
    {
        public string AssistantText { get; }
        public IReadOnlyList<LlmToolCall> ToolCalls { get; }
        public string FinishReason { get; }

        public LlmResponse(
            string assistantText,
            IReadOnlyList<LlmToolCall>? toolCalls = null,
            string finishReason = "stop")
        {
            AssistantText = assistantText ?? string.Empty;
            ToolCalls = toolCalls ?? Array.Empty<LlmToolCall>();
            FinishReason = finishReason ?? "stop";
        }
    }

    /// <summary>
    /// Narrow transport seam for any LLM provider (OpenAI-compatible, Gemini, Anthropic, Ollama, llama.cpp, Mock).
    /// </summary>
    public interface ILlmClient
    {
        Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken);
    }

    /// <summary>
    /// Builds a compact, filtered LLM prompt snapshot from the Agent's Knowledge Scope on the simulation thread.
    /// </summary>
    public interface IContextProjector
    {
        LlmRequest BuildRequest(
            IKnowledgeScope knowledge,
            IReadOnlyList<LlmToolDescriptor> tools,
            in TickContext tick);
    }

    public readonly struct ToolExecutionContext
    {
        public IKnowledgeScope Knowledge { get; }
        public ISignalBus Signals { get; }
        public IDynamicActivityHost DynamicHost { get; }
        public TickContext Tick { get; }

        public ToolExecutionContext(
            IKnowledgeScope knowledge,
            ISignalBus signals,
            IDynamicActivityHost dynamicHost,
            TickContext tick)
        {
            Knowledge = knowledge;
            Signals = signals;
            DynamicHost = dynamicHost;
            Tick = tick;
        }
    }

    /// <summary>
    /// Typed tool exposed to the LLM and always executed deterministically on the simulation thread.
    /// </summary>
    public interface IAgentTool
    {
        LlmToolDescriptor Descriptor { get; }
        void ExecuteOnSimulationThread(LlmToolCall call, in ToolExecutionContext context);
    }

    /// <summary>
    /// Protects the Agent against applying stale LLM answers whose assumptions changed while the request was in flight.
    /// </summary>
    public interface IStalenessGuardDefinition
    {
        IStalenessGuardInstance Bind(IBindContext context);
    }

    public interface IStalenessGuardInstance : IDisposable
    {
        long CaptureEpoch();
        bool IsStillValid(long capturedEpoch);
    }

    public sealed class AlwaysValidStalenessGuard : IStalenessGuardDefinition
    {
        public static readonly AlwaysValidStalenessGuard Instance = new AlwaysValidStalenessGuard();
        private static readonly IStalenessGuardInstance Bound = new BoundImpl();

        private AlwaysValidStalenessGuard() { }
        public IStalenessGuardInstance Bind(IBindContext context) => Bound;

        private sealed class BoundImpl : IStalenessGuardInstance
        {
            public long CaptureEpoch() => 0;
            public bool IsStillValid(long capturedEpoch) => true;
            public void Dispose() { }
        }
    }

    /// <summary>
    /// Discards an LLM response if a critical fact (such as "combat.in_combat") changed version while the LLM was thinking.
    /// </summary>
    public sealed class FactVersionStalenessGuard<T> : IStalenessGuardDefinition
    {
        private readonly FactKey<T> _key;
        private readonly ScopeLookup _lookup;

        public FactVersionStalenessGuard(FactKey<T> key, ScopeLookup lookup = ScopeLookup.SelfOrAncestors)
        {
            _key = key ?? throw new ArgumentNullException(nameof(key));
            _lookup = lookup;
        }

        public IStalenessGuardInstance Bind(IBindContext context)
            => new BoundImpl(context.Knowledge.BindRead(_key, _lookup));

        private sealed class BoundImpl : IStalenessGuardInstance
        {
            private readonly FactReader<T> _reader;
            public BoundImpl(FactReader<T> reader) => _reader = reader;
            public long CaptureEpoch() => _reader.Version;
            public bool IsStillValid(long capturedEpoch) => _reader.Version == capturedEpoch;
            public void Dispose() { }
        }
    }

    public interface ILlmTriggerDefinition
    {
        ILlmTriggerInstance Bind(IBindContext context);
    }

    public interface ILlmTriggerInstance : IDisposable
    {
        bool ShouldTrigger(in TickContext tick, out WakeHint nextWakeHint);
        void OnDispatched(in TickContext tick);
    }

    public sealed class IntervalLlmTrigger : ILlmTriggerDefinition
    {
        private readonly double _intervalSeconds;
        private readonly bool _triggerImmediatelyOnFirstTick;

        public IntervalLlmTrigger(double intervalSeconds, bool triggerImmediatelyOnFirstTick = true)
        {
            if (intervalSeconds <= 0.0) throw new ArgumentOutOfRangeException(nameof(intervalSeconds));
            _intervalSeconds = intervalSeconds;
            _triggerImmediatelyOnFirstTick = triggerImmediatelyOnFirstTick;
        }

        public ILlmTriggerInstance Bind(IBindContext context)
            => new Instance(_intervalSeconds, _triggerImmediatelyOnFirstTick);

        private sealed class Instance : ILlmTriggerInstance
        {
            private readonly double _interval;
            private double _nextTime;
            private bool _initialized;
            private readonly bool _immediate;

            public Instance(double interval, bool immediate) => (_interval, _immediate) = (interval, immediate);

            public bool ShouldTrigger(in TickContext tick, out WakeHint nextWakeHint)
            {
                if (!_initialized)
                {
                    _initialized = true;
                    _nextTime = _immediate ? tick.Time.ElapsedSeconds : tick.Time.ElapsedSeconds + _interval;
                }

                if (tick.Time.ElapsedSeconds >= _nextTime)
                {
                    nextWakeHint = WakeHint.Immediate;
                    return true;
                }

                nextWakeHint = WakeHint.At(_nextTime);
                return false;
            }

            public void OnDispatched(in TickContext tick) => _nextTime = tick.Time.ElapsedSeconds + _interval;
            public void Dispose() { }
        }
    }

    public sealed class SignalLlmTrigger<T> : ILlmTriggerDefinition
    {
        private readonly SignalKey<T> _signalKey;
        public SignalLlmTrigger(SignalKey<T> signalKey)
            => _signalKey = signalKey ?? throw new ArgumentNullException(nameof(signalKey));

        public ILlmTriggerInstance Bind(IBindContext context)
            => new Instance(context.Signals, _signalKey);

        private sealed class Instance : ILlmTriggerInstance
        {
            private readonly IDisposable _sub;
            private bool _pending;

            public Instance(ISignalBus bus, SignalKey<T> key)
                => _sub = bus.Observe(key).Subscribe(_ => _pending = true);

            public bool ShouldTrigger(in TickContext tick, out WakeHint nextWakeHint)
            {
                nextWakeHint = WakeHint.UntilSignal;
                return _pending;
            }

            public void OnDispatched(in TickContext tick) => _pending = false;
            public void Dispose() => _sub.Dispose();
        }
    }

    public sealed class LlmDecisionTracePayload : ITracePayload
    {
        public string EventKind { get; }
        public string Detail { get; }

        public LlmDecisionTracePayload(string eventKind, string detail)
        {
            EventKind = eventKind;
            Detail = detail;
        }
    }
}
