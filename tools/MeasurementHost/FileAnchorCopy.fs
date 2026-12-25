module MeasurementHost.FileAnchorCopy

open System
open System.IO
open System.Text
open System.Security.Cryptography
open MeasurementHost.AnchorService
open MeasurementHost.FormalAttempt

let private validHead (head: LogHead) =
    not (isNull (box head)) && head.Sequence >= 0L && not (isNull head.Hash) && head.Hash.Length = 64 &&
    (head.Hash |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))

let private validEntry (head: LogHead) (entry: GenerationEntry) =
    not (isNull (box entry)) && validHead entry.BasedOn && validHead entry.Previous && validHead entry.Head &&
    entry.Generation > 0L && entry.BasedOn = head && entry.Previous.Sequence < Int64.MaxValue &&
    entry.Head.Sequence = entry.Previous.Sequence + 1L && (entry.Fenced || entry.Previous = head)

let private body (entry: GenerationEntry) =
    use output = new MemoryStream()
    use writer = new BinaryWriter(output, UTF8Encoding(false, true), true)
    let writeHead (head: LogHead) = writer.Write(head.Sequence); writer.Write(head.Hash)
    writer.Write(1uy)
    writeHead entry.BasedOn
    writeHead entry.Previous
    writeHead entry.Head
    writer.Write(entry.Generation)
    writer.Write(if entry.Fenced then 1uy else 0uy)
    writer.Flush()
    output.ToArray()

let private encode entry =
    let value = body entry
    Array.append value (SHA256.HashData value)

let private decode (bytes: byte array) =
    try
        if isNull bytes || bytes.Length < 33 || bytes.Length > 4096 then None else
        let value = bytes[..bytes.Length-33]
        let checksum = bytes[bytes.Length-32..]
        if not (CryptographicOperations.FixedTimeEquals(SHA256.HashData value, checksum)) then None else
        use input = new MemoryStream(value)
        use reader = new BinaryReader(input, UTF8Encoding(false, true), true)
        let readHead () = { Sequence = reader.ReadInt64(); Hash = reader.ReadString() }
        if reader.ReadByte() <> 1uy then None else
        let basedOn = readHead ()
        let previous = readHead ()
        let head = readHead ()
        let generation = reader.ReadInt64()
        let fenced = match reader.ReadByte() with 0uy -> false | 1uy -> true | _ -> failwith "invalid fence"
        let entry = { BasedOn = basedOn; Previous = previous; Head = head; Generation = generation; Fenced = fenced }
        if input.Position <> input.Length || encode entry <> bytes then None else Some entry
    with _ -> None

let private name sequence = sprintf "%020d.record" sequence

// The initial head is externally supplied; this type does not establish virgin state or protect the directory.
type Store internal (directory: string, initial: LogHead, publish: string -> string -> byte array -> Publication) =
    let gate = obj()
    let mutable blocked = false
    let read () =
        try
            if blocked || String.IsNullOrWhiteSpace directory || not (Path.IsPathFullyQualified directory) || not (validHead initial) || isNull (box publish) then None else
            let paths = Directory.GetFileSystemEntries(directory) |> Array.sortWith (fun left right -> StringComparer.Ordinal.Compare(left, right))
            let mutable current = initial
            let mutable fenced = false
            let mutable valid = true
            let mutable last = None
            for path in paths do
                if fenced || (File.GetAttributes(path) &&& (FileAttributes.Directory ||| FileAttributes.ReparsePoint)) <> enum 0 then valid <- false
                else
                    match if FileInfo(path).Length > 4096L then None else decode (File.ReadAllBytes path) with
                    | Some entry when validEntry current entry && Path.GetFileName(path) = name entry.Head.Sequence ->
                        current <- entry.Head
                        fenced <- entry.Fenced
                        last <- Some entry
                    | _ -> valid <- false
            if valid then Some(current, fenced, last) else None
        with _ -> None
    interface IGenerationCopy with
        member _.ReadHead() = lock gate (fun () ->
            match read () with
            | Some(head, false, _) -> Some head
            | _ -> blocked <- true; None)
        member _.Append(entry) = lock gate (fun () ->
            try
                match read () with
                | Some(current, false, _) when validEntry current entry ->
                    if publish directory (name entry.Head.Sequence) (encode entry) <> Durable then
                        blocked <- true
                        false
                    else
                        match read () with
                        | Some(head, fenced, last) when head = entry.Head && fenced = entry.Fenced && last = Some entry -> true
                        | _ -> blocked <- true; false
                | _ -> blocked <- true; false
            with _ -> blocked <- true; false)

    interface IDecisionCopy with
        member _.ReadDecisions() = None
        member _.AppendDecision(_) = false

// Production publication remains explicit; no formal runner uses this store.
let create directory initial = Store(directory, initial, FilePublication.Publish) :> IGenerationCopy
