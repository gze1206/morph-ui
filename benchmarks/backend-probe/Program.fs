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

[<EntryPoint>]
let main _ =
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
