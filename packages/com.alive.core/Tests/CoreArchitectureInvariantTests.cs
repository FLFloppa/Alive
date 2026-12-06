#nullable enable
using System;
using System.Linq;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using R3;

namespace Alive.Core.Tests
{
    public sealed class CoreArchitectureInvariantTests
    {
        [Test]
        public void AliveCore_HasZeroUnityEngineOrEditorReferences()
        {
            var assembly = typeof(NodeId).Assembly;
            var referenced = assembly.GetReferencedAssemblies();

            var unityRefs = referenced
                .Where(a => a.Name != null &&
                            (a.Name.StartsWith("UnityEngine", StringComparison.OrdinalIgnoreCase) ||
                             a.Name.StartsWith("UnityEditor", StringComparison.OrdinalIgnoreCase)))
                .Select(a => a.Name)
                .ToArray();

            Assert.That(unityRefs, Is.Empty, "Alive.Core must never reference UnityEngine or UnityEditor.");
        }

        [Test]
        public void AliveCore_OnlyGrantsInternalsVisibleToCoreTests()
        {
            var assembly = typeof(NodeId).Assembly;
            var friends = assembly
                .GetCustomAttributes(typeof(InternalsVisibleToAttribute), false)
                .Cast<InternalsVisibleToAttribute>()
                .Select(a => a.AssemblyName)
                .ToArray();

            Assert.That(friends, Is.EquivalentTo(new[] { "Alive.Core.Tests" }),
                "Zero-Privilege Rule: Alive.Core must not grant InternalsVisibleTo to any ecosystem module.");
        }

        [Test]
        public void NodePath_BuildsDeterministicHierarchicalPaths()
        {
            var path = NodePath.Root("hunter_root")
                .Append("hunt_fsm")
                .Append("combat_bt")
                .Append("leap_attack");

            Assert.That(path.FullPath, Is.EqualTo("hunter_root/hunt_fsm/combat_bt/leap_attack"));
            Assert.That(path.LocalId, Is.EqualTo(new NodeId("leap_attack")));
            Assert.That(path.StableHash, Is.EqualTo(NodePath.Root("hunter_root")
                .Append("hunt_fsm")
                .Append("combat_bt")
                .Append("leap_attack").StableHash));
        }

        [Test]
        public void R3_IsAvailableAndSynchronousInCoreTests()
        {
            using var subject = new Subject<int>();
            int received = 0;
            using var sub = subject.Subscribe(v => received = v);

            subject.OnNext(42);

            Assert.That(received, Is.EqualTo(42));
        }
    }
}
