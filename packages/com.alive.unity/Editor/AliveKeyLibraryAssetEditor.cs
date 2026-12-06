#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Unity.Editor
{
    /// <summary>
    /// Extensible UI Toolkit Custom Inspector for AliveKeyLibraryAsset:
    /// dynamically discovers all built-in, module, and custom game [AliveKeyType] classes via TypeCache
    /// (zero closed enums) and presents calm studio cards, compact single-line rows, expandable metadata,
    /// and one-click project-wide Find References.
    /// </summary>
    [CustomEditor(typeof(AliveKeyLibraryAsset))]
    public sealed class AliveKeyLibraryAssetEditor : UnityEditor.Editor
    {
        private string _search = string.Empty;
        private string? _activeCategory;
        private readonly HashSet<string> _expandedIds = new HashSet<string>(StringComparer.Ordinal);
        private string? _refsKeyId;
        private string? _refsKeyName;
        private readonly List<(UnityEngine.Object Target, string Location)> _foundReferences = new List<(UnityEngine.Object, string)>();

        private Label? _countPill;
        private VisualElement? _entriesList;

        public override VisualElement CreateInspectorGUI()
        {
            var lib = (AliveKeyLibraryAsset)target;
            var allKeyTypes = AliveKeyDiscovery.GetAllKeyTypes();

            var root = new VisualElement();
            AliveStudioStyle.ApplyTheme(root);
            root.AddToClassList("alive-inspector-root");

            // ===== 1. Domain Header Card =====
            var headerCard = new VisualElement();
            headerCard.AddToClassList("alive-section-card");

            var titleRow = new VisualElement();
            titleRow.style.flexDirection = FlexDirection.Row;
            titleRow.style.justifyContent = Justify.SpaceBetween;
            titleRow.style.alignItems = Align.Center;
            titleRow.style.marginBottom = 5;

            var title = new Label("Alive Key Library");
            title.AddToClassList("alive-section-title");
            title.style.marginBottom = 0;
            title.style.fontSize = 12;
            titleRow.Add(title);

            _countPill = new Label();
            _countPill.AddToClassList("alive-badge-pill");
            _countPill.style.backgroundColor = new Color(0.16f, 0.22f, 0.32f);
            _countPill.style.color = new Color(0.76f, 0.86f, 0.98f);
            titleRow.Add(_countPill);
            headerCard.Add(titleRow);

            var domainProp = serializedObject.FindProperty("domainName");
            if (domainProp != null)
            {
                var domainField = new TextField("Domain");
                domainField.AddToClassList("alive-compact-field");
                domainField.tooltip = "Renaming keys is safe — Blueprints bind to immutable Stable IDs.";
                domainField.BindProperty(domainProp);
                headerCard.Add(domainField);
            }

            var subHint = new Label("Safe rename: Blueprints bind to immutable Stable IDs, never raw strings.");
            subHint.style.fontSize = 9.5f;
            subHint.style.color = new Color(0.54f, 0.60f, 0.70f);
            subHint.style.marginTop = 4;
            headerCard.Add(subHint);

            root.Add(headerCard);

            // ===== 2. Dynamic Quick-Add Typed Key Chips =====
            var addCard = new VisualElement();
            addCard.AddToClassList("alive-section-card");

            var addTitle = new Label("Quick Add Key");
            addTitle.AddToClassList("alive-section-title");
            addCard.Add(addTitle);

            var chipWrap = new VisualElement();
            chipWrap.style.flexDirection = FlexDirection.Row;
            chipWrap.style.flexWrap = Wrap.Wrap;

            for (int i = 0; i < allKeyTypes.Count; i++)
            {
                var kt = allKeyTypes[i];
                var calm = AliveStudioStyle.HarmonizeAccent(kt.Color);

                var btn = new Button(() =>
                {
                    Undo.RecordObject(lib, $"Add {kt.DisplayName}");
                    lib.AddEntry($"New {kt.DisplayName}", kt.TypeId);
                    EditorUtility.SetDirty(lib);
                    serializedObject.Update();
                    RebuildEntriesList();
                })
                {
                    text = $"+ {kt.Badge}",
                    tooltip = $"Add new {kt.DisplayName} ({kt.Category})"
                };

                btn.AddToClassList("alive-chip");
                btn.style.marginBottom = 4;
                btn.style.color = calm;
                btn.style.borderLeftColor = new Color(calm.r, calm.g, calm.b, 0.62f);
                btn.style.borderTopColor = new Color(calm.r, calm.g, calm.b, 0.35f);
                btn.style.borderRightColor = new Color(calm.r, calm.g, calm.b, 0.35f);
                btn.style.borderBottomColor = new Color(calm.r, calm.g, calm.b, 0.35f);
                btn.style.backgroundColor = new Color(calm.r, calm.g, calm.b, 0.11f);
                chipWrap.Add(btn);
            }

            addCard.Add(chipWrap);
            root.Add(addCard);

            // ===== 3. Search & Category Filter Row =====
            var categories = new List<string> { "All Categories" };
            for (int i = 0; i < allKeyTypes.Count; i++)
            {
                if (!categories.Contains(allKeyTypes[i].Category))
                {
                    categories.Add(allKeyTypes[i].Category);
                }
            }

            var filterRow = new VisualElement();
            filterRow.style.flexDirection = FlexDirection.Row;
            filterRow.style.alignItems = Align.Center;
            filterRow.style.marginBottom = 6;

            var searchField = new ToolbarSearchField { value = _search };
            searchField.style.flexGrow = 1;
            searchField.style.flexShrink = 1;
            searchField.style.width = StyleKeyword.Auto;
            searchField.style.height = 20;
            searchField.style.marginTop = 0;
            searchField.style.marginBottom = 0;
            searchField.style.marginRight = 4;
            searchField.RegisterValueChangedCallback(evt =>
            {
                _search = evt.newValue ?? string.Empty;
                RebuildEntriesList();
            });
            filterRow.Add(searchField);

            string currentCat = _activeCategory != null && categories.Contains(_activeCategory) ? _activeCategory : "All Categories";
            var catPopup = new PopupField<string>(categories, currentCat);
            catPopup.AddToClassList("alive-no-label");
            catPopup.style.width = 128;
            catPopup.style.flexShrink = 0;
            catPopup.RegisterValueChangedCallback(evt =>
            {
                _activeCategory = evt.newValue == "All Categories" ? null : evt.newValue;
                RebuildEntriesList();
            });
            filterRow.Add(catPopup);

            root.Add(filterRow);

            // ===== 4. Entries List Container =====
            _entriesList = new VisualElement();
            root.Add(_entriesList);

            Undo.UndoRedoCallback undoCb = () =>
            {
                if (target == null) return;
                serializedObject.Update();
                RebuildEntriesList();
            };
            Undo.undoRedoPerformed += undoCb;
            root.RegisterCallback<DetachFromPanelEvent>(_ => Undo.undoRedoPerformed -= undoCb);

            RebuildEntriesList();
            return root;
        }

        private void RebuildEntriesList()
        {
            if (_entriesList == null || target == null) return;
            _entriesList.Clear();
            serializedObject.Update();

            var lib = (AliveKeyLibraryAsset)target;
            var entriesProp = serializedObject.FindProperty("entries");
            if (entriesProp == null) return;

            int totalCount = entriesProp.arraySize;
            int shownCount = 0;

            for (int i = 0; i < totalCount; i++)
            {
                var elem = entriesProp.GetArrayElementAtIndex(i);
                var typeIdProp = elem.FindPropertyRelative("keyTypeId");
                var nameProp = elem.FindPropertyRelative("displayName");
                var groupProp = elem.FindPropertyRelative("group");
                var descProp = elem.FindPropertyRelative("description");
                var idProp = elem.FindPropertyRelative("stableId");
                var persProp = elem.FindPropertyRelative("persistence");

                var keyInfo = AliveKeyDiscovery.GetKeyTypeInfo(typeIdProp.stringValue);
                if (!MatchesFilter(keyInfo, _activeCategory, nameProp.stringValue, groupProp.stringValue, idProp.stringValue))
                {
                    continue;
                }

                shownCount++;
                int capturedIndex = i;
                string stableId = idProp.stringValue;
                bool expanded = _expandedIds.Contains(stableId);
                var calm = AliveStudioStyle.HarmonizeAccent(keyInfo.Color);

                var rowCard = new VisualElement();
                rowCard.style.backgroundColor = new Color(0.105f, 0.125f, 0.165f);
                rowCard.style.borderTopWidth = 1;
                rowCard.style.borderBottomWidth = 1;
                rowCard.style.borderLeftWidth = 1;
                rowCard.style.borderRightWidth = 1;
                rowCard.style.borderTopColor = new Color(0.165f, 0.20f, 0.265f);
                rowCard.style.borderBottomColor = new Color(0.165f, 0.20f, 0.265f);
                rowCard.style.borderLeftColor = new Color(calm.r, calm.g, calm.b, 0.65f);
                rowCard.style.borderRightColor = new Color(0.165f, 0.20f, 0.265f);
                rowCard.style.borderTopLeftRadius = 5;
                rowCard.style.borderTopRightRadius = 5;
                rowCard.style.borderBottomLeftRadius = 5;
                rowCard.style.borderBottomRightRadius = 5;
                rowCard.style.paddingLeft = 6;
                rowCard.style.paddingRight = 6;
                rowCard.style.paddingTop = 4;
                rowCard.style.paddingBottom = 4;
                rowCard.style.marginBottom = 4;

                // Main compact single-line row
                var mainRow = new VisualElement();
                mainRow.style.flexDirection = FlexDirection.Row;
                mainRow.style.alignItems = Align.Center;

                var badge = new Label(keyInfo.Badge)
                {
                    tooltip = $"{keyInfo.DisplayName}\nTypeId: {typeIdProp.stringValue}\nStable ID: {stableId}\n{descProp.stringValue}"
                };
                badge.AddToClassList("alive-badge-pill");
                badge.style.width = 48;
                badge.style.flexShrink = 0;
                badge.style.unityTextAlign = TextAnchor.MiddleCenter;
                badge.style.backgroundColor = new Color(calm.r, calm.g, calm.b, 0.16f);
                badge.style.color = calm;
                badge.style.marginRight = 5;
                mainRow.Add(badge);

                var nameField = new TextField { value = nameProp.stringValue, tooltip = "Key display name (safe to rename)" };
                nameField.AddToClassList("alive-no-label");
                nameField.style.flexGrow = 1;
                nameField.style.flexShrink = 1;
                nameField.style.minWidth = 64;
                nameField.style.marginRight = 4;
                nameField.BindProperty(nameProp);
                mainRow.Add(nameField);

                var groupField = new TextField { value = groupProp.stringValue, tooltip = "Category / Group folder" };
                groupField.AddToClassList("alive-no-label");
                groupField.style.width = 74;
                groupField.style.flexShrink = 0;
                groupField.style.marginRight = 4;
                groupField.BindProperty(groupProp);
                mainRow.Add(groupField);

                if (keyInfo.SupportsPersistence && persProp != null)
                {
                    var persField = new PropertyField(persProp, string.Empty);
                    persField.AddToClassList("alive-no-label");
                    persField.style.width = 74;
                    persField.style.flexShrink = 0;
                    persField.style.marginRight = 4;
                    persField.BindProperty(persProp);
                    mainRow.Add(persField);
                }

                var refsBtn = new Button(() =>
                {
                    if (string.Equals(_refsKeyId, stableId, StringComparison.Ordinal))
                    {
                        _refsKeyId = null;
                    }
                    else
                    {
                        FindKeyReferences(stableId, nameProp.stringValue);
                    }

                    RebuildEntriesList();
                })
                {
                    text = "Refs",
                    tooltip = "Find all Blueprints & Scene Agents referencing this key"
                };
                refsBtn.AddToClassList("alive-mini-btn");
                if (string.Equals(_refsKeyId, stableId, StringComparison.Ordinal))
                {
                    refsBtn.AddToClassList("alive-hud-btn--active");
                }
                mainRow.Add(refsBtn);

                var expandBtn = new Button(() =>
                {
                    if (_expandedIds.Contains(stableId)) _expandedIds.Remove(stableId);
                    else _expandedIds.Add(stableId);
                    RebuildEntriesList();
                })
                {
                    text = expanded ? "▾" : "⋯",
                    tooltip = "Toggle Tooltip, Type ID & Stable ID details"
                };
                expandBtn.AddToClassList("alive-mini-btn");
                expandBtn.style.width = 22;
                expandBtn.style.paddingLeft = 0;
                expandBtn.style.paddingRight = 0;
                mainRow.Add(expandBtn);

                var delBtn = new Button(() =>
                {
                    serializedObject.Update();
                    var arr = serializedObject.FindProperty("entries");
                    if (arr != null && capturedIndex < arr.arraySize)
                    {
                        arr.DeleteArrayElementAtIndex(capturedIndex);
                        serializedObject.ApplyModifiedProperties();
                        EditorUtility.SetDirty(lib);
                        _expandedIds.Remove(stableId);
                        RebuildEntriesList();
                    }
                })
                {
                    text = "×",
                    tooltip = "Delete key entry"
                };
                delBtn.AddToClassList("alive-mini-btn");
                delBtn.style.width = 20;
                delBtn.style.paddingLeft = 0;
                delBtn.style.paddingRight = 0;
                delBtn.style.marginRight = 0;
                mainRow.Add(delBtn);

                rowCard.Add(mainRow);

                // Expandable metadata drawer
                if (expanded)
                {
                    var details = new VisualElement();
                    details.style.marginTop = 5;
                    details.style.paddingTop = 5;
                    details.style.borderTopWidth = 1;
                    details.style.borderTopColor = new Color(1f, 1f, 1f, 0.06f);

                    var tooltipField = new TextField("Tooltip") { value = descProp.stringValue };
                    tooltipField.AddToClassList("alive-compact-field");
                    tooltipField.style.marginBottom = 2;
                    tooltipField.BindProperty(descProp);
                    details.Add(tooltipField);

                    var typeIdField = new TextField("Type ID") { value = typeIdProp.stringValue, isReadOnly = true };
                    typeIdField.AddToClassList("alive-compact-field");
                    typeIdField.SetEnabled(false);
                    typeIdField.style.marginBottom = 2;
                    details.Add(typeIdField);

                    var stableIdField = new TextField("Stable ID") { value = stableId, isReadOnly = true };
                    stableIdField.AddToClassList("alive-compact-field");
                    stableIdField.SetEnabled(false);
                    details.Add(stableIdField);

                    rowCard.Add(details);
                }

                // Inline Find References results panel
                if (string.Equals(_refsKeyId, stableId, StringComparison.Ordinal))
                {
                    var refsBox = new VisualElement();
                    refsBox.style.marginTop = 5;
                    refsBox.style.paddingLeft = 7;
                    refsBox.style.paddingRight = 7;
                    refsBox.style.paddingTop = 5;
                    refsBox.style.paddingBottom = 5;
                    refsBox.style.backgroundColor = new Color(0.075f, 0.095f, 0.135f);
                    refsBox.style.borderTopLeftRadius = 4;
                    refsBox.style.borderTopRightRadius = 4;
                    refsBox.style.borderBottomLeftRadius = 4;
                    refsBox.style.borderBottomRightRadius = 4;
                    refsBox.style.borderLeftWidth = 2;
                    refsBox.style.borderLeftColor = AliveStudioStyle.RoleFlow;

                    var refsHeader = new VisualElement();
                    refsHeader.style.flexDirection = FlexDirection.Row;
                    refsHeader.style.justifyContent = Justify.SpaceBetween;
                    refsHeader.style.alignItems = Align.Center;
                    refsHeader.style.marginBottom = 4;

                    var refsTitle = new Label($"References to '{_refsKeyName}' ({_foundReferences.Count})");
                    refsTitle.style.fontSize = 10.5f;
                    refsTitle.style.unityFontStyleAndWeight = FontStyle.Bold;
                    refsTitle.style.color = new Color(0.76f, 0.86f, 0.98f);
                    refsHeader.Add(refsTitle);

                    var closeBtn = new Button(() =>
                    {
                        _refsKeyId = null;
                        RebuildEntriesList();
                    }) { text = "Close" };
                    closeBtn.AddToClassList("alive-mini-btn");
                    closeBtn.style.marginRight = 0;
                    refsHeader.Add(closeBtn);
                    refsBox.Add(refsHeader);

                    if (_foundReferences.Count == 0)
                    {
                        var noneLbl = new Label("No Blueprints or active scene Agents reference this key.");
                        noneLbl.style.fontSize = 10;
                        noneLbl.style.color = new Color(0.56f, 0.62f, 0.72f);
                        refsBox.Add(noneLbl);
                    }
                    else
                    {
                        for (int r = 0; r < _foundReferences.Count; r++)
                        {
                            var rf = _foundReferences[r];
                            var rfRow = new VisualElement();
                            rfRow.style.flexDirection = FlexDirection.Row;
                            rfRow.style.alignItems = Align.Center;
                            rfRow.style.justifyContent = Justify.SpaceBetween;
                            rfRow.style.marginBottom = 2;

                            var locLbl = new Label(rf.Location);
                            locLbl.style.fontSize = 10;
                            locLbl.style.color = new Color(0.84f, 0.88f, 0.95f);
                            locLbl.style.flexShrink = 1;
                            rfRow.Add(locLbl);

                            if (rf.Target != null)
                            {
                                var capturedTarget = rf.Target;
                                var pingBtn = new Button(() =>
                                {
                                    EditorGUIUtility.PingObject(capturedTarget);
                                    Selection.activeObject = capturedTarget;
                                }) { text = "Ping" };
                                pingBtn.AddToClassList("alive-mini-btn");
                                pingBtn.style.marginRight = 0;
                                rfRow.Add(pingBtn);
                            }

                            refsBox.Add(rfRow);
                        }
                    }

                    rowCard.Add(refsBox);
                }

                _entriesList.Add(rowCard);
            }

            if (_countPill != null)
            {
                _countPill.text = shownCount == totalCount
                    ? $"{totalCount} key{(totalCount == 1 ? "" : "s")}"
                    : $"{shownCount} / {totalCount} keys";
            }

            if (shownCount == 0)
            {
                var emptyLbl = new Label(totalCount == 0
                    ? "Library is empty — click any '+ TYPE' chip above to add a typed key."
                    : "No keys match the active search/category filter.");
                emptyLbl.style.fontSize = 10.5f;
                emptyLbl.style.color = new Color(0.56f, 0.62f, 0.72f);
                emptyLbl.style.paddingTop = 10;
                emptyLbl.style.paddingBottom = 10;
                emptyLbl.style.unityTextAlign = TextAnchor.MiddleCenter;
                _entriesList.Add(emptyLbl);
            }
        }

        private void FindKeyReferences(string stableId, string displayName)
        {
            _refsKeyId = stableId;
            _refsKeyName = displayName;
            _foundReferences.Clear();
            if (string.IsNullOrWhiteSpace(stableId)) return;

            var guids = AssetDatabase.FindAssets("t:AliveBlueprintAsset");
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                var bp = AssetDatabase.LoadAssetAtPath<AliveBlueprintAsset>(path);
                if (bp == null || bp.RootNode == null) continue;
                int count = CountKeyRefsInGraph(bp.RootNode, stableId);
                if (count > 0)
                {
                    _foundReferences.Add((bp, $"[Blueprint] {bp.name} ({count} ref{(count == 1 ? "" : "s")})"));
                }
            }

            var hosts = UnityEngine.Object.FindObjectsByType<AliveAgentHost>();
            for (int i = 0; i < hosts.Length; i++)
            {
                var h = hosts[i];
                if (h == null) continue;
                int count = CountKeyRefsInGraph(h.InitialFacts, stableId);
                if (count > 0)
                {
                    _foundReferences.Add((h.gameObject, $"[Scene Agent] {h.name} InitialFacts ({count})"));
                }
            }
        }

        private static int CountKeyRefsInGraph(object root, string stableId)
        {
            int count = 0;
            var visited = new HashSet<object>();

            void Walk(object? obj, int depth)
            {
                if (obj == null || depth > 14) return;
                if (obj is AliveKeyRefBase kr)
                {
                    if (kr.IsAssigned && string.Equals(kr.KeyId, stableId, StringComparison.Ordinal))
                    {
                        count++;
                    }

                    return;
                }

                var t = obj.GetType();
                if (t.IsPrimitive || t == typeof(string) || t.IsEnum || typeof(UnityEngine.Object).IsAssignableFrom(t)) return;
                if (!t.IsValueType && !visited.Add(obj)) return;

                if (obj is IEnumerable enumerable)
                {
                    foreach (var item in enumerable) Walk(item, depth + 1);
                    return;
                }

                while (t != null && t != typeof(object))
                {
                    var fields = t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                    for (int i = 0; i < fields.Length; i++)
                    {
                        var ft = fields[i].FieldType;
                        if (ft.IsPrimitive || ft == typeof(string) || ft.IsEnum) continue;
                        Walk(fields[i].GetValue(obj), depth + 1);
                    }

                    t = t.BaseType;
                }
            }

            Walk(root, 0);
            return count;
        }

        private bool MatchesFilter(AliveKeyTypeInfo keyInfo, string? activeCategory, string name, string group, string id)
        {
            if (activeCategory != null && !string.Equals(keyInfo.Category, activeCategory, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(_search)) return true;
            return name.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   group.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   keyInfo.Badge.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   id.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
