#nullable enable
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Unity.Editor
{
    [CustomPropertyDrawer(typeof(AliveLodPolicy), useForChildren: true)]
    public sealed class AliveLodPolicyDrawer : AlivePolymorphicRefDrawer<AliveLodPolicy>
    {
        protected override string NullLabel => "<Full Rate (No LOD)>";
        protected override string TypeSuffixToStrip => "LodPolicy";
        protected override Color AccentColor => new Color(0.35f, 0.85f, 0.72f);
    }

    /// <summary>
    /// Inspector for <see cref="AliveSchedulerBehaviour"/> with live Play Mode tick budget telemetry.
    /// </summary>
    [CustomEditor(typeof(AliveSchedulerBehaviour))]
    public sealed class AliveSchedulerBehaviourEditor : UnityEditor.Editor
    {
        public override VisualElement CreateInspectorGUI()
        {
            var root = new VisualElement();
            root.AddToClassList("alive-window");
            root.AddToClassList("alive-inspector-root");
            AliveStudioStyle.ApplyTheme(root);

            var propsCard = new VisualElement();
            propsCard.AddToClassList("alive-section-card");
            InspectorElement.FillDefaultInspector(propsCard, serializedObject, this);
            root.Add(propsCard);

            var statsCard = new VisualElement();
            statsCard.AddToClassList("alive-section-card");

            var title = new Label("Live Scheduler Telemetry");
            title.AddToClassList("alive-section-title");
            statsCard.Add(title);

            var primaryLine = new Label("Enter Play Mode to view active agent budgets and AI-LOD sleep rates.")
            {
                style = { fontSize = 10.5f, color = new Color(0.64f, 0.70f, 0.80f), whiteSpace = WhiteSpace.Normal }
            };
            var detailLine = new Label
            {
                style = { fontSize = 10.5f, color = new Color(0.76f, 0.83f, 0.92f), marginTop = 4 }
            };

            var barBg = new VisualElement
            {
                style =
                {
                    height = 10,
                    marginTop = 6,
                    borderTopLeftRadius = 5,
                    borderTopRightRadius = 5,
                    borderBottomLeftRadius = 5,
                    borderBottomRightRadius = 5,
                    backgroundColor = new Color(0.08f, 0.10f, 0.14f, 1f),
                    overflow = Overflow.Hidden,
                    display = DisplayStyle.None
                }
            };
            var barFill = new VisualElement
            {
                style =
                {
                    height = Length.Percent(100),
                    width = Length.Percent(0),
                    backgroundColor = new Color(0.24f, 0.62f, 0.45f, 1f)
                }
            };
            barBg.Add(barFill);

            statsCard.Add(primaryLine);
            statsCard.Add(detailLine);
            statsCard.Add(barBg);
            root.Add(statsCard);

            void Refresh()
            {
                var sched = target as AliveSchedulerBehaviour;
                if (!Application.isPlaying || sched == null)
                {
                    primaryLine.text = "Enter Play Mode to view active agent budgets and AI-LOD sleep rates.";
                    detailLine.style.display = DisplayStyle.None;
                    barBg.style.display = DisplayStyle.None;
                    return;
                }

                var s = sched.LastStats;
                primaryLine.text = $"Agents: {s.RegisteredCount}  ·  Ticked: {s.TickedCount}  ·  Sleeping: {s.SleepingCount}";
                detailLine.style.display = DisplayStyle.Flex;
                detailLine.text = $"Deferred by budget: {s.DeferredByBudgetCount}  ·  Tick time: {s.LastFrameElapsedMs:0.000} ms";

                if (s.RegisteredCount > 0)
                {
                    float pct = Mathf.Clamp01((float)s.TickedCount / s.RegisteredCount) * 100f;
                    barBg.style.display = DisplayStyle.Flex;
                    barFill.style.width = Length.Percent(pct);
                }
                else
                {
                    barBg.style.display = DisplayStyle.None;
                }
            }

            Refresh();
            root.schedule.Execute(Refresh).Every(200);
            return root;
        }
    }
}
