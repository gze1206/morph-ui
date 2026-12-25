module MeasurementHost.FormalLock

open System
open System.IO
open System.Runtime.InteropServices

/// Test-only observations; these values do not establish host trust.
type internal HostEvidence = {
    OsBuild: string; FileSystem: string; Volume: string; Device: string
    Runtime: string; ManagementPath: string; Acl: string
    ServiceVersion: string; ObserverVersion: string
    LockVerified: bool; PublicationVerified: bool; AnchorVerified: bool
    IsolationVerified: bool; CollectorVerified: bool
}

let private completeEvidence (e: HostEvidence) =
    not (obj.ReferenceEquals(e, null)) &&
    [e.OsBuild; e.FileSystem; e.Volume; e.Device; e.Runtime; e.ManagementPath;
     e.Acl; e.ServiceVersion; e.ObserverVersion]
    |> List.forall (String.IsNullOrWhiteSpace >> not)
    && e.LockVerified && e.PublicationVerified && e.AnchorVerified
    && e.IsolationVerified && e.CollectorVerified

/// Comparison of injected test data only; it neither authenticates observations nor enables execution.
let internal matchesHostEvidence (approved: HostEvidence list) (observed: HostEvidence) =
    not (obj.ReferenceEquals(approved, null)) && completeEvidence observed &&
    List.forall completeEvidence approved &&
    (approved |> List.distinct |> List.length) = List.length approved &&
    (approved |> List.filter ((=) observed) |> List.length) = 1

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

/// Formal acquisition remains disabled until host policy and protected anchor verification exist.
let acquireFormal (_path: string) : IDisposable =
    raise (NotSupportedException("host policy and protected anchor are unverified"))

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




