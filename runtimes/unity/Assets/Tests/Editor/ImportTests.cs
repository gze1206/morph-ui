using System;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine.UIElements;

namespace MorphUI.Editor.Tests
{
    public sealed class ImportTests
    {
        private const string Fixtures = "Assets/MorphGenerated/Documents/";

        // GH-7 AC-1
        [Test]
        public void InstantiateNativeTreeAndAttachStyleSheet()
        {
            var path = Fixtures + "behavior";
            var document = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(path + ".uxml");
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(path + ".uss");
            Assert.That(document, Is.Not.Null);
            Assert.That(sheet, Is.Not.Null);

            var importer = Type.GetType("MorphUI.Editor.DocumentImporter, MorphUI.Editor");
            Assert.That(importer, Is.Not.Null, "Unity document importer is missing");
            var tree = (VisualElement)importer.GetMethod("Instantiate", BindingFlags.Public | BindingFlags.Static)
                .Invoke(null, new object[] { path + ".uxml" });
            Assert.That(tree.childCount, Is.EqualTo(1));
            Assert.That(tree[0].name, Is.EqualTo("example"));
            Assert.That(tree.styleSheets.Contains(sheet), Is.True);
        }
    }
}
