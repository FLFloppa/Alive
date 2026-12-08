#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using Alive.Editor.Graph;
using Alive.LLM.OpenAI;
using Alive.Unity;
using Alive.Unity.Editor;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Unity.Authoring.Editor
{
    /// <summary>
    /// Ctrl+K Natural Language -> Native Zero-GC Blueprint Compiler Studio Window.
    /// Connects to any local (Ollama / LM Studio) or cloud (OpenAI / OpenRouter) OpenAI-compatible
    /// endpoint via Alive.LLM.ILlmClient, stores API keys strictly in local EditorPrefs (never in assets),
    /// validates against AliveKeyLibraryAsset with automatic repair retries, and applies with full Undo.
    /// </summary>
    [InitializeOnLoad]
    public sealed class AlivePromptCompilerWindow : EditorWindow
    {
        private const string PrefProvider = "Alive.PromptCompiler.Provider";
        private const string PrefEndpoint = "Alive.PromptCompiler.Endpoint";
        private const string PrefModel = "Alive.PromptCompiler.Model";
        private const string PrefApiKey = "Alive.PromptCompiler.ApiKey";

        private static readonly string[] ProviderPresets =
        {
            "Ollama (Local)",
            "LM Studio (Local)",
            "OpenAI",
            "OpenRouter",
            "Custom OpenAI-Compatible"
        };

        private AliveBlueprintAsset? _targetBlueprint;
        private AliveKeyLibraryAsset? _keyLibrary;
        private Action<ActivityNodeModel, string>? _onApplyCallback;

        private string _promptText = "Create a Utility AI guard with Patrol, Hunt (HFSM with Investigate and Combat), and Rest options using Threat Level and Fatigue, with smooth hysteresis.";
        private bool _isCompiling;
        private CancellationTokenSource? _cts;
        private PromptCompileResult? _lastResult;

        private ObjectField? _blueprintField;
        private ObjectField? _keyLibField;
        private DropdownField? _providerField;
        private TextField? _endpointField;
        private TextField? _modelField;
        private TextField? _apiKeyField;
        private TextField? _promptField;
        private Button? _compileBtn;
        private Button? _applyBtn;
        private VisualElement? _resultCard;
        private Label? _statusLabel;

        static AlivePromptCompilerWindow()
        {
            AlivePromptCompilerBridge.OpenPromptCompilerHandler = OpenForGraphStudio;
        }

        [MenuItem("Tools/Alive/Prompt Compiler (Ctrl+K)", false, 7)]
        [MenuItem("Window/Alive/Prompt Compiler", false, 7)]
        public static void ShowWindow()
        {
            var win = GetWindow<AlivePromptCompilerWindow>();
            win.titleContent = new GUIContent("Alive Prompt Compiler (Ctrl+K)");
            win.minSize = new Vector2(640f, 520f);
            win.Show();
        }

        public static void OpenForGraphStudio(AliveBlueprintAsset? asset, Action<ActivityNodeModel, string>? onApply)
        {
            var win = GetWindow<AlivePromptCompilerWindow>();
            win.titleContent = new GUIContent("Alive Prompt Compiler (Ctrl+K)");
            win.minSize = new Vector2(640f, 520f);
            win._targetBlueprint = asset;
            win._onApplyCallback = onApply;
            win._blueprintField?.SetValueWithoutNotify(asset);
            win.Show();
            win.Focus();
            win._promptField?.Focus();
        }

        private void OnDisable()
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
        }

        public void CreateGUI()
        {
            var root = rootVisualElement;
            AliveStudioStyle.ApplyTheme(root);
            root.style.flexDirection = FlexDirection.Column;

            var scroll = new ScrollView();
            scroll.style.flexGrow = 1;
            scroll.style.paddingLeft = 12;
            scroll.style.paddingRight = 12;
            scroll.style.paddingTop = 10;
            scroll.style.paddingBottom = 10;

            // Header Banner
            var hero = new VisualElement();
            hero.AddToClassList("alive-section-card");
            hero.style.borderLeftWidth = 3;
            hero.style.borderLeftColor = new Color(0.56f, 0.72f, 1f);
            hero.style.marginBottom = 8;

            var hTitle = new Label("✦ Natural Language → Native Zero-GC Blueprint Compiler");
            hTitle.style.unityFontStyleAndWeight = FontStyle.Bold;
            hTitle.style.fontSize = 13f;
            hTitle.style.color = new Color(0.94f, 0.96f, 1f);
            hero.Add(hTitle);

            var hSub = new Label("Describe an AI behavior in English or Russian. Alive exports your TypeCache node catalog & Key Library schema, compiles a real editable Blueprint with zero runtime LLM cost, and auto-repairs validation errors.");
            hSub.style.whiteSpace = WhiteSpace.Normal;
            hSub.style.fontSize = 10.5f;
            hSub.style.color = new Color(0.68f, 0.74f, 0.84f);
            hSub.style.marginTop = 3;
            hero.Add(hSub);
            scroll.Add(hero);

            // Targets & Provider Settings
            var cfgCard = new VisualElement();
            cfgCard.AddToClassList("alive-section-card");
            cfgCard.style.marginBottom = 8;

            _blueprintField = new ObjectField("Target Blueprint")
            {
                objectType = typeof(AliveBlueprintAsset),
                allowSceneObjects = false,
                value = _targetBlueprint
            };
            _blueprintField.RegisterValueChangedCallback(evt => _targetBlueprint = evt.newValue as AliveBlueprintAsset);
            cfgCard.Add(_blueprintField);

            _keyLibField = new ObjectField("Key Library (Strict Keys)")
            {
                objectType = typeof(AliveKeyLibraryAsset),
                allowSceneObjects = false,
                value = _keyLibrary
            };
            _keyLibField.style.marginTop = 3;
            _keyLibField.RegisterValueChangedCallback(evt => _keyLibrary = evt.newValue as AliveKeyLibraryAsset);
            cfgCard.Add(_keyLibField);

            var providerFold = new Foldout { text = "LLM Endpoint (Local Ollama / LM Studio / Cloud — API Key stays in EditorPrefs)", value = false };
            providerFold.style.marginTop = 6;

            string savedProv = EditorPrefs.GetString(PrefProvider, ProviderPresets[0]);
            _providerField = new DropdownField("Provider", new List<string>(ProviderPresets), savedProv);
            _providerField.RegisterValueChangedCallback(evt =>
            {
                EditorPrefs.SetString(PrefProvider, evt.newValue);
                ApplyProviderDefaults(evt.newValue);
            });
            providerFold.Add(_providerField);

            _endpointField = new TextField("Endpoint URL")
            {
                value = EditorPrefs.GetString(PrefEndpoint, "http://localhost:11434/v1/chat/completions")
            };
            _endpointField.RegisterValueChangedCallback(evt => EditorPrefs.SetString(PrefEndpoint, evt.newValue));
            providerFold.Add(_endpointField);

            _modelField = new TextField("Model")
            {
                value = EditorPrefs.GetString(PrefModel, "llama3.2")
            };
            _modelField.RegisterValueChangedCallback(evt => EditorPrefs.SetString(PrefModel, evt.newValue));
            providerFold.Add(_modelField);

            _apiKeyField = new TextField("API Key (EditorPrefs only)")
            {
                isPasswordField = true,
                value = EditorPrefs.GetString(PrefApiKey, string.Empty),
                tooltip = "Stored exclusively in local EditorPrefs on this machine. Never written to project assets or git."
            };
            _apiKeyField.RegisterValueChangedCallback(evt => EditorPrefs.SetString(PrefApiKey, evt.newValue));
            providerFold.Add(_apiKeyField);

            cfgCard.Add(providerFold);
            scroll.Add(cfgCard);

            // Prompt Box
            var promptCard = new VisualElement();
            promptCard.AddToClassList("alive-section-card");
            promptCard.style.marginBottom = 8;

            var pLabel = new Label("BEHAVIOR PROMPT (EN / RU)");
            pLabel.style.fontSize = 10.5f;
            pLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            pLabel.style.color = new Color(0.68f, 0.84f, 0.98f);
            pLabel.style.marginBottom = 4;
            promptCard.Add(pLabel);

            _promptField = new TextField { multiline = true, value = _promptText };
            _promptField.style.minHeight = 76;
            _promptField.style.whiteSpace = WhiteSpace.Normal;
            _promptField.RegisterValueChangedCallback(evt => _promptText = evt.newValue);
            promptCard.Add(_promptField);

            // Quick Example Chips
            var chipsRow = new VisualElement();
            chipsRow.style.flexDirection = FlexDirection.Row;
            chipsRow.style.flexWrap = Wrap.Wrap;
            chipsRow.style.marginTop = 6;

            AddPromptChip(chipsRow, "Stealth Guard (Utility + HFSM)",
                "Create a UtilitySelector with Patrol (constant 0.3), Investigate, and Combat (FsmNodeModel: Alert -> Engage -> Retreat). Use smooth inertiaBonus 0.15.");
            AddPromptChip(chipsRow, "Gossiping Town Guard (RU)",
                "Сделай охранника: Utility AI выбирает между патрулём, расследованием слуха и боем. Внутри боя используй BT Selector с приоритетной перезарядкой.");
            AddPromptChip(chipsRow, "Copy Schema Prompt", null, CopySchemaToClipboard);

            promptCard.Add(chipsRow);

            // Action Buttons
            var btnRow = new VisualElement();
            btnRow.style.flexDirection = FlexDirection.Row;
            btnRow.style.alignItems = Align.Center;
            btnRow.style.marginTop = 8;

            _compileBtn = new Button(StartCompile) { text = "✦ Compile to Native Blueprint" };
            _compileBtn.AddToClassList("alive-primary-btn");
            _compileBtn.style.marginRight = 6;
            btnRow.Add(_compileBtn);

            _applyBtn = new Button(ApplyCompiledResult) { text = "Apply to Blueprint (Undo + Auto-Layout)" };
            _applyBtn.AddToClassList("alive-btn-warn");
            _applyBtn.SetEnabled(false);
            btnRow.Add(_applyBtn);

            promptCard.Add(btnRow);
            scroll.Add(promptCard);

            // Output Preview Card
            _resultCard = new VisualElement();
            _resultCard.AddToClassList("alive-section-card");
            scroll.Add(_resultCard);

            root.Add(scroll);

            _statusLabel = new Label("Ready — configure Ollama/LM Studio/Cloud endpoint and click '✦ Compile to Native Blueprint'.");
            _statusLabel.AddToClassList("alive-statusbar");
            root.Add(_statusLabel);

            RenderResult();
        }

        private void AddPromptChip(VisualElement row, string label, string? promptValue, Action? customAction = null)
        {
            var btn = new Button(() =>
            {
                if (customAction != null)
                {
                    customAction();
                }
                else if (promptValue != null)
                {
                    _promptText = promptValue;
                    _promptField?.SetValueWithoutNotify(promptValue);
                }
            }) { text = label };
            btn.AddToClassList("alive-mini-btn");
            btn.style.marginRight = 4;
            btn.style.marginBottom = 3;
            row.Add(btn);
        }

        private void CopySchemaToClipboard()
        {
            string schema = BlueprintSchemaCatalog.BuildSystemPrompt(_keyLibrary);
            EditorGUIUtility.systemCopyBuffer = schema;
            SetStatus($"Copied live TypeCache Blueprint schema ({schema.Length} chars) to clipboard!", isError: false);
        }

        private void ApplyProviderDefaults(string provider)
        {
            if (provider == ProviderPresets[0]) // Ollama
            {
                _endpointField?.SetValueWithoutNotify("http://localhost:11434/v1/chat/completions");
                _modelField?.SetValueWithoutNotify("llama3.2");
            }
            else if (provider == ProviderPresets[1]) // LM Studio
            {
                _endpointField?.SetValueWithoutNotify("http://localhost:1234/v1/chat/completions");
                _modelField?.SetValueWithoutNotify("local-model");
            }
            else if (provider == ProviderPresets[2]) // OpenAI
            {
                _endpointField?.SetValueWithoutNotify("https://api.openai.com/v1/chat/completions");
                _modelField?.SetValueWithoutNotify("gpt-4o-mini");
            }
            else if (provider == ProviderPresets[3]) // OpenRouter
            {
                _endpointField?.SetValueWithoutNotify("https://openrouter.ai/api/v1/chat/completions");
                _modelField?.SetValueWithoutNotify("openai/gpt-4o-mini");
            }

            if (_endpointField != null) EditorPrefs.SetString(PrefEndpoint, _endpointField.value);
            if (_modelField != null) EditorPrefs.SetString(PrefModel, _modelField.value);
        }

        private async void StartCompile()
        {
            if (_isCompiling) return;
            if (string.IsNullOrWhiteSpace(_promptText))
            {
                SetStatus("Enter a behavior description first.", isError: true);
                return;
            }

            string endpoint = _endpointField?.value?.Trim() ?? string.Empty;
            string model = _modelField?.value?.Trim() ?? string.Empty;
            string apiKey = _apiKeyField?.value?.Trim() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(model))
            {
                SetStatus("Configure Endpoint URL and Model inside 'LLM Endpoint' first.", isError: true);
                return;
            }

            _isCompiling = true;
            _compileBtn?.SetEnabled(false);
            _applyBtn?.SetEnabled(false);
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            SetStatus($"Compiling prompt via '{model}' (with up to 2 auto-repair retries)...", isError: false);

            try
            {
                var opts = new OpenAiCompatibleOptions(
                    endpoint,
                    model,
                    string.IsNullOrWhiteSpace(apiKey) ? null : apiKey,
                    temperature: 0.2f,
                    maxTokens: 1600,
                    timeout: TimeSpan.FromSeconds(45));

                using var client = new OpenAiCompatibleLlmClient(opts);
                _lastResult = await BlueprintPromptCompiler.CompileAsync(
                    _promptText,
                    _keyLibrary,
                    client,
                    maxRepairAttempts: 2,
                    cancellationToken: _cts.Token);

                RenderResult();
                SetStatus(_lastResult.Succeeded ? $"✓ {_lastResult.Summary}" : _lastResult.Summary, isError: !_lastResult.Succeeded);
            }
            catch (Exception ex)
            {
                _lastResult = new PromptCompileResult(false, null, 0, string.Empty, new[] { ex.Message }, $"Transport error: {ex.Message}");
                RenderResult();
                SetStatus($"Error: {ex.Message}", isError: true);
            }
            finally
            {
                _isCompiling = false;
                _compileBtn?.SetEnabled(true);
                _applyBtn?.SetEnabled(_lastResult != null && _lastResult.Succeeded && _lastResult.Root != null);
            }
        }

        private void ApplyCompiledResult()
        {
            if (_lastResult == null || !_lastResult.Succeeded || _lastResult.Root == null) return;

            if (_onApplyCallback != null)
            {
                _onApplyCallback(_lastResult.Root, _lastResult.Summary);
                SetStatus($"Applied to Blueprint with Undo! ({_lastResult.Summary})", isError: false);
                return;
            }

            if (_targetBlueprint == null)
            {
                string path = EditorUtility.SaveFilePanelInProject(
                    "Save Prompt-Compiled Blueprint",
                    "PromptCompiledAI",
                    "asset",
                    "Choose where to save the compiled native Blueprint.");
                if (string.IsNullOrEmpty(path)) return;
                _targetBlueprint = CreateInstance<AliveBlueprintAsset>();
                AssetDatabase.CreateAsset(_targetBlueprint, path);
                _blueprintField?.SetValueWithoutNotify(_targetBlueprint);
            }

            Undo.RecordObject(_targetBlueprint, "Compile Blueprint from Prompt");
            _targetBlueprint.RootNode = _lastResult.Root;
            _targetBlueprint.InvalidateCompiledCache();
            EditorUtility.SetDirty(_targetBlueprint);
            AssetDatabase.SaveAssets();
            AliveBlueprintGraphWindow.OpenAsset(_targetBlueprint);
            SetStatus($"Applied to '{_targetBlueprint.name}' and opened in Graph Studio!", isError: false);
        }

        private void RenderResult()
        {
            if (_resultCard == null) return;
            _resultCard.Clear();

            if (_lastResult == null)
            {
                var idle = new Label("Compilation preview and auto-repair diagnostics will appear here.");
                idle.style.fontSize = 10.5f;
                idle.style.color = new Color(0.62f, 0.68f, 0.78f);
                _resultCard.Add(idle);
                return;
            }

            var hdr = new Label(_lastResult.Succeeded ? $"✓ {_lastResult.Summary}" : $"✗ {_lastResult.Summary}");
            hdr.style.unityFontStyleAndWeight = FontStyle.Bold;
            hdr.style.fontSize = 11.5f;
            hdr.style.color = _lastResult.Succeeded ? AliveStudioStyle.LiveRunning : new Color(1f, 0.48f, 0.42f);
            _resultCard.Add(hdr);

            for (int i = 0; i < _lastResult.Diagnostics.Count; i++)
            {
                var d = new Label($"• {_lastResult.Diagnostics[i]}");
                d.style.whiteSpace = WhiteSpace.Normal;
                d.style.fontSize = 10f;
                d.style.color = new Color(0.95f, 0.78f, 0.40f);
                d.style.marginTop = 2;
                _resultCard.Add(d);
            }

            if (!string.IsNullOrWhiteSpace(_lastResult.RawJson))
            {
                var jsonFold = new Foldout { text = "Inspect Generated Blueprint JSON", value = !_lastResult.Succeeded };
                jsonFold.style.marginTop = 6;
                var tf = new TextField { multiline = true, isReadOnly = true, value = _lastResult.RawJson };
                tf.style.whiteSpace = WhiteSpace.Normal;
                jsonFold.Add(tf);
                _resultCard.Add(jsonFold);
            }
        }

        private void SetStatus(string text, bool isError)
        {
            if (_statusLabel == null) return;
            _statusLabel.text = text;
            _statusLabel.style.color = isError ? new Color(1f, 0.45f, 0.4f) : new Color(0.75f, 0.92f, 0.78f);
        }
    }
}
