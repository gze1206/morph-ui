module MeasurementHost.CollectionAdapterTests

open System
open System.Diagnostics
open System.IO
open System.Text
open System.Threading
open System.Threading.Tasks
open Xunit
open FormalRunner
open MeasurementHost.CollectionAdapter

// Waits for a signal with an upper bound, so a missing signal fails a test instead of hanging it. No thread is blocked.
let private within (limit: int) (signal: Task) : Task = Task.WhenAny(signal, Task.Delay limit) :> Task

// Scripted stream: returns its bytes, then completes end of stream when `finish` completes.
// No read blocks a thread: buffered bytes complete synchronously, delays and end-of-stream waits are continuations.
type private ScriptStream(data: byte array, slow: bool, finish: unit -> Task, ended: unit -> unit, disposeFails: bool) =
    inherit Stream()
    let mutable position = 0
    let mutable disposals = 0
    let copy (buffer: byte array) offset count =
        let n = min count (data.Length - position)
        Array.blit data position buffer offset n
        position <- position + n
        n
    member _.Disposals = disposals
    override _.Dispose(disposing) =
        if disposing then disposals <- disposals + 1
        if disposing && disposeFails then failwith "stream disposal failed"
        base.Dispose(disposing)
    override _.CanRead = true
    override _.CanSeek = false
    override _.CanWrite = false
    override _.Length = raise (NotSupportedException())
    override _.Position with get () = raise (NotSupportedException()) and set _ = raise (NotSupportedException())
    override _.Flush() = ()
    override _.Seek(_, _) = raise (NotSupportedException())
    override _.SetLength _ = raise (NotSupportedException())
    override _.Write(_, _, _) = raise (NotSupportedException())
    override this.Read(buffer: byte array, offset: int, count: int) = this.ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult()
    override _.ReadAsync(buffer: byte array, offset: int, count: int, _: CancellationToken) =
        if position < data.Length && slow then Task.Delay(20).ContinueWith((fun (_: Task) -> copy buffer offset count), TaskScheduler.Default)
        elif position < data.Length then Task.FromResult(copy buffer offset count)
        else (finish ()).ContinueWith((fun (_: Task) -> ended (); 0), TaskScheduler.Default)

type private Script = {
    Launch: string; Stdout: byte array; Stderr: byte array; Exit: int
    Hang: bool; Linger: bool; Slow: bool; NeedsStderr: bool; Cleanup: ScopeCleanup; TerminateFails: bool; WaitFails: bool; ExitFails: bool; ReleaseFails: bool; DisposeFails: bool; StderrAccessFails: bool }

let private signal () = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)

// Fake child: a hanging child exits only when its scope is terminated; a lingering pipe never closes.
// A NeedsStderr child keeps stdout open and does not exit until its stderr has been read to the end,
// like a real child blocked writing to a full stderr pipe.
type private FakeChild(script: Script, hold: Task) =
    let terminated = signal ()
    let stderrDrained = signal ()
    let finish () : Task =
        Task.WhenAll [| if script.Hang then within 30000 terminated.Task
                        if script.Linger then within 10000 hold |]
    let stdoutFinish () = if script.NeedsStderr then Task.WhenAll(finish (), within 30000 stderrDrained.Task) else finish ()
    let stdout = new ScriptStream(script.Stdout, script.Slow, stdoutFinish, ignore, script.DisposeFails)
    let stderr = new ScriptStream(script.Stderr, script.Slow, finish, (fun () -> stderrDrained.TrySetResult true |> ignore), script.DisposeFails)
    member _.StdoutDisposals = stdout.Disposals
    member _.StderrDisposals = stderr.Disposals
    member val Terminations = 0 with get, set
    // Scope calls in order: "terminate" and "release".
    member val Calls: string list = [] with get, set
    interface IChild with
        member _.Stdout = stdout :> Stream
        member _.Stderr = if script.StderrAccessFails then failwith "stderr unavailable" else stderr :> Stream
        member _.WaitForExit milliseconds =
            if script.WaitFails then failwith "wait failed"
            if script.Hang then terminated.Task.Wait(milliseconds)
            elif script.NeedsStderr then stderrDrained.Task.Wait(milliseconds)
            else true
        member _.ExitCode = if script.ExitFails then failwith "exit code unavailable" else script.Exit
        member this.TerminateScope() =
            this.Terminations <- this.Terminations + 1
            this.Calls <- this.Calls @ ["terminate"]
            terminated.TrySetResult true |> ignore
            if script.TerminateFails then failwith "scope query failed"
            script.Cleanup
        member this.ReleaseScope() =
            this.Calls <- this.Calls @ ["release"]
            if script.ReleaseFails then failwith "handle close failed"

