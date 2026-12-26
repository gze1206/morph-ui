module MeasurementHost.FormalLock

open System
open System.IO
open System.Runtime.InteropServices

/// Unit 15: what the formal lock reads to judge the host. Record returns the approver-signed host evidence record and its
/// signature, Trust the replayed trust chain and Observe the host fields of the current host.
type IQualificationSource =
    abstract Record: unit -> byte array * byte array
    abstract Trust: unit -> MeasurementHost.KeyTrust.Ledger option
    abstract Observe: unit -> MeasurementHost.HostQualification.HostObservation option

/// No host evidence record, trust chain or host observation is configured for formal execution.
type RefusingQualificationSource() =
    interface IQualificationSource with
        member _.Record() = raise (NotSupportedException("host evidence is unavailable"))
        member _.Trust() = raise (NotSupportedException("host evidence is unavailable"))
        member _.Observe() = raise (NotSupportedException("host evidence is unavailable"))

/// Unit 15: a source over a signed record file (the `host-evidence-sign` output), a trust chain read and the Windows host
/// observation of the management directory. Every call reads the file, the chain and the host again.
type FileQualificationSource(recordPath: string, trust: unit -> MeasurementHost.KeyTrust.Ledger option, directory: string, serviceVersion: string, observerVersion: string) =
    interface IQualificationSource with
        member _.Record() =
            if FileInfo(recordPath).Length > 262144L then raise (IOException("host evidence file is too large"))
            use doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes recordPath |> ReadOnlyMemory<byte>)
            let field (name: string) = doc.RootElement.GetProperty(name).GetString() |> Convert.FromBase64String
            field "record", field "signature"
        member _.Trust() = trust ()
        member _.Observe() = MeasurementHost.HostQualification.observeWindows directory serviceVersion observerVersion

// Reads the source again on every call; any refusal or error is false.

let private qualifiedBy (source: IQualificationSource) () =
    try
        let bytes, signature = source.Record()
        match source.Trust(), source.Observe() with
        | Some ledger, Some observed -> MeasurementHost.HostQualification.qualified ledger bytes signature observed
        | _ -> false
    with _ -> false

/// Acquisition is independent of registration and never initializes storage.
type ILockProvider =
    abstract Acquire: path: string -> IDisposable

/// No host policy or filesystem has been approved for formal execution.
type RefusingLockProvider() =
    interface ILockProvider with
        member _.Acquire(_) = raise (NotSupportedException("lock policy is unverified"))
    member _.Acquire(path: string) = (RefusingLockProvider() :> ILockProvider).Acquire(path)

[<DllImport("libc", SetLastError = true, EntryPoint = "flock")>]
extern int private flock(int fd, int operation)

/// Experimental primitive only: caller must not interpret success as a trusted host policy.
let internal observedAcquire (path: string) : IDisposable =
    if not (OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) then
        raise (NotSupportedException("lock platform is unverified"))
    try
        let stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, if OperatingSystem.IsWindows() then FileShare.None else FileShare.ReadWrite)
        try
            if OperatingSystem.IsLinux() && flock(stream.SafeFileHandle.DangerousGetHandle().ToInt32(), 6) <> 0 then
                raise (IOException("lock unavailable"))
            stream :> IDisposable
        with _ ->
            stream.Dispose()
            raise (IOException("lock unavailable"))
    with
    | :? IOException | :? UnauthorizedAccessException | :? System.Security.SecurityException ->
        raise (IOException("lock unavailable"))

/// Experimental provider for isolated tests, not a verified host policy.
type internal ObservedLockProvider() =
    interface ILockProvider with
        member _.Acquire(path) = observedAcquire path

/// Unit 15: the formal lock. It takes the OS lock only when the source qualifies the host, and checks the source again while
/// the lock is held; a refusal releases the handle. The protected anchor is checked by the boundary of unit 16, not here.
let acquireFormal (source: IQualificationSource) (path: string) : IDisposable =
    if isNull (box source) || not (qualifiedBy source ()) then raise (NotSupportedException("host evidence does not qualify this host"))
    let held = observedAcquire path
    try
        if not (qualifiedBy source ()) then raise (NotSupportedException("host evidence does not qualify this host"))
        held
    with _ ->
        held.Dispose()
        reraise ()

