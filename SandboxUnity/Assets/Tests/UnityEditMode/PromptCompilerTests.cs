#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Alive.LLM;
using Alive.Unity;
using Alive.Unity.Authoring;
using Alive.Unity.Authoring.Editor;
using NUnit.Framework;
using UnityEngine;

namespace Alive.Unity.Tests.EditMode
{
    public sealed class PromptCompilerTests
    {
        private sealed class ScriptedMockLlmClient : ILlmClient
        {
            private readonly Queue<string> _responses;
            public int CallCount { get; private set; }
            public LlmRequest? LastRequest { get; private set; }

            public ScriptedMockLlmClient(params string[] responses)
            {
                _responses = new Queue<string>(responses);
            }

            public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken)
            {
                CallCount++;
                LastRequest = request;
                string text = _responses.Count > 0 ? _responses.Dequeue() : "{}";
                return Task.FromResult(new LlmResponse(text));
            }
        }

        private static AliveKeyLibraryAsset CreateTestLibrary()
        {
            var lib = ScriptableObject.CreateInstance<AliveKeyLibraryAsset>();
            lib.AddEntry("Threat Level", FloatFactRef.TypeId, "Combat");
            lib.AddEntry("Has Target", BoolFactRef.TypeId, "Perception");
            return lib;
        }

        [Test]
        public void BlueprintSchemaCatalog_ExportsDynamicTypesAndKeyLibraryEntries()
        {
            var lib = CreateTestLibrary();
            try
            {
                string prompt = BlueprintSchemaCatalog.BuildSystemPrompt(lib);
                Assert.That(prompt, Does.Contain("UtilitySelectorNodeModel"));
                Assert.That(prompt, Does.Contain("FsmNodeModel"));
                Assert.That(prompt, Does.Contain("Threat Level"));
                Assert.That(prompt, Does.Contain("Has Target"));
            }
            finally
            {
                Object.DestroyImmediate(lib);
            }
        }

        [Test]
        public void BlueprintPromptCompiler_CompilesValidMultiParadigmJson_AndRejectsHallucinatedKeys()
        {
            var lib = CreateTestLibrary();
            try
            {
                string badJson = @"{
                  ""type"": ""UtilitySelectorNodeModel"",
                  ""id"": ""guard_root"",
                  ""options"": [
                    {
                      ""optionId"": ""Attack"",
                      ""considerations"": [
                        { ""kind"": ""float_curve"", ""fact"": ""HallucinatedKey"", ""min"": 0, ""max"": 1, ""curve"": [[0,0],[1,1]] }
                      ],
                      ""activity"": { ""type"": ""DelayNodeModel"", ""id"": ""attack_step"", ""durationSeconds"": 1.0 }
                    }
                  ]
                }";

                var badResult = BlueprintJsonAssembler.Assemble(badJson, lib);
                Assert.That(badResult.Succeeded, Is.False);
                Assert.That(badResult.Errors[0], Does.Contain("HallucinatedKey"));

                string goodJson = @"```json
                {
                  ""type"": ""UtilitySelectorNodeModel"",
                  ""id"": ""guard_root"",
                  ""options"": [
                    {
                      ""optionId"": ""Hunt"",
                      ""weight"": 1.2,
                      ""inertiaBonus"": 0.15,
                      ""considerations"": [
                        { ""kind"": ""float_curve"", ""fact"": ""Threat Level"", ""min"": 0, ""max"": 1, ""curve"": [[0,0],[0.5,0.4],[1,1]] }
                      ],
                      ""activity"": {
                        ""type"": ""FsmNodeModel"",
                        ""id"": ""hunt_fsm"",
                        ""initialState"": ""Search"",
                        ""states"": [
                          { ""name"": ""Search"", ""activity"": { ""type"": ""DelayNodeModel"", ""id"": ""search_wait"", ""durationSeconds"": 2.0 } },
                          { ""name"": ""Engage"", ""activity"": { ""type"": ""DelayNodeModel"", ""id"": ""engage_step"", ""durationSeconds"": 1.0 } }
                        ],
                        ""transitions"": [
                          { ""from"": ""Search"", ""to"": ""Engage"", ""trigger"": { ""kind"": ""bool_fact"", ""fact"": ""Has Target"", ""expected"": true } }
                        ]
                      }
                    }
                  ]
                }
                ```";

                // Test Auto-Repair Loop: first attempt returns badJson (hallucinated key), second attempt returns goodJson!
                var mockClient = new ScriptedMockLlmClient(badJson, goodJson);
                var compileResult = BlueprintPromptCompiler.CompileAsync("Make a hunter guard", lib, mockClient, maxRepairAttempts: 2)
                    .GetAwaiter()
                    .GetResult();

                Assert.That(compileResult.Succeeded, Is.True, string.Join("; ", compileResult.Diagnostics));
                Assert.That(compileResult.AttemptsUsed, Is.EqualTo(2));
                Assert.That(mockClient.CallCount, Is.EqualTo(2));
                Assert.That(compileResult.Root, Is.InstanceOf<UtilitySelectorNodeModel>());
                Assert.That(compileResult.Root!.Compile(), Is.Not.Null);
            }
            finally
            {
                Object.DestroyImmediate(lib);
            }
        }
    }
}
