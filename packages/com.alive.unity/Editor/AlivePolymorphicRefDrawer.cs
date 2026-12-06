#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Unity.Editor
{
    /// <summary>
    /// Reusable extensible PropertyDrawer base for ANY [SerializeReference] polymorphic type hierarchy
    /// (Conditions, Utility Considerations, Pathfinder/Motor Providers, or custom game polymorphic types).
    /// Auto-discovers every concrete non-generic subclass via TypeCache and works identically in
    /// both UI Toolkit (Alive Graph Studio) and IMGUI (Unity Inspector).
    /// </summary>
    public abstract class AlivePolymorphicRefDrawer<TBase> : PropertyDrawer where TBase : class
    {
        private static Type[]? _types;
        private static string[]? _labels;

        protected virtual string NullLabel => "<None>";
        protected virtual string TypeSuffixToStrip => string.Empty;
        protected virtual Color AccentColor => new Color(0.45f, 0.72f, 0.95f);

        protected virtual string FormatTypeLabel(Type type)
        {
            string n = type.Name;
            string suffix = TypeSuffixToStrip;
            if (!string.IsNullOrEmpty(suffix) && n.EndsWith(suffix, StringComparison.Ordinal) && n.Length > suffix.Length)
            {
                n = n.Substring(0, n.Length - suffix.Length);
            }
            else if (n.EndsWith("Model", StringComparison.Ordinal) && n.Length > "Model".Length)
            {
                n = n.Substring(0, n.Length - "Model".Length);
            }
            else if (n.EndsWith("Provider", StringComparison.Ordinal) && n.Length > "Provider".Length)
            {
                n = n.Substring(0, n.Length - "Provider".Length);
            }

            return ObjectNames.NicifyVariableName(n);
        }

        private void EnsureTypes()
        {
            if (_types != null) return;

            var list = TypeCache.GetTypesDerivedFrom<TBase>()
                .Where(t => !t.IsAbstract && !t.IsInterface && !t.IsGenericType && t.GetConstructor(Type.EmptyTypes) != null)
                .OrderBy(t => FormatTypeLabel(t), StringComparer.OrdinalIgnoreCase)
                .ToArray();

            _types = list;
            _labels = new string[list.Length + 1];
            _labels[0] = NullLabel;
            for (int i = 0; i < list.Length; i++)
            {
                _labels[i + 1] = FormatTypeLabel(list[i]);
            }
        }

        private int FindCurrentIndex(object? instance)
        {
            EnsureTypes();
            if (instance == null) return 0;
            var t = instance.GetType();
            for (int i = 0; i < _types!.Length; i++)
            {
                if (_types[i] == t) return i + 1;
            }

            return 0;
        }

        // ==================== UI TOOLKIT (GRAPH STUDIO) ====================

        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            EnsureTypes();
            var so = property.serializedObject;
            string propPath = property.propertyPath;

            var box = new VisualElement();
            box.style.backgroundColor = new Color(0.14f, 0.16f, 0.20f);
            box.style.borderTopWidth = 1;
            box.style.borderBottomWidth = 1;
            box.style.borderLeftWidth = 2;
            box.style.borderRightWidth = 1;
            var border = new Color(0.28f, 0.32f, 0.40f);
            box.style.borderTopColor = border;
            box.style.borderBottomColor = border;
            box.style.borderRightColor = border;
            box.style.borderLeftColor = AccentColor;
            box.style.borderTopLeftRadius = 5;
            box.style.borderTopRightRadius = 5;
            box.style.borderBottomLeftRadius = 5;
            box.style.borderBottomRightRadius = 5;
            box.style.paddingLeft = 6;
            box.style.paddingRight = 6;
            box.style.paddingTop = 4;
            box.style.paddingBottom = 4;
            box.style.marginTop = 3;
            box.style.marginBottom = 3;

            var choices = new List<string>(_labels!);
            int curIdx = FindCurrentIndex(property.managedReferenceValue);

            var typeDropdown = new DropdownField(property.displayName, choices, curIdx);
            box.Add(typeDropdown);

            var fieldsHost = new VisualElement();
            fieldsHost.style.marginTop = 4;
            fieldsHost.style.paddingLeft = 4;
            box.Add(fieldsHost);

            void RebuildChildFields()
            {
                fieldsHost.Clear();
                so.Update();
                var fresh = so.FindProperty(propPath);
                if (fresh == null || fresh.managedReferenceValue == null) return;

                var iter = fresh.Copy();
                var end = iter.GetEndProperty();
                bool enterChildren = true;
                while (iter.NextVisible(enterChildren) && !SerializedProperty.EqualContents(iter, end))
                {
                    enterChildren = false;
                    var childCopy = iter.Copy();
                    var pf = new PropertyField(childCopy);
                    pf.Bind(so);
                    pf.RegisterCallback<SerializedPropertyChangeEvent>(_ =>
                    {
                        if (so.ApplyModifiedProperties())
                        {
                            EditorUtility.SetDirty(so.targetObject);
                        }
                    });
                    fieldsHost.Add(pf);
                }
            }

            typeDropdown.RegisterValueChangedCallback(evt =>
            {
                int nextIdx = choices.IndexOf(evt.newValue);
                if (nextIdx < 0) return;

                so.Update();
                var fresh = so.FindProperty(propPath);
                if (fresh == null) return;

                Undo.RecordObject(so.targetObject, $"Change {typeof(TBase).Name} Type");
                fresh.managedReferenceValue = nextIdx == 0
                    ? null
                    : Activator.CreateInstance(_types![nextIdx - 1]);
                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(so.targetObject);
                RebuildChildFields();
            });

            RebuildChildFields();
            return box;
        }

        // ==================== IMGUI (UNITY INSPECTOR) ====================

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            if (property.propertyType != SerializedPropertyType.ManagedReference)
            {
                return EditorGUI.GetPropertyHeight(property, label, true);
            }

            float h = EditorGUIUtility.singleLineHeight + 6f;
            if (property.managedReferenceValue == null) return h;

            var iter = property.Copy();
            var end = iter.GetEndProperty();
            bool enterChildren = true;
            while (iter.NextVisible(enterChildren) && !SerializedProperty.EqualContents(iter, end))
            {
                enterChildren = false;
                h += EditorGUI.GetPropertyHeight(iter, true) + 2f;
            }

            return h + 4f;
        }

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            if (property.propertyType != SerializedPropertyType.ManagedReference)
            {
                EditorGUI.PropertyField(position, property, label, true);
                return;
            }

            EnsureTypes();
            EditorGUI.BeginProperty(position, label, property);
            GUI.Box(position, GUIContent.none, EditorStyles.helpBox);

            var inner = new Rect(position.x + 4f, position.y + 3f, position.width - 8f, EditorGUIUtility.singleLineHeight);
            int curIdx = FindCurrentIndex(property.managedReferenceValue);
            int nextIdx = EditorGUI.Popup(inner, label.text, curIdx, _labels!);
            if (nextIdx != curIdx)
            {
                property.managedReferenceValue = nextIdx == 0
                    ? null
                    : Activator.CreateInstance(_types![nextIdx - 1]);
                property.serializedObject.ApplyModifiedProperties();
            }

            if (property.managedReferenceValue != null)
            {
                EditorGUI.indentLevel++;
                float y = inner.yMax + 3f;
                var iter = property.Copy();
                var end = iter.GetEndProperty();
                bool enterChildren = true;
                while (iter.NextVisible(enterChildren) && !SerializedProperty.EqualContents(iter, end))
                {
                    enterChildren = false;
                    float ch = EditorGUI.GetPropertyHeight(iter, true);
                    var r = new Rect(inner.x, y, inner.width, ch);
                    EditorGUI.PropertyField(r, iter, true);
                    y += ch + 2f;
                }

                EditorGUI.indentLevel--;
            }

            EditorGUI.EndProperty();
        }
    }
}
