module MeasurementHost.WindowsAclVerification

open System
open System.Runtime.InteropServices
open System.Security.AccessControl
open System.Text.RegularExpressions
open Microsoft.Win32.SafeHandles

type internal Grant = { Sid: string; Mask: uint32; Flags: byte }
type internal Policy = { Grants: Grant list; AllowInherited: bool; RequireProtected: bool }
type internal Ace = { Sid: string; Mask: uint32; Flags: byte; Kind: byte }
type internal Snapshot = { Present: bool; Protected: bool; Aces: Ace list }

// Only specific directory access bits are accepted; generic and maximum-allowed masks are ambiguous.
let private validMask mask = mask <> 0u && (mask &&& ~~~0x001F01FFu) = 0u
let private validSid (sid: string) =
    not (String.IsNullOrEmpty sid) && sid.Length <= 184 &&
    Regex.IsMatch(sid, @"\AS-1-(0|[1-9][0-9]*)(-(0|[1-9][0-9]*)){1,15}\z", RegexOptions.CultureInvariant)
let private validFlags flags = (flags &&& 0xE0uy) = 0uy

let internal evaluate (policy: Policy) (snapshot: Snapshot) =
    try
        not (isNull (box policy)) && not (isNull (box snapshot)) &&
        not (isNull (box policy.Grants)) && not (isNull (box snapshot.Aces)) &&
        not (List.isEmpty policy.Grants) && not (List.isEmpty snapshot.Aces) &&
        snapshot.Present && (not policy.RequireProtected || snapshot.Protected) &&
        (policy.Grants |> List.forall (fun g -> not (isNull (box g)) && validSid g.Sid && validMask g.Mask && validFlags g.Flags && (policy.AllowInherited || (g.Flags &&& 0x10uy) = 0uy))) &&
        ((policy.Grants |> List.map (fun g -> g.Sid, g.Flags) |> Set.ofList |> Set.count) = policy.Grants.Length) &&
        ((snapshot.Aces |> List.map (fun a -> a.Sid, a.Flags) |> Set.ofList |> Set.count) = snapshot.Aces.Length) &&
        (snapshot.Aces |> List.forall (fun a ->
            not (isNull (box a)) && a.Kind = 0uy && validSid a.Sid && validMask a.Mask && validFlags a.Flags &&
            (policy.AllowInherited || (a.Flags &&& 0x10uy) = 0uy) &&
            (policy.Grants |> List.exists (fun g -> g.Sid = a.Sid && g.Flags = a.Flags && (a.Mask &&& ~~~g.Mask) = 0u))))
    with _ -> false

[<DllImport("advapi32.dll", EntryPoint = "GetSecurityInfo", SetLastError = true)>]
extern uint32 private getSecurityInfo(SafeFileHandle handle, int objectType, uint32 securityInfo, nativeint& owner, nativeint& group, nativeint& dacl, nativeint& sacl, nativeint& descriptor)
[<DllImport("advapi32.dll", EntryPoint = "GetSecurityDescriptorLength")>]
extern uint32 private descriptorLength(nativeint descriptor)
[<DllImport("kernel32.dll", EntryPoint = "LocalFree")>]
extern nativeint private localFree(nativeint memory)

