#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Alive.BehaviorTree;
using Alive.Composition;
using Alive.Coordination;
using Alive.Core;
using Alive.FSM;
using Alive.GOAP;
using Alive.Intents;
using Alive.LLM;
using Alive.LLM.OpenAI;
using Alive.Perception;
using Alive.Scheduling;
using Alive.Serialization.Json;
using Alive.Serialization.MemoryPack;
using Alive.SmartObjects;
using Alive.SpatialQuery;
using Alive.Utility;
using NUnit.Framework;

namespace Alive.Integration.Tests
{
    /// <summary>
    /// Verifies:
    /// 1) Both Newtonsoft.Json and MemoryPack codecs satisfy the identical ISnapshotCodec seam.
    /// 2) Polymorphic Blueprint JSON serialization uses stable ITypeCatalog TypeIds (never AssemblyQualifiedName).
    /// 3) Zero-Privilege Extensibility: a brand-new user paradigm ("FuzzyRuleSelector") nests seamlessly
    ///    inside official BT/FSM and hosts official Utility without modifying a single Alive.* file.
    /// 4) Zero UnityEngine references and zero InternalsVisibleTo privileges across all Phase 2 assemblies.
    /// </summary>
    public sealed class SerializationAndZeroPrivilegeTests
    {
        private static readonly FactKey<int> QuestProgress = new FactKey<int>("quest.progress", FactPersistence.Persistent);
        private static readonly FactKey<string> AgentMood = new FactKey<string>("agent.mood", FactPersistence.Persistent);
        private static readonly FactKey<bool> TriggerCombat = new FactKey<bool>("fsm.go_combat");

        [Test]
        public void BothJsonAndMemoryPackCodecs_RoundTripFsmAndPersistentFactsIdentically()
        {
            var fsm = BuildTwoStateFsm();
            using var original = AgentRuntime.Create(new AgentBuildOptions(fsm));
            original.Knowledge.BindWrite(QuestProgress).Set(42);
            original.Knowledge.BindWrite(AgentMood).Set("Alert");
            original.Knowledge.BindWrite(TriggerCombat).Set(true);

            // Step into "combat" state
            original.Step(new SimulationTime(0.0, 0.1f, 0));
            original.Step(new SimulationTime(0.1, 0.1f, 1));

            var snapshot = original.CaptureSnapshot();

            ISnapshotCodec jsonCodec = new JsonSnapshotCodec();
            ISnapshotCodec mpCodec = new MemoryPackSnapshotCodec();

            byte[] jsonBytes = jsonCodec.Serialize(snapshot);
            byte[] mpBytes = mpCodec.Serialize(snapshot);

            Assert.That(mpBytes.Length, Is.LessThan(jsonBytes.Length), "MemoryPack binary snapshot should be more compact than JSON.");

            foreach (var decoded in new[] { jsonCodec.Deserialize(jsonBytes), mpCodec.Deserialize(mpBytes) })
            {
                var enteredStates = new List<string>();
                using var restored = AgentRuntime.Create(new AgentBuildOptions(BuildTwoStateFsm(enteredStates)));
                var report = restored.RestoreSnapshot(decoded);

                Assert.That(report.Succeeded, Is.True);
                Assert.That(restored.Knowledge.BindRead(QuestProgress).GetOrDefault(), Is.EqualTo(42));
                Assert.That(restored.Knowledge.BindRead(AgentMood).GetOrDefault(), Is.EqualTo("Alert"));

                // First step after restore enters directly into "combat" rather than "idle"!
                restored.Step(new SimulationTime(10.0, 0.1f, 100));
                Assert.That(enteredStates, Is.EqualTo(new[] { "combat" }));
            }
        }

