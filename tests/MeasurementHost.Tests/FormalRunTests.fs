module MeasurementHost.FormalRunTests

open System
open System.Text
open Xunit
open FormalRunner
open MeasurementHost.CleanupBarrier
open MeasurementHost.CollectionAdapter
open MeasurementHost.FormalAttempt
open MeasurementHost.FormalRun
open MeasurementHost.FormalPublication
open MeasurementHost.FormalAttemptTests

// In-memory stop store: records each publication in the shared log and returns the scripted result.
type MemoryStops(log: Log, result: string) =
    member val Published = ResizeArray<byte array>()
    // A run.stopped.json that was published before this store was opened, for example before a restart.
    member val Present = false with get, set
    member val RecordedFails = false with get, set
    interface IStopStore with
        member this.Recorded _ =
            if this.RecordedFails then failwith "stop store unreadable"
            this.Present || this.Published.Count > 0
        member this.PublishStop bytes =
            if result = "throw" then failwith "stop store unavailable"
            this.Published.Add bytes
            log.Add "stop"
            match result with "failed" -> Failed | "uncertain" -> Uncertain | _ -> Durable

type OperatorFlag() =
    member val Aborted = false with get, set
    interface IOperatorStops with
        member this.Aborted _ = this.Aborted

// In-memory result store: samples and evidence publications in the shared log, with a scripted result per file.
type MemoryResults(log: Log, samples: string, evidence: string) =
    member val Samples = ResizeArray<byte array>()
    member val Evidence = ResizeArray<byte array>()
    new(log) = MemoryResults(log, "durable", "durable")
    interface IResultStore with
        member this.PublishSamples(cache, attempt, bytes) =
            if samples = "throw" then failwith "result store unavailable"
            this.Samples.Add bytes
            log.Add(sprintf "samples:%s:%d" cache attempt)
            match samples with "failed" -> Failed | "uncertain" -> Uncertain | _ -> Durable
        member this.PublishEvidence(cache, attempt, bytes) =
            if evidence = "throw" then failwith "result store unavailable"
            this.Evidence.Add bytes
            log.Add(sprintf "evidence:%s:%d" cache attempt)
            match evidence with "failed" -> Failed | "uncertain" -> Uncertain | _ -> Durable

// Scripted after checks. FixedAfter throws when Fails is set.
type AfterChecks(isolation: string, fixedAfter: FormalEvidence.FixedAfter option) =
    member val Fails = false with get, set
    member val Calls = 0 with get, set
    new() = AfterChecks("unchanged", None)
    interface IAfterChecks with
        member _.IsolationAfter() = isolation
        member this.FixedAfter() =
            this.Calls <- this.Calls + 1
            if this.Fails then failwith "fixed recheck failed"
            fixedAfter

let target = { Engine = "threejs"; Workload = "wrappers"; Stage = "display"; Warmup = 3; Fixed = None }
let publisherWith (results: IResultStore) (after: IAfterChecks) =
    { Results = results; After = after; Target = target; Metrics = [ "frame-ms" ]; Home = "C:\\Users\\alice"; User = "alice" }
let publisher (log: Log) = publisherWith (MemoryResults(log)) (AfterChecks())

// A result of the wrong shape fails as an assertion, so mutation runs see assertion evidence.
let private unexpected (value: obj) = Assert.True(false, sprintf "unexpected result: %A" value)
let private abortRecordRunId = MeasurementHost.OperatorAbortTests.abortRecord.RunId
let private stoppedAt = DateTimeOffset(2026, 12, 20, 1, 2, 3, 456, TimeSpan.Zero)
let private finished stop = { Marker = true; Samples = true; Evidence = Some { Validity = Valid; Stop = stop; Consistent = true } }
let private finishedInvalid = { Marker = true; Samples = true; Evidence = Some { Validity = Invalid ProcessFailed; Stop = None; Consistent = true } }
let private markerOnly = { Marker = true; Samples = false; Evidence = None }
let private evidence stop = { Validity = Valid; Stop = stop; Consistent = true }
let private recovered attempts automatic abort complete matches unknown =
    recover plan "formal-1" "cold" attempts automatic abort complete matches unknown |> Result.map (fun r -> r.Evidence, r.Ending)
// A permit as the runner obtains it: recover the finished invalid attempts before this one, then ask mayStart.
let private permitFor (candidate: AttemptRequest) =
    match recover candidate.PlanId candidate.RunId candidate.Cache (List.init candidate.Attempt (fun i -> i, finishedInvalid)) None false false false false with
    | Ok r -> match mayStart 9 9 1 r with Some permit -> permit | None -> failwith "no permit"
    | Error e -> failwithf "recover failed: %A" e
