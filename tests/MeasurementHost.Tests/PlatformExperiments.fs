module MeasurementHost.PlatformExperiments

open System
open System.IO
open System.Runtime.InteropServices
open System.Threading.Tasks
open Microsoft.Win32.SafeHandles
open Xunit
open Xunit.Abstractions

// GH-164 AC-9: two scheduled exclusive creates have one winner; overlap is not established.
[<Fact>]
let ``bootstrap exclusive create has one winner`` () =
    let root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        let assembly = System.Reflection.Assembly.Load("MeasurementHost")
        let experiment = assembly.GetType("MeasurementHost.PlatformProbe")
        Assert.True(not (isNull experiment), "bootstrap exclusive-create probe is missing")
        let methodInfo = experiment.GetMethod("RaceExclusiveCreate")
        Assert.NotNull(methodInfo)
        let winners = methodInfo.Invoke(null, [| box (Path.Combine(root, "bootstrap.guard")) |]) :?> int
        Assert.Equal(1, winners)
    finally Directory.Delete(root, true)

[<DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)>]
extern bool MoveFileExW(string existing, string destination, uint32 flags)
[<DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)>]
extern SafeFileHandle CreateFileW(string name, uint32 access, uint32 share, nativeint security, uint32 disposition, uint32 flags, nativeint templateHandle)
[<DllImport("kernel32.dll", SetLastError = true)>]
extern bool FlushFileBuffers(SafeFileHandle handle)
[<DllImport("libc", SetLastError = true, EntryPoint = "renameat2")>]
extern int renameat2(int olddir, string oldpath, int newdir, string newpath, uint32 flags)

[<AttributeUsage(AttributeTargets.Method)>]
type WindowsFactAttribute() as this =
    inherit FactAttribute()
    do if not (OperatingSystem.IsWindows()) then this.Skip <- "Windows API experiment requires Windows"

[<AttributeUsage(AttributeTargets.Method)>]
type LinuxFactAttribute() as this =
    inherit FactAttribute()
    do if not (OperatingSystem.IsLinux()) then this.Skip <- "renameat2 experiment requires Linux"

// GH-164 AC-9: an unrelated failure must not be classified as the observed delete-pending result.
[<Fact>]
let ``guard failure classification rejects unexpected errors`` () =
    let probe = System.Reflection.Assembly.Load("MeasurementHost").GetType("MeasurementHost.PlatformProbe")
    let validate = probe.GetMethod("ValidateGuardCreateFailure")
    Assert.True(not (isNull validate), "guard failure classification is missing")
    validate.Invoke(null, [| box true; box 5 |]) |> ignore
    for invalid, errorCode in [ true, 32; true, 183 ] do
        let error = Assert.Throws<System.Reflection.TargetInvocationException>(Action(fun () -> validate.Invoke(null, [| box invalid; box errorCode |]) |> ignore))
        Assert.IsType<System.ComponentModel.Win32Exception>(error.InnerException) |> ignore
    let success = Assert.Throws<System.Reflection.TargetInvocationException>(Action(fun () -> validate.Invoke(null, [| box false; box 0 |]) |> ignore))
    Assert.IsType<InvalidOperationException>(success.InnerException) |> ignore

// GH-164 AC-9: deletion remains pending until the last duplicated guard handle closes.
[<WindowsFact>]
let ``guard deletion waits for duplicate handle`` () =
    let root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        let probe = System.Reflection.Assembly.Load("MeasurementHost").GetType("MeasurementHost.PlatformProbe")
        let methodInfo = probe.GetMethod("ObserveGuardDeletion")
        Assert.True(not (isNull methodInfo), "Windows guard deletion probe is missing")
        let observations = methodInfo.Invoke(null, [| box (Path.Combine(root, "bootstrap.guard")) |]) :?> bool array
        Assert.Equal<bool>([| true; true; true |], observations)
    finally Directory.Delete(root, true)

let withDirectory f =
    try
        let root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory(root) |> ignore
        try f root finally Directory.Delete(root, true)
    with
    | :? IOException
    | :? UnauthorizedAccessException
    | :? System.Security.SecurityException ->
        raise (IOException("platform experiment file operation failed"))

