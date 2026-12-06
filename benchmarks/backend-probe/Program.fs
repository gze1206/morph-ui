module Morph.Backend.Probe

open System
open System.Diagnostics
open Morph.Core.Backend

// A smoke probe only. It does not register or satisfy a #51 measurement plan.
type internal CountingSink() =
    let mutable sum = 0L
    member _.Consume(batch: ReadOnlySpan<DrawCommand>) =
        for i = 0 to batch.Length - 1 do
            sum <- sum + int64 batch[i].NodeIndex
    member _.Sum = sum
    interface IRenderSink with
        member this.Submit(batch) = this.Consume(batch)

let measure (label: string) (action: unit -> int64) =
    let before = GC.GetAllocatedBytesForCurrentThread()
    let timer = Stopwatch.StartNew()
    let result = action ()
    timer.Stop()
    let allocated = GC.GetAllocatedBytesForCurrentThread() - before
    printfn "%s elapsed_ticks=%d allocated_bytes=%d checksum=%d" label timer.ElapsedTicks allocated result
    result

let conformance () =
    let button = Morph.Core.UI.button 20. 10. "Open" "open" |> Morph.Core.UI.named "target" |> Morph.Core.UI.position 5. 5. |> Morph.Core.UI.bindVisible "open"
    let document = Morph.Core.UI.document "fixture" 100. 80. (Morph.Core.UI.panel 100. 80. [button])
    use instance = MemoryBackend().Create(document)
    let key = instance.ResolveNode(document.root.children.Head.id)
    let node = instance.GetNode(key)
    let click = instance.ClickAt(10., 10.) |> Option.get
    instance.SetState("open", "false")
    let sink = MemoryRenderSink()
    instance.SubmitFrame(sink :> IRenderSink)
    let commands = sink.Snapshot()
    let hidden = not commands[1].Visible
    instance.Replace(document) |> ignore
    let staleRejected =
        try instance.GetNode(key) |> ignore; false
        with :? ArgumentException -> true
    let framework = typeof<Morph.Core.Node>.Assembly.GetCustomAttributes(typeof<System.Runtime.Versioning.TargetFrameworkAttribute>, false)[0] :?> System.Runtime.Versioning.TargetFrameworkAttribute
    let result = {| framework = framework.FrameworkName; behavior = {| id = node.Id; x = node.X; event = click.Event; hidden = hidden; staleRejected = staleRejected |} |}
    printfn "%s" (System.Text.Json.JsonSerializer.Serialize(result))
    0

[<EntryPoint>]
let main args =
    if args = [| "--conformance" |] then conformance ()
    else
        let commands = Array.init 16 (fun index -> DrawCommand(index, float index))
        let count = 10000
        let direct = CountingSink()
        let indirect = CountingSink()
        let sink = indirect :> IRenderSink
        let directResult = measure "direct" (fun () ->
            for _ = 1 to count do direct.Consume(ReadOnlySpan<DrawCommand>(commands))
            direct.Sum)
        let interfaceResult = measure "interface" (fun () ->
            for _ = 1 to count do sink.Submit(ReadOnlySpan<DrawCommand>(commands))
            indirect.Sum)
        if directResult <> interfaceResult then failwith "Call paths produced different results."
        printfn "Smoke probe only; no performance conclusion."
        0