module MeasurementHost.AutoInitialization

// Unit 14: automatic initialization over the real components. The install history (reservation, proof consumption,
// completion) is in the observer trust chain, the first CAS goes through the anchor service, and the management
// directory holds `bootstrap.guard`, the normal lock file and the genesis records of the root registry and cleanup barrier.
// Every partial state fails closed and requires an approved offline restore; nothing is retried or adopted.
// Not connected to the formal runner; tests use test keys and local directory logs.
open System
open System.IO
open MeasurementHost.AnchorRecord
open MeasurementHost.AnchorService
open MeasurementHost.KeyTrust
open MeasurementHost.ObserverSigner
open MeasurementHost.FormalLock
open MeasurementHost.CleanupBarrier

/// The install history as the observer holds it. The default refuses.
type IInstallHistory =
    abstract Read: unit -> (Ledger * AnchorState) option
    abstract Consume: FirstStateProof * byte array * string -> bool
    /// Records completion for a runner token and the identity of the guard it removed.
    abstract Complete: string * string -> bool

type RefusingInstallHistory() =
    interface IInstallHistory with
        member _.Read() = None
        member _.Consume(_, _, _) = false
        member _.Complete(_, _) = false

/// The install history of an injected observer signer.
type SignerInstallHistory(signer: Signer) =
    interface IInstallHistory with
        member _.Read() = if isNull (box signer) then None else signer.Bootstrap()
        member _.Consume(proof, signature, token) = not (isNull (box signer)) && signer.ConsumeProof(proof, signature, token)
        member _.Complete(token, guard) = not (isNull (box signer)) && signer.CompleteBootstrap(token, guard)

/// An in-process anchor client over the anchor service: Read, the CAS (`Decide`) and `Lookup`. The rest refuses.
/// `HostTransport.Client` is the network client with the same CAS.
type ServiceAnchorStore(service: DecisionService) =
    interface IAnchorStore with
        member _.Read() = if isNull (box service) then None else service.Read()
        member _.Prepare(_) = false
        member _.Decide(request) = if isNull (box service) then None else service.Compare(request)
        member _.Lookup(request) = if isNull (box service) then ReplayUnavailable else service.Lookup(request)
        member _.DeliverDecision(_) = false
        member _.SendReceipt(_) = false
        member _.Acknowledge(_, _, _) = false
        member _.Complete(_, _, _) = false
        member _.ConfirmFinalResponse(_) = false

/// Names inside the management directory.
[<Literal>]
let LockName = "formal.lock"
[<Literal>]
let RegistryDirectory = "registry"
[<Literal>]
let BarrierDirectory = "barrier"
let genesisName = (0L).ToString("D20") + ".record"

type Outcome =
    /// The anchor is active over the two genesis heads, the guard is removed and the history records completion.
    /// The caller holds the normal lock.
    | Initialized of IDisposable
    /// This run consumed nothing and created nothing local. `already-initialized` reports a completed earlier initialization.
    | Refused of string
    /// A partial or unknown initialization: keep every file, record and the guard, and restore offline.
    | RestoreRequired of string

/// Boundaries where a test or experiment stops the run as a crash would.
type Fault = NoFault | AfterConsume | AfterLock | AfterRegistry | AfterBarrier | AfterActivation | AfterGuardDisposition | AfterGuardClose | BeforeCompletion

/// The management directory, the identity, the runner token of this process and the real components.
/// `Prepare` writes the runner-signed prepared record of a CAS request; `Guard` is the guard handle the installer handed over.
type Dependencies = {
    Directory: string; HostId: string; InstallId: string; RunnerToken: string
    History: IInstallHistory; Anchor: IAnchorStore; Prepare: CasRequest -> bool; Guard: BootstrapGuard.Guard option }

let private genesis kind host install = { Sequence = 0L; PreviousHash = ""; Event = Genesis(kind, host, install) }

/// The anchor value that activates the two genesis heads of a host and install.
let activeValue (virgin: AnchorState) = genesisActiveState virgin

let private isVirgin (d: Dependencies) (anchor: AnchorState) =
    anchor.HostId = d.HostId && anchor.InstallId = d.InstallId && anchor.Sequence = 0L && anchor.Hash = virginAnchorHash d.HostId d.InstallId

let private localPresent (d: Dependencies) =
    File.Exists(Path.Combine(d.Directory, LockName)) || Directory.Exists(Path.Combine(d.Directory, RegistryDirectory)) ||
    Directory.Exists(Path.Combine(d.Directory, BarrierDirectory))
// A completed initialization leaves all three; a part of them is a partial state that is restored.
let private localComplete (d: Dependencies) =
    File.Exists(Path.Combine(d.Directory, LockName)) && Directory.Exists(Path.Combine(d.Directory, RegistryDirectory)) &&
    Directory.Exists(Path.Combine(d.Directory, BarrierDirectory))

// Creates the normal lock file exclusively and holds it with the OS lock. The file is kept on failure.
let private createLock (directory: string) : IDisposable option =
    try
        let path = Path.Combine(directory, LockName)
        do
            use created = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)
            created.Flush(true)
        Some (observedAcquire path)
    with _ -> None

