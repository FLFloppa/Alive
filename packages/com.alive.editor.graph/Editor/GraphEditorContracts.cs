#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Alive.Unity;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Editor.Graph
{
    public readonly struct GraphChildPort
    {
        public string PortLabel { get; }
        public ActivityNodeModel Child { get; }
        public Action RemoveAction { get; }
        public Action<int>? ReorderAction { get; }
        public Action<ActivityNodeModel>? ReplaceAction { get; }

        public GraphChildPort(
            string portLabel,
            ActivityNodeModel child,
            Action removeAction,
            Action<int>? reorderAction = null,
            Action<ActivityNodeModel>? replaceAction = null)
        {
            PortLabel = portLabel;
            Child = child;
            RemoveAction = removeAction;
            ReorderAction = reorderAction;
            ReplaceAction = replaceAction;
        }
    }

    /// <summary>
    /// Extensible visual descriptor contribution for any ActivityNodeModel subclass.
    /// Auto-discovered via UnityEditor.TypeCache with zero registration boilerplate.
    /// </summary>
    public interface IAliveGraphNodeDescriptor
    {
        Type NodeModelType { get; }
        string DisplayName { get; }
        string Category { get; }
        string Badge { get; }
        Color AccentColor { get; }
    }

    /// <summary>
    /// Open contribution allowing custom paradigm node models (e.g. FSM states, Utility options)
    /// to expose named child ports and attachment logic to the Node-Graph Editor.
    /// </summary>
    public interface IAliveGraphPortAdapter
    {
        bool CanHandle(ActivityNodeModel node);
        bool CanAcceptChildren(ActivityNodeModel node);
        void CollectChildPorts(ActivityNodeModel node, List<GraphChildPort> output);
        bool TryAttachChild(ActivityNodeModel parent, ActivityNodeModel child);
    }

    /// <summary>
    /// Optional custom UI Toolkit inspector renderer for a specific ActivityNodeModel type.
    /// </summary>
    public interface INodeInspectorRenderer
    {
        Type NodeModelType { get; }
        VisualElement CreateInspector(ActivityNodeModel node, SerializedProperty nodeProperty, Action onChanged);
    }

    /// <summary>
    /// Optional concise 1-line parameter summary rendered directly on compact graph node cards
    /// (e.g. "★ Campfire Rest", "👁 15m → Has Target", "3 states · 5 arrows").
    /// </summary>
    public interface IAliveNodeSummaryProvider
    {
        bool CanSummarize(ActivityNodeModel node);
        string GetSummary(ActivityNodeModel node);
    }

    /// <summary>
    /// Extensible Blueprint Starter Template discovered via TypeCache by Alive Graph Studio
    /// when starting a new empty Blueprint. Built-in templates and studio-specific templates are 100% equal.
    /// </summary>
    public interface IAliveBlueprintTemplate
    {
        string DisplayName { get; }
        string Badge { get; }
        string Description { get; }
        ActivityNodeModel CreateRoot();
    }

    /// <summary>
    /// Extensible external-asset portal handler (e.g. Sub-Blueprint node jumping directly
    /// into its referenced AliveBlueprintAsset, or custom user external table/dialogue asset nodes).
    /// Auto-discovered via TypeCache by AliveGraphContributionRegistry.
    /// </summary>
    public interface IAliveExternalAssetPortal
    {
        bool CanHandle(ActivityNodeModel node);
        string GetActionLabel(ActivityNodeModel node);
        void Open(ActivityNodeModel node);
    }

    /// <summary>
    /// Extensible seam allowing Graph Studio's What-If Live Scrubber to write tuned parameter overrides
    /// (such as Utility Option weights or inertia) back into any authoring ActivityNodeModel without
    /// coupling Alive.Editor.Graph to specific paradigm authoring assemblies.
    /// </summary>
    public interface IAliveWhatIfParameterApplier
    {
        bool CanApply(ActivityNodeModel model);
        bool TryApplyParameters(ActivityNodeModel model, IReadOnlyDictionary<string, float> parameterOverrides, out string summary);
    }

    /// <summary>
    /// Decoupled editor bridge connecting Graph Studio's Ctrl+K / Prompt toolbar trigger
    /// to the Natural Language -> Native Blueprint Compiler without adding LLM dependencies
    /// to Alive.Editor.Graph.
    /// </summary>
    public static class AlivePromptCompilerBridge
    {
        public static Action<AliveBlueprintAsset?, Action<ActivityNodeModel, string>>? OpenPromptCompilerHandler { get; set; }
    }

    internal sealed class SubBlueprintExternalPortal : IAliveExternalAssetPortal
    {
        public bool CanHandle(ActivityNodeModel node) => node is SubBlueprintNodeModel sub && sub.SubBlueprint != null;
        public string GetActionLabel(ActivityNodeModel node) => "Open Asset ↗";
        public void Open(ActivityNodeModel node)
        {
            if (node is SubBlueprintNodeModel sub && sub.SubBlueprint != null)
            {
                AliveBlueprintGraphWindow.OpenAsset(sub.SubBlueprint);
            }
        }
    }

    /// <summary>
    /// Extensible TypeCache registry discovering all ActivityNodeModel types, descriptors,
    /// port adapters, custom inspector renderers, external portals, and Blueprint templates equally.
    /// </summary>
    public static class AliveGraphContributionRegistry
    {
        private static bool _initialized;
        private static readonly Dictionary<Type, IAliveGraphNodeDescriptor> Descriptors = new Dictionary<Type, IAliveGraphNodeDescriptor>();
        private static readonly List<IAliveGraphPortAdapter> PortAdapters = new List<IAliveGraphPortAdapter>();
        private static readonly Dictionary<Type, INodeInspectorRenderer> Inspectors = new Dictionary<Type, INodeInspectorRenderer>();
        private static readonly List<IAliveNodeSummaryProvider> SummaryProviders = new List<IAliveNodeSummaryProvider>();
        private static readonly List<IAliveBlueprintTemplate> Templates = new List<IAliveBlueprintTemplate>();
        private static readonly List<IAliveExternalAssetPortal> ExternalPortals = new List<IAliveExternalAssetPortal>();
        private static readonly List<IAliveWhatIfParameterApplier> WhatIfAppliers = new List<IAliveWhatIfParameterApplier>();
        private static readonly ReflectionGraphPortAdapter FallbackPortAdapter = new ReflectionGraphPortAdapter();

        private static void EnsureInitialized()
        {
            if (_initialized) return;
            _initialized = true;

            foreach (var t in TypeCache.GetTypesDerivedFrom<IAliveGraphNodeDescriptor>())
            {
                if (t.IsAbstract || t.IsInterface || t.IsGenericType || t.GetConstructor(Type.EmptyTypes) == null) continue;
                try
                {
                    if (Activator.CreateInstance(t) is IAliveGraphNodeDescriptor desc)
                    {
                        Descriptors[desc.NodeModelType] = desc;
                    }
                }
                catch { }
            }

            foreach (var t in TypeCache.GetTypesDerivedFrom<IAliveGraphPortAdapter>())
            {
                if (t.IsAbstract || t.IsInterface || t.IsGenericType || t.GetConstructor(Type.EmptyTypes) == null) continue;
                try
                {
                    if (Activator.CreateInstance(t) is IAliveGraphPortAdapter adapter)
                    {
                        PortAdapters.Add(adapter);
                    }
                }
                catch { }
            }

            foreach (var t in TypeCache.GetTypesDerivedFrom<INodeInspectorRenderer>())
            {
                if (t.IsAbstract || t.IsInterface || t.IsGenericType || t.GetConstructor(Type.EmptyTypes) == null) continue;
                try
                {
                    if (Activator.CreateInstance(t) is INodeInspectorRenderer renderer)
                    {
                        Inspectors[renderer.NodeModelType] = renderer;
                    }
                }
                catch { }
            }

            foreach (var t in TypeCache.GetTypesDerivedFrom<IAliveNodeSummaryProvider>())
            {
                if (t.IsAbstract || t.IsInterface || t.IsGenericType || t.GetConstructor(Type.EmptyTypes) == null) continue;
                try
                {
                    if (Activator.CreateInstance(t) is IAliveNodeSummaryProvider provider)
                    {
                        SummaryProviders.Add(provider);
                    }
                }
                catch { }
            }

            foreach (var t in TypeCache.GetTypesDerivedFrom<IAliveBlueprintTemplate>())
            {
                if (t.IsAbstract || t.IsInterface || t.IsGenericType || t.GetConstructor(Type.EmptyTypes) == null) continue;
                try
                {
                    if (Activator.CreateInstance(t) is IAliveBlueprintTemplate tpl)
                    {
                        Templates.Add(tpl);
                    }
                }
                catch { }
            }

            Templates.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));

            foreach (var t in TypeCache.GetTypesDerivedFrom<IAliveExternalAssetPortal>())
            {
                if (t.IsAbstract || t.IsInterface || t.IsGenericType || t.GetConstructor(Type.EmptyTypes) == null) continue;
                try
                {
                    if (Activator.CreateInstance(t) is IAliveExternalAssetPortal portal)
                    {
                        ExternalPortals.Add(portal);
                    }
                }
                catch { }
            }

            foreach (var t in TypeCache.GetTypesDerivedFrom<IAliveWhatIfParameterApplier>())
            {
                if (t.IsAbstract || t.IsInterface || t.IsGenericType || t.GetConstructor(Type.EmptyTypes) == null) continue;
                try
                {
                    if (Activator.CreateInstance(t) is IAliveWhatIfParameterApplier applier)
                    {
                        WhatIfAppliers.Add(applier);
                    }
                }
                catch { }
            }
        }

        public static bool CanApplyWhatIfParameters(ActivityNodeModel model)
        {
            if (model == null) return false;
            EnsureInitialized();
            for (int i = 0; i < WhatIfAppliers.Count; i++)
            {
                if (WhatIfAppliers[i].CanApply(model)) return true;
            }

            return false;
        }

        public static bool TryApplyWhatIfParameters(
            ActivityNodeModel model,
            IReadOnlyDictionary<string, float> parameterOverrides,
            out string summary)
        {
            summary = string.Empty;
            if (model == null || parameterOverrides == null || parameterOverrides.Count == 0) return false;
            EnsureInitialized();
            for (int i = 0; i < WhatIfAppliers.Count; i++)
            {
                if (WhatIfAppliers[i].CanApply(model))
                {
                    return WhatIfAppliers[i].TryApplyParameters(model, parameterOverrides, out summary);
                }
            }

            return false;
        }

        public static bool TryFindExternalPortal(ActivityNodeModel node, out IAliveExternalAssetPortal portal)
        {
            EnsureInitialized();
            for (int i = 0; i < ExternalPortals.Count; i++)
            {
                if (ExternalPortals[i].CanHandle(node))
                {
                    portal = ExternalPortals[i];
                    return true;
                }
            }

            portal = null!;
            return false;
        }

        public static IReadOnlyList<IAliveBlueprintTemplate> GetAllTemplates()
        {
            EnsureInitialized();
            return Templates;
        }

        public static IReadOnlyList<Type> GetAllCreatableNodeModelTypes()
        {
            return TypeCache.GetTypesDerivedFrom<ActivityNodeModel>()
                .Where(t => !t.IsAbstract && !t.IsGenericType && t.GetConstructor(Type.EmptyTypes) != null)
                .OrderBy(t => GetCategory(t), StringComparer.Ordinal)
                .ThenBy(t => GetDisplayName(t), StringComparer.Ordinal)
                .ToArray();
        }

        public static string GetDisplayName(Type nodeType)
        {
            EnsureInitialized();
            if (Descriptors.TryGetValue(nodeType, out var desc)) return desc.DisplayName;
            var attr = nodeType.GetCustomAttribute<AliveNodeAttribute>();
            if (attr != null) return attr.DisplayName;
            string n = nodeType.Name;
            if (n.EndsWith("NodeModel", StringComparison.Ordinal)) n = n.Substring(0, n.Length - "NodeModel".Length);
            return n;
        }

        public static string GetCategory(Type nodeType)
        {
            EnsureInitialized();
            if (Descriptors.TryGetValue(nodeType, out var desc)) return desc.Category;
            var attr = nodeType.GetCustomAttribute<AliveNodeAttribute>();
            if (attr != null) return attr.Category;
            return "Custom";
        }

        public static string GetBadge(Type nodeType)
        {
            EnsureInitialized();
            if (Descriptors.TryGetValue(nodeType, out var desc)) return desc.Badge;
            var attr = nodeType.GetCustomAttribute<AliveNodeAttribute>();
            if (attr != null) return attr.Badge;
            return "NODE";
        }

        public static string GetTooltip(Type nodeType)
        {
            var attr = nodeType.GetCustomAttribute<AliveNodeAttribute>();
            return attr != null ? attr.Tooltip : string.Empty;
        }

        public static Color GetAccentColor(Type nodeType)
        {
            EnsureInitialized();
            Color raw;
            if (Descriptors.TryGetValue(nodeType, out var desc)) raw = desc.AccentColor;
            else
            {
                var attr = nodeType.GetCustomAttribute<AliveNodeAttribute>();
                raw = attr != null ? attr.ResolveAccentColor() : new Color(0.50f, 0.62f, 0.78f);
            }

            return Alive.Unity.Editor.AliveStudioStyle.HarmonizeAccent(raw);
        }

        public static IAliveGraphPortAdapter GetPortAdapter(ActivityNodeModel node)
        {
            EnsureInitialized();
            for (int i = 0; i < PortAdapters.Count; i++)
            {
                if (PortAdapters[i].CanHandle(node))
                {
                    return PortAdapters[i];
                }
            }

            return FallbackPortAdapter;
        }

        public static bool TryGetCustomInspector(Type nodeType, out INodeInspectorRenderer renderer)
        {
            EnsureInitialized();
            return Inspectors.TryGetValue(nodeType, out renderer!);
        }

        public static string GetNodeSummary(ActivityNodeModel node)
        {
            string own = node.GetEditorSummary();
            if (!string.IsNullOrWhiteSpace(own)) return own;

            EnsureInitialized();
            for (int i = 0; i < SummaryProviders.Count; i++)
            {
                if (SummaryProviders[i].CanSummarize(node))
                {
                    return SummaryProviders[i].GetSummary(node);
                }
            }

            return string.Empty;
        }

        /// <summary>
        /// Zero-boilerplate default adapter discovering [SerializeReference] ActivityNodeModel fields
        /// and List&lt;ActivityNodeModel&gt; fields on any user-defined node model.
        /// </summary>
        private sealed class ReflectionGraphPortAdapter : IAliveGraphPortAdapter
        {
            public bool CanHandle(ActivityNodeModel node) => true;

            public bool CanAcceptChildren(ActivityNodeModel node)
            {
                foreach (var f in GetSerializableFields(node.GetType()))
                {
                    if (typeof(ActivityNodeModel).IsAssignableFrom(f.FieldType)) return true;
                    if (typeof(IList<ActivityNodeModel>).IsAssignableFrom(f.FieldType)) return true;
                }

                return false;
            }

            public void CollectChildPorts(ActivityNodeModel node, List<GraphChildPort> output)
            {
                foreach (var f in GetSerializableFields(node.GetType()))
                {
                    if (typeof(ActivityNodeModel).IsAssignableFrom(f.FieldType))
                    {
                        if (f.GetValue(node) is ActivityNodeModel child)
                        {
                            var capturedField = f;
                            output.Add(new GraphChildPort(
                                capturedField.Name,
                                child,
                                () => capturedField.SetValue(node, null),
                                reorderAction: null,
                                replaceAction: replacement => capturedField.SetValue(node, replacement)));
                        }
                    }
                    else if (typeof(IList<ActivityNodeModel>).IsAssignableFrom(f.FieldType))
                    {
                        if (f.GetValue(node) is IList<ActivityNodeModel> list)
                        {
                            for (int i = 0; i < list.Count; i++)
                            {
                                var child = list[i];
                                if (child == null) continue;
                                var capturedList = list;
                                var capturedChild = child;
                                output.Add(new GraphChildPort(
                                    $"#{i}",
                                    capturedChild,
                                    () => capturedList.Remove(capturedChild),
                                    dir => MoveInList(capturedList, capturedChild, dir),
                                    replacement =>
                                    {
                                        int idx = capturedList.IndexOf(capturedChild);
                                        if (idx >= 0) capturedList[idx] = replacement;
                                    }));
                            }
                        }
                    }
                }
            }

            private static void MoveInList(IList<ActivityNodeModel> list, ActivityNodeModel item, int delta)
            {
                int idx = list.IndexOf(item);
                if (idx < 0) return;
                int target = idx + delta;
                if (target < 0 || target >= list.Count) return;
                list.RemoveAt(idx);
                list.Insert(target, item);
            }

            public bool TryAttachChild(ActivityNodeModel parent, ActivityNodeModel child)
            {
                foreach (var f in GetSerializableFields(parent.GetType()))
                {
                    if (typeof(IList<ActivityNodeModel>).IsAssignableFrom(f.FieldType))
                    {
                        if (f.GetValue(parent) is IList<ActivityNodeModel> list)
                        {
                            list.Add(child);
                            return true;
                        }
                    }
                    else if (typeof(ActivityNodeModel).IsAssignableFrom(f.FieldType))
                    {
                        f.SetValue(parent, child);
                        return true;
                    }
                }

                return false;
            }

            private static IEnumerable<FieldInfo> GetSerializableFields(Type type)
            {
                var cursor = type;
                while (cursor != null && cursor != typeof(ActivityNodeModel) && cursor != typeof(object))
                {
                    var fields = cursor.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                    for (int i = 0; i < fields.Length; i++)
                    {
                        var f = fields[i];
                        if (f.GetCustomAttribute<SerializeReference>() != null)
                        {
                            yield return f;
                        }
                    }

                    cursor = cursor.BaseType;
                }
            }
        }
    }
}
