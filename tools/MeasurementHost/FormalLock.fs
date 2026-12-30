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

[<DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)>]
extern Microsoft.Win32.SafeHandles.SafeFileHandle private createFile(string path, uint32 access, uint32 share, nativeint security, uint32 creation, uint32 flags, nativeint templateHandle)

/// Remaining list item 14, decision 12: the bytes of an administrator-owned local setting file. The directories from the
/// drive root to the file are held without delete sharing and none is a reparse point; the file is opened without
/// following a reparse point and without write or delete sharing; the file and its directory are owned by a `trusted`
/// SID and only `trusted` SIDs are allowed to change them (`WindowsAclVerification.administratorOwned`); the content is
/// read from the handle that was checked. None on any refusal, a file over `limit` bytes or another platform.
let internal readAdministratorFile (trusted: Set<string>) (limit: int) (path: string) : byte array option =
    try
        if not (OperatingSystem.IsWindows()) || isNull (box trusted) then None else
        match MeasurementHost.WindowsPathObservation.holdAncestors path with
        | None -> None
        | Some held ->
            use held = held
            let owned (handle: Microsoft.Win32.SafeHandles.SafeFileHandle) =
                match MeasurementHost.WindowsAclVerification.readOwned handle with
                | Some (owner, snapshot) -> MeasurementHost.WindowsAclVerification.administratorOwned trusted owner snapshot
                | None -> false
            // GENERIC_READ and READ_CONTROL, read sharing only, the reparse point itself.
            use handle = createFile(path, 0x80020000u, 1u, 0n, 3u, 0x00200000u, 0n)
            if handle.IsInvalid then None else
            match MeasurementHost.RootObservation.attributes handle with
            | Some flags when flags &&& 0x10u = 0u && flags &&& 0x400u = 0u && owned held.Parent && owned handle ->
                use stream = new FileStream(handle, FileAccess.Read, 1, false)
                if stream.Length > int64 limit then None else
                let bytes = Array.zeroCreate<byte> (int stream.Length)
                stream.ReadExactly(bytes, 0, bytes.Length)
                // Nothing past the length read before; the file cannot grow while it is held without write sharing.
                if stream.ReadByte() <> -1 then None else Some bytes
            | _ -> None
    with _ -> None

// The volume and file id of the directory at `path`, opened for attributes only without following a reparse point. None
// for a reparse point, a file or any failure.
let private directoryIdentity (path: string) =
    // FILE_READ_ATTRIBUTES, all sharing, backup semantics and the reparse point itself.
    use handle = createFile(path, 0x80u, 7u, 0n, 3u, 0x02200000u, 0n)
    if handle.IsInvalid then None else MeasurementHost.RootObservation.observe handle

// Whether `directory` is none of the directories from the drive root to the parent of `path`, judged by file identity while
// they are held, so another spelling of the same directory (an 8.3 short name, another case) is still found. False when the
// ancestors cannot be held or one has no identity.
let private outside (directory: MeasurementHost.RootObservation.RootIdentity) (path: string) =
    match MeasurementHost.WindowsPathObservation.holdAncestors path with
    | Some held ->
        use held = held
        held.Handles |> List.forall (fun handle ->
            match MeasurementHost.RootObservation.fileIdentity handle with
            | Some identity -> identity <> directory
            | None -> false)
    | None -> false

/// Item 192 decision 1: the host settings file at `path` read as an administrator-owned local setting
/// (`readAdministratorFile`), its settings and the SHA-256 of the bytes read. Neither the settings file nor the record file
/// it names may be inside the management directory, which the runner account writes. Review of #318: that is judged by the
/// file identity of the management directory against every directory above each file, not by the path text alone, so the
/// management directory must exist and the record file's directory too. Review of #323: the output root of a formal run may
/// not hold the settings file either; this is judged by the path text here, because the output root need not exist for
/// the host to qualify, and by file identity in `formalPathsApart` before the paths are used. None refuses.
let internal readHostSettings (trusted: Set<string>) (path: string) : (MeasurementHost.HostSettings.Settings * string) option =
    try
        match readAdministratorFile trusted MeasurementHost.HostSettings.MaxBytes path with
        | Some bytes ->
            match MeasurementHost.HostSettings.parse bytes with
            | Some s ->
                match directoryIdentity s.ManagementDirectory with
                | Some management when outside management path && outside management s.HostEvidence &&
                                       not (MeasurementHost.HostSettings.inside s.Local.OutputRoot (Path.GetFullPath path)) ->
                    Some (s, MeasurementHost.HostSettings.hash bytes)
                | _ -> None
            | None -> None
        | None -> None
    with _ -> None

