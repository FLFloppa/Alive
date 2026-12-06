#nullable enable
using System;
using Alive.Editor.Graph;
using Alive.Unity;
using Alive.Unity.Editor;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Unity.Authoring.Editor
{
    /// <summary>
    /// Extensible Custom Inspector for UtilitySelectorNodeModel (auto-discovered via TypeCache):
    /// renders Selection Policy, Score Modifiers, and clean option cards with live Painter2D Response Curve
    /// sparkline previews — eliminating nested collapsed Foldout clutter!
    /// </summary>
    public sealed class UtilityInspectorRenderer : INodeInspectorRenderer
    {
        public Type NodeModelType => typeof(UtilitySelectorNodeModel);

        public VisualElement CreateInspector(ActivityNodeModel node, SerializedProperty nodeProperty, Action onChanged)
        {
            var util = (UtilitySelectorNodeModel)node;
            var so = nodeProperty.serializedObject;
            var root = new VisualElement();
            root.style.flexDirection = FlexDirection.Column;

            // 1. Selector Settings Card
            var settingsCard = new VisualElement();
            settingsCard.AddToClassList("alive-section-card");

            var settingsTitle = new Label("Selector & Policy");
            settingsTitle.AddToClassList("alive-section-title");
            settingsCard.Add(settingsTitle);

            AddBoundProp(settingsCard, nodeProperty, "nodeId", so, onChanged);
            AddBoundProp(settingsCard, nodeProperty, "minThreshold", so, onChanged);
            AddBoundProp(settingsCard, nodeProperty, "selectionPolicy", so, onChanged);
            AddBoundProp(settingsCard, nodeProperty, "scoreModifiers", so, onChanged);
            root.Add(settingsCard);

            // 2. Options Header + "+ Option" Button
            var optHeader = new VisualElement();
            optHeader.style.flexDirection = FlexDirection.Row;
            optHeader.style.alignItems = Align.Center;
            optHeader.style.justifyContent = Justify.SpaceBetween;
            optHeader.style.marginTop = 4;
            optHeader.style.marginBottom = 4;

            var optTitle = new Label($"Utility Options ({util.Options.Count})");
            optTitle.AddToClassList("alive-section-title");
            optTitle.style.marginBottom = 0;
            optHeader.Add(optTitle);

            var addOptBtn = new Button(() =>
            {
                Undo.RecordObject(so.targetObject, "Add Utility Option");
                util.Options.Add(new UtilityOptionEntryModel
                {
                    optionId = $"Option {util.Options.Count + 1}",
                    weight = 1f,
                    inertiaBonus = 0.1f
                });
                onChanged();
            })
            { text = "+ Option" };
            addOptBtn.AddToClassList("alive-mini-btn");
            optHeader.Add(addOptBtn);
            root.Add(optHeader);

            var optionsProp = nodeProperty.FindPropertyRelative("options");
            if (optionsProp != null && optionsProp.isArray)
            {
                for (int i = 0; i < optionsProp.arraySize; i++)
                {
                    int idx = i;
                    var optProp = optionsProp.GetArrayElementAtIndex(i);
                    var optModel = i < util.Options.Count ? util.Options[i] : null;
                    root.Add(BuildOptionCard(util, optModel, optProp, idx, so, onChanged));
                }
            }

            return root;
        }

        private static VisualElement BuildOptionCard(
            UtilitySelectorNodeModel util,
            UtilityOptionEntryModel? optModel,
            SerializedProperty optProp,
            int index,
            SerializedObject so,
            Action onChanged)
        {
            var card = new VisualElement();
            card.AddToClassList("alive-section-card");
            card.style.borderLeftWidth = 2;
            card.style.borderLeftColor = AliveStudioStyle.RoleFlow;

            // Top row: Name + Weight/Inertia pills + Delete
            var top = new VisualElement();
            top.style.flexDirection = FlexDirection.Row;
            top.style.alignItems = Align.Center;
            top.style.marginBottom = 4;

            var idProp = optProp.FindPropertyRelative("optionId");
            if (idProp != null)
            {
                var nameField = new TextField { value = idProp.stringValue };
                nameField.AddToClassList("alive-no-label");
                nameField.style.flexGrow = 1;
                nameField.style.marginRight = 6;
                nameField.style.unityFontStyleAndWeight = FontStyle.Bold;
                nameField.RegisterValueChangedCallback(evt =>
                {
                    so.Update();
                    var p = so.FindProperty(idProp.propertyPath);
                    if (p != null)
                    {
                        p.stringValue = evt.newValue;
                        so.ApplyModifiedProperties();
                        EditorUtility.SetDirty(so.targetObject);
                    }
                });
                top.Add(nameField);
            }

            var delBtn = new Button(() =>
            {
                if (index < util.Options.Count)
                {
                    Undo.RecordObject(so.targetObject, "Remove Utility Option");
                    util.Options.RemoveAt(index);
                    onChanged();
                }
            })
            { text = "×", tooltip = "Remove option" };
            delBtn.AddToClassList("alive-mini-btn");
            delBtn.AddToClassList("alive-btn-danger");
            delBtn.style.marginRight = 0;
            top.Add(delBtn);
            card.Add(top);

            // Sparkline Response Curve Previews for any FloatFactCurve / Distance consideration!
            if (optModel != null && optModel.considerations.Count > 0)
            {
                var sparkRow = new VisualElement();
                sparkRow.style.flexDirection = FlexDirection.Row;
                sparkRow.style.flexWrap = Wrap.Wrap;
                sparkRow.style.marginBottom = 5;

                int curvesShown = 0;
                for (int c = 0; c < optModel.considerations.Count; c++)
                {
                    var cons = optModel.considerations[c];
                    if (cons is FloatFactCurveConsiderationModel fcm)
                    {
                        sparkRow.Add(CreateCurveSparkline(fcm.fact.ShortLabel, fcm.responseCurve, AliveStudioStyle.RoleAction));
                        curvesShown++;
                    }
                    else if (cons is DistanceConsiderationModel dcm)
                    {
                        sparkRow.Add(CreateCurveSparkline($"Dist({dcm.targetPositionFact.ShortLabel})", dcm.responseCurve, AliveStudioStyle.RoleSense));
                        curvesShown++;
                    }
                }

                if (curvesShown > 0)
                {
                    card.Add(sparkRow);
                }
            }

            // Compact numeric row: Weight | Inertia | Cooldown
            var nums = new VisualElement();
            nums.style.flexDirection = FlexDirection.Row;
            nums.style.marginBottom = 4;
            AddCompactFloat(nums, optProp, "weight", "Wt", so);
            AddCompactFloat(nums, optProp, "inertiaBonus", "Inertia", so);
            AddCompactDouble(nums, optProp, "cooldownSeconds", "CD", so);
            card.Add(nums);

            // Considerations & Tags (collapsible, expanded by default if <= 2 options)
            var detailsFold = new Foldout
            {
                text = $"Considerations ({optModel?.considerations.Count ?? 0}) & Tags",
                value = util.Options.Count <= 2
            };
            AddBoundProp(detailsFold, optProp, "considerations", so, onChanged);
            AddBoundProp(detailsFold, optProp, "optionTags", so, onChanged);
            card.Add(detailsFold);

            return card;
        }

        private static VisualElement CreateCurveSparkline(string label, AnimationCurve? curve, Color accent)
        {
            var box = new VisualElement();
            box.style.width = 128;
            box.style.marginRight = 6;
            box.style.marginBottom = 4;
            box.style.paddingLeft = 5;
            box.style.paddingRight = 5;
            box.style.paddingTop = 3;
            box.style.paddingBottom = 4;
            box.style.backgroundColor = new Color(0.08f, 0.10f, 0.14f);
            box.style.borderTopWidth = 1;
            box.style.borderBottomWidth = 1;
            box.style.borderLeftWidth = 1;
            box.style.borderRightWidth = 1;
            var bc = new Color(0.18f, 0.22f, 0.30f);
            box.style.borderTopColor = bc;
            box.style.borderBottomColor = bc;
            box.style.borderLeftColor = bc;
            box.style.borderRightColor = bc;
            box.style.borderTopLeftRadius = 5;
            box.style.borderTopRightRadius = 5;
            box.style.borderBottomLeftRadius = 5;
            box.style.borderBottomRightRadius = 5;

            var lbl = new Label(string.IsNullOrWhiteSpace(label) ? "Curve" : label);
            lbl.style.fontSize = 9;
            lbl.style.color = new Color(0.70f, 0.77f, 0.88f);
            lbl.style.overflow = Overflow.Hidden;
            lbl.style.textOverflow = TextOverflow.Ellipsis;
            lbl.style.whiteSpace = WhiteSpace.NoWrap;
            lbl.style.marginBottom = 2;
            box.Add(lbl);

            var plot = new VisualElement();
            plot.style.height = 30;
            plot.generateVisualContent += mgc =>
            {
                float w = plot.resolvedStyle.width;
                float h = plot.resolvedStyle.height;
                if (w <= 4f || h <= 4f) return;

                var p = mgc.painter2D;
                // Midline guide
                p.strokeColor = new Color(0.24f, 0.28f, 0.36f, 0.5f);
                p.lineWidth = 1f;
                p.BeginPath();
                p.MoveTo(new Vector2(0f, h * 0.5f));
                p.LineTo(new Vector2(w, h * 0.5f));
                p.Stroke();

                var c = curve ?? AnimationCurve.Linear(0f, 0f, 1f, 1f);
                const int samples = 24;

                // Soft translucent area fill under curve
                p.fillColor = new Color(accent.r, accent.g, accent.b, 0.18f);
                p.BeginPath();
                p.MoveTo(new Vector2(0f, h));
                for (int s = 0; s <= samples; s++)
                {
                    float t = s / (float)samples;
                    float y = Mathf.Clamp01(c.Evaluate(t));
                    p.LineTo(new Vector2(t * w, (1f - y) * (h - 3f) + 1.5f));
                }

                p.LineTo(new Vector2(w, h));
                p.ClosePath();
                p.Fill();

                // Crisp curve stroke
                p.strokeColor = accent;
                p.lineWidth = 1.8f;
                p.BeginPath();
                for (int s = 0; s <= samples; s++)
                {
                    float t = s / (float)samples;
                    float y = Mathf.Clamp01(c.Evaluate(t));
                    var pt = new Vector2(t * w, (1f - y) * (h - 3f) + 1.5f);
                    if (s == 0) p.MoveTo(pt);
                    else p.LineTo(pt);
                }

                p.Stroke();
            };
            box.Add(plot);
            return box;
        }

        private static void AddCompactFloat(VisualElement row, SerializedProperty parent, string name, string label, SerializedObject so)
        {
            var prop = parent.FindPropertyRelative(name);
            if (prop == null) return;
            var f = new FloatField(label) { value = prop.floatValue };
            f.AddToClassList("alive-compact-field");
            f.style.flexGrow = 1;
            f.style.marginRight = 4;
            string path = prop.propertyPath;
            f.RegisterValueChangedCallback(evt =>
            {
                so.Update();
                var p = so.FindProperty(path);
                if (p != null) { p.floatValue = evt.newValue; so.ApplyModifiedProperties(); EditorUtility.SetDirty(so.targetObject); }
            });
            row.Add(f);
        }

        private static void AddCompactDouble(VisualElement row, SerializedProperty parent, string name, string label, SerializedObject so)
        {
            var prop = parent.FindPropertyRelative(name);
            if (prop == null) return;
            var f = new DoubleField(label) { value = prop.doubleValue };
            f.AddToClassList("alive-compact-field");
            f.style.flexGrow = 1;
            string path = prop.propertyPath;
            f.RegisterValueChangedCallback(evt =>
            {
                so.Update();
                var p = so.FindProperty(path);
                if (p != null) { p.doubleValue = Math.Max(0.0, evt.newValue); so.ApplyModifiedProperties(); EditorUtility.SetDirty(so.targetObject); }
            });
            row.Add(f);
        }

        private static void AddBoundProp(VisualElement host, SerializedProperty parent, string childName, SerializedObject so, Action onChanged)
        {
            var prop = parent.FindPropertyRelative(childName);
            if (prop == null) return;
            var pf = new PropertyField(prop);
            pf.style.marginBottom = 3;
            pf.Bind(so);
            bool initialFired = false;
            pf.RegisterCallback<SerializedPropertyChangeEvent>(_ =>
            {
                if (!initialFired) { initialFired = true; return; }
                if (so.ApplyModifiedProperties())
                {
                    EditorUtility.SetDirty(so.targetObject);
                }
            });
            host.Add(pf);
        }
    }
}
