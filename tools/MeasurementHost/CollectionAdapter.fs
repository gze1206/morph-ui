module MeasurementHost.CollectionAdapter

open System
open System.IO
open FormalRunner

// Isolation boundary and collection adapter contract for one formal attempt (platform unit 4).
// The default boundary refuses every launch; the separately constructed Windows Job boundary is not wired to the runner.

type Method = WindowsJob | ProcessTree
let methodName = function WindowsJob -> "windows-job" | ProcessTree -> "process-tree"

// Environment is the child's complete environment, not additions to an inherited one. A boundary must start the child
// with exactly these variables (for example by clearing ProcessStartInfo.Environment, whose default is a copy of the
// parent's), and a helper that starts the child must pass them on instead of letting the child inherit the helper's.
type ChildSpec = { Executable: string; Arguments: string list; WorkingDirectory: string; Environment: (string * string) list }

type ScopeCleanup = Confirmed | Unverified

// Windows Job handle lifetime. RunnerOnlyKillOnClose is the recorded default (option 1 in
// docs/gh-164-platform-experiment-results.md): the runner process is the only holder of the Job handle, the handle is not
// inheritable and is never duplicated into another process, and the Job has JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE.
// On one Windows host, killing the only holder ended the Job's processes; another holder delayed that until it closed.
// Ending a Job this way never confirms cleanup: the barrier's active record stays until operator recovery.
type JobHandle = RunnerOnlyKillOnClose | UnspecifiedJobHandle

// A started child whose isolation scope (Windows Job, Linux session and process group) was assigned at creation,
// before the child could run (for a Job: created suspended, assigned, then resumed).
// Ownership: the runner owns the scope handle and the adapter releases it through ReleaseScope. The adapter disposes
// each completed read's stream; unfinished reads and their streams are abandoned after the drain timeout.
type IChild =
    abstract Stdout: Stream
    abstract Stderr: Stream
    abstract WaitForExit: milliseconds: int -> bool
    // Valid only after WaitForExit has returned true.
    abstract ExitCode: int
    // Terminates every process in the scope. Confirmed only when a query of the scope itself shows it empty
    // (active Job process count, empty process group); absence of the child's PID never confirms cleanup.
    abstract TerminateScope: unit -> ScopeCleanup
    // Closes the runner's handle to the isolation scope. The adapter calls it exactly once for every started child, after
    // TerminateScope and the pipe drain, on every path. Under RunnerOnlyKillOnClose, closing the last handle is expected to
    // end any process left in the Job. That was observed only on one Windows host, with the holder ended by TerminateProcess
    // or an observer closing its handle; other exits and real workloads are not measured. Releasing never confirms
    // cleanup, and a release that throws leaves cleanup unverified.
    abstract ReleaseScope: unit -> unit

type NotStartedReason = SpawnError | IsolationUnsupported

type Launch =
    | Started of IChild
    // Only when no process was created at all. A process created but not placed in its scope is IsolationLost.
    | NotStarted of NotStartedReason
    // A process may exist outside any confirmed scope; the attempt stops.
    | IsolationLost

type IIsolationBoundary =
    abstract Method: Method
    // The Job handle contract of a WindowsJob boundary. Not read for ProcessTree, whose parent-death behaviour is not measured.
    abstract JobHandle: JobHandle
    abstract Launch: ChildSpec -> Launch

type Request = {
    Node: string; Collector: string; Browser: string; Playwright: string
    Workload: string; Warmup: int; WorkingDirectory: string; TimeoutMs: int }

// A launched child's raw stdout and stderr, kept in memory only for the privacy check and never published. They may hold
// private paths: callers must not log, print or serialize an Outcome or an AttemptRun that carries them.
// Complete: both streams were read to the end within the limit. Unfinished: a stream exceeded the limit, was not drained
// in time or failed to read. NoStreams: no child was started, so nothing was read.
type Streams = NoStreams | Unfinished | Complete of stdout: byte array * stderr: byte array

