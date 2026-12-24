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
