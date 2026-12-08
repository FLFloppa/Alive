#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using Alive.Core;
using Alive.Unity;
using Alive.Unity.Editor;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Editor.Graph
{
    public sealed partial class AliveBlueprintGraphWindow
    {
        private void OnWindowKeyDown(KeyDownEvent evt)
        {
            bool ctrl = evt.ctrlKey || evt.commandKey;
            if (!ctrl) return;

            if (evt.keyCode == KeyCode.F)
            {
                _nodeSearchField?.Focus();
                evt.StopPropagation();
                return;
            }

            if (evt.keyCode == KeyCode.K)
            {
                OpenPromptCompiler();
                evt.StopPropagation();
                return;
            }

            // Don't hijack Ctrl+C / Ctrl+V while editing text inside an Inspector input field
            var focused = rootVisualElement.focusController?.focusedElement;
            if (focused is TextInputBaseField<string> || (focused is VisualElement ve && ve.GetFirstAncestorOfType<TextInputBaseField<string>>() != null))
            {
                return;
            }

            if (evt.keyCode == KeyCode.C)
            {
                CopySelectedNode();
                evt.StopPropagation();
            }
            else if (evt.keyCode == KeyCode.V)
            {
                PasteCopiedNode();
                evt.StopPropagation();
            }
            else if (evt.keyCode == KeyCode.D)
            {
                DuplicateSelectedNode();
                evt.StopPropagation();
            }
            else if (evt.keyCode == KeyCode.M && _selectedModel != null && _asset != null)
            {
                Undo.RecordObject(_asset, _selectedModel.IsMuted ? "Unmute Alive Node" : "Mute Alive Node");
                _selectedModel.IsMuted = !_selectedModel.IsMuted;
                _asset.InvalidateCompiledCache();
                EditorUtility.SetDirty(_asset);
                RebuildActiveScope();
                SetStatus(_selectedModel.IsMuted ? $"Muted '{_selectedModel.NodeId}' (bypassed in Play Mode)." : $"Unmuted '{_selectedModel.NodeId}'.", isError: false);
                evt.StopPropagation();
            }
        }

        private void DuplicateSelectedNode()
        {
            if (_selectedModel == null) return;
            CopySelectedNode();
            PasteCopiedNode();
        }

        private void OpenPromptCompiler()
        {
            if (AlivePromptCompilerBridge.OpenPromptCompilerHandler == null)
            {
                EditorApplication.ExecuteMenuItem("Tools/Alive/Prompt Compiler");
                return;
            }

            AlivePromptCompilerBridge.OpenPromptCompilerHandler(_asset, (newRoot, summary) =>
            {
                if (_asset == null)
                {
                    CreateNewBlueprintAsset();
                }

                if (_asset == null || newRoot == null) return;

                Undo.RecordObject(_asset, "Compile Blueprint from Prompt");
                _asset.RootNode = newRoot;
                _asset.InvalidateCompiledCache();
                EditorUtility.SetDirty(_asset);
                _serializedAsset = new SerializedObject(_asset);
                _breadcrumbs.Clear();
                _breadcrumbs.Add(new BreadcrumbFrame(_asset.name, newRoot, "root"));
                _selectedModel = newRoot;
                _selectedLayoutKey = "root";
                RebuildActiveScope();
                RunAutoLayout();
                SetStatus($"✦ Prompt compiled: {summary}", isError: false);
            });
        }

        private static VisualElement MakeToolbarSep()
        {
            var sep = new VisualElement();
            sep.AddToClassList("alive-toolbar-sep");
            return sep;
        }


        private void HotReloadLiveAgents()
        {
            if (!Application.isPlaying || _asset == null)
            {
                SetStatus("Enter Play Mode with a Blueprint open to Apply Live.", isError: false);
                return;
            }

            _asset.InvalidateCompiledCache();
            int reloaded = 0;
            var hosts = AliveDebugHub.Hosts;
            for (int i = 0; i < hosts.Count; i++)
            {
                var h = hosts[i];
                if (h != null && ReferenceEquals(h.BlueprintAsset, _asset))
                {
                    try
                    {
                        if (h.HotReloadBlueprint()) reloaded++;
                    }
                    catch (Exception ex)
                    {
                        SetStatus($"Hot-Reload failed on '{h.DisplayAgentId}': {ex.Message}", isError: true);
                        return;
                    }
                }
            }

            if (reloaded == 0)
            {
                SetStatus($"No active Play Mode agents currently use '{_asset.name}'.", isError: false);
            }
            else
            {
                TickLiveOverlay();
                SetStatus($"⚡ Hot-reloaded {reloaded} live agent(s) on '{_asset.name}' with Facts preserved!", isError: false);
            }
        }

        private void CopySelectedNode()
        {
            var target = _selectedModel ?? (_breadcrumbs.Count > 0 ? _breadcrumbs[_breadcrumbs.Count - 1].ScopeRoot : null);
            if (target == null)
            {
                SetStatus("Select a node first to copy.", isError: false);
                return;
            }

            var wrap = new NodeClipboardWrapper { node = target };
            _copiedNodeJson = EditorJsonUtility.ToJson(wrap);
            string name = AliveGraphContributionRegistry.GetDisplayName(target.GetType());
            SetStatus($"Copied subtree '{target.RawNodeId}' ({name}). Press Ctrl+V on a container to paste.", isError: false);
        }

        private void PasteCopiedNode()
        {
            if (_asset == null || string.IsNullOrEmpty(_copiedNodeJson))
            {
                SetStatus("Clipboard is empty — copy a node first (Ctrl+C).", isError: false);
                return;
            }

            var wrap = new NodeClipboardWrapper();
            EditorJsonUtility.FromJsonOverwrite(_copiedNodeJson, wrap);
            var clone = wrap.node;
            if (clone == null)
            {
                SetStatus("Could not deserialize copied node.", isError: true);
                return;
            }

            if (!string.IsNullOrWhiteSpace(clone.RawNodeId))
            {
                clone.RawNodeId = $"{clone.RawNodeId}_copy";
            }

            if (_asset.RootNode == null)
            {
                Undo.RecordObject(_asset, "Paste Alive Root Node");
                _asset.RootNode = clone;
                _asset.InvalidateCompiledCache();
                EditorUtility.SetDirty(_asset);
                _serializedAsset = new SerializedObject(_asset);
                _breadcrumbs.Clear();
                _breadcrumbs.Add(new BreadcrumbFrame(_asset.name, clone, "root"));
                RebuildActiveScope();
                SetStatus("Pasted subtree as Blueprint root.", isError: false);
                return;
            }

            ActivityNodeModel? container = null;
            if (_selectedModel != null && AliveGraphContributionRegistry.GetPortAdapter(_selectedModel).CanAcceptChildren(_selectedModel))
            {
                container = _selectedModel;
            }
            else if (_breadcrumbs.Count > 0)
            {
                var scopeRoot = _breadcrumbs[_breadcrumbs.Count - 1].ScopeRoot;
                if (AliveGraphContributionRegistry.GetPortAdapter(scopeRoot).CanAcceptChildren(scopeRoot))
                {
                    container = scopeRoot;
                }
            }

            if (container == null)
            {
                SetStatus("Select a container node (Sequence, Parallel, BT, Utility, FSM, GOAP) to paste into.", isError: true);
                return;
            }

            Undo.RecordObject(_asset, "Paste Alive Subtree");
            var adapter = AliveGraphContributionRegistry.GetPortAdapter(container);
            if (!adapter.TryAttachChild(container, clone))
            {
                SetStatus($"'{container.NodeId}' rejected pasted child.", isError: true);
                return;
            }

            _asset.InvalidateCompiledCache();
            EditorUtility.SetDirty(_asset);
            _serializedAsset = new SerializedObject(_asset);
            _selectedModel = clone;
            RebuildActiveScope();
            SetStatus($"Pasted '{clone.NodeId}' into '{container.NodeId}'.", isError: false);
        }


        private void CreateNewBlueprintAsset()
        {
            string path = EditorUtility.SaveFilePanelInProject(
                "Create Alive Blueprint Asset",
                "NewAliveBlueprint",
                "asset",
                "Choose a location for the new AliveBlueprintAsset.");
            if (string.IsNullOrEmpty(path)) return;

            var created = CreateInstance<AliveBlueprintAsset>();
            AssetDatabase.CreateAsset(created, path);
            AssetDatabase.SaveAssets();
            Selection.activeObject = created;
            LoadAsset(created);
        }

        private void RunAutoLayout()
        {
            if (_asset == null || _activeView == null || _breadcrumbs.Count == 0) return;
            var frame = _breadcrumbs[_breadcrumbs.Count - 1];
            _activeView.AutoLayout(new ViewContextImpl(this, frame.ScopeRoot, frame.ScopeKeyPrefix));
            RebuildActiveScope();
            SetStatus("Applied Auto-Layout and saved sidecar.", isError: false);
        }

        private void ResetCamera()
        {
            if (_asset == null || _activeView == null || _breadcrumbs.Count == 0) return;
            var frame = _breadcrumbs[_breadcrumbs.Count - 1];
            _activeView.ResetCamera(new ViewContextImpl(this, frame.ScopeRoot, frame.ScopeKeyPrefix));
            RebuildActiveScope();
        }

        private void ValidateBlueprint()
        {
            if (_asset == null)
            {
                SetStatus("No Blueprint selected.", isError: true);
                return;
            }

            try
            {
                var compiled = _asset.Compile();
                if (compiled == null)
                {
                    SetStatus("Blueprint has no root node.", isError: true);
                    return;
                }

                var report = AgentRuntime.Validate(new AgentBuildOptions(compiled));
                if (report.HasErrors)
                {
                    SetStatus($"Compiled OK! Runtime requires {report.Diagnostics.Count} Capability(s): {report.Diagnostics[0].Message}", isError: false);
                }
                else
                {
                    SetStatus($"Blueprint '{_asset.name}' compiled & validated with 0 errors!", isError: false);
                }
            }
            catch (Exception ex)
            {
                SetStatus($"Compile error: {ex.Message}", isError: true);
            }
        }

        private void SetStatus(string text, bool isError)
        {
            if (_statusLabel == null) return;
            _statusLabel.text = text;
            _statusLabel.style.color = isError ? new Color(1f, 0.45f, 0.4f) : new Color(0.75f, 0.92f, 0.78f);
        }

        private readonly struct BreadcrumbFrame
        {
            public readonly string Label;
            public readonly ActivityNodeModel ScopeRoot;
            public readonly string ScopeKeyPrefix;
            public BreadcrumbFrame(string label, ActivityNodeModel scopeRoot, string scopeKeyPrefix)
                => (Label, ScopeRoot, ScopeKeyPrefix) = (label, scopeRoot, scopeKeyPrefix);
        }

        private sealed class ViewContextImpl : IAliveGraphViewContext
        {
            private readonly AliveBlueprintGraphWindow _win;
            public AliveBlueprintAsset Asset => _win._asset!;
            public SerializedObject SerializedAsset => _win._serializedAsset ??= new SerializedObject(_win._asset!);
            public GraphLayoutMetadata Layout => _win._layout;
            public ActivityNodeModel ScopeRoot { get; }
            public string ScopeKeyPrefix { get; }
            public LiveGraphRuntimeSnapshot? LiveSnapshot => _win._liveSnapshot;

            public ViewContextImpl(AliveBlueprintGraphWindow win, ActivityNodeModel scopeRoot, string scopeKeyPrefix)
                => (_win, ScopeRoot, ScopeKeyPrefix) = (win, scopeRoot, scopeKeyPrefix);

            public void DrillInto(ActivityNodeModel targetNode, string breadcrumbLabel, string childScopeKeyPrefix)
                => _win.DrillInto(targetNode, breadcrumbLabel, childScopeKeyPrefix);

            public void SelectNode(ActivityNodeModel? model, string? layoutKey, Action<VisualElement>? customInspectorBuilder = null)
            {
                if (ReferenceEquals(_win._selectedModel, model) &&
                    string.Equals(_win._selectedLayoutKey, layoutKey, StringComparison.Ordinal) &&
                    customInspectorBuilder == null &&
                    _win._customInspectorBuilder == null)
                {
                    return;
                }

                _win._selectedModel = model;
                _win._selectedLayoutKey = layoutKey;
                _win._customInspectorBuilder = customInspectorBuilder;
                if (model != null && _win._showLiveTab)
                {
                    _win.SwitchSidebarTab(showLive: false);
                }

                _win.RebuildInspector();
            }

            public void SaveAndRefresh(bool rebuildCanvas = true)
            {
                if (_win._asset != null)
                {
                    EditorUtility.SetDirty(_win._asset);
                    _win._serializedAsset = new SerializedObject(_win._asset);
                    GraphLayoutSidecarStore.Save(_win._asset, _win._layout);
                }

                if (rebuildCanvas) _win.RebuildActiveScope();
                else _win.RebuildInspector();
            }

            public void SaveLayoutOnly()
            {
                if (_win._asset != null) GraphLayoutSidecarStore.Save(_win._asset, _win._layout);
            }

            public void OpenNodePalette(Rect anchorRect, Action<Type> onSelected)
                => _win.OpenNodePalette(anchorRect, onSelected);

            public void SetStatus(string text, bool isError = false)
                => _win.SetStatus(text, isError);

            public bool HasDedicatedView(ActivityNodeModel node)
                => AliveGraphViewRegistry.HasDedicatedView(node);

            public void AutoLayoutActiveView() => _win.RunAutoLayout();
            public void FitActiveView() => _win.ResetCamera();

            public void ReplaceRootNode(ActivityNodeModel newRoot)
            {
                if (_win._asset == null || newRoot == null) return;
                Undo.RecordObject(_win._asset, "Wrap / Replace Root Node");
                _win._asset.RootNode = newRoot;
                _win._asset.InvalidateCompiledCache();
                EditorUtility.SetDirty(_win._asset);
                _win._serializedAsset = new SerializedObject(_win._asset);
                _win._breadcrumbs.Clear();
                _win._breadcrumbs.Add(new BreadcrumbFrame(_win._asset.name, newRoot, "root"));
                _win._selectedModel = newRoot;
                _win._selectedLayoutKey = "root";
                _win.RebuildActiveScope();
            }
        }
    }
}
