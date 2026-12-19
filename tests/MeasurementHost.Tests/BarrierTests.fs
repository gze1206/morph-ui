module MeasurementHost.BarrierTests

open System
open System.IO
open System.Reflection
open Xunit

// GH-164 AC-9: a missing cleanup barrier implementation must not be treated as clear.
[<Fact>]
let ``cleanup barrier validator exists`` () =
    let validator = Assembly.Load("MeasurementHost").GetType("MeasurementHost.CleanupBarrier")
    Assert.NotNull(validator)

open MeasurementHost.CleanupBarrier

let genesis = { Sequence = 0L; PreviousHash = ""; Event = Genesis(Barrier, "host", "install") }
let active token = Active { Token = token; PlanId = "plan-a"; RunId = "run-a"; Series = "warm"; Attempt = 0; Group = "baseline"; Isolation = "job-token" }
let append (previous: Record) event = { Sequence = previous.Sequence + 1L; PreviousHash = recordHash previous; Event = event }
let anchor (record: Record) = Some { InitialSequence = 0L; InitialHash = recordHash genesis; Sequence = record.Sequence; Hash = recordHash record; Pending = false }

// GH-164 AC-9: missing and uncertain anchors cannot establish a valid chain.
[<Fact>]
let ``missing and pending anchors reject the chain`` () =
    Assert.Equal(None, inspect None [genesis])
    let pending = { (Option.get (anchor genesis)) with Pending = true }
    Assert.Equal(None, inspect (Some pending) [genesis])
    Assert.Equal(None, inspect (anchor genesis) [])

// GH-164 AC-9: parent death and PID absence never resolve a persisted active record.
[<Fact>]
let ``active persists across restarts until a matching resolved record`` () =
    let started = append genesis (active "token-a")
    let saved = [genesis; started]
    Assert.Equal(Some (Incomplete (Set.singleton "token-a")), inspect (anchor started) saved)
    Assert.Equal(Some (Incomplete (Set.singleton "token-a")), inspect (anchor started) saved)
    let ended = append started (Resolved("token-a", IsolationEnded))
    Assert.Equal(Some StructurallyResolved, inspect (anchor ended) (saved @ [ended]))

// GH-164 AC-9: a failed or uncertain update never clears an active token.
[<Fact>]
let ``crash boundaries reject unanchored and uncertain records`` () =
    let started = append genesis (active "token-a")
    let ended = append started (Resolved("token-a", NotStarted))
    Assert.Equal(None, inspect (anchor genesis) [genesis; started])
    Assert.Equal(None, inspect (anchor started) [genesis; started; ended])
    Assert.Equal(Some (Incomplete (Set.singleton "token-a")), inspect (anchor started) [genesis; started])
    Assert.Equal(None, inspect (Some { (Option.get (anchor ended)) with Pending = true }) [genesis; started; ended])

// GH-164 AC-9: duplicate, unknown, replayed and altered records are rejected.
[<Fact>]
let ``invalid token relationships and chain tampering are rejected`` () =
    let a = append genesis (active "token-a")
    let duplicate = append a (active "token-a")
    Assert.Equal(None, inspect (anchor duplicate) [genesis; a; duplicate])
    let unknown = append a (Resolved("other", NotStarted))
    Assert.Equal(None, inspect (anchor unknown) [genesis; a; unknown])
    let resolved = append a (Resolved("token-a", IsolationEnded))
    let reused = append resolved (active "token-a")
    Assert.Equal(None, inspect (anchor reused) [genesis; a; resolved; reused])
    Assert.Equal(None, inspect (anchor resolved) [genesis; resolved])
    let tampered = { a with Event = active "token-b" }
    Assert.Equal(None, inspect (anchor resolved) [genesis; tampered; resolved])
    Assert.Equal(None, inspect (anchor a) [genesis])

// GH-164 AC-9: all plans share one unresolved barrier state.
[<Fact>]
let ``another plan remains blocked while any token is active`` () =
    let a = append genesis (active "token-a")
    let bEvent = match active "token-b" with Active item -> Active { item with PlanId = "plan-b" } | _ -> failwith "fixture"
    let b = append a bEvent
    let doneA = append b (Resolved("token-a", IsolationEnded))
    Assert.Equal(Some (Incomplete (Set.singleton "token-b")), inspect (anchor doneA) [genesis; a; b; doneA])

