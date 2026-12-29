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

// Shared canonical form for the 6b-2 record kinds: version, kind, then the listed fields in order.
type internal Field = Text of string | Number of int64 | Texts of string list

let internal canonical (kind: string) (fields: (string * Field) list) =
    let strictUtf8 = System.Text.UTF8Encoding(false, true)
    use stream = new MemoryStream()
    use writer = new Utf8JsonWriter(stream)
    writer.WriteStartObject()
    writer.WriteNumber("version", 1)
    writer.WriteString("kind", kind)
    for name, value in fields do
        match value with
        | Text text -> strictUtf8.GetByteCount(text) |> ignore; writer.WriteString(name, text)
        | Number number -> writer.WriteNumber(name, number)
        | Texts texts ->
            writer.WriteStartArray(name)
            for text in texts do strictUtf8.GetByteCount(text) |> ignore; writer.WriteStringValue(text)
            writer.WriteEndArray()
    writer.WriteEndObject()
    writer.Flush()
    stream.ToArray()

let private isLowerHex (value: string) = value |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))
let private isSha256 (value: string) = not (isNull value) && value.Length = 64 && isLowerHex value
let private present (value: string) = not (String.IsNullOrWhiteSpace value)

// Parses within the size limit and accepts the result only when it re-encodes to the same bytes.
let private decodeWith (read: JsonElement -> 'a option) (encodeBack: 'a -> byte array) (bytes: byte array) : 'a option =
    try
        if isNull bytes || bytes.Length > 65536 then None else
        use doc = JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
        match read doc.RootElement with
        | Some value when encodeBack value = bytes -> Some value
        | _ -> None
    with _ -> None

// Checks a P-256 low-S signature of the supplied test key over the domain-prefixed bytes, without decoding a record kind.
let internal verifySignature (key: System.Security.Cryptography.ECDsa) (bytes: byte array) (signature: byte array) =
    try
        not (isNull key) && not (isNull bytes) && not (isNull signature) && signature.Length = 64
        && key.ExportParameters(false).Curve.Oid.Value = "1.2.840.10045.3.1.7"
        && isLowS signature
        && key.VerifyData(signingInput bytes, signature, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
    with _ -> false

// Verifies the supplied test key over the decoded record; key trust stays with unit 12.
let private verifyDecoded (decoded: 'a option) (signer: 'a -> string) (keyId: string) (key: System.Security.Cryptography.ECDsa) (bytes: byte array) (signature: byte array) =
    match decoded with
    | Some value when signer value = keyId -> verifySignature key bytes signature
    | _ -> false

/// Roles from the key table of the anchor trust contract. One key serving two roles is refused by unit 12, not here.
let keyRoles = set [ "recovery-root"; "host"; "service"; "observer"; "approver"; "installer" ]

// An uncompressed SEC1 point, lowercase hex, that the platform accepts as a P-256 public key. The import rejects any length other than 130.
let private isP256Point (value: string) =
    not (isNull value) && value.StartsWith("04", StringComparison.Ordinal) && isLowerHex value
    && (try
            let raw = Convert.FromHexString value
            use key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECParameters(Curve = System.Security.Cryptography.ECCurve.NamedCurves.nistP256, Q = System.Security.Cryptography.ECPoint(X = raw[1..32], Y = raw[33..])))
            true
        with _ -> false)

/// A log entry that registers a public key for one role. KeyId is the signing key, RegisteredKeyId the new key.
type KeyRegistration = { RegisteredKeyId: string; Role: string; PublicKey: string; Sequence: int64; PreviousHash: string; KeyId: string }

let encodeKeyRegistration (r: KeyRegistration) =
    canonical "key-registration" [ "registeredKeyId", Text r.RegisteredKeyId; "role", Text r.Role; "publicKey", Text r.PublicKey; "sequence", Number r.Sequence; "previousHash", Text r.PreviousHash; "keyId", Text r.KeyId ]

let decodeKeyRegistration (bytes: byte array) : KeyRegistration option =
    bytes |> decodeWith (fun root ->
        let r = { RegisteredKeyId = root.GetProperty("registeredKeyId").GetString(); Role = root.GetProperty("role").GetString(); PublicKey = root.GetProperty("publicKey").GetString()
                  Sequence = root.GetProperty("sequence").GetInt64(); PreviousHash = root.GetProperty("previousHash").GetString(); KeyId = root.GetProperty("keyId").GetString() }
        if not (present r.RegisteredKeyId && present r.KeyId) then None
        elif not (keyRoles.Contains r.Role) then None
        elif not (isP256Point r.PublicKey) then None
        elif r.Sequence < 0L || not (isSha256 r.PreviousHash) then None
        else Some r) encodeKeyRegistration

let validateKeyRegistration bytes = (decodeKeyRegistration bytes).IsSome

let verifyKeyRegistrationForKey (keyId: string) key (bytes: byte array) (signature: byte array) =
    verifyDecoded (decodeKeyRegistration bytes) (fun (r: KeyRegistration) -> r.KeyId) keyId key bytes signature

/// Reasons a key leaves service. The suspect range after a compromise is judged by unit 12.
let revocationReasons = set [ "rotation"; "compromise"; "loss" ]

