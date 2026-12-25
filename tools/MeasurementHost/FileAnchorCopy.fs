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

let private writeBytes (writer: BinaryWriter) (bytes: byte array) = writer.Write(bytes.Length); writer.Write(bytes)
let private readBytes (reader: BinaryReader) limit =
    let length = reader.ReadInt32()
    if length <= 0 || length > limit then failwith "invalid length" else reader.ReadBytes(length)
let private checksummed (kind: byte) (write: BinaryWriter -> unit) =
    use output = new MemoryStream()
    use writer = new BinaryWriter(output, UTF8Encoding(false, true), true)
    writer.Write(kind)
    write writer
    writer.Flush()
    let bytes = output.ToArray()
    Array.append bytes (SHA256.HashData bytes)
let private unchecksummed (kind: byte) (bytes: byte array) (read: BinaryReader -> 'a) (encodeBack: 'a -> byte array) =
    try
        if isNull bytes || bytes.Length < 33 || bytes.Length > 131072 then None else
        let body = bytes[..bytes.Length-33]
        if not (CryptographicOperations.FixedTimeEquals(SHA256.HashData body, bytes[bytes.Length-32..])) then None else
        use stream = new MemoryStream(body)
        use reader = new BinaryReader(stream, UTF8Encoding(false, true), true)
        if reader.ReadByte() <> kind then None else
        let value = read reader
        if stream.Position = stream.Length && encodeBack value = bytes then Some value else None
    with _ -> None
let private writeHead (writer: BinaryWriter) (head: LogHead) = writer.Write(head.Sequence); writer.Write(head.Hash)
let private readHead (reader: BinaryReader) = { Sequence = reader.ReadInt64(); Hash = reader.ReadString() }

// The copy checks structure and chaining only; signatures and key trust are checked against the log on restart.
let private encodeReceipt (entry: ReceiptEntry) =
    checksummed 4uy (fun writer ->
        writeHead writer entry.Previous
        writeHead writer entry.Head
        writeBytes writer entry.Receipt
        writeBytes writer entry.ReceiptSignature
        writeBytes writer (MeasurementHost.AnchorRecord.encodeStorageProof entry.Proof)
        writeBytes writer entry.ProofSignature
        writeBytes writer entry.ServiceSignature)
let private decodeReceipt (bytes: byte array) =
    unchecksummed 4uy bytes (fun reader ->
        let previous = readHead reader
        let head = readHead reader
        let receipt = readBytes reader 65536
        let receiptSignature = readBytes reader 64
        let proof = readBytes reader 65536 |> MeasurementHost.AnchorRecord.decodeStorageProof |> Option.get
        let proofSignature = readBytes reader 64
        { Previous = previous; Head = head; Receipt = receipt; ReceiptSignature = receiptSignature; Proof = proof; ProofSignature = proofSignature; ServiceSignature = readBytes reader 64 }) encodeReceipt
let private encodeCompletion (entry: CompletionEntry) =
    checksummed 5uy (fun writer ->
        writeHead writer entry.Previous
        writeHead writer entry.Head
        writeBytes writer (MeasurementHost.AnchorRecord.encodeCompletion entry.Completion)
        writeBytes writer entry.CompletionSignature)
let private decodeCompletion (bytes: byte array) =
    unchecksummed 5uy bytes (fun reader ->
        let previous = readHead reader
        let head = readHead reader
        let completion = readBytes reader 65536 |> MeasurementHost.AnchorRecord.decodeCompletion |> Option.get
        { Previous = previous; Head = head; Completion = completion; CompletionSignature = readBytes reader 64 }) encodeCompletion

type private View = { Head: LogHead; Fenced: bool; Last: GenerationEntry option; LastDecision: DecisionEntry option; Decisions: DecisionEntry list; Generation: int64 option
                      Receipts: ReceiptEntry list; Completions: CompletionEntry list; LastProof: string }

let private chained (view: View) (previous: LogHead) (head: LogHead) =
    validHead previous && validHead head && previous = view.Head && view.Head.Sequence < Int64.MaxValue && head.Sequence = view.Head.Sequence + 1L

