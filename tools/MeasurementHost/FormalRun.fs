module MeasurementHost.FormalRun

open System
open System.Globalization
open System.IO
open System.Text.Json
open FormalRunner
open MeasurementHost.CollectionAdapter
open MeasurementHost.FormalAttempt

// Runner wiring for a formal run (platform unit 5, second part), in memory only. One attempt is joined to the automatic
// stop record (run.stopped.json, gh164-formal-stop-v1) and to operator abort (gh164-formal-stop-v2), and recovery is
// decided when automatic stops and operator aborts coexist. The defaults refuse, so no formal run can start.
// Not wired: collector output parsing, the privacy check, fixed input rechecks, samples, evidence, completion records,
// the global lock, the registry and run.json, and terminating a running child when an abort arrives.

type IStopStore =
    // Publishes run.stopped.json without replacement.
    abstract PublishStop: bytes: byte array -> Publication

// The runner's view of operator abort for a run. True when the run must not start another child.
type IOperatorStops =
    abstract Aborted: runId: string -> bool

// No real stop store or operator abort source is wired: publication experiments and the abort command must be approved first.
type private RefusingStopStore() =
    interface IStopStore with
        member _.PublishStop _ = Failed

// Without a verified abort source the runner cannot rule out an abort, so every run counts as aborted.
type private RefusingOperatorStops() =
    interface IOperatorStops with
        member _.Aborted _ = true

let defaultStopStore () : IStopStore = RefusingStopStore()
let defaultOperatorStops () : IOperatorStops = RefusingOperatorStops()

// Reads operator abort state from an OperatorAbort snapshot source, with the same blocking rule as
// OperatorAbort.Fixture.CanStartChild: a stop intent, a published record for the run, or any record that is unreadable
// or filed under another run counts as aborted. A failing read is reported by throwing, which the runner treats as aborted.
let operatorStops (snapshot: unit -> OperatorAbort.Snapshot) : IOperatorStops =
    { new IOperatorStops with
        member _.Aborted runId =
            let state = snapshot ()
            let corrupt = state.Published |> Map.exists (fun key bytes -> match OperatorAbort.parse bytes with Ok r -> r.RunId <> key | Error _ -> true)
            corrupt || state.Stopped.Contains runId || state.Published.ContainsKey runId }

let reasonCode = function
    | StopReason.CleanupUnconfirmed -> "cleanup-unconfirmed"
    | FixedInputChanged -> "fixed-input-changed"
    | PrivateEvidence -> "private-evidence"

// run.stopped.json bytes in the runner proposal's key order, UTF-8 without BOM, with a final LF. The time is written in UTC.
let stopBytes (planId: string) (runId: string) (reason: StopReason) (stopped: DateTimeOffset) =
    use buffer = new MemoryStream()
    do
        use writer = new Utf8JsonWriter(buffer)
        writer.WriteStartObject()
        writer.WriteString("schema", "gh164-formal-stop-v1")
        writer.WriteString("planId", planId)
        writer.WriteString("runId", runId)
        writer.WriteString("reason", reasonCode reason)
        writer.WriteString("stoppedUtc", stopped.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture))
        writer.WriteEndObject()
    buffer.WriteByte 10uy
    buffer.ToArray()

type AttemptResult =
    // Nothing was published, or (RunAborted) the run is aborted; no child was started.
    | Refused of Refusal
    | Finished of AttemptRun
    // A runner fault stopped the attempt (an active or resolved record not durable, a preparation failure). No v1 stop
    // reason applies, so no stop record is published; the host barrier and the operator decide what happens next.
    | Held of AttemptRun
    // The stop record is durable. No sample, evidence or later attempt follows.
    | Stopped of AttemptRun * StopReason
    // A stop was detected but its record is not durable: progress is held for the operator, and nothing is resumed.
    | StopUnpublished of AttemptRun * StopReason
    // An operator abort was observed before a launch; the operator's v2 record stands and no v1 record is added.
    | Aborted of AttemptRun

let internal attemptWith (drainMs: int) (ledger: IBarrierLedger) (store: IAttemptStore) (stops: IStopStore) (operator: IOperatorStops)
                         (boundary: IIsolationBoundary) (lookup: string -> string) (clock: unit -> DateTimeOffset)
                         (newToken: unit -> string) (request: AttemptRequest) : AttemptResult =
    let aborted () = operator.Aborted request.RunId
    match runGuarded drainMs ledger store boundary lookup clock newToken aborted request with
    | Error refusal -> Refused refusal
    | Ok run ->
        match run.Stop with
        | None -> Finished run
        | Some(OperatorAborted _) -> Aborted run
        | Some(Stop.CleanupUnconfirmed _) ->
            let reason = StopReason.CleanupUnconfirmed
            // The adapter has already halted the later groups. The stop record comes first; nothing is published after it.
            let published = try stops.PublishStop(stopBytes request.PlanId request.RunId reason (clock ())) with _ -> Uncertain
            if published = Durable then Stopped(run, reason) else StopUnpublished(run, reason)
        | Some _ -> Held run

let attempt ledger store stops operator boundary lookup request =
    attemptWith 5000 ledger store stops operator boundary lookup (fun () -> DateTimeOffset.UtcNow) (fun () -> Guid.NewGuid().ToString("N")) request

type Ending =
    | Open
    | Completed
    // Permanent end: the automatic v1 reason (from run.stopped.json, or from finished evidence when the file is missing)
    // and whether an operator abort exists. Both may be present; neither allows a resume.
    | Ended of automatic: StopReason option * operatorAbort: bool

let recover (attempts: (int * Attempt) list) (automatic: StopReason option) (operatorAbort: bool) complete completionMatches hasUnknown
    : Result<Evidence list * Ending, Error> =
    // A completion record and an operator abort cannot both stand, like completion and an automatic stop.
    if complete && operatorAbort then Error EvidenceConflict
    else
        // An operator abort allows the same unfinished last attempt as an automatic stop. Finished v1 evidence stops are
        // compared with the automatic record only, because v1 evidence cannot express operator-abort.
        match recoverAllowing (automatic.IsSome || operatorAbort) attempts automatic complete completionMatches hasUnknown with
        | Error e -> Error e
        | Ok evidence ->
            let reason = automatic |> Option.orElse (evidence |> List.tryPick (fun e -> e.Stop))
            if reason.IsSome || operatorAbort then Ok(evidence, Ended(reason, operatorAbort))
            elif complete then Ok(evidence, Completed)
            else Ok(evidence, Open)

// A new attempt may start only for an open run whose series decision is StartNext.
let mayStart (target: int) (maximum: int) (limit: int) (evidence: Evidence list, ending: Ending) =
    ending = Open && decide target maximum limit evidence None = Ok StartNext
