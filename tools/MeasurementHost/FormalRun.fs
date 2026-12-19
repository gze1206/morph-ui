module MeasurementHost.FormalRun

open System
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

let defaultStopStore () : IStopStore = raise (NotImplementedException())
let defaultOperatorStops () : IOperatorStops = raise (NotImplementedException())
let operatorStops (snapshot: unit -> OperatorAbort.Snapshot) : IOperatorStops = raise (NotImplementedException())

let reasonCode (reason: StopReason) : string = raise (NotImplementedException())
let stopBytes (planId: string) (runId: string) (reason: StopReason) (stopped: DateTimeOffset) : byte array = raise (NotImplementedException())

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
    raise (NotImplementedException())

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
    raise (NotImplementedException())

let mayStart (target: int) (maximum: int) (limit: int) (evidence: Evidence list, ending: Ending) : bool = raise (NotImplementedException())