// Publishes one genesis record into a new chain directory and re-reads its bytes.
let private publishGenesis (directory: string) (name: string) (record: Record) =
    try
        let chain = Path.Combine(directory, name)
        if Directory.Exists chain then false else
        Directory.CreateDirectory(chain) |> ignore
        let bytes = MeasurementHost.FileBarrierLedger.bytes record
        FilePublication.Publish chain genesisName bytes = FormalAttempt.Durable &&
        File.ReadAllBytes(Path.Combine(chain, genesisName)) = bytes &&
        (Directory.GetFiles(chain) |> Array.map Path.GetFileName) = [| genesisName |]
    with _ -> false

/// One automatic initialization attempt with the installer's proof and its signature.
let run (d: Dependencies) (proof: FirstStateProof) (signature: byte array) (fault: Fault) : Outcome =
    let valid (s: string) = not (String.IsNullOrWhiteSpace s) && s = s.Trim() && s.Length <= 256
    if isNull (box d) || isNull (box d.History) || isNull (box d.Anchor) || isNull (box d.Prepare) || isNull (box proof) || isNull signature ||
       not (valid d.HostId && valid d.InstallId && valid d.RunnerToken) || String.IsNullOrWhiteSpace d.Directory || not (Path.IsPathFullyQualified d.Directory) ||
       not (Directory.Exists d.Directory) then Refused "input"
    else
    match (try d.History.Read() with _ -> None) with
    | None -> Refused "history-unavailable"
    | Some (ledger, anchor) ->
        // A consumption means an initialization started; whatever else is seen, this run cannot tell it from a crash.
        if ledger.Consumption.IsSome then
            if ledger.BootstrapCompleted.IsSome && not (isVirgin d anchor) && localComplete d then Refused "already-initialized"
            else RestoreRequired "consumed-initialization"
        elif not (isVirgin d anchor) then RestoreRequired "anchor-not-virgin"
        elif localPresent d then RestoreRequired "local-state-present"
        elif ledger.Reservation.IsNone then Refused "no-reservation"
        // Platform proposal: an installer that stopped after the reservation and before creating the guard leaves a
        // reservation the history keeps; that is restored, not retried.
        elif not (File.Exists(Path.Combine(d.Directory, BootstrapGuard.FileName))) then RestoreRequired "reservation-without-guard"
        elif not (d.Guard |> Option.exists (fun guard -> guard.Matches())) then Refused "guard"
        // The proof names the guard the installer held when it issued; the handle handed over must be that guard.
        elif proof.GuardIdentity <> d.Guard.Value.IdentityText then Refused "guard-identity"
        elif proof.HostId <> d.HostId || proof.InstallId <> d.InstallId then Refused "proof-identity"
        elif not (try d.History.Consume(proof, signature, d.RunnerToken) with _ -> false) then
            // A refused or lost response: when a consumption is now recorded, it may be this run's or a racing runner's.
            match (try d.History.Read() with _ -> None) with
            | Some (after, _) when after.Consumption.IsNone -> Refused "proof-refused"
            | _ -> RestoreRequired "consumption-uncertain"
        else
        let guard = d.Guard.Value
        let guardIdentity = guard.IdentityText
        let mutable held: IDisposable option = None
        let stop reason =
            // The normal lock and the guard stay on disk; the handles close as a crash would close them.
            held |> Option.iter (fun lock -> lock.Dispose())
            guard.Abandon()
            RestoreRequired reason
        try
            let next = activeValue anchor
            let request: CasRequest = { OperationId = d.RunnerToken; Expected = anchor; Next = next }
            if fault = AfterConsume then stop "after-consume" else
            held <- createLock d.Directory
            if held.IsNone then stop "lock"
            elif fault = AfterLock then stop "after-lock"
            elif not (publishGenesis d.Directory RegistryDirectory (genesis Registry d.HostId d.InstallId)) then stop "registry"
            elif fault = AfterRegistry then stop "after-registry"
            elif not (publishGenesis d.Directory BarrierDirectory (genesis Barrier d.HostId d.InstallId)) then stop "barrier"
            elif fault = AfterBarrier then stop "after-barrier"
            elif not (d.Prepare request) then stop "prepare"
            elif d.Anchor.Decide(request) <> Some MeasurementHost.AnchorContract.Applied then stop "activation"
            elif fault = AfterActivation then stop "after-activation"
            elif d.Anchor.Read() <> Some next || not (guard.Matches()) then stop "readback"
            else
                // The normal lock is still held while the guard is removed through its own handle.
                let removal =
                    match fault with
                    | AfterGuardDisposition -> guard.Remove(BootstrapGuard.AfterDisposition)
                    | AfterGuardClose -> guard.Remove(BootstrapGuard.AfterClose)
                    | _ -> guard.Remove()
                if removal <> BootstrapGuard.Confirmed then stop "guard-removal"
                elif fault = BeforeCompletion then stop "before-completion"
                elif not (d.History.Complete(d.RunnerToken, guardIdentity)) then stop "completion"
                else
                    match d.History.Read() with
                    | Some (done', current) when done'.BootstrapCompleted = Some next.Hash && current = next -> Initialized held.Value
                    | _ -> stop "completion-readback"
        with _ -> stop "exception"
