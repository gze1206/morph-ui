module MeasurementHost.AnchorRecord

open System
open System.IO
open System.Text.Json

/// Fixed domain-separation prefix that precedes the canonical bytes in every signed anchor record.
let signingDomain = "morph-ui.gh-164.anchor-record.v1\000"

/// The decision kind is bound by the canonical re-encoding check.
[<Literal>]
let DecisionKind = "decision"

type Record = { HostId: string; InstallId: string; OperationId: string; KeyId: string; Expected: string; Requested: string; Decision: string; Sequence: int64; PreviousHash: string; ServiceGeneration: int64 }

let encode (record: Record) : byte array =
    let strictUtf8 = System.Text.UTF8Encoding(false, true)
    for value in [record.HostId; record.InstallId; record.OperationId; record.KeyId; record.Expected; record.Requested; record.Decision; record.PreviousHash] do
        strictUtf8.GetByteCount(value) |> ignore
    use stream = new MemoryStream()
    use writer = new Utf8JsonWriter(stream)
    writer.WriteStartObject()
    writer.WriteNumber("version", 1)
    writer.WriteString("kind", DecisionKind)
    writer.WriteString("hostId", record.HostId)
    writer.WriteString("installId", record.InstallId)
    writer.WriteString("operationId", record.OperationId)
    writer.WriteString("keyId", record.KeyId)
    writer.WriteString("expected", record.Expected)
    writer.WriteString("requested", record.Requested)
    writer.WriteString("decision", record.Decision)
    writer.WriteNumber("sequence", record.Sequence)
    writer.WriteString("previousHash", record.PreviousHash)
    writer.WriteNumber("serviceGeneration", record.ServiceGeneration)
    writer.WriteEndObject()
    writer.Flush()
    stream.ToArray()

let decode (bytes: byte array) : Record option =
    try
        if isNull bytes || bytes.Length > 65536 then None else
        use doc = JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
        let root = doc.RootElement
        if root.ValueKind <> JsonValueKind.Object then None
        else
            let record = { HostId = root.GetProperty("hostId").GetString(); InstallId = root.GetProperty("installId").GetString(); OperationId = root.GetProperty("operationId").GetString(); KeyId = root.GetProperty("keyId").GetString(); Expected = root.GetProperty("expected").GetString(); Requested = root.GetProperty("requested").GetString(); Decision = root.GetProperty("decision").GetString(); Sequence = root.GetProperty("sequence").GetInt64(); PreviousHash = root.GetProperty("previousHash").GetString(); ServiceGeneration = root.GetProperty("serviceGeneration").GetInt64() }
            if [record.HostId; record.InstallId; record.OperationId; record.KeyId; record.Expected; record.Requested; record.PreviousHash] |> List.exists String.IsNullOrWhiteSpace then None
            elif record.Decision <> "applied" && record.Decision <> "not-applied" then None
            elif record.Sequence < 0L || record.ServiceGeneration < 0L then None
            elif record.PreviousHash.Length <> 64 || not (record.PreviousHash |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) then None
            elif encode record <> bytes then None
            else Some record
    with _ -> None

/// The exact bytes a signer signs: the domain prefix followed by the canonical record bytes.
let signingInput (bytes: byte array) : byte array =
    Array.append (System.Text.Encoding.ASCII.GetBytes signingDomain) bytes

// P-256 group order n. A signature (r, s) and (r, n - s) verify alike, so only s <= n/2 is accepted.
let private order = System.Numerics.BigInteger.Parse("0FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551", System.Globalization.NumberStyles.HexNumber)
let private halfOrder = order / System.Numerics.BigInteger(2)
let private scalar (bytes: byte array) = System.Numerics.BigInteger(ReadOnlySpan<byte>(bytes), true, true)
let private isLowS (signature: byte array) = scalar signature[32..] <= halfOrder