let private validReceipt (view: View) (entry: ReceiptEntry) =
    try
        let proof = entry.Proof
        not (isNull (box entry)) && chained view entry.Previous entry.Head && not (isNull entry.ReceiptSignature) && entry.ReceiptSignature.Length = 64 &&
        not (isNull entry.ProofSignature) && entry.ProofSignature.Length = 64 && not (isNull entry.ServiceSignature) && entry.ServiceSignature.Length = 64 && not (isNull (box proof)) &&
        (MeasurementHost.AnchorRecord.encodeStorageProof proof |> MeasurementHost.AnchorRecord.decodeStorageProof) = Some proof &&
        proof.Sequence = entry.Head.Sequence && proof.PreviousHash = entry.Previous.Hash && proof.PreviousProofHash = view.LastProof &&
        view.Generation = Some proof.ServiceGeneration && proof.ReceiptHash = MeasurementHost.AnchorRecord.receiptEnvelopeHash entry.Receipt entry.ReceiptSignature &&
        (view.Decisions |> List.exists (fun decision -> decision.Record.OperationId = proof.OperationId && decision.Head.Sequence = proof.DecisionSequence)) &&
        not (view.Receipts |> List.exists (fun prior -> prior.Proof.OperationId = proof.OperationId))
    with _ -> false

let private validCompletion (view: View) (entry: CompletionEntry) =
    try
        let record = entry.Completion
        not (isNull (box entry)) && chained view entry.Previous entry.Head && not (isNull entry.CompletionSignature) && entry.CompletionSignature.Length = 64 &&
        not (isNull (box record)) && (MeasurementHost.AnchorRecord.encodeCompletion record |> MeasurementHost.AnchorRecord.decodeCompletion) = Some record &&
        record.Sequence = entry.Head.Sequence && record.PreviousHash = entry.Previous.Hash && view.Generation = Some record.ServiceGeneration &&
        (view.Receipts |> List.exists (fun receipt -> receipt.Proof.OperationId = record.OperationId && MeasurementHost.AnchorRecord.storageProofHash receipt.Proof = record.ProofHash)) &&
        not (view.Completions |> List.exists (fun prior -> prior.Completion.OperationId = record.OperationId))
    with _ -> false

let private name sequence = sprintf "%020d.record" sequence

