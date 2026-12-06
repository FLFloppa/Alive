#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using R3;

namespace Alive.Core.Tests
{
    public sealed class CoreRuntimeTests
    {
        private readonly struct TargetSample : IEquatable<TargetSample>
        {
            public readonly int Id;
            public readonly float Distance;

            public TargetSample(int id, float distance)
            {
                Id = id;
                Distance = distance;
            }

            public bool Equals(TargetSample other) => Id == other.Id && Distance.Equals(other.Distance);
            public override bool Equals(object? obj) => obj is TargetSample other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(Id, Distance);
        }

        private interface ITestWeapon
        {
            void Fire();
        }

        private sealed class FakeWeapon : ITestWeapon
        {
            public int Shots;
            public void Fire() => Shots++;
        }

        [Test]
        public void KnowledgeScope_SupportsHierarchyZeroBoxingVersioningAndLazyR3()
        {
            var worldAlarm = new FactKey<bool>("world.alarm", FactPersistence.Persistent);
            var squadTarget = new FactKey<TargetSample>("squad.target");
            var localCounter = new FactKey<int>("local.counter", FactPersistence.Persistent);

            using var world = new KnowledgeScope("world");
            using var squad = (KnowledgeScope)world.CreateChild("squad");
            using var agent = (KnowledgeScope)squad.CreateChild("agent_01");

            var worldWriter = world.BindWrite(worldAlarm);
            var squadWriter = squad.BindWrite(squadTarget);

            var agentAlarmReader = agent.BindRead(worldAlarm, ScopeLookup.SelfOrAncestors);
            var agentTargetReader = agent.BindRead(squadTarget, ScopeLookup.SelfOrAncestors);
            var agentLocalWriter = agent.BindWrite(localCounter, ScopeLookup.LocalOnly);

            int observedChanges = 0;
            TargetSample lastObserved = default;
            using var sub = agentTargetReader.Changed.Subscribe(change =>
            {
                observedChanges++;
                lastObserved = change.Current;
            });

            worldWriter.Set(true);
            squadWriter.Set(new TargetSample(7, 12.5f));
            squadWriter.Set(new TargetSample(7, 12.5f)); // duplicate value must not increment version
            agentLocalWriter.Set(99);

            Assert.That(agentAlarmReader.TryGet(out bool alarm) && alarm, Is.True);
            Assert.That(agentTargetReader.TryGet(out var target), Is.True);
            Assert.That(target, Is.EqualTo(new TargetSample(7, 12.5f)));
            Assert.That(agentTargetReader.Version, Is.EqualTo(1));
            Assert.That(observedChanges, Is.EqualTo(1));
            Assert.That(lastObserved.Id, Is.EqualTo(7));
            Assert.That(squad.TryGet(localCounter, out _), Is.False, "Local write must not leak into parent scope.");
        }

        [Test]
        public void TwoPhaseStop_RespectsCommitWindow_AndForceAbortBreaksImmediatelyWithCancellation()
        {
            var commitActivity = new CommitWindowActivityDefinition("leap", commitTicksRemaining: 2);
            using var agent = AgentRuntime.Create(new AgentBuildOptions(commitActivity));

            var t = new SimulationTime(0.0, 0.1f, 0);
            Assert.That(agent.Step(t).Phase, Is.EqualTo(ActivityPhase.Running));

            // Soft Stop must enter Stopping and wait until commit finishes.
            t = t.Advance(0.1f);
            var stopStatus = agent.RequestStop(t, new OutcomeTag("fsm.retreat"));
            Assert.That(stopStatus.Phase, Is.EqualTo(ActivityPhase.Stopping));
            Assert.That(commitActivity.LastInstance!.ObservedToken.IsCancellationRequested, Is.False);

            t = t.Advance(0.1f);
            Assert.That(agent.Step(t).Phase, Is.EqualTo(ActivityPhase.Stopping));

            t = t.Advance(0.1f);
            var done = agent.Step(t);
            Assert.That(done.Phase, Is.EqualTo(ActivityPhase.Completed));
            Assert.That(done.Outcome.Kind, Is.EqualTo(CompletionKind.Stopped));
            Assert.That(done.Outcome.Tag, Is.EqualTo(new OutcomeTag("fsm.retreat")));

            // Re-enter same bound instance (reuse without rebind) and ForceAbort immediately.
            t = t.Advance(0.1f);
            Assert.That(agent.Step(t).Phase, Is.EqualTo(ActivityPhase.Running));
            var activeToken = commitActivity.LastInstance.ObservedToken;
            Assert.That(activeToken.IsCancellationRequested, Is.False);

            t = t.Advance(0.1f);
            agent.ForceAbort(t, new OutcomeTag("combat.stunned"));
            Assert.That(agent.RootPhase, Is.EqualTo(ActivityPhase.Completed));
            Assert.That(agent.LastRootOutcome.Kind, Is.EqualTo(CompletionKind.Aborted));
            Assert.That(agent.LastRootOutcome.Tag, Is.EqualTo(new OutcomeTag("combat.stunned")));
            Assert.That(activeToken.IsCancellationRequested, Is.True);
        }

