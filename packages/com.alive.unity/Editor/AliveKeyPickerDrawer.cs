#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Unity.Editor
{
    /// <summary>
    /// Searchable hierarchical AdvancedDropdown listing all matching designer AliveKeyLibraryAsset entries
    /// and programmer-declared C# static keys for any open KeyTypeId (zero closed enums!).
    /// </summary>
    public sealed class AliveKeyPickerDropdown : AdvancedDropdown
    {
        private readonly string _keyTypeId;
        private readonly AliveKeyTypeInfo _typeInfo;
        private readonly Action<DiscoveredAliveKey?> _onSelected;
        private readonly Action _onCreateNew;

        public AliveKeyPickerDropdown(
            AdvancedDropdownState state,
            string keyTypeId,
            Action<DiscoveredAliveKey?> onSelected,
            Action onCreateNew)
            : base(state)
        {
            _keyTypeId = keyTypeId;
            _typeInfo = AliveKeyDiscovery.GetKeyTypeInfo(keyTypeId);
            _onSelected = onSelected;
            _onCreateNew = onCreateNew;
            minimumSize = new Vector2(320f, 340f);
        }

        protected override AdvancedDropdownItem BuildRoot()
        {
            var root = new AdvancedDropdownItem($"Select {_typeInfo.DisplayName}");
            root.AddChild(new ActionItem("✕  Clear Selection", () => _onSelected(null)));
            root.AddChild(new ActionItem($"+  Create New {_typeInfo.DisplayName}...", _onCreateNew));
            root.AddSeparator();

            var keys = AliveKeyDiscovery.GetAllKeys(_keyTypeId);
            var folderCache = new Dictionary<string, AdvancedDropdownItem>(StringComparer.Ordinal);

            if (keys.Count == 0)
            {
                root.AddChild(new AdvancedDropdownItem("(No matching keys found — click Create New above)"));
            }

            for (int i = 0; i < keys.Count; i++)
            {
                var k = keys[i];
                var parent = GetOrCreateFolder(root, folderCache, k.CategoryPath);
                string label = k.IsCodeKey ? $"[C#] {k.DisplayName}" : k.DisplayName;
                parent.AddChild(new KeyItem(label, k));
            }

            return root;
        }

        protected override void ItemSelected(AdvancedDropdownItem item)
        {
            if (item is KeyItem ki)
            {
                _onSelected(ki.Key);
            }
            else if (item is ActionItem ai)
            {
                ai.Callback();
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

        private sealed class KeyItem : AdvancedDropdownItem
        {
            public readonly DiscoveredAliveKey Key;
            public KeyItem(string name, DiscoveredAliveKey key) : base(name) => Key = key;
        }

        private sealed class ActionItem : AdvancedDropdownItem
        {
            public readonly Action Callback;
            public ActionItem(string name, Action callback) : base(name) => Callback = callback;
        }
    }

    /// <summary>
    /// Compact utility modal for creating a new typed key of any open KeyTypeId inside an AliveKeyLibraryAsset
    /// (auto-creating Assets/AliveKeyLibrary.asset on first use if no library exists yet).
    /// </summary>
    public sealed class AliveQuickCreateKeyWindow : EditorWindow
    {
        private string _keyTypeId = BoolFactRef.TypeId;
        private AliveKeyTypeInfo _typeInfo = AliveKeyDiscovery.GetKeyTypeInfo(BoolFactRef.TypeId);
        private AliveKeyLibraryAsset? _targetLibrary;
        private string _displayName = "New Key";
        private string _group = "General";
        private string _description = string.Empty;
        private FactPersistence _persistence = FactPersistence.Transient;
        private Action<AliveKeyLibraryAsset, AliveKeyEntry>? _onCreated;

        public static void Open(
            string keyTypeId,
            AliveKeyLibraryAsset? preferredLibrary,
            Action<AliveKeyLibraryAsset, AliveKeyEntry> onCreated)
        {
            var info = AliveKeyDiscovery.GetKeyTypeInfo(keyTypeId);
            var win = CreateInstance<AliveQuickCreateKeyWindow>();
            win.titleContent = new GUIContent($"Create {info.DisplayName}");
            win._keyTypeId = keyTypeId;
            win._typeInfo = info;
            win._onCreated = onCreated;
            win._displayName = $"New {info.DisplayName}";

            if (preferredLibrary != null)
            {
                win._targetLibrary = preferredLibrary;
            }
            else
            {
                var libs = AliveKeyDiscovery.FindAllLibraries();
                if (libs.Count > 0) win._targetLibrary = libs[0];
            }

            win.minSize = new Vector2(360f, 200f);
            win.maxSize = new Vector2(460f, 240f);
            win.ShowUtility();
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField($"New {_typeInfo.DisplayName} [{_typeInfo.Badge}]", EditorStyles.boldLabel);
            EditorGUILayout.Space(4f);

            EditorGUILayout.BeginHorizontal();
            _targetLibrary = (AliveKeyLibraryAsset?)EditorGUILayout.ObjectField("Key Library", _targetLibrary, typeof(AliveKeyLibraryAsset), false);
            if (GUILayout.Button("New Lib...", GUILayout.Width(72f)))
            {
                string path = EditorUtility.SaveFilePanelInProject("Create Alive Key Library", "GameKeyLibrary", "asset", "Choose library location");
                if (!string.IsNullOrEmpty(path))
                {
                    var lib = CreateInstance<AliveKeyLibraryAsset>();
                    lib.DomainName = System.IO.Path.GetFileNameWithoutExtension(path);
                    AssetDatabase.CreateAsset(lib, path);
                    AssetDatabase.SaveAssets();
                    _targetLibrary = lib;
                }
            }
            EditorGUILayout.EndHorizontal();

            _displayName = EditorGUILayout.TextField("Display Name", _displayName);
            _group = EditorGUILayout.TextField("Group", _group);
            _description = EditorGUILayout.TextField("Description", _description);

            if (_typeInfo.SupportsPersistence)
            {
                _persistence = (FactPersistence)EditorGUILayout.EnumPopup("Persistence", _persistence);
            }

            EditorGUILayout.Space(10f);
            using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(_displayName)))
            {
                string btnLabel = _targetLibrary == null ? "Auto-Create Library & Assign" : "Create & Assign";
                if (GUILayout.Button(btnLabel, GUILayout.Height(26f)))
                {
                    if (_targetLibrary == null)
                    {
                        const string defaultLibPath = "Assets/AliveKeyLibrary.asset";
                        _targetLibrary = AssetDatabase.LoadAssetAtPath<AliveKeyLibraryAsset>(defaultLibPath);
                        if (_targetLibrary == null)
                        {
                            _targetLibrary = CreateInstance<AliveKeyLibraryAsset>();
                            _targetLibrary.DomainName = "Game";
                            AssetDatabase.CreateAsset(_targetLibrary, defaultLibPath);
                        }
                    }

                    Undo.RecordObject(_targetLibrary, "Add Alive Key");
                    var entry = _targetLibrary.AddEntry(_displayName, _keyTypeId, _group, _description, _persistence);
                    EditorUtility.SetDirty(_targetLibrary);
                    AssetDatabase.SaveAssets();
                    _onCreated?.Invoke(_targetLibrary, entry);
                    Close();
                }
            }
        }
    }

    /// <summary>
    /// Universal zero-string PropertyDrawer for ANY AliveKeyRefBase subclass (built-in, module, or custom game key).
    /// Supports both direct concrete fields and polymorphic [SerializeReference] fields (e.g. AliveFactRefBase, AliveSignalRefBase)
    /// across UI Toolkit (Graph Studio) and IMGUI (Unity Inspector) with zero closed-enum coupling.
    /// </summary>
    [CustomPropertyDrawer(typeof(AliveKeyRefBase), useForChildren: true)]
    public sealed class AliveKeyRefDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var container = new VisualElement();
            var baseFieldType = ResolveBaseFieldType(fieldInfo?.FieldType);
            bool isPolymorphic = property.propertyType == SerializedPropertyType.ManagedReference;
            var so = property.serializedObject;
            string propPath = property.propertyPath;
            string displayName = property.displayName;

            void Rebuild()
            {
                container.Clear();
                so.Update();
                var prop = so.FindProperty(propPath);
                if (prop == null) return;

                var row = new VisualElement();
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.Center;
                row.style.marginTop = 2;
                row.style.marginBottom = 2;

                var fieldLabel = new Label(displayName);
                fieldLabel.AddToClassList("alive-key-label");
                fieldLabel.style.minWidth = 72;
                fieldLabel.style.maxWidth = 104;
                fieldLabel.style.flexShrink = 1;
                fieldLabel.style.overflow = Overflow.Hidden;
                fieldLabel.style.textOverflow = TextOverflow.Ellipsis;
                fieldLabel.style.whiteSpace = WhiteSpace.NoWrap;
                fieldLabel.style.color = new Color(0.62f, 0.68f, 0.78f);
                fieldLabel.style.fontSize = 11;
                fieldLabel.style.marginRight = 4;
                row.Add(fieldLabel);

                if (isPolymorphic && prop.managedReferenceValue == null)
                {
                    var chooseBtn = new Button(() => ShowPolymorphicTypeMenu(prop, baseFieldType, Rebuild))
                    {
                        text = "Choose Key Type ▾"
                    };
                    chooseBtn.style.flexGrow = 1;
                    chooseBtn.style.height = 20;
                    chooseBtn.style.fontSize = 11;
                    row.Add(chooseBtn);
                    container.Add(row);
                    return;
                }

                Type? effectiveType = isPolymorphic ? prop.managedReferenceValue?.GetType() : baseFieldType;
                string keyTypeId = AliveKeyDiscovery.ResolveTypeIdFromRefType(effectiveType);
                var typeInfo = AliveKeyDiscovery.GetKeyTypeInfo(keyTypeId);
                var badgeColor = typeInfo.Color;

                if (isPolymorphic)
                {
                    var badgeBtn = new Button(() => ShowPolymorphicTypeMenu(prop, baseFieldType, Rebuild))
                    {
                        text = $"{typeInfo.Badge} ▾",
                        tooltip = $"Click to switch polymorphic key type ({typeInfo.DisplayName})"
                    };
                    badgeBtn.style.fontSize = 9;
                    badgeBtn.style.unityFontStyleAndWeight = FontStyle.Bold;
                    badgeBtn.style.color = badgeColor;
                    badgeBtn.style.backgroundColor = new Color(badgeColor.r * 0.22f, badgeColor.g * 0.22f, badgeColor.b * 0.22f, 0.9f);
                    badgeBtn.style.paddingLeft = 4;
                    badgeBtn.style.paddingRight = 4;
                    badgeBtn.style.paddingTop = 1;
                    badgeBtn.style.paddingBottom = 1;
                    badgeBtn.style.marginRight = 4;
                    badgeBtn.style.height = 19;
                    row.Add(badgeBtn);
                }
                else
                {
                    var badge = new Label(typeInfo.Badge);
                    badge.style.fontSize = 9;
                    badge.style.unityFontStyleAndWeight = FontStyle.Bold;
                    badge.style.color = badgeColor;
                    badge.style.backgroundColor = new Color(badgeColor.r * 0.22f, badgeColor.g * 0.22f, badgeColor.b * 0.22f, 0.9f);
                    badge.style.paddingLeft = 4;
                    badge.style.paddingRight = 4;
                    badge.style.paddingTop = 2;
                    badge.style.paddingBottom = 2;
                    badge.style.marginRight = 4;
                    badge.style.borderTopLeftRadius = 3;
                    badge.style.borderTopRightRadius = 3;
                    badge.style.borderBottomLeftRadius = 3;
                    badge.style.borderBottomRightRadius = 3;
                    row.Add(badge);
                }

                var pickerBtn = new Button();
                pickerBtn.style.flexGrow = 1;
                pickerBtn.style.flexShrink = 1;
                pickerBtn.style.minWidth = 40;
                pickerBtn.style.overflow = Overflow.Hidden;
                pickerBtn.style.textOverflow = TextOverflow.Ellipsis;
                pickerBtn.style.whiteSpace = WhiteSpace.NoWrap;
                pickerBtn.style.unityTextAlign = TextAnchor.MiddleLeft;
                pickerBtn.style.height = 20;
                pickerBtn.style.fontSize = 10.5f;

                void RefreshButtonVisual()
                {
                    so.Update();
                    var p = so.FindProperty(propPath);
                    if (p == null) return;
                    string labelText = GetCurrentLabel(p, out bool assigned);
                    pickerBtn.text = assigned ? labelText : $"Select {typeInfo.Badge}...";
                    pickerBtn.style.color = assigned ? Color.white : new Color(1f, 0.78f, 0.35f);
                    var keyIdProp = p.FindPropertyRelative("keyId");
                    pickerBtn.tooltip = assigned ? $"Stable Key ID: {keyIdProp?.stringValue}" : "Click to pick a typed key without typing strings";
                }

                pickerBtn.clicked += () =>
                {
                    so.Update();
                    var p = so.FindProperty(propPath);
                    if (p == null) return;
                    ShowPicker(pickerBtn.worldBound, p, keyTypeId, RefreshButtonVisual);
                };
                row.Add(pickerBtn);

                var createBtn = new Button(() =>
                {
                    so.Update();
                    var p = so.FindProperty(propPath);
                    if (p == null) return;
                    var libProp = p.FindPropertyRelative("library");
                    var currentLib = libProp?.objectReferenceValue as AliveKeyLibraryAsset;
                    AliveQuickCreateKeyWindow.Open(keyTypeId, currentLib, (lib, entry) =>
                    {
                        so.Update();
                        var p2 = so.FindProperty(propPath);
                        if (p2 != null)
                        {
                            AssignLibraryEntry(p2, lib, entry);
                            RefreshButtonVisual();
                        }
                    });
                }) { text = "+" };
                createBtn.tooltip = $"Create a new {typeInfo.DisplayName} in an AliveKeyLibraryAsset";
                createBtn.style.width = 20;
                createBtn.style.height = 20;
                createBtn.style.marginLeft = 2;
                row.Add(createBtn);

                var pingBtn = new Button(() =>
                {
                    so.Update();
                    var p = so.FindProperty(propPath);
                    var libProp = p?.FindPropertyRelative("library");
                    if (libProp?.objectReferenceValue != null)
                    {
                        EditorGUIUtility.PingObject(libProp.objectReferenceValue);
                    }
                }) { text = "◎" };
                pingBtn.tooltip = "Ping source Key Library asset in Project";
                pingBtn.style.width = 20;
                pingBtn.style.height = 20;
                pingBtn.style.marginLeft = 2;
                row.Add(pingBtn);

                RefreshButtonVisual();
                container.Add(row);
            }

            Rebuild();
            return container;
        }

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            var baseFieldType = ResolveBaseFieldType(fieldInfo?.FieldType);
            bool isPolymorphic = property.propertyType == SerializedPropertyType.ManagedReference;

            EditorGUI.BeginProperty(position, label, property);
            var contentRect = EditorGUI.PrefixLabel(position, label);

            if (isPolymorphic && property.managedReferenceValue == null)
            {
                if (GUI.Button(contentRect, "Choose Key Type ▾", EditorStyles.popup))
                {
                    ShowPolymorphicTypeMenu(property, baseFieldType, onChanged: null);
                }

                EditorGUI.EndProperty();
                return;
            }

            Type? effectiveType = isPolymorphic ? property.managedReferenceValue?.GetType() : baseFieldType;
            string keyTypeId = AliveKeyDiscovery.ResolveTypeIdFromRefType(effectiveType);
            var typeInfo = AliveKeyDiscovery.GetKeyTypeInfo(keyTypeId);

            float badgeW = isPolymorphic ? 58f : 48f;
            const float btnW = 22f;
            float pickerW = Mathf.Max(40f, contentRect.width - badgeW - btnW * 2f - 6f);

            var badgeRect = new Rect(contentRect.x, contentRect.y, badgeW, contentRect.height);
            var pickerRect = new Rect(badgeRect.xMax + 2f, contentRect.y, pickerW, contentRect.height);
            var addRect = new Rect(pickerRect.xMax + 2f, contentRect.y, btnW, contentRect.height);
            var pingRect = new Rect(addRect.xMax + 2f, contentRect.y, btnW, contentRect.height);

            var prevColor = GUI.contentColor;
            GUI.contentColor = typeInfo.Color;
            if (isPolymorphic)
            {
                if (GUI.Button(badgeRect, new GUIContent($"{typeInfo.Badge} ▾", $"Switch key type ({typeInfo.DisplayName})"), EditorStyles.miniButton))
                {
                    ShowPolymorphicTypeMenu(property, baseFieldType, onChanged: null);
                }
            }
            else
            {
                GUI.Box(badgeRect, typeInfo.Badge, EditorStyles.miniButton);
            }
            GUI.contentColor = prevColor;

            string display = GetCurrentLabel(property, out bool assigned);
            GUI.contentColor = assigned ? Color.white : new Color(1f, 0.8f, 0.35f);
            if (GUI.Button(pickerRect, assigned ? display : $"Select {typeInfo.Badge}...", EditorStyles.popup))
            {
                ShowPicker(pickerRect, property, keyTypeId, onChanged: null);
            }
            GUI.contentColor = prevColor;

            if (GUI.Button(addRect, new GUIContent("+", $"Create new {typeInfo.DisplayName}"), EditorStyles.miniButton))
            {
                var libProp = property.FindPropertyRelative("library");
                var currentLib = libProp?.objectReferenceValue as AliveKeyLibraryAsset;
                AliveQuickCreateKeyWindow.Open(keyTypeId, currentLib, (lib, entry) => AssignLibraryEntry(property, lib, entry));
            }

            var libObj = property.FindPropertyRelative("library")?.objectReferenceValue;
            using (new EditorGUI.DisabledScope(libObj == null))
            {
                if (GUI.Button(pingRect, new GUIContent("◎", "Ping Key Library asset"), EditorStyles.miniButton))
                {
                    EditorGUIUtility.PingObject(libObj);
                }
            }

            EditorGUI.EndProperty();
        }

        private static Type ResolveBaseFieldType(Type? fieldType)
        {
            if (fieldType == null) return typeof(AliveKeyRefBase);
            if (fieldType.IsArray) return fieldType.GetElementType() ?? typeof(AliveKeyRefBase);
            if (fieldType.IsGenericType && fieldType.GetGenericTypeDefinition() == typeof(List<>))
            {
                return fieldType.GetGenericArguments()[0];
            }

            return fieldType;
        }

        private static void ShowPolymorphicTypeMenu(SerializedProperty property, Type baseFieldType, Action? onChanged)
        {
            var so = property.serializedObject;
            string path = property.propertyPath;
            var currentType = property.managedReferenceValue?.GetType();

            var menu = new GenericMenu();
            var allTypes = AliveKeyDiscovery.GetAllKeyTypes();
            for (int i = 0; i < allTypes.Count; i++)
            {
                var info = allTypes[i];
                if (!baseFieldType.IsAssignableFrom(info.RefType)) continue;
                if (info.RefType.IsAbstract || info.RefType.GetConstructor(Type.EmptyTypes) == null) continue;

                var captured = info;
                string label = $"{captured.Category}/{captured.DisplayName} ({captured.Badge})";
                menu.AddItem(new GUIContent(label), captured.RefType == currentType, () =>
                {
                    so.Update();
                    var p = so.FindProperty(path);
                    if (p == null) return;
                    p.managedReferenceValue = Activator.CreateInstance(captured.RefType);
                    so.ApplyModifiedProperties();
                    EditorUtility.SetDirty(so.targetObject);
                    onChanged?.Invoke();
                });
            }

            menu.ShowAsContext();
        }

        private static void ShowPicker(Rect anchorRect, SerializedProperty property, string keyTypeId, Action? onChanged)
        {
            var capturedObject = property.serializedObject;
            string propPath = property.propertyPath;

            var dropdown = new AliveKeyPickerDropdown(
                new AdvancedDropdownState(),
                keyTypeId,
                selected =>
                {
                    capturedObject.Update();
                    var prop = capturedObject.FindProperty(propPath);
                    if (prop == null) return;

                    if (selected == null)
                    {
                        ClearProperty(prop);
                    }
                    else if (selected.Value.SourceLibrary != null)
                    {
                        var entry = selected.Value.SourceLibrary.FindByStableId(selected.Value.StableId);
                        if (entry != null) AssignLibraryEntry(prop, selected.Value.SourceLibrary, entry);
                    }
                    else
                    {
                        AssignCodeKey(prop, selected.Value.StableId, selected.Value.DisplayName);
                    }

                    onChanged?.Invoke();
                },
                onCreateNew: () =>
                {
                    capturedObject.Update();
                    var prop = capturedObject.FindProperty(propPath);
                    var currentLib = prop?.FindPropertyRelative("library")?.objectReferenceValue as AliveKeyLibraryAsset;
                    AliveQuickCreateKeyWindow.Open(keyTypeId, currentLib, (lib, entry) =>
                    {
                        capturedObject.Update();
                        var p2 = capturedObject.FindProperty(propPath);
                        if (p2 != null)
                        {
                            AssignLibraryEntry(p2, lib, entry);
                            onChanged?.Invoke();
                        }
                    });
                });

            dropdown.Show(anchorRect);
        }

        private static void AssignLibraryEntry(SerializedProperty prop, AliveKeyLibraryAsset lib, AliveKeyEntry entry)
        {
            prop.serializedObject.Update();
            prop.FindPropertyRelative("library").objectReferenceValue = lib;
            prop.FindPropertyRelative("keyId").stringValue = entry.StableId;
            prop.FindPropertyRelative("cachedDisplayName").stringValue = $"{lib.DomainName}/{entry.DisplayName}";
            prop.serializedObject.ApplyModifiedProperties();
            EditorUtility.SetDirty(prop.serializedObject.targetObject);
        }

        private static void AssignCodeKey(SerializedProperty prop, string stableId, string displayName)
        {
            prop.serializedObject.Update();
            prop.FindPropertyRelative("library").objectReferenceValue = null;
            prop.FindPropertyRelative("keyId").stringValue = stableId;
            prop.FindPropertyRelative("cachedDisplayName").stringValue = displayName;
            prop.serializedObject.ApplyModifiedProperties();
            EditorUtility.SetDirty(prop.serializedObject.targetObject);
        }

        private static void ClearProperty(SerializedProperty prop)
        {
            prop.serializedObject.Update();
            prop.FindPropertyRelative("library").objectReferenceValue = null;
            prop.FindPropertyRelative("keyId").stringValue = string.Empty;
            prop.FindPropertyRelative("cachedDisplayName").stringValue = string.Empty;
            prop.serializedObject.ApplyModifiedProperties();
            EditorUtility.SetDirty(prop.serializedObject.targetObject);
        }

        private static string GetCurrentLabel(SerializedProperty prop, out bool assigned)
        {
            var keyIdProp = prop.FindPropertyRelative("keyId");
            string keyId = keyIdProp != null ? keyIdProp.stringValue : string.Empty;
            if (string.IsNullOrWhiteSpace(keyId))
            {
                assigned = false;
                return string.Empty;
            }

            assigned = true;
            var libProp = prop.FindPropertyRelative("library");
            if (libProp?.objectReferenceValue is AliveKeyLibraryAsset lib)
            {
                var entry = lib.FindByStableId(keyId);
                if (entry != null)
                {
                    return $"{lib.DomainName}/{entry.DisplayName}";
                }

                return $"⚠ Missing ({keyId})";
            }

            var cached = prop.FindPropertyRelative("cachedDisplayName")?.stringValue;
            return !string.IsNullOrWhiteSpace(cached) ? cached! : keyId;
        }
    }
}