let private runWith (stops: IStopStore) (operator: IOperatorStops) ledger store boundary permit candidate =
    attemptWith 5000 ledger store stops operator boundary lookup (fun () -> stoppedAt) (counter ()) (publisher (Log())) permit candidate
let private run stops operator ledger store boundary candidate = runWith stops operator ledger store boundary (permitFor candidate) candidate
let private stopText reason =
    "{\"schema\":\"gh164-formal-stop-v1\",\"planId\":\"" + plan + "\",\"runId\":\"formal-1\",\"reason\":\"" + reason + "\",\"stoppedUtc\":\"2026-12-20T01:02:03.456Z\"}\n"

// GH-164 AC-9: unconfirmed cleanup publishes run.stopped.json with the exact v1 bytes after the halted group and nothing after it.
[<Fact>]
let ``formal run publishes the automatic stop record after unconfirmed cleanup`` () =
    let log, ledger, store, boundary = setup WindowsJob Map.empty (Map.ofList [ "pass-on", "unverified" ])
    let stops = MemoryStops(log, "durable")
    match run stops (OperatorFlag()) ledger store boundary request with
    | Stopped(attempt, reasons) ->
        Assert.Equal<StopReason list>([ StopReason.CleanupUnconfirmed ], reasons)
        Assert.Equal(Some(Stop.CleanupUnconfirmed "pass-on"), attempt.Stop)
    | other -> unexpected other
    Assert.Equal<string list>([ "marker:cold:1"; "active:pass-on"; "launch:pass-on"; "stop" ], log.List)
    Assert.Equal(stopText "cleanup-unconfirmed", Encoding.UTF8.GetString stops.Published[0])
    // The barrier stays unresolved, so the stop does not release the host for the next attempt.
    Assert.Equal(Some(Incomplete(Set.ofList [ "token-1" ])), inspected ledger)
    // The stop time is written in UTC whatever offset the clock reports.
    let local = DateTimeOffset(2026, 12, 20, 10, 2, 3, 456, TimeSpan.FromHours 9.)
    Assert.True((stops.Published[0] = stopBytes plan "formal-1" StopReason.CleanupUnconfirmed local))
    Assert.Equal<string list>([ "cleanup-unconfirmed"; "fixed-input-changed"; "private-evidence" ],
                              [ reasonCode StopReason.CleanupUnconfirmed; reasonCode FixedInputChanged; reasonCode PrivateEvidence ])

// GH-164 AC-9: a stop record that is not durable holds the run; the result never reads as published.
[<Fact>]
let ``formal run holds the run when the stop record is not durable`` () =
    for result in [ "failed"; "uncertain"; "throw" ] do
        let log, ledger, store, boundary = setup WindowsJob Map.empty (Map.ofList [ "pass-on", "unverified" ])
        match run (MemoryStops(log, result)) (OperatorFlag()) ledger store boundary request with
        | StopUnpublished(_, reasons) -> Assert.Equal<StopReason list>([ StopReason.CleanupUnconfirmed ], reasons)
        | other -> unexpected other
    // A clock that fails while the record is prepared is an unpublished stop as well.
    let log, ledger, store, boundary = setup WindowsJob Map.empty (Map.ofList [ "pass-on", "unverified" ])
    let stops = MemoryStops(log, "durable")
    let failingClock () : DateTimeOffset = failwith "clock unavailable"
    let mutable reads = 0
    let clock () = reads <- reads + 1; (if reads > 1 then failingClock () else stoppedAt)
    match attemptWith 5000 ledger store stops (OperatorFlag()) boundary lookup clock (counter ()) (publisher log) (permitFor request) request with
    | StopUnpublished _ -> Assert.Empty(stops.Published)
    | other -> unexpected other

// GH-164 AC-9: only a v1 stop reason publishes run.stopped.json; runner faults and finished attempts publish none.
[<Fact>]
let ``formal run publishes no stop record without a v1 stop reason`` () =
    let log, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
    let stops = MemoryStops(log, "durable")
    match run stops (OperatorFlag()) ledger store boundary request with
    | Recorded(attempt, _) -> Assert.Equal(None, attempt.Stop)
    | other -> unexpected other
    Assert.Empty(stops.Published)
    // Calls: 1 active pass-on, 2 resolved pass-on.
    let log, ledger, store, boundary = setup WindowsJob (Map.ofList [ 2, "failed" ]) Map.empty
    let stops = MemoryStops(log, "durable")
    match run stops (OperatorFlag()) ledger store boundary request with
    | Held attempt -> Assert.Equal(Some(ResolvedUnpublished "pass-on"), attempt.Stop)
    | other -> unexpected other
    Assert.Empty(stops.Published)
    let log, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
    match run (MemoryStops(log, "durable")) (OperatorFlag()) ledger (MemoryStore(log, "failed")) boundary request with
    | Refused MarkerUnpublished -> ()
    | other -> unexpected other
    Assert.Equal<string list>([ "marker:cold:1" ], log.List)