        [Test]
        public void BindValidation_ReportsExactNodePathOnMissingCapability()
        {
            var def = new WrapperDefinition("root", new WeaponUserDefinition("fire_weapon"));

            var report = AgentRuntime.Validate(new AgentBuildOptions(def).WithAgentId("guard_01"));
            Assert.That(report.HasErrors, Is.True);
            Assert.That(report.Diagnostics[0].Path.FullPath, Is.EqualTo("root/fire_weapon"));
            Assert.That(report.Diagnostics[0].RelatedType, Is.EqualTo(typeof(ITestWeapon)));

            var ex = Assert.Throws<AgentBindException>(() =>
                AgentRuntime.Create(new AgentBuildOptions(def).WithAgentId("guard_01")));
            Assert.That(ex!.Message, Does.Contain("root/fire_weapon"));
            Assert.That(ex.Message, Does.Contain(nameof(ITestWeapon)));
        }

        [Test]
        public void DynamicHost_MountsRuntimeDefinitionWithExtraCapabilitiesAndLocalScope()
        {
            var slotKey = new FactKey<string>("smart_object.slot");
            var dynamicDef = new DynamicMountRunnerDefinition("mount_runner",
                new WeaponUserDefinition("mounted_fire"),
                slotKey,
                "turret_seat_1");

            var turretWeapon = new FakeWeapon();
            using var agent = AgentRuntime.Create(new AgentBuildOptions(dynamicDef)
                .WithCapability(new DynamicWeaponProvider(turretWeapon)));

            var status = agent.Step(new SimulationTime(0.0, 0.016f, 0));
            Assert.That(status.Outcome.IsSucceeded, Is.True);
            Assert.That(turretWeapon.Shots, Is.EqualTo(1));
        }

        [Test]
        public void AsyncInbox_DeliversBackgroundResultOnSimulationThreadAndWakesSleepingAgent()
        {
            var responseKey = new FactKey<string>("llm.response");
            var waitDef = new AsyncWaitDefinition("llm_wait", responseKey);

            using var agent = AgentRuntime.Create(new AgentBuildOptions(waitDef));
            var t = new SimulationTime(0.0, 0.016f, 0);

            var s0 = agent.Step(t);
            Assert.That(s0.IsRunning, Is.True);
            Assert.That(agent.NextWakeHint.Mode, Is.EqualTo(WakeMode.UntilSignal));
            Assert.That(agent.HasPendingWake, Is.False);

            int simThreadId = Thread.CurrentThread.ManagedThreadId;
            int backgroundThreadId = -1;
            int deliveredOnThreadId = -1;

            Task.Run(() =>
            {
                backgroundThreadId = Thread.CurrentThread.ManagedThreadId;
                agent.AsyncInbox.Post(state =>
                {
                    deliveredOnThreadId = Thread.CurrentThread.ManagedThreadId;
                    state.writer.Set("Flank left!");
                }, (writer: agent.Knowledge.BindWrite(responseKey), 0));
            }).GetAwaiter().GetResult();

            Assert.That(backgroundThreadId, Is.Not.EqualTo(simThreadId));
            Assert.That(agent.HasPendingWake, Is.True, "Background enqueue must wake sleeping Agent.");
            Assert.That(deliveredOnThreadId, Is.EqualTo(-1), "Background thread must not execute delivery directly.");

            t = t.Advance(0.016f);
            var s1 = agent.Step(t);
            Assert.That(deliveredOnThreadId, Is.EqualTo(simThreadId));
            Assert.That(s1.Outcome.IsSucceeded, Is.True);
            Assert.That(agent.Knowledge.BindRead(responseKey).GetOrDefault(), Is.EqualTo("Flank left!"));
        }

