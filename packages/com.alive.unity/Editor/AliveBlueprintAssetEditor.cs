#nullable enable
using System;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Unity.Editor
{
    /// <summary>
    /// Inspector for <see cref="AliveBlueprintAsset"/> with a direct shortcut into Graph Studio
    /// and a collapsible raw serialized tree for advanced debugging.
    /// </summary>
    [CustomEditor(typeof(AliveBlueprintAsset))]
    public sealed class AliveBlueprintAssetEditor : UnityEditor.Editor
    {
        public override VisualElement CreateInspectorGUI()
        {
            var root = new VisualElement();
            root.AddToClassList("alive-window");
            root.AddToClassList("alive-inspector-root");
            AliveStudioStyle.ApplyTheme(root);

            var card = new VisualElement();
            card.AddToClassList("alive-section-card");

            var header = new VisualElement
            {
                style =
                {
                    flexDirection = FlexDirection.Row,
                    alignItems = Align.Center,
                    justifyContent = Justify.SpaceBetween,
                    marginBottom = 8
                }
            };
            var title = new Label("AI Blueprint");
            title.AddToClassList("alive-section-title");
            title.style.marginBottom = 0;

            var summaryBadge = new Label();
            summaryBadge.AddToClassList("alive-badge-pill");
            summaryBadge.style.backgroundColor = new Color(0.14f, 0.21f, 0.32f, 1f);
            summaryBadge.style.color = new Color(0.84f, 0.91f, 1f, 1f);
            header.Add(title);
            header.Add(summaryBadge);
            card.Add(header);

            var descLabel = new Label
            {
                style =
                {
                    fontSize = 10.5f,
                    color = new Color(0.62f, 0.68f, 0.78f),
                    whiteSpace = WhiteSpace.Normal,
                    marginBottom = 8
                }
            };
            card.Add(descLabel);

            var openBtn = new Button(() =>
            {
                Selection.activeObject = target;
                EditorApplication.ExecuteMenuItem("Window/Alive/Graph Studio");
            })
            {
                text = "Open in Graph Studio"
            };
            openBtn.AddToClassList("alive-primary-btn");
            card.Add(openBtn);

            var actionsRow = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            Button? clearBtn = null;
            var changeBtn = new Button(() => ShowNodeTypeMenu(type =>
            {
                serializedObject.Update();
                var prop = serializedObject.FindProperty("rootNode");
                prop.managedReferenceValue = Activator.CreateInstance(type);
                serializedObject.ApplyModifiedProperties();
                EditorUtility.SetDirty(target);
                RefreshSummary();
            }))
            {
                text = "Change Root Node..."
            };
            changeBtn.AddToClassList("alive-secondary-btn");
            changeBtn.style.flexGrow = 1;
            changeBtn.style.marginBottom = 0;
            changeBtn.style.marginRight = 4;

            clearBtn = new Button(() =>
            {
                serializedObject.Update();
                var prop = serializedObject.FindProperty("rootNode");
                prop.managedReferenceValue = null;
                serializedObject.ApplyModifiedProperties();
                EditorUtility.SetDirty(target);
                RefreshSummary();
            })
            {
                text = "Clear"
            };
            clearBtn.AddToClassList("alive-secondary-btn");
            clearBtn.AddToClassList("alive-btn-danger");
            clearBtn.style.width = 68;
            clearBtn.style.marginBottom = 0;

            actionsRow.Add(changeBtn);
            actionsRow.Add(clearBtn);
            card.Add(actionsRow);
            root.Add(card);

            var rawFoldout = new Foldout
            {
                text = "Serialized Tree (Advanced)",
                value = false
            };
            rawFoldout.style.marginTop = 4;
            var rootPropField = new PropertyField(serializedObject.FindProperty("rootNode"), "Root Node");
            rootPropField.Bind(serializedObject);
            rawFoldout.Add(rootPropField);
            root.Add(rawFoldout);

            void RefreshSummary()
            {
                var bp = target as AliveBlueprintAsset;
                if (bp != null && bp.RootNode != null)
                {
                    string typeName = ObjectNames.NicifyVariableName(bp.RootNode.GetType().Name.Replace("NodeModel", string.Empty));
                    summaryBadge.text = typeName;
                    descLabel.text = $"Root node id: {bp.RootNode.NodeId.Value}";
                    if (clearBtn != null) clearBtn.style.display = DisplayStyle.Flex;
                }
                else
                {
                    summaryBadge.text = "Empty";
                    descLabel.text = "No root node assigned yet. Open in Graph Studio to choose a starting node.";
                    if (clearBtn != null) clearBtn.style.display = DisplayStyle.None;
                }
            }

            RefreshSummary();
            root.TrackSerializedObjectValue(serializedObject, _ => RefreshSummary());
            return root;
        }

        private static void ShowNodeTypeMenu(Action<Type> onSelected)
        {
            var menu = new GenericMenu();
            var types = TypeCache.GetTypesDerivedFrom<ActivityNodeModel>()
                .Where(t => !t.IsAbstract && !t.IsGenericType && t.GetConstructor(Type.EmptyTypes) != null)
                .OrderBy(t => t.Name, StringComparer.Ordinal);

            foreach (var type in types)
            {
                var captured = type;
                string label = ObjectNames.NicifyVariableName(captured.Name.Replace("NodeModel", string.Empty));
                menu.AddItem(new GUIContent(label), false, () => onSelected(captured));
            }

            menu.ShowAsContext();
        }
    }
}
