module MeasurementHost.FileRootRegistryTests

open System
open System.IO
open Xunit
open MeasurementHost.FormalAttempt
open MeasurementHost.FileRootRegistry

type private Anchor() =
    let mutable state = { Sequence = 0L; Hash = String.replicate 64 "0"; Pending = false }
    interface IRegistryAnchor with
        member _.Read() = Some state
        member _.Prepare op = if state <> op.Expected then false else state <- { state with Pending = true }; true
        member _.Confirm op = if state <> { op.Expected with Pending = true } then false else state <- op.Next; true

// GH-164 AC-9: a registered root can be read and the same run cannot be registered twice.
[<Fact>]
let ``file root registry registers reads and rejects duplicate runs`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(dir) |> ignore
    try
        let anchor = Anchor()
        let observe path = Some (path, [])
        let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
        let storage = Path.Combine(dir, "registry")
        Directory.CreateDirectory(storage) |> ignore
        let registry = Store(storage, anchor, observe, publish)
        let root = Path.Combine(dir, "output")
        Directory.CreateDirectory(root) |> ignore
        Assert.True(registry.Register("plan", "run", root))
        Assert.Equal(1, registry.Read().Value.Length)
        Assert.False(registry.Register("plan", "run", root))
    finally Directory.Delete(dir, true)

// GH-164 AC-9: a restarted reader must compare the persisted root with its current identity.
[<Fact>]
let ``file root registry revalidates identity after restart`` () =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-registry-" + Guid.NewGuid().ToString("N"))
    let storage = Path.Combine(dir, "registry")
    let root = Path.Combine(dir, "output")
    Directory.CreateDirectory(storage) |> ignore
    Directory.CreateDirectory(root) |> ignore
    try
        let anchor = Anchor()
        let mutable identity = "original"
        let observe _ = Some (identity, [])
        let publish directory name (bytes: byte array) = File.WriteAllBytes(Path.Combine(directory, name), bytes); Durable
        let first = Store(storage, anchor, observe, publish)
        Assert.True(first.Register("plan", "run", root))
        let restarted = Store(storage, anchor, observe, publish)
        Assert.Equal(1, restarted.Read().Value.Length)
        identity <- "changed"
        Assert.True(restarted.Read().IsNone)
    finally Directory.Delete(dir, true)
