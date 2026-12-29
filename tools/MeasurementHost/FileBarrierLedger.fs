module MeasurementHost.FileBarrierLedger

open System
open System.IO
open System.Text
open MeasurementHost.CleanupBarrier
open MeasurementHost.FormalAttempt

// The service must retain every operation and its process generation until authorized recovery.
type AnchorView = { Head: Anchor; Owner: Guid option; HasOperations: bool }
type Operation = { Generation: Guid; Id: Guid; Expected: Anchor; Record: Record }
type IBarrierAnchor =
    abstract Read: unit -> AnchorView option
    abstract Prepare: Operation -> bool
    abstract Confirm: Operation -> bool

type RefusingAnchor() =
    interface IBarrierAnchor with
        member _.Read() = None
        member _.Prepare(_) = false
        member _.Confirm(_) = false

let internal bytes (record: Record) =
    use stream = new MemoryStream()
    use writer = new BinaryWriter(stream, UTF8Encoding(false, true), true)
    writer.Write(record.Sequence)
    writer.Write(record.PreviousHash)
    match record.Event with
    | Genesis(kind, host, install) -> writer.Write(0uy); writer.Write(if kind = Barrier then 0uy else 1uy); writer.Write(host); writer.Write(install)
    | Active a -> writer.Write(1uy); writer.Write(a.Token); writer.Write(a.PlanId); writer.Write(a.RunId); writer.Write(a.Series); writer.Write(a.Attempt); writer.Write(a.Group); writer.Write(a.Isolation)
    | Resolved(token, resolution) -> writer.Write(2uy); writer.Write(token); writer.Write(if resolution = NotStarted then 0uy else 1uy)
    writer.Flush()
    stream.ToArray()

let internal decode (data: byte array) =
    if data.Length > 16384 then failwith "record too large"
    use stream = new MemoryStream(data)
    use reader = new BinaryReader(stream, UTF8Encoding(false, true))
    let sequence = reader.ReadInt64()
    let previous = reader.ReadString()
    let event =
        match reader.ReadByte() with
        | 0uy ->
            let kind = match reader.ReadByte() with 0uy -> Barrier | 1uy -> Registry | _ -> failwith "invalid kind"
            Genesis(kind, reader.ReadString(), reader.ReadString())
        | 1uy -> Active { Token = reader.ReadString(); PlanId = reader.ReadString(); RunId = reader.ReadString(); Series = reader.ReadString(); Attempt = reader.ReadInt32(); Group = reader.ReadString(); Isolation = reader.ReadString() }
        | 2uy ->
            let token = reader.ReadString()
            let evidence = match reader.ReadByte() with 0uy -> NotStarted | 1uy -> IsolationEnded | _ -> failwith "invalid evidence"
            Resolved(token, evidence)
        | _ -> failwith "invalid event"
    let record = { Sequence = sequence; PreviousHash = previous; Event = event }
    if stream.Position <> stream.Length || bytes record <> data then failwith "noncanonical record"
    record

let private name sequence = sprintf "%020d.record" sequence

/// Remaining list item 11: the closing file of a closed process generation, `<marker>.closed`, holds this ASCII line: the
/// format, the chain kind, the generation in 32 lowercase hex digits and the head the generation closed at. The generation
/// binds the file to its marker, so a closing file copied to another generation's name does not close that generation.
let internal closingBytes (kind: string) (generation: string) (sequence: int64) (hash: string) =
    Encoding.ASCII.GetBytes(sprintf "gh164-generation-closed-v1 %s %s %d %s\n" kind generation sequence hash)

/// Reads a marker or closing file of at most 16 KiB, the bound record files also have; a larger file refuses unread.
let internal readSmall (path: string) =
    // Reads at most one byte past the bound from one open stream, so a file that grows after it was opened is also refused
    // without reading more.
    use stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
    let buffer = Array.zeroCreate<byte> 16385
    let mutable total = 0
    let mutable reading = true
    while reading && total < buffer.Length do
        let count = stream.Read(buffer, total, buffer.Length - total)
        if count = 0 then reading <- false else total <- total + count
    if total > 16384 then failwith "file too large"
    Array.sub buffer 0 total

/// Whether a marker name is `<prefix><32 lowercase hex digits>`, the name a generation's marker has.
let internal generationMarker (prefix: string) (fileName: string) =
    fileName.StartsWith(prefix, StringComparison.Ordinal) &&
    (match Guid.TryParseExact(fileName.Substring(prefix.Length), "N") with
     | true, id -> fileName = prefix + id.ToString("N")
     | _ -> false)