/// A log entry that revokes a key. KeyId is the signing key, RevokedKeyId the key taken out of service.
type KeyRevocation = { RevokedKeyId: string; Reason: string; Sequence: int64; PreviousHash: string; KeyId: string }

let encodeKeyRevocation (r: KeyRevocation) =
    canonical "key-revocation" [ "revokedKeyId", Text r.RevokedKeyId; "reason", Text r.Reason; "sequence", Number r.Sequence; "previousHash", Text r.PreviousHash; "keyId", Text r.KeyId ]

let decodeKeyRevocation (bytes: byte array) : KeyRevocation option =
    bytes |> decodeWith (fun root ->
        let r = { RevokedKeyId = root.GetProperty("revokedKeyId").GetString(); Reason = root.GetProperty("reason").GetString()
                  Sequence = root.GetProperty("sequence").GetInt64(); PreviousHash = root.GetProperty("previousHash").GetString(); KeyId = root.GetProperty("keyId").GetString() }
        if not (present r.RevokedKeyId) || not (present r.KeyId) then None
        elif not (revocationReasons.Contains r.Reason) then None
        elif r.Sequence < 0L then None
        elif not (isSha256 r.PreviousHash) then None
        else Some r) encodeKeyRevocation

let validateKeyRevocation bytes = (decodeKeyRevocation bytes).IsSome

let verifyKeyRevocationForKey (keyId: string) key (bytes: byte array) (signature: byte array) =
    verifyDecoded (decodeKeyRevocation bytes) (fun (r: KeyRevocation) -> r.KeyId) keyId key bytes signature

/// The four approver actions of the anchor trust contract. Waiting time and order are judged by unit 12.
let approvalActions = set [ "restore-plan"; "restore-completion"; "fence-release"; "guard-removal" ]

/// An observer-signed log entry that receives a plan. ObservedAt is the observer's clock in Unix milliseconds (UTC).
type PlanReceipt = { Action: string; RecoveryId: string; PlanHash: string; Sequence: int64; PreviousHash: string; ObservedAt: int64; KeyId: string }

let encodePlanReceipt (r: PlanReceipt) =
    canonical "plan-receipt" [ "action", Text r.Action; "recoveryId", Text r.RecoveryId; "planHash", Text r.PlanHash; "sequence", Number r.Sequence; "previousHash", Text r.PreviousHash; "observedAt", Number r.ObservedAt; "keyId", Text r.KeyId ]

let decodePlanReceipt (bytes: byte array) : PlanReceipt option =
    bytes |> decodeWith (fun root ->
        let r = { Action = root.GetProperty("action").GetString(); RecoveryId = root.GetProperty("recoveryId").GetString(); PlanHash = root.GetProperty("planHash").GetString()
                  Sequence = root.GetProperty("sequence").GetInt64(); PreviousHash = root.GetProperty("previousHash").GetString()
                  ObservedAt = root.GetProperty("observedAt").GetInt64(); KeyId = root.GetProperty("keyId").GetString() }
        if not (approvalActions.Contains r.Action) then None
        elif not (present r.RecoveryId) || not (present r.KeyId) then None
        elif not (isSha256 r.PlanHash) || not (isSha256 r.PreviousHash) then None
        elif r.Sequence < 0L || r.ObservedAt < 0L then None
        else Some r) encodePlanReceipt

let validatePlanReceipt bytes = (decodePlanReceipt bytes).IsSome

let verifyPlanReceiptForKey (keyId: string) key (bytes: byte array) (signature: byte array) =
    verifyDecoded (decodePlanReceipt bytes) (fun (r: PlanReceipt) -> r.KeyId) keyId key bytes signature

/// An approver-signed approval of one received plan. The observer adds its log position and time when it writes the entry (unit 8).
type PlanApproval = { Action: string; RecoveryId: string; PlanHash: string; ReceiptSequence: int64; ReceiptHash: string; KeyId: string }

let encodePlanApproval (a: PlanApproval) =
    canonical "plan-approval" [ "action", Text a.Action; "recoveryId", Text a.RecoveryId; "planHash", Text a.PlanHash; "receiptSequence", Number a.ReceiptSequence; "receiptHash", Text a.ReceiptHash; "keyId", Text a.KeyId ]

let decodePlanApproval (bytes: byte array) : PlanApproval option =
    bytes |> decodeWith (fun root ->
        let a = { Action = root.GetProperty("action").GetString(); RecoveryId = root.GetProperty("recoveryId").GetString(); PlanHash = root.GetProperty("planHash").GetString()
                  ReceiptSequence = root.GetProperty("receiptSequence").GetInt64(); ReceiptHash = root.GetProperty("receiptHash").GetString(); KeyId = root.GetProperty("keyId").GetString() }
        if not (approvalActions.Contains a.Action) then None
        elif not (present a.RecoveryId) || not (present a.KeyId) then None
        elif not (isSha256 a.PlanHash) || not (isSha256 a.ReceiptHash) then None
        elif a.ReceiptSequence < 0L then None
        else Some a) encodePlanApproval

