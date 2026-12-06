#nullable enable
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Alive.LLM;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Alive.LLM.OpenAI
{
    public sealed class OpenAiCompatibleOptions
    {
        public string EndpointUrl { get; }
        public string Model { get; }
        public string? ApiKey { get; }
        public float Temperature { get; }
        public int? MaxTokens { get; }
        public TimeSpan Timeout { get; }

        public OpenAiCompatibleOptions(
            string endpointUrl,
            string model,
            string? apiKey = null,
            float temperature = 0.4f,
            int? maxTokens = 512,
            TimeSpan? timeout = null)
        {
            if (string.IsNullOrWhiteSpace(endpointUrl)) throw new ArgumentException("EndpointUrl must not be empty.", nameof(endpointUrl));
            if (string.IsNullOrWhiteSpace(model)) throw new ArgumentException("Model must not be empty.", nameof(model));

            EndpointUrl = endpointUrl.TrimEnd('/');
            Model = model;
            ApiKey = apiKey;
            Temperature = temperature;
            MaxTokens = maxTokens;
            Timeout = timeout ?? TimeSpan.FromSeconds(30);
        }

        public static OpenAiCompatibleOptions ForOpenAi(string apiKey, string model = "gpt-4o-mini", float temperature = 0.4f)
            => new OpenAiCompatibleOptions("https://api.openai.com/v1/chat/completions", model, apiKey, temperature);

        public static OpenAiCompatibleOptions ForOllama(string model = "llama3.2", string baseUrl = "http://localhost:11434/v1")
            => new OpenAiCompatibleOptions(baseUrl.TrimEnd('/') + "/chat/completions", model, apiKey: null);

        public static OpenAiCompatibleOptions ForLlamaCpp(string model = "local-model", string baseUrl = "http://localhost:8080/v1")
            => new OpenAiCompatibleOptions(baseUrl.TrimEnd('/') + "/chat/completions", model, apiKey: null);

        public static OpenAiCompatibleOptions ForOpenRouter(string apiKey, string model = "openai/gpt-4o-mini")
            => new OpenAiCompatibleOptions("https://openrouter.ai/api/v1/chat/completions", model, apiKey);
    }

    /// <summary>
    /// Pure .NET OpenAI-compatible HTTP client implementing Alive.LLM.ILlmClient
    /// with full tool-calling support and strict CancellationToken propagation.
    /// Works with OpenAI, Ollama, llama.cpp, LM Studio, OpenRouter, and vLLM.
    /// </summary>
    public sealed class OpenAiCompatibleLlmClient : ILlmClient, IDisposable
    {
        private readonly OpenAiCompatibleOptions _options;
        private readonly HttpClient _httpClient;
        private readonly bool _ownsHttpClient;

        public OpenAiCompatibleLlmClient(OpenAiCompatibleOptions options, HttpClient? httpClient = null)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            if (httpClient != null)
            {
                _httpClient = httpClient;
                _ownsHttpClient = false;
            }
            else
            {
                _httpClient = new HttpClient { Timeout = options.Timeout };
                _ownsHttpClient = true;
            }
        }

        public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));

            string payloadJson = SerializeRequest(request);
            using var httpReq = new HttpRequestMessage(HttpMethod.Post, _options.EndpointUrl);
            httpReq.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");

            if (!string.IsNullOrWhiteSpace(_options.ApiKey))
            {
                httpReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
            }

            using var response = await _httpClient.SendAsync(httpReq, HttpCompletionOption.ResponseContentRead, cancellationToken)
                .ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(
                    $"OpenAI-compatible endpoint returned HTTP {(int)response.StatusCode}: {body}");
            }

            return ParseResponse(body);
        }

        public string SerializeRequest(LlmRequest request)
        {
            var root = new JObject
            {
                ["model"] = _options.Model,
                ["temperature"] = _options.Temperature
            };

            if (_options.MaxTokens.HasValue)
            {
                root["max_tokens"] = _options.MaxTokens.Value;
            }

            var messages = new JArray();
            if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
            {
                messages.Add(new JObject
                {
                    ["role"] = "system",
                    ["content"] = request.SystemPrompt
                });
            }

            for (int i = 0; i < request.Messages.Count; i++)
            {
                var m = request.Messages[i];
                messages.Add(new JObject
                {
                    ["role"] = m.Role,
                    ["content"] = m.Content
                });
            }

            root["messages"] = messages;

            if (request.Tools.Count > 0)
            {
                var toolsArr = new JArray();
                for (int i = 0; i < request.Tools.Count; i++)
                {
                    var t = request.Tools[i];
                    JToken parametersToken;
                    try
                    {
                        parametersToken = JToken.Parse(string.IsNullOrWhiteSpace(t.ParametersJsonSchema)
                            ? "{\"type\":\"object\",\"properties\":{}}"
                            : t.ParametersJsonSchema);
                    }
                    catch
                    {
                        parametersToken = JToken.Parse("{\"type\":\"object\",\"properties\":{}}");
                    }

                    toolsArr.Add(new JObject
                    {
                        ["type"] = "function",
                        ["function"] = new JObject
                        {
                            ["name"] = t.Name,
                            ["description"] = t.Description,
                            ["parameters"] = parametersToken
                        }
                    });
                }

                root["tools"] = toolsArr;
            }

            return root.ToString(Formatting.None);
        }

        public static LlmResponse ParseResponse(string responseJson)
        {
            var root = JObject.Parse(responseJson);
            var choice = root["choices"]?.First as JObject;
            if (choice == null)
            {
                return new LlmResponse(string.Empty, Array.Empty<LlmToolCall>(), "empty");
            }

            var message = choice["message"] as JObject;
            string content = message?["content"]?.Type == JTokenType.String
                ? message["content"]!.Value<string>() ?? string.Empty
                : string.Empty;

            string finishReason = choice["finish_reason"]?.Value<string>() ?? "stop";
            var calls = new List<LlmToolCall>();

            if (message?["tool_calls"] is JArray toolCalls)
            {
                for (int i = 0; i < toolCalls.Count; i++)
                {
                    if (toolCalls[i] is not JObject tc) continue;
                    string id = tc["id"]?.Value<string>() ?? $"call_{i}";
                    var fn = tc["function"] as JObject;
                    string name = fn?["name"]?.Value<string>() ?? string.Empty;
                    if (string.IsNullOrEmpty(name)) continue;

                    var argsToken = fn?["arguments"];
                    string argsJson = argsToken == null
                        ? "{}"
                        : (argsToken.Type == JTokenType.String ? argsToken.Value<string>() ?? "{}" : argsToken.ToString(Formatting.None));

                    calls.Add(new LlmToolCall(id, name, argsJson));
                }
            }

            return new LlmResponse(content, calls, finishReason);
        }

        public void Dispose()
        {
            if (_ownsHttpClient)
            {
                _httpClient.Dispose();
            }
        }
    }
}