// Follow-up review of #323: whether the directory at `path` has that name after every reparse point and drive alias is
// resolved, so a drive letter made with subst (or another DOS device alias) for a directory below another one is refused.
// Names that differ only in case are the same name.
let private named (path: string) =
    // FILE_READ_ATTRIBUTES, all sharing, backup semantics and the reparse point itself.
    use handle = createFile(path, 0x80u, 7u, 0n, 3u, 0x02200000u, 0n)
    not handle.IsInvalid &&
    match MeasurementHost.WindowsPathObservation.finalPath handle with
    | Some final -> String.Equals(final.TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
    | None -> false

/// Decision 5, review of #323: whether the local paths of a formal run in `s`, read from the settings file at
/// `settingsPath`, are apart by file identity, so another spelling of a directory (an 8.3 short name, another case) does not
/// hide an overlap the path text check of `HostSettings.parse` misses. The output root, the source checkout and the
/// management directory must exist and be three distinct directories, none above another; the settings file and the
/// record file are not below the output root; and every executable and library (Node, collector, browser, browser DLL,
/// Playwright) is below neither the output root nor the management directory. The directories above each path are held
/// while they are compared, and a path written with a short name is refused because they are held only under their full
/// names. Follow-up review of #323: each of the three directories, and the directory of every file path, must have its
/// written name after every reparse point and drive alias is resolved, so a path through a subst drive is refused. Nothing
/// stays held after the check returns: the CLI of unit 5b must hold the directories while it uses the paths, or check
/// again where it uses them. Windows only; false on any failure.
let internal formalPathsApart (settingsPath: string) (s: MeasurementHost.HostSettings.Settings) : bool =
    try
        let local = s.Local
        match directoryIdentity s.ManagementDirectory, directoryIdentity local.OutputRoot, directoryIdentity local.SourceRoot with
        | Some management, Some output, Some source ->
            ([ s.ManagementDirectory; local.OutputRoot; local.SourceRoot ] @
             ([ settingsPath; s.HostEvidence; local.Node; local.Collector; local.Browser; local.BrowserDll; local.Playwright ] |> List.map Path.GetDirectoryName)
             |> List.forall named) &&
            management <> output && management <> source && output <> source &&
            outside output s.ManagementDirectory && outside management local.OutputRoot &&
            outside output local.SourceRoot && outside source local.OutputRoot &&
            outside management local.SourceRoot && outside source s.ManagementDirectory &&
            outside output settingsPath && outside output s.HostEvidence &&
            [ local.Node; local.Collector; local.Browser; local.BrowserDll; local.Playwright ] |> List.forall (fun path -> outside output path && outside management path)
        | _ -> false
    with _ -> false

/// The Windows host observation of the management directory and versions of the host settings file at `path`, with the
/// hash of the bytes they were read from. None refuses.
let internal observeSettings (trusted: Set<string>) (path: string) : MeasurementHost.HostQualification.HostObservation option =
    match readHostSettings trusted path with
    | Some (s, hash) -> MeasurementHost.HostQualification.observeWindows s.ManagementDirectory s.ServiceVersion s.ObserverVersion hash
    | None -> None

/// Unit 15: a source over the signed record file (the `host-evidence-sign` output), a trust chain read and the Windows host
/// observation of the management directory. Item 192 decision 1: the record file, the management directory and the
/// versions come from the host settings file at `settingsPath` (`HostSettings.defaultPath` on a deployed host), and the
/// observation carries the hash of that file, so the record qualifies only the settings it was signed for. Every call
/// reads the settings, the file, the chain and the host again. Record and Observe each read the settings: when the file
/// changes between the two, the record path and the observed hash come from different versions, and the record, which
/// carries the hash of one version, then fails the hash comparison unless both reads saw the bytes it was signed for. Remaining list item 14: the settings and the record file
/// must be administrator-owned local settings (`readAdministratorFile`). The public constructor trusts only
/// BUILTIN\Administrators and SYSTEM; the internal one, which adds trusted owners, is for tests only.
type FileQualificationSource internal (settingsPath: string, trust: unit -> MeasurementHost.KeyTrust.Ledger option, trusted: Set<string>) =
    new(settingsPath: string, trust: unit -> MeasurementHost.KeyTrust.Ledger option) =
        FileQualificationSource(settingsPath, trust, MeasurementHost.WindowsAclVerification.administratorSids)
    interface IQualificationSource with
        member _.Record() =
            let record =
                match readHostSettings trusted settingsPath with
                | Some (settings, _) -> readAdministratorFile trusted 262144 settings.HostEvidence
                | None -> None
            match record with
            | Some bytes ->
                use doc = System.Text.Json.JsonDocument.Parse(ReadOnlyMemory<byte> bytes)
                let field (name: string) = doc.RootElement.GetProperty(name).GetString() |> Convert.FromBase64String
                field "record", field "signature"
            | None -> raise (IOException("host settings or host evidence file is not an administrator-owned setting"))
        member _.Trust() = trust ()
        member _.Observe() = observeSettings trusted settingsPath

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