        [Test]
        public void Snapshot_PersistsOnlyPersistentFactsAndHandlesGraphMismatchGracefully()
        {
            var persistentQuest = new FactKey<int>("quest.stage", FactPersistence.Persistent);
            var transientCache = new FactKey<int>("cache.raycast", FactPersistence.Transient);

            var defV1 = new StatefulCounterDefinition("counter_v1", persistentQuest, transientCache);
            using var agentV1 = AgentRuntime.Create(new AgentBuildOptions(defV1));

            agentV1.Step(new SimulationTime(0, 0.1f, 0));
            agentV1.Step(new SimulationTime(0.1, 0.1f, 1));
            agentV1.Step(new SimulationTime(0.2, 0.1f, 2)); // counter=3, persistentQuest=30, transientCache=300

            var snapshot = agentV1.CaptureSnapshot();
            Assert.That(snapshot.PersistentFacts.Count, Is.EqualTo(1));
            Assert.That(snapshot.PersistentFacts[0].KeyId, Is.EqualTo("quest.stage"));

            // Restore into matching graph:
            var defV1Copy = new StatefulCounterDefinition("counter_v1", persistentQuest, transientCache);
            using var agentRestored = AgentRuntime.Create(new AgentBuildOptions(defV1Copy));
            var reportOk = agentRestored.RestoreSnapshot(snapshot);
            Assert.That(reportOk.Succeeded, Is.True);
            Assert.That(reportOk.RestoredFactCount, Is.EqualTo(1));
            Assert.That(reportOk.RestoredNodeCount, Is.EqualTo(1));
            Assert.That(agentRestored.Knowledge.BindRead(persistentQuest).GetOrDefault(), Is.EqualTo(30));
            Assert.That(agentRestored.Knowledge.BindRead(transientCache).HasValue, Is.False);
            Assert.That(defV1Copy.LastInstance!.Count, Is.EqualTo(3));

            // Restore into patched graph with renamed node -> graceful ResetBranch without crash:
            var defV2Renamed = new StatefulCounterDefinition("counter_v2_renamed", persistentQuest, transientCache);
            using var agentPatched = AgentRuntime.Create(new AgentBuildOptions(defV2Renamed));
            var reportPatched = agentPatched.RestoreSnapshot(snapshot, SnapshotMismatchBehavior.ResetBranch);
            Assert.That(reportPatched.Succeeded, Is.True);
            Assert.That(reportPatched.RestoredFactCount, Is.EqualTo(1));
            Assert.That(reportPatched.ResetNodeCount, Is.EqualTo(1));
            Assert.That(reportPatched.Warnings.Count, Is.GreaterThan(0));
            Assert.That(agentPatched.Knowledge.BindRead(persistentQuest).GetOrDefault(), Is.EqualTo(30));
        }

