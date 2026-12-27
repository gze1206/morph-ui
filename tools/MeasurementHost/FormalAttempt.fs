module MeasurementHost.FormalAttempt

open System
open System.Globalization
open System.IO
open System.Text
open System.Text.Json
open FormalRunner
open MeasurementHost.CleanupBarrier
open MeasurementHost.CollectionAdapter

// Runner coordination for one formal attempt (platform unit 5, first part). The host cleanup barrier, the attempt start
// marker and the collection adapter are joined in the approved order:
// barrier resolved -> start marker durable -> per group: active durable -> launch -> confirmed cleanup -> resolved durable.
// The ledger is an in-memory double; the separate file store is not wired. The defaults refuse, so no formal attempt can start.
// Collector output parsing, the privacy check, samples, evidence and stop records are joined in FormalRun.

// Durable: published without replacement, flushed, and for the barrier the anchor advance was confirmed.
// Failed: certainly not published. Uncertain: unknown; it must be treated as possibly published.
// After an Uncertain barrier publication, or a Publish that throws, a ledger must not report the barrier as resolved.
type Publication = Durable | Failed | Uncertain

type IBarrierLedger =
    // Verifies the whole host barrier chain against its anchor (CleanupBarrier.inspect). None when it cannot be verified.
    abstract Inspect: unit -> Inspection option
    // Publishes one Active or Resolved record and advances the barrier anchor.
    abstract Publish: Event -> Publication

type IAttemptStore =
    abstract PublishMarker: cache: string * attempt: int * bytes: byte array -> Publication

type AttemptRequest = { PlanId: string; RunId: string; Cache: string; Attempt: int; Groups: string list; Collection: Request }
// JobHandleUnsupported: a WindowsJob boundary does not promise the runner-only KILL_ON_JOB_CLOSE handle contract.
// RunAborted: an operator abort exists for the run (or could not be ruled out) before anything was published.
type Refusal = InvalidRequest | JobHandleUnsupported | RunAborted | BarrierUnresolved | MarkerUnpublished
type Stop =
    | ActiveUnpublished of group: string | ResolvedUnpublished of group: string | CleanupUnconfirmed of group: string | PreparationFailed
    // An operator abort was observed before this group's active record; this group and the rest were not launched.
    | OperatorAborted of group: string
    // This group's raw output was private or could not be checked; its cleanup was confirmed and the later groups were not
    // launched. The caller rechecks every stream before deciding what to publish.
    | PrivacyHalted of group: string
// Method is the isolation method read once before anything was published; the evidence records it.
type AttemptRun = { Outcomes: Outcome list; Stop: Stop option; Method: Method }

// No real barrier service or attempt store is wired: the anchor, publication and host experiments must pass first.
type private RefusingLedger() =
    interface IBarrierLedger with
        member _.Inspect() = None
        member _.Publish _ = Failed

type private RefusingStore() =
    interface IAttemptStore with
        member _.PublishMarker(_, _, _) = Failed

let defaultLedger () : IBarrierLedger = RefusingLedger()
let defaultStore () : IAttemptStore = RefusingStore()

let private strict = UTF8Encoding(false, true)
let private isText (s: string) =
    not (String.IsNullOrWhiteSpace s) && s = s.Trim() && s.Length <= 256 && not (s.Contains '\000') &&
    (try strict.GetByteCount s |> ignore; true with :? EncoderFallbackException -> false)
let private isHash (s: string) = not (isNull s) && s.Length = 64 && Seq.forall (fun c -> c >= '0' && c <= '9' || c >= 'a' && c <= 'f') s
let private isRun (s: string) =
    isText s && s.StartsWith("formal-", StringComparison.Ordinal) && strict.GetByteCount s <= 128 && not (s.Contains '/' || s.Contains '\\')

let private validIdentity (r: AttemptRequest) =
    not (obj.ReferenceEquals(r, null)) && isHash r.PlanId && isRun r.RunId && (r.Cache = "cold" || r.Cache = "warm") &&
    r.Attempt >= 0 && r.Attempt <= 9999

// Start marker bytes in contract key order, UTF-8 without BOM, with a final LF. The time is written in UTC.
let markerBytes (r: AttemptRequest) (started: DateTimeOffset) =
    use buffer = new MemoryStream()
    do
        use writer = new Utf8JsonWriter(buffer)
        writer.WriteStartObject()
        writer.WriteString("schema", "gh164-formal-attempt-start-v1")
        writer.WriteString("planId", r.PlanId)
        writer.WriteString("runId", r.RunId)
        writer.WriteString("cache", r.Cache)
        writer.WriteNumber("attempt", r.Attempt)
        writer.WriteString("startedUtc", started.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture))
        writer.WriteEndObject()
    buffer.WriteByte 10uy
    buffer.ToArray()

// The attempt's group order when the request itself is valid: identity, a permutation of three groups, the collection
// request and group names that meet the barrier field rules (they are written into active records). None refuses the
// request before anything is read or published; FormalCommand uses it to refuse before it registers a run root.
let internal requestOrder (lookup: string -> string) (request: AttemptRequest) =
    if not (validIdentity request) then None else
    match permutation request.Groups request.Attempt with
    | Ok order when validRequest request.Collection order lookup && List.forall isText order -> Some order
    | _ -> None

