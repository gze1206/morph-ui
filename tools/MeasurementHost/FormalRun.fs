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
// An attempt starts only with a StartPermit for its plan, run, cache and number, which only mayStart creates from a
// Recovered, which only recover creates, and only when no run.stopped.json exists for the run. recover takes its inputs
// from the caller; attempt rechecks only the stop record and operator abort, not completion or the series decision.
// Not wired: collector output parsing, the privacy check, fixed input rechecks, samples, evidence, completion records,
// the global lock, the registry and run.json, and terminating a running child when an abort arrives.

type IStopStore =
    // True when run.stopped.json exists or may exist for the run. A store that cannot tell must report true.
    abstract Recorded: runId: string -> bool
    // Publishes run.stopped.json without replacement.
    abstract PublishStop: bytes: byte array -> Publication

// The runner's view of operator abort for a run. True when the run must not start another child.
type IOperatorStops =
    abstract Aborted: runId: string -> bool

// No real stop store or operator abort source is wired: publication experiments and the abort command must be approved first.
type private RefusingStopStore() =
    interface IStopStore with
        member _.Recorded _ = true
        member _.PublishStop _ = Failed

// Without a verified abort source the runner cannot rule out an abort, so every run counts as aborted.
type private RefusingOperatorStops() =
    interface IOperatorStops with
        member _.Aborted _ = true

let defaultStopStore () : IStopStore = RefusingStopStore()
let defaultOperatorStops () : IOperatorStops = RefusingOperatorStops()

// Reads operator abort state from an OperatorAbort snapshot source. It applies the abort conditions of
// OperatorAbort.Fixture.CanStartChild: a stop intent, a published record for the run, or any record that is unreadable or
// filed under another run counts as aborted. Unlike CanStartChild it checks damaged records on every read, and it does not
// check the recovery fence; the barrier ledger's Inspect must refuse while a fence or an unresolved record exists.
// A failing read is reported by throwing, which the runner treats as aborted.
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

type Ending =
    | Open
    | Completed
    // Permanent end: the automatic v1 reason (from run.stopped.json, or from finished evidence when the file is missing)
    // and whether an operator abort exists. Both may be present; neither allows a resume.
    | Ended of automatic: StopReason option * operatorAbort: bool

// A recovery result for one series (plan, run and cache) of a run. Only recover creates one, but recover reads no store:
// the attempts, stop records, completion and abort are whatever the caller passes, and nothing checks them against the
// store. A Recovered only shows that the caller went through recover.
[<Sealed>]
type Recovered internal (planId: string, runId: string, cache: string, evidence: Evidence list, ending: Ending, next: int) =
    member _.PlanId = planId
    member _.RunId = runId
    member _.Cache = cache
    member _.Evidence = evidence
    member _.Ending = ending
    // The attempt number that would start next: the attempts are numbered 0..n-1 without gaps.
    member _.NextAttempt = next

// Permission to start one attempt of one series: the plan, run, cache and attempt number must all match the request.
// Only mayStart creates one. attempt consumes it before any other check, so a refused attempt also uses it up. "Once" is
// per permit object: calling mayStart twice on the same Recovered gives two permits for the same attempt. Here only the
// no-replace marker publication stops the second; the global lock is not wired yet.
[<Sealed; AllowNullLiteral>]
type StartPermit internal (planId: string, runId: string, cache: string, attempt: int) =
    let gate = obj ()
    let mutable used = false
    member _.PlanId = planId
    member _.RunId = runId
    member _.Cache = cache
    member _.Attempt = attempt
    member internal _.Take(request: AttemptRequest) =
        lock gate (fun () ->
            if used || request.PlanId <> planId || request.RunId <> runId || request.Cache <> cache || request.Attempt <> attempt then false
            else
                used <- true
                true)

let recover (planId: string) (runId: string) (cache: string) (attempts: (int * Attempt) list) (automatic: StopReason option) (operatorAbort: bool) complete completionMatches hasUnknown
    : Result<Recovered, Error> =
    // A completion record and an operator abort cannot both stand, like completion and an automatic stop.
    if complete && operatorAbort then Error EvidenceConflict
    else
        // An operator abort allows the same unfinished last attempt as an automatic stop. Finished v1 evidence stops are
        // compared with the automatic record only, because v1 evidence cannot express operator-abort.
        match recoverAllowing (automatic.IsSome || operatorAbort) attempts automatic complete completionMatches hasUnknown with
        | Error e -> Error e
        | Ok evidence ->
            let reason = automatic |> Option.orElse (evidence |> List.tryPick (fun e -> e.Stop))
            let ending =
                if reason.IsSome || operatorAbort then Ended(reason, operatorAbort)
                elif complete then Completed
                else Open
            Ok(Recovered(planId, runId, cache, evidence, ending, attempts.Length))

// A new attempt may start only for an open run whose series decision is StartNext.
let mayStart (target: int) (maximum: int) (limit: int) (recovered: Recovered) : StartPermit option =
    if recovered.Ending = Open && decide target maximum limit recovered.Evidence None = Ok StartNext then
        Some(StartPermit(recovered.PlanId, recovered.RunId, recovered.Cache, recovered.NextAttempt))
    else None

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
    // The permit is missing, already used (also by a refused attempt), or for another plan, run, series or attempt.
    // Nothing was published.
    | NotPermitted
    // run.stopped.json exists or cannot be ruled out. Nothing was published.
    | StopRecorded

let internal attemptWith (drainMs: int) (ledger: IBarrierLedger) (store: IAttemptStore) (stops: IStopStore) (operator: IOperatorStops)
                         (boundary: IIsolationBoundary) (lookup: string -> string) (clock: unit -> DateTimeOffset)
                         (newToken: unit -> string) (permit: StartPermit) (request: AttemptRequest) : AttemptResult =
    let aborted () = operator.Aborted request.RunId
    // Only a permit from mayStart for this plan, run, series and attempt number starts an attempt, and only once.
    if isNull permit || not (permit.Take request) then NotPermitted
    // run.stopped.json ends the run permanently, even after operator recovery resolved its barrier records.
    elif (try stops.Recorded request.RunId with _ -> true) then StopRecorded
    else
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

let attempt ledger store stops operator boundary lookup permit request =
    attemptWith 5000 ledger store stops operator boundary lookup (fun () -> DateTimeOffset.UtcNow) (fun () -> Guid.NewGuid().ToString("N")) permit request
