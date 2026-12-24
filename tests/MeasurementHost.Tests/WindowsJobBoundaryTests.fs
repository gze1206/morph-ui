module MeasurementHost.WindowsJobBoundaryTests

open System
open System.IO
open System.Runtime.InteropServices
open Microsoft.Win32.SafeHandles
open Xunit
open MeasurementHost.CollectionAdapter

// GH-164 AC-9: the real boundary is separate from the refusing default.
[<Fact>]
let ``windows job boundary is available without activating the default`` () =
    let boundaryType = typeof<IIsolationBoundary>.Assembly.GetType("MeasurementHost.WindowsJobBoundary+Boundary")
    Assert.NotNull(boundaryType)
    let boundary = Activator.CreateInstance(boundaryType) :?> IIsolationBoundary
    Assert.Equal(RunnerOnlyKillOnClose, boundary.JobHandle)
    if OperatingSystem.IsWindows() then
        let executable = Path.Combine(Environment.SystemDirectory, "cmd.exe")
        let spec = { Executable = executable; Arguments = ["/d"; "/c"; "echo isolation-ok"]; WorkingDirectory = Environment.SystemDirectory; Environment = [] }
        match boundary.Launch spec with
        | Started child ->
            try
                use output = new StreamReader(child.Stdout)
                Assert.True(child.WaitForExit(10000))
                Assert.Equal("isolation-ok", output.ReadToEnd().Trim())
                Assert.Equal(Confirmed, child.TerminateScope())
            finally child.ReleaseScope()
        | result -> failwithf "Expected a Job-isolated child, got %A" result
    Assert.Equal(UnspecifiedJobHandle, (defaultBoundary ()).JobHandle)

[<Struct; StructLayout(LayoutKind.Sequential)>]
type SecurityAttributes =
    val mutable Length: int
    val mutable Descriptor: nativeint
    val mutable Inherit: int

[<DllImport("kernel32.dll", SetLastError = true)>]
extern bool private CreatePipe(nativeint& read, nativeint& write, SecurityAttributes& attributes, int size)

[<DllImport("kernel32.dll", EntryPoint = "IsProcessInJob", SetLastError = true)>]
extern bool private IsInSpecificJob(nativeint processHandle, SafeFileHandle job, bool& inside)

[<DllImport("kernel32.dll", EntryPoint = "QueryInformationJobObject", SetLastError = true)>]
extern bool private QueryJob(SafeFileHandle job, int infoClass, nativeint buffer, int length, nativeint returned)

[<DllImport("kernel32.dll", EntryPoint = "TerminateJobObject", SetLastError = true)>]
extern bool private TerminateJobForCleanup(SafeFileHandle job, uint32 exitCode)

let private jobProcessIds (job: SafeFileHandle) =
    let size = 8 + 64 * IntPtr.Size
    let buffer = Marshal.AllocHGlobal(size)
    try
        Assert.True(QueryJob(job, 3, buffer, size, 0n), "Job process query failed")
        let count = Marshal.ReadInt32(buffer, 4)
        Assert.InRange(count, 0, 64)
        [| for index in 0 .. count - 1 -> int (Marshal.ReadIntPtr(buffer, 8 + index * IntPtr.Size)) |]
    finally Marshal.FreeHGlobal(buffer)

// GH-164 AC-9: an unrelated inheritable handle must not enter the child.
[<Fact>]
let ``windows job boundary excludes unrelated inheritable handles`` () =
    if OperatingSystem.IsWindows() then
        let mutable attrs = SecurityAttributes()
        attrs.Length <- Marshal.SizeOf<SecurityAttributes>()
        attrs.Inherit <- 1
        let mutable readHandle = 0n
        let mutable writeHandle = 0n
        Assert.True(CreatePipe(&readHandle, &writeHandle, &attrs, 0))
        use reader = new FileStream(new SafeFileHandle(readHandle, true), FileAccess.Read)
        use writer = new SafeFileHandle(writeHandle, true)
        let boundary = MeasurementHost.WindowsJobBoundary.Boundary() :> IIsolationBoundary
        let spec = { Executable = Path.Combine(Environment.SystemDirectory, "cmd.exe"); Arguments = ["/d"; "/c"; "ping -n 5 127.0.0.1 >nul"]; WorkingDirectory = Environment.SystemDirectory; Environment = ["SystemRoot", Environment.GetEnvironmentVariable("SystemRoot")] }
        match boundary.Launch spec with
        | Started child ->
            try
                writer.Dispose()
                let pending = reader.ReadAsync(Array.zeroCreate<byte> 1, 0, 1)
                Assert.True(pending.Wait(2000), "unrelated pipe write handle was inherited")
                Assert.Equal(0, pending.Result)
            finally
                child.TerminateScope() |> ignore
                child.ReleaseScope()
        | result -> failwithf "Expected an isolated child, got %A" result