type private FakeBoundary(method: Method, scripts: Map<string, Script>) =
    let hold = signal ()
    member val Specs = ResizeArray<ChildSpec>()
    member val Children = ResizeArray<string * FakeChild>()
    member _.Release() = hold.TrySetResult true |> ignore
    interface IIsolationBoundary with
        member _.Method = method
        member _.JobHandle = RunnerOnlyKillOnClose
        member this.Launch spec =
            this.Specs.Add spec
            let group = List.item 4 spec.Arguments
            let script = scripts[group]
            match script.Launch with
            | "spawn-error" -> NotStarted SpawnError
            | "unsupported" -> NotStarted IsolationUnsupported
            | "lost" -> IsolationLost
            | "throw" -> failwith "launch failed"
            | _ ->
                let child = FakeChild(script, hold.Task)
                this.Children.Add((group, child))
                Started child

let private utf8 (s: string) = Encoding.UTF8.GetBytes s
let private groups = ["pass-on"; "manual-optimized"; "pass-off"]
let private rooted name = Path.Combine(Path.GetTempPath(), name)
let private request = {
    Node = rooted "node"; Collector = rooted "collector.mjs"; Browser = rooted "browser"; Playwright = rooted "index.mjs"
    Workload = "wrappers"; Warmup = 3; WorkingDirectory = Path.GetTempPath(); TimeoutMs = 2000 }
let private output group = utf8 ("{\"group\":\"" + group + "\"}\n")
let private ok group = { Launch = "start"; Stdout = output group; Stderr = utf8 "diagnostic"; Exit = 0; Hang = false; Linger = false; Slow = false; NeedsStderr = false; Cleanup = Confirmed; TerminateFails = false; WaitFails = false; ExitFails = false; ReleaseFails = false; DisposeFails = false; StderrAccessFails = false }
let private scripted (overrides: (string * Script) list) = groups |> List.map (fun g -> g, ok g) |> Map.ofList |> fun m -> List.fold (fun (m: Map<_, _>) (g, s) -> m.Add(g, s)) m overrides
let private environment = dict ["PATH", "/bin"; "TEMP", "/tmp-dir"; "SECRET_TOKEN", "hidden"; "NODE_OPTIONS", "--require evil.js"; "LANG", "C.UTF-8"]
let private lookup (key: string) = match environment.TryGetValue key with | true, v -> v | _ -> null
// The drain budget matches production so a loaded runner does not turn a closed pipe into unverified cleanup.
let private drainMs = 5000
let private run method (overrides: (string * Script) list) =
    let boundary = FakeBoundary(method, scripted overrides)
    try
        match collectWith drainMs boundary lookup request groups with
        | Ok outcomes -> boundary, outcomes
        | Error e -> failwithf "collect failed: %A" e
    finally boundary.Release()
let private summary (outcomes: Outcome list) = outcomes |> List.map (fun o -> o.Group, o.Status, o.TreeCleanup)
let private terminations (boundary: FakeBoundary) = boundary.Children |> Seq.map (fun (g, c) -> g, c.Terminations) |> Seq.toList

