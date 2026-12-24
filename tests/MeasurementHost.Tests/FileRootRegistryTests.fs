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

type private Anchor() =
    let mutable state = { Host = "host"; Install = "install"; InitialHash = initialHash; Sequence = 0L; Hash = initialHash; Pending = false }
    let mutable owner = None
    let mutable prepared = None
    let mutable readFailurePending = false
    member val LoseConfirmation = false with get, set
    member val RejectPrepare = false with get, set
    member val ConfirmWithoutApply = false with get, set
    member val FailReadAfterConfirm = false with get, set
    member val ForcedOwner: Guid option option = None with get, set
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
        let registry = Store(storage, anchor, observe, publish)
        let root = Path.Combine(dir, "output")
        Directory.CreateDirectory(root) |> ignore
        Assert.True(registry.Register("plan", "run", root))
        Assert.Equal(1, registry.Read().Value.Length)
        Assert.False(registry.Register("plan", "run", root))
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
            let registry = create dir storage anchor
            Assert.True(registry.Register("plan", "run", root))
            let roots = registry.Read().Value
            Assert.Single(roots) |> ignore
            Assert.Equal(root, roots.Head.Path)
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
            let registry = Store(storage, anchor, observeWindows, publish)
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
            let registry = Store(storage, anchor, observeWindows, publish)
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
                let registry = Store(storage, anchor, observeWindows, publish, repositoryRoot = dir)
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
                let registry = Store(storage, anchor, observeWindows, publish, repositoryRoot = dir)
                Assert.False(registry.Register("plan", "junction", Path.Combine(junction, "leaf")))
                if symlinkCreated then Assert.False(registry.Register("plan", "symbolic", Path.Combine(symbolic, "leaf")))
                let buffer = StringBuilder(32768)
                let length = shortPath(leaf, buffer, uint32 buffer.Capacity)
                Assert.True(length > 0u && length < uint32 buffer.Capacity)
                let alias = buffer.ToString()
                if not (String.Equals(alias, leaf, StringComparison.OrdinalIgnoreCase)) then
                    let shortRegistry = Store(shortStorage, Anchor(), observeWindows, publish, repositoryRoot = dir)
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
                let registry = Store(dir, Anchor(), observeWindows, (fun _ _ _ -> Durable), repositoryRoot = dir)
                Assert.False(registry.Register("plan", "run", path))
                Assert.False(File.Exists(Path.Combine(dir, "00000000000000000001.record")))
            finally Directory.Delete(dir, true)

// GH-164 AC-9: an inconsistent anchor operation owner cannot authorize an empty chain.
[<Fact>]
let ``file root registry refuses inconsistent anchor owner`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(dir) |> ignore
    seed dir
    try
        let anchor = Anchor(ForcedOwner = Some (Some (Guid.NewGuid())))
        let registry = Store(dir, anchor, (fun path -> observed path []), (fun _ _ _ -> Durable))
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
        let registry = Store(storage, anchor, observe, publish, repositoryRoot = dir)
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
        let registry = Store(storage, anchor, (fun path -> observed path []), publish, repositoryRoot = dir)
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
        let first = Store(storage, anchor, observe, publish)
        Assert.False(first.Register("plan", "run", root))
        let restarted = Store(storage, anchor, observe, publish)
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
        let registry = Store(storage, anchor, (fun path -> observed path []), publish)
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
            let registry = Store(storage, anchor, (fun path -> observed path []), publish)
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
            let registry = Store(storage, anchor, observe, publish)
            Assert.False(registry.Register("plan", "run", root))
            if fault = "prepare" then Assert.False(File.Exists(Path.Combine(storage, "00000000000000000001.record")))
            Assert.True(registry.Read().IsNone, fault)
            Assert.True(Store(storage, anchor, observe, publish).Read().IsNone, fault)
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
            let registry = Store(storage, anchor, (fun path -> observed path []), publish)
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
            let registry = Store(storage, anchor, observeWindows, publish)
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
        let registry = Store(storage, anchor, (fun path -> observed path []), publish)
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
        let registry = Store(storage, anchor, (fun path -> observed path []), publish)
        Assert.False(registry.Register("plan", "run", root))
    finally Directory.Delete(dir, true)

// GH-164 AC-9: a directory without the provisioned initial record is not an empty registry.
[<Fact>]
let ``file root registry refuses missing initial record`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(dir) |> ignore
    try
        let anchor = Anchor()
        let registry = Store(dir, anchor, (fun path -> observed path []), (fun _ _ _ -> Durable))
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
        let first = Store(storage, anchor, observe, publish)
        Assert.False(first.Register("plan", "run", root))
        let restarted = Store(storage, anchor, observe, publish)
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
            let registry = Store(storage, anchor, observeWindows, publish)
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
        let registry = Store(storage, anchor, observe, publish)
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
        let registry = Store(storage, anchor, observe, publish)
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
        let registry = Store(storage, anchor, (fun path -> observed path []), publish)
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
        let registry = Store(storage, anchor, observe, publish)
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
        let first = Store(storage, anchor, observe, publish)
        Assert.True(first.Register("plan", "run", root))
        let restarted = Store(storage, anchor, observe, publish)
        Assert.Equal(1, restarted.Read().Value.Length)
        identity <- "changed"
        Assert.True(restarted.Read().IsNone)
    finally Directory.Delete(dir, true)