// The initial head is externally supplied; this type does not establish virgin state or protect the directory.
type Store internal (directory: string, initial: LogHead, publish: string -> string -> byte array -> Publication) =
    let gate = obj()
    let mutable blocked = false
    let read () =
        try
            if blocked || String.IsNullOrWhiteSpace directory || not (Path.IsPathFullyQualified directory) || not (validHead initial) || isNull (box publish) then None else
            let paths = Directory.GetFileSystemEntries(directory) |> Array.sortWith (fun left right -> StringComparer.Ordinal.Compare(left, right))
            let mutable view = { Head = initial; Fenced = false; Last = None; LastDecision = None; Decisions = []; Generation = None; Receipts = []; Completions = []; LastProof = MeasurementHost.AnchorRecord.noPreviousProof }
            let mutable registered = false
            let mutable valid = true
            let after (head: LogHead) = { view with Head = head; Last = None; LastDecision = None }
            for path in paths do
                if view.Fenced || (File.GetAttributes(path) &&& (FileAttributes.Directory ||| FileAttributes.ReparsePoint)) <> enum 0 then valid <- false
                else
                    let bytes = if FileInfo(path).Length > 131072L then null else File.ReadAllBytes path
                    let named (head: LogHead) = Path.GetFileName(path) = name head.Sequence
                    match decode bytes with
                    | Some entry when validEntry view.Head entry && named entry.Head ->
                        view <- { after entry.Head with Fenced = entry.Fenced; Generation = Some entry.Generation; Last = Some entry }
                        registered <- false
                    | _ ->
                    match decodeDecision bytes with
                    | Some entry when validDecision view.Head entry && view.Generation = Some entry.Record.ServiceGeneration && named entry.Head && not (view.Decisions |> List.exists (fun prior -> prior.Record.OperationId = entry.Record.OperationId)) ->
                        view <- { after entry.Head with LastDecision = Some entry; Decisions = view.Decisions @ [ entry ] }
                    | _ ->
                    match decodeRegistration bytes with
                    | Some entry when not registered && validRegistration view.Head view.Generation entry && named entry.Head ->
                        view <- after entry.Head
                        registered <- true
                    | _ ->
                    match decodeReceipt bytes with
                    | Some entry when validReceipt view entry && named entry.Head ->
                        view <- { after entry.Head with Receipts = view.Receipts @ [ entry ]; LastProof = MeasurementHost.AnchorRecord.storageProofHash entry.Proof }
                    | _ ->
                    match decodeCompletion bytes with
                    | Some entry when validCompletion view entry && named entry.Head ->
                        view <- { after entry.Head with Completions = view.Completions @ [ entry ] }
                    | _ -> valid <- false
            if valid then Some view else None
        with _ -> None
    let publishEntry (head: LogHead) (bytes: byte array) (confirmed: View -> bool) =
        if publish directory (name head.Sequence) bytes <> Durable then
            blocked <- true
            false
        else
            match read () with
            | Some view when not view.Fenced && view.Head = head && confirmed view -> true
            | _ -> blocked <- true; false
    interface IGenerationCopy with
        member _.ReadHead() = lock gate (fun () ->
            match read () with
            | Some view when not view.Fenced -> Some view.Head
            | _ -> blocked <- true; None)
        member _.Append(entry) = lock gate (fun () ->
            try
                match read () with
                | Some view when not view.Fenced && validEntry view.Head entry ->
                    if publish directory (name entry.Head.Sequence) (encode entry) <> Durable then
                        blocked <- true
                        false
                    else
                        match read () with
                        | Some after when after.Head = entry.Head && after.Fenced = entry.Fenced && after.Last = Some entry -> true
                        | _ -> blocked <- true; false
                | _ -> blocked <- true; false
            with _ -> blocked <- true; false)
    interface IRegistrationCopy with
        member _.AppendRegistration(entry) = lock gate (fun () ->
            try
                match read () with
                | Some view when not view.Fenced && (match view.Last with Some last -> last.Head = view.Head | None -> false) && validRegistration view.Head view.Generation entry ->
                    publishEntry entry.Head (encodeRegistration entry) (fun after -> after.Last.IsNone && after.LastDecision.IsNone)
                | _ -> blocked <- true; false
            with _ -> blocked <- true; false)
    interface IDecisionCopy with
        member _.ReadDecisions() = lock gate (fun () ->
            match read () with
            | Some view when not view.Fenced -> Some(view.Head, view.Decisions)
            | _ -> blocked <- true; None)
        member _.AppendDecision(input) = lock gate (fun () ->
            try
                let entry = { input with Signature = Array.copy input.Signature }
                match read () with
                | Some view when not view.Fenced && validDecision view.Head entry && view.Generation = Some entry.Record.ServiceGeneration && not (view.Decisions |> List.exists (fun prior -> prior.Record.OperationId = entry.Record.OperationId)) ->
                    publishEntry entry.Head (encodeDecision entry) (fun after -> after.LastDecision = Some entry)
                | _ -> blocked <- true; false
            with _ -> blocked <- true; false)
    interface ICompletionCopy with
        member _.ReadCompletions() = lock gate (fun () ->
            match read () with
            | Some view when not view.Fenced -> Some(view.Head, view.Receipts, view.Completions)
            | _ -> blocked <- true; None)
        member _.AppendReceipt(input) = lock gate (fun () ->
            try
                let entry = { input with Receipt = Array.copy input.Receipt; ReceiptSignature = Array.copy input.ReceiptSignature; ProofSignature = Array.copy input.ProofSignature; ServiceSignature = Array.copy input.ServiceSignature }
                match read () with
                | Some view when not view.Fenced && validReceipt view entry ->
                    publishEntry entry.Head (encodeReceipt entry) (fun after -> List.tryLast after.Receipts = Some entry)
                | _ -> blocked <- true; false
            with _ -> blocked <- true; false)
        member _.AppendCompletion(input) = lock gate (fun () ->
            try
                let entry = { input with CompletionSignature = Array.copy input.CompletionSignature }
                match read () with
                | Some view when not view.Fenced && validCompletion view entry ->
                    publishEntry entry.Head (encodeCompletion entry) (fun after -> List.tryLast after.Completions = Some entry)
                | _ -> blocked <- true; false
            with _ -> blocked <- true; false)

// Receipts are kept one file per operation before the service asks the observer. Saving the same receipt again is accepted.
type ReceiptStore(directory: string, publish: string -> string -> byte array -> Publication) =
    let gate = obj()
    let fileName (operationId: string) = (Encoding.UTF8.GetBytes operationId |> SHA256.HashData |> Convert.ToHexString).ToLowerInvariant() + ".receipt"
    let encodeReceipt (operationId: string) (bytes: byte array) (signature: byte array) =
        checksummed 6uy (fun writer -> writer.Write(operationId); writeBytes writer bytes; writeBytes writer signature)
    interface IReceiptStore with
        member _.Save(operationId, bytes, signature) = lock gate (fun () ->
            try
                if String.IsNullOrWhiteSpace directory || not (Path.IsPathFullyQualified directory) || isNull (box publish) ||
                   String.IsNullOrWhiteSpace operationId || isNull bytes || bytes.Length = 0 || bytes.Length > 65536 || isNull signature || signature.Length <> 64 then false else
                let encoded = encodeReceipt operationId bytes signature
                let path = Path.Combine(directory, fileName operationId)
                if File.Exists path then File.ReadAllBytes path = encoded
                else publish directory (fileName operationId) encoded = Durable && File.Exists path && File.ReadAllBytes path = encoded
            with _ -> false)

// Production publication remains explicit; no formal runner uses this store.
let createStore directory initial = Store(directory, initial, FilePublication.Publish)
let create directory initial = createStore directory initial :> IGenerationCopy
