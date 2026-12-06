#nullable enable
using System;
using System.Collections.Generic;
using Alive.Editor.Graph;
using Alive.FSM;
using Alive.Unity;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Unity.Authoring.Editor
{
    internal static class FsmTriggerDiscovery
    {
        public readonly struct TriggerTypeInfo
        {
            public readonly Type Type;
            public readonly string DisplayName;
            public TriggerTypeInfo(Type type, string displayName) => (Type, DisplayName) = (type, displayName);
        }

        private static List<TriggerTypeInfo>? _all;

        public static IReadOnlyList<TriggerTypeInfo> GetAll()
        {
            if (_all != null) return _all;
            _all = new List<TriggerTypeInfo>(8);
            foreach (var t in TypeCache.GetTypesDerivedFrom<FsmTransitionTriggerModel>())
            {
                if (t.IsAbstract || t.IsInterface || t.IsGenericType || t.GetConstructor(Type.EmptyTypes) == null) continue;
                try
                {
                    if (Activator.CreateInstance(t) is FsmTransitionTriggerModel probe)
                    {
                        _all.Add(new TriggerTypeInfo(t, probe.DisplayName));
                    }
                }
                catch { }
            }

            _all.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            return _all;
        }

        public static void BindTriggerChildFields(
            VisualElement container,
            SerializedObject so,
            SerializedProperty? triggerProp,
            Action? onModified)
        {
            if (triggerProp == null || triggerProp.managedReferenceValue == null) return;
            var iter = triggerProp.Copy();
            var end = triggerProp.GetEndProperty();
            bool enter = true;
            while (iter.NextVisible(enter) && !SerializedProperty.EqualContents(iter, end))
            {
                enter = false;
                var field = new PropertyField(iter.Copy());
                field.Bind(so);
                if (onModified != null)
                {
                    field.RegisterCallback<SerializedPropertyChangeEvent>(_ =>
                    {
                        if (!so.ApplyModifiedProperties()) return;
                        onModified();
                    });
                }

                container.Add(field);
            }
        }
    }

    /// <summary>
    /// Zero-string custom UI Toolkit inspector for FsmNodeModel (auto-discovered via TypeCache).
    /// Replaces raw string state names with safe stateGuid DropdownFields and open polymorphic FsmTransitionTriggerModels.
    /// </summary>
    public sealed class FsmNodeInspectorRenderer : INodeInspectorRenderer
    {
        public Type NodeModelType => typeof(FsmNodeModel);

        public VisualElement CreateInspector(ActivityNodeModel node, SerializedProperty nodeProperty, Action onChanged)
        {
            var fsm = (FsmNodeModel)node;
            var so = nodeProperty.serializedObject;
            var root = new VisualElement();

            // Node ID
            var idProp = nodeProperty.FindPropertyRelative("nodeId");
            if (idProp != null)
            {
                var idField = new PropertyField(idProp, "Node Id");
                idField.Bind(so);
                root.Add(idField);
            }

            // Build state choice lists for safe dropdown selection
            var stateGuids = new List<string>();
            var stateLabels = new List<string>();
            for (int i = 0; i < fsm.States.Count; i++)
            {
                fsm.States[i].EnsureGuid();
                stateGuids.Add(fsm.States[i].stateGuid);
                stateLabels.Add(string.IsNullOrWhiteSpace(fsm.States[i].displayName) ? $"State {i + 1}" : fsm.States[i].displayName);
            }

            // Initial State dropdown (zero strings!)
            if (stateLabels.Count > 0)
            {
                int initIdx = Mathf.Max(0, stateGuids.IndexOf(fsm.InitialStateGuid));
                var initDrop = new DropdownField("Initial State", stateLabels, initIdx);
                initDrop.RegisterValueChangedCallback(evt =>
                {
                    int idx = stateLabels.IndexOf(evt.newValue);
                    if (idx >= 0 && idx < stateGuids.Count)
                    {
                        Undo.RecordObject(so.targetObject, "Change FSM Initial State");
                        fsm.InitialStateGuid = stateGuids[idx];
                        EditorUtility.SetDirty(so.targetObject);
                        onChanged();
                    }
                });
                root.Add(initDrop);
            }

            // States Section
            var statesHeader = new VisualElement();
            statesHeader.style.flexDirection = FlexDirection.Row;
            statesHeader.style.justifyContent = Justify.SpaceBetween;
            statesHeader.style.marginTop = 8;
            var stTitle = new Label($"States ({fsm.States.Count})");
            stTitle.style.unityFontStyleAndWeight = FontStyle.Bold;
            statesHeader.Add(stTitle);
            statesHeader.Add(new Button(() =>
            {
                Undo.RecordObject(so.targetObject, "Add FSM State");
                var created = new FsmStateEntryModel
                {
                    displayName = $"State {fsm.States.Count + 1}",
                    activity = new DelayNodeModel { RawNodeId = $"state_{fsm.States.Count + 1}_act" }
                };
                fsm.States.Add(created);
                if (fsm.States.Count == 1) fsm.InitialStateGuid = created.stateGuid;
                EditorUtility.SetDirty(so.targetObject);
                onChanged();
            }) { text = "+ State" });
            root.Add(statesHeader);

            for (int i = 0; i < fsm.States.Count; i++)
            {
                var st = fsm.States[i];
                var row = new VisualElement();
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.Center;
                row.style.marginTop = 2;

                var nameField = new TextField { value = st.displayName };
                nameField.style.flexGrow = 1;
                nameField.RegisterValueChangedCallback(evt =>
                {
                    Undo.RecordObject(so.targetObject, "Rename FSM State");
                    st.displayName = evt.newValue;
                    EditorUtility.SetDirty(so.targetObject);
                });
                row.Add(nameField);

                var termToggle = new Toggle { value = st.isTerminal, tooltip = "Terminal state" };
                termToggle.RegisterValueChangedCallback(evt =>
                {
                    Undo.RecordObject(so.targetObject, "Toggle Terminal State");
                    st.isTerminal = evt.newValue;
                    EditorUtility.SetDirty(so.targetObject);
                });
                row.Add(termToggle);

                var capturedSt = st;
                var delBtn = new Button(() =>
                {
                    Undo.RecordObject(so.targetObject, "Delete FSM State");
                    fsm.States.Remove(capturedSt);
                    EditorUtility.SetDirty(so.targetObject);
                    onChanged();
                }) { text = "×" };
                delBtn.style.width = 20;
                row.Add(delBtn);

                root.Add(row);
            }

            // Transitions Section (Zero-string dropdowns + Typed Key Pickers!)
            var trHeader = new VisualElement();
            trHeader.style.flexDirection = FlexDirection.Row;
            trHeader.style.justifyContent = Justify.SpaceBetween;
            trHeader.style.marginTop = 10;
            var trTitle = new Label($"Transitions ({fsm.Transitions.Count})");
            trTitle.style.unityFontStyleAndWeight = FontStyle.Bold;
            trHeader.Add(trTitle);
            trHeader.Add(new Button(() =>
            {
                if (fsm.States.Count == 0) return;
                Undo.RecordObject(so.targetObject, "Add FSM Transition");
                fsm.Transitions.Add(new FsmTransitionEntryModel
                {
                    fromStateGuid = fsm.States[0].stateGuid,
                    toStateGuid = fsm.States[fsm.States.Count > 1 ? 1 : 0].stateGuid
                });
                EditorUtility.SetDirty(so.targetObject);
                onChanged();
            }) { text = "+ Transition" });
            root.Add(trHeader);

            var fromGuids = new List<string> { string.Empty };
            var fromLabels = new List<string> { "[Any State]" };
            fromGuids.AddRange(stateGuids);
            fromLabels.AddRange(stateLabels);

            var transitionsProp = nodeProperty.FindPropertyRelative("transitions");

            for (int i = 0; i < fsm.Transitions.Count; i++)
            {
                var tr = fsm.Transitions[i];
                var trProp = transitionsProp != null && i < transitionsProp.arraySize
                    ? transitionsProp.GetArrayElementAtIndex(i)
                    : null;

                var box = new VisualElement();
                box.style.backgroundColor = new Color(0.19f, 0.20f, 0.23f);
                box.style.paddingLeft = 6;
                box.style.paddingRight = 6;
                box.style.paddingTop = 4;
                box.style.paddingBottom = 4;
                box.style.marginTop = 4;
                box.style.borderTopLeftRadius = 4;
                box.style.borderTopRightRadius = 4;
                box.style.borderBottomLeftRadius = 4;
                box.style.borderBottomRightRadius = 4;

                var routeRow = new VisualElement();
                routeRow.style.flexDirection = FlexDirection.Row;
                routeRow.style.alignItems = Align.Center;

                int fromIdx = Mathf.Max(0, fromGuids.IndexOf(tr.fromStateGuid));
                var fromDrop = new DropdownField(fromLabels, fromIdx);
                fromDrop.style.flexGrow = 1;
                fromDrop.RegisterValueChangedCallback(evt =>
                {
                    int idx = fromLabels.IndexOf(evt.newValue);
                    if (idx >= 0)
                    {
                        Undo.RecordObject(so.targetObject, "Edit Transition From");
                        tr.fromStateGuid = fromGuids[idx];
                        EditorUtility.SetDirty(so.targetObject);
                    }
                });
                routeRow.Add(fromDrop);

                var arrow = new Label(" → ");
                arrow.style.unityFontStyleAndWeight = FontStyle.Bold;
                routeRow.Add(arrow);

                if (stateLabels.Count > 0)
                {
                    int toIdx = Mathf.Max(0, stateGuids.IndexOf(tr.toStateGuid));
                    var toDrop = new DropdownField(stateLabels, toIdx);
                    toDrop.style.flexGrow = 1;
                    toDrop.RegisterValueChangedCallback(evt =>
                    {
                        int idx = stateLabels.IndexOf(evt.newValue);
                        if (idx >= 0)
                        {
                            Undo.RecordObject(so.targetObject, "Edit Transition To");
                            tr.toStateGuid = stateGuids[idx];
                            EditorUtility.SetDirty(so.targetObject);
                        }
                    });
                    routeRow.Add(toDrop);
                }

                var capturedTr = tr;
                var remBtn = new Button(() =>
                {
                    Undo.RecordObject(so.targetObject, "Delete FSM Transition");
                    fsm.Transitions.Remove(capturedTr);
                    EditorUtility.SetDirty(so.targetObject);
                    onChanged();
                }) { text = "×" };
                remBtn.style.width = 20;
                routeRow.Add(remBtn);
                box.Add(routeRow);

                if (trProp != null)
                {
                    var triggers = FsmTriggerDiscovery.GetAll();
                    var trigLabels = new List<string>(triggers.Count);
                    int curIdx = 0;
                    for (int t = 0; t < triggers.Count; t++)
                    {
                        trigLabels.Add(triggers[t].DisplayName);
                        if (tr.trigger != null && tr.trigger.GetType() == triggers[t].Type)
                        {
                            curIdx = t;
                        }
                    }

                    if (trigLabels.Count > 0)
                    {
                        var trigField = new DropdownField("Trigger", trigLabels, curIdx);
                        trigField.RegisterValueChangedCallback(evt =>
                        {
                            int nextIdx = trigLabels.IndexOf(evt.newValue);
                            if (nextIdx < 0 || nextIdx >= triggers.Count) return;
                            var nextType = triggers[nextIdx].Type;
                            if (tr.trigger != null && tr.trigger.GetType() == nextType) return;
                            Undo.RecordObject(so.targetObject, "Change FSM Trigger");
                            tr.trigger = Activator.CreateInstance(nextType) as FsmTransitionTriggerModel;
                            EditorUtility.SetDirty(so.targetObject);
                            so.Update();
                            onChanged();
                        });
                        box.Add(trigField);
                    }

                    FsmTriggerDiscovery.BindTriggerChildFields(box, so, trProp.FindPropertyRelative("trigger"), null);

                    var intField = new PropertyField(trProp.FindPropertyRelative("interruptMode"), "Interrupt");
                    intField.Bind(so);
                    box.Add(intField);
                }

                root.Add(box);
            }

            return root;
        }
    }
}