// GH-164 AC-9: the child's environment is the supplied list, not an inherited environment.
[<Fact>]
let ``windows job boundary passes only supplied environment`` () =
    if OperatingSystem.IsWindows() then
        let prior = Environment.GetEnvironmentVariable("GH164_SECRET_TEST")
        Environment.SetEnvironmentVariable("GH164_SECRET_TEST", "must-not-pass")
        try
            let boundary = MeasurementHost.WindowsJobBoundary.Boundary() :> IIsolationBoundary
            let spec = { Executable = Path.Combine(Environment.SystemDirectory, "cmd.exe"); Arguments = ["/d"; "/c"; "set GH164_"]; WorkingDirectory = Environment.SystemDirectory; Environment = ["GH164_ALLOWED", "only-this"] }
            match boundary.Launch spec with
            | Started child ->
                try
                    use reader = new StreamReader(child.Stdout)
                    Assert.True(child.WaitForExit(10000))
                    let output = reader.ReadToEnd()
                    Assert.Contains("GH164_ALLOWED=only-this", output)
                    Assert.DoesNotContain("GH164_SECRET_TEST", output)
                    Assert.Equal(Confirmed, child.TerminateScope())
                finally child.ReleaseScope()
            | result -> failwithf "Expected an isolated child, got %A" result
        finally Environment.SetEnvironmentVariable("GH164_SECRET_TEST", prior)

// GH-164 AC-9: a child created outside the intended job is killed before returning failure.
[<Fact>]
let ``windows job assignment failure terminates suspended child`` () =
    if OperatingSystem.IsWindows() then
        let mutable pid = 0
        let executable = Path.Combine(Environment.SystemDirectory, "cmd.exe")
        try
            let observer = Action<int>(fun value -> pid <- value)
            Assert.ThrowsAny<Exception>(fun () ->
                MeasurementHost.WindowsJobNative.JobChild.StartWithoutJobForTest(executable, [| "/d"; "/c"; "ping -n 30 127.0.0.1 >nul" |], Environment.SystemDirectory, [||], observer) |> ignore) |> ignore
            Assert.True(pid > 0)
            let stillRunning =
                try
                    use child = Diagnostics.Process.GetProcessById(pid)
                    not (child.WaitForExit(1000))
                with :? ArgumentException -> false
            Assert.False(stillRunning, "unassigned suspended child remains alive")
        finally
            if pid > 0 then
                try
                    use child = Diagnostics.Process.GetProcessById(pid)
                    if not child.HasExited then child.Kill(true); child.WaitForExit(10000) |> ignore
                with :? ArgumentException -> ()