        [Test]
        public void TraceSink_AndTypeCatalog_WorkWithoutGlobalState()
        {
            using var ring = new RingBufferTraceSink(capacity: 2);
            int liveCount = 0;
            using var sub = ring.LiveRecords.Subscribe(_ => liveCount++);

            var catA = new AliveCatalogBuilder().RegisterType<FakeWeapon>("test.weapon.a").Build();
            var catB = new AliveCatalogBuilder().RegisterType<FakeWeapon>("test.weapon.b").Build();

            Assert.That(catA.TryGetTypeId(typeof(FakeWeapon), out var idA) && idA == "test.weapon.a", Is.True);
            Assert.That(catB.TryGetTypeId(typeof(FakeWeapon), out var idB) && idB == "test.weapon.b", Is.True);

            var payload = new LifecycleTracePayload("test.ev", ActivityPhase.Completed, ActivityOutcome.Succeeded());
            ring.Record(new TraceRecord("a1", 1, 0.1, NodePath.Root("r"), payload));
            ring.Record(new TraceRecord("a1", 2, 0.2, NodePath.Root("r"), payload));
            ring.Record(new TraceRecord("a1", 3, 0.3, NodePath.Root("r"), payload));

            var ordered = new List<TraceRecord>();
            ring.CopyChronologicalTo(ordered);
            Assert.That(ordered.Count, Is.EqualTo(2));
            Assert.That(ordered[0].TickIndex, Is.EqualTo(2));
            Assert.That(ordered[1].TickIndex, Is.EqualTo(3));
            Assert.That(liveCount, Is.EqualTo(3));
        }

        [Test]
        public void ResetForReuse_AllocatesZeroBytes_ClearsLocalFacts_AndReentersCleanly()
        {
            var transientKey = new FactKey<int>("pool.ammo", FactPersistence.Transient);
            var persistentKey = new FactKey<float>("pool.xp", FactPersistence.Persistent);
            var root = new ZeroAllocLoopActivityDefinition("pooled_root");

            using var runtime = AgentRuntime.Create(new AgentBuildOptions(root).WithAgentId("pooled_npc"));
            var ammoWriter = runtime.Knowledge.BindWrite(transientKey);
            var ammoReader = runtime.Knowledge.BindRead(transientKey);
            var xpWriter = runtime.Knowledge.BindWrite(persistentKey);
            var xpReader = runtime.Knowledge.BindRead(persistentKey);

            var t = new SimulationTime(0.0, 0f, 0);
            t = t.Advance(0.016f);
            runtime.Step(in t);
            ammoWriter.Set(30);
            xpWriter.Set(42.5f);

            // Verify clearPersistentFacts: false preserves Persistent facts while clearing Transient facts
            t = t.Advance(0.016f);
            runtime.ResetForReuse(in t, clearLocalKnowledge: true, clearPersistentFacts: false);
            Assert.That(ammoReader.TryGet(out _), Is.False);
            Assert.That(xpReader.TryGet(out float keptXp), Is.True);
            Assert.That(keptXp, Is.EqualTo(42.5f));

            // Warm up full clear + re-entry path past .NET Tier-1 / OSR JIT threshold
            var resetTag = new OutcomeTag("pool.recycle");
            _ = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
            {
                t = t.Advance(0.016f);
                runtime.Step(in t);
                ammoWriter.Set(10 + i);
                xpWriter.Set(50f + i);
                t = t.Advance(0.016f);
                runtime.ResetForReuse(in t, clearLocalKnowledge: true, clearPersistentFacts: true, reason: resetTag);
            }

            // Measure 1000 hot pool reuse cycles strictly for 0 bytes allocated!
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                t = t.Advance(0.016f);
                runtime.Step(in t);
                ammoWriter.Set(12);
                xpWriter.Set(99.5f);
                t = t.Advance(0.016f);
                runtime.ResetForReuse(in t, clearLocalKnowledge: true, clearPersistentFacts: true, reason: resetTag);
            }

            long after = GC.GetAllocatedBytesForCurrentThread();

            Assert.That(after - before, Is.EqualTo(0L),
                $"1000 hot pool Step + Set + ResetForReuse cycles must allocate 0 bytes (allocated {after - before} B).");
            Assert.That(ammoReader.TryGet(out _), Is.False);
            Assert.That(xpReader.TryGet(out _), Is.False);
            Assert.That(runtime.NextWakeHint, Is.EqualTo(WakeHint.Immediate));

