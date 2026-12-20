module MeasurementHost.FormalRun

open System
open FormalRunner
open FormalEvidence
open MeasurementHost.CollectionAdapter
open MeasurementHost.FormalAttempt
open MeasurementHost.FormalPublication

// Runner wiring for a formal run (platform unit 5), in memory only. One attempt is joined to the privacy check of the
// children's raw output, the automatic stop record (run.stopped.json: gh164-formal-stop-v1 for one reason, v3 for two),
// operator abort (gh164-formal-stop-v2), and sample and evidence publication. Recovery is decided when automatic stops
// and operator aborts coexist. The defaults refuse, so no formal run can start.
// An attempt starts only with a StartPermit for its plan, run, cache and number, which only mayStart creates from a
// Recovered, which only recover creates, and only when no run.stopped.json exists for the run. recover takes its inputs
// from the caller; attempt rechecks only the stop record and operator abort, not completion or the series decision.
// Not wired: real fixed input rechecks and isolation probes (IAfterChecks doubles stand in), completion records, the
// global lock, the registry and run.json, and terminating a running child when an abort arrives.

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

// Publishes <cache>/<attempt>.samples.json and .evidence.json without replacement.
type IResultStore =
    abstract PublishSamples: cache: string * attempt: int * bytes: byte array -> Publication
    abstract PublishEvidence: cache: string * attempt: int * bytes: byte array -> Publication

// Checks made after the groups ran. IsolationAfter is "unchanged", "changed" or "unverified"; any other value or an
// exception counts as "unverified". FixedAfter is None for a plan without fixed inputs; an exception holds the attempt.
type IAfterChecks =
    abstract IsolationAfter: unit -> string
    abstract FixedAfter: unit -> FixedAfter option

// What the runner needs to turn an attempt into public files: the store, the after checks, the collector target, the
// plan's metric names in order, and the home directory and user name the privacy check looks for.
type Publisher = { Results: IResultStore; After: IAfterChecks; Target: Target; Metrics: string list; Home: string; User: string }

type private RefusingResults() =
    interface IResultStore with
        member _.PublishSamples(_, _, _) = Failed
        member _.PublishEvidence(_, _, _) = Failed

// Without real probes nothing after the run can be confirmed: the isolation is unverified and the fixed recheck fails.
type private RefusingAfter() =
    interface IAfterChecks with
        member _.IsolationAfter() = "unverified"
        member _.FixedAfter() = raise (InvalidOperationException "no fixed input recheck is wired")

let defaultResults () : IResultStore = RefusingResults()
let defaultAfter () : IAfterChecks = RefusingAfter()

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

let reasonCode = FormalPublication.reasonCode

// run.stopped.json bytes for one reason: the unchanged gh164-formal-stop-v1 format. See stopRecordBytes for two reasons.
let stopBytes (planId: string) (runId: string) (reason: StopReason) (stopped: DateTimeOffset) =
    stopRecordBytes planId runId [ reason ] stopped

type Ending =
    | Open
    | Completed
    // Permanent end: the automatic reasons (from run.stopped.json, v1 or v3, or from finished evidence when the file is
    // missing) and whether an operator abort exists. Both may be present; neither allows a resume.
    | Ended of automatic: StopReason list * operatorAbort: bool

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

// automatic: the reasons of run.stopped.json, empty when there is none. A v3 record carries two reasons; any other list
// that a stop record cannot carry is a conflict.
let recoverReasons (planId: string) (runId: string) (cache: string) (attempts: (int * Attempt) list) (automatic: StopReason list) (operatorAbort: bool) complete completionMatches hasUnknown
    : Result<Recovered, Error> =
    // A completion record and an operator abort cannot both stand, like completion and an automatic stop.
    if complete && operatorAbort then Error EvidenceConflict
    elif not automatic.IsEmpty && not (canonicalReasons automatic) then Error EvidenceConflict
    else
        // Finished v1 evidence carries at most one stop. It is compared with the record's first reason: a cleanup or fixed
        // input reason, or private-evidence alone. A v3 record is written instead of evidence, so its private-evidence
        // reason never appears in evidence.
        let primary = List.tryHead automatic
        // An operator abort allows the same unfinished last attempt as an automatic stop. Finished v1 evidence stops are
        // compared with the automatic record only, because v1 evidence cannot express operator-abort.
        match recoverAllowing (primary.IsSome || operatorAbort) attempts primary complete completionMatches hasUnknown with
        | Error e -> Error e
        | Ok evidence ->
            let reasons = if automatic.IsEmpty then evidence |> List.choose (fun e -> e.Stop) |> List.truncate 1 else automatic
            let ending =
                if not reasons.IsEmpty || operatorAbort then Ended(reasons, operatorAbort)
                elif complete then Completed
                else Open
            Ok(Recovered(planId, runId, cache, evidence, ending, attempts.Length))

