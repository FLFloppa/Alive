#nullable enable
using System.Collections.Generic;
using System.Linq;
using Alive.BehaviorTree;
using Alive.Composition;
using Alive.Core;
using Alive.FSM;
using Alive.Utility;
using NUnit.Framework;

namespace Alive.Tests
{
    public sealed class WhyNotAndWhatIfTests
    {
        private static readonly FactKey<float> ThreatKey = new FactKey<float>("combat.threat");
        private static readonly FactKey<float> HealthNeedKey = new FactKey<float>("survival.heal_need");
        private static readonly FactKey<bool> EnemyVisibleKey = new FactKey<bool>("perception.enemy_visible");
        private static readonly FactKey<bool> LowAmmoKey = new FactKey<bool>("combat.low_ammo");

        [Test]
        public void UtilitySelector_ExplainWhyNot_ReportsScoreDelta_MinCommit_AndCooldown()
        {
            var attackAct = AliveCompose.Action("attack_act", _ => ActivityStatus.Running, _ => ActivityStatus.Running);
            var healAct = AliveCompose.Action("heal_act", _ => ActivityStatus.Running, _ => ActivityStatus.Running);

            var root = UtilityAI.Selector("combat_util")
                .Option("Attack", attackAct, UtilityAI.FactFloat(ThreatKey), weight: 1.0f, inertiaBonus: 0.10f, minCommitSeconds: 2.0, cooldownSeconds: 0.0)
                .Option("Heal", healAct, UtilityAI.FactFloat(HealthNeedKey), weight: 1.0f, inertiaBonus: 0.0f, minCommitSeconds: 0.0, cooldownSeconds: 5.0)
                .Build();

            using var runtime = AgentRuntime.Create(new AgentBuildOptions(root).WithAgentId(new AgentId("guard_1")));
            var scope = (KnowledgeScope)runtime.Knowledge;
            scope.Set(ThreatKey, 0.80f);
            scope.Set(HealthNeedKey, 0.50f);

            runtime.Step(new SimulationTime(0.0, 0.1f, 0));

            var healPath = NodePath.Root("combat_util").Append("Heal");
            var reasons = runtime.ExplainWhyNot(healPath);

            Assert.That(reasons.Any(r => r.Category == WhyNotCategory.MinCommitLock), Is.True, "Should report active MinCommit lock at t=0.");
            var scoreLoss = reasons.FirstOrDefault(r => r.Category == WhyNotCategory.ScoreLost);
            Assert.That(scoreLoss, Is.Not.Null, "Should explain ScoreLost vs Attack.");
            Assert.That(scoreLoss!.RelatedFactId, Is.EqualTo(HealthNeedKey.Id));
            // Attack has 0.80 + 0.10 inertia = 0.90 vs Heal 0.50 -> delta ~ 0.40
            Assert.That(scoreLoss.DeltaToWin, Is.Not.Null);
            Assert.That(scoreLoss.DeltaToWin!.Value, Is.EqualTo(0.40f).Within(0.02f));

            // Advance past MinCommit, switch to Heal, then switch back to Attack so Heal enters cooldown
            scope.Set(HealthNeedKey, 0.99f);
            runtime.Step(new SimulationTime(3.0, 0.1f, 1));
            scope.Set(HealthNeedKey, 0.10f);
            runtime.Step(new SimulationTime(3.5, 0.1f, 2));

            var cdReasons = runtime.ExplainWhyNot(healPath);
            Assert.That(cdReasons.Any(r => r.Category == WhyNotCategory.Cooldown), Is.True, "Heal should be reported as on cooldown.");
        }

        [Test]
        public void UtilitySelector_WhatIfScrubber_EvaluatesCounterfactualWithoutMutatingLiveAgent()
        {
            var attackAct = AliveCompose.Action("attack_act", _ => ActivityStatus.Running, _ => ActivityStatus.Running);
            var healAct = AliveCompose.Action("heal_act", _ => ActivityStatus.Running, _ => ActivityStatus.Running);

            var root = UtilityAI.Selector("combat_util")
                .Option("Attack", attackAct, UtilityAI.FactFloat(ThreatKey), weight: 1.0f, inertiaBonus: 0.10f)
                .Option("Heal", healAct, UtilityAI.FactFloat(HealthNeedKey), weight: 1.0f)
                .Build();

            using var runtime = AgentRuntime.Create(new AgentBuildOptions(root).WithAgentId(new AgentId("guard_2")));
            var liveScope = (KnowledgeScope)runtime.Knowledge;
            liveScope.Set(ThreatKey, 0.70f);
            liveScope.Set(HealthNeedKey, 0.40f);
            runtime.Step(new SimulationTime(1.0, 0.1f, 0));

            var healPath = NodePath.Root("combat_util").Append("Heal");
            var evaluator = runtime.FindNearestWhatIfEvaluator(healPath, out var owner);
            Assert.That(evaluator, Is.Not.Null);
            Assert.That(owner!.Path.LocalId.Value, Is.EqualTo("combat_util"));

            using var detached = liveScope.CreateDetachedSnapshotCopy();
            // 1. Baseline counterfactual matches live winner ("Attack")
            var baseReport = evaluator!.EvaluateWhatIf(detached, runtime.LastStepElapsedSeconds);
            Assert.That(baseReport.WinnerId, Is.EqualTo("Attack"));
            Assert.That(baseReport.ReferencedFactIds, Contains.Item(ThreatKey.Id));
            Assert.That(baseReport.ReferencedFactIds, Contains.Item(HealthNeedKey.Id));

            // 2. Scrubbing fact on detached clone flips winner to "Heal" without touching liveScope
            detached.Set(HealthNeedKey, 0.95f);
            var factFlipReport = evaluator.EvaluateWhatIf(detached, runtime.LastStepElapsedSeconds);
            Assert.That(factFlipReport.WinnerId, Is.EqualTo("Heal"));
            Assert.That(liveScope.TryGet(HealthNeedKey, out float liveVal) && liveVal == 0.40f, Is.True, "Live scope must stay untouched.");

            // 3. Reset detached fact and override weight:Heal = 2.5f -> also flips winner to "Heal"
            detached.Set(HealthNeedKey, 0.40f);
            var weightOverrides = new Dictionary<string, float> { ["weight:Heal"] = 2.5f };
            var weightFlipReport = evaluator.EvaluateWhatIf(detached, runtime.LastStepElapsedSeconds, weightOverrides);
            Assert.That(weightFlipReport.WinnerId, Is.EqualTo("Heal"));
        }