// Fake append-only publication exercises crash observations without claiming durable IO.
type Fault = NoFault | Reject | Uncertain

type FakeStore(initial: Record) =
    let mutable stored = Map.ofList [ initial.Sequence, initial ]
    let mutable currentAnchor = Option.get (anchor initial)
    let mutable publishFault = NoFault
    let mutable commitFault = NoFault
    let mutable publishCalls = 0
    let mutable commitCalls = 0
    let mutable anchorReads = 0
    member _.Records = stored |> Map.toList |> List.map snd
    member _.Anchor = anchorReads <- anchorReads + 1; Some currentAnchor
    member _.PublishCalls = publishCalls
    member _.CommitCalls = commitCalls
    member _.AnchorReads = anchorReads
    member _.SetPublishFault(value) = publishFault <- value
    member _.SetCommitFault(value) = commitFault <- value
    member _.Publish(record: Record) =
        publishCalls <- publishCalls + 1
        if stored.ContainsKey(record.Sequence) then false
        else
            match publishFault with
            | Reject -> false
            | Uncertain ->
                stored <- stored.Add(record.Sequence, record)
                currentAnchor <- { currentAnchor with Pending = true }
                false
            | NoFault -> stored <- stored.Add(record.Sequence, record); true
    member _.SetPending() = currentAnchor <- { currentAnchor with Pending = true }
    member _.Commit(record: Record) =
        commitCalls <- commitCalls + 1
        if currentAnchor.Pending then false
        else
            match commitFault with
            | Reject -> false
            | Uncertain -> currentAnchor <- { (Option.get (anchor record)) with Pending = true }; false
            | NoFault -> currentAnchor <- Option.get (anchor record); true
type StopPoint = BeforePublish | AfterPublish | AfterAnchor | NoCrash

// Test-only orchestrator: a callback stands in for child creation; no production path uses it.
let attemptStart (store: FakeStore) plan token stopPoint (startChild: unit -> unit) =
    match inspect store.Anchor store.Records with
    | Some StructurallyResolved when stopPoint <> BeforePublish ->
        let last = List.last store.Records
        let event = match active token with Active item -> Active { item with PlanId = plan } | _ -> failwith "fixture"
        let started = append last event
        if not (store.Publish(started)) || stopPoint = AfterPublish then false
        elif not (store.Commit(started)) || stopPoint = AfterAnchor then false
        elif inspect store.Anchor store.Records <> Some (Incomplete (Set.singleton token)) then false
        else startChild(); true
    | _ -> false

// GH-164 AC-9: crashes before publication, before anchor and before child creation fail closed.
[<Fact>]
let ``fake child start is gated by confirmed active and unresolved restarts`` () =
    let mutable starts = 0
    let child () = starts <- starts + 1
    let before = FakeStore(genesis)
    Assert.False(attemptStart before "plan-a" "before" BeforePublish child)
    Assert.Equal(0, starts)
    let afterPublish = FakeStore(genesis)
    Assert.False(attemptStart afterPublish "plan-a" "published" AfterPublish child)
    for _ in 1..2 do
        Assert.False(attemptStart afterPublish "plan-a" "retry-a" NoCrash child)
        Assert.False(attemptStart afterPublish "plan-b" "retry-b" NoCrash child)
    let afterAnchor = FakeStore(genesis)
    Assert.False(attemptStart afterAnchor "plan-a" "anchored" AfterAnchor child)
    for _ in 1..2 do
        Assert.False(attemptStart afterAnchor "plan-a" "retry-a" NoCrash child)
        Assert.False(attemptStart afterAnchor "plan-b" "retry-b" NoCrash child)
    Assert.Equal(0, starts)
    let running = FakeStore(genesis)
    let guardedChild () =
        Assert.Equal(Some (Incomplete (Set.singleton "running")), inspect running.Anchor running.Records)
        child()
    Assert.True(attemptStart running "plan-a" "running" NoCrash guardedChild)
    Assert.Equal(1, starts)
    let activeRecord = List.last running.Records
    let resolved = append activeRecord (Resolved("running", IsolationEnded))
    Assert.True(running.Publish(resolved))
    // Crash after resolved publication but before its anchor update blocks both plans.
    for _ in 1..2 do
        Assert.False(attemptStart running "plan-a" "retry-a" NoCrash child)
        Assert.False(attemptStart running "plan-b" "retry-b" NoCrash child)
    Assert.Equal(1, starts)
