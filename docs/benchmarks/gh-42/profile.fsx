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

let options = JsonSerializerOptions(WriteIndented = true, NewLine = "\n")
let existing () = JsonSerializer.Serialize(doc, JsonSerializerOptions(WriteIndented = true, NewLine = "\n"))
let reuse () = JsonSerializer.Serialize(doc, options)
if existing() <> reuse() then failwith "serialization mismatch"
bench "candidate-serialize-new-options" (fun () -> existing() |> box)
bench "candidate-serialize-reuse-options" (fun () -> reuse() |> box)
let escapeExisting (value:string) = Uri.EscapeDataString value
let escapeFast (value:string) =
    let mutable safe = true
    for c in value do
        if not ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c = '-' || c = '_' || c = '.' || c = '~') then safe <- false
    if safe then value else Uri.EscapeDataString value
let ids = ["inventory"; "a-b_1"; "a/b"; "한글"; "hello world"; ""; "~"]
if ids |> List.exists (fun id -> escapeExisting id <> escapeFast id) then failwith "escape mismatch"
bench "candidate-escape-existing" (fun () -> nodes |> List.map (fun n -> escapeExisting n.id) |> box)
bench "candidate-escape-fast" (fun () -> nodes |> List.map (fun n -> escapeFast n.id) |> box)
