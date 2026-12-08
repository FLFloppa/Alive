#nullable enable
using System;
using System.Linq;
using Alive.Core;
using Alive.Simulation;
using NUnit.Framework;

namespace Alive.Tests
{
    public sealed class PuppeteerSynthesizerTests
    {
        [Test]
        public void UtilityCurveSynthesizer_FitsCurves_DiscardsNoise_AndAchievesHighReplayAccuracy()
        {
            var features = new[]
            {
                new FeatureDescriptor("combat.threat", "Threat", 0f, 1f),
                new FeatureDescriptor("survival.health", "Health", 0f, 1f),
                new FeatureDescriptor("ambient.noise", "Random Noise", 0f, 1f)
            };

            var track = new DemonstrationTrack(features);
            var rng = new DeterministicRandom(777);
            double t = 0.0;

            for (int i = 0; i < 400; i++)
            {
                float threat = (MathF.Sin(i * 0.08f) + 1f) * 0.5f;
                float health = (MathF.Cos(i * 0.05f) + 1f) * 0.5f;
                float noise = rng.NextFloat();

                string action = health < 0.30f ? "Heal" : (threat > 0.55f ? "Attack" : "Patrol");
                track.RecordSample(t, new[] { threat, health, noise }, action);
                t += 0.1;
            }

            var synth = new UtilityCurveSynthesizer().Synthesize(track);

            Assert.That(synth.Options.Count, Is.EqualTo(3));
            Assert.That(synth.DiscardedNoiseFeatures, Contains.Item("Random Noise"), "Irrelevant noise feature must be filtered out.");
            Assert.That(synth.ReplayAccuracy, Is.GreaterThanOrEqualTo(90.0), $"Expected >=90% replay accuracy, got {synth.ReplayAccuracy:0.1}%.");

            var healOpt = synth.Options.First(o => o.ActionId == "Heal");
            Assert.That(healOpt.InertiaBonus, Is.GreaterThan(0f));
            var healHealthCurve = healOpt.Considerations.First(c => c.Feature.FactId == "survival.health");
            Assert.That(healHealthCurve.CurvePoints[0].Y, Is.GreaterThan(healHealthCurve.CurvePoints[healHealthCurve.CurvePoints.Length - 1].Y),
                "Heal score should be highest when Health is low.");
        }

        [Test]
        public void FsmThresholdSynthesizer_ExtractsCleanThresholds_AndReplaysTransitionsAccurately()
        {
            var features = new[]
            {
                new FeatureDescriptor("combat.threat", "Threat", 0f, 1f),
                new FeatureDescriptor("survival.health", "Health", 0f, 1f)
            };

            var track = new DemonstrationTrack(features);
            double t = 0.0;
            string state = "Patrol";

            // Deterministic state trajectory: Patrol -> Combat (threat >= 0.65) -> Flee (health <= 0.25) -> Patrol (threat <= 0.20)
            for (int cycle = 0; cycle < 4; cycle++)
            {
                for (int step = 0; step < 60; step++)
                {
                    float threat, health;
                    if (step < 20)
                    {
                        threat = 0.1f + (step / 20f) * 0.45f; // 0.1 -> 0.55
                        health = 0.9f;
                    }
                    else if (step < 40)
                    {
                        threat = 0.80f;
                        health = 0.85f - ((step - 20) / 20f) * 0.50f; // 0.85 -> 0.35
                    }
                    else if (step < 50)
                    {
                        threat = 0.75f;
                        health = 0.15f;
                    }
                    else
                    {
                        threat = 0.10f;
                        health = 0.80f;
                    }

                    if (state == "Patrol" && threat >= 0.65f) state = "Combat";
                    else if (state == "Combat" && health <= 0.25f) state = "Flee";
                    else if (state == "Flee" && threat <= 0.20f) state = "Patrol";

                    track.RecordSample(t, new[] { threat, health }, state);
                    t += 0.1;
                }
            }

            var synth = new FsmThresholdSynthesizer().Synthesize(track);

            Assert.That(synth.InitialStateId, Is.EqualTo("Patrol"));
            Assert.That(synth.Transitions.Count, Is.EqualTo(3));
            Assert.That(synth.ReplayAccuracy, Is.GreaterThanOrEqualTo(95.0), $"Expected >=95% FSM replay fit, got {synth.ReplayAccuracy:0.1}%.");

            var patrolToCombat = synth.Transitions.First(tr => tr.FromState == "Patrol" && tr.ToState == "Combat");
            Assert.That(patrolToCombat.Feature.FactId, Is.EqualTo("combat.threat"));
            Assert.That(patrolToCombat.RuleKind, Is.EqualTo(ThresholdRuleKind.GreaterOrEqual));

            var combatToFlee = synth.Transitions.First(tr => tr.FromState == "Combat" && tr.ToState == "Flee");
            Assert.That(combatToFlee.Feature.FactId, Is.EqualTo("survival.health"));
            Assert.That(combatToFlee.RuleKind, Is.EqualTo(ThresholdRuleKind.LessOrEqual));
        }
    }
}
