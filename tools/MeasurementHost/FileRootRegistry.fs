module MeasurementHost.FileRootRegistry

open System
open System.IO
open System.Security.Cryptography
open System.Text.Json
open MeasurementHost.FormalAttempt

type Root = { Plan: string; Run: string; Path: string; Identity: string; Ancestors: string list }
type Stored = { Sequence: int64; PreviousHash: string; Root: Root }
type Head = { Sequence: int64; Hash: string; Pending: bool }
type Operation = { Generation: Guid; Id: Guid; Expected: Head; Next: Head }
type IRegistryAnchor =
    abstract Read: unit -> Head option
    abstract Prepare: Operation -> bool
    abstract Confirm: Operation -> bool

type RefusingAnchor() =
    interface IRegistryAnchor with
        member _.Read() = None
        member _.Prepare(_) = false
        member _.Confirm(_) = false

let internal observeWindows (_: string) : (string * string list) option = None

type Store internal (directory: string, anchor: IRegistryAnchor, observe: string -> (string * string list) option, publish: string -> string -> byte array -> Publication) =
    let gate = obj()
    let name sequence = sprintf "%020d.record" sequence
    let hash (bytes: byte array) = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()
    let overlaps (a: Root) (b: Root) =
        (a.Plan = b.Plan && a.Run = b.Run) || a.Identity = b.Identity ||
        List.contains a.Identity b.Ancestors || List.contains b.Identity a.Ancestors ||
        String.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase) ||
        a.Path.StartsWith(b.Path.TrimEnd(Path.DirectorySeparatorChar) + string Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
        b.Path.StartsWith(a.Path.TrimEnd(Path.DirectorySeparatorChar) + string Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
    let read () =
        try
            match anchor.Read() with
            | Some head when not head.Pending && head.Sequence >= 0L ->
                let mutable previous = String.replicate 64 "0"
                let roots = ResizeArray<Root>()
                let entries = Directory.GetFileSystemEntries(directory)
                if int64 entries.Length <> head.Sequence then failwith "unexpected files"
                for sequence in 1L .. head.Sequence do
                    let bytes = File.ReadAllBytes(Path.Combine(directory, name sequence))
                    if bytes.Length > 16384 then failwith "record too large"
                    let record = JsonSerializer.Deserialize<Stored>(bytes)
                    if record.Sequence <> sequence || record.PreviousHash <> previous || JsonSerializer.SerializeToUtf8Bytes(record) <> bytes then failwith "invalid record"
                    previous <- hash bytes
                    roots.Add(record.Root)
                let identitiesMatch = roots |> Seq.forall (fun root -> observe root.Path = Some(root.Identity, root.Ancestors))
                if head.Hash = previous && identitiesMatch then Some (List.ofSeq roots) else None
            | _ -> None
        with _ -> None
    member _.Read() : Root list option = lock gate read
    member _.Register(plan: string, run: string, path: string) = lock gate (fun () ->
        try
            let validPath = not (String.IsNullOrWhiteSpace path) && not (path.Split([| '/'; '\\' |]) |> Array.exists (fun part -> part = ".."))
            match read(), anchor.Read(), (if validPath then observe path else None) with
            | Some roots, Some head, Some (identity, ancestors) ->
                let root = { Plan = plan; Run = run; Path = Path.GetFullPath(path); Identity = identity; Ancestors = ancestors }
                let record = { Sequence = head.Sequence + 1L; PreviousHash = head.Hash; Root = root }
                let bytes = JsonSerializer.SerializeToUtf8Bytes(record)
                let next = { Sequence = head.Sequence + 1L; Hash = hash bytes; Pending = false }
                let operation = { Generation = Guid.NewGuid(); Id = Guid.NewGuid(); Expected = head; Next = next }
                not (roots |> List.exists (overlaps root)) && anchor.Prepare(operation) && publish directory (name next.Sequence) bytes = Durable && anchor.Confirm(operation)
            | _ -> false
        with _ -> false)
