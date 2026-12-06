#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Alive.Core;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Unity.Editor
{
    public sealed class AliveValidationIssue
    {
        public bool IsError { get; }
        public string Category { get; }
        public string TargetName { get; }
        public string Message { get; }
        public UnityEngine.Object? TargetObject { get; }
        public bool IsMissingManagedReference { get; }

        public AliveValidationIssue(
            bool isError,
            string category,
            string targetName,
            string message,
            UnityEngine.Object? targetObject,
            bool isMissingManagedReference = false)
        {
            IsError = isError;
            Category = category;
            TargetName = targetName;
            Message = message;
            TargetObject = targetObject;
            IsMissingManagedReference = isMissingManagedReference;
        }
    }

    public sealed class AliveProjectValidationReport
    {
        public int CheckedKeyLibraries { get; internal set; }
        public int CheckedBlueprints { get; internal set; }
        public int CheckedSceneHosts { get; internal set; }
        public List<AliveValidationIssue> Issues { get; } = new List<AliveValidationIssue>(32);

        public int ErrorCount
        {
            get
            {
                int c = 0;
                for (int i = 0; i < Issues.Count; i++) if (Issues[i].IsError) c++;
                return c;
            }
        }

        public int WarningCount => Issues.Count - ErrorCount;
        public bool HasErrors => ErrorCount > 0;
    }

    /// <summary>
    /// Project-wide batch auditor &amp; CI validation entrypoint for Alive assets:
    /// checks Key Libraries, Blueprint [SerializeReference] integrity, cyclic Sub-Blueprints,
    /// orphan/unassigned Key references, Compile(), and Bind-phase Capabilities across loaded scenes.
    /// </summary>
    public static class AliveProjectValidator
    {
        public static AliveProjectValidationReport ValidateProjectForCI()
        {
            var report = new AliveProjectValidationReport();

            // 1. Collect all valid known stable key IDs across Libraries & C# code
            var knownKeyIds = new HashSet<string>(StringComparer.Ordinal);
            var keyTypes = AliveKeyDiscovery.GetAllKeyTypes();
            for (int t = 0; t < keyTypes.Count; t++)
            {
                var keys = AliveKeyDiscovery.GetAllKeys(keyTypes[t].TypeId);
                for (int k = 0; k < keys.Count; k++)
                {
                    if (!string.IsNullOrEmpty(keys[k].StableId)) knownKeyIds.Add(keys[k].StableId);
                }
            }

            // 2. Audit all AliveKeyLibraryAssets
            var libGuids = AssetDatabase.FindAssets("t:AliveKeyLibraryAsset");
            var globalStableIds = new Dictionary<string, string>(StringComparer.Ordinal);

            for (int i = 0; i < libGuids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(libGuids[i]);
                var lib = AssetDatabase.LoadAssetAtPath<AliveKeyLibraryAsset>(path);
                if (lib == null) continue;
                report.CheckedKeyLibraries++;

                for (int e = 0; e < lib.Entries.Count; e++)
                {
                    var entry = lib.Entries[e];
                    if (string.IsNullOrWhiteSpace(entry.StableId))
                    {
                        report.Issues.Add(new AliveValidationIssue(true, "KeyLibrary", lib.name,
                            $"Entry #{e} ('{entry.DisplayName}') has an empty Stable ID.", lib));
                        continue;
                    }

                    knownKeyIds.Add(entry.StableId);

                    if (globalStableIds.TryGetValue(entry.StableId, out var firstLib))
                    {
                        report.Issues.Add(new AliveValidationIssue(true, "KeyLibrary", lib.name,
                            $"Duplicate Stable ID '{entry.StableId}' ('{entry.DisplayName}') collides with '{firstLib}'.", lib));
                    }
                    else
                    {
                        globalStableIds[entry.StableId] = lib.name;
                    }

                    if (string.IsNullOrWhiteSpace(entry.DisplayName))
                    {
                        report.Issues.Add(new AliveValidationIssue(false, "KeyLibrary", lib.name,
                            $"Key '{entry.StableId}' has an empty Display Name.", lib));
                    }
                }
            }

            // 3. Audit all AliveBlueprintAssets
            var bpGuids = AssetDatabase.FindAssets("t:AliveBlueprintAsset");
            for (int i = 0; i < bpGuids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(bpGuids[i]);
                var bp = AssetDatabase.LoadAssetAtPath<AliveBlueprintAsset>(path);
                if (bp == null) continue;
                report.CheckedBlueprints++;

                if (SerializationUtility.HasManagedReferencesWithMissingTypes(bp))
                {
                    var missing = SerializationUtility.GetManagedReferencesWithMissingTypes(bp);
                    report.Issues.Add(new AliveValidationIssue(true, "Blueprint", bp.name,
                        $"Contains {missing.Length} missing [SerializeReference] type(s) (likely renamed/removed node class without [MovedFrom]).",
                        bp, isMissingManagedReference: true));
                }

                if (bp.RootNode == null)
                {
                    report.Issues.Add(new AliveValidationIssue(false, "Blueprint", bp.name,
                        "Blueprint has no RootNode authored yet.", bp));
                    continue;
                }

                // Compile check (catches cyclic Sub-Blueprints, empty containers, invalid configs)
                try
                {
                    bp.Compile(forceRecompile: true);
                }
                catch (Exception ex)
                {
                    report.Issues.Add(new AliveValidationIssue(true, "Blueprint", bp.name,
                        $"Compile failed: {ex.Message}", bp));
                }

                // Scan all AliveKeyRefBase fields for orphan IDs or unassigned slots
                AuditKeyRefsInObject(bp.RootNode, "Blueprint", bp.name, bp, knownKeyIds, report);
            }

            // 4. Audit all AliveAgentHost components in loaded scenes
            var hosts = UnityEngine.Object.FindObjectsByType<AliveAgentHost>();
            for (int i = 0; i < hosts.Length; i++)
            {
                var host = hosts[i];
                if (host == null) continue;
                report.CheckedSceneHosts++;

                if (SerializationUtility.HasManagedReferencesWithMissingTypes(host))
                {
                    report.Issues.Add(new AliveValidationIssue(true, "Scene Agent", host.name,
                        "Contains missing [SerializeReference] InitialFact binding type(s).",
                        host.gameObject, isMissingManagedReference: true));
                }

                if (host.BlueprintAsset == null)
                {
                    report.Issues.Add(new AliveValidationIssue(false, "Scene Agent", host.name,
                        "No AliveBlueprintAsset assigned on AliveAgentHost.", host.gameObject));
                    continue;
                }

                AuditKeyRefsInObject(host.InitialFacts, "Scene Agent", host.name, host.gameObject, knownKeyIds, report);

                try
                {
                    var def = host.BlueprintAsset.Compile(forceRecompile: true);
                    if (def != null)
                    {
                        var opts = new AgentBuildOptions(def).WithAgentId(host.DisplayAgentId);
                        AliveCapabilityCollector.CollectFromGameObject(host.gameObject, opts);
                        var bindReport = AgentRuntime.Validate(opts);
                        for (int d = 0; d < bindReport.Diagnostics.Count; d++)
                        {
                            var diag = bindReport.Diagnostics[d];
                            bool isErr = diag.Severity == DiagnosticSeverity.Error;
                            report.Issues.Add(new AliveValidationIssue(isErr, "Scene Agent", host.name,
                                $"[{diag.Path}] {diag.Message}", host.gameObject));
                        }
                    }
                }
                catch (Exception ex)
                {
                    report.Issues.Add(new AliveValidationIssue(true, "Scene Agent", host.name,
                        $"Bind pre-flight failed: {ex.Message}", host.gameObject));
                }
            }

            return report;
        }

        private static void AuditKeyRefsInObject(
            object root,
            string category,
            string targetName,
            UnityEngine.Object targetObj,
            HashSet<string> knownKeyIds,
            AliveProjectValidationReport report)
        {
            var visited = new HashSet<object>();
            var reportedOrphans = new HashSet<string>(StringComparer.Ordinal);

            void Walk(object? obj, string ownerPath, int depth)
            {
                if (obj == null || depth > 16) return;
                if (obj is AliveKeyRefBase kr)
                {
                    if (kr.IsAssigned && !knownKeyIds.Contains(kr.KeyId))
                    {
                        string dedup = $"{ownerPath}:{kr.KeyId}";
                        if (reportedOrphans.Add(dedup))
                        {
                            report.Issues.Add(new AliveValidationIssue(true, category, targetName,
                                $"Orphan key reference '{kr.DisplayLabel}' (id: {kr.KeyId}) in {ownerPath} — key no longer exists in any KeyLibrary or C# registry.",
                                targetObj));
                        }
                    }

                    return;
                }

                var t = obj.GetType();
                if (t.IsPrimitive || t == typeof(string) || t.IsEnum || typeof(UnityEngine.Object).IsAssignableFrom(t)) return;
                if (!t.IsValueType && !visited.Add(obj)) return;

                string nextOwner = obj is ActivityNodeModel nm ? nm.NodeId.Value : ownerPath;

                if (obj is IEnumerable enumerable)
                {
                    foreach (var item in enumerable) Walk(item, nextOwner, depth + 1);
                    return;
                }

                while (t != null && t != typeof(object))
                {
                    var fields = t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                    for (int i = 0; i < fields.Length; i++)
                    {
                        var ft = fields[i].FieldType;
                        if (ft.IsPrimitive || ft == typeof(string) || ft.IsEnum) continue;
                        Walk(fields[i].GetValue(obj), $"{nextOwner}.{fields[i].Name}", depth + 1);
                    }

                    t = t.BaseType;
                }
            }

            Walk(root, targetName, 0);
        }
    }

    /// <summary>
    /// UI Toolkit batch Project Validator &amp; Asset Health Studio window (Tools/Alive/Project Validator).
    /// </summary>
    public sealed class AliveProjectValidatorWindow : EditorWindow
    {
        private AliveProjectValidationReport? _report;
        private int _severityFilter; // 0 = All, 1 = Errors, 2 = Warnings
        private string _search = string.Empty;

        private Label? _summaryPill;
        private Label? _countsLabel;
        private Button? _cleanMissingBtn;
        private Button[]? _filterChips;
        private ScrollView? _issuesScroll;

        [MenuItem("Tools/Alive/Project Validator", false, 4)]
        [MenuItem("Window/Alive/Project Validator", false, 4)]
        public static void ShowWindow()
        {
            var win = GetWindow<AliveProjectValidatorWindow>();
            win.titleContent = new GUIContent("Alive Project Validator");
            win.minSize = new Vector2(760f, 480f);
            win.Show();
        }

        public void CreateGUI()
        {
            var root = rootVisualElement;
            AliveStudioStyle.ApplyTheme(root);
            root.style.flexDirection = FlexDirection.Column;
            root.style.paddingLeft = 10;
            root.style.paddingRight = 10;
            root.style.paddingTop = 8;
            root.style.paddingBottom = 8;

            // 1. Header & Summary Card
            var headerCard = new VisualElement();
            headerCard.AddToClassList("alive-section-card");

            var topRow = new VisualElement();
            topRow.style.flexDirection = FlexDirection.Row;
            topRow.style.alignItems = Align.Center;
            topRow.style.justifyContent = Justify.SpaceBetween;
            topRow.style.marginBottom = 6;

            var titleWrap = new VisualElement();
            titleWrap.style.flexDirection = FlexDirection.Row;
            titleWrap.style.alignItems = Align.Center;

            var title = new Label("Alive Project Validator & Asset Health");
            title.style.fontSize = 13;
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.color = new Color(0.94f, 0.96f, 1f);
            title.style.marginRight = 10;
            titleWrap.Add(title);

            _summaryPill = new Label("NOT RUN");
            _summaryPill.AddToClassList("alive-badge-pill");
            titleWrap.Add(_summaryPill);
            topRow.Add(titleWrap);

            var btnRow = new VisualElement();
            btnRow.style.flexDirection = FlexDirection.Row;
            btnRow.style.alignItems = Align.Center;

            _cleanMissingBtn = new Button(CleanAllMissingManagedRefs) { text = "Clean Missing Refs" };
            _cleanMissingBtn.AddToClassList("alive-btn-warn");
            _cleanMissingBtn.style.height = 25;
            _cleanMissingBtn.style.marginRight = 6;
            _cleanMissingBtn.style.display = DisplayStyle.None;
            btnRow.Add(_cleanMissingBtn);

            var runBtn = new Button(RunAudit) { text = "Run Full Project Audit" };
            runBtn.AddToClassList("alive-primary-btn");
            runBtn.style.height = 25;
            runBtn.style.marginBottom = 0;
            btnRow.Add(runBtn);

            topRow.Add(btnRow);
            headerCard.Add(topRow);

            _countsLabel = new Label("Scans all AliveBlueprintAssets, AliveKeyLibraries, [SerializeReference] health, cyclic Sub-Blueprints, and loaded Scene Agents.");
            _countsLabel.style.fontSize = 10.5f;
            _countsLabel.style.color = new Color(0.60f, 0.67f, 0.78f);
            headerCard.Add(_countsLabel);

            root.Add(headerCard);

            // 2. Filter Chips & Search Bar
            var filterRow = new VisualElement();
            filterRow.style.flexDirection = FlexDirection.Row;
            filterRow.style.alignItems = Align.Center;
            filterRow.style.marginBottom = 6;

            string[] chipLabels = { "All", "Errors", "Warnings" };
            _filterChips = new Button[chipLabels.Length];
            for (int i = 0; i < chipLabels.Length; i++)
            {
                int idx = i;
                var chip = new Button(() =>
                {
                    _severityFilter = idx;
                    RefreshList();
                }) { text = chipLabels[i] };
                chip.AddToClassList("alive-chip");
                _filterChips[i] = chip;
                filterRow.Add(chip);
            }

            var searchField = new ToolbarSearchField { value = _search };
            searchField.style.flexGrow = 1;
            searchField.style.height = 20;
            searchField.style.marginLeft = 8;
            searchField.RegisterValueChangedCallback(evt =>
            {
                _search = evt.newValue ?? string.Empty;
                RefreshList();
            });
            filterRow.Add(searchField);
            root.Add(filterRow);

            // 3. Issues List Card
            var listCard = new VisualElement();
            listCard.AddToClassList("alive-section-card");
            listCard.style.flexGrow = 1;
            listCard.style.marginBottom = 0;

            _issuesScroll = new ScrollView();
            _issuesScroll.style.flexGrow = 1;
            listCard.Add(_issuesScroll);
            root.Add(listCard);

            RunAudit();
        }

        public void RunAudit()
        {
            _report = AliveProjectValidator.ValidateProjectForCI();
            RefreshList();
        }

        private void CleanAllMissingManagedRefs()
        {
            if (_report == null) return;
            int cleaned = 0;
            var processed = new HashSet<UnityEngine.Object>();

            for (int i = 0; i < _report.Issues.Count; i++)
            {
                var issue = _report.Issues[i];
                if (!issue.IsMissingManagedReference || issue.TargetObject == null || !processed.Add(issue.TargetObject)) continue;
                Undo.RecordObject(issue.TargetObject, "Clean Missing Alive Managed References");
                SerializationUtility.ClearAllManagedReferencesWithMissingTypes(issue.TargetObject);
                EditorUtility.SetDirty(issue.TargetObject);
                cleaned++;
            }

            if (cleaned > 0)
            {
                AssetDatabase.SaveAssets();
                Debug.Log($"[Alive.Validator] Cleaned missing [SerializeReference] entries on {cleaned} object(s).");
                RunAudit();
            }
        }

        private void RefreshList()
        {
            if (_report == null || _issuesScroll == null || _summaryPill == null || _countsLabel == null) return;

            int errs = _report.ErrorCount;
            int warns = _report.WarningCount;

            if (errs == 0 && warns == 0)
            {
                _summaryPill.text = "✓ ALL CLEAN";
                _summaryPill.style.backgroundColor = AliveStudioStyle.LiveRunningBg;
                _summaryPill.style.color = AliveStudioStyle.LiveRunning;
            }
            else if (errs > 0)
            {
                _summaryPill.text = $"{errs} ERROR{(errs == 1 ? "" : "S")} · {warns} WARN";
                _summaryPill.style.backgroundColor = new Color(0.28f, 0.11f, 0.13f);
                _summaryPill.style.color = AliveStudioStyle.LiveFailed;
            }
            else
            {
                _summaryPill.text = $"{warns} WARNING{(warns == 1 ? "" : "S")}";
                _summaryPill.style.backgroundColor = AliveStudioStyle.LiveStoppingBg;
                _summaryPill.style.color = AliveStudioStyle.LiveStopping;
            }

            _countsLabel.text = $"Checked {_report.CheckedBlueprints} Blueprint(s)  ·  {_report.CheckedKeyLibraries} Key Librar{(_report.CheckedKeyLibraries == 1 ? "y" : "ies")}  ·  {_report.CheckedSceneHosts} Scene Agent(s)";

            bool hasMissing = false;
            for (int i = 0; i < _report.Issues.Count; i++)
            {
                if (_report.Issues[i].IsMissingManagedReference) { hasMissing = true; break; }
            }

            if (_cleanMissingBtn != null)
            {
                _cleanMissingBtn.style.display = hasMissing ? DisplayStyle.Flex : DisplayStyle.None;
            }

            if (_filterChips != null)
            {
                for (int i = 0; i < _filterChips.Length; i++)
                {
                    _filterChips[i].EnableInClassList("alive-chip--active", i == _severityFilter);
                }
            }

            _issuesScroll.Clear();
            int shown = 0;

            for (int i = 0; i < _report.Issues.Count; i++)
            {
                var issue = _report.Issues[i];
                if (_severityFilter == 1 && !issue.IsError) continue;
                if (_severityFilter == 2 && issue.IsError) continue;

                if (!string.IsNullOrWhiteSpace(_search) &&
                    issue.TargetName.IndexOf(_search, StringComparison.OrdinalIgnoreCase) < 0 &&
                    issue.Message.IndexOf(_search, StringComparison.OrdinalIgnoreCase) < 0 &&
                    issue.Category.IndexOf(_search, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                shown++;
                Color accent = issue.IsError ? AliveStudioStyle.LiveFailed : AliveStudioStyle.LiveStopping;

                var row = new VisualElement();
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.Center;
                row.style.paddingLeft = 8;
                row.style.paddingRight = 8;
                row.style.paddingTop = 5;
                row.style.paddingBottom = 5;
                row.style.marginBottom = 4;
                row.style.backgroundColor = new Color(0.105f, 0.125f, 0.165f);
                row.style.borderLeftWidth = 3;
                row.style.borderLeftColor = accent;
                row.style.borderTopLeftRadius = 5;
                row.style.borderTopRightRadius = 5;
                row.style.borderBottomLeftRadius = 5;
                row.style.borderBottomRightRadius = 5;

                var badge = new Label(issue.IsError ? "ERR" : "WARN");
                badge.AddToClassList("alive-badge-pill");
                badge.style.width = 40;
                badge.style.unityTextAlign = TextAnchor.MiddleCenter;
                badge.style.backgroundColor = new Color(accent.r, accent.g, accent.b, 0.18f);
                badge.style.color = accent;
                badge.style.marginRight = 8;
                badge.style.flexShrink = 0;
                row.Add(badge);

                var textCol = new VisualElement();
                textCol.style.flexGrow = 1;
                textCol.style.flexShrink = 1;

                var head = new Label($"[{issue.Category}]  {issue.TargetName}");
                head.style.fontSize = 11;
                head.style.unityFontStyleAndWeight = FontStyle.Bold;
                head.style.color = new Color(0.90f, 0.94f, 0.99f);
                textCol.Add(head);

                var msg = new Label(issue.Message);
                msg.style.fontSize = 10;
                msg.style.color = new Color(0.68f, 0.74f, 0.84f);
                msg.style.whiteSpace = WhiteSpace.Normal;
                msg.style.marginTop = 1;
                textCol.Add(msg);

                row.Add(textCol);

                if (issue.TargetObject != null)
                {
                    var capturedTarget = issue.TargetObject;
                    var pingBtn = new Button(() =>
                    {
                        EditorGUIUtility.PingObject(capturedTarget);
                        Selection.activeObject = capturedTarget;
                    }) { text = "Ping" };
                    pingBtn.AddToClassList("alive-mini-btn");
                    pingBtn.style.marginLeft = 8;
                    row.Add(pingBtn);

                    if (capturedTarget is AliveBlueprintAsset bp)
                    {
                        var openBtn = new Button(() =>
                        {
                            Selection.activeObject = bp;
                            EditorApplication.ExecuteMenuItem("Window/Alive/Graph Studio");
                        }) { text = "Open Studio" };
                        openBtn.AddToClassList("alive-mini-btn");
                        openBtn.style.marginRight = 0;
                        row.Add(openBtn);
                    }
                }

                _issuesScroll.Add(row);
            }

            if (shown == 0)
            {
                var okLbl = new Label(_report.Issues.Count == 0
                    ? "✓ All Blueprints, Key Libraries, and scene agents passed validation."
                    : "No issues match the current filter.");
                okLbl.style.fontSize = 11;
                okLbl.style.color = _report.Issues.Count == 0 ? AliveStudioStyle.LiveRunning : new Color(0.58f, 0.65f, 0.76f);
                okLbl.style.paddingTop = 24;
                okLbl.style.unityTextAlign = TextAnchor.MiddleCenter;
                _issuesScroll.Add(okLbl);
            }
        }
    }
}