// GH-164 AC-9: no-replace publication preserves an existing destination.
[<WindowsFact>]
let ``no replace preserves both files on conflict`` () =
    withDirectory (fun root ->
        let source = Path.Combine(root, "source")
        let destination = Path.Combine(root, "destination")
        File.WriteAllText(source, "source")
        File.WriteAllText(destination, "destination")
        let moved = MoveFileExW(source, destination, 0u)
        let error = Marshal.GetLastPInvokeError()
        Assert.False(moved)
        Assert.Equal(183, error)
        Assert.Equal("source", File.ReadAllText(source))
        Assert.Equal("destination", File.ReadAllText(destination)))

// GH-164 AC-9: two scheduled calls have one winner; overlapping execution is not guaranteed.
[<WindowsFact>]
let ``windows two moves preserve one winner`` () =
    withDirectory (fun root ->
        let destination = Path.Combine(root, "destination")
        let sources = [| for i in 1..2 -> Path.Combine(root, string i) |]
        for source in sources do File.WriteAllText(source, Path.GetFileName(source))
        let tasks = sources |> Array.map (fun source -> Task.Run(fun () -> MoveFileExW(source, destination, 0u)))
        Task.WaitAll(tasks |> Array.map (fun t -> t :> Task))
        Assert.Equal(1, tasks |> Array.filter (fun t -> t.Result) |> Array.length)
        Assert.Contains(File.ReadAllText(destination), [| "1"; "2" |])
        Assert.Equal(1, sources |> Array.filter File.Exists |> Array.length))

// GH-164 AC-9: record the native directory-flush outcome rather than assume support.
type DirectoryFlushExperiment(output: ITestOutputHelper) =
    [<WindowsFact>]
    member _.``windows directory flush observation`` () =
        withDirectory (fun root ->
            use handle = CreateFileW(root, 0x40000000u, 7u, 0n, 3u, 0x02000000u, 0n)
            if handle.IsInvalid then
                let error = Marshal.GetLastPInvokeError()
                output.WriteLine("CreateFileW directory failed: {0}", error)
            else
                let result = FlushFileBuffers(handle)
                let error = if result then 0 else Marshal.GetLastPInvokeError()
                output.WriteLine("FlushFileBuffers directory: success={0}, error={1}", result, error))

// GH-164 AC-9: Linux must exercise the kernel API, never a replace-capable fallback.
[<LinuxFact>]
let ``linux renameat2 no replace conflict`` () =
    withDirectory (fun root ->
        let source = Path.Combine(root, "source")
        let destination = Path.Combine(root, "destination")
        File.WriteAllText(source, "source")
        File.WriteAllText(destination, "destination")
        let result = renameat2(-100, source, -100, destination, 1u)
        let error = Marshal.GetLastPInvokeError()
        Assert.Equal(-1, result)
        Assert.Equal(17, error)
        Assert.Equal("source", File.ReadAllText(source))
        Assert.Equal("destination", File.ReadAllText(destination)))

// GH-164 AC-9: the same Linux primitive also publishes when the destination is absent.
[<LinuxFact>]
let ``linux renameat2 no replace publishes absent destination`` () =
    withDirectory (fun root ->
        let source = Path.Combine(root, "source")
        let destination = Path.Combine(root, "destination")
        File.WriteAllText(source, "source")
        let result = renameat2(-100, source, -100, destination, 1u)
        Assert.Equal(0, result)
        Assert.False(File.Exists(source))
        Assert.Equal("source", File.ReadAllText(destination)))

// GH-164 AC-9: file-operation failures do not publish private temporary paths.
[<Fact>]
let ``file operation failures hide the temporary path`` () =
    let error = Assert.Throws<IOException>(Action(fun () ->
        withDirectory (fun _ -> raise (IOException("C:\\Users\\example\\private\\fixture")))))
    Assert.Equal("platform experiment file operation failed", error.Message)
    Assert.Null(error.InnerException)

