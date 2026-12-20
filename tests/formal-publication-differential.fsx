#load "../tools/MeasurementHost/FormalRunner.fs"
#load "../tools/MeasurementHost/FormalEvidence.fs"
#load "../tools/MeasurementHost/CollectionAdapter.fs"
#load "../tools/MeasurementHost/FormalPublication.fs"
open System
open System.Text
open System.Text.Json
open FormalEvidence
open MeasurementHost.CollectionAdapter
open MeasurementHost.FormalPublication

// GH-164 AC-9: reads raw process records and privacy texts from stdin and writes what the F# publication path computes.
let input = Console.In.ReadToEnd()
let doc = JsonDocument.Parse input
let get (e: JsonElement) (k: string) = e.GetProperty(k)
let text e k = (get e k).GetString()
let strings (e: JsonElement) = e.EnumerateArray() |> Seq.map (fun x -> x.GetString()) |> Seq.toList
let attempts =
    (get doc.RootElement "attempts").EnumerateArray() |> Seq.map (fun x ->
        let fixedEnv = match (get x "fixed").ValueKind with JsonValueKind.Null -> None | _ -> Some { SourceCommit = text (get x "fixed") "commit"; Browser = text (get x "fixed") "browser" }
        let target = { Engine = text x "engine"; Workload = text x "workload"; Stage = text x "stage"; Warmup = (get x "warmup").GetInt32(); Fixed = fixedEnv }
        let metrics = get x "metrics" |> strings
        let plan = { PlanId = String.replicate 64 "a"; RunId = "formal-1"; Cache = "cold"; Attempt = (get x "attempt").GetInt32(); Groups = get x "groups" |> strings; Metrics = metrics; Fixed = fixedEnv.IsSome }
        let method = if text x "method" = "windows-job" then WindowsJob else ProcessTree
        let fixedAfter =
            match (get x "fixedAfter").ValueKind with
            | JsonValueKind.Null -> None
            | _ -> let f = get x "fixedAfter" in Some { Source = text f "source"; Inputs = text f "inputs"; External = text f "external" }
        let processes =
            (get x "records").EnumerateArray() |> Seq.map (fun r ->
                let outcome : Outcome = { Group = text r "group"; Status = text r "status"; TreeCleanup = text r "treeCleanup"; Stdout = Some(Convert.FromBase64String(text r "stdoutBase64")); Streams = NoStreams }
                processOf target metrics method outcome) |> Seq.toList
        match buildAttempt plan method (text x "isolationAfter") fixedAfter (DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)) processes with
        | Ok(samples, _, evidence) ->
            use s = JsonDocument.Parse(ReadOnlyMemory<byte>(samples))
            let rows =
                (s.RootElement.GetProperty "samples").EnumerateArray() |> Seq.map (fun r ->
                    {| group = text r "group"; metric = text r "metric"; status = text r "status"
                       value = (match (get r "value").ValueKind with JsonValueKind.Null -> Nullable() | _ -> Nullable((get r "value").GetDouble())) |}) |> Seq.toArray
            let stop = evidence.Stop |> Option.map reasonCode |> Option.toObj
            box {| valid = (evidence.Validity = FormalRunner.Valid); stop = stop; samples = rows |}
        | Error() -> box "build-error") |> Seq.toArray
let privacy =
    (get doc.RootElement "privacy").EnumerateArray() |> Seq.map (fun x ->
        match inspectPublic (text x "home") (text x "user") (Encoding.UTF8.GetBytes(text x "text")) with
        | Private -> "private" | Public -> "public" | Hold -> "hold") |> Seq.toArray
printfn "%s" (JsonSerializer.Serialize {| attempts = attempts; privacy = privacy |})