            t = t.Advance(0.016f);
            runtime.Step(in t);
            Assert.That(runtime.RootPhase, Is.EqualTo(ActivityPhase.Running));
        }

        private sealed class ZeroAllocLoopActivityDefinition : IActivityDefinition
        {
            public NodeId Id { get; }
            public ZeroAllocLoopActivityDefinition(NodeId id) => Id = id;
            public IActivityInstance Bind(IBindContext context) => new Inst(context.CurrentPath);

            private sealed class Inst : ActivityInstanceBase
            {
                public Inst(NodePath path) : base(path) { }
                protected override ActivityStatus OnTick(in TickContext tick) => ActivityStatus.Running;
            }
        }

        [Test]
        public void CaptureSnapshot_IncludeTransientFacts_PreservesAllFactsForLiveHotReload()
        {
            var transientKey = new FactKey<float>("live.health", FactPersistence.Transient);
            var persistentKey = new FactKey<int>("save.level", FactPersistence.Persistent);
            var root = new CommitWindowActivityDefinition("hot_root", commitTicksRemaining: 1);

            using var first = AgentRuntime.Create(new AgentBuildOptions(root).WithAgentId("npc_live"));
            first.Knowledge.BindWrite(transientKey).Set(0.42f);
            first.Knowledge.BindWrite(persistentKey).Set(7);

            var defaultSnap = first.CaptureSnapshot();
            Assert.That(defaultSnap.PersistentFacts.Count, Is.EqualTo(1));

            var fullSnap = first.CaptureSnapshot(includeTransientFacts: true);
            Assert.That(fullSnap.PersistentFacts.Count, Is.EqualTo(2));

            using var reloaded = AgentRuntime.Create(new AgentBuildOptions(root).WithAgentId("npc_live"));
            var report = reloaded.RestoreSnapshot(fullSnap, SnapshotMismatchBehavior.ResetBranch);
            Assert.That(report.Succeeded, Is.True);
            Assert.That(reloaded.Knowledge.BindRead(transientKey).GetOrDefault(), Is.EqualTo(0.42f).Within(0.0001f));
            Assert.That(reloaded.Knowledge.BindRead(persistentKey).GetOrDefault(), Is.EqualTo(7));
        }

        [Test]
        public void WithCapabilityByRuntimeType_AndSharedBuilders_ComposeMultipleContributorsCleanly()
        {
            var weapon = new FakeWeapon();
            IReadOnlyList<string>? resolvedTags = null;
            var root = new SharedBuilderProbeDefinition("probe", tags => resolvedTags = tags);
            var options = new AgentBuildOptions(root)
                .WithAgentId("shared_builder_agent")
                .WithCapability(typeof(ITestWeapon), weapon);

            // Two independent contributors append to the same shared builder without colliding
            var listA = options.GetOrCreateSharedBuilder(
                () => new List<string>(),
                (tags, opts) => opts.WithCapability<IReadOnlyList<string>>(tags));
            listA.Add("locomotion");

            var listB = options.GetOrCreateSharedBuilder(
                () => new List<string>(),
                (tags, opts) => opts.WithCapability<IReadOnlyList<string>>(tags));
            listB.Add("combat");

            Assert.That(ReferenceEquals(listA, listB), Is.True);

            var validation = AgentRuntime.Validate(options);
            Assert.That(validation.IsValid, Is.True);

            using var agent = AgentRuntime.Create(options);
            Assert.That(resolvedTags, Is.EqualTo(new[] { "locomotion", "combat" }));
            agent.Step(new SimulationTime(0.0, 0.016f, 0));
            Assert.That(weapon.Shots, Is.EqualTo(1));
        }

        private sealed class SharedBuilderProbeDefinition : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly Action<IReadOnlyList<string>> _onBound;
            public SharedBuilderProbeDefinition(NodeId id, Action<IReadOnlyList<string>> onBound) => (Id, _onBound) = (id, onBound);

