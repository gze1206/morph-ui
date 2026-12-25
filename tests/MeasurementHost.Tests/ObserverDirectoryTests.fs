module MeasurementHost.ObserverDirectoryTests

open System
open System.IO
open System.Threading.Tasks
open Xunit
open MeasurementHost.ObserverDirectory

// GH-164 AC-9: competing creates have one winner, and the winner cannot be replaced.
[<Fact>]
let ``observer directory creates one immutable sequence`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-observer-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        let store = DirectoryLog(root)
        let attempts = [| for i in 1..20 -> Task.Run(fun () -> store.TryCreate(1L, [| byte i |])) |]
        Task.WaitAll(attempts |> Array.map (fun x -> x :> Task))
        Assert.Equal(1, attempts |> Array.filter (fun x -> x.Result) |> Array.length)
        match store.Read(1L) with
        | Found bytes ->
            Assert.Single(bytes) |> ignore
            Assert.False(store.TryCreate(1L, [| 99uy |]))
            Assert.Equal<byte>(bytes, match store.Read(1L) with Found again -> again | _ -> [||])
        | _ -> failwith "created record missing"
    finally Directory.Delete(root, true)

// GH-164 AC-9: an occupied incomplete entry is not treated as an absent sequence.
[<Fact>]
let ``observer directory refuses incomplete entries`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-observer-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(Path.Combine(root, "00000000000000000001")) |> ignore
    try
        let store = DirectoryLog(root)
        Assert.Equal(Corrupt, store.Read(1L))
        Assert.False(store.TryCreate(1L, [| 1uy |]))
        Assert.Equal(Missing, store.Read(2L))
    finally Directory.Delete(root, true)

// GH-164 AC-9: damaged bytes and invalid sequences fail closed.
[<Fact>]
let ``observer directory detects damaged data`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-observer-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        let store = DirectoryLog(root)
        Assert.False(store.TryCreate(0L, [| 1uy |]))
        Assert.Equal(Corrupt, store.Read(0L))
        Assert.True(store.TryCreate(1L, [| 1uy; 2uy |]))
        let entry = Path.Combine(root, "00000000000000000001", "entry")
        let bytes = File.ReadAllBytes(entry)
        bytes[0] <- 99uy
        File.WriteAllBytes(entry, bytes)
        Assert.Equal(Corrupt, store.Read(1L))
    finally Directory.Delete(root, true)
