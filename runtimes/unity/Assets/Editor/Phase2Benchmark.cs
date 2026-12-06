using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace MorphUI.Editor
{
    internal static class Phase2Benchmark
    {
        public static void Measure()
        {
            const ImportAssetOptions options = ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate;
            const string directory = "Assets/MorphGenerated/Documents/";
            const int warmups = 2;
            var repetitions = int.Parse(Environment.GetEnvironmentVariable("MORPH_BENCH_REPETITIONS") ?? "12");
            if (repetitions < 2 || repetitions > 200) throw new ArgumentOutOfRangeException(nameof(repetitions));
            var output = Environment.GetEnvironmentVariable("MORPH_BENCH_UNITY_OUTPUT");
            var samples = new List<object>();
            var declarations = new List<object>();
            var diagnostics = new List<object>();
            foreach (var workload in new[] { "inventory-24", "inventory-100", "hud", "wrappers" })
            {
                var path = directory + workload + ".uxml";
                var stylePath = Path.ChangeExtension(path, ".uss");
                for (var block = -warmups; block < repetitions; block++)
                {
                    var watch = Stopwatch.StartNew();
                    AssetDatabase.ImportAsset(stylePath, options);
                    AssetDatabase.ImportAsset(path, options);
                    var importMs = watch.Elapsed.TotalMilliseconds;
                    var document = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(path);
                    if (document == null) throw new InvalidDataException($"Could not import {path}.");
                    watch.Restart();
                    var cloned = document.Instantiate();
                    var cloneMs = watch.Elapsed.TotalMilliseconds;
                    if (cloned.childCount != 1) throw new InvalidDataException($"Expected one root in {path}.");
                    var nodes = 0;
                    cloned.Query<VisualElement>().ForEach(element => { if (element.name.Length > 0) nodes++; });
                    if (block >= 0) samples.Add(new { @case = workload, block, importMs, cloneMs, nodes });
                }
                var tree = DocumentImporter.Instantiate(path);
                foreach (var (id, field, value) in DocumentImporter.ReadDeclarations(path, tree))
                    declarations.Add(new { @case = workload, id, field, value });
                foreach (var (id, field, reason) in DocumentImporter.ReadDiagnostics(path))
                    diagnostics.Add(new { @case = workload, id, field, reason });
            }
            using var file = new FileStream(output, FileMode.CreateNew);
            using var writer = new StreamWriter(file);
            writer.Write(JsonConvert.SerializeObject(new {
                status = "ok", version = Application.unityVersion, warmups, samples, declarations, diagnostics
            }, Formatting.Indented));
        }
    }
}
