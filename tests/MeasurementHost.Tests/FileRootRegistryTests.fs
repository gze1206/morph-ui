module MeasurementHost.FileRootRegistryTests

open System
open System.IO
open System.Runtime.InteropServices
open System.Text
open Microsoft.Win32.SafeHandles
open Xunit
open MeasurementHost.FormalAttempt
open MeasurementHost.FileRootRegistry
open MeasurementHost.CleanupBarrier

let private genesis: MeasurementHost.CleanupBarrier.Record = { Sequence = 0L; PreviousHash = ""; Event = Genesis(Registry, "host", "install") }
let private initialHash = recordHash genesis
let private seed directory = File.WriteAllBytes(Path.Combine(directory, "00000000000000000000.record"), MeasurementHost.FileBarrierLedger.bytes genesis)

[<DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)>]
extern SafeFileHandle private openForDelete(string path, uint32 access, uint32 share, nativeint security, uint32 creation, uint32 flags, nativeint templateHandle)
[<DllImport("kernel32.dll", EntryPoint = "GetShortPathNameW", CharSet = CharSet.Unicode, SetLastError = true)>]
extern uint32 private shortPath(string path, StringBuilder output, uint32 length)

let private observed identity ancestors =
    Some { Identity = identity; Ancestors = ancestors; Lease = { new IDisposable with member _.Dispose() = () } }

let private fakeContentsProtection (_: string) =
    Some { new IDisposable with member _.Dispose() = () }

type private Anchor(?initial: Head) =
    let mutable state = defaultArg initial { Host = "host"; Install = "install"; InitialHash = initialHash; Sequence = 0L; Hash = initialHash; Pending = false }
    let mutable owner = None
    let mutable prepared = None
    let mutable readFailurePending = false
    member val LoseConfirmation = false with get, set
    member val RejectPrepare = false with get, set
    member val ConfirmWithoutApply = false with get, set
    member val FailReadAfterConfirm = false with get, set
    member val ForcedOwner: Guid option option = None with get, set
    member _.State = state
    member _.ForceState(value: Head) = state <- value
    interface IRegistryAnchor with
        member this.Read() =
            if readFailurePending then readFailurePending <- false; None
            else Some { Head = state; Owner = defaultArg this.ForcedOwner owner; HasOperations = owner.IsSome }
        member this.Prepare op =
            if this.RejectPrepare || state <> op.Expected || (owner.IsSome && owner <> Some op.Generation) then false
            else owner <- Some op.Generation; prepared <- Some op; state <- { state with Pending = true }; true
        member this.Confirm op =
            if state <> { op.Expected with Pending = true } || prepared <> Some op then false
            elif this.ConfirmWithoutApply then true
            else state <- op.Next; prepared <- None; readFailurePending <- this.FailReadAfterConfirm; not this.LoseConfirmation

