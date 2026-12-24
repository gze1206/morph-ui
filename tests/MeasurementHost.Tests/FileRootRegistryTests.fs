module MeasurementHost.FileRootRegistryTests

open System
open System.IO
open Xunit
open MeasurementHost.FormalAttempt
open MeasurementHost.FileRootRegistry
open MeasurementHost.CleanupBarrier

let private genesis: MeasurementHost.CleanupBarrier.Record = { Sequence = 0L; PreviousHash = ""; Event = Genesis(Registry, "host", "install") }
let private initialHash = recordHash genesis
let private seed directory = File.WriteAllBytes(Path.Combine(directory, "00000000000000000000.record"), MeasurementHost.FileBarrierLedger.bytes genesis)

let private observed identity ancestors =
    Some { Identity = identity; Ancestors = ancestors; Lease = { new IDisposable with member _.Dispose() = () } }

type private Anchor() =
    let mutable state = { Host = "host"; Install = "install"; InitialHash = initialHash; Sequence = 0L; Hash = initialHash; Pending = false }
    let mutable owner = None
    let mutable prepared = None
    member val LoseConfirmation = false with get, set
    interface IRegistryAnchor with
        member _.Read() = Some { Head = state; Owner = owner; HasOperations = owner.IsSome }
        member _.Prepare op =
            if state <> op.Expected || (owner.IsSome && owner <> Some op.Generation) then false
            else owner <- Some op.Generation; prepared <- Some op; state <- { state with Pending = true }; true
        member this.Confirm op =
            if state <> { op.Expected with Pending = true } || prepared <> Some op then false
            else state <- op.Next; prepared <- None; not this.LoseConfirmation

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
        Directory.CreateDirectory(nested) |> ignore
        Assert.False(registry.Register("plan", "second", root))
        Assert.False(registry.Register("plan", "third", nested))
    finally Directory.Delete(dir, true)

// GH-164 AC-9: path traversal is refused before an output root can be registered.
[<Fact>]
let ``file root registry refuses path escape`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(dir) |> ignore
    try
        let anchor = Anchor()
        let observe path = observed path []
        let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
        seed dir
        let registry = Store(dir, anchor, observe, publish)
        Assert.False(registry.Register("plan", "run", Path.Combine("..", "outside")))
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
