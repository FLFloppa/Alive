#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Alive.Composition;
using Alive.Core;
using Alive.Intents;
using Alive.LLM;
using NUnit.Framework;

namespace Alive.Integration.Tests
{
    /// <summary>
    /// Verifies System 1 (60Hz reactive locomotion + open multi-channel Intents)
    /// running alongside System 2 (non-blocking async Alive.LLM with StalenessGuard and CancellationToken).
    /// </summary>
    public sealed class System1System2LlmAndIntentsTests
    {
        private readonly struct MoveIntent
        {
            public readonly string Label;
            public MoveIntent(string label) => Label = label;
        }

        private readonly struct LookIntent
        {
            public readonly float Yaw;
            public LookIntent(float yaw) => Yaw = yaw;
        }

        private readonly struct SpeechIntent
        {
            public readonly string Line;
            public readonly double Duration;
            public SpeechIntent(string line, double duration) => (Line, Duration) = (line, duration);
        }

        private static readonly ChannelKey<MoveIntent> Locomotion = new ChannelKey<MoveIntent>("humanoid.locomotion");
        private static readonly ChannelKey<LookIntent> Look = new ChannelKey<LookIntent>("humanoid.look");
        private static readonly ChannelKey<SpeechIntent> Speech = new ChannelKey<SpeechIntent>("humanoid.speech");

        private static readonly FactKey<bool> InCombat = new FactKey<bool>("combat.in_combat");
        private static readonly FactKey<bool> IncomingGrenade = new FactKey<bool>("danger.grenade");
        private static readonly FactKey<string> TacticalDirective = new FactKey<string>("tactics.llm_directive");

        [Test]
        public void IntentsArbitrator_ResolvesPriorityLeaseWeightedBlendAndSpeechQueue()
        {
            var moveActuator = new RecordingActuator<MoveIntent>();
            var lookActuator = new RecordingActuator<LookIntent>();
            var speechActuator = new RecordingActuator<SpeechIntent>();

            var arbitrator = new IntentArbitratorBuilder()
                .Channel(Locomotion, new ExclusiveLeaseOrPriorityPolicy<MoveIntent>(), moveActuator)
                .Channel(Look, new WeightedBlendPolicy<LookIntent>(new LookYawBlender()), lookActuator)
                .Channel(Speech, new QueueArbitrationPolicy<SpeechIntent>(s => s.Duration), speechActuator)
                .Build();

            // Parallel activities submitting to open channels simultaneously
            var patrolMove = new SubmitMoveDef("patrol_move", "Patrol", priority: 10, lease: false);
            var reflexDive = AliveCompose.LayeredStack("reflex_layer",
                AliveCompose.Layer(
                    Conditions.FactTrue(IncomingGrenade),
                    new SubmitMoveDef("dive_move", "DiveGrenade", priority: 100, lease: true),
                    LayerInterruptMode.ForceAbort));
            var lookEnemy = new SubmitLookDef("look_enemy", yaw: 0f, weight: 1f);
            var lookSound = new SubmitLookDef("look_sound", yaw: 90f, weight: 3f); // weighted blend = 67.5 deg!

            var root = AliveCompose.Parallel("root", ParallelCompletionPolicy.NeverComplete,
                patrolMove,
                reflexDive,
                lookEnemy,
                lookSound);

            var options = new AgentBuildOptions(root);
            arbitrator.AttachTo(options);

            using var agent = AgentRuntime.Create(options);
            var grenadeWriter = agent.Knowledge.BindWrite(IncomingGrenade);
            var speechWriter = arbitrator.BindChannel(Speech);

            var t = new SimulationTime(0.0, 0.5f, 0);
            speechWriter.Submit(new SpeechIntent("Line 1", 1.0), 10f, NodePath.Root("llm"));
            speechWriter.Submit(new SpeechIntent("Line 2", 1.0), 10f, NodePath.Root("llm"));

            agent.Step(t);
            Assert.That(moveActuator.LastApplied.Label, Is.EqualTo("Patrol"));
            Assert.That(lookActuator.LastApplied.Yaw, Is.EqualTo(67.5f).Within(0.01f));
            Assert.That(speechActuator.LastApplied.Line, Is.EqualTo("Line 1"));

            // Grenade arrives -> Reflex layer grabs ExclusiveLease over Patrol on the same tick!
            grenadeWriter.Set(true);
            agent.Step(t = t.Advance(0.5f));
            Assert.That(moveActuator.LastApplied.Label, Is.EqualTo("DiveGrenade"));
            Assert.That(speechActuator.LastApplied.Line, Is.EqualTo("Line 1"), "Speech queue must not cut off Line 1 early.");

            // At t=1.0 Line 1 finishes -> Queue advances to Line 2; grenade cleared -> Patrol resumes!
            grenadeWriter.Set(false);
            agent.Step(t = t.Advance(0.5f));
            Assert.That(moveActuator.LastApplied.Label, Is.EqualTo("Patrol"));
            Assert.That(speechActuator.LastApplied.Line, Is.EqualTo("Line 2"));
        }

