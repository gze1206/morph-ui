#r @"../../../src/Morph.Core/bin/Debug/net11.0/Morph.Core.dll"
open System
open System.Diagnostics
open System.Text.Json
open Morph.Core
open Morph.Core.UI
let nodes = [for i in 0..199 -> label 30. 10. ("한글 text " + string i) |> named ("item " + string i)]
let root = panel 1200. 800. nodes
let doc = document "profile" 1200. 800. root
let jsonText = json doc
let bench name action =
    for _ in 1..10 do action() |> ignore
    for i in 1..10 do
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect()
        let before = GC.GetAllocatedBytesForCurrentThread()
        let sw = Stopwatch.StartNew()
        for _ in 1..50 do action() |> ignore
        sw.Stop()
        let bytes = GC.GetAllocatedBytesForCurrentThread() - before
        printfn "%s,%d,%f,%d" name i (sw.Elapsed.TotalMilliseconds / 50.) (bytes / 50L)
bench "document-normalize-and-layout" (fun () -> document "profile" 1200. 800. root |> box)
bench "layout" (fun () -> LayoutCombinators.resolve 1200. 800. root |> box)
bench "serialize" (fun () -> json doc |> box)
bench "json-parse" (fun () -> use parsed = JsonDocument.Parse(jsonText) in parsed.RootElement.ValueKind |> box)
bench "escape-ids" (fun () -> nodes |> List.map (fun n -> Uri.EscapeDataString n.id) |> box)

