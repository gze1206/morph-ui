using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace MorphUI.Editor
{
    public static class DocumentImporter
    {
        private const int MaxMetadataBytes = 1024 * 1024;
        private const int MaxMetadataEntries = 2048;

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
            tree.Query<VisualElement>().ForEach(element =>
            {
                if (string.IsNullOrEmpty(element.name) || !(element is Label || element is Button)) return;

                // Unity's editor theme adds offsets to native controls. UIL already sets their coordinates.
                element.style.marginLeft = 0;
                element.style.marginTop = 0;
                element.style.marginRight = 0;
                element.style.marginBottom = 0;
                if (element.childCount == 0) return;

                element.style.borderLeftWidth = 0;
                element.style.borderTopWidth = 0;
                element.style.borderRightWidth = 0;
                element.style.borderBottomWidth = 0;
            });
            return tree;
        }

        private static T Load<T>(string path) where T : UnityEngine.Object
        {
            return AssetDatabase.LoadAssetAtPath<T>(path)
                ?? throw new InvalidDataException($"Could not load {typeof(T).Name} at {path}.");
        }

        public static IReadOnlyList<(string NodeId, string Field, string Value)> ReadDeclarations(
            string uxmlPath, TemplateContainer tree)
        {
            var eventsPath = Path.ChangeExtension(uxmlPath, ".events.json");
            var bindingsPath = Path.ChangeExtension(uxmlPath, ".bindings.json");
            var declarations = new List<(string, string, string)>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            tree.Query<VisualElement>().ForEach(element =>
            {
                if (!string.IsNullOrEmpty(element.name)) ids.Add(element.name);
            });
            foreach (var entry in ReadObject(eventsPath).Properties())
            {
                RequireNode(ids, entry.Name, eventsPath);
                declarations.Add((entry.Name, "events.click", ReadString(entry.Value, eventsPath)));
            }
            foreach (var entry in ReadObject(bindingsPath).Properties())
            {
                RequireNode(ids, entry.Name, bindingsPath);
                if (!(entry.Value is JObject fields))
                    throw new InvalidDataException($"Expected a binding object for {entry.Name} in {bindingsPath}.");

                CheckEntryCount(declarations.Count + fields.Count, bindingsPath);
                foreach (var field in fields.Properties())
                    declarations.Add((entry.Name, "bind." + field.Name, ReadString(field.Value, bindingsPath)));
            }
            return declarations;
        }

        private static void RequireNode(HashSet<string> ids, string id, string path)
        {
            if (!ids.Contains(id))
                throw new InvalidDataException($"Unknown element ID '{id}' in {path}.");
        }

        private static JObject ReadObject(string path)
        {
            if (!(ReadJson(Load<TextAsset>(path), path) is JObject obj))
                throw new InvalidDataException($"Expected a JSON object in {path}.");
            CheckEntryCount(obj.Count, path);
            return obj;
        }

        public static IReadOnlyList<(string NodeId, string Field, string Reason)> ReadDiagnostics(string uxmlPath)
        {
            var path = Path.ChangeExtension(uxmlPath, ".diagnostics.json");
            var asset = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
            if (asset == null) return Array.Empty<(string, string, string)>();
            if (!(ReadJson(asset, path) is JArray entries))
                throw new InvalidDataException($"Expected a JSON array in {path}.");

            CheckEntryCount(entries.Count, path);
            var diagnostics = new List<(string, string, string)>();
            foreach (var entry in entries)
            {
                if (!(entry is JObject obj))
                    throw new InvalidDataException($"Expected a diagnostic object in {path}.");
                diagnostics.Add((ReadString(obj["id"], path), ReadString(obj["field"], path), ReadString(obj["reason"], path)));
            }
            return diagnostics;
        }

        private static JToken ReadJson(TextAsset asset, string path)
        {
            if (asset.dataSize > MaxMetadataBytes)
                throw new InvalidDataException($"Metadata in {path} exceeds {MaxMetadataBytes} bytes.");

            try
            {
                using var reader = new JsonTextReader(new StringReader(asset.text)) { DateParseHandling = DateParseHandling.None };
                var token = JToken.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                if (reader.Read()) throw new JsonReaderException("Unexpected content after JSON value.");
                return token;
            }
            catch (JsonException error)
            {
                throw new InvalidDataException($"Invalid JSON in {path}. {error.Message}", error);
            }
        }

        private static void CheckEntryCount(int count, string path)
        {
            if (count > MaxMetadataEntries)
                throw new InvalidDataException($"Metadata in {path} exceeds {MaxMetadataEntries} entries.");
        }

        private static string ReadString(JToken token, string path)
        {
            if (token == null) throw new InvalidDataException($"Missing diagnostic field in {path}.");
            if (token.Type == JTokenType.String) return token.Value<string>();
            throw new InvalidDataException($"Expected a string for '{token.Path}' in {path}.");
        }
    }
}
