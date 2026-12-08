#nullable enable
using Alive.Core;
using Alive.Perception;
using NUnit.Framework;

namespace Alive.Integration.Tests
{
    public sealed class BeliefSystemTests
    {
        private static readonly FactKey<(float X, float Z)> PlayerPos = new FactKey<(float X, float Z)>("world.player_pos");

        [Test]
        public void BeliefStore_ObserveAndDecay_ReducesConfidenceAndExpires()
        {
            var store = new BeliefStore(
                new AgentId("guard_1"),
                new LinearBeliefDecayPolicy(decayPerSecond: 0.1f, minActiveConfidence: 0.05f, maxAgeSeconds: 10.0, hopDecayPenaltyMultiplier: 0.25f));

            Assert.IsTrue(store.Observe(PlayerPos, (10f, 5f), confidence: 1.0f, nowSeconds: 1.0));
            Assert.IsTrue(store.TryGet(PlayerPos, out var b0));
            Assert.AreEqual(1.0f, b0.Confidence, 0.001f);
            Assert.AreEqual(BeliefSource.DirectObservation, b0.Source);
            Assert.AreEqual(0, b0.Hops);

            store.AdvanceDecay(nowSeconds: 4.0);
            Assert.IsTrue(store.TryGet(PlayerPos, out var b1));
            Assert.AreEqual(0.7f, b1.Confidence, 0.01f);

            store.AdvanceDecay(nowSeconds: 12.0);
            Assert.IsFalse(store.TryGet(PlayerPos, out _));
        }

        [Test]
        public void BeliefPropagationHub_SpreadsGossipWithHopDecay_RespectsRadiusAndFaction()
        {
            var hub = new BeliefPropagationHub();
            var guardA = new BeliefStore(new AgentId("guard_a"));
            var guardB = new BeliefStore(new AgentId("guard_b"));
            var guardFar = new BeliefStore(new AgentId("guard_far"));
            var bandit = new BeliefStore(new AgentId("bandit_1"));

            hub.Register(guardA.OwnerId, guardA, () => (0f, 0f, 0f), "guards");
            hub.Register(guardB.OwnerId, guardB, () => (6f, 0f, 0f), "guards");
            hub.Register(guardFar.OwnerId, guardFar, () => (40f, 0f, 0f), "guards");
            hub.Register(bandit.OwnerId, bandit, () => (3f, 0f, 0f), "bandits");

            int events = 0;
            hub.BeliefPropagated += _ => events++;

            guardA.Observe(PlayerPos, (12f, -4f), confidence: 1.0f, nowSeconds: 5.0);
            int shared = hub.PropagateFrom(guardA.OwnerId, nowSeconds: 5.2, radius: 10f, confidenceRetention: 0.75f, maxHops: 2);

            Assert.AreEqual(1, shared);
            Assert.AreEqual(1, events);
            Assert.IsTrue(guardB.TryGet(PlayerPos, out var bB));
            Assert.AreEqual((12f, -4f), bB.Value);
            Assert.AreEqual(0.75f, bB.Confidence, 0.01f);
            Assert.AreEqual(1, bB.Hops);
            Assert.AreEqual(BeliefSource.Shared, bB.Source);
            Assert.AreEqual(guardA.OwnerId, bB.OriginAgent);

            Assert.IsFalse(guardFar.TryGet(PlayerPos, out _));
            Assert.IsFalse(bandit.TryGet(PlayerPos, out _));
        }

        [Test]
        public void BeliefRefutation_TombstonesStaleRumor_AndAllowsNewerObservation()
        {
            var hub = new BeliefPropagationHub();
            var scout = new BeliefStore(new AgentId("scout"));
            var guard = new BeliefStore(new AgentId("guard"));

            hub.Register(scout.OwnerId, scout, () => (0f, 0f, 0f), "guards");
            hub.Register(guard.OwnerId, guard, () => (4f, 0f, 0f), "guards");

            // 1. Scout spots player at t=10 and shares with Guard
            scout.Observe(PlayerPos, (20f, 0f), 1.0f, nowSeconds: 10.0);
            hub.PropagateFrom(scout.OwnerId, nowSeconds: 10.2, radius: 10f);
            Assert.IsTrue(guard.TryGet(PlayerPos, out var heard) && heard.IsActive);

            // 2. Player slips away; Guard arrives at (20, 0) at t=14, sees nobody, and refutes it!
            Assert.IsTrue(guard.Refute(PlayerPos, nowSeconds: 14.0));
            Assert.IsTrue(guard.TryGet(PlayerPos, out var refuted) && refuted.IsRefuted && !refuted.IsActive);

            // 3. Scout tries to re-share the stale t=10 sighting -> Guard must reject stale rumor!
            int reAdopted = hub.PropagateFrom(scout.OwnerId, nowSeconds: 14.5, radius: 10f);
            Assert.AreEqual(0, reAdopted);
            Assert.IsTrue(guard.TryGet(PlayerPos, out var stillRefuted) && stillRefuted.IsRefuted);

            // 4. Guard broadcasts refutation back to Scout -> Scout's stale belief is also cleared!
            int cleared = hub.PropagateFrom(guard.OwnerId, nowSeconds: 14.8, radius: 10f);
            Assert.AreEqual(1, cleared);
            Assert.IsTrue(scout.TryGet(PlayerPos, out var scoutRefuted) && scoutRefuted.IsRefuted);

            // 5. At t=18 Scout spots player at a brand new position -> overrides older t=14 refutation!
            Assert.IsTrue(scout.Observe(PlayerPos, (-8f, 15f), 0.95f, nowSeconds: 18.0));
            Assert.IsTrue(scout.TryGet(PlayerPos, out var fresh) && fresh.IsActive);
            Assert.AreEqual((-8f, 15f), fresh.Value);
        }
    }
}