/// Test-only composition: supplied checks are observations, not evidence of a trusted host.
/// No storage is created, flushed, or repaired by this layer.
let internal acquireExperimental (policy: unit -> bool) (anchor: unit -> bool) (provider: ILockProvider) (path: string) : IDisposable =
    if not (policy()) then raise (NotSupportedException("host policy is unverified"))
    let held = provider.Acquire(path)
    if isNull held then raise (IOException("lock unavailable"))
    try
        if not (policy()) then raise (NotSupportedException("host policy is unverified"))
        if not (anchor()) then raise (NotSupportedException("anchor is unverified"))
        held
    with _ ->
        held.Dispose()
        reraise()

/// Real anchor operations carry the complete expected and requested states.
type IAnchorStore =
    abstract Read: unit -> MeasurementHost.AnchorRecord.AnchorState option
    abstract Prepare: MeasurementHost.AnchorService.CasRequest -> bool
    abstract Decide: MeasurementHost.AnchorService.CasRequest -> MeasurementHost.AnchorContract.Decision option
    abstract Lookup: MeasurementHost.AnchorService.CasRequest -> MeasurementHost.AnchorService.ReplayResult
    abstract DeliverDecision: MeasurementHost.AnchorService.CasRequest -> bool
    abstract SendReceipt: MeasurementHost.AnchorService.CasRequest -> bool
    abstract Acknowledge: MeasurementHost.AnchorService.CasRequest * MeasurementHost.AnchorContract.Receipt * bool -> bool
    abstract Complete: MeasurementHost.AnchorService.CasRequest * MeasurementHost.AnchorContract.Evidence * bool -> bool
    abstract ConfirmFinalResponse: MeasurementHost.AnchorService.CasRequest -> bool

/// The integer protocol remains a stand-in for existing fixture-only tests.
type internal IFixtureAnchorStore =
    abstract Read: unit -> unit
    abstract Prepare: MeasurementHost.AnchorContract.Request -> bool
    abstract Decide: MeasurementHost.AnchorContract.Request -> MeasurementHost.AnchorContract.Decision option
    abstract DeliverDecision: MeasurementHost.AnchorContract.Request -> bool
    abstract SendReceipt: MeasurementHost.AnchorContract.Request -> bool
    abstract Acknowledge: MeasurementHost.AnchorContract.Request * MeasurementHost.AnchorContract.Receipt * bool -> bool
    abstract Complete: MeasurementHost.AnchorContract.Request * MeasurementHost.AnchorContract.Evidence * bool -> bool
    abstract ConfirmFinalResponse: MeasurementHost.AnchorContract.Request -> bool

type RefusingAnchorStore() =
    interface IAnchorStore with
        member _.Read() = raise (NotSupportedException("anchor storage is unavailable"))
        member _.Prepare(_) = raise (NotSupportedException("anchor storage is unavailable"))
        member _.Decide(_) = raise (NotSupportedException("anchor storage is unavailable"))
        member _.Lookup(_) = raise (NotSupportedException("anchor storage is unavailable"))
        member _.DeliverDecision(_) = raise (NotSupportedException("anchor storage is unavailable"))
        member _.SendReceipt(_) = raise (NotSupportedException("anchor storage is unavailable"))
        member _.Acknowledge(_, _, _) = raise (NotSupportedException("anchor storage is unavailable"))
        member _.Complete(_, _, _) = raise (NotSupportedException("anchor storage is unavailable"))
        member _.ConfirmFinalResponse(_) = raise (NotSupportedException("anchor storage is unavailable"))
    interface IFixtureAnchorStore with
        member _.Read() = raise (NotSupportedException("anchor storage is unavailable"))
        member _.Prepare(_) = raise (NotSupportedException("anchor storage is unavailable"))
        member _.Decide(_) = raise (NotSupportedException("anchor storage is unavailable"))
        member _.DeliverDecision(_) = raise (NotSupportedException("anchor storage is unavailable"))
        member _.SendReceipt(_) = raise (NotSupportedException("anchor storage is unavailable"))
        member _.Acknowledge(_, _, _) = raise (NotSupportedException("anchor storage is unavailable"))
        member _.Complete(_, _, _) = raise (NotSupportedException("anchor storage is unavailable"))
        member _.ConfirmFinalResponse(_) = raise (NotSupportedException("anchor storage is unavailable"))