// GH-164 AC-9: injected crashes around fake no-replace publication preserve uncertain state.
[<Fact>]
let ``fake publication preserves crash boundary evidence`` () =
    let before = FakeStore(genesis)
    let started = append genesis (active "token-a")
    // Crash before publication leaves the anchored original intact.
    Assert.Equal(Some StructurallyResolved, inspect before.Anchor before.Records)
    // A lost response or crash after publication cannot be inferred to be committed.
    Assert.True(before.Publish(started))
    Assert.False(before.Publish(started))
    Assert.Equal(None, inspect before.Anchor before.Records)
    before.SetPending()
    Assert.Equal(None, inspect before.Anchor before.Records)
    // An uncertain update is not cleared by retrying it.
    Assert.False(before.Commit(started))
    Assert.Equal(None, inspect before.Anchor before.Records)
    // An independent confirmed update leaves an unresolved record across restarts.
    let confirmed = FakeStore(genesis)
    Assert.True(confirmed.Publish(started))
    Assert.True(confirmed.Commit(started))
    Assert.Equal(Some (Incomplete (Set.singleton "token-a")), inspect confirmed.Anchor confirmed.Records)
    Assert.Equal(Some (Incomplete (Set.singleton "token-a")), inspect confirmed.Anchor confirmed.Records)
    let ended = append started (Resolved("token-a", IsolationEnded))
    Assert.True(confirmed.Publish(ended))
    Assert.Equal(None, inspect confirmed.Anchor confirmed.Records)
    confirmed.SetPending()
    Assert.Equal(None, inspect confirmed.Anchor confirmed.Records)
    Assert.False(confirmed.Commit(ended))
    Assert.Equal(None, inspect confirmed.Anchor confirmed.Records)

// GH-164 AC-9: invalid UTF-16 cannot collapse into the same replacement bytes in the hash.
[<Fact>]
let ``malformed unicode fields are rejected`` () =
    let bad = String([| char 0xD800 |])
    let malformed = append genesis (active bad)
    let fakeAnchor = anchor malformed
    Assert.Equal(None, inspect fakeAnchor [genesis; malformed])

[<AttributeUsage(AttributeTargets.Method)>]
type LinuxSurvivorFactAttribute() as this =
    inherit FactAttribute()
    do if not (OperatingSystem.IsLinux()) then this.Skip <- "Windows child survival after parent death is unverified"

// GH-164 AC-9: parent death while its child survives is never a cleanup resolution.
[<LinuxSurvivorFact>]
let ``parent death with a surviving child leaves the fake barrier unresolved`` () =
    let root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    let parentScript = Path.Combine(root, "parent.fsx")
    File.WriteAllText(parentScript, "open System\nopen System.Diagnostics\nlet info = if OperatingSystem.IsWindows() then ProcessStartInfo(\"powershell.exe\") else ProcessStartInfo(\"sleep\")\ninfo.UseShellExecute <- false\ninfo.CreateNoWindow <- true\ninfo.RedirectStandardOutput <- true\nif OperatingSystem.IsWindows() then info.ArgumentList.Add(\"-NoProfile\"); info.ArgumentList.Add(\"-Command\"); info.ArgumentList.Add(\"Start-Sleep -Seconds 120\") else info.ArgumentList.Add(\"120\")\nlet child = Process.Start(info)\nprintfn \"%d\" child.Id\nConsole.Out.Flush()\nSystem.Threading.Thread.Sleep(-1)\n")
    let dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT")
    let executable = if String.IsNullOrEmpty(dotnetRoot) then "dotnet" else Path.Combine(dotnetRoot, if OperatingSystem.IsWindows() then "dotnet.exe" else "dotnet")
    let info = System.Diagnostics.ProcessStartInfo(executable)
    info.ArgumentList.Add("fsi")
    info.ArgumentList.Add("--exec")
    info.ArgumentList.Add(parentScript)
    info.UseShellExecute <- false
    info.RedirectStandardOutput <- true
    info.RedirectStandardError <- true
    let mutable survivor: System.Diagnostics.Process option = None
    let mutable parentProcess: System.Diagnostics.Process option = None
    let store = FakeStore(genesis)
    Assert.True(attemptStart store "plan-a" "token-a" NoCrash (fun () ->
        Assert.Equal(Some (Incomplete (Set.singleton "token-a")), inspect store.Anchor store.Records)
        parentProcess <- Some (System.Diagnostics.Process.Start(info))))
    use parent = Option.get parentProcess
    let stderr = parent.StandardError.ReadToEndAsync()
    try
        let output = parent.StandardOutput.ReadLineAsync()
        Assert.True(output.Wait(TimeSpan.FromSeconds(30.0)), "parent did not start child")
        if isNull output.Result then
            Assert.True(stderr.Wait(TimeSpan.FromSeconds(5.0)), "parent stderr did not close")
            failwithf "parent failed: %s" stderr.Result
        let child = System.Diagnostics.Process.GetProcessById(Int32.Parse(output.Result))
        survivor <- Some child
        parent.Kill(false)
        Assert.True(parent.WaitForExit(30000))
        Assert.False(child.HasExited)
        let mutable unexpectedStarts = 0
        for _ in 1..2 do
            Assert.False(attemptStart store "plan-a" "retry-a" NoCrash (fun () -> unexpectedStarts <- unexpectedStarts + 1))
            Assert.False(attemptStart store "plan-b" "retry-b" NoCrash (fun () -> unexpectedStarts <- unexpectedStarts + 1))
        Assert.Equal(0, unexpectedStarts)
    finally
        try
            if not parent.HasExited then parent.Kill(true)
            Assert.True(parent.WaitForExit(5000), "parent cleanup timed out")
        finally
            try
                survivor |> Option.iter (fun child ->
                    try
                        if not child.HasExited then child.Kill(true)
                        Assert.True(child.WaitForExit(5000), "child cleanup timed out")
                    finally child.Dispose())
            finally Directory.Delete(root, true)