// recover with at most one automatic reason, as a v1 record carries.
let recover planId runId cache attempts (automatic: StopReason option) operatorAbort complete completionMatches hasUnknown =
    recoverReasons planId runId cache attempts (Option.toList automatic) operatorAbort complete completionMatches hasUnknown

// A new attempt may start only for an open run whose series decision is StartNext.
let mayStart (target: int) (maximum: int) (limit: int) (recovered: Recovered) : StartPermit option =
    if recovered.Ending = Open && decide target maximum limit recovered.Evidence None = Ok StartNext then
        Some(StartPermit(recovered.PlanId, recovered.RunId, recovered.Cache, recovered.NextAttempt))
    else None

// Why an attempt was withheld: an open decision of the evidence contract leaves no safe record to publish.
type Withholding =
    // A child's raw stdout or stderr was not read completely (output limit, drain timeout) or is not valid UTF-8, so the
    // privacy check cannot finish. Whether this is private-evidence, and its priority over output-limit, is undecided.
    | OutputUnchecked
    // The fixed input recheck failed, so whether fixed-input-changed applies is unknown.
    | AfterCheckFailed
    // The samples or evidence cannot be built under the contract: an invalid plan, or a file over 1 MiB. Recovery from an
    // oversized file is undecided.
    | EvidenceUnbuilt

type AttemptResult =
    // Nothing was published, or (RunAborted) the run is aborted; no child was started.
    | Refused of Refusal
    // Samples and then evidence are durable, and no automatic stop applies.
    | Recorded of AttemptRun * Evidence
    // A runner fault stopped the attempt (an active or resolved record not durable, a preparation failure). No automatic
    // stop reason applies, so no stop record is published; the host barrier and the operator decide what happens next.
    | Held of AttemptRun
    // The stop record is durable: v1 for one reason, v3 for two. No sample, evidence or later attempt follows.
    | Stopped of AttemptRun * StopReason list
    // A stop was detected but its record is not durable: progress is held for the operator, and nothing is resumed.
    | StopUnpublished of AttemptRun * StopReason list
    // A stop was detected but its record fails the public check, so it is not written. Nothing is published after the
    // marker; progress is held for the operator, and nothing is resumed.
    | StopWithheld of AttemptRun * StopReason list
    // Nothing was published after the marker; the attempt stays unfinished and is not resumed automatically.
    | Withheld of AttemptRun * Withholding
    // Samples or evidence are not durable. The attempt stays unfinished and is not resumed automatically.
    | ResultUnpublished of AttemptRun
    // An operator abort was observed before a launch; the operator's v2 record stands and no automatic record is added.
    | Aborted of AttemptRun
    // The permit is missing, already used (also by a refused attempt), or for another plan, run, series or attempt.
    // Nothing was published.
    | NotPermitted
    // run.stopped.json exists or cannot be ruled out. Nothing was published.
    | StopRecorded
    // The plan or run ID, the series, a group name or a metric name fails the public check. Nothing was published and no
    // child was started.
    | PrivateIdentity

