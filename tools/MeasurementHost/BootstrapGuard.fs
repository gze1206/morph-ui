module MeasurementHost.BootstrapGuard

// Unit 14: the file `bootstrap.guard` in the management directory (platform proposal, bootstrap exclusion).
// Windows only: created with CREATE_NEW, no sharing, DELETE access and reparse points refused; deleted through the same
// handle. Linux returns no guard (the openat/flock candidate is not implemented). Nothing here is connected to formal runs.
open System
open System.IO
open System.Runtime.InteropServices
open Microsoft.Win32.SafeHandles
open MeasurementHost.RootObservation

[<DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)>]
extern SafeFileHandle private CreateFileW(string name, uint32 access, uint32 share, nativeint security, uint32 creation, uint32 flags, nativeint templateHandle)
[<DllImport("kernel32.dll", SetLastError = true)>]
extern bool private FlushFileBuffers(SafeFileHandle handle)
[<DllImport("kernel32.dll", SetLastError = true)>]
extern bool private SetFileInformationByHandle(SafeFileHandle handle, int infoClass, byte& info, uint32 size)
[<DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)>]
extern bool private getAttributeTag(SafeFileHandle handle, int infoClass, uint64& info, uint32 size)

/// The fixed name in the management directory.
[<Literal>]
let FileName = "bootstrap.guard"

let private GenericRead = 0x80000000u
let private GenericWrite = 0x40000000u
let private Delete = 0x00010000u
let private ReadAttributes = 0x80u
let private CreateNew = 1u
let private OpenExisting = 3u
let private OpenReparsePoint = 0x00200000u
let private BackupSemantics = 0x02000000u
let private FileDispositionInfo = 4

let private flushDirectory (directory: string) =
    use h = CreateFileW(directory, GenericWrite, 7u, 0n, OpenExisting, BackupSemantics, 0n)
    not h.IsInvalid && FlushFileBuffers(h)

// The file identity of a path, opened for attributes only so the share mode of the guard handle does not conflict.
let private pathIdentity (path: string) : RootIdentity option =
    use h = CreateFileW(path, ReadAttributes, 7u, 0n, OpenExisting, OpenReparsePoint ||| BackupSemantics, 0n)
    if h.IsInvalid then None else
    let mutable tag = 0UL
    // A reparse point (attribute 0x400) is refused; RootObservation only observes directories, so the id is read here.
    if not (getAttributeTag(h, 9, &tag, 8u)) || (uint32 tag &&& 0x400u) <> 0u then None
    else
        RootObservation.fileIdentity h

/// What deleting the guard established. Only Confirmed allows the caller to report the guard removed.
type Removal = Confirmed | Uncertain

/// Boundaries where a test or experiment stops the deletion.
type DeleteFault = NoDeleteFault | AfterDisposition | AfterClose

/// The open guard handle. The holder keeps it until removal; nobody else can open the file for access.
type Guard private (directory: string, handle: SafeFileHandle, identity: RootIdentity) =
    let gate = obj()
    let mutable closed = false
    member _.Path = Path.Combine(directory, FileName)
    member internal _.Identity = identity
    /// The file identity of the held guard in the text form a first-state proof names.
    member _.IdentityText = MeasurementHost.AnchorRecord.guardIdentityText identity.Volume identity.IdHigh identity.IdLow
    /// The handle's file identity equals the identity of the fixed path, and the handle is still open.
    member this.Matches() = lock gate (fun () ->
        not closed && not handle.IsInvalid && not handle.IsClosed &&
        RootObservation.fileIdentity handle = Some identity && pathIdentity this.Path = Some identity)
    /// Creates the guard exclusively and flushes it and its directory. An existing file is never opened or adopted.
    static member Create(directory: string) : Guard option =
        if not (OperatingSystem.IsWindows()) || String.IsNullOrWhiteSpace directory || not (Path.IsPathFullyQualified directory) then None else
        try
            let path = Path.Combine(directory, FileName)
            let handle = CreateFileW(path, GenericRead ||| GenericWrite ||| Delete, 0u, 0n, CreateNew, OpenReparsePoint, 0n)
            if handle.IsInvalid then handle.Dispose(); None
            else
                match RootObservation.fileIdentity handle with
                | Some identity when FlushFileBuffers(handle) && flushDirectory directory && pathIdentity path = Some identity -> Some (new Guard(directory, handle, identity))
                // A created file is kept for restore even when it cannot be verified.
                | _ -> handle.Dispose(); None
        with _ -> None
    /// Deletes through the held handle: delete disposition, close, check the fixed path is absent and flush the directory.
    /// Anything short of all four is Uncertain, and the caller keeps the reservation or fence.
    member this.Remove(?fault: DeleteFault) : Removal = lock gate (fun () ->
        let fault = defaultArg fault NoDeleteFault
        if closed || not (this.Matches()) then Uncertain else
        try
            let mutable delete = 1uy
            if not (SetFileInformationByHandle(handle, FileDispositionInfo, &delete, 1u)) then Uncertain
            elif fault = AfterDisposition then Uncertain
            else
                handle.Dispose()
                closed <- true
                if fault = AfterClose then Uncertain
                elif File.Exists this.Path || (pathIdentity this.Path).IsSome then Uncertain
                elif not (flushDirectory directory) then Uncertain
                else Confirmed
        with _ -> Uncertain)
    /// Closes the handle without deleting: a crash or a refused initialization keeps the file for restore.
    member _.Abandon() = lock gate (fun () -> if not closed then handle.Dispose(); closed <- true)
    interface IDisposable with
        member this.Dispose() = this.Abandon()