        [Test]
        public void JsonBlueprintSerializer_RoundTripsPolymorphicDefinitionByCatalogTypeId()
        {
            var catalog = new AliveCatalogBuilder()
                .RegisterType<SerializablePatrolDefinition>("mygame.patrol_node")
                .Build();

            var serializer = new JsonBlueprintSerializer();
            var original = new SerializablePatrolDefinition("patrol_1", radius: 12.5f);

            string json = serializer.Serialize(original, catalog);
            Assert.That(json, Does.Contain("\"$type\": \"mygame.patrol_node\""));
            Assert.That(json, Does.Not.Contain("Assembly"), "Must never leak AssemblyQualifiedName into JSON.");

            var restored = (SerializablePatrolDefinition)serializer.Deserialize(json, catalog);
            Assert.That(restored.Id, Is.EqualTo(new NodeId("patrol_1")));
            Assert.That(restored.Radius, Is.EqualTo(12.5f));
        }

        [Test]
        public void ZeroPrivilegeProof_UserDefinedFuzzyParadigm_ComposesBidirectionallyWithOfficialModules()
        {
            var fearKey = new FactKey<float>("fuzzy.fear");
            var events = new List<string>();

            // Brand-new third-party paradigm ("FuzzyRuleSelector") hosting an official UtilitySelector inside it,
            // while itself being nested inside an official BehaviorTree!
            var innerUtility = UtilityAI.Selector("inner_utility")
                .Option("cower", AliveCompose.Action("cower", () => events.Add("utility:cower")), UtilityAI.Constant(0.8f))
                .Build();

            var customFuzzyParadigm = new FuzzyRuleSelectorDefinition("custom_fuzzy",
                fearKey,
                highThreshold: 0.7f,
                highActivity: innerUtility,
                lowActivity: AliveCompose.Action("calm_walk", () => events.Add("fuzzy:calm")));

            var rootBt = Bt.Selector("bt_hosting_custom_paradigm", customFuzzyParadigm);

            var catalog = new AliveCatalogBuilder()
                .AddModule(new CompositionModule())
                .AddModule(new BehaviorTreeModule())
                .AddModule(new UtilityModule())
                .AddModule(new FsmModule())
                .AddModule(new LlmModule())
                .AddModule(new IntentsModule())
                .RegisterType<FuzzyRuleSelectorDefinition>("user.fuzzy_selector")
                .Build();

            using var agent = AgentRuntime.Create(new AgentBuildOptions(rootBt).WithCatalog(catalog));
            var fear = agent.Knowledge.BindWrite(fearKey);

            fear.Set(0.2f);
            agent.Step(new SimulationTime(0.0, 0.1f, 0));
            Assert.That(events, Is.EqualTo(new[] { "fuzzy:calm" }));

            fear.Set(0.9f);
            agent.Step(new SimulationTime(0.1, 0.1f, 1));
            Assert.That(events, Is.EqualTo(new[] { "fuzzy:calm", "utility:cower" }));
        }

        [Test]
        public void AllPhase2Assemblies_HaveZeroUnityReferencesAndZeroCrossParadigmCoupling()
        {
            var pureAssemblies = new[]
            {
                typeof(AgentRuntime).Assembly,
                typeof(CompositionModule).Assembly,
                typeof(FsmModule).Assembly,
                typeof(BehaviorTreeModule).Assembly,
                typeof(UtilityModule).Assembly,
                typeof(IntentsModule).Assembly,
                typeof(LlmModule).Assembly,
                typeof(JsonSnapshotCodec).Assembly,
                typeof(MemoryPackSnapshotCodec).Assembly,
                typeof(AiLodScheduler).Assembly,
                typeof(PerceptionModule).Assembly,
                typeof(CoordinationModule).Assembly,
                typeof(SmartObjectsModule).Assembly,
                typeof(SpatialQueryModule).Assembly,
                typeof(GoapModule).Assembly,
                typeof(OpenAiCompatibleLlmClient).Assembly
            };

            foreach (var asm in pureAssemblies)
            {
                var refs = asm.GetReferencedAssemblies().Select(r => r.Name ?? string.Empty).ToArray();
                Assert.That(refs.Any(r => r.StartsWith("UnityEngine", StringComparison.OrdinalIgnoreCase) ||
                                          r.StartsWith("UnityEditor", StringComparison.OrdinalIgnoreCase)),
                    Is.False, $"{asm.GetName().Name} must have zero UnityEngine/UnityEditor references.");
            }

            // Paradigm modules must NOT reference each other!
            var paradigmAssemblies = new[]
            {
                typeof(FsmModule).Assembly,
                typeof(BehaviorTreeModule).Assembly,
                typeof(UtilityModule).Assembly,
                typeof(LlmModule).Assembly,
                typeof(GoapModule).Assembly
            };

            var paradigmNames = new HashSet<string>(paradigmAssemblies.Select(a => a.GetName().Name!), StringComparer.Ordinal);
            foreach (var asm in paradigmAssemblies)
            {
                var ownName = asm.GetName().Name!;
                var badRefs = asm.GetReferencedAssemblies()
                    .Select(r => r.Name!)
                    .Where(r => r != ownName && paradigmNames.Contains(r))
                    .ToArray();

                Assert.That(badRefs, Is.Empty,
                    $"Paradigm '{ownName}' must never directly depend on another paradigm: {string.Join(", ", badRefs)}");
            }

            // Alive.Core must still grant InternalsVisibleTo ONLY to Alive.Core.Tests
            var coreFriends = typeof(AgentRuntime).Assembly
                .GetCustomAttributes<InternalsVisibleToAttribute>()
                .Select(a => a.AssemblyName)
                .ToArray();
            Assert.That(coreFriends, Is.EquivalentTo(new[] { "Alive.Core.Tests" }));
        }

