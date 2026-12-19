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

// No real isolation boundary is wired: host-specific Job, process-group, environment and TOCTOU experiments must pass first.
type private RefusingBoundary(method: Method) =
    interface IIsolationBoundary with
        member _.Method = method
        member _.Launch _ = NotStarted IsolationUnsupported

let defaultBoundary () : IIsolationBoundary = RefusingBoundary(if OperatingSystem.IsWindows() then WindowsJob else ProcessTree)

let private slice = 20

let private isPath (s: string) = not (String.IsNullOrEmpty s) && not (s.Contains '\000') && Path.IsPathFullyQualified s
let private isWord (s: string) = not (String.IsNullOrWhiteSpace s) && s = s.Trim() && not (s.Contains '\000')

let private validRequest (r: Request) (order: string list) (lookup: string -> string) =
    not (obj.ReferenceEquals(lookup, null)) &&
    isPath r.Node && isPath r.Collector && isPath r.Browser && isPath r.Playwright && isPath r.WorkingDirectory &&
    isWord r.Workload && r.Warmup >= 0 && r.TimeoutMs >= 1 && r.TimeoutMs <= 120000 &&
    (match permutation order 0 with Ok _ -> true | Error _ -> false) && List.forall (fun g -> not (String.IsNullOrEmpty g) && not (g.Contains '\000')) order

// Only allowlisted variables are inherited; everything else is left empty.
let private environmentFor (lookup: string -> string) =
    allowedEnvironment |> List.choose (fun key -> match lookup key with null -> None | value -> Some(key, value))

let private specFor (r: Request) group lookup =
    { Executable = r.Node
      Arguments = [r.Collector; r.Browser; r.Playwright; "-"; group; r.Workload; r.Warmup.ToString(Globalization.CultureInfo.InvariantCulture)]
      WorkingDirectory = r.WorkingDirectory
      Environment = environmentFor lookup }

// Reads one stream up to the limit; None means the stream exceeded the limit and reading stopped.
let private read (stream: Stream) = task {
    use buffer = new MemoryStream()
    let chunk = Array.zeroCreate<byte> 65536
    let mutable running = true
    let mutable over = false
    while running do
        let! count = stream.ReadAsync(chunk, 0, chunk.Length)
        if count = 0 then running <- false
        elif buffer.Length + int64 count > int64 streamLimit then
            over <- true
            running <- false
        else buffer.Write(chunk, 0, count)
    return if over then None else Some(buffer.ToArray()) }

let private outcome group status cleanup stdout = { Group = group; Status = status; TreeCleanup = cleanup; Stdout = stdout }

let private runChild (child: IChild) group timeoutMs (drainMs: int) =
    let stdout, stderr = read child.Stdout, read child.Stderr
    let over (t: Threading.Tasks.Task<byte array option>) = t.IsCompletedSuccessfully && t.Result.IsNone
    let clock = Diagnostics.Stopwatch.StartNew()
    let mutable forced = None
    let mutable exited = false
    // The first observed of output limit and time limit decides a forced stop.
    while forced.IsNone && not exited do
        if over stdout || over stderr then forced <- Some "output-limit"
        else
            let remaining = timeoutMs - int clock.ElapsedMilliseconds
            if remaining <= 0 then forced <- Some "timeout"
            else exited <- child.WaitForExit(min remaining slice)
    // Every started child has its whole isolation scope terminated and confirmed, including after a normal exit.
    let scope = try child.TerminateScope() with _ -> Unverified
    let drained = try Threading.Tasks.Task.WaitAll([| stdout :> Threading.Tasks.Task; stderr |], drainMs) with _ -> false
    let status =
        match forced with
        | Some status -> status
        | None when over stdout || over stderr -> "output-limit"
        | None -> if child.ExitCode = 0 then "ok" else "exit-failed"
    let confirmed = scope = Confirmed && drained
    let cleanup = if confirmed then "confirmed" else "unverified"
    // Collector stdout is handed on only for an ok child with confirmed cleanup; stderr is never handed on.
    outcome group status cleanup (if status = "ok" && confirmed then stdout.Result else None)

let private runGroup (boundary: IIsolationBoundary) spec group timeoutMs drainMs =
    match (try boundary.Launch spec with _ -> IsolationLost) with
    | NotStarted SpawnError -> outcome group "spawn-error" "not-started" None
    | NotStarted IsolationUnsupported -> outcome group "isolation-unsupported" "not-started" None
    | IsolationLost -> outcome group "isolation-failed" "unverified" None
    | Started child ->
        try runChild child group timeoutMs drainMs
        with _ ->
            (try child.TerminateScope() |> ignore with _ -> ())
            outcome group "runner-error" "unverified" None

// Mirrors the evidence rule: a Windows Job needs confirmed or not-started cleanup; a process tree also treats a failed exit as unconfirmed.
let private unconfirmed method (o: Outcome) =
    o.Status = "not-run" || o.TreeCleanup = "unverified" ||
    (match method with
     | WindowsJob -> not (List.contains o.TreeCleanup ["confirmed"; "not-started"])
     | ProcessTree -> o.Status = "exit-failed")

let internal collectWith (drainMs: int) (boundary: IIsolationBoundary) (lookup: string -> string) (request: Request) (order: string list) : Result<Outcome list, Error> =
    if not (validRequest request order lookup) then Error InvalidInput
    else
        let method = boundary.Method
        let specs = order |> List.map (fun group -> group, specFor request group lookup)
        let mutable halted = false
        // A group whose cleanup is not confirmed stops the attempt: later groups are recorded as not run.
        specs
        |> List.map (fun (group, spec) ->
            if halted then outcome group "not-run" "not-started" None
            else
                let result = runGroup boundary spec group request.TimeoutMs drainMs
                if unconfirmed method result then halted <- true
                result)
        |> Ok

let collect boundary lookup request order = collectWith 5000 boundary lookup request order
