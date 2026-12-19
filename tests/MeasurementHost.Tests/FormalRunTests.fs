module MeasurementHost.FormalRunTests

open System
open System.Text
open Xunit
open FormalRunner
open MeasurementHost.CleanupBarrier
open MeasurementHost.CollectionAdapter
open MeasurementHost.FormalAttempt
open MeasurementHost.FormalRun
open MeasurementHost.FormalAttemptTests

// In-memory stop store: records each publication in the shared log and returns the scripted result.
type private MemoryStops(log: Log, result: string) =
    member val Published = ResizeArray<byte array>()
    interface IStopStore with
        member this.PublishStop bytes =
            if result = "throw" then failwith "stop store unavailable"
            this.Published.Add bytes
            log.Add "stop"
            match result with "failed" -> Failed | "uncertain" -> Uncertain | _ -> Durable

type private OperatorFlag() =
    member val Aborted = false with get, set
    interface IOperatorStops with
        member this.Aborted _ = this.Aborted

let private abortRecordRunId = MeasurementHost.OperatorAbortTests.abortRecord.RunId
let private stoppedAt = DateTimeOffset(2026, 12, 20, 1, 2, 3, 456, TimeSpan.Zero)
let private run (stops: IStopStore) (operator: IOperatorStops) ledger store boundary candidate =
    attemptWith 5000 ledger store stops operator boundary lookup (fun () -> stoppedAt) (counter ()) candidate
let private stopText reason =
    "{\"schema\":\"gh164-formal-stop-v1\",\"planId\":\"" + plan + "\",\"runId\":\"formal-1\",\"reason\":\"" + reason + "\",\"stoppedUtc\":\"2026-12-20T01:02:03.456Z\"}\n"

// GH-164 AC-9: unconfirmed cleanup publishes run.stopped.json with the exact v1 bytes after the halted group and nothing after it.
[<Fact>]
let ``formal run publishes the automatic stop record after unconfirmed cleanup`` () =
    let log, ledger, store, boundary = setup WindowsJob Map.empty (Map.ofList [ "pass-on", "unverified" ])
    let stops = MemoryStops(log, "durable")
    match run stops (OperatorFlag()) ledger store boundary request with
    | Stopped(attempt, reason) ->
        Assert.Equal(StopReason.CleanupUnconfirmed, reason)
        Assert.Equal(Some(Stop.CleanupUnconfirmed "pass-on"), attempt.Stop)
    | other -> failwithf "unexpected result: %A" other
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
        | StopUnpublished(_, reason) -> Assert.Equal(StopReason.CleanupUnconfirmed, reason)
        | other -> failwithf "unexpected result for %s: %A" result other
    // A clock that fails while the record is prepared is an unpublished stop as well.
    let log, ledger, store, boundary = setup WindowsJob Map.empty (Map.ofList [ "pass-on", "unverified" ])
    let stops = MemoryStops(log, "durable")
    let failingClock () : DateTimeOffset = failwith "clock unavailable"
    let mutable reads = 0
    let clock () = reads <- reads + 1; (if reads > 1 then failingClock () else stoppedAt)
    match attemptWith 5000 ledger store stops (OperatorFlag()) boundary lookup clock (counter ()) request with
    | StopUnpublished _ -> Assert.Empty(stops.Published)
    | other -> failwithf "unexpected result: %A" other

// GH-164 AC-9: only a v1 stop reason publishes run.stopped.json; runner faults and finished attempts publish none.
[<Fact>]
let ``formal run publishes no stop record without a v1 stop reason`` () =
    let log, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
    let stops = MemoryStops(log, "durable")
    match run stops (OperatorFlag()) ledger store boundary request with
    | Finished attempt -> Assert.Equal(None, attempt.Stop)
    | other -> failwithf "unexpected result: %A" other
    Assert.Empty(stops.Published)
    // Calls: 1 active pass-on, 2 resolved pass-on.
    let log, ledger, store, boundary = setup WindowsJob (Map.ofList [ 2, "failed" ]) Map.empty
    let stops = MemoryStops(log, "durable")
    match run stops (OperatorFlag()) ledger store boundary request with
    | Held attempt -> Assert.Equal(Some(ResolvedUnpublished "pass-on"), attempt.Stop)
    | other -> failwithf "unexpected result: %A" other
    Assert.Empty(stops.Published)
    let log, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
    match run (MemoryStops(log, "durable")) (OperatorFlag()) ledger (MemoryStore(log, "failed")) boundary request with
    | Refused MarkerUnpublished -> ()
    | other -> failwithf "unexpected result: %A" other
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
    | other -> failwithf "unexpected result: %A" other
    Assert.Equal<string list>([ "launch:pass-on" ], launches log)
    Assert.Empty(stops.Published)
    // An aborted run is refused before the marker.
    let log, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
    match run (MemoryStops(log, "durable")) operator ledger store boundary request with
    | Refused RunAborted -> Assert.Empty(log.Entries)
    | other -> failwithf "unexpected result: %A" other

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
        | other -> failwithf "unexpected result for %s: %A" fault other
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
    | other -> failwithf "unexpected result: %A" other