// GH-164 AC-9: completed drains release both streams; unfinished reads are not disposed.
[<Fact>]
let ``collection adapter disposes completed streams and abandons unfinished reads`` () =
    for _ in 1 .. 5 do
        let boundary, _ = run WindowsJob []
        Assert.Equal(3, boundary.Children.Count)
        for _, child in boundary.Children do
            Assert.Equal(1, child.StdoutDisposals)
            Assert.Equal(1, child.StderrDisposals)
    let boundary = FakeBoundary(WindowsJob, scripted ["pass-on", { ok "pass-on" with Linger = true }])
    try
        let outcomes = collectWith 20 (boundary :> IIsolationBoundary) lookup request groups
        Assert.True(Result.isOk outcomes)
        Assert.Equal(1, boundary.Children.Count)
        let _, child = boundary.Children[0]
        Assert.Equal(0, child.StdoutDisposals)
        Assert.Equal(0, child.StderrDisposals)
    finally boundary.Release()
    let failed, outcomes = run WindowsJob ["pass-on", { ok "pass-on" with DisposeFails = true }]
    Assert.Equal("unverified", outcomes.Head.TreeCleanup)
    Assert.Equal(1, failed.Children.Count)
    let _, child = failed.Children[0]
    Assert.Equal(1, child.StdoutDisposals)
    Assert.Equal(1, child.StderrDisposals)
    let partial, outcomes = run WindowsJob ["pass-on", { ok "pass-on" with StderrAccessFails = true }]
    Assert.Equal("runner-error", outcomes.Head.Status)
    let _, child = partial.Children[0]
    Assert.Equal(1, child.StdoutDisposals)
    Assert.Equal(0, child.StderrDisposals)

// GH-164 AC-9: the child receives the fixed argument array and only the allowlisted environment.
[<Fact>]
let ``collection adapter passes the fixed argument array and only allowlisted environment`` () =
    let boundary, _ = run WindowsJob []
    Assert.Equal(3, boundary.Specs.Count)
    for spec, group in Seq.zip boundary.Specs groups do
        Assert.Equal(request.Node, spec.Executable)
        Assert.Equal<string list>([request.Collector; request.Browser; request.Playwright; "-"; group; "wrappers"; "3"], spec.Arguments)
        Assert.Equal(request.WorkingDirectory, spec.WorkingDirectory)
        Assert.Equal<(string * string) list>(["PATH", "/bin"; "TEMP", "/tmp-dir"; "LANG", "C.UTF-8"], spec.Environment)

// GH-164 AC-9: collector stdout is returned only for an ok child whose isolation scope was confirmed empty.
[<Fact>]
let ``collection adapter returns stdout only for ok children with confirmed cleanup`` () =
    let boundary, outcomes = run WindowsJob []
    Assert.Equal<(string * string * string) list>(groups |> List.map (fun g -> g, "ok", "confirmed"), summary outcomes)
    for o in outcomes do Assert.True((o.Stdout = Some (output o.Group)))
    // Every started child has its whole scope terminated and confirmed, even after a normal exit.
    Assert.Equal<(string * int) list>(groups |> List.map (fun g -> g, 1), terminations boundary)
    let boundary, outcomes = run WindowsJob ["pass-on", { ok "pass-on" with Cleanup = Unverified }]
    Assert.Equal<(string * string * string) list>(["pass-on", "ok", "unverified"; "manual-optimized", "not-run", "not-started"; "pass-off", "not-run", "not-started"], summary outcomes)
    Assert.True(outcomes |> List.forall (fun o -> o.Stdout.IsNone))
    Assert.Equal(1, boundary.Specs.Count)

// GH-164 AC-9: a child past its time limit is terminated with its scope before the next group starts.
[<Fact>]
let ``collection adapter terminates a timed-out child and confirms the scope`` () =
    let watch = Stopwatch.StartNew()
    let boundary, outcomes = run ProcessTree ["pass-on", { ok "pass-on" with Hang = true }]
    Assert.Equal<(string * string * string) list>(["pass-on", "timeout", "confirmed"; "manual-optimized", "ok", "confirmed"; "pass-off", "ok", "confirmed"], summary outcomes)
    Assert.True(outcomes.Head.Stdout.IsNone)
    Assert.Equal(1, snd boundary.Children[0] |> _.Terminations)
    Assert.True(watch.ElapsedMilliseconds >= int64 request.TimeoutMs)
    Assert.Equal(3, boundary.Specs.Count)