// After the groups ran: privacy check of the raw streams, stop decision, then either the stop record alone or samples and
// evidence. Every check ends before the first publication, and nothing is published after a stop record.
let internal finish (publisher: Publisher) (stops: IStopStore) (clock: unit -> DateTimeOffset) (request: AttemptRequest) (run: AttemptRun) =
    let publishStop reasons =
        // The stop record is checked as written, like the files: it carries the plan and run IDs.
        // A record that cannot be prepared (a failing clock) is unpublished, as a failed publication is.
        match (try Some(stopRecordBytes request.PlanId request.RunId reasons (clock ())) with _ -> None) with
        | None -> StopUnpublished(run, reasons)
        | Some bytes when (try inspectPublic publisher.Home publisher.User bytes with _ -> Hold) <> Public -> StopWithheld(run, reasons)
        | Some bytes ->
            // The stop record comes first; nothing is published after it.
            let published = try stops.PublishStop bytes with _ -> Uncertain
            if published = Durable then Stopped(run, reasons) else StopUnpublished(run, reasons)
    let privacy = try scanStreams publisher.Home publisher.User run.Outcomes with _ -> Hold
    if privacy = Hold then Withheld(run, OutputUnchecked) else
    // A group halted by the per-group check must be found again here; otherwise the halt has no recorded cause.
    if privacy = Public && (match run.Stop with Some(PrivacyHalted _) -> true | _ -> false) then Withheld(run, OutputUnchecked) else
    let privateFound = privacy = Private
    match run.Stop with
    | Some(Stop.CleanupUnconfirmed _) -> publishStop (stopReasons true false privateFound)
    | _ ->
    match (try Ok(publisher.After.FixedAfter()) with _ -> Error()) with
    | Error() -> Withheld(run, AfterCheckFailed)
    | Ok fixedAfter ->
    let fixedChanged = fixedAfter |> Option.exists (fun f -> f.Source <> "clean" || f.Inputs <> "unchanged" || f.External <> "unchanged")
    if fixedChanged || privateFound then publishStop (stopReasons false fixedChanged privateFound) else
    let isolationAfter =
        match (try publisher.After.IsolationAfter() with _ -> "unverified") with
        | "unchanged" | "changed" as value -> value
        | _ -> "unverified"
    let plan = { PlanId = request.PlanId; RunId = request.RunId; Cache = request.Cache; Attempt = request.Attempt; Groups = request.Groups
                 Metrics = publisher.Metrics; Fixed = publisher.Target.Fixed.IsSome }
    let processes = run.Outcomes |> List.map (processOf publisher.Target publisher.Metrics run.Method)
    match buildAttempt plan run.Method isolationAfter fixedAfter (clock ()) processes with
    | Error() -> Withheld(run, EvidenceUnbuilt)
    | Ok(sampleBytes, evidenceBytes, evidence) ->
    // The files hold only allowed keys, but plan names and IDs are checked again as written.
    match [ sampleBytes; evidenceBytes ] |> List.map (fun b -> try inspectPublic publisher.Home publisher.User b with _ -> Hold) with
    | results when List.contains Hold results -> Withheld(run, EvidenceUnbuilt)
    | results when List.contains Private results -> publishStop [ PrivateEvidence ]
    | _ ->
    let publish action = try action () with _ -> Uncertain
    if publish (fun () -> publisher.Results.PublishSamples(request.Cache, request.Attempt, sampleBytes)) <> Durable then ResultUnpublished run
    elif publish (fun () -> publisher.Results.PublishEvidence(request.Cache, request.Attempt, evidenceBytes)) <> Durable then ResultUnpublished run
    else Recorded(run, evidence)

let internal attemptWith (drainMs: int) (ledger: IBarrierLedger) (store: IAttemptStore) (stops: IStopStore) (operator: IOperatorStops)
                         (boundary: IIsolationBoundary) (lookup: string -> string) (clock: unit -> DateTimeOffset)
                         (newToken: unit -> string) (publisher: Publisher) (permit: StartPermit) (request: AttemptRequest) : AttemptResult =
    let aborted () = operator.Aborted request.RunId
    // Only a permit from mayStart for this plan, run, series and attempt number starts an attempt, and only once.
    if isNull permit || not (permit.Take request) then NotPermitted
    // run.stopped.json ends the run permanently, even after operator recovery resolved its barrier records.
    elif (try stops.Recorded request.RunId with _ -> true) then StopRecorded
    // A private identity would be written into the start marker first, so it is refused before anything is published.
    // The barrier tokens are not checked: the public attempt uses GUIDs, and only the internal attemptWith injects them.
    elif not (try identityPublic publisher.Home publisher.User ([ request.PlanId; request.RunId; request.Cache ] @ request.Groups @ publisher.Metrics) with _ -> false) then
        PrivateIdentity
    else
    // Each group's raw output is checked once its cleanup is confirmed; a private or unchecked one halts the later groups.
    let groupPublic outcome = scanStreams publisher.Home publisher.User [ outcome ] = Public
    match runChecked drainMs ledger store boundary lookup clock newToken aborted groupPublic request with
    | Error refusal -> Refused refusal
    | Ok run ->
        match run.Stop with
        | Some(OperatorAborted _) -> Aborted run
        // The adapter has already halted the later groups after unconfirmed cleanup.
        | None | Some(Stop.CleanupUnconfirmed _) | Some(PrivacyHalted _) -> finish publisher stops clock request run
        | Some _ -> Held run

let attempt ledger store stops operator boundary lookup publisher permit request =
    attemptWith 5000 ledger store stops operator boundary lookup (fun () -> DateTimeOffset.UtcNow) (fun () -> Guid.NewGuid().ToString("N")) publisher permit request
