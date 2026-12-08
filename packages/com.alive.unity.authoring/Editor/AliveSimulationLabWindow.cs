#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Alive.Coordination;
using Alive.Core;
using Alive.Editor.Graph;
using Alive.Intents;
using Alive.Navigation;
using Alive.Perception;
using Alive.Simulation;
using Alive.SmartObjects;
using Alive.Unity;
using Alive.Unity.Editor;
using Alive.Unity.Navigation;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Unity.Authoring.Editor
{
    /// <summary>
    /// Open extension seam allowing any official package or game project to supply headless
    /// mock Capabilities (e.g. Combat, Locomotion, Inventory, SmartObject world) during
    /// fast-forward Simulation Lab runs. Discovered automatically via TypeCache.
    /// </summary>
    public interface IAliveSimulationEnvironmentProvider
    {
        void ConfigureSimulationAgent(AgentBuildOptions options, AliveBlueprintAsset asset, int trialIndex);
    }

    internal sealed class BuiltInSimulationEnvironmentProvider : IAliveSimulationEnvironmentProvider
    {
        private static readonly HeadlessFlatNavDomain SharedNavDomain = new HeadlessFlatNavDomain(halfExtent: 24, cellSize: 1.5f);

        public void ConfigureSimulationAgent(AgentBuildOptions options, AliveBlueprintAsset asset, int trialIndex)
        {
            var body = new HeadlessVirtualBody();
            var navWorld = new NavigationWorld();
            navWorld.RegisterDomain(SharedNavDomain);

            options.WithCapability<ITokenPoolSet>(new TokenPoolSet());
            options.WithCapability<ISmartObjectRegistry>(new SmartObjectRegistry());
            options.WithCapability(new BeliefStore(options.AgentId));
            options.WithCapability(new BeliefPropagationHub());
            options.WithCapability<IUnityTransformCapability>(body);
            options.WithCapability<INavigationBodyCapability>(body);
            options.WithCapability(new NavigationAgentProfile(radius: 0.4f, height: 1.8f, moveSpeed: 6.0f, surfacePolicy: AnySurfaceOrVolumePolicy.Instance));
            options.WithCapability<INavigationWorld>(navWorld);
            options.WithCapability<INavigationPlanner>(new BudgetedNavigationPlanner());
            options.WithCapability<IPathfinderCapability>(DirectPathfinder.Instance);
            options.ConfigureIntentArbitrator(b => b
                .ChannelOrReplace(NavigationChannels.SurfaceMovement, new HighestPriorityPolicy<NavSurfaceMoveIntent>(), body)
                .ChannelOrReplace(UnityNavigationChannels.Locomotion, new ExclusiveLeaseOrPriorityPolicy<UnityMoveIntent>(), body)
                .ChannelOrReplace(UnityNavigationChannels.Steering, new ExclusiveLeaseOrPriorityPolicy<UnitySteeringIntent>(), body)
                .ChannelOrReplace(UnityNavigationChannels.Look, new WeightedBlendPolicy<UnityLookIntent>(new UnityLookIntentBlender()), body));
        }

        private sealed class HeadlessVirtualBody :
            IUnityTransformCapability,
            INavigationBodyCapability,
            IChannelActuator<NavSurfaceMoveIntent>,
            IChannelActuator<UnityMoveIntent>,
            IChannelActuator<UnitySteeringIntent>,
            IChannelActuator<UnityLookIntent>
        {
            private Vector3 _pos = Vector3.zero;
            private Vector3 _fwd = Vector3.forward;
            private Vector3 _vel = Vector3.zero;

            public Transform Transform => null!;
            public Vector3 Position => _pos;
            public Vector3 Forward => _fwd;
            NavVec3 INavigationBodyCapability.Position => _pos.ToNav();
            NavVec3 INavigationBodyCapability.SurfaceNormal => NavVec3.Up;
            NavVec3 INavigationBodyCapability.Velocity => _vel.ToNav();

            public void Apply(in NavSurfaceMoveIntent intent, in SimulationTime time)
            {
                if (intent.StopImmediately || intent.Speed <= 0.001f) { _vel = Vector3.zero; return; }
                MoveToward(intent.TargetPosition.ToUnity(), intent.Speed, time.DeltaSeconds);
            }

            public void Apply(in UnityMoveIntent intent, in SimulationTime time)
            {
                if (intent.StopImmediately || intent.Speed <= 0.001f) { _vel = Vector3.zero; return; }
                MoveToward(intent.Destination, intent.Speed, time.DeltaSeconds);
            }

            public void Apply(in UnitySteeringIntent intent, in SimulationTime time)
            {
                if (intent.StopImmediately || intent.Speed <= 0.001f) { _vel = Vector3.zero; return; }
                float dt = Mathf.Max(0.001f, time.DeltaSeconds);
                Vector3 dir = intent.DesiredDirection.sqrMagnitude > 1e-4f ? intent.DesiredDirection.normalized : _fwd;
                _vel = dir * intent.Speed;
                _pos += _vel * dt;
                _fwd = dir;
            }

            public void Apply(in UnityLookIntent intent, in SimulationTime time)
            {
                Vector3 d = intent.WorldTarget - _pos;
                d.y = 0f;
                if (d.sqrMagnitude > 1e-4f) _fwd = d.normalized;
            }

            public void OnIdle(in SimulationTime time) => _vel = Vector3.zero;

            private void MoveToward(Vector3 target, float speed, float deltaSeconds)
            {
                float dt = Mathf.Max(0.001f, deltaSeconds);
                Vector3 delta = target - _pos;
                float dist = delta.magnitude;
                float step = Mathf.Max(0.5f, speed) * dt;
                if (dist <= step || dist < 0.001f)
                {
                    _vel = dist > 0.001f ? delta / dt : Vector3.zero;
                    _pos = target;
                }
                else
                {
                    Vector3 dir = delta / dist;
                    _fwd = new Vector3(dir.x, 0f, dir.z).sqrMagnitude > 1e-4f ? new Vector3(dir.x, 0f, dir.z).normalized : _fwd;
                    _vel = dir * speed;
                    _pos += _vel * dt;
                }
            }
        }

        private sealed class HeadlessFlatNavDomain : INavigationDomain, IRouteSmootherDomain
        {
            private readonly int _halfCells;
            private readonly int _stride;
            private readonly float _cellSize;

            public NavDomainId Id { get; } = new NavDomainId("sim.flat_plane");
            public long TopologyVersion => 1;

            public HeadlessFlatNavDomain(int halfExtent, float cellSize)
            {
                _cellSize = Mathf.Max(0.5f, cellSize);
                _halfCells = Mathf.Max(4, Mathf.RoundToInt(halfExtent / _cellSize));
                _stride = _halfCells * 2 + 1;
            }

            public bool TrySampleNearest(in NavVec3 position, in NavQueryContext query, float maxRadius, out NavNodeRef node, out NavPose snappedPose)
            {
                int gx = Mathf.Clamp(Mathf.RoundToInt(position.X / _cellSize), -_halfCells, _halfCells);
                int gz = Mathf.Clamp(Mathf.RoundToInt(position.Z / _cellSize), -_halfCells, _halfCells);
                int id = (gz + _halfCells) * _stride + (gx + _halfCells);
                node = new NavNodeRef(Id, id);
                snappedPose = new NavPose(new NavVec3(gx * _cellSize, 0f, gz * _cellSize), NavVec3.Up, clearance: 2.0f);
                return true;
            }

            public bool TryGetNodePose(int localNodeId, out NavPose pose)
            {
                if (localNodeId < 0 || localNodeId >= _stride * _stride)
                {
                    pose = default;
                    return false;
                }

                int gx = (localNodeId % _stride) - _halfCells;
                int gz = (localNodeId / _stride) - _halfCells;
                pose = new NavPose(new NavVec3(gx * _cellSize, 0f, gz * _cellSize), NavVec3.Up, clearance: 2.0f);
                return true;
            }

            public void CollectNeighbors(int localNodeId, in NavQueryContext query, IList<NavEdge> output)
            {
                int ix = localNodeId % _stride;
                int iz = localNodeId / _stride;
                for (int dz = -1; dz <= 1; dz++)
                {
                    int nz = iz + dz;
                    if (nz < 0 || nz >= _stride) continue;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dz == 0) continue;
                        int nx = ix + dx;
                        if (nx < 0 || nx >= _stride) continue;
                        float cost = (dx != 0 && dz != 0) ? _cellSize * 1.4142135f : _cellSize;
                        output.Add(new NavEdge(new NavNodeRef(Id, nz * _stride + nx), cost));
                    }
                }
            }

            public float EstimateHeuristic(in NavPose from, in NavPose to, in NavQueryContext query)
                => NavVec3.Distance(in from.Position, in to.Position);

            public void InvalidateBounds(in NavBounds bounds) { }
            public bool HasDirectLineOfTravel(in NavPose from, in NavPose to, in NavQueryContext query) => true;
        }
    }

    /// <summary>
    /// Fast-Forward AI Simulation Lab: runs hundreds of simulated minutes of any AliveBlueprintAsset
    /// headlessly in milliseconds, detects Dead Branches (0% coverage) and Sibling Oscillations (thrashing),
    /// and publishes a live Graph Coverage Heatmap directly onto Alive Graph Studio.
    /// </summary>
    [InitializeOnLoad]
    public sealed class AliveSimulationLabWindow : EditorWindow
    {
        private sealed class FactFuzzerEntry
        {
            public string FactId = string.Empty;
            public string DisplayName = string.Empty;
            public bool IsBool;
            public bool Enabled = true;
            public float MinValue = 0f;
            public float MaxValue = 1f;
            public bool UseSweep;
            public double PeriodOrInterval = 6.0;
        }

        private AliveBlueprintAsset? _blueprint;
        private AliveKeyLibraryAsset? _extraKeyLibrary;
        private int _trialCount = 12;
        private double _trialDurationSeconds = 60.0;
        private int _tickHz = 10;
        private double _thrashThreshold = 20.0;
        private ulong _seed = 1337UL;

        private readonly List<FactFuzzerEntry> _fuzzerEntries = new List<FactFuzzerEntry>();
        private readonly List<string> _vector3FactIds = new List<string>();
        private SimulationReport? _lastReport;

        private ObjectField? _blueprintField;
        private ObjectField? _keyLibField;
        private VisualElement? _fuzzersList;
        private VisualElement? _summaryCard;
        private VisualElement? _alertsList;
        private VisualElement? _coverageList;
        private Label? _statusLabel;

        static AliveSimulationLabWindow()
        {
            AliveGraphHeatmapBridge.OpenSimulationLabHandler = OpenWithBlueprint;
        }

        [MenuItem("Tools/Alive/Simulation Lab", false, 5)]
        [MenuItem("Window/Alive/Simulation Lab", false, 5)]
        public static void ShowWindow()
        {
            var win = GetWindow<AliveSimulationLabWindow>();
            win.titleContent = new GUIContent("Alive Simulation Lab");
            win.minSize = new Vector2(820f, 540f);
            if (win._blueprint == null && Selection.activeObject is AliveBlueprintAsset bp)
            {
                win.SetBlueprint(bp);
            }

            win.Show();
        }

        public static void OpenWithBlueprint(AliveBlueprintAsset? asset)
        {
            var win = GetWindow<AliveSimulationLabWindow>();
            win.titleContent = new GUIContent("Alive Simulation Lab");
            win.minSize = new Vector2(820f, 540f);
            if (asset != null)
            {
                win.SetBlueprint(asset);
            }

            win.Show();
            win.Focus();
        }

        public void CreateGUI()
        {
            var root = rootVisualElement;
            AliveStudioStyle.ApplyTheme(root);
            root.style.flexDirection = FlexDirection.Column;

            // Toolbar
            var toolbar = new Toolbar();
            toolbar.AddToClassList("alive-toolbar");

            var bpLbl = new Label("Blueprint");
            bpLbl.style.color = new Color(0.60f, 0.66f, 0.76f);
            bpLbl.style.fontSize = 11;
            bpLbl.style.marginRight = 6;
            toolbar.Add(bpLbl);

            _blueprintField = new ObjectField
            {
                objectType = typeof(AliveBlueprintAsset),
                allowSceneObjects = false,
                value = _blueprint
            };
            _blueprintField.AddToClassList("alive-no-label");
            _blueprintField.style.width = 240;
            _blueprintField.RegisterValueChangedCallback(evt => SetBlueprint(evt.newValue as AliveBlueprintAsset));
            toolbar.Add(_blueprintField);

            var runBtn = new ToolbarButton(RunSimulation) { text = "▶ Run Fast-Forward" };
            runBtn.AddToClassList("alive-btn-warn");
            runBtn.style.unityFontStyleAndWeight = FontStyle.Bold;
            runBtn.style.marginLeft = 8;
            toolbar.Add(runBtn);

            var showMapBtn = new ToolbarButton(PublishHeatmapAndOpenGraph)
            {
                text = "Show Heatmap in Graph Studio",
                tooltip = "Overlay per-node coverage, dead branches, and thrashing badges onto Alive Graph Studio"
            };
            showMapBtn.style.marginLeft = 4;
            toolbar.Add(showMapBtn);

            var clearMapBtn = new ToolbarButton(() =>
            {
                AliveGraphHeatmapBridge.Clear();
                SetStatus("Cleared Graph Studio heatmap overlay.", isError: false);
            }) { text = "Clear Heatmap" };
            clearMapBtn.style.marginLeft = 4;
            toolbar.Add(clearMapBtn);

            root.Add(toolbar);

            // Two-pane body: Left (Config & Fact Fuzzers) | Right (Summary, Alerts & Coverage Table)
            var split = new TwoPaneSplitView(fixedPaneIndex: 0, fixedPaneStartDimension: 330f, TwoPaneSplitViewOrientation.Horizontal);
            split.style.flexGrow = 1;

            var leftScroll = new ScrollView();
            leftScroll.style.paddingLeft = 10;
            leftScroll.style.paddingRight = 10;
            leftScroll.style.paddingTop = 10;
            leftScroll.style.paddingBottom = 10;
            BuildConfigPane(leftScroll);
            split.Add(leftScroll);

            var rightScroll = new ScrollView();
            rightScroll.style.paddingLeft = 12;
            rightScroll.style.paddingRight = 12;
            rightScroll.style.paddingTop = 10;
            rightScroll.style.paddingBottom = 10;

            _summaryCard = new VisualElement();
            _summaryCard.AddToClassList("alive-section-card");
            _summaryCard.style.marginBottom = 8;
            rightScroll.Add(_summaryCard);

            var alertsHeader = new Label("AUDIT ALERTS (DEAD BRANCHES & OSCILLATIONS)");
            alertsHeader.style.fontSize = 10.5f;
            alertsHeader.style.unityFontStyleAndWeight = FontStyle.Bold;
            alertsHeader.style.color = new Color(0.95f, 0.72f, 0.36f);
            alertsHeader.style.marginBottom = 4;
            rightScroll.Add(alertsHeader);

            _alertsList = new VisualElement();
            _alertsList.style.marginBottom = 10;
            rightScroll.Add(_alertsList);

            var covHeader = new Label("NODE COVERAGE BREAKDOWN");
            covHeader.style.fontSize = 10.5f;
            covHeader.style.unityFontStyleAndWeight = FontStyle.Bold;
            covHeader.style.color = new Color(0.56f, 0.82f, 0.98f);
            covHeader.style.marginBottom = 4;
            rightScroll.Add(covHeader);

            _coverageList = new VisualElement();
            rightScroll.Add(_coverageList);

            split.Add(rightScroll);
            root.Add(split);

            _statusLabel = new Label("Select an AliveBlueprintAsset and click '▶ Run Fast-Forward'.");
            _statusLabel.AddToClassList("alive-statusbar");
            root.Add(_statusLabel);

            RebuildFuzzersUi();
            RenderReport();
        }

        private void BuildConfigPane(VisualElement parent)
        {
            var cfgCard = new VisualElement();
            cfgCard.AddToClassList("alive-section-card");
            cfgCard.style.marginBottom = 8;

            var cfgTitle = new Label("SIMULATION PARAMETERS");
            cfgTitle.style.fontSize = 10.5f;
            cfgTitle.style.unityFontStyleAndWeight = FontStyle.Bold;
            cfgTitle.style.color = new Color(0.70f, 0.82f, 0.96f);
            cfgTitle.style.marginBottom = 6;
            cfgCard.Add(cfgTitle);

            var trialsField = new IntegerField("Trials") { value = _trialCount };
            trialsField.RegisterValueChangedCallback(evt => _trialCount = Mathf.Clamp(evt.newValue, 1, 200));
            cfgCard.Add(trialsField);

            var durField = new DoubleField("Duration / Trial (s)") { value = _trialDurationSeconds };
            durField.RegisterValueChangedCallback(evt => _trialDurationSeconds = Math.Max(1.0, evt.newValue));
            cfgCard.Add(durField);

            var hzField = new IntegerField("Tick Rate (Hz)") { value = _tickHz };
            hzField.RegisterValueChangedCallback(evt => _tickHz = Mathf.Clamp(evt.newValue, 1, 60));
            cfgCard.Add(hzField);

            var thrashField = new DoubleField("Thrash Alert (/min)") { value = _thrashThreshold };
            thrashField.RegisterValueChangedCallback(evt => _thrashThreshold = Math.Max(1.0, evt.newValue));
            cfgCard.Add(thrashField);

            var seedField = new LongField("Random Seed") { value = (long)_seed };
            seedField.RegisterValueChangedCallback(evt => _seed = (ulong)Math.Max(1L, evt.newValue));
            cfgCard.Add(seedField);

            parent.Add(cfgCard);

            // Fact Fuzzers Card
            var fuzCard = new VisualElement();
            fuzCard.AddToClassList("alive-section-card");

            var fuzHeader = new VisualElement();
            fuzHeader.style.flexDirection = FlexDirection.Row;
            fuzHeader.style.justifyContent = Justify.SpaceBetween;
            fuzHeader.style.alignItems = Align.Center;
            fuzHeader.style.marginBottom = 6;

            var fuzTitle = new Label("AUTO-DISCOVERED FACT FUZZERS");
            fuzTitle.style.fontSize = 10.5f;
            fuzTitle.style.unityFontStyleAndWeight = FontStyle.Bold;
            fuzTitle.style.color = new Color(0.54f, 0.88f, 0.72f);
            fuzHeader.Add(fuzTitle);

            var rescanBtn = new Button(ScanBlueprintFacts) { text = "Rescan" };
            rescanBtn.AddToClassList("alive-mini-btn");
            fuzHeader.Add(rescanBtn);
            fuzCard.Add(fuzHeader);

            _keyLibField = new ObjectField("Extra Key Library")
            {
                objectType = typeof(AliveKeyLibraryAsset),
                allowSceneObjects = false,
                value = _extraKeyLibrary
            };
            _keyLibField.style.marginBottom = 6;
            _keyLibField.RegisterValueChangedCallback(evt =>
            {
                _extraKeyLibrary = evt.newValue as AliveKeyLibraryAsset;
                ScanBlueprintFacts();
            });
            fuzCard.Add(_keyLibField);

            _fuzzersList = new VisualElement();
            fuzCard.Add(_fuzzersList);
            parent.Add(fuzCard);
        }

        private void SetBlueprint(AliveBlueprintAsset? asset)
        {
            _blueprint = asset;
            if (_blueprintField != null && _blueprintField.value != asset)
            {
                _blueprintField.SetValueWithoutNotify(asset);
            }

            _lastReport = null;
            ScanBlueprintFacts();
            RenderReport();
        }

        private void ScanBlueprintFacts()
        {
            _fuzzerEntries.Clear();
            _vector3FactIds.Clear();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            if (_blueprint != null && _blueprint.RootNode != null)
            {
                ScanObjectForFactRefs(_blueprint.RootNode, new HashSet<object>(), seen);
            }

            if (_extraKeyLibrary != null)
            {
                var entries = _extraKeyLibrary.Entries;
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    if (string.IsNullOrEmpty(e.StableId) || !seen.Add(e.StableId)) continue;
                    if (string.Equals(e.KeyTypeId, FloatFactRef.TypeId, StringComparison.Ordinal))
                    {
                        _fuzzerEntries.Add(new FactFuzzerEntry { FactId = e.StableId, DisplayName = e.DisplayName, IsBool = false });
                    }
                    else if (string.Equals(e.KeyTypeId, BoolFactRef.TypeId, StringComparison.Ordinal))
                    {
                        _fuzzerEntries.Add(new FactFuzzerEntry { FactId = e.StableId, DisplayName = e.DisplayName, IsBool = true, PeriodOrInterval = 2.5 });
                    }
                }
            }

            RebuildFuzzersUi();
        }

        private void ScanObjectForFactRefs(object obj, HashSet<object> visited, HashSet<string> seenFactIds)
        {
            if (obj == null) return;
            var type = obj.GetType();
            if (type.IsPrimitive || type == typeof(string) || type.IsEnum) return;
            if (!type.IsValueType && !visited.Add(obj)) return;

            if (obj is FloatFactRef fRef && fRef.IsAssigned)
            {
                string id = fRef.ToFactKey().Id;
                if (seenFactIds.Add(id))
                {
                    _fuzzerEntries.Add(new FactFuzzerEntry
                    {
                        FactId = id,
                        DisplayName = fRef.ShortLabel,
                        IsBool = false,
                        UseSweep = true,
                        PeriodOrInterval = 8.0
                    });
                }

                return;
            }

            if (obj is BoolFactRef bRef && bRef.IsAssigned)
            {
                string id = bRef.ToFactKey().Id;
                if (seenFactIds.Add(id))
                {
                    _fuzzerEntries.Add(new FactFuzzerEntry
                    {
                        FactId = id,
                        DisplayName = bRef.ShortLabel,
                        IsBool = true,
                        PeriodOrInterval = 2.5
                    });
                }

                return;
            }

            if (obj is Vector3FactRef vRef && vRef.IsAssigned)
            {
                string id = vRef.ToFactKey().Id;
                if (seenFactIds.Add(id))
                {
                    _vector3FactIds.Add(id);
                }

                return;
            }

            if (obj is IEnumerable enumerable)
            {
                foreach (var item in enumerable)
                {
                    if (item != null) ScanObjectForFactRefs(item, visited, seenFactIds);
                }

                return;
            }

            if (typeof(UnityEngine.Object).IsAssignableFrom(type)) return;

            var cursor = type;
            while (cursor != null && cursor != typeof(object))
            {
                var fields = cursor.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                for (int i = 0; i < fields.Length; i++)
                {
                    var val = fields[i].GetValue(obj);
                    if (val != null) ScanObjectForFactRefs(val, visited, seenFactIds);
                }

                cursor = cursor.BaseType;
            }
        }

        private void RebuildFuzzersUi()
        {
            if (_fuzzersList == null) return;
            _fuzzersList.Clear();

            if (_fuzzerEntries.Count == 0)
            {
                var hint = new Label("No Float/Bool facts referenced directly in this Blueprint (assign an Extra Key Library above if needed).");
                hint.style.whiteSpace = WhiteSpace.Normal;
                hint.style.fontSize = 10f;
                hint.style.color = new Color(0.60f, 0.66f, 0.74f);
                _fuzzersList.Add(hint);
                return;
            }

            for (int i = 0; i < _fuzzerEntries.Count; i++)
            {
                var entry = _fuzzerEntries[i];
                var row = new VisualElement();
                row.style.marginBottom = 6;
                row.style.paddingLeft = 6;
                row.style.paddingRight = 6;
                row.style.paddingTop = 4;
                row.style.paddingBottom = 4;
                row.style.backgroundColor = new Color(0.11f, 0.13f, 0.17f, 0.9f);
                row.style.borderTopLeftRadius = 4;
                row.style.borderTopRightRadius = 4;
                row.style.borderBottomLeftRadius = 4;
                row.style.borderBottomRightRadius = 4;

                var top = new VisualElement();
                top.style.flexDirection = FlexDirection.Row;
                top.style.justifyContent = Justify.SpaceBetween;
                top.style.alignItems = Align.Center;

                var toggle = new Toggle($"{entry.DisplayName} ({(entry.IsBool ? "Bool" : "Float")})") { value = entry.Enabled };
                toggle.RegisterValueChangedCallback(evt => entry.Enabled = evt.newValue);
                top.Add(toggle);
                row.Add(top);

                if (!entry.IsBool)
                {
                    var sub = new VisualElement();
                    sub.style.flexDirection = FlexDirection.Row;
                    sub.style.alignItems = Align.Center;
                    sub.style.marginTop = 3;

                    var modeToggle = new Toggle("Sweep") { value = entry.UseSweep, tooltip = "Sweep full [min, max] range vs Random Walk" };
                    modeToggle.style.marginRight = 6;
                    modeToggle.RegisterValueChangedCallback(evt => entry.UseSweep = evt.newValue);
                    sub.Add(modeToggle);

                    var minF = new FloatField("Min") { value = entry.MinValue };
                    minF.style.width = 92;
                    minF.labelElement.style.minWidth = 28;
                    minF.labelElement.style.width = 28;
                    minF.RegisterValueChangedCallback(evt => entry.MinValue = evt.newValue);
                    sub.Add(minF);

                    var maxF = new FloatField("Max") { value = entry.MaxValue };
                    maxF.style.width = 92;
                    maxF.style.marginLeft = 6;
                    maxF.labelElement.style.minWidth = 30;
                    maxF.labelElement.style.width = 30;
                    maxF.RegisterValueChangedCallback(evt => entry.MaxValue = evt.newValue);
                    sub.Add(maxF);

                    row.Add(sub);
                }

                _fuzzersList.Add(row);
            }
        }

        private void RunSimulation()
        {
            if (_blueprint == null)
            {
                SetStatus("Assign an AliveBlueprintAsset first.", isError: true);
                return;
            }

            IActivityDefinition? rootDef;
            try
            {
                _blueprint.InvalidateCompiledCache();
                rootDef = _blueprint.Compile();
            }
            catch (Exception ex)
            {
                SetStatus($"Compile failed: {ex.Message}", isError: true);
                return;
            }

            if (rootDef == null)
            {
                SetStatus("Blueprint has no RootNode.", isError: true);
                return;
            }

            var fuzzers = new List<ISimulationFuzzer>(_fuzzerEntries.Count);
            for (int i = 0; i < _fuzzerEntries.Count; i++)
            {
                var e = _fuzzerEntries[i];
                if (!e.Enabled) continue;

                if (e.IsBool)
                {
                    fuzzers.Add(new RandomToggleBoolFactFuzzer(new FactKey<bool>(e.FactId), 0.5f, e.PeriodOrInterval));
                }
                else if (e.UseSweep)
                {
                    fuzzers.Add(new SweepFloatFactFuzzer(new FactKey<float>(e.FactId), e.MinValue, e.MaxValue, e.PeriodOrInterval));
                }
                else
                {
                    fuzzers.Add(new RandomWalkFloatFactFuzzer(new FactKey<float>(e.FactId), e.MinValue, e.MaxValue));
                }
            }

            for (int i = 0; i < _vector3FactIds.Count; i++)
            {
                fuzzers.Add(new Vector3FactSeedFuzzer(new FactKey<Vector3>(_vector3FactIds[i])));
            }

            var providers = DiscoverEnvironmentProviders();
            var cfg = new SimulationConfig
            {
                TrialCount = _trialCount,
                TrialDurationSeconds = _trialDurationSeconds,
                StepDeltaSeconds = 1f / Mathf.Max(1, _tickHz),
                BaseSeed = _seed,
                OscillationThresholdSwitchesPerMinute = _thrashThreshold
            };

            try
            {
                _lastReport = HeadlessSimulationRunner.Run(
                    rootDef,
                    cfg,
                    fuzzers.Count > 0 ? new CompositeSimulationFuzzer(fuzzers) : null,
                    (opts, trial) =>
                    {
                        for (int p = 0; p < providers.Count; p++)
                        {
                            providers[p].ConfigureSimulationAgent(opts, _blueprint, trial);
                        }
                    });

                RenderReport();
                PublishHeatmap();
                SetStatus(BuildSummaryLine(_lastReport), isError: false);
            }
            catch (Exception ex)
            {
                SetStatus($"Simulation error (register a headless mock via IAliveSimulationEnvironmentProvider if custom capabilities are required): {ex.Message}", isError: true);
            }
        }

        private void PublishHeatmapAndOpenGraph()
        {
            if (_blueprint == null)
            {
                SetStatus("Assign a Blueprint first.", isError: true);
                return;
            }

            if (_lastReport == null)
            {
                RunSimulation();
            }

            if (_lastReport != null)
            {
                PublishHeatmap();
                AliveBlueprintGraphWindow.OpenAsset(_blueprint);
            }
        }

        private void PublishHeatmap()
        {
            if (_blueprint == null || _lastReport == null) return;

            var alertByPath = new Dictionary<string, SimulationAlert>(StringComparer.Ordinal);
            for (int i = 0; i < _lastReport.Alerts.Count; i++)
            {
                var a = _lastReport.Alerts[i];
                if (!alertByPath.ContainsKey(a.NodePath.FullPath) || a.Kind == SimulationAlertKind.Oscillation)
                {
                    alertByPath[a.NodePath.FullPath] = a;
                }
            }

            var nodes = new List<GraphNodeHeatmapData>(_lastReport.NodeStats.Count);
            for (int i = 0; i < _lastReport.NodeStats.Count; i++)
            {
                var s = _lastReport.NodeStats[i];
                alertByPath.TryGetValue(s.Path.FullPath, out var alert);
                bool hasOsc = alert != null && alert.Kind == SimulationAlertKind.Oscillation;
                nodes.Add(new GraphNodeHeatmapData(
                    s.Path.FullPath,
                    s.LocalId,
                    s.ActiveRatio,
                    s.EnterCount,
                    s.SwitchesPerMinute,
                    s.IsDeadBranch,
                    hasOsc,
                    alert?.Headline));
            }

            AliveGraphHeatmapBridge.Publish(new GraphHeatmapSnapshot(
                _blueprint,
                BuildSummaryLine(_lastReport),
                _lastReport.CoveragePercent,
                _lastReport.DeadBranchCount,
                _lastReport.OscillationCount,
                nodes));
        }

        private void RenderReport()
        {
            if (_summaryCard == null || _alertsList == null || _coverageList == null) return;
            _summaryCard.Clear();
            _alertsList.Clear();
            _coverageList.Clear();

            if (_lastReport == null)
            {
                var empty = new Label("No simulation run yet. Click '▶ Run Fast-Forward' to audit graph coverage and thrashing in milliseconds.");
                empty.style.whiteSpace = WhiteSpace.Normal;
                empty.style.color = new Color(0.66f, 0.72f, 0.80f);
                _summaryCard.Add(empty);
                return;
            }

            var r = _lastReport;
            var headline = new Label(BuildSummaryLine(r));
            headline.style.unityFontStyleAndWeight = FontStyle.Bold;
            headline.style.fontSize = 12f;
            headline.style.whiteSpace = WhiteSpace.Normal;
            headline.style.color = r.DeadBranchCount == 0 && r.OscillationCount == 0
                ? AliveStudioStyle.LiveRunning
                : new Color(0.98f, 0.78f, 0.36f);
            _summaryCard.Add(headline);

            var sub = new Label(string.Format(
                CultureInfo.InvariantCulture,
                "{0} seeded trials • {1:N0} ticks • {2:F1} simulated min completed in {3:F1} ms",
                r.TrialCount,
                r.TotalTicks,
                r.TotalSimulatedSeconds / 60.0,
                r.WallClockMilliseconds));
            sub.style.fontSize = 10.5f;
            sub.style.color = new Color(0.68f, 0.74f, 0.84f);
            sub.style.marginTop = 3;
            _summaryCard.Add(sub);

            if (r.Alerts.Count == 0)
            {
                var clean = new Label("✓ Zero dead branches and zero oscillation alerts detected!");
                clean.style.color = AliveStudioStyle.LiveRunning;
                clean.style.fontSize = 11f;
                _alertsList.Add(clean);
            }
            else
            {
                for (int i = 0; i < r.Alerts.Count; i++)
                {
                    var a = r.Alerts[i];
                    var card = new VisualElement();
                    card.AddToClassList("alive-section-card");
                    card.style.marginBottom = 5;
                    card.style.borderLeftWidth = 3;
                    card.style.borderLeftColor = a.Kind == SimulationAlertKind.Oscillation
                        ? new Color(0.98f, 0.44f, 0.22f)
                        : new Color(0.88f, 0.28f, 0.30f);

                    var h = new Label(a.Headline);
                    h.style.unityFontStyleAndWeight = FontStyle.Bold;
                    h.style.fontSize = 11f;
                    h.style.color = new Color(0.98f, 0.90f, 0.86f);
                    card.Add(h);

                    var d = new Label(a.Detail);
                    d.style.whiteSpace = WhiteSpace.Normal;
                    d.style.fontSize = 10f;
                    d.style.color = new Color(0.72f, 0.76f, 0.84f);
                    d.style.marginTop = 2;
                    card.Add(d);

                    if (!string.IsNullOrWhiteSpace(a.SuggestedFix))
                    {
                        var tip = new Label($"Fix: {a.SuggestedFix}");
                        tip.style.whiteSpace = WhiteSpace.Normal;
                        tip.style.fontSize = 10f;
                        tip.style.color = new Color(0.50f, 0.84f, 0.98f);
                        tip.style.marginTop = 2;
                        card.Add(tip);
                    }

                    _alertsList.Add(card);
                }
            }

            for (int i = 0; i < r.NodeStats.Count; i++)
            {
                var s = r.NodeStats[i];
                var row = new VisualElement();
                row.style.marginBottom = 4;
                row.style.paddingLeft = 6;
                row.style.paddingRight = 6;
                row.style.paddingTop = 4;
                row.style.paddingBottom = 4;
                row.style.backgroundColor = new Color(0.11f, 0.13f, 0.17f, 0.9f);
                row.style.borderTopLeftRadius = 4;
                row.style.borderTopRightRadius = 4;
                row.style.borderBottomLeftRadius = 4;
                row.style.borderBottomRightRadius = 4;

                var top = new VisualElement();
                top.style.flexDirection = FlexDirection.Row;
                top.style.justifyContent = Justify.SpaceBetween;

                var pathLbl = new Label(s.Path.FullPath);
                pathLbl.style.fontSize = 10.5f;
                pathLbl.style.color = s.IsDeadBranch ? new Color(0.95f, 0.45f, 0.45f) : new Color(0.88f, 0.92f, 0.98f);
                top.Add(pathLbl);

                string rightText = s.IsDeadBranch
                    ? "0% (DEAD)"
                    : string.Format(
                        CultureInfo.InvariantCulture,
                        "{0:F1}% • {1} enters{2}",
                        s.ActiveRatio * 100.0,
                        s.EnterCount,
                        s.IsContainer ? string.Format(CultureInfo.InvariantCulture, " • {0:F1} sw/m", s.SwitchesPerMinute) : string.Empty);
                var statLbl = new Label(rightText);
                statLbl.style.fontSize = 10f;
                statLbl.style.color = new Color(0.72f, 0.80f, 0.90f);
                top.Add(statLbl);
                row.Add(top);

                var barBg = new VisualElement();
                barBg.style.height = 4;
                barBg.style.marginTop = 3;
                barBg.style.backgroundColor = new Color(0.08f, 0.10f, 0.14f);

                var barFill = new VisualElement();
                barFill.style.height = 4;
                barFill.style.width = Length.Percent(Mathf.Clamp01((float)s.ActiveRatio) * 100f);
                barFill.style.backgroundColor = AliveGraphHeatmapBridge.GetHeatColor(s.ActiveRatio, s.IsDeadBranch, s.SwitchesPerMinute >= _thrashThreshold);
                barBg.Add(barFill);
                row.Add(barBg);

                _coverageList.Add(row);
            }
        }

        private static string BuildSummaryLine(SimulationReport r)
            => string.Format(
                CultureInfo.InvariantCulture,
                "Simulated {0:F1} min ({1:N0} ticks) in {2:F1} ms  •  Coverage {3:F0}%  •  {4} Dead  •  {5} Thrash",
                r.TotalSimulatedSeconds / 60.0,
                r.TotalTicks,
                r.WallClockMilliseconds,
                r.CoveragePercent,
                r.DeadBranchCount,
                r.OscillationCount);

        private static List<IAliveSimulationEnvironmentProvider> DiscoverEnvironmentProviders()
        {
            var list = new List<IAliveSimulationEnvironmentProvider>();
            foreach (var t in TypeCache.GetTypesDerivedFrom<IAliveSimulationEnvironmentProvider>())
            {
                if (t.IsAbstract || t.IsInterface || t.IsGenericType || t.GetConstructor(Type.EmptyTypes) == null) continue;
                try
                {
                    if (Activator.CreateInstance(t) is IAliveSimulationEnvironmentProvider inst)
                    {
                        list.Add(inst);
                    }
                }
                catch { }
            }

            return list;
        }

        private sealed class Vector3FactSeedFuzzer : ISimulationFuzzer
        {
            private readonly FactKey<Vector3> _key;

            public Vector3FactSeedFuzzer(FactKey<Vector3> key) => _key = key;

            public void InitializeTrial(int trialIndex, KnowledgeScope scope, ISignalBus signals, IRandomSource random)
            {
                float x = Mathf.Lerp(-5f, 5f, random.NextFloat());
                float z = Mathf.Lerp(-5f, 5f, random.NextFloat());
                scope.Set(_key, new Vector3(x, 0f, z));
            }

            public void OnStep(int trialIndex, in SimulationTime time, KnowledgeScope scope, ISignalBus signals, IRandomSource random)
            {
            }
        }

        private void SetStatus(string text, bool isError)
        {
            if (_statusLabel == null) return;
            _statusLabel.text = text;
            _statusLabel.style.color = isError ? new Color(1f, 0.45f, 0.4f) : new Color(0.75f, 0.92f, 0.78f);
        }
    }
}
