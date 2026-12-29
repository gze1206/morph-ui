module MeasurementHost.HostQualification

// Unit 15: the section 8 host qualification judgement. A signed host evidence record opens the formal lock only when the
// trust chain recorded it, its approver key is still valid at the current trust head, it claims all five flags with their
// required evidence and the current host shows the same host fields. Nothing here is connected to the formal runner.
open System
open System.IO
open System.Runtime.InteropServices
open System.Security.Cryptography
open System.Text
open Microsoft.Win32.SafeHandles
open MeasurementHost.AnchorRecord
open MeasurementHost.KeyTrust

/// The host fields of a record as the current host shows them. Service and observer versions come from the deployment
/// configuration; the others from the host.
/// HostSettings is the SHA-256 of the host settings file the versions and the management directory were read from.
type HostObservation = {
    OsBuild: string; FileSystem: string; Volume: string; Device: string; Runtime: string; ManagementPath: string; Acl: string
    ServiceVersion: string; ObserverVersion: string; HostSettings: string; Build: string }

/// The host fields a record carries.
let observationOf (r: HostEvidence) : HostObservation =
    { OsBuild = r.OsBuild; FileSystem = r.FileSystem; Volume = r.Volume; Device = r.Device; Runtime = r.Runtime; ManagementPath = r.ManagementPath
      Acl = r.Acl; ServiceVersion = r.ServiceVersion; ObserverVersion = r.ObserverVersion; HostSettings = r.HostSettings; Build = r.Build }

/// Every flag of the section 8 table.
let allFlags = hostFlagEvidence |> List.map fst

/// Whether `bytes` and `signature` are a host evidence record that qualifies the observed host under `ledger`.
let qualified (ledger: Ledger) (bytes: byte array) (signature: byte array) (observed: HostObservation) : bool =
    try
        match decodeHostEvidence bytes with
        | Some r ->
            // A revocation of the approver key at any sequence up to the current head refuses a record recorded before it.
            not (isNull (box ledger)) && not (isNull (box observed)) && admits ledger && r.Verified = allFlags &&
            // The trust chain approved this record's hash with the key that signed the local record.
            ledger.Qualifications.TryFind(hostEvidenceHash r) |> Option.exists (fun (_, keyId) -> keyId = r.KeyId) &&
            verifyTrustedThrough ledger r.KeyId "approver" ledger.Head.Sequence bytes signature &&
            observationOf r = observed
        | None -> false
    with _ -> false

/// Unit 15: the host fields of the current Windows host for the management directory `directory`. The OS build is the
/// registry build number and update revision; the file system, volume serial and file identity come from an open handle
/// of the directory; the device is the SHA-256 of the storage device descriptor of its volume; the ACL is the SHA-256 of the
/// DACL read from the same handle. Service and observer versions are the deployment's configured versions and `settings`
/// is the SHA-256 of the host settings file they came from (`FormalLock.observeSettings`). None on any failure, a settings
/// hash that is not 64 lowercase hexadecimal digits, a reparse point at or above the directory or another platform. An
/// observation, not a policy decision.
[<DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)>]
extern SafeFileHandle private createFile(string path, uint32 access, uint32 share, nativeint security, uint32 creation, uint32 flags, nativeint templateHandle)
[<DllImport("kernel32.dll", EntryPoint = "GetVolumeInformationByHandleW", CharSet = CharSet.Unicode, SetLastError = true)>]
extern bool private volumeInformation(SafeFileHandle handle, StringBuilder volumeName, uint32 volumeNameSize, nativeint serial, nativeint maxComponent, nativeint flags, StringBuilder fileSystem, uint32 fileSystemSize)
[<DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)>]
extern bool private deviceIoControl(SafeFileHandle device, uint32 code, byte[] input, uint32 inputSize, byte[] output, uint32 outputSize, uint32& returned, nativeint overlapped)

let private hex (bytes: byte array) = SHA256.HashData bytes |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()

// The registry build number and update revision, for example 26300.1234.
let private osBuild () =
    use key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion")
    match key.GetValue("CurrentBuildNumber"), key.GetValue("UBR") with
    | (:? string as build), (:? int as revision) when build.Length > 0 && build |> Seq.forall Char.IsAsciiDigit && revision >= 0 -> Some (build + "." + string revision)
    | _ -> None