        [Test]
        public void ConfigureIntentArbitrator_MergesMultipleIndependentChannelContributors_WithoutOverwriting()
        {
            var moveActuator = new RecordingActuator<MoveIntent>();
            var lookActuator = new RecordingActuator<LookIntent>();

            var root = AliveCompose.Parallel("root", ParallelCompletionPolicy.NeverComplete,
                new SubmitMoveDef("move", "Sprint", priority: 20, lease: false),
                new SubmitLookDef("look", yaw: 45f, weight: 1f));

            var options = new AgentBuildOptions(root).WithAgentId("composable_intents_npc");

            // Contributor 1 (e.g. AliveNavMeshBodyComponent) registers Locomotion
            options.ConfigureIntentArbitrator(b =>
                b.ChannelOrReplace(Locomotion, new HighestPriorityPolicy<MoveIntent>(), moveActuator));

            // Contributor 2 (e.g. custom user Weapon/Look component) registers Look independently
            options.ConfigureIntentArbitrator(b =>
                b.ChannelOrReplace(Look, new WeightedBlendPolicy<LookIntent>(new LookYawBlender()), lookActuator));

            var validation = AgentRuntime.Validate(options);
            Assert.That(validation.IsValid, Is.True);

            using var agent = AgentRuntime.Create(options);
            agent.Step(new SimulationTime(0.0, 0.016f, 0));

            Assert.That(moveActuator.LastApplied.Label, Is.EqualTo("Sprint"));
            Assert.That(lookActuator.LastApplied.Yaw, Is.EqualTo(45f).Within(0.01f));
        }

        [Test]
        public void LlmSystem2_RunsNonBlocking_DiscardsStaleResponses_AndCancelsOnForceAbort()
        {
            var mockClient = new ScriptedMockLlmClient();
            mockClient.EnqueueControlled(out var req1);
            mockClient.EnqueueControlled(out var req2);

            var trace = new TestAssertionTraceSink();
            int reactiveTicks = 0;

            var reactiveLayer = AliveCompose.Action("system1_60hz",
                _ => { reactiveTicks++; return ActivityStatus.Running; },
                _ => { reactiveTicks++; return ActivityStatus.Running; });

            var llmLayer = new LlmCognitionDefinition(
                "system2_llm",
                trigger: new IntervalLlmTrigger(1.0, triggerImmediatelyOnFirstTick: true),
                projector: new SimpleContextProjector(),
                tools: new IAgentTool[] { new SetDirectiveTool() },
                stalenessGuard: new FactVersionStalenessGuard<bool>(InCombat));

            var root = AliveCompose.Parallel("dual_mind", ParallelCompletionPolicy.NeverComplete,
                reactiveLayer,
                llmLayer);

            using var agent = AgentRuntime.Create(new AgentBuildOptions(root)
                .WithCapability<ILlmClient>(mockClient)
                .WithTraceSink(trace));

            var combatWriter = agent.Knowledge.BindWrite(InCombat);
            var directiveReader = agent.Knowledge.BindRead(TacticalDirective);
            combatWriter.Set(false);

            var t = new SimulationTime(0.0, 0.016f, 0);
            agent.Step(t); // Dispatches LLM req1 at InCombat=false
            Assert.That(mockClient.RequestCount, Is.EqualTo(1));

            // System 1 continues ticking smoothly while req1 is still in flight!
            agent.Step(t = t.Advance(0.016f));
            agent.Step(t = t.Advance(0.016f));
            Assert.That(reactiveTicks, Is.EqualTo(3));

            // Combat breaks out while req1 is still thinking -> epoch changes!
            combatWriter.Set(true);

            // req1 finally resolves with a stale peaceful directive -> MUST be discarded by StalenessGuard!
            req1.SetResult(new LlmResponse("All quiet",
                new[] { new LlmToolCall("c1", "set_directive", "SitAtTavern") }));

            // Give continuation a brief spin to enqueue onto AsyncInbox
            WaitUntil(() => agent.AsyncInbox.PendingCount > 0);
            agent.Step(t = t.Advance(0.016f));

            Assert.That(directiveReader.HasValue, Is.False, "Stale LLM tool call must be discarded.");
            Assert.That(trace.Records.Any(r => r.Payload.EventKind == "llm.discarded_stale"), Is.True);

            // Next interval triggers req2; agent dies (ForceAbort) while req2 is in flight -> CancellationToken fires!
            agent.Step(t = new SimulationTime(1.5, 0.016f, 10));
            Assert.That(mockClient.RequestCount, Is.EqualTo(2));

            agent.ForceAbort(t = t.Advance(0.016f), new OutcomeTag("agent.dead"));
            Assert.That(mockClient.CancelledCount, Is.EqualTo(1), "ForceAbort must immediately cancel in-flight LLM request.");
        }

