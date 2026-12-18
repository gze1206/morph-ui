module MeasurementHost.FormalLock

open System
open System.IO
open System.Runtime.InteropServices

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

/// Anchor storage is intentionally unavailable until its trust model is implemented.
type IAnchorStore =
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
        member _.DeliverDecision(_) = raise (NotSupportedException("anchor storage is unavailable"))
        member _.SendReceipt(_) = raise (NotSupportedException("anchor storage is unavailable"))
        member _.Acknowledge(_, _, _) = raise (NotSupportedException("anchor storage is unavailable"))
        member _.Complete(_, _, _) = raise (NotSupportedException("anchor storage is unavailable"))
        member _.ConfirmFinalResponse(_) = raise (NotSupportedException("anchor storage is unavailable"))