/// Signs canonical bytes with a test key. The result is always the 64-byte r||s form with s <= n/2.
let sign (key: System.Security.Cryptography.ECDsa) (bytes: byte array) : byte array =
    let signature = key.SignData(signingInput bytes, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
    if isLowS signature then signature
    else
        let high = (order - scalar signature[32..]).ToByteArray(true, true)
        Array.concat [ signature[..31]; Array.zeroCreate (32 - high.Length); high ]

let private verify (key: System.Security.Cryptography.ECDsa) (bytes: byte array) (signature: byte array) =
    try
        not (isNull key) && not (isNull signature) && signature.Length = 64
        && key.ExportParameters(false).Curve.Oid.Value = "1.2.840.10045.3.1.7"
        && (decode bytes).IsSome
        && isLowS signature
        && key.VerifyData(signingInput bytes, signature, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
    with _ -> false

let verifyForKey (keyId: string) (key: System.Security.Cryptography.ECDsa) (bytes: byte array) (signature: byte array) =
    match decode bytes with
    | Some record when record.KeyId = keyId -> verify key bytes signature
    | _ -> false

let refusing (_: byte array) (_: byte array) = false

/// Storage proof binds an observer's durable receipt to the log and service generation.
type StorageProof = {
    HostId: string
    OperationId: string
    ReceiptHash: string
    Sequence: int64
    PreviousHash: string
    DecisionSequence: int64
    PreviousProofHash: string
    ServiceGeneration: int64
    KeyId: string
}

let encodeStorageProof (proof: StorageProof) =
    let strictUtf8 = System.Text.UTF8Encoding(false, true)
    for value in [proof.HostId; proof.OperationId; proof.ReceiptHash; proof.PreviousHash; proof.PreviousProofHash; proof.KeyId] do
        strictUtf8.GetByteCount(value) |> ignore
    use stream = new MemoryStream()
    use writer = new Utf8JsonWriter(stream)
    writer.WriteStartObject()
    writer.WriteNumber("version", 1)
    writer.WriteString("kind", "storage-proof")
    writer.WriteString("hostId", proof.HostId)
    writer.WriteString("operationId", proof.OperationId)
    writer.WriteString("receiptHash", proof.ReceiptHash)
    writer.WriteNumber("sequence", proof.Sequence)
    writer.WriteString("previousHash", proof.PreviousHash)
    writer.WriteNumber("decisionSequence", proof.DecisionSequence)
    writer.WriteString("previousProofHash", proof.PreviousProofHash)
    writer.WriteNumber("serviceGeneration", proof.ServiceGeneration)
    writer.WriteString("keyId", proof.KeyId)
    writer.WriteEndObject()
    writer.Flush()
    stream.ToArray()

let decodeStorageProof (bytes: byte array) : StorageProof option =
    try
        if isNull bytes || bytes.Length > 65536 then None else
        use doc = JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
        let root = doc.RootElement
        let proof = {
            HostId = root.GetProperty("hostId").GetString()
            OperationId = root.GetProperty("operationId").GetString()
            ReceiptHash = root.GetProperty("receiptHash").GetString()
            Sequence = root.GetProperty("sequence").GetInt64()
            PreviousHash = root.GetProperty("previousHash").GetString()
            DecisionSequence = root.GetProperty("decisionSequence").GetInt64()
            PreviousProofHash = root.GetProperty("previousProofHash").GetString()
            ServiceGeneration = root.GetProperty("serviceGeneration").GetInt64()
            KeyId = root.GetProperty("keyId").GetString()
        }
        let hashValid (hash: string) =
            not (isNull hash) && hash.Length = 64 && (hash |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
        if [proof.HostId; proof.OperationId; proof.KeyId] |> List.exists String.IsNullOrWhiteSpace then None
        elif not (List.forall hashValid [proof.ReceiptHash; proof.PreviousHash; proof.PreviousProofHash]) then None
        elif proof.Sequence < 0L || proof.DecisionSequence < 0L || proof.ServiceGeneration < 0L then None
        elif encodeStorageProof proof <> bytes then None
        else Some proof
    with _ -> None

let validateStorageProof bytes = (decodeStorageProof bytes).IsSome

/// Checks the supplied test key, without deciding whether that key is trusted.
let verifyStorageProofForKey (keyId: string) (key: System.Security.Cryptography.ECDsa) (bytes: byte array) (signature: byte array) =
    try
        match decodeStorageProof bytes with
        | Some proof when proof.KeyId = keyId ->
            not (isNull key) && not (isNull signature) && signature.Length = 64
            && key.ExportParameters(false).Curve.Oid.Value = "1.2.840.10045.3.1.7"
            && isLowS signature
            && key.VerifyData(signingInput bytes, signature, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
        | _ -> false
    with _ -> false

/// A separately retained observer-signed log head.
type Checkpoint = { Sequence: int64; Hash: string; KeyId: string }

let encodeCheckpoint (checkpoint: Checkpoint) =
    let strictUtf8 = System.Text.UTF8Encoding(false, true)
    for value in [checkpoint.Hash; checkpoint.KeyId] do
        strictUtf8.GetByteCount(value) |> ignore
    use stream = new MemoryStream()
    use writer = new Utf8JsonWriter(stream)
    writer.WriteStartObject()
    writer.WriteNumber("version", 1)
    writer.WriteString("kind", "checkpoint")
    writer.WriteNumber("sequence", checkpoint.Sequence)
    writer.WriteString("hash", checkpoint.Hash)
    writer.WriteString("keyId", checkpoint.KeyId)
    writer.WriteEndObject()
    writer.Flush()
    stream.ToArray()

let decodeCheckpoint (bytes: byte array) : Checkpoint option =
    try
        if isNull bytes || (bytes.Length > 65536) then None else
        use doc = JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
        let root = doc.RootElement
        let checkpoint: Checkpoint = {
            Sequence = root.GetProperty("sequence").GetInt64()
            Hash = root.GetProperty("hash").GetString()
            KeyId = root.GetProperty("keyId").GetString()
        }
        if String.IsNullOrWhiteSpace checkpoint.KeyId then None
        elif checkpoint.Sequence < 0L then None
        elif isNull checkpoint.Hash || checkpoint.Hash.Length <> 64 || not (checkpoint.Hash |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) then None
        elif encodeCheckpoint checkpoint <> bytes then None
        else Some checkpoint
    with _ -> None

let validateCheckpoint bytes = (decodeCheckpoint bytes).IsSome

/// The caller supplies the test key; registration and revocation are not decided here.
let verifyCheckpointForKey (keyId: string) (key: System.Security.Cryptography.ECDsa) (bytes: byte array) (signature: byte array) =
    try
        match decodeCheckpoint bytes with
        | Some checkpoint when checkpoint.KeyId = keyId ->
            not (isNull key) && not (isNull signature) && (signature.Length = 64)
            && (key.ExportParameters(false).Curve.Oid.Value = "1.2.840.10045.3.1.7")
            && (isLowS signature)
            && (key.VerifyData(signingInput bytes, signature, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
        | _ -> false
    with _ -> false