// GH-164 AC-9: failed termination or wait keeps the process available for later recovery.
[<Theory>]
[<InlineData(true, false, false)>]
[<InlineData(false, true, false)>]
[<InlineData(false, false, true)>]
let ``windows job launch retains unconfirmed child for recovery`` (failTerminate: bool) (failWait: bool) (failScope: bool) =
    if OperatingSystem.IsWindows() then
        let mutable pid = 0
        let executable = Path.Combine(Environment.SystemDirectory, "cmd.exe")
        try
            let observer = Action<int>(fun value -> pid <- value)
            Assert.ThrowsAny<Exception>(fun () ->
                MeasurementHost.WindowsJobNative.JobChild.StartWithCleanupFailureForTest(executable, [| "/d"; "/c"; "ping -n 30 127.0.0.1 >nul" |], Environment.SystemDirectory, [||], observer, failTerminate, failWait, failScope) |> ignore) |> ignore
            Assert.True(pid > 0)
            Assert.Contains(pid, MeasurementHost.WindowsJobNative.JobChild.PendingProcessIds())
            let mutable unexpected: MeasurementHost.WindowsJobNative.JobChild option = None
            try
                Assert.Throws<InvalidOperationException>(Action(fun () ->
                    let started = MeasurementHost.WindowsJobNative.JobChild.Start(executable, [||], Environment.SystemDirectory, [||])
                    unexpected <- Some started)) |> ignore
            finally unexpected |> Option.iter (fun child -> child.TerminateScope() |> ignore; child.ReleaseScope())
            let timer = Diagnostics.Stopwatch.StartNew()
            let mutable recovered = false
            while not recovered && timer.ElapsedMilliseconds < 10000L do
                recovered <- MeasurementHost.WindowsJobNative.JobChild.RetryPendingCleanup(pid)
                if not recovered then Threading.Thread.Sleep(20)
            Assert.True(recovered)
            Assert.DoesNotContain(pid, MeasurementHost.WindowsJobNative.JobChild.PendingProcessIds())
            let alive =
                try
                    use child = Diagnostics.Process.GetProcessById(pid)
                    not (child.WaitForExit(10000))
                with :? ArgumentException -> false
            Assert.False(alive)
        finally
            if pid > 0 then
                try
                    use child = Diagnostics.Process.GetProcessById(pid)
                    if not child.HasExited then child.Kill(true); child.WaitForExit(10000) |> ignore
                with :? ArgumentException -> ()

