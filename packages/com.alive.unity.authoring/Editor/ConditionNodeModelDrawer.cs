#nullable enable
using Alive.Unity.Editor;
using UnityEditor;
using UnityEngine;

namespace Alive.Unity.Authoring.Editor
{
    /// <summary>
    /// Polymorphic drawers for all open [SerializeReference] authoring hierarchies
    /// (built-in and third-party user subclasses are discovered equally via TypeCache).
    /// </summary>
    [CustomPropertyDrawer(typeof(ConditionNodeModel), useForChildren: true)]
    public sealed class ConditionNodeModelDrawer : AlivePolymorphicRefDrawer<ConditionNodeModel>
    {
        protected override string NullLabel => "<None (Always True)>";
        protected override string TypeSuffixToStrip => "ConditionModel";
        protected override Color AccentColor => new Color(0.85f, 0.66f, 0.30f);
    }

    [CustomPropertyDrawer(typeof(UtilityConsiderationModel), useForChildren: true)]
    public sealed class UtilityConsiderationModelDrawer : AlivePolymorphicRefDrawer<UtilityConsiderationModel>
    {
        protected override string NullLabel => "<Pick Consideration>";
        protected override string TypeSuffixToStrip => "ConsiderationModel";
        protected override Color AccentColor => new Color(0.35f, 0.78f, 1.0f);
    }

    [CustomPropertyDrawer(typeof(AlivePathfinderProvider), useForChildren: true)]
    public sealed class AlivePathfinderProviderDrawer : AlivePolymorphicRefDrawer<AlivePathfinderProvider>
    {
        protected override string NullLabel => "<Direct Line Fallback>";
        protected override string TypeSuffixToStrip => "PathfinderProvider";
        protected override Color AccentColor => new Color(0.35f, 0.88f, 0.62f);
    }

    [CustomPropertyDrawer(typeof(AliveLocomotionMotorProvider), useForChildren: true)]
    public sealed class AliveLocomotionMotorProviderDrawer : AlivePolymorphicRefDrawer<AliveLocomotionMotorProvider>
    {
        protected override string NullLabel => "<Read-Only / Custom Component>";
        protected override string TypeSuffixToStrip => "MotorProvider";
        protected override Color AccentColor => new Color(0.95f, 0.65f, 0.32f);
    }

    [CustomPropertyDrawer(typeof(Alive.Unity.Navigation.AliveSpatialPhysicsProvider), useForChildren: true)]
    public sealed class AliveSpatialPhysicsProviderDrawer : AlivePolymorphicRefDrawer<Alive.Unity.Navigation.AliveSpatialPhysicsProvider>
    {
        protected override string NullLabel => "<Default 3D Physics>";
        protected override string TypeSuffixToStrip => "SpatialProvider";
        protected override Color AccentColor => new Color(0.95f, 0.85f, 0.36f);
    }

    [CustomPropertyDrawer(typeof(LlmTriggerModel), useForChildren: true)]
    public sealed class LlmTriggerModelDrawer : AlivePolymorphicRefDrawer<LlmTriggerModel>
    {
        protected override string NullLabel => "<Interval (4s)>";
        protected override string TypeSuffixToStrip => "LlmTriggerModel";
        protected override Color AccentColor => new Color(0.76f, 0.47f, 1.0f);
    }

    [CustomPropertyDrawer(typeof(SpatialGeneratorModel), useForChildren: true)]
    public sealed class SpatialGeneratorModelDrawer : AlivePolymorphicRefDrawer<SpatialGeneratorModel>
    {
        protected override string NullLabel => "<Default NavMesh Ring>";
        protected override string TypeSuffixToStrip => "GeneratorModel";
        protected override Color AccentColor => new Color(0.17f, 0.85f, 0.78f);
    }

    [CustomPropertyDrawer(typeof(SpatialFilterModel), useForChildren: true)]
    public sealed class SpatialFilterModelDrawer : AlivePolymorphicRefDrawer<SpatialFilterModel>
    {
        protected override string NullLabel => "<Pick EQS Filter>";
        protected override string TypeSuffixToStrip => "SpatialFilterModel";
        protected override Color AccentColor => new Color(0.95f, 0.56f, 0.34f);
    }

    [CustomPropertyDrawer(typeof(SpatialScorerModel), useForChildren: true)]
    public sealed class SpatialScorerModelDrawer : AlivePolymorphicRefDrawer<SpatialScorerModel>
    {
        protected override string NullLabel => "<Pick EQS Scorer>";
        protected override string TypeSuffixToStrip => "ScorerModel";
        protected override Color AccentColor => new Color(0.38f, 0.90f, 0.56f);
    }

    [CustomPropertyDrawer(typeof(AliveSignalEmitterModel), useForChildren: true)]
    public sealed class AliveSignalEmitterModelDrawer : AlivePolymorphicRefDrawer<AliveSignalEmitterModel>
    {
        protected override string NullLabel => "<Pick Signal Emitter>";
        protected override string TypeSuffixToStrip => "SignalEmitterModel";
        protected override Color AccentColor => new Color(0.76f, 0.52f, 1.0f);
    }

    [CustomPropertyDrawer(typeof(UtilitySelectionPolicyModel), useForChildren: true)]
    public sealed class UtilitySelectionPolicyModelDrawer : AlivePolymorphicRefDrawer<UtilitySelectionPolicyModel>
    {
        protected override string NullLabel => "<ArgMax (Greedy)>";
        protected override string TypeSuffixToStrip => "UtilitySelectionPolicyModel";
        protected override Color AccentColor => new Color(0.32f, 0.78f, 1.0f);
    }

    [CustomPropertyDrawer(typeof(UtilityScoreModifierModel), useForChildren: true)]
    public sealed class UtilityScoreModifierModelDrawer : AlivePolymorphicRefDrawer<UtilityScoreModifierModel>
    {
        protected override string NullLabel => "<Pick Personality / Buff Modifier>";
        protected override string TypeSuffixToStrip => "UtilityModifierModel";
        protected override Color AccentColor => new Color(0.95f, 0.62f, 0.35f);
    }
}