// GH-164 AC-9: a Job fixture whose assignment, control separation or descendant is unconfirmed is not an observation.
// An outer Job around the parent or the control would mix its own lifetime into the observation, so it is refused too.
[<Fact>]
let ``job fixture validation rejects an unconfirmed fixture`` () =
    let probe = Assembly.Load("MeasurementHost").GetType("MeasurementHost.PlatformProbe")
    let validate = probe.GetMethod("ValidateJobFixture")
    Assert.True(not (isNull validate), "Job fixture validation is missing")
    let invoke (parentInAnyJob: bool) (childInJob: bool) (controlInJob: bool) (controlInAnyJob: bool) (descendantInJob: bool) =
        validate.Invoke(null, [| box parentInAnyJob; box childInJob; box controlInJob; box controlInAnyJob; box descendantInJob |]) |> ignore
    invoke false true false false true
    // Each row violates exactly one condition.
    for parentInAnyJob, childInJob, controlInJob, controlInAnyJob, descendantInJob in
        [ true, true, false, false, true
          false, false, false, false, true
          false, true, true, false, true
          false, true, false, true, true
          false, true, false, false, false ] do
        let error = Assert.Throws<TargetInvocationException>(Action(fun () -> invoke parentInAnyJob childInJob controlInJob controlInAnyJob descendantInJob))
        Assert.IsType<InvalidOperationException>(error.InnerException) |> ignore

module private JobObserver =
    open System.Runtime.InteropServices
    open Microsoft.Win32.SafeHandles
    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern SafeProcessHandle OpenProcess(uint32 access, bool inheritHandle, int pid)
    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern uint32 WaitForSingleObject(SafeProcessHandle handle, uint32 milliseconds)
    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern bool TerminateProcess(SafeProcessHandle handle, uint32 exitCode)
    [<DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)>]
    extern SafeFileHandle OpenJobObjectW(uint32 access, bool inheritHandle, string name)
    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern bool TerminateJobObject(SafeFileHandle job, uint32 exitCode)

    /// Waits until the process exits or the deadline passes; returns the exit time in milliseconds.
    let exitWithin (handle: SafeProcessHandle) (clock: Diagnostics.Stopwatch) (limitMs: int64) =
        let remaining = max 0L (limitMs - clock.ElapsedMilliseconds)
        match WaitForSingleObject(handle, uint32 remaining) with
        | 0u -> Some clock.ElapsedMilliseconds
        | 0x102u -> None
        | _ -> raise (ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()))

    let stop (handle: SafeProcessHandle) =
        if WaitForSingleObject(handle, 0u) = 0x102u then TerminateProcess(handle, 1u) |> ignore
        WaitForSingleObject(handle, 5000u) = 0u