let validatePlanApproval bytes = (decodePlanApproval bytes).IsSome

let verifyPlanApprovalForKey (keyId: string) key (bytes: byte array) (signature: byte array) =
    verifyDecoded (decodePlanApproval bytes) (fun (a: PlanApproval) -> a.KeyId) keyId key bytes signature

/// The protected anchor value (generation, sequence, hash) for one host and install, signed by the service key.
type AnchorState = { HostId: string; InstallId: string; Generation: int64; Sequence: int64; Hash: string; KeyId: string }

let encodeAnchorState (s: AnchorState) =
    canonical "anchor-state" [ "hostId", Text s.HostId; "installId", Text s.InstallId; "generation", Number s.Generation; "sequence", Number s.Sequence; "hash", Text s.Hash; "keyId", Text s.KeyId ]

let decodeAnchorState (bytes: byte array) : AnchorState option =
    bytes |> decodeWith (fun root ->
        let s = { HostId = root.GetProperty("hostId").GetString(); InstallId = root.GetProperty("installId").GetString(); Generation = root.GetProperty("generation").GetInt64()
                  Sequence = root.GetProperty("sequence").GetInt64(); Hash = root.GetProperty("hash").GetString(); KeyId = root.GetProperty("keyId").GetString() }
        if not (present s.HostId) || not (present s.InstallId) || not (present s.KeyId) then None
        elif s.Generation < 0L || s.Sequence < 0L then None
        elif not (isSha256 s.Hash) then None
        else Some s) encodeAnchorState

let validateAnchorState bytes = (decodeAnchorState bytes).IsSome

let verifyAnchorStateForKey (keyId: string) key (bytes: byte array) (signature: byte array) =
    verifyDecoded (decodeAnchorState bytes) (fun (s: AnchorState) -> s.KeyId) keyId key bytes signature

// Unit 11 completion records. Key trust and the approval of a resolution stay with unit 12.
let private sha256Hex (bytes: byte array) = System.Security.Cryptography.SHA256.HashData bytes |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()

/// An executor-signed registration of one CAS request before the service decides. RunnerProcess names one executor process.
type PreparedRequest = { HostId: string; InstallId: string; OperationId: string; RequestHash: string; RunnerProcess: string; KeyId: string }

let encodePreparedRequest (r: PreparedRequest) =
    canonical "prepared-request" [ "hostId", Text r.HostId; "installId", Text r.InstallId; "operationId", Text r.OperationId; "requestHash", Text r.RequestHash; "runnerProcess", Text r.RunnerProcess; "keyId", Text r.KeyId ]

let decodePreparedRequest (bytes: byte array) : PreparedRequest option =
    bytes |> decodeWith (fun root ->
        let r = { HostId = root.GetProperty("hostId").GetString(); InstallId = root.GetProperty("installId").GetString(); OperationId = root.GetProperty("operationId").GetString()
                  RequestHash = root.GetProperty("requestHash").GetString(); RunnerProcess = root.GetProperty("runnerProcess").GetString(); KeyId = root.GetProperty("keyId").GetString() }
        if [ r.HostId; r.InstallId; r.OperationId; r.RunnerProcess; r.KeyId ] |> List.exists (present >> not) then None
        elif not (isSha256 r.RequestHash) then None
        else Some r) encodePreparedRequest

let validatePreparedRequest bytes = (decodePreparedRequest bytes).IsSome

let verifyPreparedRequestForKey (keyId: string) key (bytes: byte array) (signature: byte array) =
    verifyDecoded (decodePreparedRequest bytes) (fun (r: PreparedRequest) -> r.KeyId) keyId key bytes signature

/// The request hash a prepared record carries: the decision record fields that identify one CAS request.
let casRequestHash (hostId: string) (installId: string) (operationId: string) (expected: string) (requested: string) =
    canonical "cas-request" [ "hostId", Text hostId; "installId", Text installId; "operationId", Text operationId; "expected", Text expected; "requested", Text requested ]
    |> signingInput |> sha256Hex

/// An executor-signed receipt of one CAS response. It names the decision entry and the executor process that received it.
type CasReceipt = { HostId: string; OperationId: string; Decision: string; DecisionSequence: int64; DecisionHash: string; ServiceGeneration: int64; RunnerProcess: string; KeyId: string }

let encodeCasReceipt (r: CasReceipt) =
    canonical "cas-receipt" [ "hostId", Text r.HostId; "operationId", Text r.OperationId; "decision", Text r.Decision; "decisionSequence", Number r.DecisionSequence; "decisionHash", Text r.DecisionHash; "serviceGeneration", Number r.ServiceGeneration; "runnerProcess", Text r.RunnerProcess; "keyId", Text r.KeyId ]

