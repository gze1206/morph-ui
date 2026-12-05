using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace MorphUI.Editor
{
    internal sealed class PreviewWindow : EditorWindow
    {
        [SerializeField] private VisualTreeAsset document;

        [MenuItem("Assets/MorphUI/Open Preview", true)]
        private static bool CanOpen() => Selection.activeObject is VisualTreeAsset;

        [MenuItem("Assets/MorphUI/Open Preview")]
        private static void Open()
        {
            var window = GetWindow<PreviewWindow>("MorphUI Preview");
            window.document = (VisualTreeAsset)Selection.activeObject;
            window.RefreshPreview();
        }

        private void CreateGUI() => RefreshPreview();

        private void RefreshPreview()
        {
            rootVisualElement.Clear();
            if (document == null) return;

            try
            {
                var path = AssetDatabase.GetAssetPath(document);
                var tree = DocumentImporter.Instantiate(path);
                var declarations = DocumentImporter.ReadDeclarations(path, tree);
                var diagnostics = DocumentImporter.ReadDiagnostics(path);

                var preview = new ScrollView(ScrollViewMode.VerticalAndHorizontal);
                tree[0].RegisterCallback<GeometryChangedEvent>(change =>
                {
                    tree.style.width = Mathf.Max(0, change.newRect.xMax);
                    tree.style.height = Mathf.Max(0, change.newRect.yMax);
                });
                preview.Add(tree);

                var details = new ScrollView();
                if (declarations.Count > 0)
                    details.Add(new HelpBox("Event and binding declarations are shown as metadata and are inactive in this preview.",
                        HelpBoxMessageType.Info));
                var text = declarations.Count == 0
                    ? "No event or binding declarations."
                    : string.Join("\n", declarations.Select(entry => $"{entry.NodeId}\n{entry.Field} = {entry.Value}"));
                details.Add(new Label(text) { enableRichText = false, style = { whiteSpace = WhiteSpace.Normal } });
                foreach (var diagnostic in diagnostics)
                    details.Add(new Label($"{diagnostic.NodeId}\n{diagnostic.Field}: {diagnostic.Reason}")
                        { enableRichText = false, style = { whiteSpace = WhiteSpace.Normal } });

                var split = new TwoPaneSplitView(0, 300, TwoPaneSplitViewOrientation.Horizontal);
                split.Add(details);
                split.Add(preview);
                rootVisualElement.Add(split);
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidDataException)
            {
                rootVisualElement.Add(new HelpBox(error.Message, HelpBoxMessageType.Error));
            }
        }
    }
}
