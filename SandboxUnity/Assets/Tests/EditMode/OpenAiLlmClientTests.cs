#nullable enable
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Alive.Core;
using Alive.LLM;
using Alive.LLM.OpenAI;
using NUnit.Framework;

namespace Alive.Integration.Tests
{
    public sealed class OpenAiLlmClientTests
    {
        private static readonly FactKey<string> OrderFact = new FactKey<string>("openai.order");

        [Test]
        public void OpenAiCompatibleLlmClient_SerializesToolsAndExecutesToolCallsOnSimulationThread()
        {
            string? capturedAuth = null;
            string? capturedBody = null;

            const string fakeResponseJson = @"{
                ""id"": ""chatcmpl-test"",
                ""choices"": [{
                    ""index"": 0,
                    ""finish_reason"": ""tool_calls"",
                    ""message"": {
                        ""role"": ""assistant"",
                        ""content"": ""Moving to flank."",
                        ""tool_calls"": [{
                            ""id"": ""call_1"",
                            ""type"": ""function"",
                            ""function"": {
                                ""name"": ""set_order"",
                                ""arguments"": ""{\""order\"":\""FlankLeft\""}""
                            }
                        }]
                    }
                }]
            }";

            using var handler = new StubHttpHandler((req, body) =>
            {
                capturedAuth = req.Headers.Authorization?.ToString();
                capturedBody = body;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(fakeResponseJson, Encoding.UTF8, "application/json")
                };
            });

            using var http = new HttpClient(handler);
            var options = OpenAiCompatibleOptions.ForOpenAi("sk-test-secret", "gpt-4o-mini");
            using var client = new OpenAiCompatibleLlmClient(options, http);

            var llmDef = new LlmCognitionDefinition(
                "openai_mind",
                new IntervalLlmTrigger(5.0, triggerImmediatelyOnFirstTick: true),
                new TestProjector(),
                new IAgentTool[] { new SetOrderTool() });

            using var agent = AgentRuntime.Create(new AgentBuildOptions(llmDef)
                .WithAgentId("openai_guard")
                .WithCapability<ILlmClient>(client));

            agent.Step(new SimulationTime(0.0, 0.016f, 0));

            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (agent.AsyncInbox.PendingCount == 0 && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(3);
            }

            agent.Step(new SimulationTime(0.016, 0.016f, 1));

            Assert.That(capturedAuth, Is.EqualTo("Bearer sk-test-secret"));
            Assert.That(capturedBody, Does.Contain("\"model\":\"gpt-4o-mini\""));
            Assert.That(capturedBody, Does.Contain("\"name\":\"set_order\""));
            Assert.That(agent.Knowledge.BindRead(OrderFact).GetOrDefault(), Is.EqualTo("{\"order\":\"FlankLeft\"}"));
        }

        private sealed class TestProjector : IContextProjector
        {
            public LlmRequest BuildRequest(IKnowledgeScope knowledge, IReadOnlyList<LlmToolDescriptor> tools, in TickContext tick)
                => new LlmRequest("You are a tactical guard.", new[] { new LlmMessage("user", "Choose an order.") }, tools);
        }

        private sealed class SetOrderTool : IAgentTool
        {
            public LlmToolDescriptor Descriptor { get; } = new LlmToolDescriptor(
                "set_order",
                "Sets the guard's tactical order.",
                "{\"type\":\"object\",\"properties\":{\"order\":{\"type\":\"string\"}}}");

            public void ExecuteOnSimulationThread(LlmToolCall call, in ToolExecutionContext context)
            {
                context.Knowledge.BindWrite(OrderFact).Set(call.ArgumentsJson);
            }
        }

        private sealed class StubHttpHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, string, HttpResponseMessage> _responder;
            public StubHttpHandler(Func<HttpRequestMessage, string, HttpResponseMessage> responder) => _responder = responder;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string body = request.Content != null ? await request.Content.ReadAsStringAsync().ConfigureAwait(false) : string.Empty;
                return _responder(request, body);
            }
        }
    }
}
