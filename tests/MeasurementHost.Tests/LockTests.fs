module MeasurementHost.LockTests

open System
open System.IO
open System.Reflection
open Xunit
open MeasurementHost.FormalLock

let private evidence = {
    OsBuild = "build"; FileSystem = "fs"; Volume = "volume"; Device = "device"
    Runtime = "runtime"; ManagementPath = "path"; Acl = "acl"
    ServiceVersion = "service"; ObserverVersion = "observer"
    LockVerified = true; PublicationVerified = true; AnchorVerified = true
    IsolationVerified = true; CollectorVerified = true
}

// GH-164 AC-9: experimental evidence must match one complete approved entry.
[<Fact>]
let ``host evidence requires an exact complete unambiguous match`` () =
    Assert.True(matchesHostEvidence [evidence] evidence)
    Assert.False(matchesHostEvidence [] evidence)
    Assert.False(matchesHostEvidence [evidence; evidence] evidence)
    let variants = [
        { evidence with OsBuild = "other" }; { evidence with FileSystem = "other" }
        { evidence with Volume = "other" }; { evidence with Device = "other" }
        { evidence with Runtime = "other" }; { evidence with ManagementPath = "other" }
        { evidence with Acl = "other" }; { evidence with ServiceVersion = "other" }
        { evidence with ObserverVersion = "other" } ]
    for variant in variants do Assert.False(matchesHostEvidence [evidence] variant)
    let incomplete = [
        { evidence with OsBuild = null }; { evidence with FileSystem = " " }
        { evidence with Volume = "" }; { evidence with Device = null }
        { evidence with Runtime = "" }; { evidence with ManagementPath = null }
        { evidence with Acl = "" }; { evidence with ServiceVersion = null }
        { evidence with ObserverVersion = "" }
        { evidence with LockVerified = false }; { evidence with PublicationVerified = false }
        { evidence with AnchorVerified = false }; { evidence with IsolationVerified = false }
        { evidence with CollectorVerified = false } ]
    for variant in incomplete do
        Assert.False(matchesHostEvidence [evidence] variant)
        Assert.False(matchesHostEvidence [variant] variant)
        Assert.False(matchesHostEvidence [evidence; variant] evidence)
    Assert.True(matchesHostEvidence [evidence; { evidence with Volume = "other" }] evidence)

// GH-164 AC-9: changed or unavailable observations after locking release the handle.
[<Fact>]
let ``host evidence failure after acquisition releases lock`` () =
    for failWithException in [false; true] do
        let mutable calls = 0
        let mutable releases = 0
        let provider = { new ILockProvider with
                            member _.Acquire(_) = { new IDisposable with member _.Dispose() = releases <- releases + 1 } }
        let policy () =
            calls <- calls + 1
            if calls = 2 && failWithException then raise (IOException("observation unavailable"))
            let observed = if calls = 2 then { evidence with Volume = "changed" } else evidence
            matchesHostEvidence [evidence] observed
        let mutable anchorCalled = false
        let anchor () = anchorCalled <- true; true
        Assert.ThrowsAny<Exception>(fun () -> acquireExperimental policy anchor provider "unused" |> ignore) |> ignore
        Assert.Equal(2, calls)
        Assert.Equal(1, releases)
        Assert.False(anchorCalled)

// GH-164 AC-9: formal lock acquisition must remain unavailable without verified policy and anchor.
[<Fact>]
let ``formal global lock refuses unverified host and anchor`` () =
    let methodInfo = typeof<MeasurementHost.FormalLock.ILockProvider>.Assembly.GetType("MeasurementHost.FormalLock").GetMethod("acquireFormal", BindingFlags.Public ||| BindingFlags.Static)
    Assert.NotNull(methodInfo)
    let path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))
    let error = Assert.Throws<TargetInvocationException>(fun () -> methodInfo.Invoke(null, [| box path |]) |> ignore)
    Assert.IsType<NotSupportedException>(error.InnerException) |> ignore
    Assert.False(File.Exists(path))

