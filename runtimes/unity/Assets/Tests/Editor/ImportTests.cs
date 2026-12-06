using System;
using System.Collections;
using System.IO;
using System.Linq;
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

        [Serializable]
        private sealed class MemoryBaseline
        {
            public float[] button;
            public float[] counter;
        }

        // GH-46 AC-9: compare the actual editor layout with the memory backend observation.
        [UnityTest]
        public IEnumerator Gh46EditorGeometryAndOmissions()
        {
            var baselinePath = Environment.GetEnvironmentVariable("MORPH_GH46_UNITY_BASELINE");
            if (string.IsNullOrEmpty(baselinePath)) Assert.Ignore("Memory baseline was not supplied.");
            var baseline = JsonUtility.FromJson<MemoryBaseline>(File.ReadAllText(baselinePath));
            var tree = DocumentImporter.Instantiate(Fixtures + "behavior.uxml");
            var window = ScriptableObject.CreateInstance<FixtureWindow>();
            try
            {
                window.rootVisualElement.Add(tree);
                window.Show();
                yield return null;
                yield return null;
                var root = tree.Q("example");
                foreach (var entry in new[] { (Key: "button", Id: "example/open"), (Key: "counter", Id: "example/counter") })
                {
                    var rect = root.Q(entry.Id).layout;
                    var expected = entry.Key == "button" ? baseline.button : baseline.counter;
                    Assert.That(new[] { rect.x + root.layout.x, rect.y + root.layout.y, rect.width, rect.height }, Is.EqualTo(expected).Within(0.51f));
                }
                var diagnostics = DocumentImporter.ReadDiagnostics(Fixtures + "behavior.uxml");
                Assert.That(diagnostics.Any(item => item.NodeId == "example" && item.Field == "style.clip"), Is.True);
                Assert.That(diagnostics.Any(item => item.NodeId == "example/frame" && item.Field == "bind.image"), Is.True);
            }
            finally
            {
                window.Close();
            }
        }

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

        // GH-7 AC-3
        [Test]
        public void ReadsOptionalCapabilityDiagnostics()
        {
            var diagnostics = DocumentImporter.ReadDiagnostics(Fixtures + "behavior.uxml");
            Assert.That(diagnostics, Is.EquivalentTo(new[]
            {
                ("example", "style.clip", "Clipping is omitted from the UXML export."),
                ("example/frame", "bind.image", "Image binding is omitted from the UXML export."),
                ("example/panel-click", "events.click", "Only button click declarations are exported.")
            }));
            Assert.That(DocumentImporter.ReadDiagnostics(Fixtures + "no-diagnostics.uxml"), Is.Empty);
        }

        // GH-7 AC-1, AC-2, AC-3
        [UnityTest]
        public IEnumerator PreviewMenuShowsImportedTreeAndMetadata()
        {
            var selection = Selection.activeObject;
            EditorWindow preview = null;
            try
            {
                Selection.activeObject = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(Fixtures + "behavior.uxml");
                Assert.That(EditorApplication.ExecuteMenuItem("Assets/MorphUI/Open Preview"), Is.True);
                preview = Resources.FindObjectsOfTypeAll<EditorWindow>()
                    .Single(window => window.titleContent.text == "MorphUI Preview");
                yield return null;

                var root = preview.rootVisualElement;
                Assert.That(root.Q<Button>("example/open"), Is.Not.Null);
                var labels = root.Query<Label>().ToList().Select(label => label.text);
                Assert.That(labels.Any(text => text.Contains("events.click = inventory.open")), Is.True);
                Assert.That(labels.Any(text => text.Contains("style.clip: Clipping is omitted")), Is.True);
                foreach (var declaration in DocumentImporter.ReadDeclarations(
                    Fixtures + "behavior.uxml", DocumentImporter.Instantiate(Fixtures + "behavior.uxml")))
                {
                    var diagnostic = $"{declaration.NodeId}\n{declaration.Field}: Declaration is inactive in this preview.";
                    Assert.That(labels.Any(text => text.Contains(diagnostic)), Is.True, diagnostic);
                }
            }
            finally
            {
                if (preview != null) preview.Close();
                Selection.activeObject = selection;
            }
        }

        // GH-7 AC-1, AC-2
        [Test]
        public void ReportsMissingAndInvalidArtifacts()
        {
            WithScratchDocument(path =>
            {
                AssetDatabase.DeleteAsset(Path.ChangeExtension(path, ".uss"));
                var missingStyle = Assert.Throws<InvalidDataException>(() => DocumentImporter.Instantiate(path));
                Assert.That(missingStyle.Message, Does.Contain(".uss"));

                ImportText(Path.ChangeExtension(path, ".uss"), ".test { color: #ffffff; }");
                var tree = DocumentImporter.Instantiate(path);
                var missingEvents = Assert.Throws<InvalidDataException>(() => DocumentImporter.ReadDeclarations(path, tree));
                Assert.That(missingEvents.Message, Does.Contain(".events.json"));

                var events = Path.ChangeExtension(path, ".events.json");
                ImportText(events, "{\"example/open\":");
                var invalidEvents = Assert.Throws<InvalidDataException>(() => DocumentImporter.ReadDeclarations(path, tree));
                Assert.That(invalidEvents.Message, Does.Contain("Invalid JSON in " + events));
                var selection = Selection.activeObject;
                EditorWindow preview = null;
                try
                {
                    Selection.activeObject = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(path);
                    Assert.That(EditorApplication.ExecuteMenuItem("Assets/MorphUI/Open Preview"), Is.True);
                    preview = Resources.FindObjectsOfTypeAll<EditorWindow>()
                        .Single(window => window.titleContent.text == "MorphUI Preview");
                    Assert.That(preview.rootVisualElement.Q<HelpBox>()?.text, Does.Contain("Invalid JSON in " + events));
                }
                finally
                {
                    if (preview != null) preview.Close();
                    Selection.activeObject = selection;
                }

                ImportText(events, "{\"missing/id\":\"click\"}");
                var unknownId = Assert.Throws<InvalidDataException>(() => DocumentImporter.ReadDeclarations(path, tree));
                Assert.That(unknownId.Message, Does.Contain("Unknown element ID 'missing/id' in " + events));
            });
        }

        // GH-7 AC-2, AC-3
        [Test]
        public void LimitsMetadataSizeAndEntryCount()
        {
            WithScratchDocument(path =>
            {
                var events = Path.ChangeExtension(path, ".events.json");
                var bindings = Path.ChangeExtension(path, ".bindings.json");
                var tree = DocumentImporter.Instantiate(path);

                ImportText(events, "{\"example/open\":\"" + new string('a', 1024 * 1024) + "\"}");
                var tooLarge = Assert.Throws<InvalidDataException>(() => DocumentImporter.ReadDeclarations(path, tree));
                Assert.That(tooLarge.Message, Does.Contain("exceeds 1048576 bytes").And.Contains(events));

                ImportText(events, "{}");
                var declarations = string.Join(",", Enumerable.Range(0, 2049).Select(index => $"\"field{index}\":\"x\""));
                ImportText(bindings, "{\"example/frame\":{" + declarations + "}}");
                var tooMany = Assert.Throws<InvalidDataException>(() => DocumentImporter.ReadDeclarations(path, tree));
                Assert.That(tooMany.Message, Does.Contain("exceeds 2048 entries").And.Contains(bindings));
            });
        }

        // GH-32 AC-2
        [TestCase("inventory-24", 24)]
        [TestCase("inventory-100", 100)]
        public void ImportsSharedInventoryAndReportsDeclarationsAndDiagnostics(string fixture, int count)
        {
            var path = Fixtures + fixture + ".uxml";
            var tree = DocumentImporter.Instantiate(path);
            Assert.That(tree[0].name, Is.EqualTo("inventory/i0"));
            var slots = tree.Q("inventory/i0/npopup/ngrid-viewport/nslots");
            Assert.That(slots, Is.Not.Null);
            Assert.That(slots.childCount, Is.EqualTo(count));
            Assert.That(tree.styleSheets.Contains(AssetDatabase.LoadAssetAtPath<StyleSheet>(Fixtures + fixture + ".uss")), Is.True);
            Assert.That(DocumentImporter.ReadDeclarations(path, tree), Does.Contain(
                ("inventory/i0/npopup/nsort-options/nsort-0", "events.click", "sort:name")));
            Assert.That(DocumentImporter.ReadDiagnostics(path).Any(d =>
                d.NodeId == "inventory/i0/npopup/ngrid-viewport" && d.Field == "style.clip"), Is.True);
            Assert.That(DocumentImporter.ReadDiagnostics(path).Any(d =>
                d.NodeId == "inventory/i0/npopup/ngrid-viewport/nslots/nslot-0/nicon" && d.Field == "bind.image"), Is.True);
        }

        // GH-32 AC-2
        [Test]
        public void ImportsSharedHudAndReportsBindings()
        {
            var path = Fixtures + "hud.uxml";
            var tree = DocumentImporter.Instantiate(path);
            Assert.That(tree[0].name, Is.EqualTo("hud/i0"));
            Assert.That(tree[0].Children().Select(child => child.name), Is.EqualTo(new[] {
                "hud/i0/nportrait", "hud/i0/nhealth", "hud/i0/nresources", "hud/i0/ninventory", "hud/i0/ncorner" }));
            Assert.That(tree.styleSheets.Contains(AssetDatabase.LoadAssetAtPath<StyleSheet>(Fixtures + "hud.uss")), Is.True);
            Assert.That(DocumentImporter.ReadDeclarations(path, tree), Does.Contain(
                ("hud/i0/nhealth/nhp", "bind.text", "HP {hp} / 100")));
            Assert.That(DocumentImporter.ReadDeclarations(path, tree), Does.Contain(
                ("hud/i0/nhealth/nhealth-fill", "bind.width", "hpRatio")));
            Assert.That(DocumentImporter.ReadDeclarations(path, tree), Does.Contain(
                ("hud/i0/ninventory", "bind.visible", "inventoryButtonVisible")));
        }
        // GH-32 AC-2
        [UnityTest]
        public IEnumerator ImportsSharedInventoryResolvedStyle([ValueSource(nameof(InventoryFixtures))] string fixture)
        {
            var tree = DocumentImporter.Instantiate(Fixtures + fixture + ".uxml");
            var window = ScriptableObject.CreateInstance<FixtureWindow>();
            try
            {
                window.ShowUtility();
                window.rootVisualElement.Add(tree);
                var popup = tree.Q("inventory/i0/npopup");
                Assert.That(popup, Is.Not.Null);
                for (var i = 0; i < 30 && popup.resolvedStyle.backgroundImage.texture == null; i++)
                {
                    window.Repaint();
                    yield return null;
                }
                var style = popup.resolvedStyle;
                Assert.That(style.backgroundImage.texture, Is.Not.Null);
                Assert.That(style.backgroundImage.texture.name, Is.EqualTo("panel-frame-small"));
                Assert.That(new[] { style.unitySliceLeft, style.unitySliceTop, style.unitySliceRight, style.unitySliceBottom },
                    Is.EqualTo(new[] { 43, 60, 43, 55 }));
            }
            finally
            {
                window.Close();
            }
        }

        private static readonly string[] InventoryFixtures = { "inventory-24", "inventory-100" };
        private static void WithScratchDocument(Action<string> test)
        {
            const string generated = "Assets/MorphGenerated";
            var folder = generated + "/" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder(generated, Path.GetFileName(folder));
            var path = folder + "/sample.uxml";
            try
            {
                Assert.That(AssetDatabase.CopyAsset(Fixtures + "behavior.uxml", path), Is.True);
                ImportText(Path.ChangeExtension(path, ".uss"), ".test { color: #ffffff; }");
                test(path);
            }
            finally
            {
                AssetDatabase.DeleteAsset(folder);
            }
        }

        private static void ImportText(string path, string text)
        {
            File.WriteAllText(path, text);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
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