// GH-164 AC-9: stdout and stderr are each limited to 1 MiB; excess output is never returned.
[<Fact>]
let ``collection adapter enforces the per-stream output limit`` () =
    let exact = Array.create streamLimit (byte 'x')
    let over = Array.create (streamLimit + 1) (byte 'x')
    let _, outcomes = run WindowsJob ["pass-on", { ok "pass-on" with Stdout = over }; "manual-optimized", { ok "manual-optimized" with Stderr = over }; "pass-off", { ok "pass-off" with Stdout = exact; Stderr = exact }]
    Assert.Equal<(string * string * string) list>(["pass-on", "output-limit", "confirmed"; "manual-optimized", "output-limit", "confirmed"; "pass-off", "ok", "confirmed"], summary outcomes)
    Assert.True(outcomes[0].Stdout.IsNone && outcomes[1].Stdout.IsNone)
    Assert.True((outcomes[2].Stdout = Some exact))
    // A running child that crosses the limit while it writes is stopped for the limit, not left to the time limit.
    // Slow output makes the limit arrive after monitoring has started, so the poll interval is exercised.
    let watch = Stopwatch.StartNew()
    let boundary = FakeBoundary(WindowsJob, scripted ["pass-on", { ok "pass-on" with Stdout = over; Hang = true; Slow = true }])
    let result = try collectWith drainMs boundary lookup { request with TimeoutMs = 60000 } groups finally boundary.Release()
    match result with
    | Ok outcomes -> Assert.Equal(("pass-on", "output-limit", "confirmed"), summary outcomes |> List.head)
    | Error e -> failwithf "collect failed: %A" e
    Assert.True(watch.ElapsedMilliseconds < 30000L)
    // Output that arrives after the child has exited is still checked against the limit once the pipes drain.
    let _, outcomes = run WindowsJob ["pass-on", { ok "pass-on" with Stdout = over; Slow = true }]
    Assert.Equal(("pass-on", "output-limit", "confirmed"), summary outcomes |> List.head)
    Assert.True(outcomes.Head.Stdout.IsNone)

// GH-164 AC-9: stdout and stderr are read at the same time, so a child blocked on a full stderr pipe is not misread as a timeout.
[<Fact>]
let ``collection adapter reads stdout and stderr concurrently`` () =
    let _, outcomes = run WindowsJob ["pass-on", { ok "pass-on" with NeedsStderr = true }]
    Assert.Equal<(string * string * string) list>(groups |> List.map (fun g -> g, "ok", "confirmed"), summary outcomes)
    Assert.True((outcomes.Head.Stdout = Some (output "pass-on")))

// GH-164 AC-9: any cleanup that is not confirmed stops the attempt before the next group starts.
[<Fact>]
let ``collection adapter does not start the next group after unconfirmed cleanup`` () =
    let cases = [
        { ok "pass-on" with Cleanup = Unverified }, "ok"
        { ok "pass-on" with TerminateFails = true }, "ok"
        { ok "pass-on" with Linger = true }, "ok"
        { ok "pass-on" with Launch = "lost" }, "isolation-failed"
        { ok "pass-on" with Launch = "throw" }, "isolation-failed"
        { ok "pass-on" with WaitFails = true }, "runner-error" ]
    for script, status in cases do
        let boundary, outcomes = run WindowsJob ["pass-on", script]
        Assert.Equal<(string * string * string) list>(["pass-on", status, "unverified"; "manual-optimized", "not-run", "not-started"; "pass-off", "not-run", "not-started"], summary outcomes)
        Assert.True(outcomes |> List.forall (fun o -> o.Stdout.IsNone))
        Assert.Equal(1, boundary.Specs.Count)
        Assert.True(boundary.Children |> Seq.forall (fun (_, c) -> c.Terminations >= 1))