// IOCTL_STORAGE_QUERY_PROPERTY with StorageDeviceProperty on the volume of `root` (for example `C:\`), opened without access
// rights. The SHA-256 of vendor, product, revision, serial number and bus type of the storage device descriptor.
let private device (root: string) =
    use volume = createFile(@"\\.\" + root.TrimEnd('\\'), 0u, 3u, 0n, 3u, 0u, 0n)
    if volume.IsInvalid then None else
    let output = Array.zeroCreate<byte> 4096
    let mutable returned = 0u
    if not (deviceIoControl(volume, 0x2D1400u, Array.zeroCreate<byte> 12, 12u, output, uint32 output.Length, &returned, 0n)) || returned < 32u then None else
    let size = min (int returned) output.Length
    let text (offset: int) =
        let at = BitConverter.ToInt32(output, offset)
        if at <= 0 || at >= size then "" else
        let finish = Array.IndexOf(output, 0uy, at)
        Encoding.ASCII.GetString(output, at, (if finish < 0 then size else finish) - at).Trim()
    let fields = [ text 12; text 16; text 20; text 24; string (BitConverter.ToInt32(output, 28)) ]
    if fields |> List.take 2 |> List.forall String.IsNullOrEmpty then None else Some (hex (Encoding.UTF8.GetBytes(String.Join("|", fields))))

// The SHA-256 of the DACL read from the handle: the protected flag and each ACE as type, flags, mask and SID, in order.
let private acl (handle: SafeFileHandle) =
    WindowsAclVerification.readSnapshot handle
    |> Option.filter (fun snapshot -> snapshot.Present)
    |> Option.map (fun snapshot ->
        let aces = snapshot.Aces |> List.map (fun a -> sprintf "%d:%d:%x:%s" a.Kind a.Flags a.Mask a.Sid)
        hex (Encoding.UTF8.GetBytes(String.Join("\n", (if snapshot.Protected then "protected" else "inherits") :: aces))))

// The SHA-256 of the measurement host assembly that observes; a record made with another build does not qualify it.
let private assemblyBuild () = File.ReadAllBytes(typeof<HostObservation>.Assembly.Location) |> hex

let observeWindows (directory: string) (serviceVersion: string) (observerVersion: string) (settings: string) : HostObservation option =
    try
        if not (OperatingSystem.IsWindows()) || String.IsNullOrWhiteSpace directory || String.IsNullOrWhiteSpace serviceVersion || String.IsNullOrWhiteSpace observerVersion then None
        elif isNull settings || settings.Length <> 64 || not (settings |> Seq.forall (fun c -> Char.IsAsciiDigit c || (c >= 'a' && c <= 'f'))) then None else
        let full = Path.GetFullPath directory
        let root = Path.GetPathRoot full
        if isNull root || root.Length <> 3 || not (Char.IsAsciiLetter root[0]) || root[1] <> ':' then None else
        // Remaining list item 14: no directory from the drive root to the management directory is a reparse point, and
        // they are held so that none is renamed while the directory is observed.
        match WindowsPathObservation.holdAncestors full with
        | None -> None
        | Some ancestors ->
        use _ancestors = ancestors
        // FILE_READ_ATTRIBUTES and READ_CONTROL, backup semantics and the reparse point itself, never its target.
        use handle = createFile(full, 0x00020080u, 7u, 0n, 3u, 0x02200000u, 0n)
        if handle.IsInvalid then None else
        let fileSystem = StringBuilder(261)
        match RootObservation.observe handle with
        | Some identity when volumeInformation(handle, null, 0u, 0n, 0n, 0n, fileSystem, uint32 fileSystem.Capacity) && fileSystem.Length > 0 ->
            match osBuild (), device root, acl handle with
            | Some build, Some storage, Some dacl ->
                Some { OsBuild = build; FileSystem = fileSystem.ToString(); Volume = sprintf "%016x" identity.Volume; Device = storage
                       Runtime = RuntimeInformation.FrameworkDescription + " " + RuntimeInformation.RuntimeIdentifier
                       ManagementPath = guardIdentityText identity.Volume identity.IdHigh identity.IdLow; Acl = dacl
                       ServiceVersion = serviceVersion; ObserverVersion = observerVersion; HostSettings = settings; Build = assemblyBuild () }
            | _ -> None
        | _ -> None
    with _ -> None
