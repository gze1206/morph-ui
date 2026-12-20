module MeasurementHost.FormalPublicationTests

open System
open System.IO
open System.Text
open Xunit
open FormalRunner
open FormalEvidence
open MeasurementHost.CleanupBarrier
open MeasurementHost.CollectionAdapter
open MeasurementHost.FormalAttempt
open MeasurementHost.FormalPublication
open MeasurementHost.FormalRun
open MeasurementHost.FormalAttemptTests
open MeasurementHost.FormalRunTests

let private utf8 (s: string) = Encoding.UTF8.GetBytes s
let private hashA = String('a', 64)
let private stoppedAt = DateTimeOffset(2026, 12, 20, 1, 2, 3, 456, TimeSpan.Zero)
let private unexpected (value: obj) = Assert.True(false, sprintf "unexpected result: %A" value)

// A collector output naming the target of FormalRunTests.target, with every check passing.
let private collectorText (group: string) (extra: string) =
    "{\"group\":\"" + group + "\",\"engine\":\"threejs\",\"workload\":\"wrappers\",\"stage\":\"display\",\"warmup\":3,\"replayPass\":true," +
    "\"hasPixels\":true,\"frameSha256\":\"" + hashA + "\",\"metrics\":{\"frame-ms\":2}" + extra + "}\n"
let private good group = utf8 (collectorText group "")
let private normalize group (text: string) = normalizeCollector target [ "frame-ms" ] group (utf8 text)
let private expected = { Warmup = true; Source = true; Browser = true; Replay = true; Pixels = true; Frame = Some hashA; Metrics = [ { Name = "frame-ms"; Value = Some 2.0 } ] }

// GH-164 AC-9: collector stdout is reduced to the contract's collector object, as the archived JS reads it.
[<Fact>]
let ``collector normalization keeps only the contract fields`` () =
    Assert.Equal(Some expected, normalize "pass-on" (collectorText "pass-on" ",\"path\":\"C:\\\\Users\\\\alice\""))
    // Not a JSON object naming this group and target with a metrics object: no collector (targetMatch).
    for text in [ "not json"; "[]"; "null"; "\uFEFF" + collectorText "pass-on" ""; collectorText "pass-off" ""
                  (collectorText "pass-on" "").Replace("\"threejs\"", "\"godot\""); (collectorText "pass-on" "").Replace("\"display\"", "\"other\"")
                  (collectorText "pass-on" "").Replace("\"wrappers\"", "\"grid\""); (collectorText "pass-on" "").Replace("{\"frame-ms\":2}", "[2]") ] do
        Assert.Equal(None, normalize "pass-on" text)
    let one (before: string) (after: string) = normalize "pass-on" ((collectorText "pass-on" "").Replace(before, after))
    Assert.Equal(Some { expected with Warmup = false }, one "\"warmup\":3" "\"warmup\":\"3\"")
    Assert.Equal(Some { expected with Replay = false }, one "\"replayPass\":true" "\"replayPass\":\"true\"")
    Assert.Equal(Some { expected with Pixels = false }, one "\"hasPixels\":true" "\"hasPixels\":1")
    Assert.Equal(Some { expected with Frame = None }, one hashA "abc")
    Assert.Equal(Some { expected with Metrics = [ { Name = "frame-ms"; Value = None } ] }, one "{\"frame-ms\":2}" "{\"frame-ms\":-1}")
    Assert.Equal(Some { expected with Metrics = [ { Name = "frame-ms"; Value = None } ] }, one "{\"frame-ms\":2}" "{\"frame-ms\":\"2\"}")
    // Duplicate keys keep the last value, as JSON.parse does.
    Assert.Equal(Some { expected with Warmup = false }, one "\"warmup\":3" "\"warmup\":3,\"warmup\":4")
    // A fixed plan compares the source commit, a clean source and the browser exactly.
    let fixedTarget = { target with Fixed = Some { SourceCommit = "c0ffee"; Browser = "158" } }
    let fixedText extra = utf8 (collectorText "pass-on" extra)
    let fixedRead extra = normalizeCollector fixedTarget [ "frame-ms" ] "pass-on" (fixedText extra)
    Assert.Equal(Some expected, fixedRead ",\"sourceCommit\":\"c0ffee\",\"sourceClean\":true,\"browser\":\"158\"")
    Assert.Equal(Some { expected with Source = false }, fixedRead ",\"sourceCommit\":\"c0ffee\",\"sourceClean\":\"true\",\"browser\":\"158\"")
    Assert.Equal(Some { expected with Source = false }, fixedRead ",\"sourceCommit\":\"other\",\"sourceClean\":true,\"browser\":\"158\"")
    Assert.Equal(Some { expected with Browser = false }, fixedRead ",\"sourceCommit\":\"c0ffee\",\"sourceClean\":true,\"browser\":\"159\"")