let private finished stop = { Marker = true; Samples = true; Evidence = Some { Validity = Valid; Stop = stop; Consistent = true } }
let private markerOnly = { Marker = true; Samples = false; Evidence = None }
let private evidence stop = { Validity = Valid; Stop = stop; Consistent = true }

// GH-164 AC-9: an operator abort allows the unfinished last attempt that an automatic stop allows, and ends the run.
[<Fact>]
let ``formal run recovery accepts an unfinished last attempt only under a stop or an abort`` () =
    let attempts = [ 0, finished None; 1, markerOnly ]
    Assert.Equal(Ok([ evidence None ], Ended(None, true)), recover attempts None true false false false)
    Assert.Equal(Ok([ evidence None ], Ended(Some StopReason.CleanupUnconfirmed, false)), recover attempts (Some StopReason.CleanupUnconfirmed) false false false false)
    Assert.Equal(Error EvidenceConflict, recover attempts None false false false false)
    // Marker and samples without evidence are also allowed as the last attempt after an abort.
    Assert.Equal(Ok([], Ended(None, true)), recover [ 0, { markerOnly with Samples = true } ] None true false false false)
    // Only the last attempt may be unfinished.
    Assert.Equal(Error EvidenceConflict, recover [ 0, markerOnly; 1, finished None ] None true false false false)

// GH-164 AC-9: automatic stops and operator aborts coexist as a permanent end; completion conflicts with either.
[<Fact>]
let ``formal run recovery combines automatic stops and operator aborts`` () =
    let attempts = [ 0, finished None; 1, finished (Some StopReason.CleanupUnconfirmed) ]
    Assert.Equal(Ok([ evidence None; evidence (Some StopReason.CleanupUnconfirmed) ], Ended(Some StopReason.CleanupUnconfirmed, true)),
                 recover attempts (Some StopReason.CleanupUnconfirmed) true false false false)
    // Without run.stopped.json the evidence stop still ends the run, also next to an operator abort.
    Assert.Equal(Ok([ evidence None; evidence (Some StopReason.CleanupUnconfirmed) ], Ended(Some StopReason.CleanupUnconfirmed, true)),
                 recover attempts None true false false false)
    // v1 evidence stops are compared with the automatic record only; an abort does not hide a mismatch.
    Assert.Equal(Error EvidenceConflict, recover attempts (Some FixedInputChanged) true false false false)
    // An abort after finished attempts ends the run without a v1 reason.
    Assert.Equal(Ok([ evidence None ], Ended(None, true)), recover [ 0, finished None ] None true false false false)
    // Completion and an operator abort cannot both stand, like completion and an automatic stop.
    Assert.Equal(Error EvidenceConflict, recover [ 0, finished None ] None true true true false)
    Assert.Equal(Error EvidenceConflict, recover [ 0, finished None ] (Some PrivateEvidence) false true true false)
    Assert.Equal(Ok([ evidence None ], Completed), recover [ 0, finished None ] None false true true false)
    Assert.Equal(Ok([ evidence None ], Open), recover [ 0, finished None ] None false false false false)
    Assert.Equal(Error EvidenceConflict, recover [ 0, finished None ] None true false false true)

// GH-164 AC-9: a new attempt starts only for an open run whose series decision is to start the next attempt.
[<Fact>]
let ``formal run starts a new attempt only for an open run`` () =
    let one = [ { Validity = Invalid ProcessFailed; Stop = None; Consistent = true } ]
    Assert.True(mayStart 2 4 1 (one, Open))
    Assert.False(mayStart 2 4 1 (one, Ended(None, true)))
    Assert.False(mayStart 2 4 1 (one, Ended(Some StopReason.CleanupUnconfirmed, false)))
    Assert.False(mayStart 2 4 1 (one, Completed))
    // An open run still follows the series decision: pause, defer and complete start nothing.
    Assert.False(mayStart 2 4 0 (one, Open))
    Assert.False(mayStart 1 1 1 (one, Open))
    Assert.False(mayStart 1 4 1 ([ evidence None ], Open))

// GH-164 AC-9: the default stop store and operator abort source refuse, so no formal run can start.
[<Fact>]
let ``default formal run wiring refuses to start`` () =
    Assert.Equal(Failed, (defaultStopStore ()).PublishStop [| 10uy |])
    Assert.True((defaultOperatorStops ()).Aborted "formal-1")
    let log = Log()
    let ledger = MemoryLedger(log, Map.empty)
    match FormalRun.attempt ledger (MemoryStore(log, "durable")) (defaultStopStore ()) (defaultOperatorStops ()) (Boundary(log, WindowsJob, Map.empty)) lookup request with
    | Refused RunAborted -> Assert.Empty(log.Entries)
    | other -> failwithf "unexpected result: %A" other
    match FormalRun.attempt (defaultLedger ()) (defaultStore ()) (defaultStopStore ()) (defaultOperatorStops ()) (defaultBoundary ()) lookup request with
    | Refused _ -> ()
    | other -> failwithf "unexpected result: %A" other
