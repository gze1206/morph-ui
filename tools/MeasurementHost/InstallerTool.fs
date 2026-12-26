module MeasurementHost.InstallerTool

// Unit 14: the installer's signing tool for the bootstrap reservation and the first-state proof.
// It reads a record as JSON and a P-256 PKCS#8 PEM key, re-encodes the record canonically, refuses anything the
// decoder refuses (including a proof valid for longer than 15 minutes) and prints the canonical bytes and signature.
// It never chooses times, nonces or scopes itself. It is a test tool: it signs only for a key id that starts with
// `test-`, and the command runs only with GH164_INSTALLER_TEST_SIGNING=1. It cannot tell a test key from a real one, so
// a real installer key must never be used with it; real issuance waits for the trust boundary checks of the proposal.
open System
open System.IO
open System.Security.Cryptography
open System.Text.Json
open MeasurementHost.AnchorRecord

let private text (root: JsonElement) (name: string) = root.GetProperty(name).GetString()
let private number (root: JsonElement) (name: string) = root.GetProperty(name).GetInt64()

/// The canonical bytes of a record given as JSON. None when a field is missing or the decoder refuses the record.
let canonicalRecord (kind: string) (json: string) : byte array option =
    try
        use doc = JsonDocument.Parse(json)
        let root = doc.RootElement
        match kind with
        | "reservation" ->
            let r: BootstrapReservation = { HostId = text root "hostId"; InstallId = text root "installId"; Token = text root "token"; HistoryVersion = number root "historyVersion"
                                            Sequence = number root "sequence"; PreviousHash = text root "previousHash"; KeyId = text root "keyId" }
            let bytes = encodeBootstrapReservation r
            decodeBootstrapReservation bytes |> Option.map (fun _ -> bytes)
        | "proof" ->
            let p: FirstStateProof = { ProofId = text root "proofId"; HostId = text root "hostId"; InstallId = text root "installId"; ReservationToken = text root "reservationToken"
                                       Scopes = [ for scope in root.GetProperty("scopes").EnumerateArray() -> scope.GetString() ]; InspectionHash = text root "inspectionHash"
                                       GuardIdentity = text root "guardIdentity"
                                       HistoryVersion = number root "historyVersion"; IssuedAt = number root "issuedAt"; ExpiresAt = number root "expiresAt"
                                       Nonce = text root "nonce"; KeyId = text root "keyId" }
            let bytes = encodeFirstStateProof p
            decodeFirstStateProof bytes |> Option.map (fun _ -> bytes)
        | _ -> None
    with _ -> None

/// The key id prefix the tool requires; it marks the key as a test key in every record the tool signs.
[<Literal>]
let TestKeyPrefix = "test-"

/// Signs a canonical record with the installer key when the record names `keyId` and `keyId` is a test key id. None refuses.
let signRecord (kind: string) (key: ECDsa) (keyId: string) (json: string) : (byte array * byte array) option =
    try
        if isNull key || String.IsNullOrWhiteSpace keyId || not (keyId.StartsWith(TestKeyPrefix, StringComparison.Ordinal)) || key.ExportParameters(false).Curve.Oid.Value <> "1.2.840.10045.3.1.7" then None else
        match canonicalRecord kind json with
        | Some bytes ->
            let verified =
                match kind with
                | "reservation" -> fun signature -> verifyBootstrapReservationForKey keyId key bytes signature
                | _ -> fun signature -> verifyFirstStateProofForKey keyId key bytes signature
            let signature = sign key bytes
            if verified signature then Some (bytes, signature) else None
        | None -> None
    with _ -> None

/// `installer-sign <reservation|proof> <key.pem> <key id> <record.json>`: prints {"record":..., "signature":...} in base64.
/// Exit code 1 and `installer-refused` on any refusal, including a run without GH164_INSTALLER_TEST_SIGNING=1.
let command (args: string array) : int =
    try
        match args with
        | [| kind; keyPath; keyId; recordPath |] when (kind = "reservation" || kind = "proof") && Environment.GetEnvironmentVariable("GH164_INSTALLER_TEST_SIGNING") = "1" ->
            use key = ECDsa.Create()
            key.ImportFromPem(File.ReadAllText keyPath)
            match signRecord kind key keyId (File.ReadAllText recordPath) with
            | Some (bytes, signature) ->
                Console.Write(sprintf "{\"record\":\"%s\",\"signature\":\"%s\"}\n" (Convert.ToBase64String bytes) (Convert.ToBase64String signature))
                0
            | None -> Console.Error.Write("installer-refused\n"); 1
        | _ -> Console.Error.Write("installer-refused\n"); 1
    with _ -> Console.Error.Write("installer-refused\n"); 1