// GH-164 AC-9: a real missing-file failure is sanitized before reaching the test runner.
[<Fact>]
let ``missing file failure hides its temporary path`` () =
    let error = Assert.Throws<IOException>(Action(fun () ->
        withDirectory (fun root -> File.ReadAllText(Path.Combine(root, "missing")) |> ignore)))
    Assert.Equal("platform experiment file operation failed", error.Message)
    Assert.Null(error.InnerException)
// GH-164 AC-9: an unverified filesystem must be refused before creating any artifact.
[<Fact>]
let ``unverified filesystem refuses publication without side effects`` () =
    let root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        let host = System.Reflection.Assembly.Load("MeasurementHost")
        let publisher = host.GetType("MeasurementHost.Program+AtomicPublish")
        Assert.NotNull(publisher)
        let methodInfo = publisher.GetMethod("Publish")
        Assert.NotNull(methodInfo)
        let error = Assert.Throws<System.Reflection.TargetInvocationException>(Action(fun () -> methodInfo.Invoke(null, [| box root; box "result.json"; box [| 1uy |] |]) |> ignore))
        Assert.IsType<NotSupportedException>(error.InnerException) |> ignore
        Assert.Empty(Directory.GetFileSystemEntries(root))
    finally Directory.Delete(root, true)


let invokeObserved (root: string) (name: string) (bytes: byte array) (checkpoint: string -> unit) =
    let host = System.Reflection.Assembly.Load("MeasurementHost")
    let publisher = host.GetType("MeasurementHost.Program")
    let methodInfo = publisher.GetMethod("publishObserved", System.Reflection.BindingFlags.Static ||| System.Reflection.BindingFlags.NonPublic)
    Assert.NotNull(methodInfo)
    methodInfo.Invoke(null, [| box root; box name; box bytes; box checkpoint |]) |> ignore

// GH-164 AC-9: no replacement and failed publication preserves the conflicting bytes and temporary file.
[<Fact>]
let ``publication preserves conflicting destination`` () =
    withDirectory (fun root ->
        let dest = Path.Combine(root, "result")
        File.WriteAllText(dest, "old")
        let error = Assert.Throws<System.Reflection.TargetInvocationException>(Action(fun () -> invokeObserved root "result" [| 1uy |] (fun _ -> ())))
        Assert.IsType<IOException>(error.InnerException) |> ignore
        Assert.Equal("old", File.ReadAllText(dest))
        Assert.Single(Directory.GetFiles(root, ".publish-*.tmp")) |> ignore)

exception CheckpointInjected of string

// GH-164 AC-9: failures at each checkpoint preserve the observable artifacts for recovery.
[<Theory>]
[<InlineData("before-create", false, false)>]
[<InlineData("after-create", true, false)>]
[<InlineData("before-write", true, false)>]
[<InlineData("after-write", true, false)>]
[<InlineData("before-file-flush", true, false)>]
[<InlineData("after-file-flush", true, false)>]
[<InlineData("before-publish", true, false)>]
[<InlineData("after-publish", false, true)>]
[<InlineData("before-directory-flush", false, true)>]
[<InlineData("after-directory-flush", false, true)>]
let ``publication failure preserves artifacts`` phase expectTemp expectDest =
    withDirectory (fun root ->
        let reached = ResizeArray<string>()
        let stop point =
            reached.Add(point)
            if point = phase then raise (CheckpointInjected point)
        let error = Assert.Throws<System.Reflection.TargetInvocationException>(Action(fun () -> invokeObserved root "result" [| 1uy |] stop))
        match error.InnerException with
        | CheckpointInjected point -> Assert.Equal(phase, point)
        | other -> failwithf "unexpected exception type: %s" (other.GetType().FullName)
        Assert.Equal(phase, reached[reached.Count - 1])
        Assert.Equal(expectTemp, Directory.GetFiles(root, ".publish-*.tmp").Length = 1)
        Assert.Equal(expectDest, File.Exists(Path.Combine(root, "result"))))