            public IActivityInstance Bind(IBindContext context)
            {
                _onBound(context.Capabilities.Require<IReadOnlyList<string>>());
                return new WeaponUserDefinition(Id).Bind(context);
            }
        }

        // --- Test helper definitions ---

        private sealed class CommitWindowActivityDefinition : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly int _commitTicks;
            public CommitInstance? LastInstance { get; private set; }

            public CommitWindowActivityDefinition(NodeId id, int commitTicksRemaining)
                => (Id, _commitTicks) = (id, commitTicksRemaining);

            public IActivityInstance Bind(IBindContext context)
            {
                LastInstance = new CommitInstance(context.CurrentPath, _commitTicks);
                return LastInstance;
            }

            public sealed class CommitInstance : ActivityInstanceBase
            {
                private readonly int _initialCommitTicks;
                private int _remaining;
                private OutcomeTag _stopReason;

                public CancellationToken ObservedToken { get; private set; }

                public CommitInstance(NodePath path, int commitTicks) : base(path)
                    => _initialCommitTicks = commitTicks;

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    _remaining = _initialCommitTicks;
                    _stopReason = default;
                    ObservedToken = ExecutionToken;
                    return ActivityStatus.Running;
                }

                protected override ActivityStatus OnTick(in TickContext tick)
                {
                    if (Phase == ActivityPhase.Stopping)
                    {
                        _remaining--;
                        return _remaining <= 0
                            ? ActivityStatus.Stopped(_stopReason)
                            : ActivityStatus.Stopping;
                    }

                    return ActivityStatus.Running;
                }

                protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
                {
                    _stopReason = reason;
                    return _remaining > 0 ? ActivityStatus.Stopping : ActivityStatus.Stopped(reason);
                }
            }
        }

        private sealed class WrapperDefinition : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly IActivityDefinition _child;
            public WrapperDefinition(NodeId id, IActivityDefinition child) => (Id, _child) = (id, child);
            public IActivityInstance Bind(IBindContext context) => context.BindChild(_child);
        }

        private sealed class WeaponUserDefinition : IActivityDefinition
        {
            public NodeId Id { get; }
            public WeaponUserDefinition(NodeId id) => Id = id;

            public IActivityInstance Bind(IBindContext context)
            {
                var weapon = context.Capabilities.Require<ITestWeapon>();
                return new Instance(context.CurrentPath, weapon);
            }

            private sealed class Instance : ActivityInstanceBase
            {
                private readonly ITestWeapon _weapon;
                public Instance(NodePath path, ITestWeapon weapon) : base(path) => _weapon = weapon;

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    _weapon.Fire();
                    return ActivityStatus.Succeeded();
                }

                protected override ActivityStatus OnTick(in TickContext tick) => ActivityStatus.Succeeded();
            }
        }

        private sealed class DynamicWeaponProvider
        {
            public ITestWeapon Weapon { get; }
            public DynamicWeaponProvider(ITestWeapon weapon) => Weapon = weapon;
        }

        private sealed class DynamicMountRunnerDefinition : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly IActivityDefinition _toMount;
            private readonly FactKey<string> _slotKey;
            private readonly string _slotValue;

            public DynamicMountRunnerDefinition(
                NodeId id,
                IActivityDefinition toMount,
                FactKey<string> slotKey,
                string slotValue)
            {
                Id = id;
                _toMount = toMount;
                _slotKey = slotKey;
                _slotValue = slotValue;
            }

            public IActivityInstance Bind(IBindContext context)
            {
                var provider = context.Capabilities.Require<DynamicWeaponProvider>();
                return new Instance(context.CurrentPath, context.DynamicHost, context.Knowledge, _toMount, provider, _slotKey, _slotValue);
            }

            private sealed class Instance : ActivityInstanceBase
            {
                private readonly IDynamicActivityHost _host;
                private readonly IKnowledgeScope _parentScope;
                private readonly IActivityDefinition _toMount;
                private readonly DynamicWeaponProvider _provider;
                private readonly FactKey<string> _slotKey;
                private readonly string _slotValue;

                public Instance(
                    NodePath path,
                    IDynamicActivityHost host,
                    IKnowledgeScope parentScope,
                    IActivityDefinition toMount,
                    DynamicWeaponProvider provider,
                    FactKey<string> slotKey,
                    string slotValue) : base(path)
                {
                    _host = host;
                    _parentScope = parentScope;
                    _toMount = toMount;
                    _provider = provider;
                    _slotKey = slotKey;
                    _slotValue = slotValue;
                }

                protected override ActivityStatus OnEnter(in TickContext tick)
                {
                    using var localScope = _parentScope.CreateChild("smart_object_local");
                    localScope.BindWrite(_slotKey).Set(_slotValue);
                    var extraCaps = new CapabilityMap().Add(_provider.Weapon);

                    using var mounted = _host.Mount(_toMount, "slot_mount", localScope, extraCaps);
                    return mounted.Enter(in tick);
                }

                protected override ActivityStatus OnTick(in TickContext tick) => ActivityStatus.Succeeded();
            }
        }

        private sealed class AsyncWaitDefinition : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly FactKey<string> _responseKey;

            public AsyncWaitDefinition(NodeId id, FactKey<string> responseKey)
                => (Id, _responseKey) = (id, responseKey);

            public IActivityInstance Bind(IBindContext context)
                => new Instance(context.CurrentPath, context.Knowledge.BindRead(_responseKey));

            private sealed class Instance : ActivityInstanceBase
            {
                private readonly FactReader<string> _reader;
                public Instance(NodePath path, FactReader<string> reader) : base(path) => _reader = reader;

                protected override ActivityStatus OnEnter(in TickContext tick) => Check(in tick);
                protected override ActivityStatus OnTick(in TickContext tick) => Check(in tick);

                private ActivityStatus Check(in TickContext tick)
                {
                    if (_reader.HasValue)
                    {
                        return ActivityStatus.Succeeded();
                    }

                    tick.RequestWake(WakeHint.UntilSignal);
                    return ActivityStatus.Running;
                }
            }
        }

        private sealed class StatefulCounterDefinition : IActivityDefinition
        {
            public NodeId Id { get; }
            private readonly FactKey<int> _persistentKey;
            private readonly FactKey<int> _transientKey;
            public CounterInstance? LastInstance { get; private set; }

            public StatefulCounterDefinition(NodeId id, FactKey<int> persistentKey, FactKey<int> transientKey)
            {
                Id = id;
                _persistentKey = persistentKey;
                _transientKey = transientKey;
            }

            public IActivityInstance Bind(IBindContext context)
            {
                LastInstance = new CounterInstance(
                    context.CurrentPath,
                    context.Knowledge.BindWrite(_persistentKey),
                    context.Knowledge.BindWrite(_transientKey));
                return LastInstance;
            }

            public sealed class CounterInstance : ActivityInstanceBase, ISnapshotable
            {
                private readonly FactWriter<int> _persistentWriter;
                private readonly FactWriter<int> _transientWriter;
                public int Count { get; private set; }
                public int SchemaVersion => 1;

                public CounterInstance(NodePath path, FactWriter<int> p, FactWriter<int> t) : base(path)
                    => (_persistentWriter, _transientWriter) = (p, t);

                protected override ActivityStatus OnEnter(in TickContext tick) => Step();
                protected override ActivityStatus OnTick(in TickContext tick) => Step();

                private ActivityStatus Step()
                {
                    Count++;
                    _persistentWriter.Set(Count * 10);
                    _transientWriter.Set(Count * 100);
                    return ActivityStatus.Running;
                }

                public void CaptureSnapshot(ISnapshotWriter writer) => writer.WriteInt(Count);
                public void RestoreSnapshot(ISnapshotReader reader, int capturedSchemaVersion) => Count = reader.ReadInt();
            }
        }
    }
}
