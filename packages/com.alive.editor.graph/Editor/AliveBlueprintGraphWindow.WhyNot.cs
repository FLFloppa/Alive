#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using Alive.Core;
using Alive.Unity;
using Alive.Unity.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Editor.Graph
{
    public sealed partial class AliveBlueprintGraphWindow
    {
        private void AppendWhyNotAndWhatIfSection(VisualElement container)
        {
            if (_liveSnapshot == null || _liveSnapshot.Runtime == null || _liveSnapshot.IsTimeTravel || _selectedModel == null)
            {
                return;
            }

            var runtime = _liveSnapshot.Runtime;
            var inst = ResolveLiveInstanceForModel(_liveSnapshot, _selectedModel);
            if (inst == null)
            {
                return;
            }

            var reasons = runtime.ExplainWhyNot(inst.Path);
            bool isRunning = inst.Phase == ActivityPhase.Running || inst.Phase == ActivityPhase.Stopping;

            // 1. "Why Not?" Diagnostics Card
            var whyCard = new VisualElement();
            whyCard.AddToClassList("alive-section-card");
            whyCard.style.borderLeftWidth = 3;
            whyCard.style.borderLeftColor = isRunning
                ? AliveStudioStyle.LiveRunning
                : new Color(0.96f, 0.62f, 0.24f);
            whyCard.style.marginBottom = 8;

            var headerRow = new VisualElement();
            headerRow.style.flexDirection = FlexDirection.Row;
            headerRow.style.alignItems = Align.Center;
            headerRow.style.justifyContent = Justify.SpaceBetween;
            headerRow.style.marginBottom = 4;

            var titleLbl = new Label(isRunning ? "LIVE STATUS" : "WHY NOT?");
            titleLbl.style.unityFontStyleAndWeight = FontStyle.Bold;
            titleLbl.style.fontSize = 10.5f;
            titleLbl.style.color = isRunning ? AliveStudioStyle.LiveRunning : new Color(0.98f, 0.72f, 0.34f);
            headerRow.Add(titleLbl);

            var refreshBtn = new Button(RebuildInspector)
            {
                text = "Refresh",
                tooltip = "Re-sample live Why Not? diagnostics and reset What-If snapshot"
            };
            refreshBtn.AddToClassList("alive-mini-btn");
            headerRow.Add(refreshBtn);
            whyCard.Add(headerRow);

            var relatedFactsFromReasons = new HashSet<string>(StringComparer.Ordinal);

            if (reasons.Count == 0)
            {
                var empty = new Label("No blocking reason reported for this node at the current tick.");
                empty.style.whiteSpace = WhiteSpace.Normal;
                empty.style.fontSize = 10.5f;
                empty.style.color = new Color(0.66f, 0.72f, 0.80f);
                whyCard.Add(empty);
            }
            else
            {
                for (int i = 0; i < reasons.Count; i++)
                {
                    var r = reasons[i];
                    if (!string.IsNullOrEmpty(r.RelatedFactId))
                    {
                        relatedFactsFromReasons.Add(r.RelatedFactId!);
                    }

                    var row = new VisualElement();
                    row.style.marginBottom = i + 1 < reasons.Count ? 6 : 0;
                    row.style.paddingLeft = 6;
                    row.style.paddingTop = 4;
                    row.style.paddingBottom = 4;
                    row.style.paddingRight = 6;
                    row.style.backgroundColor = new Color(0.11f, 0.13f, 0.17f, 0.9f);
                    row.style.borderTopLeftRadius = 4;
                    row.style.borderTopRightRadius = 4;
                    row.style.borderBottomLeftRadius = 4;
                    row.style.borderBottomRightRadius = 4;

                    var topLine = new VisualElement();
                    topLine.style.flexDirection = FlexDirection.Row;
                    topLine.style.alignItems = Align.Center;
                    topLine.style.justifyContent = Justify.SpaceBetween;

                    var headline = new Label(r.Headline);
                    headline.style.unityFontStyleAndWeight = FontStyle.Bold;
                    headline.style.fontSize = 11f;
                    headline.style.whiteSpace = WhiteSpace.Normal;
                    headline.style.flexShrink = 1;
                    headline.style.color = r.Category == WhyNotCategory.AlreadyActive
                        ? AliveStudioStyle.LiveRunning
                        : new Color(0.95f, 0.96f, 0.99f);
                    topLine.Add(headline);

                    if (r.DeltaToWin.HasValue)
                    {
                        var deltaPill = new Label($"+{r.DeltaToWin.Value:0.00} to win");
                        deltaPill.AddToClassList("alive-badge-pill");
                        deltaPill.style.color = new Color(1f, 0.78f, 0.42f);
                        deltaPill.style.backgroundColor = new Color(0.32f, 0.20f, 0.08f, 0.9f);
                        deltaPill.style.marginLeft = 6;
                        topLine.Add(deltaPill);
                    }

                    row.Add(topLine);

                    if (!string.IsNullOrWhiteSpace(r.Detail))
                    {
                        var detailLbl = new Label(r.Detail);
                        detailLbl.style.whiteSpace = WhiteSpace.Normal;
                        detailLbl.style.fontSize = 10f;
                        detailLbl.style.color = new Color(0.68f, 0.74f, 0.84f);
                        detailLbl.style.marginTop = 2;
                        row.Add(detailLbl);
                    }

                    if (!string.IsNullOrWhiteSpace(r.SuggestedFix))
                    {
                        var fixLbl = new Label($"Tip: {r.SuggestedFix}");
                        fixLbl.style.whiteSpace = WhiteSpace.Normal;
                        fixLbl.style.fontSize = 10f;
                        fixLbl.style.color = new Color(0.48f, 0.82f, 0.98f);
                        fixLbl.style.marginTop = 3;
                        row.Add(fixLbl);
                    }

                    whyCard.Add(row);
                }
            }

            container.Add(whyCard);

            // 2. Interactive What-If Live Scrubber (if this node or an ancestor implements IWhatIfEvaluator)
            var evaluator = runtime.FindNearestWhatIfEvaluator(inst.Path, out var evaluatorOwner);
            if (evaluator == null || evaluatorOwner == null)
            {
                return;
            }

            BuildWhatIfScrubberCard(container, runtime, evaluator, evaluatorOwner, relatedFactsFromReasons);
        }

        private void BuildWhatIfScrubberCard(
            VisualElement container,
            AgentRuntime runtime,
            IWhatIfEvaluator evaluator,
            IActivityInstance evaluatorOwner,
            HashSet<string> extraFactIds)
        {
            var whatIfScope = runtime.Knowledge.CreateDetachedSnapshotCopy(includeAncestors: true);
            var paramOverrides = new Dictionary<string, float>(StringComparer.Ordinal);
            double evalTime = runtime.LastStepElapsedSeconds;

            var initialReport = evaluator.EvaluateWhatIf(whatIfScope, evalTime, paramOverrides);

            var card = new VisualElement();
            card.AddToClassList("alive-section-card");
            card.style.borderLeftWidth = 3;
            card.style.borderLeftColor = new Color(0.38f, 0.76f, 0.98f);
            card.style.marginBottom = 8;

            var titleRow = new VisualElement();
            titleRow.style.flexDirection = FlexDirection.Row;
            titleRow.style.alignItems = Align.Center;
            titleRow.style.justifyContent = Justify.SpaceBetween;
            titleRow.style.marginBottom = 4;

            var title = new Label($"WHAT-IF SCRUBBER ({evaluatorOwner.Path.LocalId})");
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.fontSize = 10.5f;
            title.style.color = new Color(0.56f, 0.86f, 1f);
            titleRow.Add(title);

            var safeTag = new Label("Isolated");
            safeTag.AddToClassList("alive-badge-pill");
            safeTag.style.color = new Color(0.62f, 0.88f, 0.72f);
            safeTag.style.backgroundColor = new Color(0.12f, 0.24f, 0.18f, 0.9f);
            safeTag.tooltip = "Runs on a detached Knowledge Scope snapshot — live agent state is untouched.";
            titleRow.Add(safeTag);
            card.Add(titleRow);

            var verdictBanner = new Label();
            verdictBanner.style.fontSize = 10.5f;
            verdictBanner.style.unityFontStyleAndWeight = FontStyle.Bold;
            verdictBanner.style.paddingLeft = 6;
            verdictBanner.style.paddingRight = 6;
            verdictBanner.style.paddingTop = 4;
            verdictBanner.style.paddingBottom = 4;
            verdictBanner.style.marginBottom = 6;
            verdictBanner.style.borderTopLeftRadius = 4;
            verdictBanner.style.borderTopRightRadius = 4;
            verdictBanner.style.borderBottomLeftRadius = 4;
            verdictBanner.style.borderBottomRightRadius = 4;
            verdictBanner.style.whiteSpace = WhiteSpace.Normal;
            card.Add(verdictBanner);

            var rankingHost = new VisualElement();
            rankingHost.style.marginBottom = 6;
            card.Add(rankingHost);

            var evaluatorModel = _asset != null && _asset.RootNode != null
                ? FindModelByNodeId(_asset.RootNode, evaluatorOwner.Path.LocalId.Value)
                : null;
            bool canApplyParams = evaluatorModel != null && AliveGraphContributionRegistry.CanApplyWhatIfParameters(evaluatorModel);

            Button? applyBtn = null;

            void RecomputeAndRenderRanking()
            {
                var rep = evaluator.EvaluateWhatIf(whatIfScope, evalTime, paramOverrides);
                rankingHost.Clear();

                bool switched = !string.Equals(rep.WinnerId, rep.CurrentLiveWinnerId, StringComparison.Ordinal)
                    && !string.IsNullOrEmpty(rep.WinnerId);

                if (switched)
                {
                    string prev = string.IsNullOrEmpty(rep.CurrentLiveWinnerId) ? "<none>" : rep.CurrentLiveWinnerId;
                    verdictBanner.text = $"★ WOULD SWITCH: {prev} → {rep.WinnerId}";
                    verdictBanner.style.color = new Color(0.32f, 0.98f, 0.62f);
                    verdictBanner.style.backgroundColor = new Color(0.10f, 0.28f, 0.18f, 0.95f);
                }
                else
                {
                    string cur = string.IsNullOrEmpty(rep.WinnerId) ? "<none>" : rep.WinnerId;
                    verdictBanner.text = $"Winner unchanged: {cur}";
                    verdictBanner.style.color = new Color(0.76f, 0.82f, 0.90f);
                    verdictBanner.style.backgroundColor = new Color(0.14f, 0.16f, 0.20f, 0.9f);
                }

                float maxScore = 1f;
                for (int i = 0; i < rep.Options.Count; i++)
                {
                    if (rep.Options[i].EffectiveScore > maxScore) maxScore = rep.Options[i].EffectiveScore;
                }

                for (int i = 0; i < rep.Options.Count; i++)
                {
                    var opt = rep.Options[i];
                    var row = new VisualElement();
                    row.style.marginBottom = 3;

                    var labelRow = new VisualElement();
                    labelRow.style.flexDirection = FlexDirection.Row;
                    labelRow.style.justifyContent = Justify.SpaceBetween;

                    string tag = opt.IsWinner ? "★ " : "   ";
                    if (opt.OnCooldown) tag = "[CD] ";
                    var nameLbl = new Label($"{tag}{opt.OptionId}");
                    nameLbl.style.fontSize = 10.5f;
                    nameLbl.style.color = opt.IsWinner ? AliveStudioStyle.LiveRunning : new Color(0.82f, 0.86f, 0.92f);
                    if (opt.IsWinner) nameLbl.style.unityFontStyleAndWeight = FontStyle.Bold;
                    labelRow.Add(nameLbl);

                    var valLbl = new Label(opt.EffectiveScore.ToString("0.00", CultureInfo.InvariantCulture));
                    valLbl.style.fontSize = 10.5f;
                    valLbl.style.color = opt.IsWinner ? AliveStudioStyle.LiveRunning : new Color(0.68f, 0.74f, 0.84f);
                    labelRow.Add(valLbl);
                    row.Add(labelRow);

                    var barBg = new VisualElement();
                    barBg.style.height = 4;
                    barBg.style.backgroundColor = new Color(0.14f, 0.16f, 0.20f);
                    barBg.style.borderTopLeftRadius = 2;
                    barBg.style.borderTopRightRadius = 2;
                    barBg.style.borderBottomLeftRadius = 2;
                    barBg.style.borderBottomRightRadius = 2;

                    var barFill = new VisualElement();
                    barFill.style.height = 4;
                    barFill.style.width = Length.Percent(Mathf.Clamp01(opt.EffectiveScore / maxScore) * 100f);
                    barFill.style.backgroundColor = opt.IsWinner ? AliveStudioStyle.LiveRunning : AliveStudioStyle.RoleFlow;
                    barBg.Add(barFill);
                    row.Add(barBg);

                    rankingHost.Add(row);
                }

                if (applyBtn != null)
                {
                    applyBtn.SetEnabled(canApplyParams && paramOverrides.Count > 0);
                }
            }

            // Relevant Facts Scrubber (only referenced facts from What-If + Why Not?)
            var relevantFacts = new List<string>(initialReport.ReferencedFactIds);
            foreach (var f in extraFactIds)
            {
                if (!relevantFacts.Contains(f)) relevantFacts.Add(f);
            }

            var slotById = new Dictionary<string, IFactSlotView>(StringComparer.Ordinal);
            foreach (var slot in whatIfScope.EnumerateSlots(includeAncestors: false))
            {
                slotById[slot.Key.Id] = slot;
            }

            var controlsResetActions = new List<Action>();

            if (relevantFacts.Count > 0)
            {
                var factsHeader = new Label("Hypothetical Facts");
                factsHeader.style.fontSize = 10f;
                factsHeader.style.unityFontStyleAndWeight = FontStyle.Bold;
                factsHeader.style.color = new Color(0.66f, 0.74f, 0.86f);
                factsHeader.style.marginTop = 2;
                factsHeader.style.marginBottom = 3;
                card.Add(factsHeader);

                for (int i = 0; i < relevantFacts.Count; i++)
                {
                    string factId = relevantFacts[i];
                    if (!slotById.TryGetValue(factId, out var slot)) continue;

                    var vType = slot.Key.ValueType;
                    object? origBoxed = slot.GetBoxedValueOrNull();
                    bool origHas = slot.HasValue;

                    if (vType == typeof(float))
                    {
                        float curVal = origHas && origBoxed is float f ? f : 0f;
                        float lo = curVal < 0f ? curVal * 2f : 0f;
                        float hi = curVal > 1f ? Mathf.Max(10f, curVal * 2f) : 1f;
                        var slider = new Slider(factId, lo, hi) { value = curVal, showInputField = true };
                        slider.style.marginBottom = 2;
                        slider.RegisterValueChangedCallback(evt =>
                        {
                            slot.TrySetBoxedValue(evt.newValue);
                            RecomputeAndRenderRanking();
                        });
                        card.Add(slider);
                        controlsResetActions.Add(() =>
                        {
                            if (origHas) slot.TrySetBoxedValue(curVal);
                            else slot.Clear();
                            slider.SetValueWithoutNotify(curVal);
                        });
                    }
                    else if (vType == typeof(bool))
                    {
                        bool curVal = origHas && origBoxed is bool b && b;
                        var toggle = new Toggle(factId) { value = curVal };
                        toggle.style.marginBottom = 2;
                        toggle.RegisterValueChangedCallback(evt =>
                        {
                            slot.TrySetBoxedValue(evt.newValue);
                            RecomputeAndRenderRanking();
                        });
                        card.Add(toggle);
                        controlsResetActions.Add(() =>
                        {
                            if (origHas) slot.TrySetBoxedValue(curVal);
                            else slot.Clear();
                            toggle.SetValueWithoutNotify(curVal);
                        });
                    }
                    else if (vType == typeof(int))
                    {
                        int curVal = origHas && origBoxed is int iv ? iv : 0;
                        int lo = curVal < 0 ? curVal * 2 : 0;
                        int hi = Mathf.Max(10, curVal * 2);
                        var slider = new SliderInt(factId, lo, hi) { value = curVal, showInputField = true };
                        slider.style.marginBottom = 2;
                        slider.RegisterValueChangedCallback(evt =>
                        {
                            slot.TrySetBoxedValue(evt.newValue);
                            RecomputeAndRenderRanking();
                        });
                        card.Add(slider);
                        controlsResetActions.Add(() =>
                        {
                            if (origHas) slot.TrySetBoxedValue(curVal);
                            else slot.Clear();
                            slider.SetValueWithoutNotify(curVal);
                        });
                    }
                }
            }

            // Tunable Option Parameters (Weights & Inertia)
            if (initialReport.TunableParameters.Count > 0)
            {
                var paramFold = new Foldout { text = "Tune Weights & Inertia", value = true };
                paramFold.style.marginTop = 4;

                for (int i = 0; i < initialReport.TunableParameters.Count; i++)
                {
                    var p = initialReport.TunableParameters[i];
                    var slider = new Slider(p.Label, p.MinValue, p.MaxValue)
                    {
                        value = p.DefaultValue,
                        showInputField = true
                    };
                    slider.style.marginBottom = 2;
                    slider.RegisterValueChangedCallback(evt =>
                    {
                        if (Mathf.Approximately(evt.newValue, p.DefaultValue))
                        {
                            paramOverrides.Remove(p.ParameterKey);
                        }
                        else
                        {
                            paramOverrides[p.ParameterKey] = evt.newValue;
                        }

                        RecomputeAndRenderRanking();
                    });
                    paramFold.Add(slider);
                    controlsResetActions.Add(() =>
                    {
                        paramOverrides.Remove(p.ParameterKey);
                        slider.SetValueWithoutNotify(p.DefaultValue);
                    });
                }

                card.Add(paramFold);
            }

            // Action Buttons Row: Reset | Apply Weights to Blueprint
            var actionsRow = new VisualElement();
            actionsRow.style.flexDirection = FlexDirection.Row;
            actionsRow.style.justifyContent = Justify.SpaceBetween;
            actionsRow.style.marginTop = 6;

            var resetBtn = new Button(() =>
            {
                for (int i = 0; i < controlsResetActions.Count; i++) controlsResetActions[i]();
                RecomputeAndRenderRanking();
            })
            {
                text = "Reset What-If"
            };
            resetBtn.AddToClassList("alive-mini-btn");
            actionsRow.Add(resetBtn);

            if (canApplyParams && evaluatorModel != null)
            {
                var targetModel = evaluatorModel;
                applyBtn = new Button(() =>
                {
                    if (_asset == null || paramOverrides.Count == 0) return;
                    Undo.RecordObject(_asset, "Apply What-If Weights");
                    if (AliveGraphContributionRegistry.TryApplyWhatIfParameters(targetModel, paramOverrides, out var summary))
                    {
                        _asset.InvalidateCompiledCache();
                        EditorUtility.SetDirty(_asset);
                        _serializedAsset = new SerializedObject(_asset);
                        SetStatus($"{summary} Click '⚡ Apply Live' to hot-reload onto active agents.", isError: false);
                        RebuildActiveScope();
                    }
                })
                {
                    text = "Apply Weights to Blueprint",
                    tooltip = "Writes your tuned weights/inertia directly into the Blueprint asset (Undo supported)."
                };
                applyBtn.AddToClassList("alive-mini-btn");
                applyBtn.AddToClassList("alive-btn-warn");
                applyBtn.SetEnabled(false);
                actionsRow.Add(applyBtn);
            }

            card.Add(actionsRow);

            // Cleanup detached scope when the inspector panel unmounts
            card.RegisterCallback<DetachFromPanelEvent>(_ => whatIfScope.Dispose());

            RecomputeAndRenderRanking();
            container.Add(card);
        }

        private IActivityInstance? ResolveLiveInstanceForModel(LiveGraphRuntimeSnapshot snapshot, ActivityNodeModel target)
        {
            var direct = snapshot.FindInstance(target.NodeId.Value);
            if (direct != null) return direct;

            if (_asset != null && _asset.RootNode != null &&
                TryFindIncomingPort(_asset.RootNode, target, out var parentModel, out var portLabel))
            {
                string alias = CleanPortLabel(portLabel);
                string parentHint = parentModel.NodeId.Value;
                if (!string.IsNullOrEmpty(alias))
                {
                    var viaAlias = snapshot.FindInstance(alias, parentHint);
                    if (viaAlias != null) return viaAlias;
                }

                return snapshot.FindInstance(target.NodeId.Value, parentHint);
            }

            return null;
        }

        private static bool TryFindIncomingPort(
            ActivityNodeModel root,
            ActivityNodeModel target,
            out ActivityNodeModel parent,
            out string portLabel)
        {
            var visited = new HashSet<ActivityNodeModel>();
            var stack = new Stack<ActivityNodeModel>();
            stack.Push(root);
            var ports = new List<GraphChildPort>(8);

            while (stack.Count > 0)
            {
                var cur = stack.Pop();
                if (!visited.Add(cur)) continue;

                ports.Clear();
                AliveGraphContributionRegistry.GetPortAdapter(cur).CollectChildPorts(cur, ports);
                for (int i = 0; i < ports.Count; i++)
                {
                    if (ReferenceEquals(ports[i].Child, target))
                    {
                        parent = cur;
                        portLabel = ports[i].PortLabel;
                        return true;
                    }

                    if (ports[i].Child != null) stack.Push(ports[i].Child);
                }
            }

            parent = null!;
            portLabel = string.Empty;
            return false;
        }

        private static string CleanPortLabel(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            if (raw.StartsWith("opt:", StringComparison.OrdinalIgnoreCase)) return raw.Substring(4).Trim();
            if (raw.StartsWith("state:", StringComparison.OrdinalIgnoreCase)) return raw.Substring(6).Trim();
            return raw.Trim();
        }

        private static ActivityNodeModel? FindModelByNodeId(ActivityNodeModel root, string nodeId)
        {
            if (string.IsNullOrEmpty(nodeId)) return null;
            var visited = new HashSet<ActivityNodeModel>();
            var stack = new Stack<ActivityNodeModel>();
            stack.Push(root);
            var ports = new List<GraphChildPort>(8);

            while (stack.Count > 0)
            {
                var cur = stack.Pop();
                if (!visited.Add(cur)) continue;
                if (string.Equals(cur.NodeId.Value, nodeId, StringComparison.Ordinal))
                {
                    return cur;
                }

                ports.Clear();
                AliveGraphContributionRegistry.GetPortAdapter(cur).CollectChildPorts(cur, ports);
                for (int i = 0; i < ports.Count; i++)
                {
                    if (ports[i].Child != null) stack.Push(ports[i].Child);
                }
            }

            return null;
        }
    }
}