let decodeCasReceipt (bytes: byte array) : CasReceipt option =
    bytes |> decodeWith (fun root ->
        let r = { HostId = root.GetProperty("hostId").GetString(); OperationId = root.GetProperty("operationId").GetString(); Decision = root.GetProperty("decision").GetString()
                  DecisionSequence = root.GetProperty("decisionSequence").GetInt64(); DecisionHash = root.GetProperty("decisionHash").GetString()
                  ServiceGeneration = root.GetProperty("serviceGeneration").GetInt64(); RunnerProcess = root.GetProperty("runnerProcess").GetString(); KeyId = root.GetProperty("keyId").GetString() }
        if [ r.HostId; r.OperationId; r.RunnerProcess; r.KeyId ] |> List.exists (present >> not) then None
        elif r.Decision <> "applied" && r.Decision <> "not-applied" then None
        elif r.DecisionSequence <= 0L || r.ServiceGeneration <= 0L || not (isSha256 r.DecisionHash) then None
        else Some r) encodeCasReceipt

let validateCasReceipt bytes = (decodeCasReceipt bytes).IsSome

let verifyCasReceiptForKey (keyId: string) key (bytes: byte array) (signature: byte array) =
    verifyDecoded (decodeCasReceipt bytes) (fun (r: CasReceipt) -> r.KeyId) keyId key bytes signature

/// The receipt hash in a storage proof covers the domain-prefixed receipt bytes and the executor signature.
let receiptEnvelopeHash (bytes: byte array) (signature: byte array) = Array.append (signingInput bytes) signature |> sha256Hex

/// The hash the next storage proof of the same host carries as PreviousProofHash.
let storageProofHash (proof: StorageProof) = encodeStorageProof proof |> signingInput |> sha256Hex

/// PreviousProofHash of the first storage proof of a host.
let noPreviousProof = String.replicate 64 "0"

/// A service-signed completion entry that cites the storage proof of one receipt.
type Completion = { HostId: string; OperationId: string; ProofHash: string; Sequence: int64; PreviousHash: string; ServiceGeneration: int64; KeyId: string }

let encodeCompletion (r: Completion) =
    canonical "completion" [ "hostId", Text r.HostId; "operationId", Text r.OperationId; "proofHash", Text r.ProofHash; "sequence", Number r.Sequence; "previousHash", Text r.PreviousHash; "serviceGeneration", Number r.ServiceGeneration; "keyId", Text r.KeyId ]

let decodeCompletion (bytes: byte array) : Completion option =
    bytes |> decodeWith (fun root ->
        let r = { HostId = root.GetProperty("hostId").GetString(); OperationId = root.GetProperty("operationId").GetString(); ProofHash = root.GetProperty("proofHash").GetString()
                  Sequence = root.GetProperty("sequence").GetInt64(); PreviousHash = root.GetProperty("previousHash").GetString()
                  ServiceGeneration = root.GetProperty("serviceGeneration").GetInt64(); KeyId = root.GetProperty("keyId").GetString() }
        if [ r.HostId; r.OperationId; r.KeyId ] |> List.exists (present >> not) then None
        elif not (isSha256 r.ProofHash && isSha256 r.PreviousHash) then None
        elif r.Sequence <= 0L || r.ServiceGeneration <= 0L then None
        else Some r) encodeCompletion

let validateCompletion bytes = (decodeCompletion bytes).IsSome

let verifyCompletionForKey (keyId: string) key (bytes: byte array) (signature: byte array) =
    verifyDecoded (decodeCompletion bytes) (fun (r: Completion) -> r.KeyId) keyId key bytes signature

/// An approver-signed record that resolves all unresolved operations of one executor process. Identifiers are unique and in ordinal order.
/// It cites the prepared chain head and the decision log head it was checked against; Sequence and PreviousHash place it in the resolution chain.
type ProcessResolution = { HostId: string; RunnerProcess: string; ResolvedOperationIds: string list; PreparedSequence: int64; PreparedHash: string; LogSequence: int64; LogHash: string; Sequence: int64; PreviousHash: string; KeyId: string }

let encodeProcessResolution (r: ProcessResolution) =
    canonical "process-resolution" [ "hostId", Text r.HostId; "runnerProcess", Text r.RunnerProcess; "resolvedOperationIds", Texts r.ResolvedOperationIds; "preparedSequence", Number r.PreparedSequence; "preparedHash", Text r.PreparedHash; "logSequence", Number r.LogSequence; "logHash", Text r.LogHash; "sequence", Number r.Sequence; "previousHash", Text r.PreviousHash; "keyId", Text r.KeyId ]

let decodeProcessResolution (bytes: byte array) : ProcessResolution option =
    bytes |> decodeWith (fun root ->
        let ids = root.GetProperty("resolvedOperationIds")
        if ids.ValueKind <> JsonValueKind.Array then None else
        let r = { HostId = root.GetProperty("hostId").GetString(); RunnerProcess = root.GetProperty("runnerProcess").GetString()
                  ResolvedOperationIds = [ for id in ids.EnumerateArray() -> (if id.ValueKind = JsonValueKind.String then id.GetString() else failwith "operation id") ]
                  PreparedSequence = root.GetProperty("preparedSequence").GetInt64(); PreparedHash = root.GetProperty("preparedHash").GetString()
                  LogSequence = root.GetProperty("logSequence").GetInt64(); LogHash = root.GetProperty("logHash").GetString()
                  Sequence = root.GetProperty("sequence").GetInt64(); PreviousHash = root.GetProperty("previousHash").GetString(); KeyId = root.GetProperty("keyId").GetString() }
        let ordered = r.ResolvedOperationIds |> List.pairwise |> List.forall (fun (left, right) -> String.CompareOrdinal(left, right) < 0)
        if [ r.HostId; r.RunnerProcess; r.KeyId ] |> List.exists (present >> not) then None
        elif r.ResolvedOperationIds.IsEmpty || (r.ResolvedOperationIds |> List.exists (present >> not)) || not ordered then None
        elif r.Sequence <= 0L || not (isSha256 r.PreviousHash) then None
        elif r.PreparedSequence < 0L || r.LogSequence < 0L || not (isSha256 r.PreparedHash && isSha256 r.LogHash) then None
        else Some r) encodeProcessResolution