// GH-164 AC-9: an operator abort during the attempt ends it before the next launch and adds no v1 stop record.
[<Fact>]
let ``formal run stops launching after an operator abort and publishes no automatic stop`` () =
    let log, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
    let operator = OperatorFlag()
    boundary.AfterLaunch <- fun _ -> operator.Aborted <- true
    let stops = MemoryStops(log, "durable")
    match run stops operator ledger store boundary request with
    | Aborted attempt -> Assert.Equal(Some(OperatorAborted "pass-off"), attempt.Stop)
    | other -> unexpected other
    Assert.Equal<string list>([ "launch:pass-on" ], launches log)
    Assert.Empty(stops.Published)
    // An aborted run is refused before the marker.
    let log, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
    match run (MemoryStops(log, "durable")) operator ledger store boundary request with
    | Refused RunAborted -> Assert.Empty(log.Entries)
    | other -> unexpected other

// GH-164 AC-9: the operator abort record service is what the runner reads: a stop intent or a record refuses the run.
[<Fact>]
let ``formal run reads operator abort from the abort record service`` () =
    let candidate = { request with RunId = abortRecordRunId }
    for fault in [ "none"; "before-publish"; "publish-lost" ] do
        let _, _, service = MeasurementHost.OperatorAbortTests.fixture ()
        let stops = operatorStops service.Snapshot
        Assert.False(stops.Aborted abortRecordRunId)
        service.Abort("fixture-operator", MeasurementHost.OperatorAbortTests.abortRecord, MeasurementHost.OperatorAbortTests.abortEvidence, false, MeasurementHost.AnchorTests.recoveryNow, fault) |> ignore
        Assert.True(stops.Aborted abortRecordRunId)
        Assert.False(stops.Aborted "formal-other")
        let log, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
        match run (MemoryStops(log, "durable")) stops ledger store boundary candidate with
        | Refused RunAborted -> Assert.Empty(log.Entries)
        | other -> unexpected other
    // A published record alone, without the stop intent, still aborts the run.
    let _, _, service = MeasurementHost.OperatorAbortTests.fixture ()
    service.Abort("fixture-operator", MeasurementHost.OperatorAbortTests.abortRecord, MeasurementHost.OperatorAbortTests.abortEvidence, false, MeasurementHost.AnchorTests.recoveryNow, "none") |> ignore
    let published = { service.Snapshot() with Stopped = Set.empty }
    Assert.True((operatorStops (fun () -> published)).Aborted abortRecordRunId)
    // An unreadable record or one filed under another run blocks every run.
    let misfiled = { published with Published = Map.ofList [ "formal-other", published.Published[abortRecordRunId] ] }
    Assert.True((operatorStops (fun () -> misfiled)).Aborted "formal-1")
    let unreadable = { published with Published = Map.ofList [ "formal-other", [| 1uy |] ] }
    Assert.True((operatorStops (fun () -> unreadable)).Aborted "formal-1")
    // A snapshot that cannot be read refuses the attempt.
    let failing = operatorStops (fun () -> failwith "abort service unavailable")
    let log, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
    match run (MemoryStops(log, "durable")) failing ledger store boundary request with
    | Refused RunAborted -> Assert.Empty(log.Entries)
    | other -> unexpected other

// GH-164 AC-9: an operator abort allows the unfinished last attempt that an automatic stop allows, and ends the run.
[<Fact>]
let ``formal run recovery accepts an unfinished last attempt only under a stop or an abort`` () =
    let attempts = [ 0, finished None; 1, markerOnly ]
    Assert.Equal(Ok([ evidence None ], Ended([], true)), recovered attempts None true false false false)
    Assert.Equal(Ok([ evidence None ], Ended([ StopReason.CleanupUnconfirmed ], false)), recovered attempts (Some StopReason.CleanupUnconfirmed) false false false false)
    Assert.Equal(Error EvidenceConflict, recovered attempts None false false false false)
    // Marker and samples without evidence are also allowed as the last attempt after an abort.
    Assert.Equal(Ok([], Ended([], true)), recovered [ 0, { markerOnly with Samples = true } ] None true false false false)
    // Only the last attempt may be unfinished.
    Assert.Equal(Error EvidenceConflict, recovered [ 0, markerOnly; 1, finished None ] None true false false false)