// GH-164 AC-9: both platform primitives flush after publishing in the observed environment.
[<Fact>]
let ``publication completes after directory flush`` () =
    withDirectory (fun root ->
        let seen = ResizeArray<string>()
        invokeObserved root "result" [| 1uy; 2uy |] seen.Add
        Assert.Equal<byte>([| 1uy; 2uy |], File.ReadAllBytes(Path.Combine(root, "result")))
        Assert.Equal("after-directory-flush", seen[seen.Count - 1]))

// GH-164 AC-9: terminate the publisher process at each boundary and inspect its files.
[<Theory>]
[<InlineData("before-create", false, false)>]
[<InlineData("after-create", true, false)>]
[<InlineData("before-write", true, false)>]
[<InlineData("after-write", true, false)>]
[<InlineData("before-file-flush", true, false)>]
[<InlineData("after-file-flush", true, false)>]
[<InlineData("before-publish", true, false)>]
[<InlineData("after-publish", false, true)>]
[<InlineData("before-directory-flush", false, true)>]
[<InlineData("after-directory-flush", false, true)>]
let ``publisher process termination preserves artifacts`` phase expectTemp expectDest =
    withDirectory (fun root ->
        let assembly = typeof<DirectoryFlushExperiment>.Assembly.GetReferencedAssemblies() |> Array.find (fun a -> a.Name = "MeasurementHost") |> System.Reflection.Assembly.Load
        let script = Path.Combine(root, "crash.fsx")
        let source = String.concat "\n" [
            sprintf "#r %A" (assembly.Location.Replace("\\", "/"))
            "open System"
            "open System.Reflection"
            "let t = Assembly.Load(\"MeasurementHost\").GetType(\"MeasurementHost.Program\")"
            "let m = t.GetMethod(\"publishObserved\", BindingFlags.Static ||| BindingFlags.NonPublic)"
            sprintf "let checkpoint (point: string) = if point = %A then (Console.WriteLine(point); Console.Out.Flush(); System.Diagnostics.Process.GetCurrentProcess().Kill())" phase
            sprintf "m.Invoke(null, [| box %A; box \"result\"; box [| 1uy |]; box checkpoint |]) |> ignore" (root.Replace("\\", "/"))
        ]
        File.WriteAllText(script, source)
        let dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT")
        let executable = if String.IsNullOrEmpty(dotnetRoot) then "dotnet" else Path.Combine(dotnetRoot, if OperatingSystem.IsWindows() then "dotnet.exe" else "dotnet")
        let info = System.Diagnostics.ProcessStartInfo(executable)
        info.UseShellExecute <- false
        info.RedirectStandardError <- true
        info.RedirectStandardOutput <- true
        info.ArgumentList.Add("fsi")
        info.ArgumentList.Add("--exec")
        info.ArgumentList.Add(script)
        use child = System.Diagnostics.Process.Start(info)
        if not (child.WaitForExit(30000)) then
            child.Kill(true)
            failwith "publisher process timed out"
        let output = child.StandardError.ReadToEnd() + child.StandardOutput.ReadToEnd()
        Assert.True(child.ExitCode <> 0, output)
        Assert.Equal(phase, output.Trim())
        Assert.Equal(expectTemp, Directory.GetFiles(root, ".publish-*.tmp").Length = 1)
        Assert.Equal(expectDest, File.Exists(Path.Combine(root, "result"))))

// GH-164 AC-9: concurrent callers cannot overwrite the winner.
[<Fact>]
let ``publication concurrent callers preserve one winner`` () =
    withDirectory (fun root ->
        use gate = new System.Threading.Barrier(2)
        let publish byteValue = Task.Run(fun () ->
            try
                invokeObserved root "result" [| byteValue |] (fun phase -> if phase = "before-publish" then if not (gate.SignalAndWait(TimeSpan.FromSeconds(10.0))) then failwith "publication rendezvous timed out")
                true
            with :? System.Reflection.TargetInvocationException as error ->
                match error.InnerException with
                | :? IOException as failure when failure.Message = "publication failed" -> false
                | _ -> raise error)
        let first = publish 1uy
        let second = publish 2uy
        Assert.True(Task.WaitAll([| first :> Task; second :> Task |], TimeSpan.FromSeconds(15.0)), "publication tasks timed out")
        Assert.NotEqual(first.Result, second.Result)
        Assert.Contains(File.ReadAllBytes(Path.Combine(root, "result"))[0], [| 1uy; 2uy |])
        Assert.Single(Directory.GetFiles(root, ".publish-*.tmp")) |> ignore)

