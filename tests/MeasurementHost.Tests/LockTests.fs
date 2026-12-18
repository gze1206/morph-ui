module MeasurementHost.LockTests

open System
open System.IO
open System.Reflection
open Xunit

// GH-164 AC-9: unverified host policy cannot create or acquire a lock.
[<Fact>]
let ``unverified policy refuses without creating a file`` () =
    let path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))
    let provider = Assembly.Load("MeasurementHost").GetType("MeasurementHost.FormalLock+RefusingLockProvider")
    Assert.NotNull(provider)
    let instance = Activator.CreateInstance(provider)
    let acquire = provider.GetMethod("Acquire")
    let error = Assert.Throws<TargetInvocationException>(fun () -> acquire.Invoke(instance, [| box path |]) |> ignore)
    Assert.IsType<NotSupportedException>(error.InnerException) |> ignore
    Assert.False(File.Exists(path))

// GH-164 AC-9: only one holder may own the observed OS primitive at a time.
[<Fact>]
let ``observed lock excludes a contender and releases on dispose`` () =
    let path = Path.GetTempFileName()
    try
        use first = MeasurementHost.FormalLock.observedAcquire path
        Assert.Throws<IOException>(fun () -> MeasurementHost.FormalLock.observedAcquire path |> ignore) |> ignore
        first.Dispose()
        use second = MeasurementHost.FormalLock.observedAcquire path
        Assert.True(File.Exists(path))
    finally File.Delete(path)

// GH-164 AC-9: observed acquisition never creates the lock file.
[<Fact>]
let ``observed lock refuses a missing file`` () =
    let path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))
    Assert.Throws<IOException>(fun () -> MeasurementHost.FormalLock.observedAcquire path |> ignore) |> ignore
    Assert.False(File.Exists(path))

// GH-164 AC-9: killing the holder releases the OS lock but does not remove the file.
[<Fact>]
let ``observed lock is released when holder is killed`` () =
    let root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    let path = Path.Combine(root, "lock")
    let script = Path.Combine(root, "holder.fsx")
    File.WriteAllText(path, "existing")
    let assembly = typeof<MeasurementHost.FormalLock.ILockProvider>.Assembly.Location.Replace("\\", "/")
    File.WriteAllText(script, sprintf "#r @\"%s\"\nopen System\nlet methodInfo = Reflection.Assembly.Load(\"MeasurementHost\").GetType(\"MeasurementHost.FormalLock\").GetMethod(\"observedAcquire\", Reflection.BindingFlags.Static ||| Reflection.BindingFlags.NonPublic)\nuse held = methodInfo.Invoke(null, [| box (Environment.GetEnvironmentVariable(\"MORPH_LOCK_TEST_PATH\")) |]) :?> IDisposable\nprintfn \"locked\"\nSystem.Threading.Thread.Sleep(-1)\n" assembly)
    let start = System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.GetEnvironmentVariable("DOTNET_ROOT"), if OperatingSystem.IsWindows() then "dotnet.exe" else "dotnet"))
    start.ArgumentList.Add("fsi")
    start.ArgumentList.Add(script)
    start.UseShellExecute <- false
    start.RedirectStandardOutput <- true
    start.RedirectStandardError <- true
    start.Environment.["MORPH_LOCK_TEST_PATH"] <- path
    use child = System.Diagnostics.Process.Start(start)
    try
        let line = child.StandardOutput.ReadLineAsync()
        Assert.True(line.Wait(TimeSpan.FromSeconds(30.0)), "holder did not start")
        Assert.Equal("locked", line.Result)
        Assert.Throws<IOException>(fun () -> MeasurementHost.FormalLock.observedAcquire path |> ignore) |> ignore
        child.Kill(true)
        Assert.True(child.WaitForExit(30000))
        let mutable reacquired: IDisposable option = None
        let released = System.Threading.SpinWait.SpinUntil((fun () ->
            try
                reacquired <- Some (MeasurementHost.FormalLock.observedAcquire path)
                true
            with :? IOException -> false), TimeSpan.FromSeconds(10.0))
        Assert.True(released, "holder lock was not released")
        reacquired |> Option.iter (fun held -> held.Dispose())
        Assert.Equal("existing", File.ReadAllText(path))
    finally
        if not child.HasExited then child.Kill(true); child.WaitForExit()
        Directory.Delete(root, true)



// GH-164 AC-9: there is no usable anchor or implicit initialization.
[<Fact>]
let ``anchor store refuses access`` () =
    let store = MeasurementHost.FormalLock.RefusingAnchorStore() :> MeasurementHost.FormalLock.IAnchorStore
    Assert.Throws<NotSupportedException>(fun () -> store.Read()) |> ignore

// GH-164 AC-9: the holder test must work when the SDK is available on PATH without DOTNET_ROOT.
[<Fact>]
let ``holder test works without dotnet root`` () =
    let root = Environment.GetEnvironmentVariable("DOTNET_ROOT")
    let executable = if String.IsNullOrEmpty(root) then "dotnet" else Path.Combine(root, if OperatingSystem.IsWindows() then "dotnet.exe" else "dotnet")
    let info = System.Diagnostics.ProcessStartInfo(executable)
    info.ArgumentList.Add("test")
    info.ArgumentList.Add(Path.Combine(__SOURCE_DIRECTORY__, "MeasurementHost.Tests.fsproj"))
    info.ArgumentList.Add("--no-build")
    info.ArgumentList.Add("--filter")
    info.ArgumentList.Add("FullyQualifiedName~observed lock is released when holder is killed")
    info.UseShellExecute <- false
    info.RedirectStandardOutput <- true
    info.RedirectStandardError <- true
    info.Environment.Remove("DOTNET_ROOT") |> ignore
    if not (String.IsNullOrEmpty(root)) then info.Environment.["PATH"] <- root + string Path.PathSeparator + info.Environment.["PATH"]
    use child = System.Diagnostics.Process.Start(info)
    let stdout = child.StandardOutput.ReadToEndAsync()
    let stderr = child.StandardError.ReadToEndAsync()
    if not (child.WaitForExit(60000)) then child.Kill(true); failwith "nested holder test timed out"
    Assert.True(child.ExitCode = 0, stdout.Result + stderr.Result)
