#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Alive.BehaviorTree;
using Alive.Core;
using Alive.Editor.Graph;
using Alive.FSM;
using Alive.LLM;
using Alive.Unity;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Alive.Unity.Authoring.Editor
{
    public sealed class BlueprintAssemblyResult
    {
        public ActivityNodeModel? Root { get; }
        public IReadOnlyList<string> Errors { get; }
        public int NodeCount { get; }
        public string Summary { get; }
        public bool Succeeded => Root != null && Errors.Count == 0;

        public BlueprintAssemblyResult(ActivityNodeModel? root, IReadOnlyList<string> errors, int nodeCount, string summary)
        {
            Root = root;
            Errors = errors ?? Array.Empty<string>();
            NodeCount = nodeCount;
            Summary = summary ?? string.Empty;
        }
    }

    public sealed class PromptCompileResult
    {
        public bool Succeeded { get; }
        public ActivityNodeModel? Root { get; }
        public int AttemptsUsed { get; }
        public string RawJson { get; }
        public IReadOnlyList<string> Diagnostics { get; }
        public string Summary { get; }

        public PromptCompileResult(
            bool succeeded,
            ActivityNodeModel? root,
            int attemptsUsed,
            string rawJson,
            IReadOnlyList<string> diagnostics,
            string summary)
        {
            Succeeded = succeeded;
            Root = root;
            AttemptsUsed = attemptsUsed;
            RawJson = rawJson ?? string.Empty;
            Diagnostics = diagnostics ?? Array.Empty<string>();
            Summary = summary ?? string.Empty;
        }
    }

    /// <summary>
    /// Scans TypeCache for all available ActivityNodeModel types (built-in and user [AliveNode] classes)
    /// and serializes the chosen AliveKeyLibraryAsset into a compact, zero-hallucination LLM system prompt.
    /// </summary>
    public static class BlueprintSchemaCatalog
    {
        public static string BuildSystemPrompt(AliveKeyLibraryAsset? keyLibrary)
        {
            var sb = new StringBuilder(2048);
            sb.AppendLine("You are the Alive AI Blueprint Compiler. Translate the user's natural-language AI behavior description into ONE valid JSON object representing a native zero-GC Alive ActivityNodeModel tree.");
            sb.AppendLine("Return ONLY raw JSON (no markdown commentary outside the JSON object).");
            sb.AppendLine();
            sb.AppendLine("JSON NODE FORMAT:");
            sb.AppendLine("- Every node has: { \"type\": \"<NodeTypeName>\", \"id\": \"<snake_case_id>\", ... }");
            sb.AppendLine("- Container nodes:");
            sb.AppendLine("  * UtilitySelectorNodeModel: \"options\": [{ \"optionId\": \"...\", \"weight\": 1.0, \"inertiaBonus\": 0.12, \"minCommitSeconds\": 0.5, \"cooldownSeconds\": 0.0, \"considerations\": [ { \"kind\": \"float_curve\", \"fact\": \"<key>\", \"min\": 0, \"max\": 1, \"curve\": [[0,0],[1,1]] } | { \"kind\": \"bool_fact\", \"fact\": \"<key>\", \"trueScore\": 1, \"falseScore\": 0 } | { \"kind\": \"constant\", \"score\": 0.5 } ], \"activity\": <Node> }]");
            sb.AppendLine("  * FsmNodeModel: \"initialState\": \"<stateName>\", \"states\": [{ \"name\": \"...\", \"isTerminal\": false, \"activity\": <Node> }], \"transitions\": [{ \"from\": \"<stateName or empty for AnyState>\", \"to\": \"<stateName>\", \"interrupt\": \"SoftStop|ForceAbort\", \"trigger\": { \"kind\": \"bool_fact\", \"fact\": \"<key>\", \"expected\": true } | { \"kind\": \"float_compare\", \"fact\": \"<key>\", \"op\": \"LessThan|LessOrEqual|GreaterThan|GreaterOrEqual\", \"threshold\": 0.5 } | { \"kind\": \"on_completed\" } }]");
            sb.AppendLine("  * BtSelectorNodeModel / BtSequenceNodeModel / SequenceNodeModel / ParallelNodeModel: \"children\": [<Node>, ...]");
            sb.AppendLine("  * GuardNodeModel / BtGuardNodeModel: \"condition\": { \"kind\": \"bool_fact\", \"fact\": \"<key>\", \"expected\": true } | { \"kind\": \"float_compare\", \"fact\": \"<key>\", \"op\": \"...\", \"threshold\": 0.5 }, \"child\": <Node>");
            sb.AppendLine("  * RepeatForeverNodeModel / CooldownNodeModel / TimeoutNodeModel / RepeatCountNodeModel: \"child\": <Node>, plus optional \"cooldownSeconds\" / \"timeoutSeconds\" / \"count\"");
            sb.AppendLine("  * Leaf & custom nodes: pass primitive or key fields directly inside \"fields\": { \"durationSeconds\": 1.5, ... } or top-level properties.");
            sb.AppendLine();

            sb.AppendLine("AVAILABLE NODE TYPES (discovered dynamically via TypeCache):");
            var allTypes = AliveGraphContributionRegistry.GetAllCreatableNodeModelTypes();
            for (int i = 0; i < allTypes.Count; i++)
            {
                var t = allTypes[i];
                string disp = AliveGraphContributionRegistry.GetDisplayName(t);
                string tip = AliveGraphContributionRegistry.GetTooltip(t);
                sb.Append("- ").Append(t.Name).Append(" (").Append(disp).Append(')');
                if (!string.IsNullOrWhiteSpace(tip))
                {
                    sb.Append(": ").Append(tip);
                }

                sb.AppendLine();
            }

            sb.AppendLine();
            if (keyLibrary != null && keyLibrary.Entries.Count > 0)
            {
                sb.AppendLine("ALLOWED KEYS FROM KEY LIBRARY (STRICT — DO NOT INVENT KEYS NOT LISTED HERE):");
                var entries = keyLibrary.Entries;
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    sb.Append("- id=\"").Append(e.StableId)
                        .Append("\" name=\"").Append(e.DisplayName)
                        .Append("\" type=\"").Append(e.KeyTypeId)
                        .Append("\" group=\"").Append(e.Group).AppendLine("\"");
                }
            }
            else
            {
                sb.AppendLine("No Key Library was supplied; you may use concise snake_case fact IDs (e.g. \"combat.threat\", \"survival.health\").");
            }

            return sb.ToString();
        }
    }

    /// <summary>
    /// Deterministically assembles a JSON blueprint AST into real [SerializeReference] ActivityNodeModel
    /// instances bound strictly to AliveKeyLibraryAsset entries, then verifies compilation via Compile().
    /// </summary>
    public static class BlueprintJsonAssembler
    {
        public static BlueprintAssemblyResult Assemble(string rawResponse, AliveKeyLibraryAsset? keyLibrary)
        {
            var errors = new List<string>();
            string json = ExtractJsonObject(rawResponse);
            if (string.IsNullOrWhiteSpace(json))
            {
                errors.Add("Response did not contain a JSON object starting with '{' and ending with '}'.");
                return new BlueprintAssemblyResult(null, errors, 0, "Invalid JSON");
            }

            JObject rootObj;
            try
            {
                rootObj = JObject.Parse(json);
            }
            catch (Exception ex)
            {
                errors.Add($"JSON syntax error: {ex.Message}");
                return new BlueprintAssemblyResult(null, errors, 0, "JSON syntax error");
            }

            var typeMap = BuildNodeTypeLookup();
            int nodeCount = 0;
            var rootNode = AssembleNode(rootObj, keyLibrary, typeMap, errors, ref nodeCount, "$");

            if (rootNode == null || errors.Count > 0)
            {
                return new BlueprintAssemblyResult(null, errors, nodeCount, $"Assembly failed ({errors.Count} error(s))");
            }

            // Verify zero-error compilation into pure .NET IActivityDefinition!
            try
            {
                var compiled = rootNode.Compile();
                if (compiled == null)
                {
                    errors.Add("Compiled root IActivityDefinition returned null.");
                    return new BlueprintAssemblyResult(null, errors, nodeCount, "Compile returned null");
                }
            }
            catch (Exception ex)
            {
                errors.Add($"Blueprint compilation failed: {ex.Message}");
                return new BlueprintAssemblyResult(null, errors, nodeCount, "Compile error");
            }

            string rootName = AliveGraphContributionRegistry.GetDisplayName(rootNode.GetType());
            return new BlueprintAssemblyResult(
                rootNode,
                errors,
                nodeCount,
                $"{rootName} ({nodeCount} node{(nodeCount == 1 ? "" : "s")}, compiled cleanly)");
        }

        public static string ExtractJsonObject(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            int first = raw.IndexOf('{');
            int last = raw.LastIndexOf('}');
            if (first < 0 || last <= first) return string.Empty;
            return raw.Substring(first, last - first + 1);
        }

        private static Dictionary<string, Type> BuildNodeTypeLookup()
        {
            var map = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
            var types = AliveGraphContributionRegistry.GetAllCreatableNodeModelTypes();
            for (int i = 0; i < types.Count; i++)
            {
                var t = types[i];
                map[t.Name] = t;
                if (t.Name.EndsWith("NodeModel", StringComparison.Ordinal))
                {
                    string shortName = t.Name.Substring(0, t.Name.Length - "NodeModel".Length);
                    if (!map.ContainsKey(shortName)) map[shortName] = t;
                }

                string disp = AliveGraphContributionRegistry.GetDisplayName(t);
                if (!string.IsNullOrWhiteSpace(disp) && !map.ContainsKey(disp))
                {
                    map[disp] = t;
                }
            }

            return map;
        }

        private static ActivityNodeModel? AssembleNode(
            JObject obj,
            AliveKeyLibraryAsset? keyLibrary,
            Dictionary<string, Type> typeMap,
            List<string> errors,
            ref int nodeCount,
            string jsonPath)
        {
            string typeName = obj.Value<string>("type") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(typeName))
            {
                errors.Add($"{jsonPath}: Missing required \"type\" field.");
                return null;
            }

            if (!typeMap.TryGetValue(typeName.Trim(), out var nodeType))
            {
                errors.Add($"{jsonPath}: Unknown node type '{typeName}'. Use an exact ActivityNodeModel class name from the catalog.");
                return null;
            }

            if (!(Activator.CreateInstance(nodeType) is ActivityNodeModel instance))
            {
                errors.Add($"{jsonPath}: Could not instantiate '{nodeType.Name}'.");
                return null;
            }

            nodeCount++;
            string rawId = obj.Value<string>("id") ?? $"{nodeType.Name.ToLowerInvariant()}_{nodeCount}";
            instance.RawNodeId = rawId.Trim();

            switch (instance)
            {
                case UtilitySelectorNodeModel util:
                    PopulateUtility(util, obj, keyLibrary, typeMap, errors, ref nodeCount, jsonPath);
                    break;
                case FsmNodeModel fsm:
                    PopulateFsm(fsm, obj, keyLibrary, typeMap, errors, ref nodeCount, jsonPath);
                    break;
                case BtSelectorNodeModel btSel:
                    PopulateChildrenList(btSel.Children, obj, keyLibrary, typeMap, errors, ref nodeCount, jsonPath);
                    break;
                case BtSequenceNodeModel btSeq:
                    PopulateChildrenList(btSeq.Children, obj, keyLibrary, typeMap, errors, ref nodeCount, jsonPath);
                    break;
                case SequenceNodeModel seq:
                    PopulateChildrenList(seq.Children, obj, keyLibrary, typeMap, errors, ref nodeCount, jsonPath);
                    break;
                case ParallelNodeModel par:
                    PopulateChildrenList(par.Children, obj, keyLibrary, typeMap, errors, ref nodeCount, jsonPath);
                    break;
                case GuardNodeModel guard:
                    guard.condition = AssembleCondition(obj["condition"] as JObject, keyLibrary, errors, jsonPath + ".condition");
                    guard.Child = AssembleChildProperty(obj, "child", keyLibrary, typeMap, errors, ref nodeCount, jsonPath);
                    break;
                case BtGuardNodeModel btGuard:
                    btGuard.condition = AssembleCondition(obj["condition"] as JObject, keyLibrary, errors, jsonPath + ".condition");
                    btGuard.Child = AssembleChildProperty(obj, "child", keyLibrary, typeMap, errors, ref nodeCount, jsonPath);
                    break;
                case RepeatForeverNodeModel rep:
                    rep.Child = AssembleChildProperty(obj, "child", keyLibrary, typeMap, errors, ref nodeCount, jsonPath);
                    break;
                case CooldownNodeModel cd:
                    ApplyReflectionFields(cd, obj, keyLibrary, errors, jsonPath);
                    cd.Child = AssembleChildProperty(obj, "child", keyLibrary, typeMap, errors, ref nodeCount, jsonPath);
                    break;
                case TimeoutNodeModel to:
                    ApplyReflectionFields(to, obj, keyLibrary, errors, jsonPath);
                    to.Child = AssembleChildProperty(obj, "child", keyLibrary, typeMap, errors, ref nodeCount, jsonPath);
                    break;
                case RepeatCountNodeModel rc:
                    ApplyReflectionFields(rc, obj, keyLibrary, errors, jsonPath);
                    rc.Child = AssembleChildProperty(obj, "child", keyLibrary, typeMap, errors, ref nodeCount, jsonPath);
                    break;
                default:
                    // Open zero-privilege reflection binding for ALL built-in leaves AND custom user [AliveNode] types!
                    ApplyReflectionFields(instance, obj, keyLibrary, errors, jsonPath);
                    if (obj["child"] is JObject childObj)
                    {
                        var assembledChild = AssembleNode(childObj, keyLibrary, typeMap, errors, ref nodeCount, jsonPath + ".child");
                        if (assembledChild != null)
                        {
                            AliveGraphContributionRegistry.GetPortAdapter(instance).TryAttachChild(instance, assembledChild);
                        }
                    }

                    break;
            }

            return instance;
        }

        private static void PopulateUtility(
            UtilitySelectorNodeModel util,
            JObject obj,
            AliveKeyLibraryAsset? keyLibrary,
            Dictionary<string, Type> typeMap,
            List<string> errors,
            ref int nodeCount,
            string jsonPath)
        {
            if (!(obj["options"] is JArray optionsArr) || optionsArr.Count == 0)
            {
                errors.Add($"{jsonPath}: UtilitySelectorNodeModel requires a non-empty \"options\" array.");
                return;
            }

            for (int i = 0; i < optionsArr.Count; i++)
            {
                if (!(optionsArr[i] is JObject optObj)) continue;
                string optPath = $"{jsonPath}.options[{i}]";
                string optId = optObj.Value<string>("optionId") ?? optObj.Value<string>("name") ?? $"Option_{i + 1}";

                var entry = new UtilityOptionEntryModel
                {
                    optionId = optId,
                    weight = optObj.Value<float?>("weight") ?? 1.0f,
                    inertiaBonus = optObj.Value<float?>("inertiaBonus") ?? 0.1f,
                    minCommitSeconds = optObj.Value<double?>("minCommitSeconds") ?? 0.0,
                    cooldownSeconds = optObj.Value<double?>("cooldownSeconds") ?? 0.0,
                    considerations = new List<UtilityConsiderationModel>()
                };

                if (optObj["considerations"] is JArray consArr)
                {
                    for (int c = 0; c < consArr.Count; c++)
                    {
                        if (!(consArr[c] is JObject cObj)) continue;
                        var cons = AssembleConsideration(cObj, keyLibrary, errors, $"{optPath}.considerations[{c}]");
                        if (cons != null) entry.considerations.Add(cons);
                    }
                }

                if (entry.considerations.Count == 0)
                {
                    entry.considerations.Add(new ConstantConsiderationModel { score = 0.5f });
                }

                if (optObj["activity"] is JObject actObj)
                {
                    entry.activity = AssembleNode(actObj, keyLibrary, typeMap, errors, ref nodeCount, optPath + ".activity");
                }
                else
                {
                    entry.activity = new DelayNodeModel { RawNodeId = optId.ToLowerInvariant().Replace(' ', '_') };
                }

                util.Options.Add(entry);
            }
        }

        private static UtilityConsiderationModel? AssembleConsideration(
            JObject cObj,
            AliveKeyLibraryAsset? keyLibrary,
            List<string> errors,
            string jsonPath)
        {
            string kind = (cObj.Value<string>("kind") ?? "constant").Trim().ToLowerInvariant();
            if (kind == "float_curve" || kind == "float" || kind == "float_fact")
            {
                string keyName = cObj.Value<string>("fact") ?? string.Empty;
                var model = new FloatFactCurveConsiderationModel
                {
                    minInput = cObj.Value<float?>("min") ?? 0f,
                    maxInput = cObj.Value<float?>("max") ?? 1f
                };

                if (!TryBindFactRef(model.fact, keyName, FloatFactRef.TypeId, keyLibrary, errors, jsonPath))
                {
                    return null;
                }

                if (cObj["curve"] is JArray pts && pts.Count >= 2)
                {
                    var keys = new List<Keyframe>(pts.Count);
                    for (int i = 0; i < pts.Count; i++)
                    {
                        if (pts[i] is JArray pair && pair.Count >= 2)
                        {
                            keys.Add(new Keyframe(pair[0].Value<float>(), pair[1].Value<float>()));
                        }
                    }

                    if (keys.Count >= 2)
                    {
                        model.responseCurve = new AnimationCurve(keys.ToArray());
                    }
                }

                return model;
            }

            if (kind == "bool_fact" || kind == "bool")
            {
                string keyName = cObj.Value<string>("fact") ?? string.Empty;
                var model = new BoolFactConsiderationModel
                {
                    trueScore = cObj.Value<float?>("trueScore") ?? 1f,
                    falseScore = cObj.Value<float?>("falseScore") ?? 0f
                };
                if (!TryBindFactRef(model.fact, keyName, BoolFactRef.TypeId, keyLibrary, errors, jsonPath))
                {
                    return null;
                }

                return model;
            }

            return new ConstantConsiderationModel { score = Mathf.Clamp01(cObj.Value<float?>("score") ?? 0.5f) };
        }

        private static void PopulateFsm(
            FsmNodeModel fsm,
            JObject obj,
            AliveKeyLibraryAsset? keyLibrary,
            Dictionary<string, Type> typeMap,
            List<string> errors,
            ref int nodeCount,
            string jsonPath)
        {
            if (!(obj["states"] is JArray statesArr) || statesArr.Count == 0)
            {
                errors.Add($"{jsonPath}: FsmNodeModel requires a non-empty \"states\" array.");
                return;
            }

            var guidByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < statesArr.Count; i++)
            {
                if (!(statesArr[i] is JObject stObj)) continue;
                string stPath = $"{jsonPath}.states[{i}]";
                string name = stObj.Value<string>("name") ?? $"State_{i + 1}";
                var st = new FsmStateEntryModel
                {
                    displayName = name,
                    isTerminal = stObj.Value<bool?>("isTerminal") ?? false
                };
                st.EnsureGuid();

                if (stObj["activity"] is JObject actObj)
                {
                    st.activity = AssembleNode(actObj, keyLibrary, typeMap, errors, ref nodeCount, stPath + ".activity");
                }
                else
                {
                    st.activity = new DelayNodeModel { RawNodeId = name.ToLowerInvariant().Replace(' ', '_') };
                }

                fsm.States.Add(st);
                guidByName[name] = st.stateGuid;
            }

            string initialName = obj.Value<string>("initialState") ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(initialName) && guidByName.TryGetValue(initialName, out var initGuid))
            {
                fsm.InitialStateGuid = initGuid;
            }
            else if (fsm.States.Count > 0)
            {
                fsm.InitialStateGuid = fsm.States[0].stateGuid;
            }

            if (obj["transitions"] is JArray trArr)
            {
                for (int i = 0; i < trArr.Count; i++)
                {
                    if (!(trArr[i] is JObject trObj)) continue;
                    string trPath = $"{jsonPath}.transitions[{i}]";
                    string fromName = trObj.Value<string>("from") ?? string.Empty;
                    string toName = trObj.Value<string>("to") ?? string.Empty;

                    if (string.IsNullOrWhiteSpace(toName) || !guidByName.TryGetValue(toName, out var toGuid))
                    {
                        errors.Add($"{trPath}: Unknown target FSM state '{toName}'.");
                        continue;
                    }

                    string fromGuid = string.Empty;
                    if (!string.IsNullOrWhiteSpace(fromName))
                    {
                        if (!guidByName.TryGetValue(fromName, out fromGuid!))
                        {
                            errors.Add($"{trPath}: Unknown source FSM state '{fromName}'.");
                            continue;
                        }
                    }

                    var trigger = AssembleTrigger(trObj["trigger"] as JObject, keyLibrary, errors, trPath + ".trigger");
                    var interrupt = string.Equals(trObj.Value<string>("interrupt"), "ForceAbort", StringComparison.OrdinalIgnoreCase)
                        ? FsmInterruptMode.ForceAbort
                        : FsmInterruptMode.SoftStop;

                    fsm.Transitions.Add(new FsmTransitionEntryModel
                    {
                        fromStateGuid = fromGuid,
                        toStateGuid = toGuid,
                        trigger = trigger,
                        interruptMode = interrupt
                    });
                }
            }
        }

        private static FsmTransitionTriggerModel AssembleTrigger(
            JObject? trigObj,
            AliveKeyLibraryAsset? keyLibrary,
            List<string> errors,
            string jsonPath)
        {
            if (trigObj == null) return new OnStateCompletedTriggerModel();
            string kind = (trigObj.Value<string>("kind") ?? "on_completed").Trim().ToLowerInvariant();

            if (kind == "bool_fact" || kind == "bool")
            {
                var bt = new BoolFactTriggerModel { expectedValue = trigObj.Value<bool?>("expected") ?? true };
                TryBindFactRef(bt.fact, trigObj.Value<string>("fact") ?? string.Empty, BoolFactRef.TypeId, keyLibrary, errors, jsonPath);
                return bt;
            }

            if (kind == "float_compare" || kind == "float")
            {
                var ft = new FloatFactTriggerModel
                {
                    comparison = ParseComparisonOp(trigObj.Value<string>("op")),
                    threshold = trigObj.Value<float?>("threshold") ?? 0.5f
                };
                TryBindFactRef(ft.fact, trigObj.Value<string>("fact") ?? string.Empty, FloatFactRef.TypeId, keyLibrary, errors, jsonPath);
                return ft;
            }

            return new OnStateCompletedTriggerModel();
        }

        private static ConditionNodeModel AssembleCondition(
            JObject? condObj,
            AliveKeyLibraryAsset? keyLibrary,
            List<string> errors,
            string jsonPath)
        {
            if (condObj == null) return new AlwaysTrueConditionModel();
            string kind = (condObj.Value<string>("kind") ?? "always").Trim().ToLowerInvariant();

            if (kind == "bool_fact" || kind == "bool")
            {
                var bc = new BoolFactConditionModel { expectedValue = condObj.Value<bool?>("expected") ?? true };
                TryBindFactRef(bc.fact, condObj.Value<string>("fact") ?? string.Empty, BoolFactRef.TypeId, keyLibrary, errors, jsonPath);
                return bc;
            }

            if (kind == "float_compare" || kind == "float")
            {
                var fc = new CompareFloatConditionModel
                {
                    comparison = ParseComparisonOp(condObj.Value<string>("op")),
                    threshold = condObj.Value<float?>("threshold") ?? 0.5f
                };
                TryBindFactRef(fc.fact, condObj.Value<string>("fact") ?? string.Empty, FloatFactRef.TypeId, keyLibrary, errors, jsonPath);
                return fc;
            }

            return new AlwaysTrueConditionModel();
        }

        private static void PopulateChildrenList(
            List<ActivityNodeModel> target,
            JObject obj,
            AliveKeyLibraryAsset? keyLibrary,
            Dictionary<string, Type> typeMap,
            List<string> errors,
            ref int nodeCount,
            string jsonPath)
        {
            if (!(obj["children"] is JArray arr)) return;
            for (int i = 0; i < arr.Count; i++)
            {
                if (arr[i] is JObject childObj)
                {
                    var child = AssembleNode(childObj, keyLibrary, typeMap, errors, ref nodeCount, $"{jsonPath}.children[{i}]");
                    if (child != null) target.Add(child);
                }
            }
        }

        private static ActivityNodeModel? AssembleChildProperty(
            JObject obj,
            string propName,
            AliveKeyLibraryAsset? keyLibrary,
            Dictionary<string, Type> typeMap,
            List<string> errors,
            ref int nodeCount,
            string jsonPath)
        {
            if (obj[propName] is JObject childObj)
            {
                return AssembleNode(childObj, keyLibrary, typeMap, errors, ref nodeCount, $"{jsonPath}.{propName}");
            }

            return new DelayNodeModel { RawNodeId = "step" };
        }

        private static void ApplyReflectionFields(
            object target,
            JObject obj,
            AliveKeyLibraryAsset? keyLibrary,
            List<string> errors,
            string jsonPath)
        {
            var fieldsObj = obj["fields"] as JObject;
            var cursor = target.GetType();
            while (cursor != null && cursor != typeof(ActivityNodeModel) && cursor != typeof(object))
            {
                var fields = cursor.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                for (int i = 0; i < fields.Length; i++)
                {
                    var f = fields[i];
                    JToken? token = fieldsObj?[f.Name] ?? obj[f.Name];
                    if (token == null || token.Type == JTokenType.Null) continue;

                    if (typeof(AliveKeyRefBase).IsAssignableFrom(f.FieldType))
                    {
                        var keyRef = f.GetValue(target) as AliveKeyRefBase ?? Activator.CreateInstance(f.FieldType) as AliveKeyRefBase;
                        if (keyRef != null)
                        {
                            string requested = token.Type == JTokenType.String ? token.Value<string>() ?? string.Empty : string.Empty;
                            TryBindFactRef(keyRef, requested, keyRef.ExpectedKeyTypeId, keyLibrary, errors, $"{jsonPath}.{f.Name}");
                            f.SetValue(target, keyRef);
                        }

                        continue;
                    }

                    try
                    {
                        if (f.FieldType == typeof(float)) f.SetValue(target, token.Value<float>());
                        else if (f.FieldType == typeof(double)) f.SetValue(target, token.Value<double>());
                        else if (f.FieldType == typeof(int)) f.SetValue(target, token.Value<int>());
                        else if (f.FieldType == typeof(bool)) f.SetValue(target, token.Value<bool>());
                        else if (f.FieldType == typeof(string)) f.SetValue(target, token.Value<string>() ?? string.Empty);
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"{jsonPath}.{f.Name}: Failed to assign value '{token}': {ex.Message}");
                    }
                }

                cursor = cursor.BaseType;
            }
        }

        private static bool TryBindFactRef(
            AliveKeyRefBase keyRef,
            string requestedKey,
            string expectedKeyTypeId,
            AliveKeyLibraryAsset? keyLibrary,
            List<string> errors,
            string jsonPath)
        {
            if (string.IsNullOrWhiteSpace(requestedKey))
            {
                errors.Add($"{jsonPath}: Missing required key reference (expected type '{expectedKeyTypeId}').");
                return false;
            }

            string trimmed = requestedKey.Trim();
            if (keyLibrary != null && keyLibrary.Entries.Count > 0)
            {
                AliveKeyEntry? match = keyLibrary.FindByStableId(trimmed);
                if (match == null)
                {
                    var entries = keyLibrary.Entries;
                    for (int i = 0; i < entries.Count; i++)
                    {
                        if (string.Equals(entries[i].DisplayName, trimmed, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(entries[i].StableId, trimmed, StringComparison.OrdinalIgnoreCase))
                        {
                            match = entries[i];
                            break;
                        }
                    }
                }

                if (match == null)
                {
                    var available = new List<string>(keyLibrary.Entries.Count);
                    for (int i = 0; i < keyLibrary.Entries.Count; i++)
                    {
                        available.Add($"{keyLibrary.Entries[i].DisplayName} ({keyLibrary.Entries[i].StableId})");
                    }

                    errors.Add($"{jsonPath}: Unknown key '{trimmed}' not found in Key Library '{keyLibrary.name}'. Allowed keys: [{string.Join(", ", available)}].");
                    return false;
                }

                if (!string.Equals(match.KeyTypeId, expectedKeyTypeId, StringComparison.Ordinal))
                {
                    errors.Add($"{jsonPath}: Key '{match.DisplayName}' has type '{match.KeyTypeId}', but '{expectedKeyTypeId}' was expected.");
                    return false;
                }

                keyRef.SetLibraryEntry(keyLibrary, match);
                return true;
            }

            // No KeyLibrary provided -> bind as code key
            keyRef.SetCodeKey(trimmed, trimmed);
            return true;
        }

        private static AliveComparisonOp ParseComparisonOp(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return AliveComparisonOp.GreaterOrEqual;
            switch (raw!.Trim().ToLowerInvariant())
            {
                case "<":
                case "lt":
                case "lessthan":
                    return AliveComparisonOp.LessThan;
                case "<=":
                case "lte":
                case "lessorequal":
                    return AliveComparisonOp.LessOrEqual;
                case ">":
                case "gt":
                case "greaterthan":
                    return AliveComparisonOp.GreaterThan;
                case ">=":
                case "gte":
                case "greaterorequal":
                    return AliveComparisonOp.GreaterOrEqual;
                case "==":
                case "eq":
                case "equal":
                    return AliveComparisonOp.Equal;
                case "!=":
                case "neq":
                case "notequal":
                    return AliveComparisonOp.NotEqual;
                default:
                    return AliveComparisonOp.GreaterOrEqual;
            }
        }
    }

    /// <summary>
    /// Compiles natural language prompts into verified, native zero-GC Alive Blueprints via any ILlmClient,
    /// using an automatic validation-and-repair loop (up to maxRepairAttempts) so broken JSON or hallucinated
    /// key names are corrected before touching the Blueprint asset.
    /// </summary>
    public static class BlueprintPromptCompiler
    {
        public static async Task<PromptCompileResult> CompileAsync(
            string userPrompt,
            AliveKeyLibraryAsset? keyLibrary,
            ILlmClient client,
            int maxRepairAttempts = 2,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(userPrompt))
            {
                return new PromptCompileResult(false, null, 0, string.Empty, new[] { "Prompt must not be empty." }, "Empty prompt");
            }

            if (client == null)
            {
                throw new ArgumentNullException(nameof(client));
            }

            string systemPrompt = BlueprintSchemaCatalog.BuildSystemPrompt(keyLibrary);
            var messages = new List<LlmMessage>
            {
                new LlmMessage("user", userPrompt.Trim())
            };

            var allDiagnostics = new List<string>();
            string lastRaw = string.Empty;
            int maxTotalAttempts = Math.Max(1, maxRepairAttempts + 1);

            for (int attempt = 1; attempt <= maxTotalAttempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var response = await client.CompleteAsync(new LlmRequest(systemPrompt, messages), cancellationToken);
                lastRaw = response.AssistantText;

                var assembled = BlueprintJsonAssembler.Assemble(lastRaw, keyLibrary);
                if (assembled.Succeeded && assembled.Root != null)
                {
                    return new PromptCompileResult(
                        true,
                        assembled.Root,
                        attempt,
                        BlueprintJsonAssembler.ExtractJsonObject(lastRaw),
                        allDiagnostics,
                        $"{assembled.Summary} (attempt {attempt}/{maxTotalAttempts})");
                }

                string errorSummary = string.Join("\n- ", assembled.Errors);
                allDiagnostics.Add($"Attempt {attempt}: {string.Join("; ", assembled.Errors)}");

                if (attempt < maxTotalAttempts)
                {
                    messages.Add(new LlmMessage("assistant", lastRaw));
                    messages.Add(new LlmMessage(
                        "user",
                        $"The JSON Blueprint failed Alive validation with the following errors:\n- {errorSummary}\n\nPlease fix every error and return ONLY the corrected raw JSON object."));
                }
            }

            return new PromptCompileResult(
                false,
                null,
                maxTotalAttempts,
                lastRaw,
                allDiagnostics,
                $"Compilation failed after {maxTotalAttempts} attempt(s).");
        }
    }
}
