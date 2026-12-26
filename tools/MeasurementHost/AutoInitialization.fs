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
    abstract Complete: string -> bool

type RefusingInstallHistory() =
    interface IInstallHistory with
        member _.Read() = None
        member _.Consume(_, _, _) = false
        member _.Complete(_) = false

/// The install history of an injected observer signer.
type SignerInstallHistory(signer: Signer) =
    interface IInstallHistory with
        member _.Read() = if isNull (box signer) then None else signer.Bootstrap()
        member _.Consume(proof, signature, token) = not (isNull (box signer)) && signer.ConsumeProof(proof, signature, token)
        member _.Complete(token) = not (isNull (box signer)) && signer.CompleteBootstrap(token)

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
    /// Nothing was consumed and nothing local was created by this run.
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
let activeValue (virgin: AnchorState) =
    let registry = recordHash (genesis Registry virgin.HostId virgin.InstallId)
    let barrier = recordHash (genesis Barrier virgin.HostId virgin.InstallId)
    { virgin with Sequence = 1L; Hash = hostChainHeadsHash virgin.HostId virgin.InstallId 0L registry 0L barrier }

let private isVirgin (d: Dependencies) (anchor: AnchorState) =
    anchor.HostId = d.HostId && anchor.InstallId = d.InstallId && anchor.Sequence = 0L && anchor.Hash = virginAnchorHash d.HostId d.InstallId

let private localPresent (d: Dependencies) =
    File.Exists(Path.Combine(d.Directory, LockName)) || Directory.Exists(Path.Combine(d.Directory, RegistryDirectory)) ||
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
/// Placeholder for the failing tests: every attempt is refused.
let run (d: Dependencies) (proof: FirstStateProof) (signature: byte array) (fault: Fault) : Outcome = Refused "not-implemented"
