#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Alive.Core;

namespace Alive.LLM
{
    /// <summary>
    /// Non-blocking System-2 cognitive Activity.
    /// Runs ILlmClient asynchronously with an ExecutionToken bound to ForceAbort/Dispose,
    /// lands responses strictly onto the simulation thread via IAsyncInbox,
    /// verifies context freshness through IStalenessGuard, and executes typed IAgentTools.
    /// </summary>
    public sealed class LlmCognitionDefinition : IActivityDefinition
    {
        public NodeId Id { get; }
        private readonly ILlmTriggerDefinition _trigger;
        private readonly IContextProjector _projector;
        private readonly IStalenessGuardDefinition _stalenessGuard;
        private readonly IAgentTool[] _tools;
        private readonly Action<string, ToolExecutionContext>? _onAssistantText;

        public LlmCognitionDefinition(
            NodeId id,
            ILlmTriggerDefinition trigger,
            IContextProjector projector,
            IReadOnlyList<IAgentTool>? tools = null,
            IStalenessGuardDefinition? stalenessGuard = null,
            Action<string, ToolExecutionContext>? onAssistantText = null)
        {
            Id = id;
            _trigger = trigger ?? throw new ArgumentNullException(nameof(trigger));
            _projector = projector ?? throw new ArgumentNullException(nameof(projector));
            _stalenessGuard = stalenessGuard ?? AlwaysValidStalenessGuard.Instance;
            _onAssistantText = onAssistantText;

            if (tools != null && tools.Count > 0)
            {
                _tools = new IAgentTool[tools.Count];
                for (int i = 0; i < tools.Count; i++) _tools[i] = tools[i];
            }
            else
            {
                _tools = Array.Empty<IAgentTool>();
            }
        }

        public IActivityInstance Bind(IBindContext context)
        {
            var client = context.Capabilities.Require<ILlmClient>();
            var trigger = _trigger.Bind(context);
            var guard = _stalenessGuard.Bind(context);

            var descriptors = new LlmToolDescriptor[_tools.Length];
            var toolByName = new Dictionary<string, IAgentTool>(_tools.Length, StringComparer.Ordinal);
            for (int i = 0; i < _tools.Length; i++)
            {
                descriptors[i] = _tools[i].Descriptor;
                toolByName[_tools[i].Descriptor.Name] = _tools[i];
            }

            return new Instance(
                context.CurrentPath,
                client,
                trigger,
                _projector,
                guard,
                descriptors,
                toolByName,
                context.Knowledge,
                context.Signals,
                context.AsyncInbox,
                context.DynamicHost,
                _onAssistantText);
        }

        private sealed class Instance : ActivityInstanceBase
        {
            private readonly ILlmClient _client;
            private readonly ILlmTriggerInstance _trigger;
            private readonly IContextProjector _projector;
            private readonly IStalenessGuardInstance _stalenessGuard;
            private readonly LlmToolDescriptor[] _toolDescriptors;
            private readonly Dictionary<string, IAgentTool> _toolByName;
            private readonly IKnowledgeScope _knowledge;
            private readonly ISignalBus _signals;
            private readonly IAsyncInbox _inbox;
            private readonly IDynamicActivityHost _dynamicHost;
            private readonly Action<string, ToolExecutionContext>? _onAssistantText;

            private bool _inFlight;
            private long _activeGeneration;
            private PendingArrival? _pendingArrival;

            public Instance(
                NodePath path,
                ILlmClient client,
                ILlmTriggerInstance trigger,
                IContextProjector projector,
                IStalenessGuardInstance stalenessGuard,
                LlmToolDescriptor[] toolDescriptors,
                Dictionary<string, IAgentTool> toolByName,
                IKnowledgeScope knowledge,
                ISignalBus signals,
                IAsyncInbox inbox,
                IDynamicActivityHost dynamicHost,
                Action<string, ToolExecutionContext>? onAssistantText)
                : base(path)
            {
                _client = client;
                _trigger = trigger;
                _projector = projector;
                _stalenessGuard = stalenessGuard;
                _toolDescriptors = toolDescriptors;
                _toolByName = toolByName;
                _knowledge = knowledge;
                _signals = signals;
                _inbox = inbox;
                _dynamicHost = dynamicHost;
                _onAssistantText = onAssistantText;
            }