        [Test]
        public void BehaviorTree_ExplainWhyNot_ReportsHigherPriorityAndFailedCondition()
        {
            var urgentAct = AliveCompose.Action("reload_act", _ => ActivityStatus.Running, _ => ActivityStatus.Running);
            var patrolAct = AliveCompose.Action("patrol_act", _ => ActivityStatus.Running, _ => ActivityStatus.Running);
            var idleAct = AliveCompose.Action("idle_act", _ => ActivityStatus.Running, _ => ActivityStatus.Running);

            var root = Bt.Selector(
                "bt_root",
                Bt.Guard("need_reload_guard", LowAmmoKey, v => v, urgentAct),
                patrolAct,
                idleAct);

            using var runtime = AgentRuntime.Create(new AgentBuildOptions(root).WithAgentId(new AgentId("bt_guard")));
            ((KnowledgeScope)runtime.Knowledge).Set(LowAmmoKey, false);
            runtime.Step(new SimulationTime(0.0, 0.1f, 0));

            // Why did reload not run? Condition on combat.low_ammo is FALSE
            var reloadPath = NodePath.Root("bt_root").Append("need_reload_guard").Append("reload_act");
            var reloadReasons = runtime.ExplainWhyNot(reloadPath);
            Assert.That(reloadReasons.Any(r => r.Category == WhyNotCategory.ConditionFalse && r.RelatedFactId == LowAmmoKey.Id), Is.True);

            // Why did idle not run? Blocked by higher-priority patrol_act
            var idlePath = NodePath.Root("bt_root").Append("idle_act");
            var idleReasons = runtime.ExplainWhyNot(idlePath);
            Assert.That(idleReasons.Any(r => r.Category == WhyNotCategory.HigherPrioritySibling), Is.True);
        }

        [Test]
        public void StateMachine_ExplainWhyNot_ReportsUntriggeredTransitionAndMissingDirectEdge()
        {
            var patrolAct = AliveCompose.Action("patrol_act", _ => ActivityStatus.Running, _ => ActivityStatus.Running);
            var combatAct = AliveCompose.Action("combat_act", _ => ActivityStatus.Running, _ => ActivityStatus.Running);
            var fleeAct = AliveCompose.Action("flee_act", _ => ActivityStatus.Running, _ => ActivityStatus.Running);

            var fsm = Fsm.Machine("guard_fsm", "Patrol")
                .State("Patrol", patrolAct)
                .State("Combat", combatAct)
                .State("Flee", fleeAct)
                .Transition("Patrol", "Combat", Fsm.WhenFactTrue(EnemyVisibleKey))
                .Transition("Combat", "Flee", Fsm.WhenFactTrue(LowAmmoKey))
                .Build();

            using var runtime = AgentRuntime.Create(new AgentBuildOptions(fsm).WithAgentId(new AgentId("fsm_guard")));
            ((KnowledgeScope)runtime.Knowledge).Set(EnemyVisibleKey, false);
            runtime.Step(new SimulationTime(0.0, 0.1f, 0));

            // Patrol -> Combat has a transition whose fact is false
            var combatPath = NodePath.Root("guard_fsm").Append("Combat");
            var combatReasons = runtime.ExplainWhyNot(combatPath);
            Assert.That(combatReasons.Any(r => r.Category == WhyNotCategory.TransitionNotTriggered && r.RelatedFactId == EnemyVisibleKey.Id), Is.True);

            // Patrol -> Flee has no direct transition
            var fleePath = NodePath.Root("guard_fsm").Append("Flee");
            var fleeReasons = runtime.ExplainWhyNot(fleePath);
            Assert.That(fleeReasons.Any(r => r.Category == WhyNotCategory.StateNotActive), Is.True);
        }
    }
}