// GH-164 AC-9: publication errors never disclose filesystem paths or nested exceptions.
[<Fact>]
let ``publication sanitizes an actual missing directory error`` () =
    let root = Path.Combine(Path.GetTempPath(), "private-" + Guid.NewGuid().ToString("N"))
    let error = Assert.Throws<System.Reflection.TargetInvocationException>(Action(fun () -> invokeObserved root "result" [| 1uy |] (fun _ -> ())))
    let inner = Assert.IsAssignableFrom<IOException>(error.InnerException)
    Assert.Equal("publication failed", inner.Message)
    Assert.Null(inner.InnerException)

// GH-164 AC-9: each API failure is sanitized and leaves the published state intact.
[<Theory>]
[<InlineData("create", false, false)>]
[<InlineData("write", true, false)>]
[<InlineData("file-flush", true, false)>]
[<InlineData("file-close", true, false)>]
[<InlineData("publish", true, false)>]
[<InlineData("directory-open", false, true)>]
[<InlineData("directory-flush", false, true)>]
let ``publication API failure preserves artifacts`` operation expectTemp expectDest =
    withDirectory (fun root ->
        let publisher = System.Reflection.Assembly.Load("MeasurementHost").GetType("MeasurementHost.Program")
        let methodInfo = publisher.GetMethod("publishObservedWith", System.Reflection.BindingFlags.Static ||| System.Reflection.BindingFlags.NonPublic)
        Assert.NotNull(methodInfo)
        let reached = ResizeArray<string>()
        let inject (name: string) =
            reached.Add(name)
            if name = operation then raise (IOException("private path", IOException("private inner")))
        let checkpoint (_: string) = ()
        let error = Assert.Throws<System.Reflection.TargetInvocationException>(Action(fun () ->
            methodInfo.Invoke(null, [| box root; box "result"; box [| 1uy |]; box checkpoint; box inject |]) |> ignore))
        let inner = Assert.IsType<IOException>(error.InnerException)
        Assert.Equal("publication failed", inner.Message)
        Assert.Null(inner.InnerException)
        Assert.Equal(operation, reached[reached.Count - 1])
        Assert.Equal(expectTemp, Directory.GetFiles(root, ".publish-*.tmp").Length = 1)
        Assert.Equal(expectDest, File.Exists(Path.Combine(root, "result"))))

// GH-164 AC-9: native failure return values take the error branch without throwing in the substitute.
[<Theory>]
[<InlineData("publish", true, false)>]
[<InlineData("directory-open", false, true)>]
[<InlineData("directory-flush", false, true)>]
let ``native failure return preserves publication artifacts`` operation expectTemp expectDest =
    withDirectory (fun root ->
        let publisher = System.Reflection.Assembly.Load("MeasurementHost").GetType("MeasurementHost.Program")
        let methodInfo = publisher.GetMethod("publishObservedNative", System.Reflection.BindingFlags.Static ||| System.Reflection.BindingFlags.NonPublic)
        Assert.NotNull(methodInfo)
        let reached = ResizeArray<string>()
        let native (name: string) =
            reached.Add(name)
            if name = operation then Some -1 else None
        let checkpoint (_: string) = ()
        let error = Assert.Throws<System.Reflection.TargetInvocationException>(Action(fun () ->
            methodInfo.Invoke(null, [| box root; box "result"; box [| 1uy |]; box checkpoint; box native |]) |> ignore))
        let inner = Assert.IsType<IOException>(error.InnerException)
        Assert.Equal("publication failed", inner.Message)
        Assert.Null(inner.InnerException)
        Assert.Contains(operation, reached)
        Assert.Equal(expectTemp, Directory.GetFiles(root, ".publish-*.tmp").Length = 1)
        Assert.Equal(expectDest, File.Exists(Path.Combine(root, "result"))))
