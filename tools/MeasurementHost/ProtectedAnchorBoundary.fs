module MeasurementHost.ProtectedAnchorBoundary

open System
open MeasurementHost.AnchorContract
open MeasurementHost.FormalLock

// These dependencies are test observations, not authenticated host or service evidence.
type internal Dependencies = {
    Verify: unit -> bool
    AcquireGuard: unit -> IDisposable
    AcquireLock: unit -> IDisposable
    OpenStore: unit -> IFixtureAnchorStore
    Receipt: Request -> Receipt
    Evidence: Receipt -> Evidence
}

// A failure poisons this process-local boundary. No retry or restart recovery is implied.
type internal Boundary(dependencies: Dependencies) =
    let gate = obj ()
    let mutable blocked = false
    let mutable active = false

    member _.Execute(request: Request) : Decision option = lock gate (fun () ->
        if blocked then None
        elif active then
            blocked <- true
            None
        else
            active <- true
            let mutable guard: IDisposable = null
            let mutable held: IDisposable = null
            let mutable result = None
            let mutable releaseFailed = false
            try
                let require condition = if blocked || not condition then raise (InvalidOperationException("fixture boundary refused"))
                let verify () = require (dependencies.Verify())
                require (not (isNull (box dependencies)) && not (isNull (box request)))
                require (not (String.IsNullOrWhiteSpace request.Id || String.IsNullOrWhiteSpace request.Hash))
                verify ()
                guard <- dependencies.AcquireGuard()
                require (not (isNull guard))
                held <- dependencies.AcquireLock()
                require (not (isNull held))
                verify ()
                let store = dependencies.OpenStore()
                require (not (isNull (box store)))
                verify ()
                require (store.Prepare request)
                verify ()
                let decision = store.Decide request
                require decision.IsSome
                verify ()
                require (store.DeliverDecision request)
                verify ()
                require (store.SendReceipt request)
                verify ()
                let receipt = dependencies.Receipt request
                require (not (isNull (box receipt)))
                verify ()
                require (store.Acknowledge(request, receipt, true))
                verify ()
                let evidence = dependencies.Evidence receipt
                require (not (isNull (box evidence)))
                verify ()
                require (store.Complete(request, evidence, true))
                verify ()
                require (store.ConfirmFinalResponse request)
                verify ()
                result <- decision
            with _ -> ()
            if not (isNull held) then
                try held.Dispose() with _ -> releaseFailed <- true
            if not (isNull guard) then
                try guard.Dispose() with _ -> releaseFailed <- true
            active <- false
            if blocked || releaseFailed || result.IsNone then
                blocked <- true
                None
            else result)

let internal refusing () =
    Boundary({ Verify = fun () -> false
               AcquireGuard = fun () -> raise (NotSupportedException())
               AcquireLock = fun () -> raise (NotSupportedException())
               OpenStore = fun () -> RefusingAnchorStore() :> IFixtureAnchorStore
               Receipt = fun _ -> raise (NotSupportedException())
               Evidence = fun _ -> raise (NotSupportedException()) })