type Outcome = { Group: string; Status: string; TreeCleanup: string; Stdout: byte array option; Streams: Streams }

let allowedEnvironment = ["ComSpec"; "HOMEDRIVE"; "HOMEPATH"; "LOGONSERVER"; "NUMBER_OF_PROCESSORS"; "OS"; "PATH"; "PATHEXT"; "SystemDrive"; "SystemRoot"; "TEMP"; "TMP"; "USERPROFILE"; "HOME"; "TMPDIR"; "LANG"; "DISPLAY"; "XAUTHORITY"]
let streamLimit = 1048576

// No real isolation boundary is wired: host qualification, remaining isolation decisions and input checks must pass first.
type private RefusingBoundary(method: Method) =
    interface IIsolationBoundary with
        member _.Method = method
        // The refusing boundary creates no Job and promises no handle contract.
        member _.JobHandle = UnspecifiedJobHandle
        member _.Launch _ = NotStarted IsolationUnsupported

let defaultBoundary () : IIsolationBoundary = RefusingBoundary(if OperatingSystem.IsWindows() then WindowsJob else ProcessTree)

let private slice = 20

let private isPath (s: string) = not (String.IsNullOrEmpty s) && not (s.Contains '\000') && Path.IsPathFullyQualified s
let private isWord (s: string) = not (String.IsNullOrWhiteSpace s) && s = s.Trim() && not (s.Contains '\000')

let internal validRequest (r: Request) (order: string list) (lookup: string -> string) =
    not (obj.ReferenceEquals(lookup, null)) &&
    isPath r.Node && isPath r.Collector && isPath r.Browser && isPath r.Playwright && isPath r.WorkingDirectory &&
    List.contains r.Workload ["wrappers"; "hud"; "inventory-24"; "inventory-100"] && r.Warmup >= 0 && r.Warmup <= 1000 && r.TimeoutMs >= 1 && r.TimeoutMs <= 120000 &&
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

let private outcome group status cleanup stdout = { Group = group; Status = status; TreeCleanup = cleanup; Stdout = stdout; Streams = NoStreams }

let private runChild (child: IChild) group timeoutMs (drainMs: int) =
    let mutable streams = None
    let mutable tracked = []
    let mutable forced = None
    let mutable exitCode = None
    // Monitoring failures (stream access, waiting, the exit code) end in the same scope termination and release below.
    let monitor () =
        let startRead (stream: Stream) =
            let task = read stream
            tracked <- (stream, task) :: tracked
            task
        let stdout = startRead child.Stdout
        let stderr = startRead child.Stderr
        streams <- Some(stdout, stderr)
        let over (t: Threading.Tasks.Task<byte array option>) = t.IsCompletedSuccessfully && t.Result.IsNone
        let clock = Diagnostics.Stopwatch.StartNew()
        let mutable exited = false
        // The first observed of output limit and time limit decides a forced stop.
        while forced.IsNone && not exited do
            if over stdout || over stderr then forced <- Some "output-limit"
            else
                let remaining = timeoutMs - int clock.ElapsedMilliseconds
                if remaining <= 0 then forced <- Some "timeout"
                else exited <- child.WaitForExit(min remaining slice)
        if forced.IsNone then exitCode <- Some child.ExitCode
        true
    let monitored = try monitor () with _ -> false
    // Every started child has its whole isolation scope terminated and confirmed, including after a normal exit.
    let scope = try child.TerminateScope() with _ -> Unverified
    let waited =
        if List.isEmpty tracked then false
        else (try Threading.Tasks.Task.WaitAll(tracked |> List.map (fun (_, task) -> task :> Threading.Tasks.Task) |> List.toArray, drainMs) with _ -> false)
    let drained = streams.IsSome && waited
    let disposed =
        tracked
        |> List.map (fun (stream, task) -> if task.IsCompleted then (try stream.Dispose(); true with _ -> false) else true)
        |> List.forall id
    // The runner's scope handle is released once, after the scope was terminated. Releasing never confirms cleanup.
    let released = try child.ReleaseScope(); true with _ -> false
    let confirmed = scope = Confirmed && drained && released && disposed
    let complete (t: Threading.Tasks.Task<byte array option>) = if t.IsCompletedSuccessfully then t.Result else None
    let raw =
        match streams with
        | Some(stdout, stderr) ->
            match complete stdout, complete stderr with
            | Some out, Some err -> Complete(out, err)
            | _ -> Unfinished
        | None -> Unfinished
    match streams with
    | Some(stdout, stderr) when monitored ->
        let over (t: Threading.Tasks.Task<byte array option>) = t.IsCompletedSuccessfully && t.Result.IsNone
        let status =
            match forced with
            | Some status -> status
            | None when over stdout || over stderr -> "output-limit"
            | None -> if exitCode = Some 0 then "ok" else "exit-failed"
        let cleanup = if confirmed then "confirmed" else "unverified"
        // Collector stdout is handed on for parsing only for an ok child with confirmed cleanup. Both raw streams are handed
        // on for the privacy check only.
        { outcome group status cleanup (if status = "ok" && confirmed then stdout.Result else None) with Streams = raw }
    | _ -> { outcome group "runner-error" "unverified" None with Streams = raw }

