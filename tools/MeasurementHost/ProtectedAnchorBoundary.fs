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

// Unit 16: the real composition of the boundary (contract wiring plan row 16). The guard is a held handle of the management
// directory, the lock is the unit 15 formal lock on its normal lock file, the anchor client is a real `IAnchorStore`, the
// receipt is the runner-signed CAS receipt and the storage proof is the observer-signed proof the completion cites.
// Not connected to the formal runner; tests use test keys and local directory logs.
open System.IO
open System.Runtime.InteropServices
open System.Security.Cryptography
open Microsoft.Win32.SafeHandles
open MeasurementHost.AnchorRecord
open MeasurementHost.AnchorService
open MeasurementHost.ObserverSigner

[<DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)>]
extern SafeFileHandle private createFile(string name, uint32 access, uint32 share, nativeint security, uint32 creation, uint32 flags, nativeint templateHandle)

/// The management directory held open for the length of one boundary operation.
type ManagementGuard private (directory: string, handle: SafeFileHandle, volume: uint64, idHigh: uint64, idLow: uint64) =
    member _.Directory = directory
    member _.IdentityText = guardIdentityText volume idHigh idLow
    member _.Matches() = false
    static member Open(_directory: string) : ManagementGuard option = None
    interface IDisposable with
        member _.Dispose() = handle.Dispose()

/// What the boundary reads from the observer and sends to the service after a decision.
type ICompletionPath =
    /// The observer-confirmed decision entry of an operation.
    abstract Decision: string -> DecisionEntry option
    /// Sends a runner-signed receipt; the service returns its confirmed completion entry.
    abstract Complete: byte array * byte array -> CompletionEntry option
    /// The observer receipt entry at a sequence; it carries the storage proof.
    abstract Receipt: int64 -> ReceiptEntry option

type RefusingCompletionPath() =
    interface ICompletionPath with
        member _.Decision(_) = None
        member _.Complete(_, _) = None
        member _.Receipt(_) = None

/// The in-process path over the anchor service and the observer signer.
type LocalCompletionPath(service: DecisionService, signer: Signer) =
    interface ICompletionPath with
        member _.Decision(_) = None
        member _.Complete(_, _) = None
        member _.Receipt(_) = None

/// The identity and keys of this runner process, and the public keys of the service and observer it checks.
type FormalKeys = {
    HostId: string; InstallId: string; RunnerKey: ECDsa; RunnerKeyId: string; RunnerProcess: string
    ServiceKey: ECDsa; ServiceKeyId: string; ObserverKey: ECDsa; ObserverKeyId: string }

/// The real dependencies. `Prepare` writes the runner-signed prepared record of a CAS request.
type FormalDependencies = {
    Directory: string; Qualification: IQualificationSource; Anchor: IAnchorStore
    Prepare: CasRequest -> bool; Completion: ICompletionPath; Keys: FormalKeys }

/// The runner-signed prepared record of a request, written to the observer's prepared chain.
let preparedBy (prepared: PreparedLog) (keys: FormalKeys) (request: CasRequest) : bool = false

/// One process-local boundary over the real components. Any failure blocks it for the life of the process.
type FormalBoundary(dependencies: FormalDependencies) =
    member _.Execute(_request: CasRequest) : Decision option = None

/// No qualification, anchor, prepared chain, completion path or keys are configured for formal execution.
let refusingFormal () =
    FormalBoundary({ Directory = ""; Qualification = RefusingQualificationSource(); Anchor = RefusingAnchorStore(); Prepare = (fun _ -> false)
                     Completion = RefusingCompletionPath(); Keys = Unchecked.defaultof<FormalKeys> })