[<AttributeUsage(AttributeTargets.Method)>]
type WindowsJobExperimentTheoryAttribute() as this =
    inherit TheoryAttribute()
    do
        if not (OperatingSystem.IsWindows()) then this.Skip <- "Windows Job experiment requires Windows"
        elif Environment.GetEnvironmentVariable("GH164_WINDOWS_JOB_EXPERIMENT") <> "1" then
            this.Skip <- "Windows Job experiment runs only when GH164_WINDOWS_JOB_EXPERIMENT=1"

// GH-164 AC-9: record Job descendants and an out-of-Job control after the parent is killed.
// The experiment records observations; the only asserted outcomes are fixture validity, barrier refusal and cleanup.
type WindowsJobParentDeathExperiment(output: Xunit.Abstractions.ITestOutputHelper) =
    [<WindowsJobExperimentTheory>]
    [<InlineData(true, false)>]
    [<InlineData(true, true)>]
    [<InlineData(false, false)>]
    member _.``windows job parent death with an out of job control`` (killOnClose: bool, observerHandle: bool) =
        let probe = Assembly.Load("MeasurementHost").GetType("MeasurementHost.PlatformProbe")
        Assert.True(not (isNull (probe.GetMethod("RunJobParent"))), "Windows Job parent probe is missing")
        let root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory(root) |> ignore
        let jobName = "Local\\gh164-job-" + Guid.NewGuid().ToString("N")
        let script = Path.Combine(root, "parent.fsx")
        File.WriteAllText(script, String.concat "\n" [
            sprintf "#r %A" (probe.Assembly.Location.Replace("\\", "/"))
            "let t = System.Reflection.Assembly.Load(\"MeasurementHost\").GetType(\"MeasurementHost.PlatformProbe\")"
            sprintf "t.GetMethod(\"RunJobParent\").Invoke(null, [| box %A; box %b |]) |> ignore" jobName killOnClose ])
        // `dotnet fsi` runs the script in a child of the muxer; killing the muxer would not kill the probe parent.
        // The probe parent therefore runs fsi.dll directly and reports its own process id.
        let runtimeDirectory = Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory()
        let dotnetRoot = Path.GetFullPath(Path.Combine(runtimeDirectory, "..", "..", ".."))
        let executable = Path.Combine(dotnetRoot, "dotnet.exe")
        let versionInfo = Diagnostics.ProcessStartInfo(executable)
        versionInfo.ArgumentList.Add("--version")
        versionInfo.UseShellExecute <- false
        versionInfo.RedirectStandardOutput <- true
        let sdkVersion =
            use versionProcess = Diagnostics.Process.Start(versionInfo)
            let text = versionProcess.StandardOutput.ReadToEnd().Trim()
            Assert.True(versionProcess.WaitForExit(30000), "SDK version query timed out")
            text
        let fsi = Path.Combine(dotnetRoot, "sdk", sdkVersion, "FSharp", "fsi.dll")
        Assert.True(File.Exists(fsi), "fsi.dll of the selected SDK is missing")
        let info = Diagnostics.ProcessStartInfo(executable)
        for argument in [ "exec"; fsi; "--exec"; script ] do info.ArgumentList.Add(argument)
        info.UseShellExecute <- false
        info.RedirectStandardOutput <- true
        info.RedirectStandardError <- true
        let store = FakeStore(genesis)
        // PING images that existed before the run are not attributed to this experiment.
        let pingBefore = Diagnostics.Process.GetProcessesByName("PING") |> Array.map (fun p -> using p (fun p -> p.Id)) |> Set.ofArray
        let mutable parentProcess: Diagnostics.Process option = None
        let started = attemptStart store "plan-a" "token-a" NoCrash (fun () -> parentProcess <- Some (Diagnostics.Process.Start(info)))
        Assert.True(parentProcess.IsSome, "parent was not started")
        use parent = Option.get parentProcess
        let stderr = parent.StandardError.ReadToEndAsync()
        let observed = ResizeArray<string * Microsoft.Win32.SafeHandles.SafeProcessHandle>()
        let mutable control: Microsoft.Win32.SafeHandles.SafeProcessHandle option = None
        let mutable job: Microsoft.Win32.SafeHandles.SafeFileHandle option = None
        let openProcess pid =
            let handle = JobObserver.OpenProcess(0x00101001u, false, pid)
            if handle.IsInvalid then raise (ComponentModel.Win32Exception(Runtime.InteropServices.Marshal.GetLastPInvokeError()))
            handle
        try
            Assert.True(started, "barrier did not accept the first start")
            let line = parent.StandardOutput.ReadLineAsync()
            Assert.True(line.Wait(TimeSpan.FromSeconds(60.0)), "parent did not report its Job fixture")
            if isNull line.Result then
                Assert.True(stderr.Wait(TimeSpan.FromSeconds(5.0)), "parent stderr did not close")
                failwithf "parent failed: %s" stderr.Result
            let fields =
                line.Result.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                |> Array.choose (fun part -> match part.Split('=', 2) with [| key; value |] -> Some (key, value) | _ -> None)
                |> Map.ofArray
            Assert.Equal(string parent.Id, fields["parent"])
            for entry in fields["jobPids"].Split(',') do
                match entry.Split(':', 2) with
                | [| pid; name |] -> observed.Add((name, openProcess (Int32.Parse pid)))
                | _ -> failwithf "malformed job process entry: %s" entry
            control <- Some (openProcess (Int32.Parse fields["control"]))
            if observerHandle then
                let handle = JobObserver.OpenJobObjectW(0x0000000Cu, false, jobName)
                if handle.IsInvalid then raise (ComponentModel.Win32Exception(Runtime.InteropServices.Marshal.GetLastPInvokeError()))
                job <- Some handle
            output.WriteLine("scenario killOnClose={0} observerHandle={1} parentInJob={2} controlInAnyJob={3} jobProcesses={4}", killOnClose, observerHandle, fields["ambientInJob"], fields["controlInAnyJob"], String.Join(",", observed |> Seq.map fst))
            // Every observed process must still be running when the parent is killed; otherwise an
            // exit seen afterwards could have happened before the parent died.
            for name, handle in observed do
                Assert.True(JobObserver.WaitForSingleObject(handle, 0u) = 0x102u, sprintf "job %s ended before the parent was killed" name)
            Assert.True(JobObserver.WaitForSingleObject(Option.get control, 0u) = 0x102u, "control ended before the parent was killed")
            parent.Kill(false)
            Assert.True(parent.WaitForExit(30000), "parent did not exit after TerminateProcess")
            let clock = Diagnostics.Stopwatch.StartNew()
            let windowMs = 5000L
            for name, handle in observed do
                match JobObserver.exitWithin handle clock windowMs with
                | Some ms -> output.WriteLine("after parent exit: job {0} exited at {1} ms", name, ms)
                | None -> output.WriteLine("after parent exit: job {0} alive at {1} ms", name, windowMs)
            match JobObserver.exitWithin (Option.get control) clock windowMs with
            | Some ms -> output.WriteLine("after parent exit: control exited at {0} ms", ms)
            | None -> output.WriteLine("after parent exit: control alive at {0} ms", windowMs)
            let mutable unexpectedStarts = 0
            for _ in 1..2 do
                Assert.False(attemptStart store "plan-a" "retry-a" NoCrash (fun () -> unexpectedStarts <- unexpectedStarts + 1))
                Assert.False(attemptStart store "plan-b" "retry-b" NoCrash (fun () -> unexpectedStarts <- unexpectedStarts + 1))
            Assert.Equal(0, unexpectedStarts)
            output.WriteLine("barrier: 4 new starts refused while token-a stays active")
            match job with
            | Some handle ->
                handle.Dispose()
                job <- None
                let closed = Diagnostics.Stopwatch.StartNew()
                for name, process in observed do
                    match JobObserver.exitWithin process closed windowMs with
                    | Some ms -> output.WriteLine("after observer handle close: job {0} exited at {1} ms", name, ms)
                    | None -> output.WriteLine("after observer handle close: job {0} alive at {1} ms", name, windowMs)
                match JobObserver.exitWithin (Option.get control) closed windowMs with
                | Some ms -> output.WriteLine("after observer handle close: control exited at {0} ms", ms)
                | None -> output.WriteLine("after observer handle close: control alive at {0} ms", windowMs)
            | None -> ()
        finally
            try
                if not parent.HasExited then parent.Kill(true)
                Assert.True(parent.WaitForExit(5000), "parent cleanup timed out")
            finally
                try
                    job |> Option.iter (fun handle -> JobObserver.TerminateJobObject(handle, 1u) |> ignore; handle.Dispose())
                    let stopped = [ for _, handle in observed -> JobObserver.stop handle ] @ (control |> Option.map JobObserver.stop |> Option.toList)
                    Assert.True(List.forall id stopped, "observed process cleanup timed out")
                    // Unobserved job members are not cleaned up above; a new PING left behind is a leak.
                    let leftover () =
                        Diagnostics.Process.GetProcessesByName("PING")
                        |> Array.map (fun p -> using p (fun p -> p.Id))
                        |> Array.filter (fun pid -> not (pingBefore.Contains pid))
                    let deadline = Diagnostics.Stopwatch.StartNew()
                    while leftover().Length > 0 && deadline.ElapsedMilliseconds < 5000L do Threading.Thread.Sleep(100)
                    Assert.True(leftover().Length = 0, "a PING process started during the experiment is still running")
                    output.WriteLine("leftover check: no new PING process remains")
                finally
                    for _, handle in observed do handle.Dispose()
                    control |> Option.iter (fun handle -> handle.Dispose())
                    Directory.Delete(root, true)

