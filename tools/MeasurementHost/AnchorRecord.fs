module MeasurementHost.AnchorRecord

open System
open System.IO
open System.Text.Json

/// Fixed domain-separation prefix that precedes the canonical bytes in every signed anchor record.
let signingDomain = "morph-ui.gh-164.anchor-record.v1\000"

/// The only record kind this unit encodes. Other kinds fail the canonical re-encoding check.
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
