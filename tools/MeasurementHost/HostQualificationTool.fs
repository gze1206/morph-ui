module MeasurementHost.HostQualificationTool

// Unit 15: the host qualification commands. `host-observe` prints the host fields of the current host for a management
// directory. `host-evidence-sign` is the approver's signing tool for a host evidence record: it reads the record as JSON and
// a P-256 PKCS#8 PEM key, fills the verified flags from the evidence, re-encodes the record canonically, refuses anything the
// decoder refuses and prints the canonical bytes and signature. It signs only for a key id that starts with `test-` and runs
// only with GH164_HOST_EVIDENCE_TEST_SIGNING=1; it cannot tell a test key from a real one, so a real approver key must never
// be used with it. Nothing here records the evidence in the trust chain or opens the formal lock.
open System
open System.IO
open System.Security.Cryptography
open System.Text.Json
open MeasurementHost.AnchorRecord
open MeasurementHost.HostQualification

let private text (root: JsonElement) (name: string) = root.GetProperty(name).GetString()

/// The canonical bytes of a host evidence record given as JSON, with the verified flags its evidence supports.
let canonicalRecord (json: string) : byte array option =
    try
        use doc = JsonDocument.Parse(json)
        let root = doc.RootElement
        let evidence = root.GetProperty("evidence")
        if evidence.ValueKind <> JsonValueKind.Array then None else
        let items =
            [ for item in evidence.EnumerateArray() ->
                let passed = item.GetProperty("passed")
                if passed.ValueKind <> JsonValueKind.True && passed.ValueKind <> JsonValueKind.False then failwith "passed"
                { Name = text item "name"; Passed = passed.GetBoolean(); Hash = text item "hash"; Run = text item "run" } ]
        let r: HostEvidence =
            { ScopeVersion = text root "scopeVersion"; HostId = text root "hostId"; InstallId = text root "installId"; OsBuild = text root "osBuild"
              FileSystem = text root "fileSystem"; Volume = text root "volume"; Device = text root "device"; Runtime = text root "runtime"
              ManagementPath = text root "managementPath"; Acl = text root "acl"; ServiceVersion = text root "serviceVersion"; ObserverVersion = text root "observerVersion"
              SourceCommit = text root "sourceCommit"; Build = text root "build"; Evidence = items; Verified = hostFlags items; KeyId = text root "keyId" }
        let bytes = encodeHostEvidence r
        decodeHostEvidence bytes |> Option.map (fun _ -> bytes)
    with _ -> None

/// The key id prefix the tool requires; it marks the key as a test key in every record the tool signs.
[<Literal>]
let TestKeyPrefix = "test-"

/// Signs the canonical record and its trust chain approval with the approver key when the record names `keyId` and `keyId`
/// is a test key id. Returns the record, its signature, the approval and its signature. None refuses.
let signRecord (key: ECDsa) (keyId: string) (json: string) (results: string) : (byte array * byte array * byte array * byte array) option =
    try
        if isNull key || String.IsNullOrWhiteSpace keyId || not (keyId.StartsWith(TestKeyPrefix, StringComparison.Ordinal)) || key.ExportParameters(false).Curve.Oid.Value <> "1.2.840.10045.3.1.7" then None else
        match canonicalRecord json with
        | Some bytes ->
            let signature = sign key bytes
            match decodeHostEvidence bytes with
            | Some r when verifyHostEvidenceForKey keyId key bytes signature ->
                let approval = encodeHostQualificationApproval (hostQualificationApproval r)
                Some (bytes, signature, approval, sign key approval)
            | _ -> None
        | None -> None
    with _ -> None

/// The observation as JSON with the record's field names.
let observationJson (o: HostObservation) : string =
    use stream = new MemoryStream()
    (
        use writer = new Utf8JsonWriter(stream)
        writer.WriteStartObject()
        for name, value in [ "osBuild", o.OsBuild; "fileSystem", o.FileSystem; "volume", o.Volume; "device", o.Device; "runtime", o.Runtime
                             "managementPath", o.ManagementPath; "acl", o.Acl; "serviceVersion", o.ServiceVersion; "observerVersion", o.ObserverVersion; "build", o.Build ] do
            writer.WriteString(name, value)
        writer.WriteEndObject()
    )
    Text.Encoding.UTF8.GetString(stream.ToArray())

/// `host-observe <directory> <service version> <observer version>` and
/// `host-evidence-sign <key.pem> <key id> <record.json>`. The signing command prints the record and its signature for the
/// local file and the approval and its signature for the trust chain, in base64. Exit code 1 and `host-qualification-refused` on any refusal,
/// including a signing run without GH164_HOST_EVIDENCE_TEST_SIGNING=1.
let command (name: string) (args: string array) : int =
    let refuse () = Console.Error.Write("host-qualification-refused\n"); 1
    try
        match name, args with
        | "host-observe", [| directory; serviceVersion; observerVersion |] ->
            match observeWindows directory serviceVersion observerVersion with
            | Some observed -> Console.Write(observationJson observed + "\n"); 0
            | None -> refuse ()
        | "host-evidence-sign", [| keyPath; keyId; recordPath |] when Environment.GetEnvironmentVariable("GH164_HOST_EVIDENCE_TEST_SIGNING") = "1" ->
            use key = ECDsa.Create()
            key.ImportFromPem(File.ReadAllText keyPath)
            match signRecord key keyId (File.ReadAllText recordPath) (Path.GetDirectoryName(Path.GetFullPath recordPath)) with
            | Some (bytes, signature, approval, approvalSignature) ->
                Console.Write(sprintf "{\"record\":\"%s\",\"signature\":\"%s\",\"approval\":\"%s\",\"approvalSignature\":\"%s\"}\n"
                                  (Convert.ToBase64String bytes) (Convert.ToBase64String signature) (Convert.ToBase64String approval) (Convert.ToBase64String approvalSignature))
                0
            | None -> refuse ()
        | _ -> refuse ()
    with _ -> refuse ()