// GH-164 AC-9: an assigned Job with a live descendant retains its handles until cleanup is confirmed.
[<Theory>]
[<InlineData(true, true, true, false)>]
[<InlineData(false, true, true, false)>]
[<InlineData(false, false, false, true)>]
let ``windows job assigned descendants remain recoverable after cleanup failure`` (failJob: bool) (failTerminate: bool) (failWait: bool) (failScope: bool) =
    if OperatingSystem.IsWindows() then
        let mutable pid = 0
        let mutable observed = false
        let mutable job: SafeFileHandle option = None
        let mutable root: Diagnostics.Process option = None
        let mutable descendant: Diagnostics.Process option = None
        let executable = Path.Combine(Environment.SystemDirectory, "cmd.exe")
        let environment = [| Collections.Generic.KeyValuePair("SystemRoot", Environment.GetEnvironmentVariable("SystemRoot")); Collections.Generic.KeyValuePair("PATH", Environment.SystemDirectory) |]
        let stop (item: Diagnostics.Process option) =
            item |> Option.iter (fun p ->
                try
                    if not p.HasExited then p.Kill(true)
                    p.WaitForExit(10000) |> ignore
                with :? InvalidOperationException -> ())
        try
            let afterResume = Action<int, SafeFileHandle>(fun value handle ->
                pid <- value
                job <- Some handle
                root <- Some (Diagnostics.Process.GetProcessById(value))
                let mutable inside = false
                Assert.True(IsInSpecificJob(root.Value.Handle, handle, &inside))
                Assert.True(inside, "root was not assigned to the target Job")
                let timer = Diagnostics.Stopwatch.StartNew()
                while descendant.IsNone && timer.ElapsedMilliseconds < 10000L do
                    for candidateId in jobProcessIds handle do
                        if candidateId <> value then
                            try
                                let candidate = Diagnostics.Process.GetProcessById(candidateId)
                                if descendant.IsNone && String.Equals(candidate.ProcessName, "PING", StringComparison.OrdinalIgnoreCase) && not candidate.HasExited then
                                    let mutable inJob = false
                                    if IsInSpecificJob(candidate.Handle, handle, &inJob) && inJob then descendant <- Some candidate
                                    else candidate.Dispose()
                                else candidate.Dispose()
                            with :? ArgumentException -> ()
                    if descendant.IsNone then Threading.Thread.Sleep(20)
                Assert.True(descendant.IsSome, "live PING descendant was not found in the Job")
                observed <- true
                raise (InvalidOperationException("injected after Job assignment")))
            Assert.ThrowsAny<Exception>(fun () ->
                MeasurementHost.WindowsJobNative.JobChild.StartWithAssignedFailureForTest(executable, [| "/d"; "/c"; "ping -n 600 127.0.0.1 >nul" |], Environment.SystemDirectory, environment, afterResume, failJob, failTerminate, failWait, failScope) |> ignore) |> ignore
            Assert.True(observed, "assigned Job and live descendant were not observed")
            Assert.Contains(pid, MeasurementHost.WindowsJobNative.JobChild.PendingProcessIds())
            Assert.False(job.Value.IsClosed, "unconfirmed Job handle was closed")
            Assert.False(MeasurementHost.WindowsJobNative.JobChild.RetryPendingCleanupForTest(pid, failJob, failTerminate, failWait, failScope), "unconfirmed retry released assigned Job")
            Assert.Contains(pid, MeasurementHost.WindowsJobNative.JobChild.PendingProcessIds())
            Assert.False(job.Value.IsClosed, "unconfirmed retry closed the Job handle")
            if failJob then
                Assert.False(root.Value.HasExited, "assigned root exited before recovery")
                Assert.False(descendant.Value.HasExited, "assigned descendant exited before recovery")
                Assert.Contains(descendant.Value.Id, jobProcessIds job.Value)
            elif failTerminate && failWait then
                Assert.True(root.Value.WaitForExit(5000), "assigned Job termination did not end root")
                Assert.True(descendant.Value.WaitForExit(5000), "assigned Job termination did not end descendant")
            let timer = Diagnostics.Stopwatch.StartNew()
            let mutable recovered = false
            while not recovered && timer.ElapsedMilliseconds < 10000L do
                recovered <- MeasurementHost.WindowsJobNative.JobChild.RetryPendingCleanup(pid)
                if not recovered then Threading.Thread.Sleep(20)
            Assert.True(recovered, "assigned Job cleanup did not complete")
            Assert.DoesNotContain(pid, MeasurementHost.WindowsJobNative.JobChild.PendingProcessIds())
            Assert.True(job.Value.IsClosed, "confirmed Job handle was not released")
            Assert.True(root.Value.WaitForExit(10000))
            Assert.True(descendant.Value.WaitForExit(10000))
        finally
            job |> Option.iter (fun handle -> if not handle.IsClosed then TerminateJobForCleanup(handle, 1u) |> ignore)
            stop root
            stop descendant
            if pid > 0 then
                let timer = Diagnostics.Stopwatch.StartNew()
                while Array.contains pid (MeasurementHost.WindowsJobNative.JobChild.PendingProcessIds()) && timer.ElapsedMilliseconds < 10000L do
                    MeasurementHost.WindowsJobNative.JobChild.RetryPendingCleanup(pid) |> ignore
                    Threading.Thread.Sleep(20)
            root |> Option.iter (fun p -> p.Dispose())
            descendant |> Option.iter (fun p -> p.Dispose())

// GH-164 AC-9: an inheritable Job handle is refused before a process is started.
[<Fact>]
let ``windows job boundary refuses inheritable job handle`` () =
    if OperatingSystem.IsWindows() then
        let mutable pid = 0
        let mutable launched: MeasurementHost.WindowsJobNative.JobChild option = None
        let observer = Action<int>(fun value -> pid <- value)
        try
            Assert.ThrowsAny<Exception>(fun () ->
                let child = MeasurementHost.WindowsJobNative.JobChild.StartWithInheritableJobForTest(Path.Combine(Environment.SystemDirectory, "cmd.exe"), [| "/d"; "/c"; "ping -n 5 127.0.0.1 >nul" |], Environment.SystemDirectory, [||], observer)
                launched <- Some child) |> ignore
            Assert.Equal(0, pid)
        finally
            launched |> Option.iter (fun child -> child.TerminateScope() |> ignore; child.ReleaseScope())

// GH-164 AC-9: only a successful empty-scope query can confirm cleanup.
[<Fact>]
let ``windows job cleanup requires successful empty scope query`` () =
    let query value = Func<Nullable<uint32>>(fun () -> value)
    Assert.False(MeasurementHost.WindowsJobNative.JobChild.ConfirmEmpty(query (Nullable()), 0))
    Assert.False(MeasurementHost.WindowsJobNative.JobChild.ConfirmEmpty(query (Nullable(1u)), 0))
    Assert.True(MeasurementHost.WindowsJobNative.JobChild.ConfirmEmpty(query (Nullable(0u)), 0))

