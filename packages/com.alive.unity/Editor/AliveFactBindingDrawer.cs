#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace Alive.Unity.Editor
{
    /// <summary>
    /// Extensible metadata for any concrete AliveFactBinding subclass discovered via TypeCache.
    /// Built-in bindings (Bool, Float, Vector3, Transform) and custom game bindings are 100% equal.
    /// </summary>
    public sealed class AliveFactBindingInfo
    {
        public Type BindingType { get; }
        public string DisplayName { get; }
        public string KeyTypeId { get; }
        public string QuickBindLabel { get; }
        public int Priority { get; }

        public AliveFactBindingInfo(Type bindingType, string displayName, string keyTypeId, string quickBindLabel, int priority)
        {
            BindingType = bindingType;
            DisplayName = displayName;
            KeyTypeId = keyTypeId;
            QuickBindLabel = quickBindLabel;
            Priority = priority;
        }

        public AliveFactBinding? CreateInstance()
        {
            try
            {
                return Activator.CreateInstance(BindingType) as AliveFactBinding;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Open TypeCache discovery hub for all AliveFactBinding subclasses across loaded assemblies.
    /// </summary>
    public static class AliveFactBindingDiscovery
    {
        private static List<AliveFactBindingInfo>? _all;
        private static Dictionary<Type, AliveFactBindingInfo>? _byType;
        private static Dictionary<string, List<AliveFactBindingInfo>>? _byKeyTypeId;

        public static IReadOnlyList<AliveFactBindingInfo> GetAllBindings()
        {
            EnsureDiscovered();
            return _all!;
        }

        public static IReadOnlyList<AliveFactBindingInfo> GetBindingsForKeyType(string? keyTypeId)
        {
            EnsureDiscovered();
            if (!string.IsNullOrWhiteSpace(keyTypeId) && _byKeyTypeId!.TryGetValue(keyTypeId!, out var list))
            {
                return list;
            }

            return Array.Empty<AliveFactBindingInfo>();
        }

        public static AliveFactBindingInfo? GetInfo(Type? bindingType)
        {
            EnsureDiscovered();
            if (bindingType != null && _byType!.TryGetValue(bindingType, out var info))
            {
                return info;
            }

            return null;
        }

        private static void EnsureDiscovered()
        {
            if (_all != null) return;

            _all = new List<AliveFactBindingInfo>(16);
            _byType = new Dictionary<Type, AliveFactBindingInfo>();
            _byKeyTypeId = new Dictionary<string, List<AliveFactBindingInfo>>(StringComparer.Ordinal);

            foreach (var t in TypeCache.GetTypesDerivedFrom<AliveFactBinding>())
            {
                if (t.IsAbstract || t.IsInterface || t.IsGenericType || t.GetConstructor(Type.EmptyTypes) == null) continue;

                var attr = t.GetCustomAttribute<AliveFactBindingAttribute>();
                string displayName = attr != null && !string.IsNullOrWhiteSpace(attr.DisplayName)
                    ? attr.DisplayName
                    : ObjectNames.NicifyVariableName(t.Name.Replace("FactBinding", string.Empty));
                string keyTypeId = attr != null ? attr.KeyTypeId : string.Empty;
                string quickBind = attr != null && !string.IsNullOrWhiteSpace(attr.QuickBindLabel)
                    ? attr.QuickBindLabel
                    : $"+ {displayName}";
                int priority = attr != null ? attr.Priority : 0;

                // Fallback: infer KeyTypeId from any AliveKeyRefBase field if attribute omitted KeyTypeId
                if (string.IsNullOrWhiteSpace(keyTypeId))
                {
                    keyTypeId = InferKeyTypeId(t);
                }

                var info = new AliveFactBindingInfo(t, displayName, keyTypeId, quickBind, priority);
                _all.Add(info);
                _byType[t] = info;

                if (!string.IsNullOrWhiteSpace(keyTypeId))
                {
                    if (!_byKeyTypeId.TryGetValue(keyTypeId, out var group))
                    {
                        group = new List<AliveFactBindingInfo>(2);
                        _byKeyTypeId[keyTypeId] = group;
                    }

                    group.Add(info);
                }
            }

            _all.Sort((a, b) =>
            {
                int cmp = b.Priority.CompareTo(a.Priority);
                return cmp != 0 ? cmp : string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });

            foreach (var list in _byKeyTypeId.Values)
            {
                list.Sort((a, b) =>
                {
                    int cmp = b.Priority.CompareTo(a.Priority);
                    return cmp != 0 ? cmp : string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
                });
            }
        }

        private static string InferKeyTypeId(Type bindingType)
        {
            var cur = bindingType;
            while (cur != null && cur != typeof(object))
            {
                var fields = cur.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                for (int i = 0; i < fields.Length; i++)
                {
                    if (typeof(AliveKeyRefBase).IsAssignableFrom(fields[i].FieldType))
                    {
                        return AliveKeyDiscovery.ResolveTypeIdFromRefType(fields[i].FieldType);
                    }
                }

                cur = cur.BaseType;
            }

            return string.Empty;
        }
    }

    /// <summary>
    /// Polymorphic Inspector drawer for any [SerializeReference] AliveFactBinding field or list element
    /// (works identically on AliveSquadHostComponent, custom MonoBehaviours, and ScriptableObjects).
    /// </summary>
    [CustomPropertyDrawer(typeof(AliveFactBinding), true)]
    public sealed class AliveFactBindingDrawer : PropertyDrawer
    {
        private const float Pad = 4f;
        private const float LineGap = 2f;

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            float lineH = EditorGUIUtility.singleLineHeight;
            if (property.propertyType != SerializedPropertyType.ManagedReference)
            {
                return EditorGUI.GetPropertyHeight(property, label, true);
            }

            float h = Pad + lineH + Pad;
            if (property.managedReferenceValue == null)
            {
                return h;
            }

            var iter = property.Copy();
            var end = property.GetEndProperty();
            bool enter = true;
            while (iter.NextVisible(enter) && !SerializedProperty.EqualContents(iter, end))
            {
                enter = false;
                h += LineGap + EditorGUI.GetPropertyHeight(iter, true);
            }

            return h + 2f;
        }

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            if (property.propertyType != SerializedPropertyType.ManagedReference)
            {
                EditorGUI.PropertyField(position, property, label, true);
                return;
            }

            EditorGUI.BeginProperty(position, label, property);
            GUI.Box(position, GUIContent.none, EditorStyles.helpBox);

            float lineH = EditorGUIUtility.singleLineHeight;
            var inner = new Rect(position.x + Pad, position.y + Pad, position.width - Pad * 2f, lineH);

            var current = property.managedReferenceValue as AliveFactBinding;
            if (current == null)
            {
                if (GUI.Button(inner, "Choose Fact Binding Type ▾", EditorStyles.popup))
                {
                    ShowBindingTypeMenu(property, currentKeyRef: null);
                }

                EditorGUI.EndProperty();
                return;
            }

            var info = AliveFactBindingDiscovery.GetInfo(current.GetType());
            string title = info != null ? info.DisplayName : ObjectNames.NicifyVariableName(current.GetType().Name);
            var keyInfo = info != null && !string.IsNullOrWhiteSpace(info.KeyTypeId)
                ? AliveKeyDiscovery.GetKeyTypeInfo(info.KeyTypeId)
                : null;

            float x = inner.x;
            if (keyInfo != null)
            {
                var badgeRect = new Rect(x, inner.y, 48f, lineH);
                var prevCol = GUI.contentColor;
                GUI.contentColor = keyInfo.Color;
                GUI.Label(badgeRect, keyInfo.Badge, EditorStyles.miniButton);
                GUI.contentColor = prevCol;
                x += 52f;
            }

            var typeBtnRect = new Rect(x, inner.y, Mathf.Max(60f, inner.xMax - x), lineH);
            if (GUI.Button(typeBtnRect, title, EditorStyles.popup))
            {
                ShowBindingTypeMenu(property, ExtractKeyRef(current));
            }

            float y = inner.yMax + LineGap;
            var iter = property.Copy();
            var end = property.GetEndProperty();
            bool enter = true;
            while (iter.NextVisible(enter) && !SerializedProperty.EqualContents(iter, end))
            {
                enter = false;
                float childH = EditorGUI.GetPropertyHeight(iter, true);
                var childRect = new Rect(inner.x, y, inner.width, childH);
                EditorGUI.PropertyField(childRect, iter, true);
                y += childH + LineGap;
            }

            EditorGUI.EndProperty();
        }

        internal static void ShowBindingTypeMenu(SerializedProperty property, AliveKeyRefBase? currentKeyRef, Action? onChanged = null)
        {
            var so = property.serializedObject;
            string path = property.propertyPath;
            var menu = new GenericMenu();
            var all = AliveFactBindingDiscovery.GetAllBindings();

            for (int i = 0; i < all.Count; i++)
            {
                var captured = all[i];
                var keyInfo = !string.IsNullOrWhiteSpace(captured.KeyTypeId)
                    ? AliveKeyDiscovery.GetKeyTypeInfo(captured.KeyTypeId)
                    : null;
                string itemLabel = keyInfo != null
                    ? $"{keyInfo.Category}/{captured.DisplayName}"
                    : captured.DisplayName;

                menu.AddItem(new GUIContent(itemLabel), false, () =>
                {
                    so.Update();
                    var prop = so.FindProperty(path);
                    if (prop == null) return;
                    var inst = captured.CreateInstance();
                    if (inst == null) return;
                    if (currentKeyRef != null && currentKeyRef.IsAssigned)
                    {
                        inst.TryAssignKey(currentKeyRef);
                    }

                    prop.managedReferenceValue = inst;
                    so.ApplyModifiedProperties();
                    onChanged?.Invoke();
                });
            }

            menu.ShowAsContext();
        }

        internal static AliveKeyRefBase? ExtractKeyRef(AliveFactBinding binding)
        {
            var cur = binding.GetType();
            while (cur != null && cur != typeof(object))
            {
                var fields = cur.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                for (int i = 0; i < fields.Length; i++)
                {
                    if (typeof(AliveKeyRefBase).IsAssignableFrom(fields[i].FieldType))
                    {
                        return fields[i].GetValue(binding) as AliveKeyRefBase;
                    }
                }

                cur = cur.BaseType;
            }

            return null;
        }
    }
}