// GH-164 AC-9: only an ok group with confirmed cleanup has its output parsed.
[<Fact>]
let ``collector output is parsed only for an ok group with confirmed cleanup`` () =
    let outcome status cleanup : Outcome = { Group = "pass-on"; Status = status; TreeCleanup = cleanup; Stdout = Some(good "pass-on"); Streams = NoStreams }
    Assert.Equal(Some expected, (processOf target [ "frame-ms" ] WindowsJob (outcome "ok" "confirmed")).Collector)
    for status, cleanup in [ "ok", "unverified"; "timeout", "confirmed"; "exit-failed", "confirmed"; "not-run", "not-started" ] do
        Assert.Equal(None, (processOf target [ "frame-ms" ] WindowsJob (outcome status cleanup)).Collector)
    Assert.Equal(None, (processOf target [ "frame-ms" ] ProcessTree (outcome "ok" "unverified")).Collector)

let private evidencePlan = { PlanId = hashA; RunId = "formal-1"; Cache = "cold"; Attempt = 1; Groups = groups; Metrics = [ "frame-ms" ]; Fixed = false }
let private proc group collector : Process = { Group = group; Status = "ok"; Cleanup = "confirmed"; Collector = collector }
let private procs = order |> List.map (fun g -> proc g (Some expected))

// GH-164 AC-9: samples and evidence are written in the contract's key order and read back by the validator.
[<Fact>]
let ``attempt files follow the evidence contract`` () =
    match buildAttempt evidencePlan WindowsJob "unchanged" None stoppedAt procs with
    | Ok(samples, evidence, result) ->
        Assert.Equal({ Validity = Valid; Stop = None; Consistent = true }, result)
        let rows = order |> List.map (fun g -> "{\"group\":\"" + g + "\",\"metric\":\"frame-ms\",\"status\":\"ok\",\"value\":2}") |> String.concat ","
        let sampleText = "{\"schema\":\"gh164-formal-samples-v1\",\"planId\":\"" + hashA + "\",\"runId\":\"formal-1\",\"cache\":\"cold\",\"attempt\":1,\"samples\":[" + rows + "]}\n"
        Assert.Equal(sampleText, Encoding.UTF8.GetString samples)
        let text = Encoding.UTF8.GetString evidence
        Assert.StartsWith("{\"schema\":\"gh164-formal-attempt-evidence-v1\",\"planId\":\"" + hashA + "\",\"runId\":\"formal-1\",\"cache\":\"cold\",\"attempt\":1,\"endedUtc\":\"2026-12-20T01:02:03.456Z\",\"samplesSha256\":\"", text)
        Assert.EndsWith(",\"valid\":true,\"stop\":null,\"isolationMethod\":\"windows-job\",\"isolationAfter\":\"unchanged\",\"processes\":[{\"group\":\"pass-on\",\"status\":\"ok\",\"treeCleanup\":\"confirmed\",\"collector\":{\"targetMatch\":true,\"warmupMatch\":true,\"sourceMatch\":true,\"browserMatch\":true,\"replayPass\":true,\"hasPixels\":true,\"frameSha256\":\"" + hashA + "\",\"metrics\":[{\"name\":\"frame-ms\",\"value\":2}]}}," + text.Substring(text.IndexOf("{\"group\":\"pass-off\"")), text)
        Assert.EndsWith("],\"fixedAfter\":null}\n", text)
        Assert.Equal(Ok result, validate evidencePlan samples evidence)
    | Error() -> Assert.True(false, "a valid attempt was not built")
    // A failed metric fails its group and excludes the others; a differing frame excludes all; each is still published.
    let nullMetric = proc "pass-on" (Some { expected with Metrics = [ { Name = "frame-ms"; Value = None } ] }) :: procs.Tail
    let frames = proc "pass-on" (Some { expected with Frame = Some(String('b', 64)) }) :: procs.Tail
    let statuses p = match buildAttempt evidencePlan WindowsJob "unchanged" None stoppedAt p with Ok(s, _, r) -> Some(r.Validity, Encoding.UTF8.GetString s) | Error() -> None
    match statuses nullMetric with
    | Some(Invalid CollectorInvalid, text) -> Assert.Contains("\"pass-on\",\"metric\":\"frame-ms\",\"status\":\"failed\",\"value\":null", text); Assert.Contains("\"status\":\"excluded\",\"value\":2", text)
    | other -> unexpected other
    match statuses frames with
    | Some(Invalid FrameMismatch, text) -> Assert.DoesNotContain("\"ok\"", text)
    | other -> unexpected other
    // isolationAfter, a fixed plan without a recheck, and a changed fixed input are recorded and recomputed.
    match buildAttempt evidencePlan WindowsJob "changed" None stoppedAt procs with
    | Ok(_, _, r) -> Assert.Equal(Invalid IsolationChanged, r.Validity)
    | other -> unexpected other
    match buildAttempt { evidencePlan with Fixed = true } WindowsJob "unchanged" None stoppedAt procs with
    | Ok(_, _, r) -> Assert.Equal(Invalid FixedInputMismatch, r.Validity)
    | other -> unexpected other
    match buildAttempt evidencePlan WindowsJob "unchanged" (Some { Source = "dirty"; Inputs = "unchanged"; External = "unchanged" }) stoppedAt procs with
    | Ok(_, _, r) -> Assert.Equal({ Validity = Invalid FixedInputMismatch; Stop = Some FixedInputChanged; Consistent = true }, r)
    | other -> unexpected other
    // A plan the contract refuses gives no files.
    Assert.Equal(Error(), buildAttempt { evidencePlan with RunId = "run-1" } WindowsJob "unchanged" None stoppedAt procs |> Result.map ignore)
    Assert.Equal(Error(), buildAttempt { evidencePlan with Metrics = [] } WindowsJob "unchanged" None stoppedAt procs |> Result.map ignore)