// Reads the security descriptor parts `information` names from the handle; None without a DACL.
let private readDescriptor (handle: SafeFileHandle) (information: uint32) =
    let mutable owner, group, dacl, sacl, descriptor = 0n, 0n, 0n, 0n, 0n
    try
        let status = getSecurityInfo(handle, 1, information, &owner, &group, &dacl, &sacl, &descriptor)
        if status <> 0u || descriptor = 0n || dacl = 0n then None
        else
            let length = descriptorLength descriptor
            if length = 0u || length > 1048576u then None
            else
                let bytes = Array.zeroCreate<byte> (int length)
                Marshal.Copy(descriptor, bytes, 0, bytes.Length)
                let sd = RawSecurityDescriptor(bytes, 0)
                if isNull sd.DiscretionaryAcl then None
                else
                    let owner = if isNull sd.Owner then "" else sd.Owner.Value
                    let aces =
                        [ for entry in sd.DiscretionaryAcl do
                            match entry with
                            | :? CommonAce as ace when not ace.IsCallback ->
                                yield { Sid = ace.SecurityIdentifier.Value; Mask = uint32 ace.AccessMask; Flags = byte ace.AceFlags; Kind = byte ace.AceType }
                            | _ -> yield { Sid = ""; Mask = 0u; Flags = 0uy; Kind = 255uy } ]
                    Some (owner, { Present = (sd.ControlFlags &&& ControlFlags.DiscretionaryAclPresent) <> enum 0
                                   Protected = (sd.ControlFlags &&& ControlFlags.DiscretionaryAclProtected) <> enum 0
                                   Aces = aces })
    finally
        if descriptor <> 0n then localFree descriptor |> ignore

// Read from the supplied handle, never by path. A successful result is a point-in-time DACL observation only.
let internal readSnapshot (handle: SafeFileHandle) = readDescriptor handle 4u |> Option.map snd

/// Remaining list item 14: the owner SID and the DACL of the object behind the handle, read from the handle. The handle
/// needs READ_CONTROL. None on any failure, a missing DACL or another platform.
let internal readOwned (handle: SafeFileHandle) : (string * Snapshot) option =
    try
        if not (OperatingSystem.IsWindows()) || isNull handle || handle.IsClosed || handle.IsInvalid then None
        else readDescriptor handle 5u |> Option.filter (fun (owner, _) -> validSid owner)
    with _ -> None

/// Remaining list item 14, decision 12: the SIDs an administrator-owned local setting may be owned and changed by,
/// BUILTIN\Administrators and LocalSystem.
let internal administratorSids = set [ "S-1-5-32-544"; "S-1-5-18" ]

// Rights that change, replace or remove a file or the entries of a directory: write data or add file, append data or add
// subdirectory, write extended attributes, delete child, write attributes, delete, WRITE_DAC, WRITE_OWNER, MAXIMUM_ALLOWED,
// GENERIC_ALL and GENERIC_WRITE.
let private writeRights = 0x2u ||| 0x4u ||| 0x10u ||| 0x40u ||| 0x100u ||| 0x10000u ||| 0x40000u ||| 0x80000u ||| 0x02000000u ||| 0x10000000u ||| 0x40000000u

/// Remaining list item 14, decision 12: whether an object with `owner` and `snapshot` is an administrator-owned local
/// setting: `trusted` owns it, it has a DACL of plain allow and deny entries, and every allow entry that applies to the
/// object itself and grants a write right names a trusted SID. Deny entries and inherit-only entries grant nothing on the
/// object. A rule over the observed values; the caller reads them from the handle it then uses.
let internal administratorOwned (trusted: Set<string>) (owner: string) (snapshot: Snapshot) : bool =
    try
        not (isNull (box trusted)) && not (isNull (box snapshot)) && not (isNull (box snapshot.Aces)) &&
        trusted.Contains owner && snapshot.Present &&
        snapshot.Aces |> List.forall (fun a ->
            not (isNull (box a)) && (a.Kind = 0uy || a.Kind = 1uy) && validSid a.Sid &&
            (a.Kind = 1uy || (a.Flags &&& 0x08uy) <> 0uy || (a.Mask &&& writeRights) = 0u || trusted.Contains a.Sid))
    with _ -> false

let internal check (directory: unit -> bool) (read: unit -> Snapshot option) policy =
    try
        if isNull (box directory) || isNull (box read) || not (directory()) then false
        else match read() with Some snapshot -> evaluate policy snapshot | None -> false
    with _ -> false

let internal verify (handle: SafeFileHandle) (policy: Policy) =
    if not (OperatingSystem.IsWindows()) || isNull handle || handle.IsClosed || handle.IsInvalid then false
    else check (fun () -> (RootObservation.observe handle).IsSome) (fun () -> readSnapshot handle) policy

