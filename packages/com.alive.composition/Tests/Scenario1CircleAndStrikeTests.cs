#nullable enable
using System;
using Alive.Core;
using NUnit.Framework;

namespace Alive.Composition.Tests
{
    /// <summary>
    /// Proof-of-Architecture Scenario 1 ("walk in a circle and keep striking"):
    /// - Zero ceremony: no Knowledge slots, no Signals, no Scheduler, no Intents required.
    /// - One shared immutable ActivityDefinition bound to multiple independent Agents.
    /// - Strictly zero GC allocations on the hot Step() path after warmup.
    /// </summary>
    public sealed class Scenario1CircleAndStrikeTests
    {
        public interface ICircleMover
        {
            void MoveAlongCircle(float angularSpeed, float deltaSeconds);
        }

        public interface IMeleeStriker
        {
            bool TryStrike();
        }

        private sealed class FakeCircleMover : ICircleMover
        {
            public float TotalAngleRadians;
            public void MoveAlongCircle(float angularSpeed, float deltaSeconds)
                => TotalAngleRadians += angularSpeed * deltaSeconds;
        }

        private sealed class FakeMeleeStriker : IMeleeStriker
        {
            public int StrikeCount;
            public bool TryStrike()
            {
                StrikeCount++;
                return true;
            }
        }

        private sealed class WalkCircleDefinition : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly float _angularSpeed;

            public WalkCircleDefinition(NodeId id, float angularSpeed)
                => (Id, _angularSpeed) = (id, angularSpeed);

            public IActivityInstance Bind(IBindContext context)
                => new Instance(context.CurrentPath, context.Capabilities.Require<ICircleMover>(), _angularSpeed);

            private sealed class Instance : ActivityInstanceBase
            {
                private readonly ICircleMover _mover;
                private readonly float _angularSpeed;

                public Instance(NodePath path, ICircleMover mover, float angularSpeed) : base(path)
                    => (_mover, _angularSpeed) = (mover, angularSpeed);

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    _mover.MoveAlongCircle(_angularSpeed, tick.Time.DeltaSeconds);
                    return ActivityStatus.Running;
                }

                protected override ActivityStatus OnTick(in TickContext tick)
                {
                    _mover.MoveAlongCircle(_angularSpeed, tick.Time.DeltaSeconds);
                    return ActivityStatus.Running;
                }
            }
        }

        private sealed class StrikeOnceDefinition : IActivityDefinition
        {
            public NodeId Id { get; }
            public StrikeOnceDefinition(NodeId id) => Id = id;

            public IActivityInstance Bind(IBindContext context)
                => new Instance(context.CurrentPath, context.Capabilities.Require<IMeleeStriker>());

            private sealed class Instance : ActivityInstanceBase
            {
                private readonly IMeleeStriker _striker;
                public Instance(NodePath path, IMeleeStriker striker) : base(path) => _striker = striker;

                protected override ActivityStatus OnEnter(in TickContext tick)
                    => _striker.TryStrike() ? ActivityStatus.Succeeded() : ActivityStatus.Failed();

                protected override ActivityStatus OnTick(in TickContext tick) => ActivityStatus.Succeeded();
            }
        }

        [Test]
        public void Scenario1_SharedBlueprint_DrivesMultipleAgents_WithZeroGcOnHotPath()
        {
            var sharedBlueprint = AliveCompose.Parallel("root", ParallelCompletionPolicy.NeverComplete,
                new WalkCircleDefinition("walk", angularSpeed: 1.5f),
                AliveCompose.RepeatForever("attack_loop",
                    AliveCompose.Sequence("strike_cycle",
                        new StrikeOnceDefinition("strike"),
                        AliveCompose.Delay("cooldown", seconds: 0.5))));

            var moverA = new FakeCircleMover();
            var strikerA = new FakeMeleeStriker();
            var moverB = new FakeCircleMover();
            var strikerB = new FakeMeleeStriker();

            using var agentA = AgentRuntime.Create(new AgentBuildOptions(sharedBlueprint)
                .WithAgentId("dummy_A")
                .WithCapability<ICircleMover>(moverA)
                .WithCapability<IMeleeStriker>(strikerA));

            using var agentB = AgentRuntime.Create(new AgentBuildOptions(sharedBlueprint)
                .WithAgentId("dummy_B")
                .WithCapability<ICircleMover>(moverB)
                .WithCapability<IMeleeStriker>(strikerB));

            var time = new SimulationTime(0.0, 0.1f, 0);

            // Warmup ticks (JIT + initial Enter)
            for (int i = 0; i < 10; i++)
            {
                agentA.Step(time);
                agentB.Step(time);
                time = time.Advance(0.1f);
            }

            // Measure 1000 hot ticks strictly for zero GC allocations on .NET Core/8/9/10
            bool allRunning = true;
#if NETCOREAPP
            long beforeBytes = GC.GetAllocatedBytesForCurrentThread();
#endif
            for (int i = 0; i < 1000; i++)
            {
                var statusA = agentA.Step(time);
                var statusB = agentB.Step(time);
                if (!statusA.IsRunning || !statusB.IsRunning)
                {
                    allRunning = false;
                }

                time = time.Advance(0.05f);
            }
#if NETCOREAPP
            long afterBytes = GC.GetAllocatedBytesForCurrentThread();
            long allocated = afterBytes - beforeBytes;
            Assert.That(allocated, Is.EqualTo(0L),
                $"Hot tick path must allocate 0 bytes across 1000 steps (allocated {allocated} bytes).");
#endif
            Assert.That(allRunning, Is.True);

            Assert.That(moverA.TotalAngleRadians, Is.GreaterThan(70f));
            Assert.That(moverB.TotalAngleRadians, Is.EqualTo(moverA.TotalAngleRadians).Within(0.001f));
            Assert.That(strikerA.StrikeCount, Is.GreaterThanOrEqualTo(100));
            Assert.That(strikerB.StrikeCount, Is.EqualTo(strikerA.StrikeCount));
        }
    }
}
