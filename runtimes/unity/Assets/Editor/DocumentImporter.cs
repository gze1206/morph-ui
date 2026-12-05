using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace MorphUI.Editor
{
    public static class DocumentImporter
    {
        public static TemplateContainer Instantiate(string uxmlPath)
        {
            if (string.IsNullOrEmpty(uxmlPath) || !uxmlPath.StartsWith("Assets/", StringComparison.Ordinal)
                || !uxmlPath.EndsWith(".uxml", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Select a UXML asset under Assets/.", nameof(uxmlPath));

            var document = Load<VisualTreeAsset>(uxmlPath);
            var styleSheet = Load<StyleSheet>(Path.ChangeExtension(uxmlPath, ".uss"));
            var tree = document.Instantiate();
            if (tree.childCount != 1)
                throw new InvalidDataException($"Expected one root element in {uxmlPath}.");

            tree.styleSheets.Add(styleSheet);
            return tree;
        }

        private static T Load<T>(string path) where T : UnityEngine.Object
        {
            return AssetDatabase.LoadAssetAtPath<T>(path)
                ?? throw new InvalidDataException($"Could not load {typeof(T).Name} at {path}.");
        }
    }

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
                rootVisualElement.Add(DocumentImporter.Instantiate(AssetDatabase.GetAssetPath(document)));
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidDataException)
            {
                rootVisualElement.Add(new HelpBox(error.Message, HelpBoxMessageType.Error));
            }
        }
    }
}
