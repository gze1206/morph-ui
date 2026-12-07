using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace MorphUI.Editor.Tests
{
    public sealed class Gh32EvidenceTests
    {
        // GH-32 AC-2: record the imported hierarchy and resolved editor geometry.
        [UnityTest]
        public IEnumerator DumpImportedGeometry()
        {
            var output = Environment.GetEnvironmentVariable("MORPH_GH32_DUMP");
            if (string.IsNullOrEmpty(output)) Assert.Ignore("MORPH_GH32_DUMP was not supplied.");
            var text = new StringBuilder();
            foreach (var fixture in new[] { "inventory-24", "inventory-100", "hud" })
            {
                var window = ScriptableObject.CreateInstance<FixtureWindow>();
                try
                {
                    var tree = DocumentImporter.Instantiate("Assets/MorphGenerated/Documents/" + fixture + ".uxml");
                    Assert.That(tree.childCount, Is.GreaterThan(0));
                    window.rootVisualElement.Add(tree);
                    window.ShowUtility();
                    yield return null;
                    yield return null;
                    text.AppendLine("fixture=" + fixture);
                    Dump(tree, 0, text);
                }
                finally { window.Close(); }
            }
            File.WriteAllText(output, text.ToString());
        }

        private static void Dump(VisualElement element, int depth, StringBuilder output)
        {
            var local = element.layout;
            var world = element.worldBound;
            output.Append(' ', depth * 2).Append(element.GetType().Name).Append(" name=").Append(element.name)
                .Append(" local=").Append(RectText(local)).Append(" world=").AppendLine(RectText(world));
            foreach (var child in element.Children()) Dump(child, depth + 1, output);
        }

        private static string RectText(Rect rect) => string.Format(CultureInfo.InvariantCulture,
            "({0:F2},{1:F2},{2:F2},{3:F2})", rect.x, rect.y, rect.width, rect.height);
    }
}