// GH-164 AC-9: every launched child's raw stdout and stderr is checked; output that cannot be checked completely is held.
[<Fact>]
let ``privacy check covers both raw streams and holds unchecked output`` () =
    let child streams : Outcome = { Group = "pass-on"; Status = "ok"; TreeCleanup = "confirmed"; Stdout = None; Streams = streams }
    let scan outcomes = scanStreams "C:\\Users\\alice" "alice" outcomes
    Assert.Equal(Public, scan [ child NoStreams; child (Complete(utf8 "ordinary", utf8 "")) ])
    Assert.Equal(Private, scan [ child (Complete(utf8 "ordinary", utf8 "at C:\\Users\\alice\\x")) ])
    Assert.Equal(Private, scan [ child (Complete(utf8 (Convert.ToBase64String(utf8 "C:\\Users\\alice\\x")), utf8 "")) ])
    Assert.Equal(Hold, scan [ child Unfinished ])
    Assert.Equal(Hold, scan [ child (Complete([| 0xffuy |], utf8 "")) ])
    // Raw bytes the UTF-8 check cannot read as written are held: UTF-16 text (a NUL after each ASCII character), a NUL
    // byte, a UTF-8 BOM, a UTF-16 BOM and invalid UTF-8.
    let utf16 = Encoding.Unicode.GetBytes "at C:\\Users\\alice\\x.js"
    for raw in [ utf16; Encoding.BigEndianUnicode.GetBytes "C:\\Users\\alice\\x.js"; Array.append [| 0xFFuy; 0xFEuy |] utf16
                 utf8 "ordinary\u0000text"; Array.append [| 0xEFuy; 0xBBuy; 0xBFuy |] (utf8 "ordinary"); [| 0xC3uy; 0x28uy |] ] do
        Assert.Equal(Hold, scan [ child (Complete(utf8 "ordinary", raw)) ])
        Assert.Equal(Hold, scan [ child (Complete(raw, utf8 "ordinary")) ])
    // A hold is not overridden by a private finding elsewhere: the unchecked stream may hold more.
    Assert.Equal(Hold, scan [ child (Complete(utf8 "C:\\Users\\alice\\x", utf8 "")); child Unfinished ])
    // FormalEvidence.inspectPublication follows the same decision: a private path next to unconfirmed cleanup is private.
    Assert.Equal(Private, inspectPublication "C:\\Users\\alice" "alice" false true (utf8 "C:\\Users\\alice\\x") [||] [||] [||])

let private v1 reason = "{\"schema\":\"gh164-formal-stop-v1\",\"planId\":\"" + hashA + "\",\"runId\":\"formal-1\",\"reason\":\"" + reason + "\",\"stoppedUtc\":\"2026-12-20T01:02:03.456Z\"}\n"
let private v3 (reasons: string list) =
    "{\"schema\":\"gh164-formal-stop-v3\",\"planId\":\"" + hashA + "\",\"runId\":\"formal-1\",\"reasons\":[" + (reasons |> List.map (fun r -> "\"" + r + "\"") |> String.concat ",") + "],\"stoppedUtc\":\"2026-12-20T01:02:03.456Z\"}\n"