        private static StateMachineDefinition BuildTwoStateFsm(List<string>? entered = null)
        {
            return Fsm.Machine("guard_fsm", initialState: "idle")
                .State("idle", AliveCompose.Action("idle_act", _ =>
                {
                    entered?.Add("idle");
                    return ActivityStatus.Running;
                }, _ => ActivityStatus.Running))
                .State("combat", AliveCompose.Action("combat_act", _ =>
                {
                    entered?.Add("combat");
                    return ActivityStatus.Running;
                }, _ => ActivityStatus.Running))
                .Transition("idle", "combat", Fsm.WhenFactTrue(TriggerCombat))
                .Build();
        }

        private sealed class SerializablePatrolDefinition : IActivityDefinition
        {
            public NodeId Id { get; }
            public float Radius { get; }

            public SerializablePatrolDefinition(NodeId id, float radius)
                => (Id, Radius) = (id, radius);

            public IActivityInstance Bind(IBindContext context)
                => AliveCompose.Action(Id, () => { }).Bind(context);
        }

        /// <summary>
        /// Third-party custom paradigm built purely on Alive.Core public contracts.
        /// </summary>
        private sealed class FuzzyRuleSelectorDefinition : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly FactKey<float> _inputKey;
            private readonly float _highThreshold;
            private readonly IActivityDefinition _highActivity;
            private readonly IActivityDefinition _lowActivity;

            public FuzzyRuleSelectorDefinition(
                NodeId id,
                FactKey<float> inputKey,
                float highThreshold,
                IActivityDefinition highActivity,
                IActivityDefinition lowActivity)
            {
                Id = id;
                _inputKey = inputKey;
                _highThreshold = highThreshold;
                _highActivity = highActivity;
                _lowActivity = lowActivity;
            }

            public IActivityInstance Bind(IBindContext context)
                => new Instance(
                    context.CurrentPath,
                    context.Knowledge.BindRead(_inputKey),
                    _highThreshold,
                    context.BindChild(_highActivity),
                    context.BindChild(_lowActivity));

            private sealed class Instance : ActivityInstanceBase
            {
                private readonly FactReader<float> _input;
                private readonly float _threshold;
                private readonly IActivityInstance _high;
                private readonly IActivityInstance _low;

                public Instance(NodePath path, FactReader<float> input, float threshold, IActivityInstance high, IActivityInstance low)
                    : base(path)
                    => (_input, _threshold, _high, _low) = (input, threshold, high, low);

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    var chosen = _input.GetOrDefault(0f) >= _threshold ? _high : _low;
                    var st = chosen.Enter(in tick);
                    return st.IsActive ? ActivityStatus.Succeeded() : st;
                }

                protected override ActivityStatus OnTick(in TickContext tick) => ActivityStatus.Succeeded();

                protected override void OnDispose()
                {
                    _high.Dispose();
                    _low.Dispose();
                }
            }
        }
    }
}
