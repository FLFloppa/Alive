#nullable enable
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Alive.Unity.Editor
{
    /// <summary>
    /// One-click progressive C# script generators under Assets/Create/Alive/... covering every
    /// extension tier: Instant Action, Simple Action, Zero-GC Stateful Action, Condition,
    /// Custom Fact Type &amp; Binding, Utility Consideration, EQS Filter/Scorer, and Composable Intent Channel.
    /// </summary>
    public static class AliveActionNodeTemplateCreator
    {
        [MenuItem("Assets/Create/Alive/Scripts/Instant Action Node", false, 80)]
        public static void CreateInstantActionNodeScript()
        {
            CreateScript(
                "Create Alive Instant Action Node",
                "MyInstantActionNode",
                (className, displayName) =>
$@"#nullable enable
using System;
using Alive.Core;
using Alive.Unity;
using UnityEngine;

[Serializable]
[AliveNode(""Custom/{displayName}"", Badge = ""ACT"", AccentHex = ""#5AA9E6"", Tooltip = ""One-shot custom gameplay action."")]
public sealed class {className} : AliveInstantActionNodeModel
{{
    // Inspector parameters:
    public float amount = 1f;

    public override string GetEditorSummary() => $""⚡ {{amount:0.#}}"";

    protected override bool Execute(in AliveAgentContext agent, in TickContext tick)
    {{
        // Tip: put [AliveCapability] on any MonoBehaviour on the same GameObject,
        // then resolve it here with zero setup boilerplate:
        // if (agent.TryResolve<MyWeaponComponent>(out var weapon)) weapon.Fire(amount);
        return true;
    }}
}}
");
        }

        [MenuItem("Assets/Create/Alive/Scripts/Multi-Tick Action Node", false, 81)]
        public static void CreateSimpleActionNodeScript()
        {
            CreateScript(
                "Create Alive Simple Multi-Tick Action Node",
                "MySimpleActionNode",
                (className, displayName) =>
$@"#nullable enable
using System;
using Alive.Core;
using Alive.Unity;
using UnityEngine;

[Serializable]
[AliveNode(""Custom/{displayName}"", Badge = ""ACT"", AccentHex = ""#5AA9E6"", Tooltip = ""Multi-tick custom gameplay action."")]
public sealed class {className} : AliveSimpleActionNodeModel
{{
    public override string GetEditorSummary() => ""▶ Custom Action"";

    protected override ActivityStatus OnEnter(in AliveAgentContext agent, in TickContext tick)
    {{
        // Start your gameplay behaviour on a [AliveCapability] component:
        // agent.Require<MyAbilityComponent>().BeginCast();
        return ActivityStatus.Running;
    }}

    protected override ActivityStatus OnTick(in AliveAgentContext agent, in TickContext tick)
    {{
        // Return Running while in progress, Succeeded when done, or Failed on interruption:
        // return agent.Require<MyAbilityComponent>().IsFinished ? ActivityStatus.Succeeded() : ActivityStatus.Running;
        return ActivityStatus.Succeeded();
    }}

    protected override void OnForceAbort(in AliveAgentContext agent, in TickContext tick, OutcomeTag reason)
    {{
        // Clean up immediately if interrupted by a higher-priority reflex or death:
        // if (agent.TryResolve<MyAbilityComponent>(out var ab)) ab.CancelCast();
    }}
}}
");
        }

        [MenuItem("Assets/Create/Alive/Scripts/Stateful Action Node (Zero-GC)", false, 82)]
        public static void CreateActionNodeScript()
        {
            CreateScript(
                "Create Alive Zero-GC Action Node Script",
                "MyCustomActionNode",
                (className, displayName) =>
$@"#nullable enable
using System;
using Alive.Core;
using Alive.Unity;
using UnityEngine;

[Serializable]
[AliveNode(""Custom/{displayName}"", Badge = ""ACT"", AccentHex = ""#5AA9E6"", Tooltip = ""Custom zero-GC stateful Alive action."")]
public sealed class {className} : AliveActionNodeModel<{className}.State>
{{
    // Add Inspector-editable parameters or typed Fact/Signal pickers here:
    // public Vector3FactRef targetPoint = new Vector3FactRef();
    public float durationSeconds = 1.5f;

    public override string GetEditorSummary() => $""▶ {{durationSeconds:0.#}}s"";

    // Per-agent runtime state (value-type struct -> zero GC allocations on hot tick path!)
    public struct State
    {{
        public double FinishAt;
    }}

    protected override State OnBind(IBindContext ctx)
    {{
        // Pre-bind capabilities, FactReader<T>/FactWriter<T>, or intent channels once here:
        // var body = ctx.Capabilities.Require<IUnityTransformCapability>();
        return default;
    }}

    protected override ActivityStatus OnEnter(ref State state, NodePath path, in TickContext tick)
    {{
        state.FinishAt = tick.Time.ElapsedSeconds + durationSeconds;
        return OnTick(ref state, path, in tick);
    }}

    protected override ActivityStatus OnTick(ref State state, NodePath path, in TickContext tick)
    {{
        if (tick.Time.ElapsedSeconds >= state.FinishAt)
        {{
            return ActivityStatus.Succeeded();
        }}

        tick.RequestWake(WakeHint.At(state.FinishAt));
        return ActivityStatus.Running;
    }}
}}
");
        }

        [MenuItem("Assets/Create/Alive/Scripts/Condition", false, 83)]
        public static void CreateConditionScript()
        {
            CreateScript(
                "Create Alive Custom Condition Script",
                "MyCustomConditionModel",
                (className, displayName) =>
$@"#nullable enable
using System;
using Alive.Core;
using Alive.Unity;
using Alive.Unity.Authoring;
using UnityEngine;

[Serializable]
public sealed class {className} : ConditionNodeModel
{{
    public float threshold = 0.5f;

    public override string GetSummary() => $""{displayName} ({{threshold:0.##}})"";

    public override IConditionDefinition Compile() => new Def(threshold);

    private sealed class Def : IConditionDefinition
    {{
        private readonly float _threshold;
        public Def(float threshold) => _threshold = threshold;
        public IConditionInstance Bind(IBindContext context) => new Inst(context.Capabilities, _threshold);

        private sealed class Inst : IConditionInstance
        {{
            private readonly ICapabilityResolver _caps;
            private readonly float _threshold;
            public Inst(ICapabilityResolver caps, float threshold) => (_caps, _threshold) = (caps, threshold);

            public bool Evaluate(in TickContext tick)
            {{
                // Evaluate against your [AliveCapability] or pre-bound FactReader<T>:
                return _threshold >= 0f;
            }}

            public void Dispose() {{ }}
        }}
    }}
}}
");
        }

        [MenuItem("Assets/Create/Alive/Scripts/Fact Type & Binding", false, 84)]
        public static void CreateCustomFactTypeScript()
        {
            CreateScript(
                "Create Alive Custom Fact Type & Binding Script",
                "CustomFactType",
                (className, displayName) =>
                {
                    string slug = className.ToLowerInvariant().Replace("factref", string.Empty).Replace("fact", string.Empty);
                    if (string.IsNullOrEmpty(slug)) slug = "custom";
                    string badge = slug.Length <= 5 ? slug.ToUpperInvariant() : slug.Substring(0, 5).ToUpperInvariant();
                    return
$@"#nullable enable
using System;
using Alive.Unity;
using UnityEngine;

// 1. Your domain value type (struct, ScriptableObject, or serializable class):
[Serializable]
public struct {className}Value
{{
    public string id;
    public int level;

    public override string ToString() => $""{{id}} ({{level}})"";
}}

// 2. Extensible Key Reference — automatically discovered by Key Library, Searchable Key Picker, and ClearAnyFact!
[Serializable]
[AliveKeyType(TypeId, DisplayName = ""{displayName} Fact"", Badge = ""{badge}"", Category = ""Custom Facts"", AccentHex = ""#6CC4FF"", SupportsPersistence = true)]
public sealed class {className}FactRef : AliveFactRef<{className}Value>
{{
    public const string TypeId = ""fact:game.{slug}"";
    public override string ExpectedKeyTypeId => TypeId;
}}

// 3. Extensible Fact Binding — automatically discovered by AliveAgentHost, SquadHost, Sub-Blueprints, and SetAnyFact!
[Serializable]
[AliveFactBinding(""{displayName} Value"", KeyTypeId = {className}FactRef.TypeId, QuickBindLabel = ""+ Set {displayName}"")]
public sealed class {className}FactBinding : AliveValueFactBinding<{className}Value, {className}FactRef> {{ }}
";
                });
        }

        [MenuItem("Assets/Create/Alive/Scripts/Utility Consideration", false, 85)]
        public static void CreateUtilityConsiderationScript()
        {
            CreateScript(
                "Create Alive Custom Utility Consideration Script",
                "MyUtilityConsiderationModel",
                (className, displayName) =>
$@"#nullable enable
using System;
using Alive.Core;
using Alive.Unity.Authoring;
using Alive.Utility;
using UnityEngine;

[Serializable]
public sealed class {className} : UtilityConsiderationModel
{{
    public AnimationCurve responseCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f);

    public override IConsiderationDefinition Compile() => new Def(""{displayName}"", new UnityAnimationCurveResponse(responseCurve));

    private sealed class Def : IConsiderationDefinition
    {{
        public string Name {{ get; }}
        private readonly IResponseCurve _curve;
        public Def(string name, IResponseCurve curve) => (Name, _curve) = (name, curve);

        public IConsiderationInstance Bind(IBindContext context) => new Inst(Name, context.Capabilities, _curve);

        private sealed class Inst : IConsiderationInstance
        {{
            public string Name {{ get; }}
            private readonly ICapabilityResolver _caps;
            private readonly IResponseCurve _curve;
            public Inst(string name, ICapabilityResolver caps, IResponseCurve curve) => (Name, _caps, _curve) = (name, caps, curve);

            public float Score(in TickContext tick)
            {{
                float rawNormalized01 = 0.5f; // Compute from your capability or FactReader<T>
                return _curve.Evaluate(rawNormalized01);
            }}

            public void Dispose() {{ }}
        }}
    }}
}}
");
        }

        [MenuItem("Assets/Create/Alive/Scripts/EQS Filter or Scorer", false, 86)]
        public static void CreateSpatialQueryStageScript()
        {
            CreateScript(
                "Create Alive Custom EQS Scorer Script",
                "MySpatialScorerModel",
                (className, displayName) =>
$@"#nullable enable
using System;
using Alive.Core;
using Alive.SpatialQuery;
using Alive.Unity.Authoring;
using UnityEngine;

// Automatically appears inside SpatialQueryNodeModel's Scorers [+] menu on equal footing with built-in scorers!
// (Inherit from SpatialFilterModel for hard pass/reject filters, or SpatialGeneratorModel for custom candidate shapes.)
[Serializable]
public sealed class {className} : SpatialScorerModel
{{
    public float weight = 1f;

    public override ISpatialScorerDefinition<Vector3> Compile() => new Def(weight);

    private sealed class Def : ISpatialScorerDefinition<Vector3>
    {{
        private readonly float _weight;
        public Def(float weight) => _weight = weight;

        public ISpatialScorerInstance<Vector3> Bind(IBindContext context) => new Inst(_weight);

        private sealed class Inst : ISpatialScorerInstance<Vector3>
        {{
            private readonly float _weight;
            public Inst(float weight) => _weight = weight;

            public float Score(in Vector3 candidate, in TickContext tick)
            {{
                // Return higher score for better tactical spots (0..1 * weight):
                return 0.5f * _weight;
            }}

            public void Dispose() {{ }}
        }}
    }}
}}
");
        }

        [MenuItem("Assets/Create/Alive/Scripts/Intent Channel Component", false, 87)]
        public static void CreateIntentChannelComponentScript()
        {
            CreateScript(
                "Create Alive Custom Intent Channel Component",
                "MyCombatIntentChannelComponent",
                (className, displayName) =>
$@"#nullable enable
using System;
using Alive.Core;
using Alive.Intents;
using Alive.Unity;
using UnityEngine;

// 1. Value-type Intent payload submitted by your AI actions (zero GC):
public readonly struct CustomActionIntent
{{
    public readonly bool Active;
    public readonly Vector3 AimPoint;

    public CustomActionIntent(bool active, Vector3 aimPoint)
    {{
        Active = active;
        AimPoint = aimPoint;
    }}
}}

public static class CustomIntentChannels
{{
    public static readonly ChannelKey<CustomActionIntent> Combat = new ChannelKey<CustomActionIntent>(""game.combat"");
}}

// 2. Composable Intent Channel Component: merges seamlessly with AliveNavMeshBodyComponent / AlivePathSteeringBodyComponent!
public sealed class {className} : MonoBehaviour, IAliveCapabilityContributor
{{
    public void ContributeCapabilities(AgentBuildOptions options)
    {{
        // ConfigureIntentArbitrator merges into the agent's shared IntentArbitrator without overwriting Locomotion/Look!
        options.ConfigureIntentArbitrator(builder =>
            builder.ChannelOrReplace(
                CustomIntentChannels.Combat,
                new HighestPriorityPolicy<CustomActionIntent>(),
                new CustomActuator(this)));
    }}

    private sealed class CustomActuator : IChannelActuator<CustomActionIntent>
    {{
        private readonly {className} _owner;
        public CustomActuator({className} owner) => _owner = owner;

        public void Apply(in CustomActionIntent intent, in SimulationTime time)
        {{
            if (intent.Active)
            {{
                // Apply winning arbitrated intent to your weapon/animation/gameplay controller!
            }}
        }}

        public void OnIdle(in SimulationTime time)
        {{
            // Called on ticks where no AI branch submitted an intent on this channel.
        }}
    }}
}}
");
        }

        [MenuItem("Assets/Create/Alive/Scripts/Smart Traversal Link", false, 88)]
        public static void CreateSmartTraversalLinkScript()
        {
            CreateScript(
                "Create Alive Custom Smart Traversal Link Script",
                "MySmartTraversalLink",
                (className, displayName) =>
$@"#nullable enable
using System.Collections.Generic;
using Alive.Core;
using Alive.Navigation;
using Alive.Unity;
using Alive.Unity.Navigation;
using UnityEngine;

/// <summary>
/// Custom Smart Traversal Link prefab component automatically discovered by AliveNavigationWorldComponent.
/// Implement EvaluateTraversal() for dynamic A* cost (e.g. live wait time / stamina / stealth)
/// and CreateTraversalActivity() for full Alive Activity execution (SoftStop + ForceAbort + Graph Studio tracing!).
/// </summary>
public sealed class {className} : MonoBehaviour, IAliveSmartLinkSource
{{
    public AliveNavigationWorldComponent? navigationWorld = null;
    public Transform? entryPoint = null;
    public Transform? exitPoint = null;
    public NavAbilityTagRef requiredAbility = new NavAbilityTagRef();
    public float estimatedSeconds = 1.5f;

    private void OnEnable()
    {{
        var world = navigationWorld != null ? navigationWorld : FindAnyObjectByType<AliveNavigationWorldComponent>();
        world?.RegisterSmartLinkSource(this);
    }}

    private void OnDisable()
    {{
        var world = navigationWorld != null ? navigationWorld : FindAnyObjectByType<AliveNavigationWorldComponent>();
        world?.UnregisterSmartLinkSource(this);
    }}

    public void RegisterLinks(AliveNavigationWorldComponent navWorld, List<INavigationLink> outputLinks)
    {{
        if (!isActiveAndEnabled || entryPoint == null || exitPoint == null) return;
        if (!navWorld.TrySnapEndpoint(entryPoint.position, 3.5f, null, out var entryNode, out var entryPose)) return;
        if (!navWorld.TrySnapEndpoint(exitPoint.position, 3.5f, null, out var exitNode, out var exitPose)) return;

        outputLinks.Add(new InterpolatedMotionTraversalLink(
            $""{{name}}_{displayName}"",
            entryNode,
            exitNode,
            entryPose,
            exitPose,
            requiredAbility.ToAbilityTag(),
            bidirectional: true,
            arcHeight: 0.6f,
            costMultiplier: estimatedSeconds));
    }}
}}
");
        }

        private static void CreateScript(
            string dialogTitle,
            string defaultFileName,
            System.Func<string, string, string> renderTemplate)
        {
            string folder = GetSelectedFolderPath();
            string path = EditorUtility.SaveFilePanelInProject(
                dialogTitle,
                defaultFileName,
                "cs",
                $"Choose a location and class name for {dialogTitle}.",
                folder);

            if (string.IsNullOrEmpty(path)) return;

            string className = Path.GetFileNameWithoutExtension(path).Replace(" ", string.Empty);
            string displayName = ObjectNames.NicifyVariableName(
                className
                    .Replace("NodeModel", string.Empty)
                    .Replace("ConditionModel", string.Empty)
                    .Replace("ConsiderationModel", string.Empty)
                    .Replace("ScorerModel", string.Empty)
                    .Replace("Component", string.Empty)
                    .Replace("Node", string.Empty));

            string content = renderTemplate(className, displayName);
            File.WriteAllText(path, content, new UTF8Encoding(false));
            AssetDatabase.Refresh();

            var asset = AssetDatabase.LoadAssetAtPath<MonoScript>(path);
            if (asset != null)
            {
                Selection.activeObject = asset;
                AssetDatabase.OpenAsset(asset);
            }
        }

        private static string GetSelectedFolderPath()
        {
            string path = "Assets";
            var obj = Selection.activeObject;
            if (obj != null)
            {
                string assetPath = AssetDatabase.GetAssetPath(obj);
                if (!string.IsNullOrEmpty(assetPath))
                {
                    path = Directory.Exists(assetPath) ? assetPath : Path.GetDirectoryName(assetPath)!.Replace('\\', '/');
                }
            }

            return path;
        }
    }
}