// GH-164 AC-9: a forged genesis must not be accepted merely because the tail is re-anchored.
[<Fact>]
let ``rewritten initial record is rejected despite a matching tail`` () =
    let forgedGenesis = { genesis with Event = Genesis(Barrier, "other-host", "install") }
    let started = append forgedGenesis (active "token-a")
    let resolved = append started (Resolved("token-a", IsolationEnded))
    Assert.Equal(None, inspect (anchor resolved) [forgedGenesis; started; resolved])

// GH-164 AC-9: both the baseline position and chain kind are part of the fixture contract.
[<Fact>]
let ``wrong initial baseline and wrong chain kind are rejected`` () =
    let incorrectBaseline = { (Option.get (anchor genesis)) with InitialSequence = 1L }
    Assert.Equal(None, inspect (Some incorrectBaseline) [genesis])
    let incorrectHash = { (Option.get (anchor genesis)) with InitialHash = String('0', 64) }
    Assert.Equal(None, inspect (Some incorrectHash) [genesis])
    let wrongKind = { genesis with Event = Genesis(Registry, "host", "install") }
    let matchedWrongKind = Some { InitialSequence = 0L; InitialHash = recordHash wrongKind; Sequence = 0L; Hash = recordHash wrongKind; Pending = false }
    Assert.Equal(None, inspect matchedWrongKind [wrongKind])