            protected override ActivityStatus OnEnter(in TickContext tick)
            {
                _inFlight = false;
                _pendingArrival = null;
                return OnTick(in tick);
            }

            protected override ActivityStatus OnTick(in TickContext tick)
            {
                // 1. Apply any response that already landed through AsyncInbox on this tick:
                if (_pendingArrival != null)
                {
                    var arrival = _pendingArrival;
                    _pendingArrival = null;
                    _inFlight = false;
                    ApplyArrivalOnSimulationThread(arrival, in tick);
                }

                // 2. If a request is still in flight, stay non-blocking and sleep until AsyncInbox wakes us:
                if (_inFlight)
                {
                    tick.RequestWake(WakeHint.UntilSignal);
                    return ActivityStatus.Running;
                }

                // 3. Check if trigger wants to dispatch a new LLM thought cycle:
                if (_trigger.ShouldTrigger(in tick, out var nextWake))
                {
                    DispatchAsyncRequest(in tick);
                    tick.RequestWake(WakeHint.UntilSignal);
                    return ActivityStatus.Running;
                }

                tick.RequestWake(nextWake);
                return ActivityStatus.Running;
            }

            protected override void OnExit(in TickContext tick, ActivityOutcome outcome)
            {
                // Increment generation so any late inbox delivery from a previous run is ignored.
                _activeGeneration++;
                _inFlight = false;
                _pendingArrival = null;
            }

            protected override void OnDispose()
            {
                _activeGeneration++;
                _trigger.Dispose();
                _stalenessGuard.Dispose();
            }

            private void DispatchAsyncRequest(in TickContext tick)
            {
                _trigger.OnDispatched(in tick);
                _inFlight = true;
                long generation = ++_activeGeneration;
                long epoch = _stalenessGuard.CaptureEpoch();
                var request = _projector.BuildRequest(_knowledge, _toolDescriptors, in tick);
                var token = ExecutionToken;

                if (tick.Trace is { IsEnabled: true } trace)
                {
                    trace.Record(new TraceRecord(
                        tick.AgentId,
                        tick.Time.TickIndex,
                        tick.Time.ElapsedSeconds,
                        Path,
                        new LlmDecisionTracePayload("llm.dispatched", $"gen={generation}, epoch={epoch}")));
                }

                _ = RunRequestAsync(request, generation, epoch, token);
            }

            private async Task RunRequestAsync(
                LlmRequest request,
                long generation,
                long capturedEpoch,
                CancellationToken ct)
            {
                try
                {
                    var response = await _client.CompleteAsync(request, ct).ConfigureAwait(false);
                    _inbox.Post(static s =>
                    {
                        if (s.self._activeGeneration == s.gen)
                        {
                            s.self._pendingArrival = new PendingArrival(s.epoch, s.response, null);
                        }
                    }, (self: this, gen: generation, epoch: capturedEpoch, response));
                }
                catch (OperationCanceledException)
                {
                    // Expected on ForceAbort / RequestStop / Dispose.
                }
                catch (Exception ex)
                {
                    _inbox.Post(static s =>
                    {
                        if (s.self._activeGeneration == s.gen)
                        {
                            s.self._pendingArrival = new PendingArrival(s.epoch, null, s.ex);
                        }
                    }, (self: this, gen: generation, epoch: capturedEpoch, ex));
                }
            }

