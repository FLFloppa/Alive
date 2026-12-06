#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;
using Alive.Unity;
using Alive.Unity.Editor;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Editor.Graph
{
    /// <summary>
    /// Zero-coupling live runtime snapshot captured from an active AliveAgentHost in Play Mode.
    /// Uses strictly Alive.Core contracts (IActivityInstance, IActivityHierarchy, IDiagnosticInspectable)
    /// so Alive.Editor.Graph stays 100% decoupled from FSM, Utility, BT, or GOAP assemblies.
    /// </summary>
    public sealed class LiveGraphRuntimeSnapshot
    {
        private readonly Dictionary<string, List<IActivityInstance>> _byLastSegment =
            new Dictionary<string, List<IActivityInstance>>(StringComparer.Ordinal);
        private readonly Dictionary<string, IActivityInstance> _byFullPath =
            new Dictionary<string, IActivityInstance>(StringComparer.Ordinal);

        public AliveAgentHost? Host { get; }
        public AgentRuntime? Runtime { get; }
        public bool IsTimeTravel { get; }
        public AliveTimeTravelFrame? TimeTravelFrame { get; }
        public IReadOnlyDictionary<string, IActivityInstance> ByFullPath => _byFullPath;

        private LiveGraphRuntimeSnapshot(AliveAgentHost host, AgentRuntime runtime)
        {
            Host = host;
            Runtime = runtime;
            IsTimeTravel = false;
            CollectRecursive(runtime.RootInstance);
        }

        private LiveGraphRuntimeSnapshot(AliveTimeTravelFrame frame)
        {
            IsTimeTravel = true;
            TimeTravelFrame = frame;

            foreach (var kv in frame.NodePhases)
            {
                frame.NodeOutcomes.TryGetValue(kv.Key, out var outcome);
                frame.NodeDiagnostics.TryGetValue(kv.Key, out var diag);
                var proxy = new HistoricalActivityProxy(kv.Key, kv.Value, outcome, diag);
                RegisterProxy(proxy);
            }

            foreach (var kv in frame.NodeDiagnostics)
            {
                if (_byFullPath.ContainsKey(kv.Key)) continue;
                var proxy = new HistoricalActivityProxy(kv.Key, ActivityPhase.Running, default, kv.Value);
                RegisterProxy(proxy);
            }
        }

        public static LiveGraphRuntimeSnapshot? Capture(AliveAgentHost? host)
        {
            if (host == null || host.Runtime == null) return null;
            return new LiveGraphRuntimeSnapshot(host, host.Runtime);
        }

        public static LiveGraphRuntimeSnapshot FromTimeTravel(AliveTimeTravelFrame frame)
            => new LiveGraphRuntimeSnapshot(frame);

        private void RegisterProxy(IActivityInstance inst)
        {
            string full = inst.Path.FullPath;
            _byFullPath[full] = inst;
            string last = ExtractLastSegment(full);
            if (!_byLastSegment.TryGetValue(last, out var list))
            {
                list = new List<IActivityInstance>(2);
                _byLastSegment[last] = list;
            }

            list.Add(inst);
        }

        private sealed class HistoricalActivityProxy : IActivityInstance, IDiagnosticInspectable
        {
            private readonly Dictionary<string, string>? _diag;
            public NodePath Path { get; }
            public ActivityPhase Phase { get; }
            public ActivityOutcome LastOutcome { get; }

            public HistoricalActivityProxy(string fullPath, ActivityPhase phase, ActivityOutcome outcome, Dictionary<string, string>? diag)
            {
                Path = ParsePath(fullPath);
                Phase = phase;
                LastOutcome = outcome;
                _diag = diag;
            }

            public ActivityStatus Enter(in TickContext tick) => ActivityStatus.Running;
            public ActivityStatus Tick(in TickContext tick) => ActivityStatus.Running;
            public ActivityStatus RequestStop(in TickContext tick, OutcomeTag reason = default) => ActivityStatus.Stopped(reason);
            public void ForceAbort(in TickContext tick, OutcomeTag reason = default) { }
            public void Dispose() { }

            public void WriteDiagnostics(IDiagnosticWriter writer)
            {
                if (_diag == null) return;
                foreach (var kv in _diag)
                {
                    writer.WriteField(kv.Key, kv.Value);
                }
            }

            private static NodePath ParsePath(string fullPath)
            {
                if (string.IsNullOrEmpty(fullPath)) return NodePath.Root(new NodeId("root"));
                var parts = fullPath.Split('/');
                var path = NodePath.Root(new NodeId(parts[0]));
                for (int i = 1; i < parts.Length; i++)
                {
                    if (!string.IsNullOrEmpty(parts[i])) path = path.Append(new NodeId(parts[i]));
                }

                return path;
            }
        }

        private void CollectRecursive(IActivityInstance inst)
        {
            if (inst == null) return;

            string full = inst.Path.FullPath;
            _byFullPath[full] = inst;

            string last = ExtractLastSegment(full);
            if (!_byLastSegment.TryGetValue(last, out var list))
            {
                list = new List<IActivityInstance>(2);
                _byLastSegment[last] = list;
            }

            list.Add(inst);

            if (inst is IActivityHierarchy hierarchy)
            {
                int count = hierarchy.ChildCount;
                for (int i = 0; i < count; i++)
                {
                    CollectRecursive(hierarchy.GetChild(i));
                }
            }
        }

        public IActivityInstance? FindInstance(string nodeId, string? ancestorHint = null)
        {
            if (string.IsNullOrWhiteSpace(nodeId)) return null;
            if (!_byLastSegment.TryGetValue(nodeId, out var candidates) || candidates.Count == 0)
            {
                return null;
            }

            if (candidates.Count == 1)
            {
                return candidates[0];
            }

            // Disambiguate duplicate NodeIds using ancestorHint (e.g. parent NodeId or state/option label)
            if (!string.IsNullOrWhiteSpace(ancestorHint))
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (candidates[i].Path.FullPath.IndexOf(ancestorHint, StringComparison.Ordinal) >= 0)
                    {
                        return candidates[i];
                    }
                }
            }

            // Prefer currently active instance if multiple exist
            for (int i = 0; i < candidates.Count; i++)
            {
                var p = candidates[i].Phase;
                if (p == ActivityPhase.Running || p == ActivityPhase.Stopping)
                {
                    return candidates[i];
                }
            }

            return candidates[0];
        }

        public static void ReadDiagnostics(IActivityInstance instance, Dictionary<string, string> output)
        {
            output.Clear();
            if (instance is IDiagnosticInspectable inspectable)
            {
                inspectable.WriteDiagnostics(new DictDiagnosticWriter(output));
            }
        }

        public static (Color BorderColor, Color BadgeBg, string BadgeText, bool IsActive) GetStatusVisuals(IActivityInstance instance)
        {
            switch (instance.Phase)
            {
                case ActivityPhase.Running:
                    return (
                        new Color(0.24f, 0.90f, 0.48f),
                        new Color(0.14f, 0.46f, 0.26f),
                        "● RUNNING",
                        true);

                case ActivityPhase.Stopping:
                    return (
                        new Color(1.0f, 0.72f, 0.16f),
                        new Color(0.55f, 0.38f, 0.08f),
                        "◐ STOPPING",
                        true);

                case ActivityPhase.Completed:
                    return instance.LastOutcome.Kind switch
                    {
                        CompletionKind.Succeeded => (
                            new Color(0.32f, 0.76f, 0.98f),
                            new Color(0.14f, 0.34f, 0.48f),
                            "✓ OK",
                            false),
                        CompletionKind.Failed => (
                            new Color(0.96f, 0.36f, 0.34f),
                            new Color(0.52f, 0.16f, 0.16f),
                            "✗ FAILED",
                            false),
                        CompletionKind.Stopped => (
                            new Color(0.62f, 0.66f, 0.74f),
                            new Color(0.26f, 0.28f, 0.34f),
                            "■ STOPPED",
                            false),
                        CompletionKind.Aborted => (
                            new Color(0.92f, 0.48f, 0.28f),
                            new Color(0.46f, 0.22f, 0.14f),
                            "⚡ ABORTED",
                            false),
                        _ => (
                            new Color(0.45f, 0.48f, 0.54f),
                            new Color(0.22f, 0.24f, 0.28f),
                            "DONE",
                            false)
                    };

                default:
                    return (
                        new Color(0.28f, 0.30f, 0.35f),
                        new Color(0.18f, 0.19f, 0.22f),
                        "IDLE",
                        false);
            }
        }

        private static string ExtractLastSegment(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) return string.Empty;
            int slash = fullPath.LastIndexOf('/');
            return slash >= 0 && slash + 1 < fullPath.Length ? fullPath.Substring(slash + 1) : fullPath;
        }

        private sealed class DictDiagnosticWriter : IDiagnosticWriter
        {
            private readonly Dictionary<string, string> _dict;
            public DictDiagnosticWriter(Dictionary<string, string> dict) => _dict = dict;
            public void WriteField(string name, string value) => _dict[name] = value;
            public void BeginSection(string name) { }
            public void EndSection() { }
        }
    }

    /// <summary>
    /// Host services exposed to any pluggable IAliveGraphView (Tree, FSM, GOAP, or user-defined paradigm canvas).
    /// </summary>
    public interface IAliveGraphViewContext
    {
        AliveBlueprintAsset Asset { get; }
        SerializedObject SerializedAsset { get; }
        GraphLayoutMetadata Layout { get; }
        ActivityNodeModel ScopeRoot { get; }
        string ScopeKeyPrefix { get; }
        LiveGraphRuntimeSnapshot? LiveSnapshot { get; }

        void DrillInto(ActivityNodeModel targetNode, string breadcrumbLabel, string childScopeKeyPrefix);
        void SelectNode(ActivityNodeModel? model, string? layoutKey, Action<VisualElement>? customInspectorBuilder = null);
        void SaveAndRefresh(bool rebuildCanvas = true);
        void SaveLayoutOnly();
        void OpenNodePalette(Rect anchorRect, Action<Type> onSelected);
        void SetStatus(string text, bool isError = false);
        bool HasDedicatedView(ActivityNodeModel node);
        void AutoLayoutActiveView();
        void FitActiveView();
        void ReplaceRootNode(ActivityNodeModel newRoot);
    }

    /// <summary>
    /// Extensible paradigm canvas seam. Any official or user Editor assembly can provide
    /// a dedicated visual editor for its ActivityNodeModel subclass — discovered automatically via TypeCache.
    /// </summary>
    public interface IAliveGraphView
    {
        int Priority { get; }
        string ViewBadge { get; }
        bool PreferCollapsedSidebar => false;
        bool CanHandle(ActivityNodeModel scopeRoot);
        VisualElement BuildView(IAliveGraphViewContext context);
        void UpdateLiveOverlay(VisualElement viewRoot, IAliveGraphViewContext context);
        void AutoLayout(IAliveGraphViewContext context);
        void ResetCamera(IAliveGraphViewContext context);
    }

    public static class AliveGraphViewRegistry
    {
        private static List<IAliveGraphView>? _views;

        public static IAliveGraphView ResolveView(ActivityNodeModel scopeRoot)
        {
            EnsureDiscovered();
            for (int i = 0; i < _views!.Count; i++)
            {
                if (_views[i].CanHandle(scopeRoot))
                {
                    return _views[i];
                }
            }

            return TreeGraphView.Instance;
        }

        public static bool HasDedicatedView(ActivityNodeModel node)
        {
            EnsureDiscovered();
            for (int i = 0; i < _views!.Count; i++)
            {
                if (_views[i].Priority > 0 && _views[i].CanHandle(node))
                {
                    return true;
                }
            }

            return false;
        }

        public static SerializedProperty? FindSerializedProperty(SerializedObject so, ActivityNodeModel target)
        {
            var iter = so.GetIterator();
            bool enterChildren = true;
            while (iter.NextVisible(enterChildren))
            {
                enterChildren = true;
                if (iter.propertyType == SerializedPropertyType.ManagedReference &&
                    ReferenceEquals(iter.managedReferenceValue, target))
                {
                    return iter.Copy();
                }
            }

            return null;
        }

        private static void EnsureDiscovered()
        {
            if (_views != null) return;
            _views = new List<IAliveGraphView>();

            foreach (var t in TypeCache.GetTypesDerivedFrom<IAliveGraphView>())
            {
                if (t.IsAbstract || t.IsInterface || t.IsGenericType || t.GetConstructor(Type.EmptyTypes) == null) continue;
                try
                {
                    if (Activator.CreateInstance(t) is IAliveGraphView inst)
                    {
                        _views.Add(inst);
                    }
                }
                catch { }
            }

            _views.Sort((a, b) => b.Priority.CompareTo(a.Priority));
        }
    }

    /// <summary>
    /// Searchable AdvancedDropdown palette for adding any ActivityNodeModel (built-in or user [AliveNode]).
    /// </summary>
    public sealed class AliveNodePaletteDropdown : AdvancedDropdown
    {
        private readonly Action<Type> _onSelected;

        public AliveNodePaletteDropdown(AdvancedDropdownState state, Action<Type> onSelected)
            : base(state)
        {
            _onSelected = onSelected;
            minimumSize = new Vector2(300f, 360f);
        }

        protected override AdvancedDropdownItem BuildRoot()
        {
            var root = new AdvancedDropdownItem("Add Alive Node");
            var types = AliveGraphContributionRegistry.GetAllCreatableNodeModelTypes();
            var folders = new Dictionary<string, AdvancedDropdownItem>(StringComparer.Ordinal);

            for (int i = 0; i < types.Count; i++)
            {
                var type = types[i];
                string category = AliveGraphContributionRegistry.GetCategory(type);
                string displayName = AliveGraphContributionRegistry.GetDisplayName(type);
                string badge = AliveGraphContributionRegistry.GetBadge(type);

                var parent = GetOrCreateFolder(root, folders, category);
                parent.AddChild(new NodeTypeItem($"[{badge}]  {displayName}", type));
            }

            return root;
        }

        protected override void ItemSelected(AdvancedDropdownItem item)
        {
            if (item is NodeTypeItem nti)
            {
                _onSelected(nti.NodeType);
            }
        }

        private static AdvancedDropdownItem GetOrCreateFolder(
            AdvancedDropdownItem root,
            Dictionary<string, AdvancedDropdownItem> cache,
            string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return root;
            var parts = path.Split('/');
            var current = root;
            string running = string.Empty;

            for (int i = 0; i < parts.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(parts[i])) continue;
                running = i == 0 ? parts[i] : $"{running}/{parts[i]}";
                if (!cache.TryGetValue(running, out var next))
                {
                    next = new AdvancedDropdownItem(parts[i]);
                    current.AddChild(next);
                    cache[running] = next;
                }

                current = next;
            }

            return current;
        }

        private sealed class NodeTypeItem : AdvancedDropdownItem
        {
            public readonly Type NodeType;
            public NodeTypeItem(string label, Type nodeType) : base(label) => NodeType = nodeType;
        }
    }
}
