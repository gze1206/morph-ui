module MeasurementHost.WindowsAclVerification

open Microsoft.Win32.SafeHandles

type internal Grant = { Sid: string; Mask: uint32; Flags: byte }
type internal Policy = { Grants: Grant list; AllowInherited: bool; RequireProtected: bool }
type internal Ace = { Sid: string; Mask: uint32; Flags: byte; Kind: byte }
type internal Snapshot = { Present: bool; Protected: bool; Aces: Ace list }
let internal evaluate (_: Policy) (_: Snapshot) = false
let internal verify (_: SafeFileHandle) (_: Policy) = false