            private void ApplyArrivalOnSimulationThread(PendingArrival arrival, in TickContext tick)
            {
                if (arrival.Error != null)
                {
                    if (tick.Trace is { IsEnabled: true } errTrace)
                    {
                        errTrace.Record(new TraceRecord(
                            tick.AgentId,
                            tick.Time.TickIndex,
                            tick.Time.ElapsedSeconds,
                            Path,
                            new LlmDecisionTracePayload("llm.error", arrival.Error.Message)));
                    }

                    return;
                }

                if (!_stalenessGuard.IsStillValid(arrival.CapturedEpoch))
                {
                    if (tick.Trace is { IsEnabled: true } staleTrace)
                    {
                        staleTrace.Record(new TraceRecord(
                            tick.AgentId,
                            tick.Time.TickIndex,
                            tick.Time.ElapsedSeconds,
                            Path,
                            new LlmDecisionTracePayload("llm.discarded_stale", $"epoch={arrival.CapturedEpoch}")));
                    }

                    return;
                }

                var response = arrival.Response!;
                var toolCtx = new ToolExecutionContext(_knowledge, _signals, _dynamicHost, tick);

                if (!string.IsNullOrEmpty(response.AssistantText))
                {
                    _onAssistantText?.Invoke(response.AssistantText, toolCtx);
                }

                for (int i = 0; i < response.ToolCalls.Count; i++)
                {
                    var call = response.ToolCalls[i];
                    if (_toolByName.TryGetValue(call.ToolName, out var tool))
                    {
                        tool.ExecuteOnSimulationThread(call, in toolCtx);
                    }
                }

                if (tick.Trace is { IsEnabled: true } okTrace)
                {
                    okTrace.Record(new TraceRecord(
                        tick.AgentId,
                        tick.Time.TickIndex,
                        tick.Time.ElapsedSeconds,
                        Path,
                        new LlmDecisionTracePayload("llm.applied", $"tools={response.ToolCalls.Count}")));
                }
            }

            private sealed class PendingArrival
            {
                public readonly long CapturedEpoch;
                public readonly LlmResponse? Response;
                public readonly Exception? Error;

                public PendingArrival(long capturedEpoch, LlmResponse? response, Exception? error)
                {
                    CapturedEpoch = capturedEpoch;
                    Response = response;
                    Error = error;
                }
            }
        }
    }

    /// <summary>
    /// Deterministic mock ILlmClient for unit tests and offline development.
    /// Supports both scripted responses and manual step-controlled completion + cancellation assertions.
    /// </summary>
    public sealed class ScriptedMockLlmClient : ILlmClient
    {
        private readonly Queue<Func<LlmRequest, CancellationToken, Task<LlmResponse>>> _handlers
            = new Queue<Func<LlmRequest, CancellationToken, Task<LlmResponse>>>();

        public int RequestCount { get; private set; }
        public int CancelledCount { get; private set; }
        public LlmRequest? LastRequest { get; private set; }

        public ScriptedMockLlmClient EnqueueResponse(LlmResponse response)
        {
            _handlers.Enqueue((_, __) => Task.FromResult(response));
            return this;
        }

        public ScriptedMockLlmClient EnqueueControlled(out TaskCompletionSource<LlmResponse> controller)
        {
            var tcs = new TaskCompletionSource<LlmResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            controller = tcs;
            _handlers.Enqueue((_, ct) =>
            {
                ct.Register(() =>
                {
                    if (tcs.TrySetCanceled(ct))
                    {
                        CancelledCount++;
                    }
                });
                return tcs.Task;
            });
            return this;
        }

        public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken)
        {
            RequestCount++;
            LastRequest = request;

            if (_handlers.Count > 0)
            {
                return _handlers.Dequeue()(request, cancellationToken);
            }

            return Task.FromResult(new LlmResponse(string.Empty));
        }
    }

    public sealed class LlmModule : IAliveModule
    {
        public string ModuleId => "com.alive.llm";

        public void Register(IAliveCatalogBuilder builder)
        {
            builder.RegisterType<LlmCognitionDefinition>("alive.llm.cognition", "LLM Cognition");
        }
    }
}