// GH-164 AC-9: one reason keeps the v1 record unchanged; a private path with another reason uses v3 with both reasons.
[<Fact>]
let ``stop record keeps v1 for one reason and carries two reasons in v3`` () =
    let bytes reasons = Encoding.UTF8.GetString(stopRecordBytes hashA "formal-1" reasons stoppedAt)
    for reason in [ StopReason.CleanupUnconfirmed; FixedInputChanged; PrivateEvidence ] do
        Assert.Equal(v1 (reasonCode reason), bytes [ reason ])
        Assert.True((stopRecordBytes hashA "formal-1" [ reason ] stoppedAt = stopBytes hashA "formal-1" reason stoppedAt))
    Assert.Equal(v3 [ "cleanup-unconfirmed"; "private-evidence" ], bytes [ StopReason.CleanupUnconfirmed; PrivateEvidence ])
    Assert.Equal(v3 [ "fixed-input-changed"; "private-evidence" ], bytes [ FixedInputChanged; PrivateEvidence ])
    for reasons in [ []; [ PrivateEvidence; StopReason.CleanupUnconfirmed ]; [ StopReason.CleanupUnconfirmed; FixedInputChanged ]
                     [ PrivateEvidence; PrivateEvidence ]; [ StopReason.CleanupUnconfirmed; FixedInputChanged; PrivateEvidence ] ] do
        Assert.Throws<ArgumentException>(fun () -> stopRecordBytes hashA "formal-1" reasons stoppedAt |> ignore) |> ignore
    // The stop rule: cleanup before a fixed input change, and a private path always added.
    Assert.Equal<StopReason list>([ StopReason.CleanupUnconfirmed; PrivateEvidence ], stopReasons true true true)
    Assert.Equal<StopReason list>([ StopReason.CleanupUnconfirmed ], stopReasons true true false)
    Assert.Equal<StopReason list>([ FixedInputChanged; PrivateEvidence ], stopReasons false true true)
    Assert.Equal<StopReason list>([ PrivateEvidence ], stopReasons false false true)
    Assert.Equal<StopReason list>([], stopReasons false false false)

// GH-164 AC-9: the strict reader accepts exactly the v1 and v3 bytes and refuses v2 and every other shape.
[<Fact>]
let ``stop record reader accepts v1 and v3 only`` () =
    let read (text: string) = parseStopRecord (utf8 text) |> Result.map (fun r -> r.PlanId, r.RunId, r.Reasons, r.StoppedUtc)
    Assert.Equal(Ok(hashA, "formal-1", [ StopReason.CleanupUnconfirmed ], stoppedAt), read (v1 "cleanup-unconfirmed"))
    Assert.Equal(Ok(hashA, "formal-1", [ StopReason.CleanupUnconfirmed; PrivateEvidence ], stoppedAt), read (v3 [ "cleanup-unconfirmed"; "private-evidence" ]))
    Assert.Equal(Ok(hashA, "formal-1", [ FixedInputChanged; PrivateEvidence ], stoppedAt), read (v3 [ "fixed-input-changed"; "private-evidence" ]))
    // The operator abort record (v2) is read by OperatorAbort.parse only.
    match MeasurementHost.OperatorAbort.serialize MeasurementHost.OperatorAbortTests.abortRecord with
    | Ok operatorAbort -> Assert.Equal(Error(), parseStopRecord operatorAbort |> Result.map ignore)
    | Error e -> failwithf "abort record not serialized: %A" e
    let bad =
        [ (v1 "cleanup-unconfirmed").Replace("v1", "v2"); (v1 "timeout"); (v1 "cleanup-unconfirmed").TrimEnd('\n')
          (v1 "cleanup-unconfirmed").Replace(",\"stoppedUtc\"", ",\"extra\":1,\"stoppedUtc\"")
          (v1 "cleanup-unconfirmed").Replace(",\"reason\"", ",\"reason\":\"private-evidence\",\"reason\"")
          (v1 "cleanup-unconfirmed").Replace("\"formal-1\"", "\"run-1\""); (v1 "cleanup-unconfirmed").Replace(hashA, "abc")
          (v1 "cleanup-unconfirmed").Replace(".456Z", "Z"); (v1 "cleanup-unconfirmed").Replace("{\"schema\"", "{ \"schema\"")
          "\uFEFF" + v1 "cleanup-unconfirmed"; (v3 [ "cleanup-unconfirmed" ]); (v3 [ "private-evidence"; "cleanup-unconfirmed" ])
          (v3 [ "cleanup-unconfirmed"; "fixed-input-changed" ]); (v3 [ "private-evidence"; "private-evidence" ])
          (v3 [ "cleanup-unconfirmed"; "private-evidence" ]).Replace("v3", "v1"); (v1 "cleanup-unconfirmed").Replace("v1", "v3") ]
    for text in bad do Assert.Equal(Error(), read text |> Result.map ignore)