// GH-164 AC-9: automatic stops and operator aborts coexist as a permanent end; completion conflicts with either.
[<Fact>]
let ``formal run recovery combines automatic stops and operator aborts`` () =
    let attempts = [ 0, finished None; 1, finished (Some StopReason.CleanupUnconfirmed) ]
    Assert.Equal(Ok([ evidence None; evidence (Some StopReason.CleanupUnconfirmed) ], Ended([ StopReason.CleanupUnconfirmed ], true)),
                 recovered attempts (Some StopReason.CleanupUnconfirmed) true false false false)
    // Without run.stopped.json the evidence stop still ends the run, also next to an operator abort.
    Assert.Equal(Ok([ evidence None; evidence (Some StopReason.CleanupUnconfirmed) ], Ended([ StopReason.CleanupUnconfirmed ], true)),
                 recovered attempts None true false false false)
    // v1 evidence stops are compared with the automatic record only; an abort does not hide a mismatch.
    Assert.Equal(Error EvidenceConflict, recovered attempts (Some FixedInputChanged) true false false false)
    // An abort after finished attempts ends the run without a v1 reason.
    Assert.Equal(Ok([ evidence None ], Ended([], true)), recovered [ 0, finished None ] None true false false false)
    // Completion and an operator abort cannot both stand, like completion and an automatic stop.
    Assert.Equal(Error EvidenceConflict, recovered [ 0, finished None ] None true true true false)
    Assert.Equal(Error EvidenceConflict, recovered [ 0, finished None ] (Some PrivateEvidence) false true true false)
    Assert.Equal(Ok([ evidence None ], Completed), recovered [ 0, finished None ] None false true true false)
    Assert.Equal(Ok([ evidence None ], Open), recovered [ 0, finished None ] None false false false false)
    Assert.Equal(Error EvidenceConflict, recovered [ 0, finished None ] None true false false true)

// GH-164 AC-9: a new attempt starts only for an open run whose series decision is to start the next attempt.
[<Fact>]
let ``formal run starts a new attempt only for an open run`` () =
    let permit attempts automatic abort complete limit target maximum =
        match recover plan "formal-1" "cold" attempts automatic abort complete complete false with
        | Ok r -> mayStart target maximum limit r
        | Error e -> failwithf "recover failed: %A" e
    let one = [ 0, finishedInvalid ]
    match permit one None false false 1 2 4 with
    | Some p -> Assert.Equal((plan, "formal-1", "cold", 1), (p.PlanId, p.RunId, p.Cache, p.Attempt))
    | None -> Assert.True(false, "an open run with StartNext must be permitted")
    Assert.Equal(None, permit one None true false 1 2 4)
    Assert.Equal(None, permit [ 0, finished (Some StopReason.CleanupUnconfirmed) ] None false false 1 2 4)
    Assert.Equal(None, permit [ 0, finished None ] None false true 1 2 4)
    // An open run still follows the series decision: pause, defer and complete start nothing.
    Assert.Equal(None, permit one None false false 0 2 4)
    Assert.Equal(None, permit one None false false 1 1 1)
    Assert.Equal(None, permit [ 0, finished None ] None false false 1 1 4)

// GH-164 AC-9: an attempt starts only with an unused permit for its own plan, run, series and attempt number.
[<Fact>]
let ``formal run starts an attempt only with a matching unused permit`` () =
    let fresh () = setup WindowsJob Map.empty Map.empty
    let log, ledger, store, boundary = fresh ()
    let permit = permitFor request
    match runWith (MemoryStops(log, "durable")) (OperatorFlag()) ledger store boundary permit request with
    | Recorded _ -> ()
    | other -> unexpected other
    // A used permit, a missing permit, and permits for another attempt, run, series or plan start nothing. A cold permit
    // must not start a warm attempt with the same number, which could leave a gap in a completed warm series.
    let other = permitFor { request with Attempt = 2 }
    let foreign = permitFor { request with RunId = "formal-2" }
    let warm = permitFor { request with Cache = "warm" }
    let otherPlan = permitFor { request with PlanId = String('b', 64) }
    for candidate in [ permit; null; other; foreign; warm; otherPlan ] do
        let log, ledger, store, boundary = fresh ()
        match runWith (MemoryStops(log, "durable")) (OperatorFlag()) ledger store boundary candidate request with
        | NotPermitted -> Assert.Empty(log.Entries); Assert.Equal(0, ledger.Calls)
        | result -> unexpected result

