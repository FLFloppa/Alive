#nullable enable
using Alive.Editor.Graph;
using Alive.Unity;
using Alive.Unity.Editor;

namespace Alive.Unity.Authoring.Editor
{
    /// <summary>
    /// Concise 1-line designer parameter summaries rendered directly on compact graph node cards
    /// (auto-discovered via TypeCache with zero coupling from Alive.Editor.Graph).
    /// </summary>
    public sealed class AuthoringNodeSummaryProvider : IAliveNodeSummaryProvider
    {
        public bool CanSummarize(ActivityNodeModel node) =>
            node is FsmNodeModel or UtilitySelectorNodeModel or BtSelectorNodeModel or BtSequenceNodeModel or
            GoapNodeModel or LayeredStackNodeModel or AcquireTokenNodeModel or UseSmartObjectNodeModel or
            VisionSensorNodeModel or SpatialQueryNodeModel or MoveToFactNodeModel or PatrolAroundHomeNodeModel or
            FleeFromFactNodeModel or LookAtFactNodeModel or StopMovementNodeModel or
            SetBoolFactNodeModel or SetFloatFactNodeModel or SetStringFactNodeModel or
            SendIntSignalNodeModel or WaitIntSignalNodeModel or
            GuardNodeModel or CooldownNodeModel or TimeoutNodeModel or RepeatCountNodeModel or BtGuardNodeModel or
            PlayAnimatorTriggerNodeModel or PlayAudioClipNodeModel;

        public string GetSummary(ActivityNodeModel node)
        {
            static string K(AliveKeyRefBase? r) => AliveStudioStyle.ShortKeyLabel(r);

            return node switch
            {
                FsmNodeModel fsm => $"{fsm.States.Count} states · {fsm.Transitions.Count} arrows",
                UtilitySelectorNodeModel util => $"{util.Options.Count} options",
                BtSelectorNodeModel btSel => $"{btSel.Children.Count} branches (OR)",
                BtSequenceNodeModel btSeq => $"{btSeq.Children.Count} steps (AND)",
                GoapNodeModel goap => $"{goap.goals.Count} goals · {goap.actions.Count} actions",
                LayeredStackNodeModel stack => $"{stack.Layers.Count} priority layers",
                AcquireTokenNodeModel tok => $"⚿ {K(tok.Token)}",
                UseSmartObjectNodeModel smart => $"★ {K(smart.SmartTag)}",
                VisionSensorNodeModel vis => $"◉ {vis.viewRadius:0.#}m · {vis.fovDegrees:0}° → {K(vis.hasTargetFact)}",
                SpatialQueryNodeModel eqs => eqs.GetEditorSummary(),
                MoveToFactNodeModel mov => $"→ {K(mov.destinationFact)} ({mov.speed:0.#} m/s)",
                PatrolAroundHomeNodeModel pat => $"↻ r={pat.patrolRadius:0.#}m · {pat.speed:0.#} m/s",
                FleeFromFactNodeModel flee => $"↗ Away {K(flee.threatPositionFact)} ({flee.fleeDistance:0.#}m)",
                LookAtFactNodeModel look => $"◎ {K(look.targetPositionFact)}",
                StopMovementNodeModel => "■ Halt locomotion",
                SetBoolFactNodeModel sb => $"{K(sb.targetFact)} = {(sb.value ? "true" : "false")}",
                SetFloatFactNodeModel sf => sf.continuousPerSecond
                    ? $"{K(sf.targetFact)} {(sf.value >= 0 ? "+" : "")}{sf.value:0.###}/s"
                    : (sf.addAsDelta ? $"{K(sf.targetFact)} {(sf.value >= 0 ? "+" : "")}{sf.value:0.##}" : $"{K(sf.targetFact)} = {sf.value:0.##}"),
                SetStringFactNodeModel ss => $"{K(ss.targetFact)} = \"{ss.value}\"",
                SendIntSignalNodeModel sig => $"⚡ {K(sig.signal)} ({sig.payloadValue})",
                WaitIntSignalNodeModel wsig => $"⏳ {K(wsig.signal)}",
                GuardNodeModel gd => gd.condition != null ? $"⚑ {gd.condition.GetSummary()}" : "⚑ Conditional Guard",
                BtGuardNodeModel btg => btg.GetEditorSummary(),
                CooldownNodeModel cd => $"⏱ Cooldown {cd.CooldownSeconds:0.#}s",
                TimeoutNodeModel to => $"⏱ Timeout {to.TimeoutSeconds:0.#}s",
                RepeatCountNodeModel rep => $"↻ ×{rep.Count}",
                PlayAnimatorTriggerNodeModel anim => $"▶ Anim \"{anim.triggerName}\"",
                PlayAudioClipNodeModel sfx => sfx.clip != null ? $"♪ {sfx.clip.name}" : "♪ <No Clip>",
                _ => string.Empty
            };
        }
    }
}
