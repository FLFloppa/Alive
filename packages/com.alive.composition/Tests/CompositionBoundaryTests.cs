#nullable enable
using System;
using System.Linq;
using Alive.Core;
using NUnit.Framework;

namespace Alive.Composition.Tests
{
    public sealed class CompositionBoundaryTests
    {
        [Test]
        public void AliveComposition_HasZeroUnityEngineReferences()
        {
            var assembly = typeof(CompositionModule).Assembly;
            var unityRefs = assembly.GetReferencedAssemblies()
                .Where(a => a.Name != null &&
                            (a.Name.StartsWith("UnityEngine", StringComparison.OrdinalIgnoreCase) ||
                             a.Name.StartsWith("UnityEditor", StringComparison.OrdinalIgnoreCase)))
                .ToArray();

            Assert.That(unityRefs, Is.Empty);
        }

        [Test]
        public void AliveComposition_CanConsumePublicAliveCoreTypes()
        {
            var module = new CompositionModule();
            Assert.That(module.ModuleId, Is.EqualTo("com.alive.composition"));
            Assert.That(NodePath.Root("composition.root").FullPath, Is.EqualTo("composition.root"));
        }
    }
}