// An exception from a publisher leaves the result unknown.
let private publish (action: unit -> Publication) = try action () with _ -> Uncertain

// aborted reports an operator abort for the run. It is read before anything is published and before each group's
// active record; an abort state that cannot be read counts as an abort. A running child is not interrupted.
// groupPublic checks one finished group's raw output after its resolved record is durable; false (or an exception) halts
// the later groups, so a private finding never starts the next group.
let internal runChecked (drainMs: int) (ledger: IBarrierLedger) (store: IAttemptStore) (boundary: IIsolationBoundary) (lookup: string -> string)
                        (clock: unit -> DateTimeOffset) (newToken: unit -> string) (aborted: unit -> bool) (groupPublic: Outcome -> bool)
                        (request: AttemptRequest) : Result<AttemptRun, Refusal> =
    let order = requestOrder lookup request
    // The isolation method and the environment are read before anything is published, so a failure is a refusal.
    // The isolation method is read once and that value is used for the handle check, the adapter and the cleanup rule.
    let method = try Some boundary.Method with _ -> None
    let isolation = method |> Option.map methodName
    let environmentReadable = try (allowedEnvironment |> List.iter (lookup >> ignore); true) with _ -> false
    // A Windows Job boundary must hold the Job handle as the recorded default: runner only, KILL_ON_JOB_CLOSE.
    let handleContract =
        match method with
        | Some WindowsJob -> (try boundary.JobHandle = RunnerOnlyKillOnClose with _ -> false)
        | Some ProcessTree -> true
        | None -> false
    let isAborted () = try aborted () with _ -> true
    match order with
    | None -> Error InvalidRequest
    | Some _ when isolation.IsNone || not environmentReadable -> Error InvalidRequest
    | Some _ when not handleContract -> Error JobHandleUnsupported
    | Some _ when isAborted () -> Error RunAborted
    | Some order ->
        // One fresh token per group, fixed before anything is published. Tokens are only checked within the attempt;
        // a token reused from an earlier attempt makes the barrier chain unverifiable, so the default uses a new GUID.
        let tokens = try order |> List.map (fun _ -> newToken ()) with _ -> []
        if tokens.Length <> order.Length || not (List.forall isText tokens) || (Set.ofList tokens).Count <> tokens.Length then Error InvalidRequest
        else
        match (try ledger.Inspect() with _ -> None) with
        | Some StructurallyResolved ->
            if publish (fun () -> store.PublishMarker(request.Cache, request.Attempt, markerBytes request (clock ()))) <> Durable then Error MarkerUnpublished
            else
                let token = Map.ofList (List.zip order tokens)
                let isolation = isolation.Value
                let mutable stop = None
                let beforeLaunch group =
                    if isAborted () then
                        stop <- Some(OperatorAborted group)
                        false
                    else
                    let active = { Token = token[group]; PlanId = request.PlanId; RunId = request.RunId; Series = request.Cache
                                   Attempt = request.Attempt; Group = group; Isolation = isolation }
                    if publish (fun () -> ledger.Publish(Active active)) = Durable then true
                    else stop <- Some(ActiveUnpublished group); false
                // Called by the adapter only after confirmed cleanup, so the active record may be resolved.
                let afterGroup (outcome: Outcome) =
                    let resolution = if outcome.TreeCleanup = "not-started" then Resolution.NotStarted else IsolationEnded
                    if publish (fun () -> ledger.Publish(Resolved(token[outcome.Group], resolution))) <> Durable then
                        stop <- Some(ResolvedUnpublished outcome.Group)
                        false
                    elif not (try groupPublic outcome with _ -> false) then
                        stop <- Some(PrivacyHalted outcome.Group)
                        false
                    else true
                match collectGated drainMs boundary method.Value lookup request.Collection order beforeLaunch afterGroup with
                // Only a failure while preparing the children reaches here, after the marker and before any launch.
                | Error _ -> Ok { Outcomes = order |> List.map (fun g -> { Group = g; Status = "not-run"; TreeCleanup = "not-started"; Stdout = None; Streams = NoStreams }); Stop = Some PreparationFailed; Method = method.Value }
                | Ok outcomes ->
                    let stop =
                        match stop with
                        | Some _ -> stop
                        | None -> outcomes |> List.tryFind (fun o -> o.Status <> "not-run" && unconfirmed method.Value o) |> Option.map (fun o -> CleanupUnconfirmed o.Group)
                    Ok { Outcomes = outcomes; Stop = stop; Method = method.Value }
        | _ -> Error BarrierUnresolved

let internal runGuarded drainMs ledger store boundary lookup clock newToken aborted request =
    runChecked drainMs ledger store boundary lookup clock newToken aborted (fun _ -> true) request

let internal runWith drainMs ledger store boundary lookup clock newToken request =
    runGuarded drainMs ledger store boundary lookup clock newToken (fun () -> false) request

let run ledger store boundary lookup request =
    runWith 5000 ledger store boundary lookup (fun () -> DateTimeOffset.UtcNow) (fun () -> Guid.NewGuid().ToString("N")) request