// GH-164 AC-9: a registered root can be read and the same run cannot be registered twice.
[<Fact>]
let ``file root registry registers reads and rejects duplicate runs`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(dir) |> ignore
    try
        let anchor = Anchor()
        let observe path = observed path []
        let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
        let storage = Path.Combine(dir, "registry")
        Directory.CreateDirectory(storage) |> ignore
        seed storage
        let registry = Store(storage, anchor, observe, publish, protectContents = fakeContentsProtection)
        let root = Path.Combine(dir, "output")
        Directory.CreateDirectory(root) |> ignore
        Assert.True(registry.Register("plan", "run", root))
        Assert.Equal(1, registry.Read().Value.Length)
        Assert.False(registry.Register("plan", "run", root))
    finally Directory.Delete(dir, true)

// GH-164 AC-9: a supplied contents-protection lease remains held until confirmation and readback.
[<Fact>]
let ``file root registry retains contents protection through registration`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-protection-" + Guid.NewGuid().ToString("N"))
    let storage = Path.Combine(dir, "registry")
    let root = Path.Combine(dir, "output")
    [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
    seed storage
    try
        let mutable held = false
        let mutable disposed = false
        let protect path =
            Assert.Equal(root, path)
            held <- true
            Some { new IDisposable with member _.Dispose() = held <- false; disposed <- true }
        let publish directory name (bytes: byte array) =
            Assert.True(held)
            File.WriteAllBytes(Path.Combine(directory, name), bytes)
            Durable
        let registry = Store(storage, Anchor(), (fun path -> observed path []), publish, protectContents = protect)
        Assert.True(registry.Register("plan", "run", root))
        Assert.False(held)
        Assert.True(disposed)
    finally Directory.Delete(dir, true)

// GH-164 AC-9: a missing lease cannot authorize registration.
[<Fact>]
let ``file root registry refuses null contents protection lease`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-null-protection-" + Guid.NewGuid().ToString("N"))
    let storage = Path.Combine(dir, "registry")
    let root = Path.Combine(dir, "output")
    [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
    seed storage
    try
        let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
        let registry = Store(storage, Anchor(), (fun path -> observed path []), publish, protectContents = (fun _ -> Some null))
        Assert.False(registry.Register("plan", "run", root))
        Assert.False(File.Exists(Path.Combine(storage, "00000000000000000001.record")))
    finally Directory.Delete(dir, true)

// GH-164 AC-9: the production observer and publisher register a complete chain on this host.
[<Fact>]
let ``file root registry uses the actual Windows publisher`` () =
    if OperatingSystem.IsWindows() then
        let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
        let storage = Path.Combine(dir, "registry")
        let root = Path.Combine(dir, "output")
        [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
        seed storage
        try
            let anchor = Anchor()
            let registry = createWithProtection dir storage anchor fakeContentsProtection
            Assert.True(registry.Register("plan", "run", root))
            let roots = registry.Read().Value
            Assert.Single(roots) |> ignore
            Assert.Equal(root, roots.Head.Path)
        finally Directory.Delete(dir, true)

// GH-164 AC-9: a concurrent replacement must not reach the verified callback.
[<Fact>]
let ``file root registry refuses concurrent creation during registration`` () =
    if OperatingSystem.IsWindows() then
        let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-create-" + Guid.NewGuid().ToString("N"))
        let storage = Path.Combine(dir, "registry")
        let root = Path.Combine(dir, "output")
        [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
        seed storage
        use reached = new Threading.ManualResetEventSlim(false)
        use created = new Threading.ManualResetEventSlim(false)
        try
            let writer = Threading.Tasks.Task.Run(fun () ->
                if reached.Wait(TimeSpan.FromSeconds(10.0)) then
                    File.WriteAllText(Path.Combine(root, "other.txt"), "other")
                    created.Set())
            let publish directory name (bytes: byte array) =
                reached.Set()
                if not (created.Wait(TimeSpan.FromSeconds(10.0))) then failwith "writer did not create child"
                File.WriteAllBytes(Path.Combine(directory, name), bytes)
                Durable
            let registry = Store(storage, Anchor(), observeWindows, publish)
            let registered = registry.Register("plan", "run", root)
            reached.Set()
            Assert.True(writer.Wait(TimeSpan.FromSeconds(15.0)))
            Assert.False(registered)
            Assert.False(File.Exists(Path.Combine(storage, "00000000000000000001.record")))
        finally Directory.Delete(dir, true)

// GH-164 AC-9: a concurrent replacement must not reach the verified callback.
[<Fact>]
let ``file root registry blocks concurrent Windows path replacement`` () =
    if OperatingSystem.IsWindows() then
        let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-race-" + Guid.NewGuid().ToString("N"))
        let storage = Path.Combine(dir, "registry")
        let root = Path.Combine(dir, "output")
        let moved = Path.Combine(dir, "moved")
        [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
        seed storage
        try
            let anchor = Anchor()
            let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
            let registry = Store(storage, anchor, observeWindows, publish, protectContents = fakeContentsProtection)
            Assert.True(registry.Register("plan", "run", root))
            let mutable replaced = false
            let mutable parentMoved = false
            let mutable invoked = false
            let used = registry.WithRoot("plan", "run", root, fun () ->
                invoked <- true
                let attempt = System.Threading.Tasks.Task.Run(fun () ->
                    try Directory.Move(root, moved); Directory.CreateDirectory(root) |> ignore; true
                    with :? IOException | :? UnauthorizedAccessException -> false)
                replaced <- attempt.GetAwaiter().GetResult()
                let parentAttempt = System.Threading.Tasks.Task.Run(fun () ->
                    try Directory.Move(dir, dir + "-moved"); Directory.Move(dir + "-moved", dir); true
                    with :? IOException | :? UnauthorizedAccessException -> false)
                parentMoved <- parentAttempt.GetAwaiter().GetResult()
                File.WriteAllText(Path.Combine(root, "output.txt"), "output")
                true)
            Assert.True(invoked)
            Assert.True(used)
            Assert.False(replaced)
            Assert.False(parentMoved)
        finally
            if Directory.Exists(dir + "-moved") && not (Directory.Exists(dir)) then Directory.Move(dir + "-moved", dir)
            Directory.Delete(dir, true)

// GH-164 AC-9: a pre-existing delete handle prevents acquiring a protected observation.
[<Fact>]
let ``file root registry refuses an already open Windows delete handle`` () =
    if OperatingSystem.IsWindows() then
        let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-share-" + Guid.NewGuid().ToString("N"))
        let storage = Path.Combine(dir, "registry")
        let root = Path.Combine(dir, "output")
        [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
        seed storage
        try
            use oldHandle = openForDelete(root, 0x10000u, 7u, 0n, 3u, 0x02200000u, 0n)
            Assert.False(oldHandle.IsInvalid)
            let anchor = Anchor()
            let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
            let registry = Store(storage, anchor, observeWindows, publish, protectContents = fakeContentsProtection)
            Assert.False(registry.Register("plan", "run", root))
            Assert.False(File.Exists(Path.Combine(storage, "00000000000000000001.record")))
        finally Directory.Delete(dir, true)

// GH-164 AC-9: the registry refuses Windows paths whose spelling can normalize to another name.
[<Fact>]
let ``file root registry refuses ambiguous Windows path forms`` () =
    if OperatingSystem.IsWindows() then
        for suffix in ["."; " "] do
            let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-form-" + Guid.NewGuid().ToString("N"))
            let storage = Path.Combine(dir, "registry")
            let root = Path.Combine(dir, "output")
            [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
            seed storage
            try
                let anchor = Anchor()
                let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
                let registry = Store(storage, anchor, observeWindows, publish, repositoryRoot = dir, protectContents = fakeContentsProtection)
                Assert.False(registry.Register("plan", "run", root + suffix))
                Assert.False(File.Exists(Path.Combine(storage, "00000000000000000001.record")))
            finally Directory.Delete(dir, true)

// GH-164 AC-9: actual Windows traversal rejects junctions, links and short aliases.
[<Fact>]
let ``file root registry rejects Windows links and aliases`` () =
    if OperatingSystem.IsWindows() then
        let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-alias-" + Guid.NewGuid().ToString("N"))
        let storage = Path.Combine(dir, "registry")
        let shortStorage = Path.Combine(dir, "registry-short")
        let target = Path.Combine(dir, "long-directory-name-for-output")
        let leaf = Path.Combine(target, "leaf")
        let junction = Path.Combine(dir, "junction")
        let symbolic = Path.Combine(dir, "symbolic")
        [storage; shortStorage; leaf] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
        seed storage
        seed shortStorage
        try
            let start = Diagnostics.ProcessStartInfo("cmd.exe")
            start.UseShellExecute <- false
            start.CreateNoWindow <- true
            for arg in ["/c"; "mklink"; "/J"; junction; target] do start.ArgumentList.Add(arg)
            use process = Diagnostics.Process.Start(start)
            Assert.True(process.WaitForExit(30000))
            Assert.Equal(0, process.ExitCode)
            let symlinkCreated =
                try Directory.CreateSymbolicLink(symbolic, target) |> ignore; true
                with :? IOException | :? UnauthorizedAccessException -> false
            try
                let anchor = Anchor()
                let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
                let registry = Store(storage, anchor, observeWindows, publish, repositoryRoot = dir, protectContents = fakeContentsProtection)
                Assert.False(registry.Register("plan", "junction", Path.Combine(junction, "leaf")))
                if symlinkCreated then Assert.False(registry.Register("plan", "symbolic", Path.Combine(symbolic, "leaf")))
                let buffer = StringBuilder(32768)
                let length = shortPath(leaf, buffer, uint32 buffer.Capacity)
                Assert.True(length > 0u && length < uint32 buffer.Capacity)
                let alias = buffer.ToString()
                if not (String.Equals(alias, leaf, StringComparison.OrdinalIgnoreCase)) then
                    let shortRegistry = Store(shortStorage, Anchor(), observeWindows, publish, repositoryRoot = dir, protectContents = fakeContentsProtection)
                    Assert.False(shortRegistry.Register("plan", "short", alias))
                Assert.True(registry.Register("plan", "registered", leaf))
                Assert.True(registry.WithRoot("plan", "registered", leaf.ToUpperInvariant(), fun () -> true))
                Assert.False(registry.Register("plan", "case-alias", leaf.ToUpperInvariant()))
            finally
                if symlinkCreated then Directory.Delete(symbolic)
                if Directory.Exists(junction) then Directory.Delete(junction)
        finally Directory.Delete(dir, true)

// GH-164 AC-9: UNC and drive-relative inputs do not reach the Windows root observer.
[<Fact>]
let ``file root registry refuses UNC and drive relative Windows paths`` () =
    if OperatingSystem.IsWindows() then
        for path in [ @"\\invalid-host\share\output"; "C:relative" ] do
            let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-root-" + Guid.NewGuid().ToString("N"))
            Directory.CreateDirectory(dir) |> ignore
            seed dir
            try
                let registry = Store(dir, Anchor(), observeWindows, (fun _ _ _ -> Durable), repositoryRoot = dir, protectContents = fakeContentsProtection)
                Assert.False(registry.Register("plan", "run", path))
                Assert.False(File.Exists(Path.Combine(dir, "00000000000000000001.record")))
            finally Directory.Delete(dir, true)

[<AttributeUsage(AttributeTargets.Method)>]
type RegistryCrashFactAttribute() as this =
    inherit FactAttribute()
    do
        let ci = not (String.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")))
        if not (MeasurementHost.PlatformProbe.ShouldRunPublishLockExperiment(OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable("GH164_REGISTRY_CRASH_EXPERIMENT") = "1", ci)) then
            this.Skip <- "registry crash experiment requires Windows, explicit opt-in and a non-CI environment"

// GH-164 AC-9: kill distinct registry processes at anchored write boundaries and restart in a new process.
[<RegistryCrashFact>]
let ``file root registry fences process termination`` () =
    let root = Path.Combine(Path.GetTempPath(), "gh164-registry-kill-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    let runtime = Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory()
    let dotnetRoot = Path.GetFullPath(Path.Combine(runtime, "..", "..", ".."))
    let dotnet = Path.Combine(dotnetRoot, "dotnet.exe")
    let fsi = Path.Combine(dotnetRoot, "sdk", "11.0.100", "FSharp", "fsi.dll")
    let mutable cleanable = true
    try
        Assert.True(File.Exists(fsi))
        for point in ["before-prepare"; "after-prepare"; "before-confirm"; "after-confirm"; "after-success"] do
            let caseDir = Path.Combine(root, point)
            let storage = Path.Combine(caseDir, "registry")
            let output = Path.Combine(caseDir, "output")
            [storage; output] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
            seed storage
            let stateFile = Path.Combine(caseDir, "head.json")
            let ownerFile = Path.Combine(caseDir, "owner.txt")
            let preparedFile = Path.Combine(caseDir, "prepared.json")
            let initial = { Host = "host"; Install = "install"; InitialHash = initialHash; Sequence = 0L; Hash = initialHash; Pending = false }
            File.WriteAllText(stateFile, System.Text.Json.JsonSerializer.Serialize(initial))
            let script = Path.Combine(caseDir, "child.fsx")
            let assembly = typeof<Head>.Assembly.Location.Replace("\\", "/")
            let source = [
                sprintf "#r %A" assembly
                "open System"
                "open System.IO"
                "open System.Text"
                "open System.Text.Json"
                "open System.Reflection"
                "open MeasurementHost.FileRootRegistry"
                sprintf "let stateFile = %A" (stateFile.Replace("\\", "/"))
                sprintf "let ownerFile = %A" (ownerFile.Replace("\\", "/"))
                sprintf "let preparedFile = %A" (preparedFile.Replace("\\", "/"))
                sprintf "let storage = %A" (storage.Replace("\\", "/"))
                sprintf "let output = %A" (output.Replace("\\", "/"))
                sprintf "let repository = %A" (caseDir.Replace("\\", "/"))
                "let phase = fsi.CommandLineArgs[1]"
                "let freeze () = printfn \"READY %d\" Environment.ProcessId; Console.Out.Flush(); Threading.Thread.Sleep(Threading.Timeout.Infinite)"
                "let write path text ="
                "    use stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read)"
                "    let bytes = Encoding.UTF8.GetBytes(text: string)"
                "    stream.Write(bytes, 0, bytes.Length); stream.Flush(true)"
                "let head () = JsonSerializer.Deserialize<Head>(File.ReadAllText(stateFile))"
                "let valid op saved owner prepared = saved = { op.Expected with Pending = true } && owner = op.Generation && prepared = op"
                "type Anchor() ="
                "    interface IRegistryAnchor with"
                "        member _.Read() ="
                "            let owner = if File.Exists(ownerFile) then Some(Guid.Parse(File.ReadAllText(ownerFile))) else None"
                "            Some { Head = head(); Owner = owner; HasOperations = owner.IsSome }"
                "        member _.Prepare(op) ="
                "            if phase = \"before-prepare\" then freeze()"
                "            if head() <> op.Expected then false"
                "            else"
                "                write ownerFile (op.Generation.ToString())"
                "                write preparedFile (JsonSerializer.Serialize(op))"
                "                write stateFile (JsonSerializer.Serialize({ op.Expected with Pending = true }))"
                "                if phase = \"after-prepare\" then freeze()"
                "                true"
                "        member _.Confirm(op) ="
                "            let saved = head()"
                "            let owner = Guid.Parse(File.ReadAllText(ownerFile))"
                "            let prepared = JsonSerializer.Deserialize<Operation>(File.ReadAllText(preparedFile))"
                "            if valid { op with Id = Guid.NewGuid() } saved owner prepared || valid op op.Expected owner prepared || valid op saved Guid.Empty prepared then failwith \"invalid confirmation accepted\""
                "            if not (valid op saved owner prepared) then false"
                "            else"
                "                if phase = \"before-confirm\" then freeze()"
                "                write stateFile (JsonSerializer.Serialize(op.Next))"
                "                if phase = \"after-confirm\" then freeze()"
                "                true"
                "let m = typeof<Head>.Assembly.GetType(\"MeasurementHost.FileRootRegistry\")"
                "let create = m.GetMethod(\"createWithProtection\", BindingFlags.Static ||| BindingFlags.NonPublic)"
                "let protection (_: string) = Some { new IDisposable with member _.Dispose() = () }"
                "let store = unbox<Store> (create.Invoke(null, [| box repository; box storage; box (Anchor() :> IRegistryAnchor); box protection |]))"
                "if phase = \"verify\" then printfn \"RESULT %s\" (if store.Read().IsNone then \"refused\" else \"accepted\")"
                "else"
                "    if not (store.Register(\"plan\", \"run\", output)) then failwith \"registration failed\""
                "    if phase = \"after-success\" then freeze()"
                "    failwith \"injection point not reached\"" ]
            File.WriteAllLines(script, source)
            let start phase =
                let info = Diagnostics.ProcessStartInfo(dotnet)
                for arg in ["exec"; fsi; "--exec"; script; phase] do info.ArgumentList.Add(arg)
                info.UseShellExecute <- false
                info.RedirectStandardOutput <- true
                info.RedirectStandardError <- true
                info.Environment["DOTNET_EnableDiagnostics"] <- "0"
                Diagnostics.Process.Start(info)
            use child = start point
            let errors = child.StandardError.ReadToEndAsync()
            try
                let ready = child.StandardOutput.ReadLineAsync()
                Assert.True(ready.Wait(TimeSpan.FromSeconds(60.0)), "registry did not reach the injection point")
                if isNull ready.Result then
                    Assert.True(child.WaitForExit(30000))
                    failwithf "registry exited at %s: %s" point (errors.GetAwaiter().GetResult())
                Assert.Equal(sprintf "READY %d" child.Id, ready.Result)
                child.Kill(true)
                Assert.True(child.WaitForExit(30000), "registry termination was not confirmed")
            finally
                try
                    if not child.HasExited then child.Kill(true)
                    if not (child.WaitForExit(30000)) then cleanable <- false
                with _ -> cleanable <- false; reraise()
            let persisted = System.Text.Json.JsonSerializer.Deserialize<Head>(File.ReadAllText(stateFile))
            let recordFile = Path.Combine(storage, "00000000000000000001.record")
            let markerFiles () = Directory.GetFiles(storage, ".registry-operation-*")
            let generationFiles () = Directory.GetFiles(storage, ".registry-generation-*")
            Assert.Single(generationFiles()) |> ignore
            Assert.Equal<byte>([| 1uy |], File.ReadAllBytes(generationFiles()[0]))
            let generation = Guid.ParseExact(Path.GetFileName(generationFiles()[0]).Substring(".registry-generation-".Length), "N")
            Assert.NotEqual(Guid.Empty, generation)
            Assert.Equal<byte>(MeasurementHost.FileBarrierLedger.bytes genesis, File.ReadAllBytes(Path.Combine(storage, "00000000000000000000.record")))
            let prepared = point <> "before-prepare"
            Assert.Equal(prepared, File.Exists(ownerFile))
            Assert.Equal(prepared, File.Exists(preparedFile))
            let hasRecord = point = "before-confirm" || point = "after-confirm" || point = "after-success"
            Assert.Equal(hasRecord, File.Exists(recordFile))
            Assert.Equal((if point = "after-success" then 0 else 1), markerFiles().Length)
            if point = "before-prepare" then Assert.Equal(initial, persisted)
            else
                let operation = System.Text.Json.JsonSerializer.Deserialize<Operation>(File.ReadAllText(preparedFile))
                Assert.Equal(operation.Generation, Guid.Parse(File.ReadAllText(ownerFile)))
                Assert.Equal(generation, operation.Generation)
                Assert.Equal(initial, operation.Expected)
                Assert.Equal(1L, operation.Next.Sequence)
                Assert.False(operation.Next.Pending)
                if point <> "after-success" then
                    Assert.Equal(".registry-operation-" + operation.Id.ToString("N"), Path.GetFileName(markerFiles()[0]))
                let expectedHead = if point = "after-confirm" || point = "after-success" then operation.Next else { operation.Expected with Pending = true }
                Assert.Equal(expectedHead, persisted)
                if hasRecord then
                    let bytes = File.ReadAllBytes(recordFile)
                    let record = System.Text.Json.JsonSerializer.Deserialize<Stored>(bytes)
                    Assert.Equal(1L, record.Sequence)
                    Assert.Equal(initial.Hash, record.PreviousHash)
                    Assert.Equal("plan", record.Root.Plan)
                    Assert.Equal("run", record.Root.Run)
                    Assert.Equal(output, record.Root.Path)
                    Assert.Equal(bytes, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(record))
                    Assert.Equal(operation.Next.Hash, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant())
            for marker in markerFiles() do Assert.Equal<byte>([| 1uy |], File.ReadAllBytes(marker))
            let snapshot () =
                [ stateFile; ownerFile; preparedFile ] @ (Directory.GetFiles(storage) |> Array.toList)
                |> List.filter File.Exists
                |> List.map (fun path -> path, File.ReadAllBytes(path))
                |> Map.ofList
            let beforeRestart = snapshot()
            use restarted = start "verify"
            let restartedOut = restarted.StandardOutput.ReadToEndAsync()
            let restartedErr = restarted.StandardError.ReadToEndAsync()
            if not (restarted.WaitForExit(60000)) then
                try restarted.Kill(true); if not (restarted.WaitForExit(30000)) then cleanable <- false
                with _ -> cleanable <- false; reraise()
                failwith "registry restart did not exit"
            Assert.True(restarted.ExitCode = 0, restartedErr.GetAwaiter().GetResult())
            Assert.Contains("RESULT refused", restartedOut.GetAwaiter().GetResult())
            Assert.Equal<Map<string, byte array>>(beforeRestart, snapshot())
    finally
        if cleanable then Directory.Delete(root, true)

// GH-164 AC-9: an inconsistent anchor operation owner cannot authorize an empty chain.
[<Fact>]
let ``file root registry refuses inconsistent anchor owner`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(dir) |> ignore
    seed dir
    try
        let anchor = Anchor(ForcedOwner = Some (Some (Guid.NewGuid())))
        let registry = Store(dir, anchor, (fun path -> observed path []), (fun _ _ _ -> Durable), protectContents = fakeContentsProtection)
        Assert.True(registry.Read().IsNone)
    finally Directory.Delete(dir, true)

// GH-164 AC-9: a registered root is used only while its observed handles remain held.
[<Fact>]
let ``file root registry holds the root during a verified callback`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
    let storage = Path.Combine(dir, "registry")
    let root = Path.Combine(dir, "output")
    [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
    seed storage
    try
        let anchor = Anchor()
        let mutable held = 0
        let observe path =
            held <- held + 1
            Some { Identity = path; Ancestors = []; Lease = { new IDisposable with member _.Dispose() = held <- held - 1 } }
        let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
        let registry = Store(storage, anchor, observe, publish, repositoryRoot = dir, protectContents = fakeContentsProtection)
        Assert.True(registry.Register("plan", "run", root))
        Assert.Equal(0, held)
        Assert.True(registry.WithRoot("plan", "run", "output", fun () -> held > 0))
        Assert.Equal(0, held)
        Assert.False(registry.WithRoot("other", "run", root, fun () -> true))
        Assert.False(registry.WithRoot("plan", "run", Path.Combine(dir, "other"), fun () -> true))
    finally Directory.Delete(dir, true)

// GH-164 AC-9: relative output paths resolve from the supplied repository root.
[<Fact>]
let ``file root registry resolves relative paths from repository root`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
    let storage = Path.Combine(dir, "registry")
    let root = Path.Combine(dir, "output")
    [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
    seed storage
    try
        let anchor = Anchor()
        let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
        let registry = Store(storage, anchor, (fun path -> observed path []), publish, repositoryRoot = dir, protectContents = fakeContentsProtection)
        Assert.True(registry.Register("plan", "run", "output"))
        Assert.Equal(root, registry.Read().Value.Head.Path)
    finally Directory.Delete(dir, true)

// GH-164 AC-9: a failed readback cannot be adopted by another registry instance.
[<Fact>]
let ``file root registry fences a lost readback`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
    let storage = Path.Combine(dir, "registry")
    let root = Path.Combine(dir, "output")
    [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
    seed storage
    try
        let anchor = Anchor(FailReadAfterConfirm = true)
        let observe path = observed path []
        let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
        let first = Store(storage, anchor, observe, publish, protectContents = fakeContentsProtection)
        Assert.False(first.Register("plan", "run", root))
        let restarted = Store(storage, anchor, observe, publish, protectContents = fakeContentsProtection)
        Assert.True(restarted.Read().IsNone)
    finally Directory.Delete(dir, true)

// GH-164 AC-9: confirmation alone does not replace a readback of the anchored head.
[<Fact>]
let ``file root registry refuses unconfirmed readback`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
    let storage = Path.Combine(dir, "registry")
    let root = Path.Combine(dir, "output")
    [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
    seed storage
    try
        let anchor = Anchor(ConfirmWithoutApply = true)
        let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
        let registry = Store(storage, anchor, (fun path -> observed path []), publish, protectContents = fakeContentsProtection)
        Assert.False(registry.Register("plan", "run", root))
        Assert.True(registry.Read().IsNone)
    finally Directory.Delete(dir, true)

// GH-164 AC-9: an anchor with operation history requires its intact generation marker.
[<Fact>]
let ``file root registry refuses missing or changed generation marker`` () =
    for damage in ["missing"; "changed"] do
        let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
        let storage = Path.Combine(dir, "registry")
        let root = Path.Combine(dir, "output")
        [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
        seed storage
        try
            let anchor = Anchor()
            let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
            let registry = Store(storage, anchor, (fun path -> observed path []), publish, protectContents = fakeContentsProtection)
            Assert.True(registry.Register("plan", "run", root))
            let marker = Directory.GetFiles(storage, ".registry-generation-*") |> Array.exactlyOne
            if damage = "missing" then File.Delete(marker) else File.WriteAllBytes(marker, [| 2uy |])
            Assert.True(registry.Read().IsNone, damage)
        finally Directory.Delete(dir, true)

// GH-164 AC-9: refused preparation or uncertain writes leave a persistent fence.
[<Fact>]
let ``file root registry fences refused and uncertain publication`` () =
    for fault in ["prepare"; "generation"; "operation"; "record"] do
        let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
        let storage = Path.Combine(dir, "registry")
        let root = Path.Combine(dir, "output")
        [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
        seed storage
        try
            let anchor = Anchor(RejectPrepare = (fault = "prepare"))
            let publish directory (name: string) (bytes: byte array) =
                File.WriteAllBytes(Path.Combine(directory, name), bytes)
                if (fault = "generation" && name.StartsWith(".registry-generation-")) ||
                   (fault = "operation" && name.StartsWith(".registry-operation-")) ||
                   (fault = "record" && name.EndsWith(".record")) then Uncertain else Durable
            let observe path = observed path []
            let registry = Store(storage, anchor, observe, publish, protectContents = fakeContentsProtection)
            Assert.False(registry.Register("plan", "run", root))
            if fault = "prepare" then Assert.False(File.Exists(Path.Combine(storage, "00000000000000000001.record")))
            Assert.True(registry.Read().IsNone, fault)
            Assert.True(Store(storage, anchor, observe, publish, protectContents = fakeContentsProtection).Read().IsNone, fault)
        finally Directory.Delete(dir, true)

// GH-164 AC-9: the production factory defaults to a refusing anchor.
[<Fact>]
let ``file root registry refusing default does not publish`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
    let storage = Path.Combine(dir, "registry")
    let root = Path.Combine(dir, "output")
    [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
    seed storage
    try
        let registry = refusing dir storage
        Assert.True(registry.Read().IsNone)
        Assert.False(registry.Register("plan", "run", root))
        Assert.Single(Directory.GetFileSystemEntries(storage)) |> ignore
    finally Directory.Delete(dir, true)

// GH-164 AC-9: a missing tail, extra pending file, or altered initial record fences the chain.
[<Fact>]
let ``file root registry refuses partial and missing files`` () =
    for damage in ["tail"; "pending"; "genesis"; "head"] do
        let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
        let storage = Path.Combine(dir, "registry")
        let root = Path.Combine(dir, "output")
        [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
        seed storage
        try
            let anchor = Anchor()
            let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
            let registry = Store(storage, anchor, (fun path -> observed path []), publish, protectContents = fakeContentsProtection)
            Assert.True(registry.Register("plan", "run", root))
            match damage with
            | "tail" -> File.Delete(Path.Combine(storage, "00000000000000000001.record"))
            | "pending" -> File.WriteAllBytes(Path.Combine(storage, ".pending"), [| 1uy |])
            | "genesis" ->
                let path = Path.Combine(storage, "00000000000000000000.record")
                let bytes = File.ReadAllBytes(path)
                bytes[0] <- bytes[0] ^^^ 1uy
                File.WriteAllBytes(path, bytes)
            | _ ->
                let path = Path.Combine(storage, "00000000000000000001.record")
                File.WriteAllText(path, File.ReadAllText(path).Replace("plan", "other"))
            Assert.True(registry.Read().IsNone, damage)
        finally Directory.Delete(dir, true)

// GH-164 AC-9: replacing a registered Windows directory changes its observed identity.
[<Fact>]
let ``file root registry refuses replaced Windows directory`` () =
    if OperatingSystem.IsWindows() then
        let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
        let storage = Path.Combine(dir, "registry")
        let root = Path.Combine(dir, "output")
        [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
        seed storage
        try
            let anchor = Anchor()
            let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
            let registry = Store(storage, anchor, observeWindows, publish, protectContents = fakeContentsProtection)
            Assert.True(registry.Register("plan", "run", root))
            Directory.Move(root, Path.Combine(dir, "original"))
            Directory.CreateDirectory(root) |> ignore
            Assert.True(registry.Read().IsNone)
        finally Directory.Delete(dir, true)

// GH-164 AC-9: empty registration identifiers are not valid registry records.
[<Fact>]
let ``file root registry refuses empty identifiers`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
    let storage = Path.Combine(dir, "registry")
    let root = Path.Combine(dir, "output")
    [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
    seed storage
    try
        let anchor = Anchor()
        let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
        let registry = Store(storage, anchor, (fun path -> observed path []), publish, protectContents = fakeContentsProtection)
        Assert.False(registry.Register("", "run", root))
        Assert.False(registry.Register("plan", " ", root))
    finally Directory.Delete(dir, true)

// GH-164 AC-9: first registration requires an empty existing output directory.
[<Fact>]
let ``file root registry refuses nonempty output`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
    let storage = Path.Combine(dir, "registry")
    let root = Path.Combine(dir, "output")
    [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
    seed storage
    File.WriteAllText(Path.Combine(root, "existing"), "data")
    try
        let anchor = Anchor()
        let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
        let registry = Store(storage, anchor, (fun path -> observed path []), publish, protectContents = fakeContentsProtection)
        Assert.False(registry.Register("plan", "run", root))
    finally Directory.Delete(dir, true)

// GH-164 AC-9: a directory without the provisioned initial record is not an empty registry.
[<Fact>]
let ``file root registry refuses missing initial record`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(dir) |> ignore
    try
        let anchor = Anchor()
        let registry = Store(dir, anchor, (fun path -> observed path []), (fun _ _ _ -> Durable), protectContents = fakeContentsProtection)
        Assert.True(registry.Read().IsNone)
    finally Directory.Delete(dir, true)

// GH-164 AC-9: a lost confirmation cannot be reinterpreted as success by another instance.
[<Fact>]
let ``file root registry fences lost confirmation`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
    let storage = Path.Combine(dir, "registry")
    let root = Path.Combine(dir, "output")
    [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
    seed storage
    try
        let anchor = Anchor(LoseConfirmation = true)
        let observe path = observed path []
        let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
        let first = Store(storage, anchor, observe, publish, protectContents = fakeContentsProtection)
        Assert.False(first.Register("plan", "run", root))
        let restarted = Store(storage, anchor, observe, publish, protectContents = fakeContentsProtection)
        Assert.True(restarted.Read().IsNone)
        Assert.False(restarted.Register("another", "run", root))
    finally Directory.Delete(dir, true)

// GH-164 AC-9: Windows registrations use identities obtained from actual directory handles.
[<Fact>]
let ``file root registry observes actual Windows directories`` () =
    if OperatingSystem.IsWindows() then
        let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
        let storage = Path.Combine(dir, "registry")
        let root = Path.Combine(dir, "output")
        [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
        seed storage
        try
            let anchor = Anchor()
            let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
            let registry = Store(storage, anchor, observeWindows, publish, protectContents = fakeContentsProtection)
            Assert.True(registry.Register("plan", "run", root))
            Assert.Equal(1, registry.Read().Value.Length)
        finally Directory.Delete(dir, true)

// GH-164 AC-9: the same or nested output root cannot be used for another run.
[<Fact>]
let ``file root registry refuses overlapping roots`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
    let storage = Path.Combine(dir, "registry")
    let root = Path.Combine(dir, "output")
    let nested = Path.Combine(root, "nested")
    [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
    seed storage
    try
        let anchor = Anchor()
        let observe (path: string) = observed (path.ToLowerInvariant()) (if path = nested then [root.ToLowerInvariant()] else [])
        let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
        let registry = Store(storage, anchor, observe, publish, protectContents = fakeContentsProtection)
        Assert.True(registry.Register("plan", "first", root))
        Assert.False(registry.Register("plan", "second", root))
        Assert.False(File.Exists(Path.Combine(storage, "00000000000000000002.record")))
        Directory.CreateDirectory(nested) |> ignore
        Assert.False(registry.Register("plan", "third", nested))
    finally Directory.Delete(dir, true)

// GH-164 AC-9: path traversal is refused before an output root can be registered.
[<Fact>]
let ``file root registry refuses path escape`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
    let storage = Path.Combine(dir, "registry")
    let inside = Path.Combine(dir, "inside")
    let outside = Path.Combine(dir, "outside")
    [storage; inside; outside] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
    try
        let anchor = Anchor()
        let observe path = observed path []
        let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
        seed storage
        let registry = Store(storage, anchor, observe, publish, protectContents = fakeContentsProtection)
        Assert.False(registry.Register("plan", "run", Path.Combine(inside, "..", "outside")))
    finally Directory.Delete(dir, true)

// GH-164 AC-9: the anchor's retained operation generation fences another process.
[<Fact>]
let ``file root registry refuses another generation`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
    let storage = Path.Combine(dir, "registry")
    let root = Path.Combine(dir, "output")
    [storage; root] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
    seed storage
    try
        let anchor = Anchor()
        let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
        let registry = Store(storage, anchor, (fun path -> observed path []), publish, protectContents = fakeContentsProtection)
        Assert.True(registry.Register("plan", "run", root))
        anchor.ForcedOwner <- Some (Some (Guid.NewGuid()))
        Assert.True(registry.Read().IsNone)
    finally Directory.Delete(dir, true)

// GH-164 AC-9: changing an earlier record must not be hidden by an unchanged tail.
[<Fact>]
let ``file root registry refuses modified earlier record`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
    let storage = Path.Combine(dir, "registry")
    let root1 = Path.Combine(dir, "output1")
    let root2 = Path.Combine(dir, "output2")
    [storage; root1; root2] |> List.iter (fun path -> Directory.CreateDirectory(path) |> ignore)
    seed storage
    try
        let anchor = Anchor()
        let observe path = observed path []
        let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
        let registry = Store(storage, anchor, observe, publish, protectContents = fakeContentsProtection)
        Assert.True(registry.Register("plan1", "run1", root1))
        Assert.True(registry.Register("plan2", "run2", root2))
        let first = Path.Combine(storage, "00000000000000000001.record")
        File.WriteAllText(first, File.ReadAllText(first).Replace("plan1", "planX"))
        Assert.True(registry.Read().IsNone)
    finally Directory.Delete(dir, true)

// GH-164 AC-9: a restarted reader must compare the persisted root with its current identity.
[<Fact>]
let ``file root registry revalidates identity after restart`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
    let storage = Path.Combine(dir, "registry")
    let root = Path.Combine(dir, "output")
    Directory.CreateDirectory(storage) |> ignore
    Directory.CreateDirectory(root) |> ignore
    seed storage
    try
        let anchor = Anchor()
        let mutable identity = "original"
        let observe _ = observed identity []
        let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
        let first = Store(storage, anchor, observe, publish, protectContents = fakeContentsProtection)
        Assert.True(first.Register("plan", "run", root))
        let restarted = Store(storage, anchor, observe, publish, protectContents = fakeContentsProtection)
        Assert.Equal(1, restarted.Read().Value.Length)
        identity <- "changed"
        Assert.True(restarted.Read().IsNone)
    finally Directory.Delete(dir, true)

// Remaining list item 11: the closing file of a registry generation names the head it closed at.
// It also names the generation, so a closing file copied to another generation's name does not close that generation.
let private closingText (generation: Guid) (sequence: int64) (hash: string) = sprintf "gh164-generation-closed-v1 registry %s %d %s\n" (generation.ToString("N")) sequence hash

let private withRegistry (action: string -> string -> (string -> byte array -> Publication) -> unit) =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-close-" + Guid.NewGuid().ToString("N"))
    let storage = Path.Combine(dir, "registry")
    Directory.CreateDirectory(storage) |> ignore
    seed storage
    let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
    try action dir storage (publish storage)
    finally Directory.Delete(dir, true)

let private outputRoot (dir: string) (name: string) =
    let root = Path.Combine(dir, name)
    Directory.CreateDirectory(root) |> ignore
    root

// Remaining list item 11: a registry generation that closed normally does not fence a later process, which reads the
// chain and registers another root. The later process is a store with another generation over an anchor that keeps no
// owner across processes, as HostChains does. An open generation, a damaged closing file, a closing file without its
// marker and a closed generation used again still refuse.
[<Fact>]
let ``a closed registry generation lets a later generation register`` () = withRegistry (fun dir storage _ ->
    let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
    let observe path = observed path []
    let first = Guid.NewGuid()
    let anchor = Anchor()
    let registry = Store(storage, anchor, observe, publish, protectContents = fakeContentsProtection, generation = first)
    Assert.True(registry.Register("plan", "run", outputRoot dir "output"))
    let later (generation: Guid) (state: Head) = Store(storage, Anchor(state), observe, publish, protectContents = fakeContentsProtection, generation = generation)
    Assert.True((later (Guid.NewGuid()) anchor.State).Read().IsNone, "an open generation was accepted")
    Assert.True(registry.Close(), "the generation did not close")
    let marker = Path.Combine(storage, ".registry-generation-" + first.ToString("N"))
    let closed = marker + ".closed"
    let closingText = closingText first
    Assert.Equal(closingText 1L anchor.State.Hash, File.ReadAllText closed)
    Assert.Equal(1, (later (Guid.NewGuid()) anchor.State).Read().Value.Length)
    // A closed generation reads and writes nothing more, closes once and is not used again by its process.
    Assert.True(registry.Read().IsNone, "a closed generation read the chain")
    Assert.False(registry.Register("plan", "other", outputRoot dir "closed-output"), "a closed generation registered a root")
    Assert.False(registry.Close(), "a closed generation closed again")
    // It stays closed without its closing file.
    let saved = File.ReadAllBytes closed
    File.Delete closed
    Assert.True(registry.Read().IsNone, "a closed generation read the chain without its closing file")
    File.WriteAllBytes(closed, saved)
    Assert.True((later first anchor.State).Read().IsNone, "a closed generation was used again")
    // Damaged closing files and markers refuse.
    let original = File.ReadAllBytes closed
    for damage, text in [ "sequence", closingText 0L anchor.State.Hash; "hash", closingText 1L (String.replicate 64 "e"); "unknown record", closingText 2L anchor.State.Hash
                          "genesis", closingText 0L initialHash + "x"; "format", (closingText 1L anchor.State.Hash).TrimEnd('\n')
                          "kind", (closingText 1L anchor.State.Hash).Replace("registry", "barrier") ] do
        File.WriteAllText(closed, text)
        Assert.True((later (Guid.NewGuid()) anchor.State).Read().IsNone, sprintf "a closing file with a changed %s was accepted" damage)
    File.WriteAllText(closed, (closingText 1L anchor.State.Hash).Replace(first.ToString("N"), Guid.NewGuid().ToString("N")))
    Assert.True((later (Guid.NewGuid()) anchor.State).Read().IsNone, "a closing file naming another generation was accepted")
    File.WriteAllBytes(closed, original)
    File.Delete closed
    Assert.True((later (Guid.NewGuid()) anchor.State).Read().IsNone, "a marker without its closing file was accepted")
    File.WriteAllBytes(closed, original)
    File.Delete marker
    Assert.True((later (Guid.NewGuid()) anchor.State).Read().IsNone, "a closing file without its marker was accepted")
    File.WriteAllBytes(marker, [| 1uy |])
    File.WriteAllBytes(marker, [| 2uy |])
    Assert.True((later (Guid.NewGuid()) anchor.State).Read().IsNone, "a changed marker of a closed generation was accepted")
    File.WriteAllBytes(marker, [| 1uy |])
    // A later generation registers another root, but not the same run or path again, and closes in turn.
    let second = Guid.NewGuid()
    let secondAnchor = Anchor(anchor.State)
    let next = Store(storage, secondAnchor, observe, publish, protectContents = fakeContentsProtection, generation = second)
    Assert.False(next.Register("plan", "run", outputRoot dir "again"), "the same run was registered again")
    Assert.True(next.Register("plan", "run-2", outputRoot dir "output-2"), "a later generation did not register")
    Assert.True((later (Guid.NewGuid()) secondAnchor.State).Read().IsNone, "the open second generation was accepted")
    Assert.True(next.Close(), "the second generation did not close")
    Assert.Equal(2, Directory.GetFiles(storage, ".registry-generation-*.closed").Length)
    Assert.Equal(2, (later (Guid.NewGuid()) secondAnchor.State).Read().Value.Length)
    // The first generation's closing file copied over the second's does not close the second, although the head it names
    // is in the chain.
    let secondClosed = Path.Combine(storage, ".registry-generation-" + second.ToString("N") + ".closed")
    let secondOriginal = File.ReadAllBytes secondClosed
    File.Copy(closed, secondClosed, true)
    Assert.True((later (Guid.NewGuid()) secondAnchor.State).Read().IsNone, "a closing file copied from another generation was accepted")
    File.WriteAllBytes(secondClosed, secondOriginal)
    Assert.Equal(2, (later (Guid.NewGuid()) secondAnchor.State).Read().Value.Length))

// Remaining list item 11: a registry generation closes only when nothing it did is uncertain and the anchor still holds
// the head it last confirmed; a store that wrote nothing has no marker, so closing it writes nothing.
[<Fact>]
let ``a registry generation closes only after confirmed writes`` () =
    let observe path = observed path []
    withRegistry (fun dir storage publish ->
        let registry = Store(storage, Anchor(), observe, (fun _ name bytes -> publish name bytes), protectContents = fakeContentsProtection, generation = Guid.NewGuid())
        Assert.True(registry.Close(), "a store that wrote nothing did not close")
        Assert.Empty(Directory.GetFiles(storage, ".registry-generation-*"))
        Assert.False(registry.Register("plan", "run", outputRoot dir "output"), "a closed store registered a root"))
    // A failure before any write blocks the store without a marker.
    withRegistry (fun dir storage publish ->
        let registry = Store(storage, Anchor(), observe, (fun _ name bytes -> publish name bytes), protectContents = fakeContentsProtection, generation = Guid.NewGuid())
        Assert.False(registry.Register("plan", "run", "relative-without-root"))
        Assert.False(registry.Close(), "a blocked store closed")
        Assert.Empty(Directory.GetFiles(storage, ".registry-generation-*")))
    withRegistry (fun dir storage publish ->
        let uncertain _ (name: string) bytes = publish name bytes |> ignore; (if name.EndsWith ".record" then Uncertain else Durable)
        let registry = Store(storage, Anchor(), observe, uncertain, protectContents = fakeContentsProtection, generation = Guid.NewGuid())
        Assert.False(registry.Register("plan", "run", outputRoot dir "output"))
        Assert.False(registry.Close(), "a generation with an uncertain write closed")
        Assert.Empty(Directory.GetFiles(storage, "*.closed")))
    withRegistry (fun dir storage publish ->
        let anchor = Anchor()
        let registry = Store(storage, anchor, observe, (fun _ name bytes -> publish name bytes), protectContents = fakeContentsProtection, generation = Guid.NewGuid())
        Assert.True(registry.Register("plan", "run", outputRoot dir "output"))
        let head = anchor.State
        anchor.ForceState({ head with Hash = String.replicate 64 "b" })
        Assert.False(registry.Close(), "a generation closed while the anchor held another head")
        anchor.ForceState(head)
        Assert.False(registry.Close(), "a generation closed after a refused close")
        Assert.Empty(Directory.GetFiles(storage, "*.closed")))
    for result in [ Uncertain; Failed ] do
        withRegistry (fun dir storage publish ->
            let closing _ (name: string) bytes = publish name bytes |> ignore; (if name.EndsWith ".closed" then result else Durable)
            let registry = Store(storage, Anchor(), observe, closing, protectContents = fakeContentsProtection, generation = Guid.NewGuid())
            Assert.True(registry.Register("plan", "run", outputRoot dir "output"))
            Assert.False(registry.Close(), sprintf "a %A closing publication closed the generation" result)
            Assert.True(registry.Read().IsNone, "a generation read after a failed close"))