// GH-164 AC-9: the runner owns the scope handle. Every started child's handle is released once, after its scope was terminated.
[<Fact>]
let ``collection adapter releases each started scope handle once after terminating it`` () =
    let boundary, _ = run WindowsJob []
    Assert.Equal(3, boundary.Children.Count)
    for _, child in boundary.Children do Assert.Equal<string list>(["terminate"; "release"], child.Calls)
    // The handle is released after a timeout, after unconfirmed cleanup and after a monitoring failure as well.
    let cases = [
        { ok "pass-on" with Hang = true }
        { ok "pass-on" with Cleanup = Unverified }
        { ok "pass-on" with TerminateFails = true }
        { ok "pass-on" with WaitFails = true }
        { ok "pass-on" with ExitFails = true } ]
    for script in cases do
        let boundary, _ = run WindowsJob ["pass-on", script]
        let _, child = boundary.Children[0]
        Assert.Equal<string list>(["terminate"; "release"], child.Calls)
    // A child that was never created has no handle to release.
    let boundary, outcomes = run ProcessTree ["pass-on", { ok "pass-on" with Launch = "spawn-error" }]
    Assert.Equal(("pass-on", "spawn-error", "not-started"), summary outcomes |> List.head)
    Assert.Equal<string list>(["manual-optimized"; "pass-off"], boundary.Children |> Seq.map fst |> Seq.toList)

// GH-164 AC-9: releasing the handle never confirms cleanup, and a failed release leaves cleanup unverified.
[<Fact>]
let ``collection adapter treats a failed scope handle release as unverified cleanup`` () =
    let boundary, outcomes = run WindowsJob ["pass-on", { ok "pass-on" with ReleaseFails = true }]
    Assert.Equal<(string * string * string) list>(["pass-on", "ok", "unverified"; "manual-optimized", "not-run", "not-started"; "pass-off", "not-run", "not-started"], summary outcomes)
    Assert.True(outcomes |> List.forall (fun o -> o.Stdout.IsNone))
    Assert.Equal(1, boundary.Specs.Count)
    // A failed exit code read is a monitoring failure: the scope is still terminated and released, and cleanup is unverified.
    let _, outcomes = run WindowsJob ["pass-on", { ok "pass-on" with ExitFails = true }]
    Assert.Equal(("pass-on", "runner-error", "unverified"), summary outcomes |> List.head)
    // The default boundary promises no Job handle contract.
    Assert.Equal(UnspecifiedJobHandle, (defaultBoundary ()).JobHandle)

// GH-164 AC-9: a failed exit halts a process-tree attempt but not a Windows Job attempt with confirmed cleanup.
[<Fact>]
let ``collection adapter applies the isolation method rule for failed exits`` () =
    let failed = ["pass-on", { ok "pass-on" with Exit = 3 }]
    let boundary, outcomes = run WindowsJob failed
    Assert.Equal<(string * string * string) list>(["pass-on", "exit-failed", "confirmed"; "manual-optimized", "ok", "confirmed"; "pass-off", "ok", "confirmed"], summary outcomes)
    Assert.True(outcomes.Head.Stdout.IsNone)
    Assert.Equal(3, boundary.Specs.Count)
    let boundary, outcomes = run ProcessTree failed
    Assert.Equal<(string * string * string) list>(["pass-on", "exit-failed", "confirmed"; "manual-optimized", "not-run", "not-started"; "pass-off", "not-run", "not-started"], summary outcomes)
    Assert.Equal(1, boundary.Specs.Count)
    Assert.Equal("windows-job", methodName WindowsJob)
    Assert.Equal("process-tree", methodName ProcessTree)

// GH-164 AC-9: a child the boundary never created needs no cleanup and does not halt later groups.
[<Fact>]
let ``collection adapter records children that never started`` () =
    let boundary, outcomes = run ProcessTree ["pass-on", { ok "pass-on" with Launch = "spawn-error" }; "manual-optimized", { ok "manual-optimized" with Launch = "unsupported" }]
    Assert.Equal<(string * string * string) list>(["pass-on", "spawn-error", "not-started"; "manual-optimized", "isolation-unsupported", "not-started"; "pass-off", "ok", "confirmed"], summary outcomes)
    Assert.Equal(3, boundary.Specs.Count)
    Assert.Equal<(string * int) list>(["pass-off", 1], terminations boundary)