        private static void WaitUntil(Func<bool> condition)
        {
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (!condition() && DateTime.UtcNow < deadline)
            {
                System.Threading.Thread.Sleep(2);
            }
        }

        private sealed class RecordingActuator<T> : IChannelActuator<T>
        {
            public T LastApplied { get; private set; } = default!;
            public int IdleCount { get; private set; }
            public void Apply(in T intent, in SimulationTime time) => LastApplied = intent;
            public void OnIdle(in SimulationTime time) => IdleCount++;
        }

        private sealed class LookYawBlender : IIntentBlender<LookIntent>
        {
            public LookIntent Blend(ReadOnlySpan<IntentSubmission<LookIntent>> submissions)
            {
                float sumYaw = 0f;
                float sumWeight = 0f;
                for (int i = 0; i < submissions.Length; i++)
                {
                    sumYaw += submissions[i].Payload.Yaw * submissions[i].Weight;
                    sumWeight += submissions[i].Weight;
                }

                return new LookIntent(sumWeight > 0f ? sumYaw / sumWeight : 0f);
            }
        }

        private sealed class SubmitMoveDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly string _label;
            private readonly float _priority;
            private readonly bool _lease;

            public SubmitMoveDef(NodeId id, string label, float priority, bool lease)
                => (Id, _label, _priority, _lease) = (id, label, priority, lease);

            public IActivityInstance Bind(IBindContext ctx)
                => new Inst(ctx.CurrentPath, ctx.Capabilities.Require<IIntentSubmissionBus>().BindChannel(Locomotion), _label, _priority, _lease);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IntentChannelWriter<MoveIntent> _writer;
                private readonly string _label;
                private readonly float _priority;
                private readonly bool _lease;

                public Inst(NodePath p, IntentChannelWriter<MoveIntent> w, string label, float prio, bool lease) : base(p)
                    => (_writer, _label, _priority, _lease) = (w, label, prio, lease);

                protected override ActivityStatus OnEnter(in TickContext tick) => Submit();
                protected override ActivityStatus OnTick(in TickContext tick) => Submit();

                private ActivityStatus Submit()
                {
                    _writer.Submit(new MoveIntent(_label), _priority, Path, requestExclusiveLease: _lease);
                    return ActivityStatus.Running;
                }
            }
        }

        private sealed class SubmitLookDef : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly float _yaw;
            private readonly float _weight;

            public SubmitLookDef(NodeId id, float yaw, float weight) => (Id, _yaw, _weight) = (id, yaw, weight);

            public IActivityInstance Bind(IBindContext ctx)
                => new Inst(ctx.CurrentPath, ctx.Capabilities.Require<IIntentSubmissionBus>().BindChannel(Look), _yaw, _weight);

            private sealed class Inst : ActivityInstanceBase
            {
                private readonly IntentChannelWriter<LookIntent> _writer;
                private readonly float _yaw;
                private readonly float _weight;

                public Inst(NodePath p, IntentChannelWriter<LookIntent> w, float yaw, float weight) : base(p)
                    => (_writer, _yaw, _weight) = (w, yaw, weight);

                protected override ActivityStatus OnEnter(in TickContext tick) => Submit();
                protected override ActivityStatus OnTick(in TickContext tick) => Submit();

                private ActivityStatus Submit()
                {
                    _writer.Submit(new LookIntent(_yaw), 1f, Path, weight: _weight);
                    return ActivityStatus.Running;
                }
            }
        }

        private sealed class SimpleContextProjector : IContextProjector
        {
            public LlmRequest BuildRequest(IKnowledgeScope knowledge, IReadOnlyList<LlmToolDescriptor> tools, in TickContext tick)
                => new LlmRequest("You are a city guard.", new[] { new LlmMessage("user", "Status update.") }, tools);
        }

        private sealed class SetDirectiveTool : IAgentTool
        {
            public LlmToolDescriptor Descriptor { get; } = new LlmToolDescriptor("set_directive", "Sets tactical directive.");

            public void ExecuteOnSimulationThread(LlmToolCall call, in ToolExecutionContext context)
            {
                context.Knowledge.BindWrite(TacticalDirective).Set(call.ArgumentsJson);
            }
        }
    }
}