// GH-164 AC-9: a v3 record ends the run with both reasons; its first reason is the one finished evidence may carry.
[<Fact>]
let ``formal run recovers a v3 stop record with both reasons`` () =
    let finished stop = { Marker = true; Samples = true; Evidence = Some { Validity = Valid; Stop = stop; Consistent = true } }
    let markerOnly = { Marker = true; Samples = false; Evidence = None }
    let both = [ StopReason.CleanupUnconfirmed; PrivateEvidence ]
    let recovered attempts reasons abort = recoverReasons hashA "formal-1" "cold" attempts reasons abort false false false |> Result.map (fun r -> r.Ending)
    Assert.Equal(Ok(Ended(both, false)), recovered [ 0, finished None; 1, markerOnly ] both false)
    Assert.Equal(Ok(Ended(both, true)), recovered [ 0, finished None; 1, markerOnly ] both true)
    Assert.Equal(Ok(Ended(both, false)), recovered [ 0, finished (Some StopReason.CleanupUnconfirmed) ] both false)
    Assert.Equal(Error EvidenceConflict, recovered [ 0, finished (Some FixedInputChanged) ] both false)
    Assert.Equal(Error EvidenceConflict, recovered [ 0, finished None ] [ PrivateEvidence; StopReason.CleanupUnconfirmed ] false)
    Assert.Equal(Error EvidenceConflict, recovered [ 0, finished None ] [ StopReason.CleanupUnconfirmed; FixedInputChanged ] false)
    // recover keeps its one-reason form.
    Assert.Equal(Ok(Ended([ StopReason.CleanupUnconfirmed ], false)),
                 recover hashA "formal-1" "cold" [ 0, markerOnly ] (Some StopReason.CleanupUnconfirmed) false false false false |> Result.map (fun r -> r.Ending))

// A child with scripted stdout, stderr, exit code and scope cleanup.
type private ScriptChild(stdout: byte array, stderr: byte array, exit: int, cleanup: ScopeCleanup) =
    let out = new MemoryStream(stdout)
    let err = new MemoryStream(stderr)
    interface IChild with
        member _.Stdout = out :> Stream
        member _.Stderr = err :> Stream
        member _.WaitForExit _ = true
        member _.ExitCode = exit
        member _.TerminateScope() = cleanup
        member _.ReleaseScope() = ()

type private ScriptBoundary(log: Log, children: Map<string, byte array * byte array * ScopeCleanup>) =
    interface IIsolationBoundary with
        member _.Method = WindowsJob
        member _.JobHandle = RunnerOnlyKillOnClose
        member _.Launch spec =
            let group = List.item 4 spec.Arguments
            log.Add("launch:" + group)
            let stdout, stderr, cleanup = children.TryFind group |> Option.defaultValue (good group, Array.empty, Confirmed)
            Started(ScriptChild(stdout, stderr, 0, cleanup))

let private permitFor (candidate: AttemptRequest) =
    let invalid = { Marker = true; Samples = true; Evidence = Some { Validity = Invalid ProcessFailed; Stop = None; Consistent = true } }
    match recover candidate.PlanId candidate.RunId candidate.Cache (List.init candidate.Attempt (fun i -> i, invalid)) None false false false false with
    | Ok r -> (mayStart 9 9 1 r).Value
    | Error e -> failwithf "recover failed: %A" e

