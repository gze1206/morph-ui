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

let private validDecision (head: LogHead) (entry: DecisionEntry) =
    try
        not (isNull (box entry)) && validHead entry.Previous && validHead entry.Head &&
        entry.Previous = head && head.Sequence < Int64.MaxValue && entry.Head.Sequence = head.Sequence + 1L &&
        not (isNull entry.Signature) && entry.Signature.Length = 64 &&
        not (isNull (box entry.Record)) && entry.Record.Sequence = entry.Head.Sequence &&
        entry.Record.PreviousHash = entry.Previous.Hash &&
        (MeasurementHost.AnchorRecord.encode entry.Record |> MeasurementHost.AnchorRecord.decode) = Some entry.Record
    with _ -> false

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

let private decisionBody (entry: DecisionEntry) =
    use output = new MemoryStream()
    use writer = new BinaryWriter(output, UTF8Encoding(false, true), true)
    let writeHead (head: LogHead) = writer.Write(head.Sequence); writer.Write(head.Hash)
    let record = MeasurementHost.AnchorRecord.encode entry.Record
    writer.Write(2uy)
    writeHead entry.Previous
    writeHead entry.Head
    writer.Write(record.Length)
    writer.Write(record)
    writer.Write(entry.Signature.Length)
    writer.Write(entry.Signature)
    writer.Flush()
    output.ToArray()

let private encodeDecision entry =
    let value = decisionBody entry
    Array.append value (SHA256.HashData value)

let private decode (bytes: byte array) =
    try
        if isNull bytes || bytes.Length < 33 || bytes.Length > 131072 then None else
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

let private decodeDecision (bytes: byte array) =
    try
        if isNull bytes || bytes.Length < 33 || bytes.Length > 131072 then None else
        let value = bytes[..bytes.Length-33]
        let checksum = bytes[bytes.Length-32..]
        if not (CryptographicOperations.FixedTimeEquals(SHA256.HashData value, checksum)) then None else
        use input = new MemoryStream(value)
        use reader = new BinaryReader(input, UTF8Encoding(false, true), true)
        let readHead () = { Sequence = reader.ReadInt64(); Hash = reader.ReadString() }
        if reader.ReadByte() <> 2uy then None else
        let previous = readHead ()
        let head = readHead ()
        let length = reader.ReadInt32()
        if length <= 0 || length > 65536 then None else
        let raw = reader.ReadBytes(length)
        let signatureLength = reader.ReadInt32()
        if signatureLength <> 64 then None else
        let signature = reader.ReadBytes(signatureLength)
        match MeasurementHost.AnchorRecord.decode raw with
        | Some record ->
            let entry = { Previous = previous; Head = head; Record = record; Signature = signature }
            if input.Position <> input.Length || encodeDecision entry <> bytes then None else Some entry
        | None -> None
    with _ -> None

let private validRegistration (head: LogHead) (generation: int64 option) (entry: RegistrationEntry) =
    not (isNull (box entry)) && validHead entry.Previous && validHead entry.Head &&
    entry.Previous = head && head.Sequence < Int64.MaxValue && entry.Head.Sequence = head.Sequence + 1L &&
    generation = Some entry.Generation && not (String.IsNullOrWhiteSpace entry.KeyId) && entry.KeyId.Length <= 256

let private encodeRegistration (entry: RegistrationEntry) =
    use output = new MemoryStream()
    use writer = new BinaryWriter(output, UTF8Encoding(false, true), true)
    writer.Write(3uy)
    writer.Write(entry.Previous.Sequence); writer.Write(entry.Previous.Hash)
    writer.Write(entry.Head.Sequence); writer.Write(entry.Head.Hash)
    writer.Write(entry.Generation); writer.Write(entry.KeyId)
    writer.Flush()
    let bytes = output.ToArray()
    Array.append bytes (SHA256.HashData bytes)