// Exclusive host lock, protected directory identity and access control are caller prerequisites.
type Store internal (directory: string, anchor: IBarrierAnchor, publish: string -> string -> byte array -> Publication) =
    let gate = obj()
    let generation = Guid.NewGuid()
    let generationName = ".barrier-generation-" + generation.ToString("N")
    let closedName = generationName + ".closed"
    let mutable marked = false
    let mutable blocked = false
    let read () =
        try
            if blocked || String.IsNullOrWhiteSpace directory || isNull (box anchor) then None
            else
                match anchor.Read() with
                | None -> None
                | Some view when not view.HasOperations || view.Owner = Some generation ->
                    let state = view.Head
                    let paths = Directory.GetFileSystemEntries(directory)
                    let mutable markerSeen = false
                    let previous = Collections.Generic.List<string>()
                    let closings = Collections.Generic.Dictionary<string, byte array>()
                    let records =
                        paths |> Array.choose (fun path ->
                            if (File.GetAttributes(path) &&& (FileAttributes.Directory ||| FileAttributes.ReparsePoint)) <> enum 0 then failwith "invalid entry"
                            let fileName = Path.GetFileName(path)
                            if fileName = generationName then
                                if readSmall path <> [| 1uy |] then failwith "invalid generation marker"
                                markerSeen <- true
                                None
                            // Remaining list item 11: a marker of an earlier generation, and the closing file of a closed one.
                            elif generationMarker ".barrier-generation-" fileName then
                                if readSmall path <> [| 1uy |] then failwith "invalid generation marker"
                                previous.Add fileName
                                None
                            elif fileName.EndsWith(".closed", StringComparison.Ordinal) && generationMarker ".barrier-generation-" (fileName.Substring(0, fileName.Length - ".closed".Length)) then
                                closings[fileName.Substring(0, fileName.Length - ".closed".Length)] <- readSmall path
                                None
                            else
                                let record = decode (File.ReadAllBytes(path))
                                if Path.GetFileName(path) <> name record.Sequence then failwith "invalid name"
                                Some record) |> Array.sortBy (fun r -> r.Sequence) |> Array.toList
                    if markerSeen <> marked then failwith "generation marker mismatch"
                    // An earlier generation must have closed at a head that is in the chain; an open or damaged one refuses,
                    // and so does a closing file without its marker.
                    for marker in closings.Keys do
                        if not (previous.Contains marker) then failwith "closing file without marker"
                    for marker in previous do
                        match closings.TryGetValue marker with
                        | true, text when records |> List.exists (fun r -> closingBytes "barrier" (marker.Substring(".barrier-generation-".Length)) r.Sequence (recordHash r) = text) -> ()
                        | _ -> failwith "open or damaged generation"
                    match inspect (Some state) records with
                    | None -> None
                    | Some result -> Some(state, records, result)
                | _ -> None
        with _ -> None
    interface IBarrierLedger with
        member _.Inspect() = lock gate (fun () -> read() |> Option.map (fun (_, _, result) -> result))
        member _.Publish event = lock gate (fun () ->
            try
                match read() with
                | None -> Failed
                | Some(state, records, _) when state.Sequence < Int64.MaxValue ->
                    let record = { Sequence = state.Sequence + 1L; PreviousHash = state.Hash; Event = event }
                    let target = { state with Sequence = record.Sequence; Hash = recordHash record }
                    let operation = { Generation = generation; Id = Guid.NewGuid(); Expected = state; Record = record }
                    if inspect (Some target) (records @ [record]) |> Option.isNone then Failed
                    elif not marked && publish directory generationName [| 1uy |] <> Durable then blocked <- true; Uncertain
                    else
                        marked <- true
                        if not (anchor.Prepare(operation)) then blocked <- true; Uncertain
                        else
                            match publish directory (name record.Sequence) (bytes record) with
                            | Durable when anchor.Confirm(operation) ->
                                match read() with
                                | Some(after, _, _) when after = target -> Durable
                                | _ -> blocked <- true; Uncertain
                            | _ -> blocked <- true; Uncertain
                | _ -> Failed
            with _ -> blocked <- true; Uncertain)
    /// Remaining list item 10: the attempt numbers of a plan, run and series that have an `active` record in the verified
    /// chain, the anchored history of the attempts that launched children. None when the chain does not read.
    member internal _.ActiveAttempts(planId: string, runId: string, series: string) : Set<int> option = lock gate (fun () ->
        read () |> Option.map (fun (_, records, _) ->
            records |> List.choose (fun r ->
                match r.Event with
                | Active a when a.PlanId = planId && a.RunId = runId && a.Series = series -> Some a.Attempt
                | _ -> None) |> Set.ofList))
    /// Remaining list item 11: closes this store's process generation at the end of a run. It closes only when the store
    /// is not blocked (every write that was not durable and confirmed blocks it) and a fresh read finds the chain and the
    /// anchor head in agreement: it then publishes, without replacing anything, the closing file `<marker>.closed` naming
    /// that head, and true means the file is durable. A store that wrote nothing has no marker and closes without writing.
    /// Either way the store reads and writes nothing afterwards; a generation that is not closed fences every later
    /// generation until an approved offline recovery.
    member _.Close() : bool = lock gate (fun () ->
        try
            if blocked then false
            elif not marked then
                blocked <- true
                true
            else
                let current = read ()
                blocked <- true
                match current with
                | Some(state, _, _) -> publish directory closedName (closingBytes "barrier" (generation.ToString("N")) state.Sequence state.Hash) = Durable
                | _ -> false
        with _ -> blocked <- true; false)

let create directory anchor = Store(directory, anchor, MeasurementHost.FilePublication.Publish) :> IBarrierLedger