// GH-164 AC-9: failing publication must stop before anchor update or child start.
[<Fact>]
let ``failed publish calls never start a child`` () =
    for fault in [ Reject; Uncertain ] do
        let store = FakeStore(genesis)
        store.SetPublishFault(fault)
        let mutable starts = 0
        let start () = starts <- starts + 1
        Assert.False(attemptStart store "plan-a" "token-a" NoCrash start)
        Assert.Equal(1, store.PublishCalls)
        Assert.Equal(0, store.CommitCalls)
        Assert.Equal(1, store.AnchorReads)
        Assert.Equal(0, starts)
        if fault = Uncertain then
            store.SetPublishFault(NoFault)
            for _ in 1..2 do
                Assert.False(attemptStart store "plan-a" "retry-a" NoCrash start)
                Assert.False(attemptStart store "plan-b" "retry-b" NoCrash start)
            Assert.Equal(0, starts)

// GH-164 AC-9: failing anchor update must stop before reinspection or child start.
[<Fact>]
let ``failed anchor calls never start a child`` () =
    for fault in [ Reject; Uncertain ] do
        let store = FakeStore(genesis)
        store.SetCommitFault(fault)
        let mutable starts = 0
        let start () = starts <- starts + 1
        Assert.False(attemptStart store "plan-a" "token-a" NoCrash start)
        Assert.Equal(1, store.PublishCalls)
        Assert.Equal(1, store.CommitCalls)
        Assert.Equal(1, store.AnchorReads)
        Assert.Equal(0, starts)
        store.SetCommitFault(NoFault)
        for _ in 1..2 do
            Assert.False(attemptStart store "plan-a" "retry-a" NoCrash start)
            Assert.False(attemptStart store "plan-b" "retry-b" NoCrash start)
        Assert.Equal(0, starts)

// GH-164 AC-9: initial chains have their own test-only protocol.
[<Fact>]
let ``initial chain fixture exists`` () =
    let fixture = Assembly.Load("MeasurementHost").GetType("MeasurementHost.InitialChain")
    Assert.NotNull(fixture)