// GH-164 AC-9: policy is checked before acquiring and again while the lock is held.
[<Fact>]
let ``experimental lock refuses policy changes and releases the handle`` () =
    let mutable checks = 0
    let mutable released = false
    let provider = { new MeasurementHost.FormalLock.ILockProvider with
                        member _.Acquire(_) = { new IDisposable with member _.Dispose() = released <- true } }
    let policy () = checks <- checks + 1; checks = 1
    let mutable anchorCalled = false
    let anchor () = anchorCalled <- true; true
    Assert.Throws<NotSupportedException>(fun () -> MeasurementHost.FormalLock.acquireExperimental policy anchor provider "unused" |> ignore) |> ignore
    Assert.Equal(2, checks)
    Assert.True(released)
    Assert.False(anchorCalled)

// GH-164 AC-9: failed verification, IO errors and missing handles never return a lock.
[<Fact>]
let ``experimental lock fails closed on verification and IO errors`` () =
    let mutable acquired = 0
    let mutable released = 0
    let provider = { new MeasurementHost.FormalLock.ILockProvider with
                        member _.Acquire(_) =
                            acquired <- acquired + 1
                            { new IDisposable with member _.Dispose() = released <- released + 1 } }
    let run policy anchor = MeasurementHost.FormalLock.acquireExperimental policy anchor provider "unused" |> ignore
    Assert.Throws<NotSupportedException>(fun () -> run (fun () -> false) (fun () -> true)) |> ignore
    Assert.Equal(0, acquired)
    Assert.Throws<NotSupportedException>(fun () -> run (fun () -> true) (fun () -> false)) |> ignore
    Assert.Equal(1, released)
    Assert.Throws<IOException>(fun () -> run (fun () -> true) (fun () -> raise (IOException("flush failed")))) |> ignore
    Assert.Equal(2, released)
    let mutable checks = 0
    let failingPolicy () =
        checks <- checks + 1
        if checks = 2 then raise (IOException("policy IO failed"))
        true
    Assert.Throws<IOException>(fun () -> run failingPolicy (fun () -> true)) |> ignore
    Assert.Equal(3, released)
    let bad = { new MeasurementHost.FormalLock.ILockProvider with member _.Acquire(_) = raise (IOException("open failed")) }
    Assert.Throws<IOException>(fun () -> MeasurementHost.FormalLock.acquireExperimental (fun () -> true) (fun () -> true) bad "unused" |> ignore) |> ignore
    let empty = { new MeasurementHost.FormalLock.ILockProvider with member _.Acquire(_) = null }
    Assert.Throws<IOException>(fun () -> MeasurementHost.FormalLock.acquireExperimental (fun () -> true) (fun () -> true) empty "unused" |> ignore) |> ignore
    let badRelease = { new MeasurementHost.FormalLock.ILockProvider with
                         member _.Acquire(_) = { new IDisposable with member _.Dispose() = raise (IOException("close failed")) } }
    Assert.Throws<IOException>(fun () -> MeasurementHost.FormalLock.acquireExperimental (fun () -> true) (fun () -> false) badRelease "unused" |> ignore) |> ignore

// GH-164 AC-9: the composed layer keeps the OS lock until its returned handle is disposed.
[<Fact>]
let ``experimental lock holds the existing OS lock through verification`` () =
    let path = Path.GetTempFileName()
    try
        let provider = MeasurementHost.FormalLock.ObservedLockProvider() :> MeasurementHost.FormalLock.ILockProvider
        let mutable verified = false
        let anchor () =
            Assert.Throws<IOException>(fun () -> provider.Acquire(path) |> ignore) |> ignore
            verified <- true
            true
        let held = MeasurementHost.FormalLock.acquireExperimental (fun () -> true) anchor provider path
        Assert.True(verified)
        Assert.Throws<IOException>(fun () -> provider.Acquire(path) |> ignore) |> ignore
        held.Dispose()
        use reacquired = provider.Acquire(path)
        Assert.True(File.Exists(path))
    finally File.Delete(path)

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
    let dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT")
    let executable = if String.IsNullOrEmpty(dotnetRoot) then "dotnet" else Path.Combine(dotnetRoot, if OperatingSystem.IsWindows() then "dotnet.exe" else "dotnet")
    let start = System.Diagnostics.ProcessStartInfo(executable)
    start.ArgumentList.Add("fsi")
    start.ArgumentList.Add(script)
    start.UseShellExecute <- false
    start.RedirectStandardOutput <- true
    start.RedirectStandardError <- true
    start.Environment.["MORPH_LOCK_TEST_PATH"] <- path
    use child =
        try System.Diagnostics.Process.Start(start)
        with :? System.ComponentModel.Win32Exception as error -> failwithf "failed to start dotnet holder: %s" error.Message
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
    Assert.Throws<NotSupportedException>(fun () -> store.Read() |> ignore) |> ignore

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

