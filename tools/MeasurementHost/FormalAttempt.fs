module MeasurementHost.FormalAttempt

open System
open MeasurementHost.CleanupBarrier
open MeasurementHost.CollectionAdapter

// Runner coordination for one formal attempt (platform unit 5, first part). Placeholder for the red step.

type Publication = Durable | Failed | Uncertain

type IBarrierLedger =
    abstract Inspect: unit -> Inspection option
    abstract Publish: Event -> Publication

type IAttemptStore =
    abstract PublishMarker: cache: string * attempt: int * bytes: byte array -> Publication

type AttemptRequest = { PlanId: string; RunId: string; Cache: string; Attempt: int; Groups: string list; Collection: Request }
type Refusal = InvalidRequest | BarrierUnresolved | MarkerUnpublished
type Stop = ActiveUnpublished of group: string | ResolvedUnpublished of group: string | CleanupUnconfirmed of group: string
type AttemptRun = { Outcomes: Outcome list; Stop: Stop option }

let defaultLedger () : IBarrierLedger = raise (NotImplementedException())
let defaultStore () : IAttemptStore = raise (NotImplementedException())
let markerBytes (_: AttemptRequest) (_: DateTimeOffset) : byte array = raise (NotImplementedException())
let internal runWith (_: int) (_: IBarrierLedger) (_: IAttemptStore) (_: IIsolationBoundary) (_: string -> string) (_: unit -> DateTimeOffset) (_: unit -> string) (_: AttemptRequest) : Result<AttemptRun, Refusal> =
    raise (NotImplementedException())
let run (_: IBarrierLedger) (_: IAttemptStore) (_: IIsolationBoundary) (_: string -> string) (_: AttemptRequest) : Result<AttemptRun, Refusal> =
    raise (NotImplementedException())