// GH-164 AC-9: every input is checked before the first child is launched.
[<Fact>]
let ``collection adapter validates every input before the first launch`` () =
    let invalid = [
        { request with Node = "node" }, groups
        { request with Collector = "" }, groups
        { request with Browser = rooted "bro\000wser" }, groups
        { request with Workload = "" }, groups
        { request with Workload = " wrappers" }, groups
        { request with Warmup = -1 }, groups
        { request with WorkingDirectory = "relative" }, groups
        { request with TimeoutMs = 0 }, groups
        { request with TimeoutMs = 120001 }, groups
        request, ["pass-on"; "pass-on"; "pass-off"]
        request, ["pass-on"; "pass-off"]
        request, ["pass-on"; "manual\000optimized"; "pass-off"] ]
    for candidate, order in invalid do
        let boundary = FakeBoundary(WindowsJob, scripted [])
        Assert.Equal(Error InvalidInput, collectWith drainMs boundary lookup candidate order)
        Assert.Equal(0, boundary.Specs.Count)
    let boundary = FakeBoundary(WindowsJob, scripted [])
    Assert.Equal(Error InvalidInput, collectWith drainMs boundary (Unchecked.defaultof<string -> string>) request groups)
    Assert.Equal(0, boundary.Specs.Count)

// GH-164 AC-9: the default boundary refuses to create any child, so formal collection stays disabled.
[<Fact>]
let ``default isolation boundary refuses to start children`` () =
    let boundary = defaultBoundary ()
    let spec = { Executable = request.Node; Arguments = []; WorkingDirectory = request.WorkingDirectory; Environment = [] }
    Assert.True(match boundary.Launch spec with NotStarted IsolationUnsupported -> true | _ -> false)
    match collect boundary lookup request groups with
    | Ok outcomes ->
        Assert.Equal<(string * string * string) list>(groups |> List.map (fun g -> g, "isolation-unsupported", "not-started"), summary outcomes)
        Assert.True(outcomes |> List.forall (fun o -> o.Stdout.IsNone))
    | Error e -> failwithf "collect failed: %A" e

// GH-164 AC-9: both raw streams of a launched child are kept for the privacy check, but only when read completely.
[<Fact>]
let ``collection adapter keeps complete raw streams for the privacy check`` () =
    let over = Array.create (streamLimit + 1) (byte 'x')
    let _, outcomes = run WindowsJob ["pass-on", { ok "pass-on" with Cleanup = Unverified }]
    // A child with unconfirmed cleanup is not parsed, but its complete streams are still checked.
    Assert.Equal(Complete(output "pass-on", utf8 "diagnostic"), outcomes.Head.Streams)
    Assert.True(outcomes.Head.Stdout.IsNone)
    Assert.Equal(NoStreams, outcomes[1].Streams)
    let _, outcomes = run WindowsJob ["pass-on", { ok "pass-on" with Stdout = over }; "manual-optimized", { ok "manual-optimized" with Stderr = over }]
    Assert.Equal<Streams list>([ Unfinished; Unfinished; Complete(output "pass-off", utf8 "diagnostic") ], outcomes |> List.map (fun o -> o.Streams))
    let _, outcomes = run WindowsJob ["pass-on", { ok "pass-on" with Launch = "spawn-error" }; "manual-optimized", { ok "manual-optimized" with Launch = "lost" }]
    Assert.Equal<Streams list>([ NoStreams; NoStreams ], outcomes |> List.take 2 |> List.map (fun o -> o.Streams))

// GH-164 AC-9: invalid collector inputs are rejected before a process is launched.
[<Fact>]
let ``collector rejects unregistered workloads and out of range warmup`` () =
    for invalid in [{ request with Workload = "unknown" }; { request with Warmup = 1001 }] do
        let boundary = FakeBoundary(WindowsJob, scripted [])
        try
            Assert.True(Result.isError (collectWith drainMs boundary lookup invalid groups))
            Assert.Empty(boundary.Specs)
        finally boundary.Release()