let validateProcessResolution bytes = (decodeProcessResolution bytes).IsSome

let verifyProcessResolutionForKey (keyId: string) key (bytes: byte array) (signature: byte array) =
    verifyDecoded (decodeProcessResolution bytes) (fun (r: ProcessResolution) -> r.KeyId) keyId key bytes signature

/// The bytes the service signs when it submits a receipt to the observer, so the observer accepts receipts only through the service.
let encodeReceiptSubmission (hostId: string) (operationId: string) (receiptHash: string) (serviceGeneration: int64) (keyId: string) =
    canonical "receipt-submission" [ "hostId", Text hostId; "operationId", Text operationId; "receiptHash", Text receiptHash; "serviceGeneration", Number serviceGeneration; "keyId", Text keyId ]

/// Chains outside the decision log that carry an observer-signed checkpoint.
let checkpointedChains = set [ "trust"; "resolution" ]

/// An observer-signed head of one chain outside the decision log. The chain name keeps it apart from decision log checkpoints.
type ChainCheckpoint = { Chain: string; Sequence: int64; Hash: string; KeyId: string }

let encodeChainCheckpoint (c: ChainCheckpoint) =
    canonical "chain-checkpoint" [ "chain", Text c.Chain; "sequence", Number c.Sequence; "hash", Text c.Hash; "keyId", Text c.KeyId ]

let decodeChainCheckpoint (bytes: byte array) : ChainCheckpoint option =
    bytes |> decodeWith (fun root ->
        let c = { Chain = root.GetProperty("chain").GetString(); Sequence = root.GetProperty("sequence").GetInt64(); Hash = root.GetProperty("hash").GetString(); KeyId = root.GetProperty("keyId").GetString() }
        if not (checkpointedChains.Contains c.Chain) || not (present c.KeyId) then None
        elif c.Sequence < 0L || not (isSha256 c.Hash) then None
        else Some c) encodeChainCheckpoint

let verifyChainCheckpointForKey (keyId: string) key (bytes: byte array) (signature: byte array) =
    verifyDecoded (decodeChainCheckpoint bytes) (fun (c: ChainCheckpoint) -> c.KeyId) keyId key bytes signature

// Unit 14: the real initial chains and automatic initialization. Keys are test keys; nothing here is deployed.

/// The anchor value of a host whose install history is virgin: sequence 0 and a hash naming the host and install.
/// The observer accepts the first CAS from this value only for the runner token of a recorded proof consumption.
let virginAnchorHash (hostId: string) (installId: string) =
    canonical "install-virgin" [ "hostId", Text hostId; "installId", Text installId ] |> signingInput |> sha256Hex

/// The hash an active anchor value carries: the root registry and cleanup barrier heads of one host and install.
/// The anchor sequence of these heads is 1 + registry sequence + barrier sequence, so each chain advance is one CAS.
let hostChainHeadsHash (hostId: string) (installId: string) (registrySequence: int64) (registryHash: string) (barrierSequence: int64) (barrierHash: string) =
    canonical "host-chain-heads" [ "hostId", Text hostId; "installId", Text installId; "registrySequence", Number registrySequence; "registryHash", Text registryHash
                                   "barrierSequence", Number barrierSequence; "barrierHash", Text barrierHash ] |> signingInput |> sha256Hex

/// Whether an anchor value is the active value of the given host chain heads.
let bindsHostChainHeads (anchor: AnchorState) (hostId: string) (installId: string) (registrySequence: int64) (registryHash: string) (barrierSequence: int64) (barrierHash: string) =
    not (isNull (box anchor)) && anchor.HostId = hostId && anchor.InstallId = installId && registrySequence >= 0L && barrierSequence >= 0L &&
    isSha256 registryHash && isSha256 barrierHash && anchor.Sequence = 1L + registrySequence + barrierSequence &&
    anchor.Hash = hostChainHeadsHash hostId installId registrySequence registryHash barrierSequence barrierHash

/// The active anchor value over the two genesis records of a virgin anchor's host and install: the target of the
/// first CAS. The observer, its replay and the audit all compare with this value.
let genesisActiveState (virgin: AnchorState) : AnchorState =
    let genesis kind = MeasurementHost.CleanupBarrier.recordHash ({ Sequence = 0L; PreviousHash = ""; Event = MeasurementHost.CleanupBarrier.Genesis(kind, virgin.HostId, virgin.InstallId) }: MeasurementHost.CleanupBarrier.Record)
    { virgin with Sequence = 1L; Hash = hostChainHeadsHash virgin.HostId virgin.InstallId 0L (genesis MeasurementHost.CleanupBarrier.Registry) 0L (genesis MeasurementHost.CleanupBarrier.Barrier) }