// GH-164 AC-9: the same scope cannot be released twice.
[<Fact>]
let ``windows job scope is released only once`` () =
    if OperatingSystem.IsWindows() then
        let boundary = MeasurementHost.WindowsJobBoundary.Boundary() :> IIsolationBoundary
        let spec = { Executable = Path.Combine(Environment.SystemDirectory, "cmd.exe"); Arguments = ["/d"; "/c"; "exit 0"]; WorkingDirectory = Environment.SystemDirectory; Environment = [] }
        match boundary.Launch spec with
        | Started child ->
            Assert.True(child.WaitForExit(10000))
            Assert.Equal(Confirmed, child.TerminateScope())
            child.ReleaseScope()
            Assert.ThrowsAny<Exception>(fun () -> child.ReleaseScope()) |> ignore
        | result -> failwithf "Expected an isolated child, got %A" result

// GH-164 AC-9: explicit all selects the opt-in mutation, while the default omits it.
[<Fact>]
let ``windows job mutation selection includes opt in for explicit all`` () =
    if OperatingSystem.IsWindows() then
        let repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."))
        let script = Path.Combine(repo, "tests", "MeasurementHost.Tests", "auto-init-mutations.ps1")
        let list args =
            let info = Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"), UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true)
            for arg in ["-NoProfile"; "-File"; script; "-ListJobMutations"] @ args do info.ArgumentList.Add(arg)
            use proc = Diagnostics.Process.Start(info)
            let output = proc.StandardOutput.ReadToEnd()
            let error = proc.StandardError.ReadToEnd()
            Assert.True(proc.WaitForExit(30000))
            Assert.True(proc.ExitCode = 0, error)
            output.Split([| '\r'; '\n' |], StringSplitOptions.RemoveEmptyEntries) |> Set.ofArray
        let normal = list []
        let all = list ["-OnlyJobMutation"; "all"]
        Assert.DoesNotContain("job-duplicate-observation", normal)
        Assert.Contains("job-duplicate-observation", all)
        Assert.True(Set.isSubset normal all)

// GH-164 AC-9: repeated completed real children close their pipe handles without waiting for GC.
[<Fact>]
let ``windows job repeated collection closes completed pipe handles`` () =
    if OperatingSystem.IsWindows() then
        let actual = MeasurementHost.WindowsJobBoundary.Boundary() :> IIsolationBoundary
        let observed = ResizeArray<SafeFileHandle * SafeFileHandle>()
        let childSpec = { Executable = Path.Combine(Environment.SystemDirectory, "cmd.exe"); Arguments = ["/d"; "/c"; "echo ok"]; WorkingDirectory = Environment.SystemDirectory; Environment = [] }
        let boundary =
            { new IIsolationBoundary with
                member _.Method = WindowsJob
                member _.JobHandle = RunnerOnlyKillOnClose
                member _.Launch _ =
                    match actual.Launch childSpec with
                    | Started child ->
                        let stdout = (child.Stdout :?> FileStream).SafeFileHandle
                        let stderr = (child.Stderr :?> FileStream).SafeFileHandle
                        observed.Add(stdout, stderr)
                        Started child
                    | other -> other }
        let root name = Path.Combine(Path.GetTempPath(), name)
        let request = { Node = root "node"; Collector = root "collector"; Browser = root "browser"; Playwright = root "playwright"; Workload = "wrappers"; Warmup = 0; WorkingDirectory = Path.GetTempPath(); TimeoutMs = 10000 }
        for _ in 1 .. 5 do
            let result = collectWith 5000 boundary (fun _ -> null) request ["pass-on"; "manual-optimized"; "pass-off"]
            match result with
            | Ok outcomes -> Assert.True(outcomes |> List.forall (fun item -> item.TreeCleanup = "confirmed"))
            | Error error -> failwithf "collection failed: %A" error
        Assert.Equal(15, observed.Count)
        for stdout, stderr in observed do
            Assert.True(stdout.IsClosed)
            Assert.True(stderr.IsClosed)

