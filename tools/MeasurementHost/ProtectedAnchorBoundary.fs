module MeasurementHost.ProtectedAnchorBoundary

open System
open MeasurementHost.AnchorContract
open MeasurementHost.FormalLock

// These dependencies are test observations, not authenticated host or service evidence.
type internal Dependencies = {
    Verify: unit -> bool
    AcquireGuard: unit -> IDisposable
    AcquireLock: unit -> IDisposable
    OpenStore: unit -> IAnchorStore
    Receipt: Request -> Receipt
    Evidence: Receipt -> Evidence
}

type internal Boundary(_dependencies: Dependencies) =
    member _.Execute(_request: Request) : Decision option = None

let internal refusing () =
    Boundary({ Verify = fun () -> false
               AcquireGuard = fun () -> raise (NotSupportedException())
               AcquireLock = fun () -> raise (NotSupportedException())
               OpenStore = fun () -> RefusingAnchorStore() :> IAnchorStore
               Receipt = fun _ -> raise (NotSupportedException())
               Evidence = fun _ -> raise (NotSupportedException()) })