/// The text form of a guard file identity: 16 hex digits of the volume serial, a colon and 32 hex digits of the file id.
let guardIdentityText (volume: uint64) (idHigh: uint64) (idLow: uint64) = sprintf "%016x:%016x%016x" volume idHigh idLow
let isGuardIdentity (value: string) =
    not (isNull value) && value.Length = 49 && value[16] = ':' &&
    value |> Seq.mapi (fun i c -> i = 16 || (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')) |> Seq.forall id

/// The longest validity of a first-state proof, from issue to expiry (platform proposal: 15 minutes). A policy value.
let ProofLifetimeMilliseconds = 15L * 60L * 1000L

/// An installer-signed reservation of the first initialization of one host and install (`bootstrap-pending`).
/// Sequence and PreviousHash place it in the trust chain. It creates no anchor value.
type BootstrapReservation = { HostId: string; InstallId: string; Token: string; HistoryVersion: int64; Sequence: int64; PreviousHash: string; KeyId: string }

let encodeBootstrapReservation (r: BootstrapReservation) =
    canonical "bootstrap-reservation" [ "hostId", Text r.HostId; "installId", Text r.InstallId; "token", Text r.Token; "historyVersion", Number r.HistoryVersion
                                        "sequence", Number r.Sequence; "previousHash", Text r.PreviousHash; "keyId", Text r.KeyId ]

let decodeBootstrapReservation (bytes: byte array) : BootstrapReservation option =
    bytes |> decodeWith (fun root ->
        let r = { HostId = root.GetProperty("hostId").GetString(); InstallId = root.GetProperty("installId").GetString(); Token = root.GetProperty("token").GetString()
                  HistoryVersion = root.GetProperty("historyVersion").GetInt64(); Sequence = root.GetProperty("sequence").GetInt64()
                  PreviousHash = root.GetProperty("previousHash").GetString(); KeyId = root.GetProperty("keyId").GetString() }
        if [ r.HostId; r.InstallId; r.Token; r.KeyId ] |> List.exists (present >> not) then None
        elif r.HistoryVersion < 0L || r.Sequence <= 0L || not (isSha256 r.PreviousHash) then None
        else Some r) encodeBootstrapReservation

let verifyBootstrapReservationForKey (keyId: string) key (bytes: byte array) (signature: byte array) =
    verifyDecoded (decodeBootstrapReservation bytes) (fun (r: BootstrapReservation) -> r.KeyId) keyId key bytes signature

/// An installer-signed first-state proof. Times are milliseconds; the observer checks them against its own stamp.
/// Scopes lists every storage scope where a previous root could exist, in ordinal order. GuardIdentity is the file identity
/// of the `bootstrap.guard` the installer held when it inspected and issued; the runner and the completion are bound to it.
type FirstStateProof = {
    ProofId: string; HostId: string; InstallId: string; ReservationToken: string; Scopes: string list; InspectionHash: string
    GuardIdentity: string; HistoryVersion: int64; IssuedAt: int64; ExpiresAt: int64; Nonce: string; KeyId: string }

let encodeFirstStateProof (p: FirstStateProof) =
    canonical "first-state-proof" [ "proofId", Text p.ProofId; "hostId", Text p.HostId; "installId", Text p.InstallId; "reservationToken", Text p.ReservationToken
                                    "scopes", Texts p.Scopes; "inspectionHash", Text p.InspectionHash; "guardIdentity", Text p.GuardIdentity; "historyVersion", Number p.HistoryVersion
                                    "issuedAt", Number p.IssuedAt; "expiresAt", Number p.ExpiresAt; "nonce", Text p.Nonce; "keyId", Text p.KeyId ]

let decodeFirstStateProof (bytes: byte array) : FirstStateProof option =
    bytes |> decodeWith (fun root ->
        let scopes = root.GetProperty("scopes")
        if scopes.ValueKind <> JsonValueKind.Array then None else
        let p = { ProofId = root.GetProperty("proofId").GetString(); HostId = root.GetProperty("hostId").GetString(); InstallId = root.GetProperty("installId").GetString()
                  ReservationToken = root.GetProperty("reservationToken").GetString()
                  Scopes = [ for scope in scopes.EnumerateArray() -> (if scope.ValueKind = JsonValueKind.String then scope.GetString() else failwith "scope") ]
                  InspectionHash = root.GetProperty("inspectionHash").GetString(); GuardIdentity = root.GetProperty("guardIdentity").GetString(); HistoryVersion = root.GetProperty("historyVersion").GetInt64()
                  IssuedAt = root.GetProperty("issuedAt").GetInt64(); ExpiresAt = root.GetProperty("expiresAt").GetInt64(); Nonce = root.GetProperty("nonce").GetString()
                  KeyId = root.GetProperty("keyId").GetString() }
        let ordered = p.Scopes |> List.pairwise |> List.forall (fun (left, right) -> String.CompareOrdinal(left, right) < 0)
        if [ p.ProofId; p.HostId; p.InstallId; p.ReservationToken; p.KeyId ] |> List.exists (present >> not) then None
        elif p.Scopes.IsEmpty || (p.Scopes |> List.exists (present >> not)) || not ordered then None
        elif not (isSha256 p.InspectionHash && isSha256 p.Nonce && isGuardIdentity p.GuardIdentity) || p.HistoryVersion < 0L then None
        elif p.IssuedAt < 0L || p.ExpiresAt <= p.IssuedAt || p.ExpiresAt - p.IssuedAt > ProofLifetimeMilliseconds then None
        else Some p) encodeFirstStateProof

let verifyFirstStateProofForKey (keyId: string) key (bytes: byte array) (signature: byte array) =
    verifyDecoded (decodeFirstStateProof bytes) (fun (p: FirstStateProof) -> p.KeyId) keyId key bytes signature

/// The hash a consumption entry and the audit use for a proof: the domain-prefixed proof bytes.
let firstStateProofHash (p: FirstStateProof) = encodeFirstStateProof p |> signingInput |> sha256Hex

/// Unit 15: the version of the section 8 table of required evidence and of the record fields. A record of any other scope
/// version is refused. Item 192 decision 1 raised it to v2 when the record gained the host settings hash.
[<Literal>]
let HostScopeVersion = "gh164-host-scope-v2"

/// Unit 15: the required evidence of each verification flag in the section 8 table, in flag order. Each list also holds the
/// pass record of every prerequisite unit of that flag (`unit-N-pass`). A flag is true only when every name is present and passed.
let hostFlagEvidence : (string * string list) list = [
    "anchor", [ "anchor-deployed-units-7-11"; "anchor-nonadmin-key-refusal"; "anchor-provider-consistency"; "anchor-service-crash-durability"
                "unit-10-pass"; "unit-11-pass"; "unit-7-pass"; "unit-8-pass"; "unit-9-pass" ]
    "collector", [ "collector-workloads"; "unit-5-pass" ]
    "isolation", [ "isolation-inheritable-breakaway"; "isolation-job-parent-exit"; "unit-4-pass" ]
    "lock", [ "lock-management-path-acl"; "lock-nonadmin-path-replacement"; "lock-race-reacquire"; "unit-3-pass" ]
    "publication", [ "publication-kill-injection"; "publication-race-flush"; "unit-1-pass" ] ]

/// Unit 15: one result in a host evidence record: the evidence name, whether it passed, the hash of its recorded output and
/// the identity of the test run that produced it (the TRX test run id, a lowercase GUID).
type HostEvidenceItem = { Name: string; Passed: bool; Hash: string; Run: string }

/// Unit 15: the approver-signed host qualification record of section 8. Verified lists the flags the record claims; the
/// decoder accepts it only when it equals the flags its evidence supports, so a claimed flag without its evidence is refused.
/// HostSettings is the SHA-256 of the host settings file bytes (item 192 decision 1).
type HostEvidence = {
    ScopeVersion: string; HostId: string; InstallId: string
    OsBuild: string; FileSystem: string; Volume: string; Device: string; Runtime: string; ManagementPath: string; Acl: string
    ServiceVersion: string; ObserverVersion: string; HostSettings: string; SourceCommit: string; Build: string
    Evidence: HostEvidenceItem list; Verified: string list; KeyId: string }

/// The flags the evidence supports, in flag order.
let hostFlags (evidence: HostEvidenceItem list) : string list =
    let passed = evidence |> List.filter (fun i -> i.Passed && isSha256 i.Hash) |> List.map (fun i -> i.Name) |> set
    hostFlagEvidence |> List.filter (fun (_, required) -> required |> List.forall passed.Contains) |> List.map fst

// A full lowercase git commit hash.
let private isGitCommit (value: string) = not (isNull value) && value.Length = 40 && isLowerHex value
// A TRX test run id: a lowercase GUID in the hyphenated form.
let private isRunId (value: string) =
    let mutable parsed = Guid.Empty
    not (isNull value) && Guid.TryParseExact(value, "D", &parsed) && parsed.ToString("D") = value

let private evidenceText (item: HostEvidenceItem) = item.Name + ":" + (if item.Passed then "passed" else "failed") + ":" + item.Hash + ":" + item.Run

let encodeHostEvidence (r: HostEvidence) =
    canonical "host-evidence" [ "scopeVersion", Text r.ScopeVersion; "hostId", Text r.HostId; "installId", Text r.InstallId; "osBuild", Text r.OsBuild
                                "fileSystem", Text r.FileSystem; "volume", Text r.Volume; "device", Text r.Device; "runtime", Text r.Runtime
                                "managementPath", Text r.ManagementPath; "acl", Text r.Acl; "serviceVersion", Text r.ServiceVersion; "observerVersion", Text r.ObserverVersion
                                "hostSettings", Text r.HostSettings; "sourceCommit", Text r.SourceCommit; "build", Text r.Build; "evidence", Texts (r.Evidence |> List.map evidenceText); "verified", Texts r.Verified; "keyId", Text r.KeyId ]

let decodeHostEvidence (bytes: byte array) : HostEvidence option =
    bytes |> decodeWith (fun root ->
        let texts (name: string) =
            let value = root.GetProperty(name)
            if value.ValueKind <> JsonValueKind.Array then failwith name
            [ for item in value.EnumerateArray() -> if item.ValueKind = JsonValueKind.String then item.GetString() else failwith name ]
        let item (text: string) =
            match text.Split(':') with
            | [| name; outcome; hash; run |] when outcome = "passed" || outcome = "failed" -> Some { Name = name; Passed = (outcome = "passed"); Hash = hash; Run = run }
            | _ -> None
        let items = texts "evidence" |> List.map item
        if items |> List.exists Option.isNone then None else
        let r = { ScopeVersion = root.GetProperty("scopeVersion").GetString(); HostId = root.GetProperty("hostId").GetString(); InstallId = root.GetProperty("installId").GetString()
                  OsBuild = root.GetProperty("osBuild").GetString(); FileSystem = root.GetProperty("fileSystem").GetString(); Volume = root.GetProperty("volume").GetString()
                  Device = root.GetProperty("device").GetString(); Runtime = root.GetProperty("runtime").GetString(); ManagementPath = root.GetProperty("managementPath").GetString()
                  Acl = root.GetProperty("acl").GetString(); ServiceVersion = root.GetProperty("serviceVersion").GetString(); ObserverVersion = root.GetProperty("observerVersion").GetString()
                  HostSettings = root.GetProperty("hostSettings").GetString(); SourceCommit = root.GetProperty("sourceCommit").GetString(); Build = root.GetProperty("build").GetString()
                  Evidence = items |> List.choose id; Verified = texts "verified"; KeyId = root.GetProperty("keyId").GetString() }
        let known = hostFlagEvidence |> List.collect snd |> set
        let names = r.Evidence |> List.map (fun i -> i.Name)
        let ordered (values: string list) = values |> List.pairwise |> List.forall (fun (left, right) -> String.CompareOrdinal(left, right) < 0)
        if r.ScopeVersion <> HostScopeVersion then None
        elif not (List.forall known.Contains names && ordered names && r.Evidence |> List.forall (fun i -> isSha256 i.Hash)) then None
        // The record binds the source commit, the measurement host build and the test run of each item.
        elif not (isGitCommit r.SourceCommit && isSha256 r.Build && r.Evidence |> List.forall (fun i -> isRunId i.Run)) then None
        // The record binds the bytes of the host settings file the host read.
        elif not (isSha256 r.HostSettings) then None
        elif r.Verified <> hostFlags r.Evidence then None
        elif [ r.HostId;
 r.InstallId; r.OsBuild; r.FileSystem; r.Volume; r.Device; r.Runtime; r.ManagementPath; r.Acl; r.ServiceVersion; r.ObserverVersion; r.KeyId ]
           |> List.exists (present >> not) then None
        else Some r) encodeHostEvidence

let verifyHostEvidenceForKey (keyId: string) key (bytes: byte array) (signature: byte array) =
    verifyDecoded (decodeHostEvidence bytes) (fun (r: HostEvidence) -> r.KeyId) keyId key bytes signature

/// The hash the trust chain and the formal lock use for a host evidence record: the domain-prefixed record bytes.
let hostEvidenceHash (r: HostEvidence) = encodeHostEvidence r |> signingInput |> sha256Hex

/// Unit 15, decisions 9 and 12: what the off-site trust chain keeps of a host evidence record. The approver signs the record
/// hash with the host and install, which the trust chain already names, the scope version and the signing key id. The record
/// itself, with its host fields, stays in the administrator's local file.
type HostQualificationApproval = { EvidenceHash: string; HostId: string; InstallId: string; ScopeVersion: string; KeyId: string }

let encodeHostQualificationApproval (a: HostQualificationApproval) =
    canonical "host-qualification" [ "evidenceHash", Text a.EvidenceHash; "hostId", Text a.HostId; "installId", Text a.InstallId
                                     "scopeVersion", Text a.ScopeVersion; "keyId", Text a.KeyId ]

let decodeHostQualificationApproval (bytes: byte array) : HostQualificationApproval option =
    bytes |> decodeWith (fun root ->
        let a = { EvidenceHash = root.GetProperty("evidenceHash").GetString(); HostId = root.GetProperty("hostId").GetString(); InstallId = root.GetProperty("installId").GetString()
                  ScopeVersion = root.GetProperty("scopeVersion").GetString(); KeyId = root.GetProperty("keyId").GetString() }
        if not (isSha256 a.EvidenceHash) || a.ScopeVersion <> HostScopeVersion then None
        elif [ a.HostId; a.InstallId; a.KeyId ] |> List.exists (present >> not) then None
        else Some a) encodeHostQualificationApproval

/// The approval of a record: its hash and the record's host, install, scope version and key id.
let hostQualificationApproval (r: HostEvidence) : HostQualificationApproval =
    { EvidenceHash = hostEvidenceHash r; HostId = r.HostId; InstallId = r.InstallId; ScopeVersion = r.ScopeVersion; KeyId = r.KeyId }