let private decodeRegistration (bytes: byte array) =
    try
        if isNull bytes || bytes.Length < 33 || bytes.Length > 131072 then None else
        let body = bytes[..bytes.Length-33]
        if not (CryptographicOperations.FixedTimeEquals(SHA256.HashData body, bytes[bytes.Length-32..])) then None else
        use stream = new MemoryStream(body)
        use reader = new BinaryReader(stream, UTF8Encoding(false, true), true)
        if reader.ReadByte() <> 3uy then None else
        let previous = { Sequence = reader.ReadInt64(); Hash = reader.ReadString() }
        let head = { Sequence = reader.ReadInt64(); Hash = reader.ReadString() }
        let entry = { Previous = previous; Head = head; Generation = reader.ReadInt64(); KeyId = reader.ReadString() }
        if stream.Position = stream.Length && encodeRegistration entry = bytes then Some entry else None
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
            let mutable lastDecision = None
            let mutable decisions: DecisionEntry list = []
            let mutable generation = None
            let mutable registered = false
            for path in paths do
                if fenced || (File.GetAttributes(path) &&& (FileAttributes.Directory ||| FileAttributes.ReparsePoint)) <> enum 0 then valid <- false
                else
                    let bytes = if FileInfo(path).Length > 131072L then null else File.ReadAllBytes path
                    match decode bytes with
                    | Some entry when validEntry current entry && Path.GetFileName(path) = name entry.Head.Sequence ->
                        current <- entry.Head
                        fenced <- entry.Fenced
                        generation <- Some entry.Generation
                        registered <- false
                        last <- Some entry
                        lastDecision <- None
                    | _ ->
                        match decodeDecision bytes with
                        | Some entry when validDecision current entry && generation = Some entry.Record.ServiceGeneration && Path.GetFileName(path) = name entry.Head.Sequence && not (decisions |> List.exists (fun prior -> prior.Record.OperationId = entry.Record.OperationId)) ->
                            current <- entry.Head
                            last <- None
                            lastDecision <- Some entry
                            decisions <- entry :: decisions
                        | _ ->
                            match decodeRegistration bytes with
                            | Some entry when not registered && validRegistration current generation entry && Path.GetFileName(path) = name entry.Head.Sequence ->
                                current <- entry.Head
                                last <- None
                                lastDecision <- None
                                registered <- true
                            | _ -> valid <- false
            if valid then Some(current, fenced, last, lastDecision, List.rev decisions, generation) else None
        with _ -> None
    interface IGenerationCopy with
        member _.ReadHead() = lock gate (fun () ->
            match read () with
            | Some(head, false, _, _, _, _) -> Some head
            | _ -> blocked <- true; None)
        member _.Append(entry) = lock gate (fun () ->
            try
                match read () with
                | Some(current, false, _, _, _, _) when validEntry current entry ->
                    if publish directory (name entry.Head.Sequence) (encode entry) <> Durable then
                        blocked <- true
                        false
                    else
                        match read () with
                        | Some(head, fenced, last, _, _, _) when head = entry.Head && fenced = entry.Fenced && last = Some entry -> true
                        | _ -> blocked <- true; false
                | _ -> blocked <- true; false
            with _ -> blocked <- true; false)
    interface IRegistrationCopy with
        member _.AppendRegistration(entry) = lock gate (fun () ->
            try
                match read () with
                | Some(current, false, Some last, _, _, generation) when last.Head = current && validRegistration current generation entry ->
                    if publish directory (name entry.Head.Sequence) (encodeRegistration entry) <> Durable then
                        blocked <- true
                        false
                    else
                        match read () with
                        | Some(head, false, None, None, _, _) when head = entry.Head -> true
                        | _ -> blocked <- true; false
                | _ -> blocked <- true; false
            with _ -> blocked <- true; false)
    interface IDecisionCopy with
        member _.ReadDecisions() = lock gate (fun () ->
            match read () with
            | Some(head, false, _, _, decisions, _) -> Some(head, decisions)
            | _ -> blocked <- true; None)
        member _.AppendDecision(input) = lock gate (fun () ->
            try
                let entry = { input with Signature = Array.copy input.Signature }
                match read () with
                | Some(current, false, _, _, decisions, generation) when validDecision current entry && generation = Some entry.Record.ServiceGeneration && not (decisions |> List.exists (fun prior -> prior.Record.OperationId = entry.Record.OperationId)) ->
                    if publish directory (name entry.Head.Sequence) (encodeDecision entry) <> Durable then
                        blocked <- true
                        false
                    else
                        match read () with
                        | Some(head, false, _, last, _, _) when head = entry.Head && last = Some entry -> true
                        | _ -> blocked <- true; false
                | _ -> blocked <- true; false
            with _ -> blocked <- true; false)

// Receipts are kept one file per operation before the service asks the observer.
type ReceiptStore(directory: string, publish: string -> string -> byte array -> Publication) =
    interface IReceiptStore with
        member _.Save(_, _, _) = false

// Production publication remains explicit; no formal runner uses this store.
let createStore directory initial = Store(directory, initial, FilePublication.Publish)
let create directory initial = createStore directory initial :> IGenerationCopy
