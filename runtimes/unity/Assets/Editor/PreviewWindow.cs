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
                var inactive = declarations.Select(entry =>
                    (entry.NodeId, entry.Field, Reason: "Declaration is inactive in this preview."));
                var diagnostics = DocumentImporter.ReadDiagnostics(path).Concat(inactive);

                var preview = new ScrollView(ScrollViewMode.VerticalAndHorizontal);
                tree[0].RegisterCallback<GeometryChangedEvent>(change =>
                {
                    tree.style.width = Mathf.Max(0, change.newRect.xMax);
                    tree.style.height = Mathf.Max(0, change.newRect.yMax);
                });
                preview.Add(tree);

                var details = new ScrollView();
                var text = declarations.Count == 0
                    ? "No event or binding declarations."
                    : string.Join("\n", declarations.Select(entry => $"{entry.NodeId}\n{entry.Field} = {entry.Value}"));
                details.Add(PlainLabel(text));
                var diagnosticText = string.Join("\n\n",
                    diagnostics.Select(entry => $"{entry.NodeId}\n{entry.Field}: {entry.Reason}"));
                if (diagnosticText.Length > 0)
                    details.Add(PlainLabel("Diagnostics\n\n" + diagnosticText));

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

        private static Label PlainLabel(string text) =>
            new Label(text) { enableRichText = false, style = { whiteSpace = WhiteSpace.Normal } };
    }
}
