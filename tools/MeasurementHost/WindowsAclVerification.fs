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

// Read from the supplied handle, never by path. A successful result is a point-in-time DACL observation only.
let internal readSnapshot (handle: SafeFileHandle) =
    let mutable owner, group, dacl, sacl, descriptor = 0n, 0n, 0n, 0n, 0n
    try
        let status = getSecurityInfo(handle, 1, 4u, &owner, &group, &dacl, &sacl, &descriptor)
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
                    let aces =
                        [ for entry in sd.DiscretionaryAcl do
                            match entry with
                            | :? CommonAce as ace when not ace.IsCallback ->
                                yield { Sid = ace.SecurityIdentifier.Value; Mask = uint32 ace.AccessMask; Flags = byte ace.AceFlags; Kind = byte ace.AceType }
                            | _ -> yield { Sid = ""; Mask = 0u; Flags = 0uy; Kind = 255uy } ]
                    Some { Present = (sd.ControlFlags &&& ControlFlags.DiscretionaryAclPresent) <> enum 0
                           Protected = (sd.ControlFlags &&& ControlFlags.DiscretionaryAclProtected) <> enum 0
                           Aces = aces }
    finally
        if descriptor <> 0n then localFree descriptor |> ignore

let internal check (directory: unit -> bool) (read: unit -> Snapshot option) policy =
    try
        if isNull (box directory) || isNull (box read) || not (directory()) then false
        else match read() with Some snapshot -> evaluate policy snapshot | None -> false
    with _ -> false

let internal verify (handle: SafeFileHandle) (policy: Policy) =
    if not (OperatingSystem.IsWindows()) || isNull handle || handle.IsClosed || handle.IsInvalid then false
    else check (fun () -> (RootObservation.observe handle).IsSome) (fun () -> readSnapshot handle) policy

