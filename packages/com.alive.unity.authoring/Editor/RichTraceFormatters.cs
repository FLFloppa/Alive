#nullable enable
using System.Text;
using Alive.BehaviorTree;
using Alive.Coordination;
using Alive.Core;
using Alive.FSM;
using Alive.GOAP;
using Alive.Perception;
using Alive.SmartObjects;
using Alive.SpatialQuery;
using Alive.Unity.Editor;
using Alive.Utility;
using UnityEngine;

namespace Alive.Unity.Authoring.Editor
{
    /// <summary>
    /// Rich Utility AI trace formatter auto-discovered by AliveTraceFormatterRegistry via TypeCache.
    /// Renders an AAA score breakdown with ASCII progress bars per option and consideration.
    /// </summary>
    public sealed class UtilityRichTraceFormatter : IAliveRichTraceFormatter
    {
        public bool CanFormat(ITracePayload payload) => payload is UtilityEvaluationTracePayload;

        public string Format(ITracePayload payload)
        {
            var u = (UtilityEvaluationTracePayload)payload;
            return $"utility.switch: {u.PreviousOptionId} -> {u.SelectedOptionId} ({u.Options.Count} options)";
        }

        public string FormatDetail(ITracePayload payload)
        {
            var u = (UtilityEvaluationTracePayload)payload;
            var sb = new StringBuilder();
            sb.AppendLine($"Decision: {u.PreviousOptionId}  ==>  {u.SelectedOptionId}");
            sb.AppendLine();

            for (int i = 0; i < u.Options.Count; i++)
            {
                var opt = u.Options[i];
                bool winner = opt.OptionId == u.SelectedOptionId;
                string mark = winner ? "★ " : "  ";
                string cd = opt.OnCooldown ? " [COOLDOWN]" : string.Empty;
                sb.AppendLine($"{mark}{opt.OptionId,-16} {RenderBar(opt.EffectiveScore)} eff={opt.EffectiveScore:F2} (raw={opt.RawScore:F2}){cd}");

                if (opt.Considerations != null)
                {
                    for (int c = 0; c < opt.Considerations.Count; c++)
                    {
                        var con = opt.Considerations[c];
                        sb.AppendLine($"      • {con.Name,-14} {RenderBar(con.Score, 8)} {con.Score:F2}");
                    }
                }
            }

            return sb.ToString();
        }

        private static string RenderBar(float score, int width = 12)
        {
            int filled = Mathf.Clamp(Mathf.RoundToInt(Mathf.Clamp01(score) * width), 0, width);
            return "[" + new string('█', filled) + new string('░', width - filled) + "]";
        }
    }

    public sealed class FsmRichTraceFormatter : IAliveRichTraceFormatter
    {
        public bool CanFormat(ITracePayload payload) => payload is FsmTransitionTracePayload;

        public string Format(ITracePayload payload)
        {
            var f = (FsmTransitionTracePayload)payload;
            return $"fsm: {f.FromState.Value} -> {f.ToState.Value} [{f.Trigger}] ({f.InterruptMode})";
        }

        public string FormatDetail(ITracePayload payload)
        {
            var f = (FsmTransitionTracePayload)payload;
            return $"State Transition:\n  From:      {f.FromState.Value}\n  To:        {f.ToState.Value}\n  Trigger:   {f.Trigger}\n  Interrupt: {f.InterruptMode}";
        }
    }

    public sealed class BtRichTraceFormatter : IAliveTraceFormatter
    {
        public bool CanFormat(ITracePayload payload) => payload is BtTracePayload;
        public string Format(ITracePayload payload)
        {
            var b = (BtTracePayload)payload;
            return $"{b.EventKind} | {b.Detail}";
        }
    }

    public sealed class GoapRichTraceFormatter : IAliveRichTraceFormatter
    {
        public bool CanFormat(ITracePayload payload) => payload is GoapTracePayload;

        public string Format(ITracePayload payload)
        {
            var g = (GoapTracePayload)payload;
            return $"{g.EventKind} | goal={g.GoalName} | {g.Detail}";
        }

        public string FormatDetail(ITracePayload payload)
        {
            var g = (GoapTracePayload)payload;
            return $"GOAP Event: {g.EventKind}\n  Goal:   {g.GoalName}\n  Detail: {g.Detail}";
        }
    }

    public sealed class SpatialQueryRichTraceFormatter : IAliveRichTraceFormatter
    {
        public bool CanFormat(ITracePayload payload) => payload is SpatialQueryTracePayload;

        public string Format(ITracePayload payload)
        {
            var s = (SpatialQueryTracePayload)payload;
            return $"spatial.eqs | passed={s.PassedCount}/{s.GeneratedCount} | best={s.BestScore:F2} | ticks={s.TicksSpent}";
        }

        public string FormatDetail(ITracePayload payload)
        {
            var s = (SpatialQueryTracePayload)payload;
            return $"Spatial Query (EQS) Completed:\n  Generated:  {s.GeneratedCount}\n  Passed:     {s.PassedCount}\n  Best Score: {s.BestScore:F3}\n  Ticks Used: {s.TicksSpent}";
        }
    }

    public sealed class PerceptionRichTraceFormatter : IAliveTraceFormatter
    {
        public bool CanFormat(ITracePayload payload) => payload is PerceptionTracePayload;
        public string Format(ITracePayload payload)
        {
            var p = (PerceptionTracePayload)payload;
            return $"{p.EventKind} | entity={p.EntityId.Value} via {p.StimulusKind.Value} (conf={p.Confidence:F2})";
        }
    }

    public sealed class CoordinationRichTraceFormatter : IAliveTraceFormatter
    {
        public bool CanFormat(ITracePayload payload) => payload is TokenTracePayload;
        public string Format(ITracePayload payload)
        {
            var t = (TokenTracePayload)payload;
            return $"{t.EventKind} | token={t.TokenKey.Value} ({t.Detail})";
        }
    }

    public sealed class SmartObjectRichTraceFormatter : IAliveTraceFormatter
    {
        public bool CanFormat(ITracePayload payload) => payload is SmartObjectTracePayload;
        public string Format(ITracePayload payload)
        {
            var s = (SmartObjectTracePayload)payload;
            return $"{s.EventKind} | tag={s.Tag.Value} slot={s.SlotId} ({s.Detail})";
        }
    }
}
