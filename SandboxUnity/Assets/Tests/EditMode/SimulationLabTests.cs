#nullable enable
using System.Linq;
using Alive.Composition;
using Alive.Core;
using Alive.Simulation;
using Alive.Utility;
using NUnit.Framework;

namespace Alive.Tests
{
    public sealed class SimulationLabTests
    {
        private static readonly FactKey<float> ThreatKey = new FactKey<float>("sim.threat");
        private static readonly FactKey<float> FatigueKey = new FactKey<float>("sim.fatigue");

        [Test]
        public void HeadlessSimulationRunner_DetectsDeadBranch_InUnreachableOption()
        {
            var attackAct = AliveCompose.Action("attack_act", _ => ActivityStatus.Running, _ => ActivityStatus.Running);
            var deadAct = AliveCompose.Action("dead_act", _ => ActivityStatus.Running, _ => ActivityStatus.Running);

            var root = UtilityAI.Selector("sim_util_root")
                .Option("Attack", attackAct, UtilityAI.Constant(0.8f), weight: 1.0f)
                .Option("UnreachableBranch", deadAct, UtilityAI.Constant(0.05f), weight: 1.0f)
                .Build();

            var report = HeadlessSimulationRunner.Run(
                root,
                new SimulationConfig
                {
                    TrialCount = 5,
                    TrialDurationSeconds = 30.0,
                    StepDeltaSeconds = 0.1f
                });

            Assert.That(report.DeadBranchCount, Is.GreaterThanOrEqualTo(1));
            Assert.That(report.Alerts.Any(a => a.Kind == SimulationAlertKind.DeadBranch && a.NodePath.LocalId.Value == "UnreachableBranch"), Is.True);

            var attackStats = report.FindByLocalId("Attack");
            Assert.That(attackStats, Is.Not.Null);
            Assert.That(attackStats!.ActiveRatio, Is.GreaterThan(0.95));
        }

        [Test]
        public void HeadlessSimulationRunner_DetectsOscillation_AndVerifiesHysteresisFix()
        {
            var optA = AliveCompose.Action("opt_a", _ => ActivityStatus.Running, _ => ActivityStatus.Running);
            var optB = AliveCompose.Action("opt_b", _ => ActivityStatus.Running, _ => ActivityStatus.Running);

            // Without inertia or MinCommit, noisy equal-baseline considerations oscillate rapidly!
            var thrashingRoot = UtilityAI.Selector("thrash_selector")
                .Option("OptionA", optA, UtilityAI.FactFloat(ThreatKey), weight: 1.0f, inertiaBonus: 0.0f)
                .Option("OptionB", optB, UtilityAI.FactFloat(FatigueKey), weight: 1.0f, inertiaBonus: 0.0f)
                .Build();

            var fuzzer = new CompositeSimulationFuzzer(
                new RandomWalkFloatFactFuzzer(ThreatKey, min: 0.45f, max: 0.55f, maxStepDelta: 0.09f, changeIntervalSeconds: 0.1),
                new RandomWalkFloatFactFuzzer(FatigueKey, min: 0.45f, max: 0.55f, maxStepDelta: 0.09f, changeIntervalSeconds: 0.1));

            var cfg = new SimulationConfig
            {
                TrialCount = 4,
                TrialDurationSeconds = 30.0,
                StepDeltaSeconds = 0.1f,
                OscillationThresholdSwitchesPerMinute = 20.0
            };

            var badReport = HeadlessSimulationRunner.Run(thrashingRoot, cfg, fuzzer);
            Assert.That(badReport.OscillationCount, Is.GreaterThanOrEqualTo(1), "Expected thrashing alert without inertia/hysteresis.");
            Assert.That(badReport.Alerts.Any(a => a.Kind == SimulationAlertKind.Oscillation && a.NodePath.LocalId.Value == "thrash_selector"), Is.True);

            // Adding InertiaBonus = 0.25 eliminates the oscillation completely!
            var stabilizedRoot = UtilityAI.Selector("stable_selector")
                .Option("OptionA", optA, UtilityAI.FactFloat(ThreatKey), weight: 1.0f, inertiaBonus: 0.25f)
                .Option("OptionB", optB, UtilityAI.FactFloat(FatigueKey), weight: 1.0f, inertiaBonus: 0.25f)
                .Build();

            var fixedReport = HeadlessSimulationRunner.Run(stabilizedRoot, cfg, fuzzer);
            Assert.That(fixedReport.OscillationCount, Is.EqualTo(0), "InertiaBonus should eliminate oscillation.");
        }

        [Test]
        public void HeadlessSimulationRunner_RunsTenSimulatedMinutesRapidly()
        {
            var actA = AliveCompose.Action("a", _ => ActivityStatus.Running, _ => ActivityStatus.Running);
            var actB = AliveCompose.Action("b", _ => ActivityStatus.Running, _ => ActivityStatus.Running);

            var root = UtilityAI.Selector("perf_root")
                .Option("A", actA, UtilityAI.FactFloat(ThreatKey), inertiaBonus: 0.15f)
                .Option("B", actB, UtilityAI.FactFloat(FatigueKey), inertiaBonus: 0.15f)
                .Build();

            var fuzzer = new CompositeSimulationFuzzer(
                new SweepFloatFactFuzzer(ThreatKey, 0f, 1f, periodSeconds: 10.0),
                new SweepFloatFactFuzzer(FatigueKey, 0f, 1f, periodSeconds: 13.0));

            var report = HeadlessSimulationRunner.Run(
                root,
                new SimulationConfig
                {
                    TrialCount = 10,
                    TrialDurationSeconds = 60.0, // 10 simulated minutes = 6,000 ticks
                    StepDeltaSeconds = 0.1f
                },
                fuzzer);

            Assert.That(report.TotalSimulatedSeconds, Is.EqualTo(600.0).Within(1.0));
            Assert.That(report.TotalTicks, Is.EqualTo(6000));
            Assert.That(report.DeadBranchCount, Is.EqualTo(0));
            Assert.That(report.CoveragePercent, Is.EqualTo(100.0).Within(0.1));
            Assert.That(report.WallClockMilliseconds, Is.LessThan(2000.0), "10 simulated minutes should run in well under 2 seconds.");
        }
    }
}
