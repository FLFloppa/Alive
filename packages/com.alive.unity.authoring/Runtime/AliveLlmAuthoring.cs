#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using Alive.Core;
using Alive.LLM;
using Alive.LLM.OpenAI;
using UnityEngine;

namespace Alive.Unity.Authoring
{
    /// <summary>
    /// Drop-in Unity capability contributor wiring Alive.LLM.OpenAI.OpenAiCompatibleLlmClient
    /// (works with OpenAI, Ollama, llama.cpp, LM Studio, OpenRouter, or vLLM).
    /// Supports reading API keys from an environment variable so secrets are never committed in scenes.
    /// </summary>
    public sealed class AliveOpenAiClientComponent : MonoBehaviour, IAliveCapabilityContributor
    {
        [SerializeField] private string endpointUrl = "http://localhost:11434/v1/chat/completions";
        [SerializeField] private string model = "llama3.2";
        [SerializeField] private string apiKeyEnvVarName = "OPENAI_API_KEY";
        [SerializeField] private string explicitApiKeyOverride = string.Empty;
        [SerializeField, Range(0f, 1.5f)] private float temperature = 0.4f;
        [SerializeField] private int maxTokens = 256;
        [SerializeField] private float timeoutSeconds = 20f;

        private OpenAiCompatibleLlmClient? _client;

        public void ContributeCapabilities(AgentBuildOptions options)
        {
            _client ??= CreateClient();
            options.WithCapability<ILlmClient>(_client);
        }

        private OpenAiCompatibleLlmClient CreateClient()
        {
            string? key = !string.IsNullOrWhiteSpace(explicitApiKeyOverride)
                ? explicitApiKeyOverride
                : (!string.IsNullOrWhiteSpace(apiKeyEnvVarName) ? Environment.GetEnvironmentVariable(apiKeyEnvVarName) : null);

            var opts = new OpenAiCompatibleOptions(
                endpointUrl,
                model,
                key,
                temperature,
                maxTokens > 0 ? maxTokens : (int?)null,
                TimeSpan.FromSeconds(Mathf.Max(2f, timeoutSeconds)));

            return new OpenAiCompatibleLlmClient(opts);
        }

        private void OnDestroy()
        {
            _client?.Dispose();
            _client = null;
        }
    }

    /// <summary>
    /// Extensible [SerializeReference] trigger model for LlmCognitionNodeModel.
    /// </summary>
    [Serializable]
    public abstract class LlmTriggerModel
    {
        public abstract ILlmTriggerDefinition Compile();
    }

    [Serializable]
    public sealed class IntervalLlmTriggerModel : LlmTriggerModel
    {
        public double intervalSeconds = 4.0;
        public bool triggerImmediately = true;

        public override ILlmTriggerDefinition Compile()
            => new IntervalLlmTrigger(Math.Max(0.25, intervalSeconds), triggerImmediately);
    }

    [Serializable]
    public sealed class StringSignalLlmTriggerModel : LlmTriggerModel
    {
        public StringSignalRef triggerSignal = new StringSignalRef();

        public override ILlmTriggerDefinition Compile()
            => triggerSignal.IsAssigned
                ? (ILlmTriggerDefinition)new SignalLlmTrigger<string>(triggerSignal.ToSignalKey())
                : new IntervalLlmTrigger(5.0, false);
    }

    [Serializable]
    public sealed class IntSignalLlmTriggerModel : LlmTriggerModel
    {
        public IntSignalRef triggerSignal = new IntSignalRef();

        public override ILlmTriggerDefinition Compile()
            => triggerSignal.IsAssigned
                ? (ILlmTriggerDefinition)new SignalLlmTrigger<int>(triggerSignal.ToSignalKey())
                : new IntervalLlmTrigger(5.0, false);
    }

    [Serializable]
    [AliveNode("Cognition/LLM Agent Node", Badge = "LLM", AccentHex = "#C278FF", Tooltip = "Runs a non-blocking LLM request in the background and writes the result safely back to agent facts.")]
    public sealed class LlmCognitionNodeModel : ActivityNodeModel
    {
        [TextArea(2, 5)] public string systemPrompt = "You are a concise game NPC AI. Respond in one short sentence.";
        [TextArea(1, 3)] public string instructionPrompt = "Decide what to say or do based on your current Knowledge Facts.";
        public bool includeKnowledgeFacts = true;
        [SerializeReference] public LlmTriggerModel? trigger = new IntervalLlmTriggerModel();
        public BoolFactRef optionalStalenessGuardFact = new BoolFactRef();
        public StringFactRef outputReplyFact = new StringFactRef();

        public override string GetEditorSummary()
            => outputReplyFact.IsAssigned ? $"✦ LLM → {outputReplyFact.ShortLabel}" : "✦ LLM Cognition";

        public override IActivityDefinition Compile()
        {
            var trig = trigger != null ? trigger.Compile() : new IntervalLlmTrigger(4.0, true);
            var projector = new KnowledgeContextProjector(systemPrompt, instructionPrompt, includeKnowledgeFacts);
            IStalenessGuardDefinition guard = optionalStalenessGuardFact.IsAssigned
                ? new FactVersionStalenessGuard<bool>(optionalStalenessGuardFact.ToFactKey())
                : AlwaysValidStalenessGuard.Instance;

            FactKey<string>? outKey = outputReplyFact.IsAssigned ? outputReplyFact.ToFactKey() : null;
            Action<string, ToolExecutionContext>? onText = outKey != null
                ? (text, ctx) => ctx.Knowledge.BindWrite(outKey).Set(text ?? string.Empty)
                : null;

            return new LlmCognitionDefinition(NodeId, trig, projector, tools: null, stalenessGuard: guard, onAssistantText: onText);
        }

        private sealed class KnowledgeContextProjector : IContextProjector
        {
            private readonly string _systemPrompt;
            private readonly string _instruction;
            private readonly bool _includeFacts;

            public KnowledgeContextProjector(string systemPrompt, string instruction, bool includeFacts)
                => (_systemPrompt, _instruction, _includeFacts) = (systemPrompt ?? string.Empty, instruction ?? string.Empty, includeFacts);

            public LlmRequest BuildRequest(IKnowledgeScope knowledge, IReadOnlyList<LlmToolDescriptor> tools, in TickContext tick)
            {
                var sb = new StringBuilder(256);
                if (!string.IsNullOrWhiteSpace(_instruction))
                {
                    sb.AppendLine(_instruction);
                }

                if (_includeFacts)
                {
                    sb.AppendLine("Current Knowledge Facts:");
                    foreach (var slot in knowledge.EnumerateSlots(includeAncestors: true))
                    {
                        if (!slot.HasValue) continue;
                        sb.Append("- ").Append(slot.Key.Id).Append(": ").Append(slot.GetBoxedValueOrNull()).AppendLine();
                    }
                }

                return new LlmRequest(
                    _systemPrompt,
                    new[] { new LlmMessage("user", sb.ToString()) },
                    tools);
            }
        }
    }
}
