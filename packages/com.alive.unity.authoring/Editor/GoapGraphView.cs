#nullable enable
using System;
using System.Collections.Generic;
using Alive.Editor.Graph;
using Alive.GOAP;
using Alive.Unity;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Unity.Authoring.Editor
{
    /// <summary>
    /// Native GOAP Planner Board for Alive Graph Studio (auto-discovered via TypeCache).
    /// Features:
    /// - Clean 3-column designer board: World Sensors | Goals | Actions
    /// - Zero-string Searchable Key Pickers for every BoolFactRef and WorldAtomRef
    /// - One-click drill-down ("Open Activity ↗") from any GOAP Action into its nested Activity graph
    /// - Built-in live A* Plan Simulator running real AStarGoapPlanner.Instance directly in Edit Mode
    /// </summary>
    public sealed class GoapGraphView : IAliveGraphView
    {
        public int Priority => 100;
        public string ViewBadge => "GOAP";
        public bool PreferCollapsedSidebar => true;

        public bool CanHandle(ActivityNodeModel scopeRoot) => scopeRoot is GoapNodeModel;

        public VisualElement BuildView(IAliveGraphViewContext context)
        {
            var controller = new GoapBoardController(context, (GoapNodeModel)context.ScopeRoot);
            controller.Root.userData = controller;
            controller.UpdateLiveOverlay(context.LiveSnapshot);
            return controller.Root;
        }

        public void UpdateLiveOverlay(VisualElement viewRoot, IAliveGraphViewContext context)
        {
            if (viewRoot.userData is GoapBoardController controller)
            {
                controller.UpdateLiveOverlay(context.LiveSnapshot);
            }
        }

        public void AutoLayout(IAliveGraphViewContext context)
        {
            context.SetStatus("GOAP Board uses responsive 3-column layout automatically.");
        }

        public void ResetCamera(IAliveGraphViewContext context)
        {
            // Responsive board requires no pan/zoom reset.
        }

        private sealed class GoapBoardController
        {
            private readonly IAliveGraphViewContext _ctx;
            private readonly GoapNodeModel _goap;

            private readonly VisualElement _root;
            private readonly VisualElement _columnsHost;
            private readonly VisualElement _simAtomsRow;
            private readonly VisualElement _simResultHost;
            private readonly VisualElement _simGoalDropHost;
            private readonly Label _summaryLabel;
            private readonly Label _liveBanner;
            private readonly Dictionary<string, VisualElement> _goalCards = new Dictionary<string, VisualElement>(StringComparer.Ordinal);
            private readonly Dictionary<string, VisualElement> _actionCards = new Dictionary<string, VisualElement>(StringComparer.Ordinal);
            private readonly Dictionary<string, string> _diagScratch = new Dictionary<string, string>(StringComparer.Ordinal);

            private readonly Dictionary<string, bool> _simAtomState = new Dictionary<string, bool>(StringComparer.Ordinal);
            private int _selectedSimGoalIndex = -1; // -1 = Best Priority Goal

            public VisualElement Root => _root;

            public GoapBoardController(IAliveGraphViewContext ctx, GoapNodeModel goap)
            {
                _ctx = ctx;
                _goap = goap;

                _root = new VisualElement();
                _root.style.flexGrow = 1;
                _root.style.flexDirection = FlexDirection.Column;
                _root.style.backgroundColor = new Color(0.11f, 0.12f, 0.14f);

                // 1. Top Settings Bar
                var topBar = new VisualElement();
                topBar.style.flexDirection = FlexDirection.Row;
                topBar.style.alignItems = Align.Center;
                topBar.style.flexWrap = Wrap.Wrap;
                topBar.style.paddingLeft = 10;
                topBar.style.paddingRight = 10;
                topBar.style.paddingTop = 6;
                topBar.style.paddingBottom = 6;
                topBar.style.backgroundColor = new Color(0.15f, 0.16f, 0.19f);
                topBar.style.borderBottomWidth = 1;
                topBar.style.borderBottomColor = new Color(0.24f, 0.26f, 0.30f);

                var modeField = new EnumField("Mode", _goap.planningMode);
                modeField.AddToClassList("alive-compact-field");
                modeField.style.width = 166;
                modeField.style.marginRight = 14;
                modeField.RegisterValueChangedCallback(evt =>
                {
                    Undo.RecordObject(_ctx.Asset, "Change GOAP Mode");
                    _goap.planningMode = (GoapPlanningMode)evt.newValue;
                    EditorUtility.SetDirty(_ctx.Asset);
                });
                topBar.Add(modeField);

                var nodesField = new IntegerField("Nodes/Tick") { value = _goap.maxNodesPerTick };
                nodesField.AddToClassList("alive-compact-field");
                nodesField.style.width = 132;
                nodesField.style.marginRight = 14;
                nodesField.RegisterValueChangedCallback(evt =>
                {
                    Undo.RecordObject(_ctx.Asset, "Change GOAP Max Nodes");
                    _goap.maxNodesPerTick = Mathf.Max(1, evt.newValue);
                    EditorUtility.SetDirty(_ctx.Asset);
                });
                topBar.Add(nodesField);

                var contToggle = new Toggle("Continuous") { value = _goap.continuousExecution };
                contToggle.AddToClassList("alive-compact-field");
                contToggle.style.marginRight = 16;
                contToggle.RegisterValueChangedCallback(evt =>
                {
                    Undo.RecordObject(_ctx.Asset, "Change GOAP Continuous");
                    _goap.continuousExecution = evt.newValue;
                    EditorUtility.SetDirty(_ctx.Asset);
                });
                topBar.Add(contToggle);

                _summaryLabel = new Label();
                _summaryLabel.style.fontSize = 11;
                _summaryLabel.style.color = new Color(0.74f, 0.78f, 0.85f);
                topBar.Add(_summaryLabel);

                _liveBanner = new Label();
                _liveBanner.style.display = DisplayStyle.None;
                _liveBanner.style.marginLeft = 12;
                _liveBanner.style.fontSize = 10;
                _liveBanner.style.unityFontStyleAndWeight = FontStyle.Bold;
                _liveBanner.style.color = Color.white;
                _liveBanner.style.backgroundColor = new Color(0.14f, 0.46f, 0.26f);
                _liveBanner.style.paddingLeft = 7;
                _liveBanner.style.paddingRight = 7;
                _liveBanner.style.paddingTop = 2;
                _liveBanner.style.paddingBottom = 2;
                _liveBanner.style.borderTopLeftRadius = 4;
                _liveBanner.style.borderTopRightRadius = 4;
                _liveBanner.style.borderBottomLeftRadius = 4;
                _liveBanner.style.borderBottomRightRadius = 4;
                topBar.Add(_liveBanner);

                _root.Add(topBar);

                // 2. Three-Column Board
                _columnsHost = new VisualElement();
                _columnsHost.style.flexGrow = 1;
                _columnsHost.style.flexDirection = FlexDirection.Row;
                _columnsHost.style.paddingLeft = 8;
                _columnsHost.style.paddingRight = 8;
                _columnsHost.style.paddingTop = 8;
                _columnsHost.style.paddingBottom = 8;
                _root.Add(_columnsHost);

                // 3. Bottom Live A* Plan Simulator
                var simPanel = new VisualElement();
                simPanel.style.minHeight = 132;
                simPanel.style.maxHeight = 200;
                simPanel.style.backgroundColor = new Color(0.14f, 0.15f, 0.18f);
                simPanel.style.borderTopWidth = 2;
                simPanel.style.borderTopColor = new Color(0.95f, 0.62f, 0.26f);
                simPanel.style.paddingLeft = 10;
                simPanel.style.paddingRight = 10;
                simPanel.style.paddingTop = 7;
                simPanel.style.paddingBottom = 7;

                var simHeader = new VisualElement();
                simHeader.style.flexDirection = FlexDirection.Row;
                simHeader.style.alignItems = Align.Center;
                simHeader.style.marginBottom = 6;

                var simTitle = new Label("Live A* Plan Simulator");
                simTitle.style.unityFontStyleAndWeight = FontStyle.Bold;
                simTitle.style.fontSize = 12;
                simTitle.style.color = new Color(1.0f, 0.78f, 0.42f);
                simTitle.style.marginRight = 12;
                simHeader.Add(simTitle);

                _simGoalDropHost = new VisualElement();
                _simGoalDropHost.style.marginRight = 10;
                simHeader.Add(_simGoalDropHost);

                var simBtn = new Button(RunSimulation) { text = "▶ Simulate A* Plan" };
                simBtn.AddToClassList("alive-btn-success");
                simBtn.style.height = 23;
                simBtn.style.unityFontStyleAndWeight = FontStyle.Bold;
                simHeader.Add(simBtn);

                var simHint = new Label("  Toggle initial world atoms below to test planning live:");
                simHint.style.fontSize = 10;
                simHint.style.color = new Color(0.68f, 0.72f, 0.78f);
                simHeader.Add(simHint);
                simPanel.Add(simHeader);

                _simAtomsRow = new VisualElement();
                _simAtomsRow.style.flexDirection = FlexDirection.Row;
                _simAtomsRow.style.flexWrap = Wrap.Wrap;
                _simAtomsRow.style.marginBottom = 6;
                simPanel.Add(_simAtomsRow);

                _simResultHost = new VisualElement();
                _simResultHost.style.flexDirection = FlexDirection.Row;
                _simResultHost.style.flexWrap = Wrap.Wrap;
                _simResultHost.style.alignItems = Align.Center;
                simPanel.Add(_simResultHost);

                _root.Add(simPanel);

                RebuildAll();
            }

            private void RebuildAll()
            {
                _summaryLabel.text = $"Sensors: {_goap.sensors.Count}  •  Goals: {_goap.goals.Count}  •  Actions: {_goap.actions.Count}";
                RebuildColumns();
                RebuildSimulatorControls();
                RunSimulation();
            }

            private void RebuildColumns()
            {
                _columnsHost.Clear();
                _goalCards.Clear();
                _actionCards.Clear();
                var so = _ctx.SerializedAsset;
                so.Update();
                var goapProp = AliveGraphViewRegistry.FindSerializedProperty(so, _goap);

                _columnsHost.Add(BuildSensorsColumn(so, goapProp?.FindPropertyRelative("sensors")));
                _columnsHost.Add(BuildGoalsColumn(so, goapProp?.FindPropertyRelative("goals")));
                _columnsHost.Add(BuildActionsColumn(so, goapProp?.FindPropertyRelative("actions")));
            }

            private VisualElement BuildSensorsColumn(SerializedObject so, SerializedProperty? sensorsProp)
            {
                var (col, list) = CreateColumnShell(
                    title: "1. World Sensors (Condition → Atom)",
                    accent: new Color(0.35f, 0.78f, 1.0f),
                    flexGrow: 0.9f,
                    addLabel: "+ Sensor",
                    onAdd: () =>
                    {
                        Undo.RecordObject(_ctx.Asset, "Add GOAP Sensor");
                        _goap.sensors.Add(new GoapSensorEntryModel());
                        SaveModelAndRebuild();
                    });

                if (_goap.sensors.Count == 0)
                {
                    list.Add(MakeEmptyNote("Map any Condition (Bool/Float/Distance/Custom) to GOAP World Atoms here."));
                    return col;
                }

                for (int i = 0; i < _goap.sensors.Count; i++)
                {
                    int idx = i;
                    var sProp = sensorsProp != null && i < sensorsProp.arraySize ? sensorsProp.GetArrayElementAtIndex(i) : null;
                    var card = CreateCardBox();

                    var header = new VisualElement();
                    header.style.flexDirection = FlexDirection.Row;
                    header.style.justifyContent = Justify.SpaceBetween;
                    header.style.alignItems = Align.Center;
                    header.style.marginBottom = 4;

                    var lbl = new Label($"Sensor #{i + 1}");
                    lbl.style.unityFontStyleAndWeight = FontStyle.Bold;
                    lbl.style.fontSize = 11;
                    lbl.style.color = new Color(0.65f, 0.88f, 1.0f);
                    header.Add(lbl);

                    header.Add(MakeTinyBtn("×", () =>
                    {
                        Undo.RecordObject(_ctx.Asset, "Remove GOAP Sensor");
                        _goap.sensors.RemoveAt(idx);
                        SaveModelAndRebuild();
                    }));
                    card.Add(header);

                    if (sProp != null)
                    {
                        var condF = new PropertyField(sProp.FindPropertyRelative("condition"), "Condition");
                        condF.AddToClassList("alive-compact-field");
                        condF.Bind(so);
                        condF.RegisterCallback<SerializedPropertyChangeEvent>(_ => OnSerializedChange(so));
                        card.Add(condF);

                        var atomRow = new VisualElement();
                        atomRow.style.flexDirection = FlexDirection.Row;
                        atomRow.style.alignItems = Align.Center;
                        atomRow.style.marginTop = 3;

                        var aLbl = new Label("→ Atom");
                        aLbl.style.fontSize = 10;
                        aLbl.style.color = new Color(0.58f, 0.66f, 0.78f);
                        aLbl.style.marginRight = 6;
                        aLbl.style.flexShrink = 0;
                        atomRow.Add(aLbl);

                        var atomF = new PropertyField(sProp.FindPropertyRelative("atom"), string.Empty);
                        atomF.AddToClassList("alive-no-label");
                        atomF.style.flexGrow = 1;
                        atomF.Bind(so);
                        atomF.RegisterCallback<SerializedPropertyChangeEvent>(_ => OnSerializedChange(so));
                        atomRow.Add(atomF);
                        card.Add(atomRow);
                    }

                    list.Add(card);
                }

                return col;
            }

            private VisualElement BuildGoalsColumn(SerializedObject so, SerializedProperty? goalsProp)
            {
                var (col, list) = CreateColumnShell(
                    title: "2. Goals (Priority + Desired State)",
                    accent: new Color(0.38f, 0.86f, 0.50f),
                    flexGrow: 1.0f,
                    addLabel: "+ Goal",
                    onAdd: () =>
                    {
                        Undo.RecordObject(_ctx.Asset, "Add GOAP Goal");
                        _goap.goals.Add(new GoapGoalEntryModel { goalName = $"Goal {_goap.goals.Count + 1}", priority = 10f });
                        SaveModelAndRebuild();
                    });

                if (_goap.goals.Count == 0)
                {
                    list.Add(MakeEmptyNote("Add Goals describing desired World Atoms and priority."));
                    return col;
                }

                for (int i = 0; i < _goap.goals.Count; i++)
                {
                    int idx = i;
                    var goal = _goap.goals[i];
                    var gProp = goalsProp != null && i < goalsProp.arraySize ? goalsProp.GetArrayElementAtIndex(i) : null;
                    var card = CreateCardBox();
                    if (!string.IsNullOrEmpty(goal.goalName)) _goalCards[goal.goalName] = card;

                    var topRow = new VisualElement();
                    topRow.style.flexDirection = FlexDirection.Row;
                    topRow.style.alignItems = Align.Center;
                    topRow.style.marginBottom = 5;

                    var nameField = new TextField { value = goal.goalName };
                    nameField.style.flexGrow = 1;
                    nameField.RegisterValueChangedCallback(evt =>
                    {
                        Undo.RecordObject(_ctx.Asset, "Rename GOAP Goal");
                        goal.goalName = evt.newValue;
                        EditorUtility.SetDirty(_ctx.Asset);
                        RebuildSimulatorControls();
                        RunSimulation();
                    });
                    topRow.Add(nameField);

                    var prioLbl = new Label("P:");
                    prioLbl.style.marginLeft = 4;
                    prioLbl.style.fontSize = 10;
                    topRow.Add(prioLbl);

                    var prioField = new FloatField { value = goal.priority };
                    prioField.style.width = 48;
                    prioField.RegisterValueChangedCallback(evt =>
                    {
                        Undo.RecordObject(_ctx.Asset, "Change GOAP Goal Priority");
                        goal.priority = evt.newValue;
                        EditorUtility.SetDirty(_ctx.Asset);
                        RunSimulation();
                    });
                    topRow.Add(prioField);

                    topRow.Add(MakeTinyBtn("×", () =>
                    {
                        Undo.RecordObject(_ctx.Asset, "Remove GOAP Goal");
                        _goap.goals.RemoveAt(idx);
                        SaveModelAndRebuild();
                    }));
                    card.Add(topRow);

                    AddAtomListSection(
                        parent: card,
                        title: "Desire",
                        accent: new Color(0.45f, 0.90f, 0.56f),
                        atoms: goal.desiredAtoms,
                        atomsProp: gProp?.FindPropertyRelative("desiredAtoms"),
                        so: so,
                        addLabel: "+ Atom");

                    list.Add(card);
                }

                return col;
            }

            private VisualElement BuildActionsColumn(SerializedObject so, SerializedProperty? actionsProp)
            {
                var (col, list) = CreateColumnShell(
                    title: "3. Actions (Require → Activity → Effect)",
                    accent: new Color(0.98f, 0.65f, 0.28f),
                    flexGrow: 1.35f,
                    addLabel: "+ Action",
                    onAdd: () =>
                    {
                        Undo.RecordObject(_ctx.Asset, "Add GOAP Action");
                        int num = _goap.actions.Count + 1;
                        _goap.actions.Add(new GoapActionEntryModel
                        {
                            actionName = $"Action {num}",
                            cost = 1f,
                            activity = new DelayNodeModel { RawNodeId = $"goap_action_{num}" }
                        });
                        SaveModelAndRebuild();
                    });

                if (_goap.actions.Count == 0)
                {
                    list.Add(MakeEmptyNote("Add Actions with Preconditions, Effects, Cost, and nested Activity graphs."));
                    return col;
                }

                for (int i = 0; i < _goap.actions.Count; i++)
                {
                    int idx = i;
                    var act = _goap.actions[i];
                    var aProp = actionsProp != null && i < actionsProp.arraySize ? actionsProp.GetArrayElementAtIndex(i) : null;
                    var card = CreateCardBox();
                    if (!string.IsNullOrEmpty(act.actionName)) _actionCards[act.actionName] = card;

                    // Header row: Name + Cost + Delete
                    var topRow = new VisualElement();
                    topRow.style.flexDirection = FlexDirection.Row;
                    topRow.style.alignItems = Align.Center;
                    topRow.style.marginBottom = 5;

                    var nameField = new TextField { value = act.actionName };
                    nameField.style.flexGrow = 1;
                    nameField.RegisterValueChangedCallback(evt =>
                    {
                        Undo.RecordObject(_ctx.Asset, "Rename GOAP Action");
                        act.actionName = evt.newValue;
                        EditorUtility.SetDirty(_ctx.Asset);
                        RunSimulation();
                    });
                    topRow.Add(nameField);

                    var costLbl = new Label("Cost:");
                    costLbl.style.marginLeft = 5;
                    costLbl.style.fontSize = 10;
                    topRow.Add(costLbl);

                    var costField = new FloatField { value = act.cost };
                    costField.style.width = 44;
                    costField.RegisterValueChangedCallback(evt =>
                    {
                        Undo.RecordObject(_ctx.Asset, "Change GOAP Action Cost");
                        act.cost = Mathf.Max(0.01f, evt.newValue);
                        EditorUtility.SetDirty(_ctx.Asset);
                        RunSimulation();
                    });
                    topRow.Add(costField);

                    topRow.Add(MakeTinyBtn("×", () =>
                    {
                        Undo.RecordObject(_ctx.Asset, "Remove GOAP Action");
                        _goap.actions.RemoveAt(idx);
                        SaveModelAndRebuild();
                    }));
                    card.Add(topRow);

                    // Preconditions
                    AddAtomListSection(
                        parent: card,
                        title: "Preconditions (Require)",
                        accent: new Color(0.88f, 0.72f, 0.36f),
                        atoms: act.preconditions,
                        atomsProp: aProp?.FindPropertyRelative("preconditions"),
                        so: so,
                        addLabel: "+ Req");

                    // Optional Procedural Precondition (evaluated live before A*)
                    var procProp = aProp?.FindPropertyRelative("proceduralPrecondition");
                    if (procProp != null)
                    {
                        var procFold = new Foldout
                        {
                            text = act.proceduralPrecondition != null
                                ? $"When: {act.proceduralPrecondition.GetSummary()}"
                                : "When (Optional Procedural Guard)",
                            value = act.proceduralPrecondition != null
                        };
                        procFold.style.marginTop = 3;
                        var procField = new PropertyField(procProp, string.Empty);
                        procField.AddToClassList("alive-compact-field");
                        procField.Bind(so);
                        procField.RegisterCallback<SerializedPropertyChangeEvent>(_ => OnSerializedChange(so));
                        procFold.Add(procField);
                        card.Add(procFold);
                    }

                    // Effects
                    AddAtomListSection(
                        parent: card,
                        title: "Effects (Set)",
                        accent: new Color(0.38f, 0.80f, 0.58f),
                        atoms: act.effects,
                        atomsProp: aProp?.FindPropertyRelative("effects"),
                        so: so,
                        addLabel: "+ Eff");

                    // Execution Activity Bar (drill-down!)
                    var actBox = new VisualElement();
                    actBox.style.flexDirection = FlexDirection.Row;
                    actBox.style.alignItems = Align.Center;
                    actBox.style.justifyContent = Justify.SpaceBetween;
                    actBox.style.marginTop = 6;
                    actBox.style.paddingLeft = 6;
                    actBox.style.paddingRight = 6;
                    actBox.style.paddingTop = 4;
                    actBox.style.paddingBottom = 4;
                    actBox.style.backgroundColor = new Color(0.14f, 0.15f, 0.19f);
                    actBox.style.borderTopLeftRadius = 4;
                    actBox.style.borderTopRightRadius = 4;
                    actBox.style.borderBottomLeftRadius = 4;
                    actBox.style.borderBottomRightRadius = 4;

                    string actSummary = act.activity != null
                        ? $"[{AliveGraphContributionRegistry.GetBadge(act.activity.GetType())}] {AliveGraphContributionRegistry.GetDisplayName(act.activity.GetType())}"
                        : "No Activity (no-op)";
                    var actLbl = new Label(actSummary);
                    actLbl.style.fontSize = 10;
                    actLbl.style.color = act.activity != null ? new Color(0.84f, 0.90f, 0.98f) : new Color(0.65f, 0.68f, 0.72f);
                    actBox.Add(actLbl);

                    var btnRow = new VisualElement();
                    btnRow.style.flexDirection = FlexDirection.Row;

                    var openBtn = new Button();
                    openBtn.text = act.activity != null ? "Open Activity ↗" : "+ Choose...";
                    openBtn.style.height = 19;
                    openBtn.style.fontSize = 10;
                    openBtn.clicked += () => OpenOrAssignActionActivity(act, idx, openBtn.worldBound);
                    btnRow.Add(openBtn);

                    if (act.activity != null)
                    {
                        var changeBtn = new Button();
                        changeBtn.text = "Replace";
                        changeBtn.style.height = 19;
                        changeBtn.style.fontSize = 10;
                        changeBtn.clicked += () => _ctx.OpenNodePalette(changeBtn.worldBound, type =>
                        {
                            Undo.RecordObject(_ctx.Asset, "Replace GOAP Action Activity");
                            var created = (ActivityNodeModel)Activator.CreateInstance(type);
                            created.RawNodeId = $"{act.actionName.ToLowerInvariant().Replace(' ', '_')}_act";
                            act.activity = created;
                            SaveModelAndRebuild();
                        });
                        btnRow.Add(changeBtn);
                    }

                    actBox.Add(btnRow);
                    card.Add(actBox);

                    list.Add(card);
                }

                return col;
            }

            private void OpenOrAssignActionActivity(GoapActionEntryModel act, int idx, Rect anchorRect)
            {
                string childPrefix = $"{_ctx.ScopeKeyPrefix}/action:{idx}";
                if (act.activity != null)
                {
                    _ctx.DrillInto(act.activity, $"Action: {act.actionName}", childPrefix);
                    return;
                }

                _ctx.OpenNodePalette(anchorRect, type =>
                {
                    Undo.RecordObject(_ctx.Asset, "Assign GOAP Action Activity");
                    var created = (ActivityNodeModel)Activator.CreateInstance(type);
                    created.RawNodeId = $"{act.actionName.ToLowerInvariant().Replace(' ', '_')}_act";
                    act.activity = created;
                    EditorUtility.SetDirty(_ctx.Asset);
                    _ctx.SerializedAsset.Update();
                    _ctx.DrillInto(created, $"Action: {act.actionName}", childPrefix);
                });
            }

            private void AddAtomListSection(
                VisualElement parent,
                string title,
                Color accent,
                List<GoapAtomValueEntryModel> atoms,
                SerializedProperty? atomsProp,
                SerializedObject so,
                string addLabel)
            {
                var header = new VisualElement();
                header.style.flexDirection = FlexDirection.Row;
                header.style.justifyContent = Justify.SpaceBetween;
                header.style.alignItems = Align.Center;
                header.style.marginTop = 4;
                header.style.marginBottom = 2;

                var lbl = new Label(title);
                lbl.style.fontSize = 10;
                lbl.style.unityFontStyleAndWeight = FontStyle.Bold;
                lbl.style.color = accent;
                header.Add(lbl);

                header.Add(MakeTinyBtn(addLabel, () =>
                {
                    Undo.RecordObject(_ctx.Asset, $"Add {title}");
                    atoms.Add(new GoapAtomValueEntryModel { value = true });
                    SaveModelAndRebuild();
                }));
                parent.Add(header);

                for (int i = 0; i < atoms.Count; i++)
                {
                    int idx = i;
                    var entry = atoms[i];
                    var entryProp = atomsProp != null && i < atomsProp.arraySize ? atomsProp.GetArrayElementAtIndex(i) : null;

                    var row = new VisualElement();
                    row.style.flexDirection = FlexDirection.Row;
                    row.style.alignItems = Align.Center;
                    row.style.marginBottom = 2;

                    if (entryProp != null)
                    {
                        var atomF = new PropertyField(entryProp.FindPropertyRelative("atom"), string.Empty);
                        atomF.AddToClassList("alive-no-label");
                        atomF.style.flexGrow = 1;
                        atomF.style.minWidth = 0;
                        atomF.style.marginRight = 4;
                        atomF.Bind(so);
                        atomF.RegisterCallback<SerializedPropertyChangeEvent>(_ => OnSerializedChange(so));
                        row.Add(atomF);
                    }

                    var valBtn = new Button();
                    void RefreshValBtn()
                    {
                        valBtn.text = entry.value ? "TRUE" : "FALSE";
                        valBtn.style.backgroundColor = entry.value
                            ? new Color(0.20f, 0.48f, 0.28f)
                            : new Color(0.48f, 0.22f, 0.22f);
                        valBtn.style.color = Color.white;
                    }

                    valBtn.style.width = 48;
                    valBtn.style.height = 18;
                    valBtn.style.fontSize = 9;
                    valBtn.style.unityFontStyleAndWeight = FontStyle.Bold;
                    valBtn.clicked += () =>
                    {
                        Undo.RecordObject(_ctx.Asset, "Toggle GOAP Atom Value");
                        entry.value = !entry.value;
                        EditorUtility.SetDirty(_ctx.Asset);
                        RefreshValBtn();
                        RunSimulation();
                    };
                    RefreshValBtn();
                    row.Add(valBtn);

                    row.Add(MakeTinyBtn("×", () =>
                    {
                        Undo.RecordObject(_ctx.Asset, "Remove GOAP Atom");
                        atoms.RemoveAt(idx);
                        SaveModelAndRebuild();
                    }));

                    parent.Add(row);
                }
            }

            private void OnSerializedChange(SerializedObject so)
            {
                if (!so.ApplyModifiedProperties()) return;
                EditorUtility.SetDirty(_ctx.Asset);
                RebuildSimulatorControls();
                RunSimulation();
            }

            public void UpdateLiveOverlay(LiveGraphRuntimeSnapshot? snapshot)
            {
                var defBorder = new Color(0.28f, 0.30f, 0.36f);
                var activeBorder = new Color(0.24f, 0.90f, 0.48f);

                foreach (var kv in _goalCards) SetCardBorder(kv.Value, defBorder, 1);
                foreach (var kv in _actionCards) SetCardBorder(kv.Value, defBorder, 1);

                if (snapshot == null)
                {
                    _liveBanner.style.display = DisplayStyle.None;
                    return;
                }

                var inst = snapshot.FindInstance(_goap.NodeId.Value);
                if (inst == null)
                {
                    _liveBanner.style.display = DisplayStyle.None;
                    return;
                }

                LiveGraphRuntimeSnapshot.ReadDiagnostics(inst, _diagScratch);
                string goalName = _diagScratch.TryGetValue("Goal", out var g) ? g : "<none>";
                string activeAct = _diagScratch.TryGetValue("ActiveAction", out var a) ? a : string.Empty;
                string step = _diagScratch.TryGetValue("StepIndex", out var s) ? s : "-";
                string len = _diagScratch.TryGetValue("PlanLength", out var l) ? l : "0";

                _liveBanner.style.display = DisplayStyle.Flex;
                _liveBanner.text = string.IsNullOrEmpty(activeAct)
                    ? $"● LIVE ({inst.Phase}): Goal '{goalName}'"
                    : $"● LIVE: Goal '{goalName}'  →  Step {step}/{len}: {activeAct}";

                if (_goalCards.TryGetValue(goalName, out var gCard)) SetCardBorder(gCard, activeBorder, 2);
                if (!string.IsNullOrEmpty(activeAct) && _actionCards.TryGetValue(activeAct, out var aCard)) SetCardBorder(aCard, activeBorder, 2);
            }

            private static void SetCardBorder(VisualElement card, Color color, int width)
            {
                card.style.borderTopColor = color;
                card.style.borderBottomColor = color;
                card.style.borderLeftColor = color;
                card.style.borderRightColor = color;
                card.style.borderTopWidth = width;
                card.style.borderBottomWidth = width;
                card.style.borderLeftWidth = width;
                card.style.borderRightWidth = width;
            }

            private void SaveModelAndRebuild()
            {
                EditorUtility.SetDirty(_ctx.Asset);
                _ctx.SerializedAsset.Update();
                RebuildAll();
            }

            // ==================== LIVE A* SIMULATOR ====================

            private List<(string KeyId, string ShortLabel)> CollectDistinctAtoms()
            {
                var seen = new Dictionary<string, string>(StringComparer.Ordinal);

                void Register(WorldAtomRef r)
                {
                    if (!r.IsAssigned) return;
                    if (seen.ContainsKey(r.KeyId)) return;
                    string lbl = r.DisplayLabel;
                    int slash = lbl.LastIndexOf('/');
                    seen[r.KeyId] = slash >= 0 && slash + 1 < lbl.Length ? lbl.Substring(slash + 1) : lbl;
                }

                for (int i = 0; i < _goap.sensors.Count; i++) Register(_goap.sensors[i].atom);
                for (int i = 0; i < _goap.goals.Count; i++)
                {
                    var d = _goap.goals[i].desiredAtoms;
                    for (int a = 0; a < d.Count; a++) Register(d[a].atom);
                }

                for (int i = 0; i < _goap.actions.Count; i++)
                {
                    var pre = _goap.actions[i].preconditions;
                    for (int p = 0; p < pre.Count; p++) Register(pre[p].atom);
                    var eff = _goap.actions[i].effects;
                    for (int e = 0; e < eff.Count; e++) Register(eff[e].atom);
                }

                var list = new List<(string KeyId, string ShortLabel)>(seen.Count);
                foreach (var kv in seen) list.Add((kv.Key, kv.Value));
                list.Sort((a, b) => string.CompareOrdinal(a.ShortLabel, b.ShortLabel));
                return list;
            }

            private void RebuildSimulatorControls()
            {
                // Goal selector dropdown
                _simGoalDropHost.Clear();
                var choices = new List<string> { "Best Priority Goal" };
                for (int i = 0; i < _goap.goals.Count; i++)
                {
                    choices.Add($"{_goap.goals[i].goalName} (P={_goap.goals[i].priority:0.#})");
                }

                if (_selectedSimGoalIndex >= _goap.goals.Count) _selectedSimGoalIndex = -1;
                var goalDrop = new DropdownField(choices, _selectedSimGoalIndex + 1);
                goalDrop.style.minWidth = 175;
                goalDrop.RegisterValueChangedCallback(evt =>
                {
                    _selectedSimGoalIndex = choices.IndexOf(evt.newValue) - 1;
                    RunSimulation();
                });
                _simGoalDropHost.Add(goalDrop);

                // Initial world atom toggle chips
                _simAtomsRow.Clear();
                var atoms = CollectDistinctAtoms();
                if (atoms.Count == 0)
                {
                    var noAtoms = new Label("Assign World Atoms on Goals/Actions to simulate A* plans.");
                    noAtoms.style.fontSize = 10;
                    noAtoms.style.color = new Color(0.66f, 0.70f, 0.76f);
                    _simAtomsRow.Add(noAtoms);
                    return;
                }

                for (int i = 0; i < atoms.Count; i++)
                {
                    string keyId = atoms[i].KeyId;
                    string label = atoms[i].ShortLabel;
                    if (!_simAtomState.ContainsKey(keyId)) _simAtomState[keyId] = false;

                    var chip = new Button();
                    void StyleChip()
                    {
                        bool on = _simAtomState[keyId];
                        chip.text = on ? $"✓ {label}" : $"○ {label}";
                        chip.style.backgroundColor = on
                            ? new Color(0.18f, 0.45f, 0.30f)
                            : new Color(0.20f, 0.21f, 0.25f);
                        chip.style.color = on ? new Color(0.90f, 1.0f, 0.92f) : new Color(0.76f, 0.80f, 0.86f);
                    }

                    chip.style.height = 20;
                    chip.style.fontSize = 10;
                    chip.style.marginRight = 5;
                    chip.style.marginBottom = 4;
                    chip.style.paddingLeft = 7;
                    chip.style.paddingRight = 7;
                    chip.style.borderTopLeftRadius = 10;
                    chip.style.borderTopRightRadius = 10;
                    chip.style.borderBottomLeftRadius = 10;
                    chip.style.borderBottomRightRadius = 10;
                    chip.clicked += () =>
                    {
                        _simAtomState[keyId] = !_simAtomState[keyId];
                        StyleChip();
                        RunSimulation();
                    };
                    StyleChip();
                    _simAtomsRow.Add(chip);
                }
            }

            private void RunSimulation()
            {
                _simResultHost.Clear();

                if (_goap.goals.Count == 0)
                {
                    AddResultBadge("Add at least one Goal to simulate A* planning.", new Color(0.45f, 0.48f, 0.54f));
                    return;
                }

                var atoms = CollectDistinctAtoms();
                if (atoms.Count > 64)
                {
                    AddResultBadge($"Too many distinct World Atoms ({atoms.Count} > 64 bitmask limit).", new Color(0.75f, 0.28f, 0.28f));
                    return;
                }

                var bitIndexByKey = new Dictionary<string, int>(atoms.Count, StringComparer.Ordinal);
                WorldState64 initialState = default;
                for (int i = 0; i < atoms.Count; i++)
                {
                    bitIndexByKey[atoms[i].KeyId] = i;
                    bool val = _simAtomState.TryGetValue(atoms[i].KeyId, out bool v) && v;
                    initialState = initialState.WithBit(i, val);
                }

                var compiledActions = new CompiledGoapAction[_goap.actions.Count];
                for (int i = 0; i < _goap.actions.Count; i++)
                {
                    var act = _goap.actions[i];
                    WorldState64 pre = default;
                    for (int p = 0; p < act.preconditions.Count; p++)
                    {
                        if (act.preconditions[p].atom.IsAssigned && bitIndexByKey.TryGetValue(act.preconditions[p].atom.KeyId, out int b))
                        {
                            pre = pre.WithBit(b, act.preconditions[p].value);
                        }
                    }

                    WorldState64 eff = default;
                    for (int e = 0; e < act.effects.Count; e++)
                    {
                        if (act.effects[e].atom.IsAssigned && bitIndexByKey.TryGetValue(act.effects[e].atom.KeyId, out int b))
                        {
                            eff = eff.WithBit(b, act.effects[e].value);
                        }
                    }

                    compiledActions[i] = new CompiledGoapAction(i, act.actionName, pre, eff, act.cost);
                }

                // Candidate goal order
                var candidateGoals = new List<int>();
                if (_selectedSimGoalIndex >= 0 && _selectedSimGoalIndex < _goap.goals.Count)
                {
                    candidateGoals.Add(_selectedSimGoalIndex);
                }
                else
                {
                    for (int i = 0; i < _goap.goals.Count; i++) candidateGoals.Add(i);
                    candidateGoals.Sort((a, b) => _goap.goals[b].priority.CompareTo(_goap.goals[a].priority));
                }

                GoapPlanResult bestResult = default;
                int chosenGoalIdx = candidateGoals[0];
                bool foundPlan = false;

                for (int c = 0; c < candidateGoals.Count; c++)
                {
                    int gIdx = candidateGoals[c];
                    var goal = _goap.goals[gIdx];
                    WorldState64 goalState = default;
                    int assignedDesired = 0;
                    for (int d = 0; d < goal.desiredAtoms.Count; d++)
                    {
                        if (goal.desiredAtoms[d].atom.IsAssigned && bitIndexByKey.TryGetValue(goal.desiredAtoms[d].atom.KeyId, out int b))
                        {
                            goalState = goalState.WithBit(b, goal.desiredAtoms[d].value);
                            assignedDesired++;
                        }
                    }

                    if (assignedDesired == 0) continue;

                    var session = AStarGoapPlanner.Instance.CreateSession(initialState, gIdx, goalState, compiledActions, 0UL, 512);
                    session.Step(512);
                    if (session.Result.Succeeded)
                    {
                        bestResult = session.Result;
                        chosenGoalIdx = gIdx;
                        foundPlan = true;
                        break;
                    }

                    if (c == 0)
                    {
                        bestResult = session.Result;
                        chosenGoalIdx = gIdx;
                    }
                }

                string goalName = _goap.goals[chosenGoalIdx].goalName;

                if (!foundPlan)
                {
                    AddResultBadge(
                        $"✗ No valid plan for '{goalName}' (expanded {bestResult.ExpandedNodes} nodes). Check action Preconditions / Effects.",
                        new Color(0.68f, 0.24f, 0.24f));
                    return;
                }

                if (bestResult.ActionIndices.Length == 0)
                {
                    AddResultBadge($"✓ Goal '{goalName}' is already satisfied in this world state (0 steps).", new Color(0.20f, 0.50f, 0.30f));
                    return;
                }

                var prefixLbl = new Label($"Plan → '{goalName}': ");
                prefixLbl.style.unityFontStyleAndWeight = FontStyle.Bold;
                prefixLbl.style.fontSize = 11;
                prefixLbl.style.color = new Color(0.55f, 0.96f, 0.68f);
                prefixLbl.style.marginRight = 6;
                _simResultHost.Add(prefixLbl);

                for (int s = 0; s < bestResult.ActionIndices.Length; s++)
                {
                    int actIdx = bestResult.ActionIndices[s];
                    var act = _goap.actions[actIdx];

                    if (s > 0)
                    {
                        var arrow = new Label(" → ");
                        arrow.style.unityFontStyleAndWeight = FontStyle.Bold;
                        arrow.style.color = new Color(0.95f, 0.78f, 0.35f);
                        _simResultHost.Add(arrow);
                    }

                    var stepBtn = new Button(() =>
                    {
                        if (act.activity != null)
                        {
                            _ctx.DrillInto(act.activity, $"Action: {act.actionName}", $"{_ctx.ScopeKeyPrefix}/action:{actIdx}");
                        }
                    })
                    {
                        text = $"{s + 1}. {act.actionName} ({act.cost:0.#})"
                    };
                    stepBtn.tooltip = act.activity != null ? "Click to open this action's nested Activity graph" : "No nested activity assigned";
                    stepBtn.style.height = 22;
                    stepBtn.style.fontSize = 10;
                    stepBtn.style.backgroundColor = new Color(0.20f, 0.30f, 0.42f);
                    stepBtn.style.color = Color.white;
                    stepBtn.style.borderTopLeftRadius = 5;
                    stepBtn.style.borderTopRightRadius = 5;
                    stepBtn.style.borderBottomLeftRadius = 5;
                    stepBtn.style.borderBottomRightRadius = 5;
                    _simResultHost.Add(stepBtn);
                }

                var metaLbl = new Label($"   |  Total Cost: {bestResult.TotalCost:0.##}  •  Expanded: {bestResult.ExpandedNodes}");
                metaLbl.style.fontSize = 10;
                metaLbl.style.color = new Color(0.75f, 0.82f, 0.88f);
                _simResultHost.Add(metaLbl);
            }

            private void AddResultBadge(string text, Color bg)
            {
                var lbl = new Label(text);
                lbl.style.fontSize = 11;
                lbl.style.color = Color.white;
                lbl.style.backgroundColor = bg;
                lbl.style.paddingLeft = 8;
                lbl.style.paddingRight = 8;
                lbl.style.paddingTop = 4;
                lbl.style.paddingBottom = 4;
                lbl.style.borderTopLeftRadius = 4;
                lbl.style.borderTopRightRadius = 4;
                lbl.style.borderBottomLeftRadius = 4;
                lbl.style.borderBottomRightRadius = 4;
                _simResultHost.Add(lbl);
            }

            // ==================== UI HELPERS ====================

            private static (VisualElement Column, ScrollView Scroll) CreateColumnShell(
                string title,
                Color accent,
                float flexGrow,
                string addLabel,
                Action onAdd)
            {
                var col = new VisualElement();
                col.style.flexGrow = flexGrow;
                col.style.flexBasis = 0;
                col.style.marginLeft = 4;
                col.style.marginRight = 4;
                col.style.backgroundColor = new Color(0.14f, 0.15f, 0.18f);
                col.style.borderTopWidth = 3;
                col.style.borderTopColor = accent;
                col.style.borderTopLeftRadius = 6;
                col.style.borderTopRightRadius = 6;
                col.style.borderBottomLeftRadius = 6;
                col.style.borderBottomRightRadius = 6;
                col.style.flexDirection = FlexDirection.Column;

                var header = new VisualElement();
                header.style.flexDirection = FlexDirection.Row;
                header.style.alignItems = Align.Center;
                header.style.justifyContent = Justify.SpaceBetween;
                header.style.paddingLeft = 8;
                header.style.paddingRight = 8;
                header.style.paddingTop = 6;
                header.style.paddingBottom = 6;
                header.style.backgroundColor = new Color(accent.r * 0.20f, accent.g * 0.20f, accent.b * 0.20f, 0.85f);

                var titleLbl = new Label(title);
                titleLbl.style.unityFontStyleAndWeight = FontStyle.Bold;
                titleLbl.style.fontSize = 11;
                titleLbl.style.color = Color.white;
                header.Add(titleLbl);

                var addBtn = new Button(onAdd) { text = addLabel };
                addBtn.style.height = 20;
                addBtn.style.fontSize = 10;
                header.Add(addBtn);
                col.Add(header);

                var scroll = new ScrollView();
                scroll.style.flexGrow = 1;
                scroll.style.paddingLeft = 6;
                scroll.style.paddingRight = 6;
                scroll.style.paddingTop = 6;
                scroll.style.paddingBottom = 6;
                col.Add(scroll);

                return (col, scroll);
            }

            private static VisualElement CreateCardBox()
            {
                var box = new VisualElement();
                box.style.backgroundColor = new Color(0.18f, 0.19f, 0.23f);
                box.style.borderTopWidth = 1;
                box.style.borderBottomWidth = 1;
                box.style.borderLeftWidth = 1;
                box.style.borderRightWidth = 1;
                var border = new Color(0.28f, 0.30f, 0.36f);
                box.style.borderTopColor = border;
                box.style.borderBottomColor = border;
                box.style.borderLeftColor = border;
                box.style.borderRightColor = border;
                box.style.borderTopLeftRadius = 6;
                box.style.borderTopRightRadius = 6;
                box.style.borderBottomLeftRadius = 6;
                box.style.borderBottomRightRadius = 6;
                box.style.paddingLeft = 7;
                box.style.paddingRight = 7;
                box.style.paddingTop = 6;
                box.style.paddingBottom = 6;
                box.style.marginBottom = 7;
                return box;
            }

            private static Label MakeEmptyNote(string text)
            {
                var lbl = new Label(text);
                lbl.style.whiteSpace = WhiteSpace.Normal;
                lbl.style.fontSize = 10;
                lbl.style.color = new Color(0.64f, 0.68f, 0.74f);
                lbl.style.marginTop = 8;
                return lbl;
            }

            private static Button MakeTinyBtn(string text, Action onClick)
            {
                var b = new Button(onClick) { text = text };
                b.style.height = 18;
                b.style.fontSize = 10;
                b.style.paddingLeft = 5;
                b.style.paddingRight = 5;
                b.style.marginLeft = 3;
                return b;
            }
        }
    }
}
