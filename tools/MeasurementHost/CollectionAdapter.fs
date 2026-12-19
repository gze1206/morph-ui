module MeasurementHost.CollectionAdapter

open System
open System.IO
open FormalRunner

// Isolation boundary and collection adapter contract for one formal attempt (platform unit 4).
// Only in-memory doubles implement IIsolationBoundary; the default boundary refuses every launch.

type Method = WindowsJob | ProcessTree
let methodName = function WindowsJob -> "windows-job" | ProcessTree -> "process-tree"

type ChildSpec = { Executable: string; Arguments: string list; WorkingDirectory: string; Environment: (string * string) list }

type ScopeCleanup = Confirmed | Unverified

type IChild =
    abstract Stdout: Stream
    abstract Stderr: Stream
    abstract WaitForExit: milliseconds: int -> bool
    abstract ExitCode: int
    abstract TerminateScope: unit -> ScopeCleanup

type NotStartedReason = SpawnError | IsolationUnsupported

type Launch =
    | Started of IChild
    | NotStarted of NotStartedReason
    | IsolationLost

type IIsolationBoundary =
    abstract Method: Method
    abstract Launch: ChildSpec -> Launch

type Request = {
    Node: string; Collector: string; Browser: string; Playwright: string
    Workload: string; Warmup: int; WorkingDirectory: string; TimeoutMs: int }

type Outcome = { Group: string; Status: string; TreeCleanup: string; Stdout: byte array option }

let allowedEnvironment = ["ComSpec"; "HOMEDRIVE"; "HOMEPATH"; "LOGONSERVER"; "NUMBER_OF_PROCESSORS"; "OS"; "PATH"; "PATHEXT"; "SystemDrive"; "SystemRoot"; "TEMP"; "TMP"; "USERPROFILE"; "HOME"; "TMPDIR"; "LANG"; "DISPLAY"; "XAUTHORITY"]
let streamLimit = 1048576

let defaultBoundary () : IIsolationBoundary = raise (NotImplementedException())

let internal collectWith (drainMs: int) (boundary: IIsolationBoundary) (lookup: string -> string) (request: Request) (order: string list) : Result<Outcome list, Error> =
    ignore (drainMs, boundary, lookup, request, order)
    Error InvalidInput

let collect boundary lookup request order = collectWith 5000 boundary lookup request order
