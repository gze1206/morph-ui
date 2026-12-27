
// File storage is deliberately not a default: callers must establish the exclusive run lock and trusted paths first.
module MeasurementHost.FileAttemptStore

open System
open System.IO
open MeasurementHost.FormalAttempt
open MeasurementHost.FormalRun

/// The run IDs the store accepts; FormalCommand refuses any other before it registers a run root.
let internal validRun (runId: string) =
    not (String.IsNullOrWhiteSpace runId) && runId.StartsWith("formal-", StringComparison.Ordinal) &&
    runId.Length <= 128 && not (runId.Contains(':') || runId.Contains('\\') || runId.Contains('/'))

let private validAttempt cache attempt = (cache = "cold" || cache = "warm") && attempt >= 0 && attempt <= 9999

// Inspect all three publication directories, including failures to enumerate. The exclusive lock is a caller precondition.
let private clean root =
    try
        [ root; Path.Combine(root, "cold"); Path.Combine(root, "warm") ]
        |> List.forall (fun dir -> Directory.Exists(dir) && (Directory.EnumerateFileSystemEntries(dir, ".pending-*") |> Seq.isEmpty))
    with _ -> false

type Store internal (root: string, runId: string, publish: string -> string -> byte array -> Publication) =
    let gate = obj ()
    let mutable blocked = false
    let ready () = not blocked && validRun runId && not (String.IsNullOrWhiteSpace root) && clean root
    let write directory name bytes =
        lock gate (fun () ->
            if not (ready ()) then Failed
            else
                let result = try publish directory name bytes with _ -> Uncertain
                if result <> Durable then blocked <- true
                result)
    let attempt cache number suffix bytes =
        if String.IsNullOrWhiteSpace root || not (validAttempt cache number) then Failed
        else write (Path.Combine(root, cache)) (string number + suffix) bytes
    interface IAttemptStore with
        member _.PublishMarker(cache, number, bytes) = attempt cache number ".start.json" bytes
    interface IResultStore with
        member _.PublishSamples(cache, number, bytes) = attempt cache number ".samples.json" bytes
        member _.PublishEvidence(cache, number, bytes) = attempt cache number ".evidence.json" bytes
    interface IStopStore with
        member _.Recorded requested =
            lock gate (fun () ->
                if requested <> runId || not (ready ()) then true
                else
                    try Directory.EnumerateFileSystemEntries(root) |> Seq.exists (fun path -> String.Equals(Path.GetFileName(path), "run.stopped.json", StringComparison.OrdinalIgnoreCase))
                    with _ -> true)
        member _.PublishStop bytes = write root "run.stopped.json" bytes

let create root runId = Store(root, runId, MeasurementHost.FilePublication.Publish)

