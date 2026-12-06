#nullable enable
using System.Collections.Generic;
using Alive.Composition;
using Alive.Core;
using Alive.Scheduling;
using NUnit.Framework;

namespace Alive.Integration.Tests
{
    public sealed class SchedulingAndAiLodTests
    {
        private static readonly FactKey<int> WakeFact = new FactKey<int>("sched.wake_fact");
        private static readonly SignalKey<int> WakeSignal = new SignalKey<int>("sched.wake_signal");

        [Test]
        public void LodIntervalThrottling_DeliversAccurateAccumulatedDeltaSeconds()
        {
            var deltas = new List<float>();
            var times = new List<double>();

            var def = AliveCompose.Action("record",
                t => { times.Add(t.Time.ElapsedSeconds); deltas.Add(t.Time.DeltaSeconds); return ActivityStatus.Running; },
                t => { times.Add(t.Time.ElapsedSeconds); deltas.Add(t.Time.DeltaSeconds); return ActivityStatus.Running; });

            using var agent = AgentRuntime.Create(new AgentBuildOptions(def).WithAgentId("lod_far"));
            var scheduler = new AiLodScheduler(new ConstantLodEvaluator(new AgentLodBudget(minTickIntervalSeconds: 0.5, priority: 10)));
            scheduler.Register(agent);

            for (int step = 0; step <= 10; step++)
            {
                scheduler.Tick(step * 0.1);
            }

            Assert.That(times.Count, Is.EqualTo(3));
            Assert.That(times[0], Is.EqualTo(0.0).Within(1e-6));
            Assert.That(times[1], Is.EqualTo(0.5).Within(1e-6));
            Assert.That(times[2], Is.EqualTo(1.0).Within(1e-6));

            Assert.That(deltas[0], Is.EqualTo(0f).Within(1e-5f));
            Assert.That(deltas[1], Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(deltas[2], Is.EqualTo(0.5f).Within(1e-4f));
        }

        [Test]
        public void WakeHint_AtTimeAndUntilSignal_SleepsAndWakesImmediatelyOnEvents()
        {
            // Part A: WakeHint.AtTime via DelayDefinition
            int doneCount = 0;
            var timedDef = AliveCompose.Sequence("timed",
                AliveCompose.Delay("wait_1s", 1.0),
                AliveCompose.Action("finish", () => doneCount++));

            using var timedAgent = AgentRuntime.Create(new AgentBuildOptions(timedDef).WithAgentId("timed_agent"));
            var scheduler = new AiLodScheduler();
            scheduler.Register(timedAgent);

            scheduler.Tick(0.0);
            Assert.That(scheduler.LastStats.TickedCount, Is.EqualTo(1));
            Assert.That(doneCount, Is.EqualTo(0));

            // Intermediate frames should sleep without wasting ticks
            scheduler.Tick(0.3);
            Assert.That(scheduler.LastStats.TickedCount, Is.EqualTo(0));
            Assert.That(scheduler.LastStats.SleepingCount, Is.EqualTo(1));

            scheduler.Tick(0.9);
            Assert.That(scheduler.LastStats.TickedCount, Is.EqualTo(0));
            Assert.That(scheduler.LastStats.SleepingCount, Is.EqualTo(1));

            // Exact wake time
            scheduler.Tick(1.0);
            Assert.That(scheduler.LastStats.TickedCount, Is.EqualTo(1));
            Assert.That(doneCount, Is.EqualTo(1));

            scheduler.Unregister(timedAgent);

            // Part B: WakeHint.UntilSignal woken immediately by Signal, Fact, and AsyncInbox
            int sleepTicks = 0;
            var sleeperDef = AliveCompose.Action("sleeper",
                t => { sleepTicks++; t.RequestWake(WakeHint.UntilSignal); return ActivityStatus.Running; },
                t => { sleepTicks++; t.RequestWake(WakeHint.UntilSignal); return ActivityStatus.Running; });

            using var sleeper = AgentRuntime.Create(new AgentBuildOptions(sleeperDef).WithAgentId("sleeper"));
            var factWriter = sleeper.Knowledge.BindWrite(WakeFact);
            scheduler.Register(sleeper);

            scheduler.Tick(2.0); // Initial enter
            Assert.That(sleepTicks, Is.EqualTo(1));

            scheduler.Tick(2.1); // Sleeping
            scheduler.Tick(2.5); // Still sleeping
            Assert.That(sleepTicks, Is.EqualTo(1));
            Assert.That(scheduler.LastStats.SleepingCount, Is.EqualTo(1));

            // Wake #1: Signal
            sleeper.Signals.Publish(WakeSignal, 7);
            scheduler.Tick(2.6);
            Assert.That(sleepTicks, Is.EqualTo(2));

            // Back to sleep
            scheduler.Tick(2.7);
            Assert.That(sleepTicks, Is.EqualTo(2));

            // Wake #2: Fact mutation
            factWriter.Set(99);
            scheduler.Tick(2.8);
            Assert.That(sleepTicks, Is.EqualTo(3));

            // Wake #3: AsyncInbox post
            int[] inboxRan = { 0 };
            sleeper.AsyncInbox.Post(static arr => arr[0]++, inboxRan);
            scheduler.Tick(2.9);
            Assert.That(sleepTicks, Is.EqualTo(4));
            Assert.That(inboxRan[0], Is.EqualTo(1));
        }

        [Test]
        public void TimeSlicing_MaxAgentsPerTick_RoundRobinsFairlyAcrossAllAgents()
        {
            const int agentCount = 5;
            var counts = new int[agentCount];
            var agents = new AgentRuntime[agentCount];
            var scheduler = new AiLodScheduler(ConstantLodEvaluator.FullRate, maxAgentsPerTick: 2);

            try
            {
                for (int i = 0; i < agentCount; i++)
                {
                    int captured = i;
                    var def = AliveCompose.Action($"a_{i}",
                        _ => { counts[captured]++; return ActivityStatus.Running; },
                        _ => { counts[captured]++; return ActivityStatus.Running; });
                    agents[i] = AgentRuntime.Create(new AgentBuildOptions(def).WithAgentId($"agent_{i}"));
                    scheduler.Register(agents[i]);
                }

                for (int frame = 0; frame < 5; frame++)
                {
                    scheduler.Tick(frame * 0.016);
                    Assert.That(scheduler.LastStats.TickedCount, Is.EqualTo(2));
                    Assert.That(scheduler.LastStats.DeferredByBudgetCount, Is.EqualTo(3));
                }

                // 5 frames * 2 agents/frame = 10 total ticks distributed evenly across 5 agents -> 2 each!
                for (int i = 0; i < agentCount; i++)
                {
                    Assert.That(counts[i], Is.EqualTo(2), $"Agent {i} should receive fair round-robin ticks.");
                }
            }
            finally
            {
                for (int i = 0; i < agentCount; i++)
                {
                    agents[i]?.Dispose();
                }
            }
        }

        [Test]
        public void PausedLodBudget_FreezesAgentUntilUnpaused()
        {
            int ticks = 0;
            bool paused = true;
            var def = AliveCompose.Action("work",
                _ => { ticks++; return ActivityStatus.Running; },
                _ => { ticks++; return ActivityStatus.Running; });

            using var agent = AgentRuntime.Create(new AgentBuildOptions(def).WithAgentId("pausable"));
            var scheduler = new AiLodScheduler(new DelegateLodEvaluator(_ => paused ? AgentLodBudget.Paused : AgentLodBudget.FullRate));
            scheduler.Register(agent);

            agent.Signals.Publish(WakeSignal, 1);
            scheduler.Tick(0.0);
            scheduler.Tick(0.1);
            Assert.That(ticks, Is.EqualTo(0));
            Assert.That(scheduler.LastStats.SleepingCount, Is.EqualTo(1));

            paused = false;
            scheduler.Tick(0.2);
            Assert.That(ticks, Is.EqualTo(1));
        }

        private sealed class DelegateLodEvaluator : IAgentLodEvaluator
        {
            private readonly System.Func<AgentRuntime, AgentLodBudget> _eval;
            public DelegateLodEvaluator(System.Func<AgentRuntime, AgentLodBudget> eval) => _eval = eval;
            public AgentLodBudget Evaluate(AgentRuntime agent) => _eval(agent);
        }
    }
}