[<AttributeUsage(AttributeTargets.Method)>]
type JobDuplicationExperimentAttribute() as this =
    inherit FactAttribute()
    do
        if not (OperatingSystem.IsWindows()) || Environment.GetEnvironmentVariable("GH164_JOB_DUPLICATION_DECISION") <> "1" || not (String.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI"))) then
            this.Skip <- "Explicit non-CI Job handle duplication experiment only"

// GH-164 AC-9: record the accepted risk that a same-account child can duplicate the Job handle.
[<JobDuplicationExperiment>]
let ``windows job child can duplicate owner job handle`` () =
    if OperatingSystem.IsWindows() then
        let directory = Path.Combine(Path.GetTempPath(), "gh164-job-dup-" + Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory(directory) |> ignore
        let signal = Path.Combine(directory, "signal.txt")
        let source = """
using System;
using System.Runtime.InteropServices;
public static class DuplicateProbe {
 [DllImport("kernel32.dll", SetLastError=true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
 [DllImport("kernel32.dll", SetLastError=true)] static extern IntPtr GetCurrentProcess();
 [DllImport("kernel32.dll", SetLastError=true)] static extern bool DuplicateHandle(IntPtr source, IntPtr value, IntPtr target, out IntPtr copy, uint access, bool inherit, uint options);
 [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
 public static bool Run(int pid, long value) { IntPtr owner=OpenProcess(0x40,false,pid); if (owner==IntPtr.Zero) return false; IntPtr copy; bool ok=DuplicateHandle(owner,new IntPtr(value),GetCurrentProcess(),out copy,0,false,2); if(ok) CloseHandle(copy); CloseHandle(owner); return ok; }
}
"""
        let script = "Add-Type -TypeDefinition @'\n" + source + "\n'@; while (-not (Test-Path -LiteralPath $env:GH164_SIGNAL)) { Start-Sleep -Milliseconds 20 }; $v=([IO.File]::ReadAllText($env:GH164_SIGNAL)).Split(' '); [Console]::WriteLine($(if ([DuplicateProbe]::Run([int]$v[0],[long]$v[1])) {'DUPLICATED'} else {'DENIED'}))"
        let encoded = Convert.ToBase64String(Text.Encoding.Unicode.GetBytes(script))
        let env = Array.append [| for name in ["SystemRoot"; "TEMP"; "TMP"] do let value = Environment.GetEnvironmentVariable(name) in if not (isNull value) then Collections.Generic.KeyValuePair(name, value) |] [| Collections.Generic.KeyValuePair("GH164_SIGNAL", signal) |]
        let executable = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")
        try
            let child = MeasurementHost.WindowsJobNative.JobChild.Start(executable, [| "-NoProfile"; "-NonInteractive"; "-EncodedCommand"; encoded |], Environment.SystemDirectory, env)
            try
                File.WriteAllText(signal, sprintf "%d %d" Environment.ProcessId (child.JobHandleForTest.ToInt64()))
                Assert.True(child.WaitForExit(60000))
                use output = new StreamReader(child.Stdout)
                use error = new StreamReader(child.Stderr)
                let stdout, stderr = output.ReadToEnd(), error.ReadToEnd()
                Assert.True(stdout.Contains("DUPLICATED"), sprintf "Job handle duplication did not occur: %s %s" stdout stderr)
            finally
                child.TerminateScope() |> ignore
                child.ReleaseScope()
        finally Directory.Delete(directory, true)

[<AttributeUsage(AttributeTargets.Method)>]
type WindowsJobBoundaryExperimentAttribute() as this =
    inherit FactAttribute()
    do
        if not (OperatingSystem.IsWindows()) || Environment.GetEnvironmentVariable("GH164_WINDOWS_JOB_BOUNDARY_EXPERIMENT") <> "1" || not (String.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI"))) then
            this.Skip <- "Explicit non-CI Windows Job boundary experiment only"

[<DllImport("kernel32.dll")>]
extern nativeint private GetCurrentProcess()
[<DllImport("kernel32.dll", SetLastError = true)>]
extern bool private IsProcessInJob(nativeint processHandle, nativeint job, bool& inside)

// GH-164 AC-9: a real boundary's only Job holder is killed while child and descendant are alive.
[<WindowsJobBoundaryExperiment>]
let ``windows job boundary ends descendants when its owner is killed`` () =
    let mutable inside = true
    Assert.True(IsProcessInJob(GetCurrentProcess(), 0n, &inside))
    Assert.False(inside, "experiment observer must be outside every Job")
    let root = Path.Combine(Path.GetTempPath(), "gh164-job-boundary-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    let mutable parent: Diagnostics.Process option = None
    let mutable child: Diagnostics.Process option = None
    let mutable descendant: Diagnostics.Process option = None
    let stop (item: Diagnostics.Process option) =
        item |> Option.iter (fun p ->
            try if not p.HasExited then p.Kill(true); p.WaitForExit(10000) |> ignore
            with :? InvalidOperationException -> ())
    try
        let powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")
        let script = "$i=New-Object System.Diagnostics.ProcessStartInfo; $i.FileName=[IO.Path]::Combine($env:SystemRoot,'System32','PING.EXE'); $i.Arguments='-n 600 127.0.0.1'; $i.UseShellExecute=$false; $i.RedirectStandardOutput=$true; $i.RedirectStandardError=$true; $p=[Diagnostics.Process]::Start($i); [Console]::WriteLine('READY '+$PID+' '+$p.Id); [Console]::Out.Flush(); Start-Sleep -Seconds 600"
        let encoded = Convert.ToBase64String(Text.Encoding.Unicode.GetBytes(script))
        let fsiScript = Path.Combine(root, "parent.fsx")
        let host = typeof<MeasurementHost.WindowsJobBoundary.Boundary>.Assembly.Location
        let native = typeof<MeasurementHost.WindowsJobNative.JobChild>.Assembly.Location
        let literal (value: string) = "@\"" + value.Replace("\"", "\"\"") + "\""
        let fsi = String.concat "\n" [
            sprintf "#r %s" (literal native)
            sprintf "#r %s" (literal host)
            "open System"
            "open System.IO"
            "open MeasurementHost.CollectionAdapter"
            "let b = MeasurementHost.WindowsJobBoundary.Boundary() :> IIsolationBoundary"
            sprintf "let spec = { Executable = %s; Arguments = [\"-NoProfile\"; \"-NonInteractive\"; \"-EncodedCommand\"; %s]; WorkingDirectory = %s; Environment = [\"SystemRoot\", %s] }" (literal powershell) (literal encoded) (literal Environment.SystemDirectory) (literal (Environment.GetEnvironmentVariable("SystemRoot")))
            "match b.Launch spec with"
            "| Started child ->"
            "    let reader = new StreamReader(child.Stdout)"
            "    let line = reader.ReadLineAsync()"
            "    if not (line.Wait(60000)) || isNull line.Result then failwith \"child did not report\""
            "    Console.WriteLine(line.Result); Console.Out.Flush()"
            "    Threading.Thread.Sleep(Threading.Timeout.Infinite)"
            "    GC.KeepAlive(child)"
            "| other -> failwithf \"boundary launch failed: %A\" other" ]
        File.WriteAllText(fsiScript, fsi)
        let runtime = RuntimeEnvironment.GetRuntimeDirectory()
        let dotnetRoot = Path.GetFullPath(Path.Combine(runtime, "..", "..", ".."))
        let executable = Path.Combine(dotnetRoot, "dotnet.exe")
        let versionInfo = Diagnostics.ProcessStartInfo(executable, "--version", UseShellExecute = false, RedirectStandardOutput = true)
        use version = Diagnostics.Process.Start(versionInfo)
        let sdkVersion = version.StandardOutput.ReadToEnd().Trim()
        Assert.True(version.WaitForExit(30000))
        let fsiDll = Path.Combine(dotnetRoot, "sdk", sdkVersion, "FSharp", "fsi.dll")
        let info = Diagnostics.ProcessStartInfo(executable, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true)
        for arg in ["exec"; fsiDll; "--exec"; fsiScript] do info.ArgumentList.Add(arg)
        let p = Diagnostics.Process.Start(info)
        parent <- Some p
        let error = p.StandardError.ReadToEndAsync()
        let ready = p.StandardOutput.ReadLineAsync()
        Assert.True(ready.Wait(90000), "boundary parent did not report")
        if isNull ready.Result then failwithf "boundary parent failed: %s" error.Result
        let parts = ready.Result.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        Assert.Equal("READY", parts[0])
        child <- Some (Diagnostics.Process.GetProcessById(Int32.Parse(parts[1])))
        descendant <- Some (Diagnostics.Process.GetProcessById(Int32.Parse(parts[2])))
        Assert.False(child.Value.HasExited)
        Assert.False(descendant.Value.HasExited)
        p.Kill(false)
        Assert.True(p.WaitForExit(30000))
        Assert.True(child.Value.WaitForExit(5000), "Job child survived owner termination")
        Assert.True(descendant.Value.WaitForExit(5000), "Job descendant survived owner termination")
    finally
        stop parent
        stop child
        stop descendant
        parent |> Option.iter (fun p -> p.Dispose())
        child |> Option.iter (fun p -> p.Dispose())
        descendant |> Option.iter (fun p -> p.Dispose())
        Directory.Delete(root, true)

// GH-164 AC-9: an isolated child cannot use CREATE_BREAKAWAY_FROM_JOB.
[<WindowsJobBoundaryExperiment>]
let ``windows job boundary rejects breakaway`` () =
    let mutable inside = true
    Assert.True(IsProcessInJob(GetCurrentProcess(), 0n, &inside))
    Assert.False(inside, "experiment observer must be outside every Job")
    let source = """
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class BreakawayProbe {
 [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct SI { public int cb; public IntPtr a,b,c; public int d,e,f,g,h,i,j; public uint flags; public short show,reserved; public IntPtr extra,input,output,error; }
 [StructLayout(LayoutKind.Sequential)] struct PI { public IntPtr process,thread; public int pid,tid; }
 [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern bool CreateProcessW(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref SI si, out PI pi);
 [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process, uint code);
 [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint ms);
 [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
 public static int Run(string exe) { SI si=new SI(); si.cb=Marshal.SizeOf(typeof(SI)); PI pi; bool ok=CreateProcessW(exe,new StringBuilder("\""+exe+"\" /d /c exit 0"),IntPtr.Zero,IntPtr.Zero,false,0x09000004,IntPtr.Zero,null,ref si,out pi); if (!ok) return Marshal.GetLastWin32Error(); TerminateProcess(pi.process,1); WaitForSingleObject(pi.process,10000); CloseHandle(pi.thread); CloseHandle(pi.process); return 0; }
}
"""
    let script = "Add-Type -TypeDefinition @'\n" + source + "\n'@; [Console]::WriteLine('BREAKAWAY '+[BreakawayProbe]::Run([IO.Path]::Combine($env:SystemRoot,'System32','cmd.exe')))"
    let encoded = Convert.ToBase64String(Text.Encoding.Unicode.GetBytes(script))
    let boundary = MeasurementHost.WindowsJobBoundary.Boundary() :> IIsolationBoundary
    let environment = [ for name in ["SystemRoot"; "TEMP"; "TMP"] do let value = Environment.GetEnvironmentVariable(name) in if not (isNull value) then name, value ]
    let spec = { Executable = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"); Arguments = ["-NoProfile"; "-NonInteractive"; "-EncodedCommand"; encoded]; WorkingDirectory = Environment.SystemDirectory; Environment = environment }
    match boundary.Launch spec with
    | Started child ->
        try
            use output = new StreamReader(child.Stdout)
            use error = new StreamReader(child.Stderr)
            Assert.True(child.WaitForExit(60000), "breakaway probe timed out")
            let stdout = output.ReadToEnd()
            let stderr = error.ReadToEnd()
            Assert.True(stdout.Contains("BREAKAWAY 5"), sprintf "unexpected breakaway result: %s %s" stdout stderr)
            Assert.Equal(Confirmed, child.TerminateScope())
        finally
            child.TerminateScope() |> ignore
            child.ReleaseScope()
    | result -> failwithf "Expected an isolated child, got %A" result