let private runGroup (boundary: IIsolationBoundary) spec group timeoutMs drainMs =
    match (try boundary.Launch spec with _ -> IsolationLost) with
    | NotStarted SpawnError -> outcome group "spawn-error" "not-started" None
    | NotStarted IsolationUnsupported -> outcome group "isolation-unsupported" "not-started" None
    | IsolationLost -> outcome group "isolation-failed" "unverified" None
    | Started child -> runChild child group timeoutMs drainMs

// Mirrors the evidence rule: a Windows Job needs confirmed or not-started cleanup; a process tree also treats a failed exit as unconfirmed.
let internal unconfirmed method (o: Outcome) =
    o.Status = "not-run" || o.TreeCleanup = "unverified" ||
    (match method with
     // Same as the unverified check for today's cleanup values; kept from FormalEvidence in case the vocabulary grows.
     | WindowsJob -> not (List.contains o.TreeCleanup ["confirmed"; "not-started"])
     | ProcessTree -> o.Status = "exit-failed")

// beforeLaunch runs before each group's launch; false records the group and every later group as not run.
// afterGroup runs only for a group whose cleanup is confirmed; false records every later group as not run.
// method is the boundary's isolation method as the caller read it once; the adapter does not read it again.
let internal collectGated (drainMs: int) (boundary: IIsolationBoundary) (method: Method) (lookup: string -> string) (request: Request) (order: string list)
                          (beforeLaunch: string -> bool) (afterGroup: Outcome -> bool) : Result<Outcome list, Error> =
    if not (validRequest request order lookup) then Error InvalidInput
    else
    // Reading the environment can fail; that happens before any launch and is invalid input.
    match (try Some(order |> List.map (fun group -> group, specFor request group lookup)) with _ -> None) with
    | None -> Error InvalidInput
    | Some specs ->
        let mutable halted = false
        // A group whose cleanup is not confirmed stops the attempt: later groups are recorded as not run.
        specs
        |> List.map (fun (group, spec) ->
            if halted then outcome group "not-run" "not-started" None
            elif not (beforeLaunch group) then
                halted <- true
                outcome group "not-run" "not-started" None
            else
                let result = runGroup boundary spec group request.TimeoutMs drainMs
                if unconfirmed method result || not (afterGroup result) then halted <- true
                result)
        |> Ok

// Reading the isolation method can fail; that happens before any launch and is invalid input.
let internal collectWith drainMs (boundary: IIsolationBoundary) lookup request order =
    match (try Some boundary.Method with _ -> None) with
    | None -> Error InvalidInput
    | Some method -> collectGated drainMs boundary method lookup request order (fun _ -> true) (fun _ -> true)

let collect boundary lookup request order = collectWith 5000 boundary lookup request order