// One attempt with scripted children; returns the result, the shared log, the stop store and the result store.
let private attemptScripted (children: (string * (byte array * byte array * ScopeCleanup)) list) (after: AfterChecks) (results: string * string) (metrics: string list) =
    let log = Log()
    let ledger = MemoryLedger(log, Map.empty)
    let store = MemoryStore(log, "durable")
    let stops = MemoryStops(log, "durable")
    let store' = MemoryResults(log, fst results, snd results)
    let publisher = { publisherWith store' after with Metrics = metrics }
    let result = attemptWith 5000 ledger store stops (OperatorFlag()) (ScriptBoundary(log, Map.ofList children)) lookup (fun () -> stoppedAt) (counter ()) publisher (permitFor request) request
    result, log, stops, store'
let private plain children = attemptScripted children (AfterChecks()) ("durable", "durable") [ "frame-ms" ]
let private privateText = utf8 "C:\\Users\\alice\\collector.log"
let private stopText (stops: MemoryStops) = stops.Published |> Seq.map Encoding.UTF8.GetString |> List.ofSeq
let private v1At reason = (v1 reason).Replace(hashA, plan)
let private v3At reasons = (v3 reasons).Replace(hashA, plan)

// GH-164 AC-9: an attempt without a stop publishes samples and then evidence, after every group's resolved record.
[<Fact>]
let ``formal attempt publishes samples then evidence`` () =
    let result, log, stops, results = plain []
    match result with
    | Recorded(run, evidence) ->
        Assert.Equal(Valid, evidence.Validity)
        Assert.Equal(None, run.Stop)
    | other -> unexpected other
    Assert.Equal<string list>([ "samples:cold:1"; "evidence:cold:1" ], log.List |> List.skip (log.List.Length - 2))
    Assert.Equal("resolved:IsolationEnded", log.List[log.List.Length - 3])
    Assert.Empty(stops.Published)
    let filePlan = { evidencePlan with PlanId = plan }
    Assert.Equal(Ok { Validity = Valid; Stop = None; Consistent = true }, validate filePlan results.Samples[0] results.Evidence[0])
    // An isolation answer outside the vocabulary is recorded as unverified, which invalidates the attempt.
    match attemptScripted [] (AfterChecks("maybe", None)) ("durable", "durable") [ "frame-ms" ] with
    | Recorded(_, evidence), _, _, results ->
        Assert.Equal(Invalid IsolationChanged, evidence.Validity)
        Assert.Contains("\"isolationAfter\":\"unverified\"", Encoding.UTF8.GetString results.Evidence[0])
    | other -> unexpected other

// GH-164 AC-9: a private path next to unconfirmed cleanup is recorded with both reasons in one v3 stop record.
[<Fact>]
let ``formal attempt records both reasons for a private path and unconfirmed cleanup`` () =
    // The private path is in the stdout or the stderr of the group whose cleanup is unconfirmed.
    for children in [ [ "pass-on", (Array.append (good "pass-on") privateText, Array.empty, Unverified) ]
                      [ "pass-on", (good "pass-on", privateText, Unverified) ] ] do
        let result, log, stops, results = plain children
        match result with
        | Stopped(run, reasons) ->
            Assert.Equal<StopReason list>([ StopReason.CleanupUnconfirmed; PrivateEvidence ], reasons)
            Assert.True(match run.Stop with Some(Stop.CleanupUnconfirmed _) -> true | _ -> false)
        | other -> unexpected other
        Assert.Equal<string list>([ v3At [ "cleanup-unconfirmed"; "private-evidence" ] ], stopText stops)
        Assert.Equal("stop", List.last log.List)
        Assert.Empty(results.Samples)
        Assert.Empty(results.Evidence)
    // Unconfirmed cleanup alone keeps the v1 record.
    let result, _, stops, _ = plain [ "pass-on", (good "pass-on", Array.empty, Unverified) ]
    match result with
    | Stopped(_, reasons) -> Assert.Equal<StopReason list>([ StopReason.CleanupUnconfirmed ], reasons)
    | other -> unexpected other
    Assert.Equal<string list>([ v1At "cleanup-unconfirmed" ], stopText stops)

// GH-164 AC-9: a private path or a changed fixed input stops the run with no samples or evidence; together they use v3.
[<Fact>]
let ``formal attempt stops on a private path or a changed fixed input`` () =
    let dirty = Some { Source = "dirty"; Inputs = "unchanged"; External = "unchanged" }
    let cases =
        [ [ "pass-off", (good "pass-off", privateText, Confirmed) ], None, [ PrivateEvidence ], v1At "private-evidence", Some(PrivacyHalted "pass-off")
          [], dirty, [ FixedInputChanged ], v1At "fixed-input-changed", None
          [ "manual-optimized", (Array.append privateText (good "manual-optimized"), Array.empty, Confirmed) ], dirty, [ FixedInputChanged; PrivateEvidence ],
          v3At [ "fixed-input-changed"; "private-evidence" ], Some(PrivacyHalted "manual-optimized") ]
    for children, fixedAfter, reasons, record, stop in cases do
        let after = AfterChecks("unchanged", fixedAfter)
        let result, _, stops, results = attemptScripted children after ("durable", "durable") [ "frame-ms" ]
        match result with
        | Stopped(run, actual) -> Assert.Equal<StopReason list>(reasons, actual); Assert.Equal(stop, run.Stop)
        | other -> unexpected other
        Assert.Equal<string list>([ record ], stopText stops)
        Assert.Equal(1, after.Calls)
        Assert.Empty(results.Samples)

// GH-164 AC-9: a private or unchecked group output halts the later groups at once; the run stops or is withheld as before.
[<Fact>]
let ``formal attempt does not start the next group after a private or unchecked output`` () =
    let launches (log: Log) = log.List |> List.filter (fun e -> e.StartsWith "launch:")
    let result, log, stops, results = plain [ "pass-on", (Array.append (good "pass-on") privateText, Array.empty, Confirmed) ]
    match result with
    | Stopped(run, reasons) ->
        Assert.Equal<StopReason list>([ PrivateEvidence ], reasons)
        Assert.Equal(Some(PrivacyHalted "pass-on"), run.Stop)
        Assert.Equal<string list>([ "ok"; "not-run"; "not-run" ], run.Outcomes |> List.map (fun o -> o.Status))
    | other -> unexpected other
    Assert.Equal<string list>([ "launch:pass-on" ], launches log)
    // The halted group's resolved record is still published before the stop record.
    Assert.Equal<string list>([ "resolved:IsolationEnded"; "stop" ], log.List |> List.skip (log.List.Length - 2))
    Assert.Equal<string list>([ v1At "private-evidence" ], stopText stops)
    Assert.Empty(results.Samples)
    // Output that cannot be checked (over the limit, UTF-16) halts the later groups too, and nothing is published.
    for raw in [ Array.create (streamLimit + 1) (byte 'x'); Encoding.Unicode.GetBytes "C:\\Users\\alice\\x.js" ] do
        let result, log, stops, results = plain [ "pass-on", (good "pass-on", raw, Confirmed) ]
        match result with
        | Withheld(run, OutputUnchecked) -> Assert.Equal(Some(PrivacyHalted "pass-on"), run.Stop)
        | other -> unexpected other
        Assert.Equal<string list>([ "launch:pass-on" ], launches log)
        Assert.Empty(stops.Published)
        Assert.Empty(results.Samples)

// GH-164 AC-9: a plan identity, group or metric name that fails the public check is refused before the start marker.
[<Fact>]
let ``formal attempt refuses a private identity before anything is published`` () =
    // base64 of a private path split by one space: the raw text passes, the JSON string as written does not.
    let encoded = Convert.ToBase64String(utf8 "C:\\Users\\alice\\x")
    let spaced = encoded.Substring(0, 8) + " " + encoded.Substring 8
    Assert.Equal(Public, inspectPublic "C:\\Users\\alice" "alice" (utf8 spaced))
    Assert.False(identityPublic "C:\\Users\\alice" "alice" [ spaced ])
    Assert.True(identityPublic "C:\\Users\\alice" "alice" [ "pass-on"; "frame-ms"; "formal-1" ])
    // The other way round: a backslash path with a non-ASCII user is found raw, but not once written as JSON (escaped
    // backslashes next to \u escapes), so both forms are checked.
    let koreanHome, koreanUser = "C:\\Users\\\uC568\uB9AC\uC2A4\uD0B4", "\uC568\uB9AC\uC2A4\uD0B4"
    let koreanPath = koreanHome + "\\x"
    Assert.Equal(Private, inspectPublic koreanHome koreanUser (utf8 koreanPath))
    Assert.False(identityPublic koreanHome koreanUser [ koreanPath ])
    let withGroup group = { request with Groups = [ "pass-on"; "manual-optimized"; group ] }
    let cases =
        [ { request with RunId = "formal-alice" }, [ "frame-ms" ]; request, [ "alice-ms" ]; request, [ "frame-ms"; "C:/Users/alice" ]
          withGroup "alice-group", [ "frame-ms" ]; withGroup spaced, [ "frame-ms" ]; request, [ "frame-ms"; spaced ] ]
    for candidate, metrics in cases do
        let log = Log()
        let stops = MemoryStops(log, "durable")
        let results = MemoryResults(log, "durable", "durable")
        let publisher = { publisherWith results (AfterChecks()) with Metrics = metrics }
        let boundary = ScriptBoundary(log, Map.empty)
        let result = attemptWith 5000 (MemoryLedger(log, Map.empty)) (MemoryStore(log, "durable")) stops (OperatorFlag()) boundary lookup (fun () -> stoppedAt) (counter ()) publisher (permitFor candidate) candidate
        Assert.Equal(PrivateIdentity, result)
        Assert.Empty(log.List)

let private finished (group: string) (stderr: byte array) : Outcome =
    { Group = group; Status = "ok"; TreeCleanup = "confirmed"; Stdout = Some(good group); Streams = Complete(good group, stderr) }
let private finishWith (candidate: AttemptRequest) metrics (outcomes: Outcome list) stop =
    let log = Log()
    let stops = MemoryStops(log, "durable")
    let results = MemoryResults(log, "durable", "durable")
    let publisher = { publisherWith results (AfterChecks()) with Metrics = metrics }
    finish publisher stops (fun () -> stoppedAt) candidate { Outcomes = outcomes; Stop = stop; Method = WindowsJob }, stops, results

// GH-164 AC-9: the stop record is checked as written; a record that would carry a private text is not published.
[<Fact>]
let ``formal attempt withholds a stop record that fails the public check`` () =
    let clean = order |> List.map (fun g -> finished g Array.empty)
    let privateRun = finished "pass-on" privateText :: clean.Tail
    let alice = { request with RunId = "formal-alice" }
    // A private raw stream, a private name in the files, and unconfirmed cleanup: the record would name formal-alice.
    let cases =
        [ [ "frame-ms" ], privateRun, Some(PrivacyHalted "pass-on"), [ PrivateEvidence ]
          [ "alice-ms" ], clean, None, [ PrivateEvidence ]
          [ "frame-ms" ], privateRun, Some(Stop.CleanupUnconfirmed "pass-on"), [ StopReason.CleanupUnconfirmed; PrivateEvidence ] ]
    for metrics, outcomes, stop, reasons in cases do
        match finishWith alice metrics outcomes stop with
        | StopWithheld(_, actual), stops, results ->
            Assert.Equal<StopReason list>(reasons, actual)
            Assert.Empty(stops.Published)
            Assert.Empty(results.Samples)
        | other, _, _ -> unexpected other
    // The same files with a public run ID publish the private-evidence record.
    match finishWith request [ "alice-ms" ] clean None with
    | Stopped(_, [ PrivateEvidence ]), stops, results -> Assert.Equal<string list>([ v1At "private-evidence" ], stopText stops); Assert.Empty(results.Samples)
    | other, _, _ -> unexpected other
    // A halt whose cause the full check does not find again publishes nothing.
    match finishWith request [ "frame-ms" ] clean (Some(PrivacyHalted "pass-on")) with
    | Withheld(_, OutputUnchecked), stops, results -> Assert.Empty(stops.Published); Assert.Empty(results.Samples)
    | other, _, _ -> unexpected other

// GH-164 AC-9: output that cannot be checked, a failing fixed recheck or unbuildable files publish nothing after the marker.
[<Fact>]
let ``formal attempt withholds what an open decision leaves undecided`` () =
    let over = Array.create (streamLimit + 1) (byte 'x')
    let cases =
        [ [ "pass-on", (over, Array.empty, Confirmed) ], AfterChecks(), [ "frame-ms" ], OutputUnchecked
          // Unconfirmed cleanup with output that cannot be checked: the reasons are not all known, so no record is written.
          [ "pass-on", (good "pass-on", [| 0xffuy |], Unverified) ], AfterChecks(), [ "frame-ms" ], OutputUnchecked
          [], AfterChecks(Fails = true), [ "frame-ms" ], AfterCheckFailed
          [], AfterChecks(), [ "frame/ms" ], EvidenceUnbuilt ]
    for children, after, metrics, reason in cases do
        let result, log, stops, results = attemptScripted children after ("durable", "durable") metrics
        match result with
        | Withheld(_, actual) -> Assert.Equal(reason, actual)
        | other -> unexpected other
        Assert.Empty(stops.Published)
        Assert.Empty(results.Samples)
        Assert.DoesNotContain("stop", log.List)

// GH-164 AC-9: samples or evidence that are not durable leave the attempt unfinished; evidence never precedes samples.
[<Fact>]
let ``formal attempt holds unpublished samples or evidence`` () =
    for samples, evidence, expectedLog in [ "failed", "durable", [ "samples:cold:1" ]; "uncertain", "durable", [ "samples:cold:1" ]; "throw", "durable", []
                                            "durable", "failed", [ "samples:cold:1"; "evidence:cold:1" ]; "durable", "uncertain", [ "samples:cold:1"; "evidence:cold:1" ]
                                            "durable", "throw", [ "samples:cold:1" ] ] do
        let result, log, stops, _ = attemptScripted [] (AfterChecks()) (samples, evidence) [ "frame-ms" ]
        match result with
        | ResultUnpublished _ -> ()
        | other -> unexpected other
        Assert.Equal<string list>(expectedLog, log.List |> List.filter (fun e -> e.StartsWith "samples" || e.StartsWith "evidence"))
        Assert.Empty(stops.Published)

// GH-164 AC-9: the default result store and after checks refuse.
[<Fact>]
let ``default publication wiring refuses`` () =
    Assert.Equal(Failed, (defaultResults ()).PublishSamples("cold", 0, [| 10uy |]))
    Assert.Equal(Failed, (defaultResults ()).PublishEvidence("cold", 0, [| 10uy |]))
    Assert.Equal("unverified", (defaultAfter ()).IsolationAfter())
    Assert.Throws<InvalidOperationException>(fun () -> (defaultAfter ()).FixedAfter() |> ignore) |> ignore