// GH-164 AC-9: run.stopped.json ends the run even after recovery resolved its barrier records.
[<Fact>]
let ``formal run refuses a run whose stop record exists`` () =
    let log, ledger, store, boundary = setup WindowsJob Map.empty (Map.ofList [ "pass-on", "unverified" ])
    let stops = MemoryStops(log, "durable")
    match run stops (OperatorFlag()) ledger store boundary request with
    | Stopped _ -> ()
    | other -> unexpected other
    // Recovery has resolved the barrier (a fresh ledger), and a caller asks for the next attempt of the same run.
    let log, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
    match run stops (OperatorFlag()) ledger store boundary { request with Attempt = 2 } with
    | StopRecorded -> Assert.Empty(log.Entries)
    | other -> unexpected other
    // A stop record found on restart, and a store that cannot be read, refuse the same way.
    for present, fails in [ true, false; false, true ] do
        let log, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
        let stops = MemoryStops(log, "durable", Present = present, RecordedFails = fails)
        match run stops (OperatorFlag()) ledger store boundary request with
        | StopRecorded -> Assert.Empty(log.Entries); Assert.Equal(0, ledger.Calls)
        | other -> unexpected other

// GH-164 AC-9: the isolation method is read once, so a boundary that changes its answer cannot skip the stop record.
[<Fact>]
let ``formal run reads the isolation method once`` () =
    let log, ledger, store, inner = setup WindowsJob Map.empty (Map.ofList [ "pass-on", "unverified" ])
    let mutable reads = 0
    let boundary =
        { new IIsolationBoundary with
            member _.Method =
                reads <- reads + 1
                if reads > 1 then failwith "method changed" else WindowsJob
            member _.JobHandle = RunnerOnlyKillOnClose
            member _.Launch spec = (inner :> IIsolationBoundary).Launch spec }
    let stops = MemoryStops(log, "durable")
    match run stops (OperatorFlag()) ledger store boundary request with
    | Stopped(_, reasons) -> Assert.Equal<StopReason list>([ StopReason.CleanupUnconfirmed ], reasons)
    | other -> unexpected other
    Assert.Equal(1, reads)
    Assert.Equal(1, stops.Published.Count)

// GH-164 AC-9: a scope handle that fails to close is unconfirmed cleanup, and the run publishes its stop record.
[<Fact>]
let ``formal run stops the run when a scope handle cannot be released`` () =
    let log, ledger, store, boundary = setup WindowsJob Map.empty (Map.ofList [ "pass-on", "release-fails" ])
    let stops = MemoryStops(log, "durable")
    match run stops (OperatorFlag()) ledger store boundary request with
    | Stopped(attempt, reasons) ->
        Assert.Equal<StopReason list>([ StopReason.CleanupUnconfirmed ], reasons)
        Assert.Equal(("pass-on", "ok", "unverified"), (attempt.Outcomes.Head.Group, attempt.Outcomes.Head.Status, attempt.Outcomes.Head.TreeCleanup))
    | other -> unexpected other
    Assert.Equal(Some(Incomplete(Set.ofList [ "token-1" ])), inspected ledger)

// GH-164 AC-9: the default stop store, operator abort source and boundary refuse, so no formal run can start.
[<Fact>]
let ``default formal run wiring refuses to start`` () =
    Assert.Equal(Failed, (defaultStopStore ()).PublishStop [| 10uy |])
    Assert.True((defaultStopStore ()).Recorded "formal-1")
    Assert.True((defaultOperatorStops ()).Aborted "formal-1")
    // With a stop store that has no record, the default operator abort source refuses before anything is published.
    let log = Log()
    let ledger = MemoryLedger(log, Map.empty)
    match runWith (MemoryStops(log, "durable")) (defaultOperatorStops ()) ledger (MemoryStore(log, "durable")) (Boundary(log, WindowsJob, Map.empty)) (permitFor request) request with
    | Refused RunAborted -> Assert.Empty(log.Entries)
    | other -> unexpected other
    // All defaults: the default stop store cannot rule out a stop record, so the run is refused there first.
    let defaults = { Results = defaultResults (); After = defaultAfter (); Target = target; Metrics = [ "frame-ms" ]; Home = ""; User = "" }
    match FormalRun.attempt (defaultLedger ()) (defaultStore ()) (defaultStopStore ()) (defaultOperatorStops ()) (defaultBoundary ()) lookup defaults (permitFor request) request with
    | StopRecorded -> ()
    | other -> unexpected other
