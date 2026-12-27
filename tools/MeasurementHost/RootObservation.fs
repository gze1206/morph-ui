module MeasurementHost.RootObservation

open System
open System.Runtime.InteropServices
open Microsoft.Win32.SafeHandles

// A diagnostic observation only. It does not validate a path, ACL, ancestors, or host policy.
type internal RootIdentity = { Volume: uint64; IdLow: uint64; IdHigh: uint64 }

[<Struct; StructLayout(LayoutKind.Sequential)>]
type private FileIdInfo =
    val mutable Volume: uint64
    val mutable IdLow: uint64
    val mutable IdHigh: uint64

[<Struct; StructLayout(LayoutKind.Sequential)>]
type private AttributeTagInfo =
    val mutable Attributes: uint32
    val mutable ReparseTag: uint32

[<DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)>]
extern bool private getId(SafeFileHandle handle, int infoClass, FileIdInfo& info, uint32 size)
[<DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)>]
extern bool private getAttributes(SafeFileHandle handle, int infoClass, AttributeTagInfo& info, uint32 size)

// These observations are not a policy decision. Failed calls never yield an identity.
let internal selectObservation (attributes: unit -> uint32 option) (identify: unit -> RootIdentity option) =
    try
        match attributes() with
        | Some flags when flags &&& 0x10u <> 0u && flags &&& 0x400u = 0u ->
            match identify() with
            | Some identity when identity.Volume <> 0UL && (identity.IdLow <> 0UL || identity.IdHigh <> 0UL) -> Some identity
            | _ -> None
        | _ -> None
    with _ -> None

let internal observe (handle: SafeFileHandle) : RootIdentity option =
    if not (OperatingSystem.IsWindows()) || isNull handle || handle.IsInvalid || handle.IsClosed then None
    else
        selectObservation
            (fun () ->
                let mutable info = AttributeTagInfo()
                if getAttributes(handle, 9, &info, uint32 (Marshal.SizeOf<AttributeTagInfo>())) then Some info.Attributes else None)
            (fun () ->
                let mutable info = FileIdInfo()
                if getId(handle, 18, &info, uint32 (Marshal.SizeOf<FileIdInfo>())) then
                    Some { Volume = info.Volume; IdLow = info.IdLow; IdHigh = info.IdHigh }
                else None)

/// Unit 14: the volume and file id of any open handle, file or directory. A diagnostic observation like `observe`.
let internal fileIdentity (handle: SafeFileHandle) : RootIdentity option =
    if not (OperatingSystem.IsWindows()) || isNull handle || handle.IsInvalid || handle.IsClosed then None
    else
        try
            let mutable info = FileIdInfo()
            if getId(handle, 18, &info, uint32 (Marshal.SizeOf<FileIdInfo>())) && info.Volume <> 0UL && (info.IdLow <> 0UL || info.IdHigh <> 0UL) then
                Some { Volume = info.Volume; IdLow = info.IdLow; IdHigh = info.IdHigh }
            else None
        with _ -> None

/// Remaining list item 14: the file attributes of any open handle, file or directory. A diagnostic observation.
let internal attributes (handle: SafeFileHandle) : uint32 option =
    if not (OperatingSystem.IsWindows()) || isNull handle || handle.IsInvalid || handle.IsClosed then None
    else
        try
            let mutable info = AttributeTagInfo()
            if getAttributes(handle, 9, &info, uint32 (Marshal.SizeOf<AttributeTagInfo>())) then Some info.Attributes else None
        with _ -> None
