using System.Collections;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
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

            var tree = DocumentImporter.Instantiate(path + ".uxml");
            Assert.That(tree.childCount, Is.EqualTo(1));
            Assert.That(tree[0].name, Is.EqualTo("example"));
            Assert.That(tree.styleSheets.Contains(sheet), Is.True);
        }

        // GH-7 AC-2
        [Test]
        public void ReadsClickAndBindingDeclarationsByNodeId()
        {
            var path = Fixtures + "behavior.uxml";
            var tree = DocumentImporter.Instantiate(path);
            var declarations = DocumentImporter.ReadDeclarations(path, tree);
            Assert.That(declarations, Is.EquivalentTo(new[]
            {
                ("example/open", "events.click", "inventory.open"),
                ("example/empty-click", "events.click", ""),
                ("example/frame", "bind.width", "ratio"),
                ("example/frame", "bind.visible", "open"),
                ("example/counter", "bind.text", "Gold {gold} {missing}")
            }));
        }

        // GH-7 AC-2
        [UnityTest]
        public IEnumerator ResolvesFixtureHierarchyGeometryAndStyles()
        {
            var wire = DocumentImporter.Instantiate(Fixtures + "wire.uxml");
            var nested = wire[0][0];
            Assert.That(nested.name, Is.EqualTo("wire%20contract/i0/i0"));
            Assert.That(nested[0].name, Is.EqualTo("wire%20contract/i0/i0/na%2Fb"));
            Assert.That(nested[1].name, Is.EqualTo("wire%20contract/i0/i0/i1"));

            var behavior = DocumentImporter.Instantiate(Fixtures + "behavior.uxml");
            var hud = DocumentImporter.Instantiate(Fixtures + "hud.uxml");
            var window = ScriptableObject.CreateInstance<FixtureWindow>();
            try
            {
                window.ShowUtility();
                window.rootVisualElement.Add(behavior);
                window.rootVisualElement.Add(hud);
                var frame = behavior.Q("example/frame");
                for (var i = 0; i < 30 && frame.resolvedStyle.backgroundImage.texture == null; i++)
                {
                    window.Repaint();
                    yield return null;
                }

                var root = behavior.Q("example");
                var boundary = root.Q("example/boundary");
                Assert.That(root.layout, Is.EqualTo(new Rect(3, 4, 100, 100)));
                Assert.That(boundary.layout.x, Is.EqualTo(-1.5f).Within(0.5f / EditorGUIUtility.pixelsPerPoint + 0.01f));
                Assert.That(boundary.layout.position.y, Is.EqualTo(101));
                Assert.That(boundary.layout.size, Is.EqualTo(Vector2.zero));
                Assert.That(frame.layout, Is.EqualTo(new Rect(5, 9, 40, 20)));
                Assert.That(frame.resolvedStyle.backgroundImage.texture, Is.Not.Null);
                Assert.That(frame.resolvedStyle.backgroundImage.texture.name, Is.EqualTo("button"));
                var style = frame.resolvedStyle;
                Assert.That(new[] { style.unitySliceLeft, style.unitySliceTop, style.unitySliceRight, style.unitySliceBottom },
                    Is.EqualTo(new[] { 1, 2, 3, 4 }));
                var button = root.Q<Button>("example/open");
                Assert.That(button.text, Is.EqualTo("Open"));
                Assert.That(button.layout, Is.EqualTo(new Rect(10, 65, 60, 30)));
                var counter = root.Q<Label>("example/counter");
                Assert.That(counter.text, Is.EqualTo("Gold"));
                Assert.That(counter.layout, Is.EqualTo(new Rect(10, 39, 60, 20)));
                var gold = hud.Q<Label>("hud/i0/nresources/ngold");
                Assert.That(gold.resolvedStyle.fontSize, Is.EqualTo(34));
                Assert.That((Color32)gold.resolvedStyle.color, Is.EqualTo(new Color32(255, 229, 154, 255)));
                var inventoryLabel = hud.Q<Label>("hud/i0/ninventory/i0");
                Assert.That(inventoryLabel.layout, Is.EqualTo(new Rect(0, 100, 360, 40)));
            }
            finally
            {
                window.Close();
            }
        }
    }

    internal sealed class FixtureWindow : EditorWindow { }
}