// GH-164 AC-9: two independently started processes contend while the winner holds the lock.
[<Fact>]
let ``concurrent processes have exactly one lock winner`` () =
    let root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    let path = Path.Combine(root, "lock")
    let script = Path.Combine(root, "race.fsx")
    let startGate = path + ".start"
    let releaseGate = path + ".release"
    File.WriteAllText(path, "existing")
    let assembly = typeof<MeasurementHost.FormalLock.ILockProvider>.Assembly.Location.Replace("\\", "/")
    File.WriteAllText(script, sprintf "#r @\"%s\"\nopen System\nopen System.IO\nopen System.Threading\nlet m = Reflection.Assembly.Load(\"MeasurementHost\").GetType(\"MeasurementHost.FormalLock\").GetMethod(\"observedAcquire\", Reflection.BindingFlags.Static ||| Reflection.BindingFlags.NonPublic)\nlet p = Environment.GetEnvironmentVariable(\"MORPH_RACE_PATH\")\nprintfn \"ready\"\nConsole.Out.Flush()\nwhile not (File.Exists(p + \".start\")) do Thread.Sleep(5)\ntry\n    use held = m.Invoke(null, [| box p |]) :?> IDisposable\n    printfn \"won\"\n    Console.Out.Flush()\n    while not (File.Exists(p + \".release\")) do Thread.Sleep(5)\nwith :? Reflection.TargetInvocationException as e when (e.InnerException :? IOException) -> printfn \"lost\"; Console.Out.Flush()\n" assembly)
    let dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT")
    let executable = if String.IsNullOrEmpty(dotnetRoot) then "dotnet" else Path.Combine(dotnetRoot, if OperatingSystem.IsWindows() then "dotnet.exe" else "dotnet")
    let makeChild () =
        let info = System.Diagnostics.ProcessStartInfo(executable)
        info.ArgumentList.Add("fsi")
        info.ArgumentList.Add("--exec")
        info.ArgumentList.Add(script)
        info.UseShellExecute <- false
        info.RedirectStandardOutput <- true
        info.RedirectStandardError <- true
        info.Environment.["MORPH_RACE_PATH"] <- path
        try System.Diagnostics.Process.Start(info)
        with :? System.ComponentModel.Win32Exception as error -> failwithf "failed to start dotnet contender: %s" error.Message
    let children = ResizeArray<System.Diagnostics.Process>()
    let readLine (child: System.Diagnostics.Process) =
        let line = child.StandardOutput.ReadLineAsync()
        Assert.True(line.Wait(TimeSpan.FromSeconds(30.0)), "contender timed out")
        if isNull line.Result then failwithf "contender exited: %s" (child.StandardError.ReadToEnd())
        line.Result
    try
        children.Add(makeChild())
        children.Add(makeChild())
        for child in children do Assert.Equal("ready", readLine child)
        File.WriteAllText(startGate, "start")
        let results = children |> Seq.map readLine |> Seq.toArray
        Assert.Equal(1, results |> Array.filter ((=) "won") |> Array.length)
        Assert.Equal(1, results |> Array.filter ((=) "lost") |> Array.length)
        File.WriteAllText(releaseGate, "release")
        for child in children do
            Assert.True(child.WaitForExit(30000), "contender did not exit")
            Assert.Equal(0, child.ExitCode)
        Assert.Equal("existing", File.ReadAllText(path))
    finally
        for child in children do
            if not child.HasExited then child.Kill(true); child.WaitForExit()
            child.Dispose()
        Directory.Delete(root, true)
