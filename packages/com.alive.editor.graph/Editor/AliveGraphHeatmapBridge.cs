#nullable enable
using System;
using System.Collections.Generic;
using Alive.Unity;
using UnityEngine;

namespace Alive.Editor.Graph
{
    /// <summary>
    /// Decoupled per-node coverage and oscillation summary consumed by Alive Graph Studio's
    /// Heatmap overlay without coupling Alive.Editor.Graph to Alive.Simulation.
    /// </summary>
    public sealed class GraphNodeHeatmapData
    {
        public string FullPath { get; }
        public string LocalId { get; }
        public double ActiveRatio { get; }
        public int EnterCount { get; }
        public double SwitchesPerMinute { get; }
        public bool IsDeadBranch { get; }
        public bool HasOscillation { get; }
        public string? AlertSummary { get; }

        public GraphNodeHeatmapData(
            string fullPath,
            string localId,
            double activeRatio,
            int enterCount,
            double switchesPerMinute,
            bool isDeadBranch,
            bool hasOscillation,
            string? alertSummary = null)
        {
            FullPath = fullPath ?? string.Empty;
            LocalId = localId ?? string.Empty;
            ActiveRatio = activeRatio;
            EnterCount = enterCount;
            SwitchesPerMinute = switchesPerMinute;
            IsDeadBranch = isDeadBranch;
            HasOscillation = hasOscillation;
            AlertSummary = alertSummary;
        }
    }

    public sealed class GraphHeatmapSnapshot
    {
        private readonly Dictionary<string, List<GraphNodeHeatmapData>> _byLocalId =
            new Dictionary<string, List<GraphNodeHeatmapData>>(StringComparer.Ordinal);

        public AliveBlueprintAsset Asset { get; }
        public string SummaryLine { get; }
        public double CoveragePercent { get; }
        public int DeadBranchCount { get; }
        public int OscillationCount { get; }
        public IReadOnlyList<GraphNodeHeatmapData> Nodes { get; }

        public GraphHeatmapSnapshot(
            AliveBlueprintAsset asset,
            string summaryLine,
            double coveragePercent,
            int deadBranchCount,
            int oscillationCount,
            IReadOnlyList<GraphNodeHeatmapData> nodes)
        {
            Asset = asset;
            SummaryLine = summaryLine ?? string.Empty;
            CoveragePercent = coveragePercent;
            DeadBranchCount = deadBranchCount;
            OscillationCount = oscillationCount;
            Nodes = nodes ?? Array.Empty<GraphNodeHeatmapData>();

            for (int i = 0; i < Nodes.Count; i++)
            {
                var n = Nodes[i];
                if (string.IsNullOrEmpty(n.LocalId)) continue;
                if (!_byLocalId.TryGetValue(n.LocalId, out var list))
                {
                    list = new List<GraphNodeHeatmapData>(2);
                    _byLocalId[n.LocalId] = list;
                }

                list.Add(n);
            }
        }

        public GraphNodeHeatmapData? FindForNode(string nodeId, string? ancestorHint = null, string? aliasHint = null)
        {
            var found = LookupById(nodeId, ancestorHint);
            if (found == null && !string.IsNullOrWhiteSpace(aliasHint))
            {
                found = LookupById(aliasHint!, ancestorHint);
            }

            return found;
        }

        private GraphNodeHeatmapData? LookupById(string id, string? ancestorHint)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            if (!_byLocalId.TryGetValue(id, out var list) || list.Count == 0) return null;
            if (list.Count == 1) return list[0];

            if (!string.IsNullOrWhiteSpace(ancestorHint))
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].FullPath.IndexOf(ancestorHint, StringComparison.Ordinal) >= 0)
                    {
                        return list[i];
                    }
                }
            }

            return list[0];
        }
    }

    /// <summary>
    /// Editor bridge publishing headless simulation coverage heatmaps into Alive Graph Studio.
    /// Any simulation tool or external CI report can publish heatmaps on equal footing.
    /// </summary>
    public static class AliveGraphHeatmapBridge
    {
        private static bool _overlayVisible = true;

        public static GraphHeatmapSnapshot? Current { get; private set; }

        public static bool IsOverlayVisible
        {
            get => _overlayVisible;
            set
            {
                if (_overlayVisible == value) return;
                _overlayVisible = value;
                Changed?.Invoke();
            }
        }

        /// <summary>
        /// Open editor hook registered by Simulation Lab (or any custom simulator) so Graph Studio's
        /// "Simulate" toolbar button stays decoupled from Alive.Simulation.
        /// </summary>
        public static Action<AliveBlueprintAsset?>? OpenSimulationLabHandler { get; set; }

        public static event Action? Changed;

        public static bool IsActiveFor(AliveBlueprintAsset? asset)
            => _overlayVisible && Current != null && asset != null && ReferenceEquals(Current.Asset, asset);

        public static void Publish(GraphHeatmapSnapshot snapshot)
        {
            Current = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
            _overlayVisible = true;
            Changed?.Invoke();
        }

        public static void Clear()
        {
            if (Current == null) return;
            Current = null;
            Changed?.Invoke();
        }

        public static Color GetHeatColor(double activeRatio, bool isDeadBranch, bool hasOscillation)
        {
            if (hasOscillation) return new Color(0.98f, 0.42f, 0.22f);
            if (isDeadBranch) return new Color(0.84f, 0.24f, 0.26f);

            float t = Mathf.Clamp01((float)activeRatio);
            if (t < 0.25f)
            {
                return Color.Lerp(new Color(0.26f, 0.56f, 0.88f), new Color(0.20f, 0.78f, 0.72f), t / 0.25f);
            }

            if (t < 0.60f)
            {
                return Color.Lerp(new Color(0.20f, 0.78f, 0.72f), new Color(0.32f, 0.88f, 0.44f), (t - 0.25f) / 0.35f);
            }

            return Color.Lerp(new Color(0.32f, 0.88f, 0.44f), new Color(0.98f, 0.72f, 0.20f), (t - 0.60f) / 0.40f);
        }
    }
}
