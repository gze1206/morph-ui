module MeasurementHost.HostQualificationTool

// Unit 15: the host qualification commands. `host-observe` prints the host fields of the current host for the management
// directory of the host settings file (item 192 decision 1). `host-evidence-sign` is the approver's signing tool for a host evidence record: it reads the record as JSON and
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
              HostSettings = text root "hostSettings"; SourceCommit = text root "sourceCommit"; Build = text root "build"; Evidence = items; Verified = hostFlags items; KeyId = text root "keyId" }
        let bytes = encodeHostEvidence r
        decodeHostEvidence bytes |> Option.map (fun _ -> bytes)
    with _ -> None

/// Remaining list item 13: what the signing tool reads from a TRX file: the test run id and the result counters.
type TrxResult = { Run: string; Total: int; Passed: int; NotExecuted: int; Failed: int; Error: int; Timeout: int; Aborted: int }

[<Literal>]
let private TrxNamespace = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"

/// Reads a TRX file without a document type definition or external resolution. The root must be `TestRun` in the TRX
/// namespace with a lowercase GUID id and one `ResultSummary/Counters` element. None refuses.
let readTrx (bytes: byte array) : TrxResult option =
    try
        if isNull bytes || bytes.Length = 0 || bytes.Length > 67108864 then None else
        let settings = Xml.XmlReaderSettings(DtdProcessing = Xml.DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true)
        use stream = new MemoryStream(bytes, false)
        use reader = Xml.XmlReader.Create(stream, settings)
        let doc = Xml.XmlDocument(XmlResolver = null)
        doc.Load(reader)
        let root = doc.DocumentElement
        if isNull root || root.LocalName <> "TestRun" || root.NamespaceURI <> TrxNamespace then None else
        let names = Xml.XmlNamespaceManager(doc.NameTable)
        names.AddNamespace("t", TrxNamespace)
        let counters = root.SelectNodes("t:ResultSummary/t:Counters", names)
        let run = root.GetAttribute("id")
        let mutable parsed = Guid.Empty
        if counters.Count <> 1 || not (Guid.TryParseExact(run, "D", &parsed)) || parsed.ToString("D") <> run then None else
        let element = counters[0] :?> Xml.XmlElement
        // A required counter is a non-negative decimal integer; an absent optional counter is zero.
        let count (name: string) (required: bool) =
            let value = element.GetAttribute(name)
            if value = "" && not required then Some 0
            else match Int32.TryParse(value, Globalization.NumberStyles.None, Globalization.CultureInfo.InvariantCulture) with
                 | true, n -> Some n
                 | _ -> None
        match count "total" true, count "passed" true, count "failed" true, count "error" false, count "timeout" false, count "aborted" false, count "notExecuted" false with
        | Some total, Some passed, Some failed, Some error, Some timeout, Some aborted, Some notExecuted ->
            Some { Run = run; Total = total; Passed = passed; NotExecuted = notExecuted; Failed = failed; Error = error; Timeout = timeout; Aborted = aborted }
        | _ -> None
    with _ -> None

// A prerequisite unit pass record, `unit-N-pass`, may leave the opt-in experiments of its test suite not executed.
let private unitRecord (name: string) = name.StartsWith("unit-", StringComparison.Ordinal) && name.EndsWith("-pass", StringComparison.Ordinal)

/// Remaining list item 13: whether every evidence item names a TRX file directly in `results` (the qualification command's
/// output directory, beside the record) by its SHA-256 and its test run id, and every passed item's file ran at least one
/// passed test with no failed, errored, timed out or aborted test. A passed experiment item (any name but a `unit-N-pass`
/// record) also ran every test of its file: nothing not executed and as many passed as in total, as the qualification
/// command requires. A reparse point, a TRX file over 64 MiB, an unreadable TRX file or an item with no file refuses. The
/// experiments' expected test counts and the build that ran the tests are not in the TRX file and stay with the approver.
let resultsMatch (results: string) (r: HostEvidence) : bool =
    try
        if isNull (box r) || String.IsNullOrWhiteSpace results || not (Directory.Exists results) then false else
        let directory = DirectoryInfo(results)
        if directory.Attributes.HasFlag(FileAttributes.ReparsePoint) then false else
        let files = directory.GetFiles("*.trx", SearchOption.TopDirectoryOnly) |> Array.filter (fun f -> String.Equals(f.Extension, ".trx", StringComparison.OrdinalIgnoreCase))
        if files |> Array.exists (fun f -> f.Attributes.HasFlag(FileAttributes.ReparsePoint)) then false else
        let read =
            files |> Array.map (fun f ->
                // One handle, its length checked before reading.
                use stream = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.Read)
                if stream.Length > 67108864L then failwith "TRX file is too large"
                let bytes = Array.zeroCreate<byte> (int stream.Length)
                stream.ReadExactly(bytes, 0, bytes.Length)
                (SHA256.HashData bytes |> Convert.ToHexString).ToLowerInvariant(), readTrx bytes)
        let byHash = read |> Array.choose (fun (hash, result) -> result |> Option.map (fun t -> hash, t)) |> Map.ofArray
        read |> Array.forall (fun (_, result) -> result.IsSome) &&
        r.Evidence |> List.forall (fun item ->
            match byHash.TryFind item.Hash with
            | Some t ->
                t.Run = item.Run &&
                (not item.Passed || (t.Passed > 0 && t.Failed = 0 && t.Error = 0 && t.Timeout = 0 && t.Aborted = 0 &&
                                     (unitRecord item.Name || (t.NotExecuted = 0 && t.Passed = t.Total))))
            | None -> false)
    with _ -> false

/// The key id prefix the tool requires; it marks the key as a test key in every record the tool signs.
[<Literal>]
let TestKeyPrefix = "test-"

/// Signs the canonical record and its trust chain approval with the approver key when the record names `keyId`, `keyId`
/// is a test key id and every item matches a TRX file in `results` (`resultsMatch`). Returns the record, its signature, the approval and its signature. None refuses.
let signRecord (key: ECDsa) (keyId: string) (json: string) (results: string) : (byte array * byte array * byte array * byte array) option =
    try
        if isNull key || String.IsNullOrWhiteSpace keyId || not (keyId.StartsWith(TestKeyPrefix, StringComparison.Ordinal)) || key.ExportParameters(false).Curve.Oid.Value <> "1.2.840.10045.3.1.7" then None else
        match canonicalRecord json with
        | Some bytes ->
            let signature = sign key bytes
            match decodeHostEvidence bytes with
            | Some r when resultsMatch results r && verifyHostEvidenceForKey keyId key bytes signature ->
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
                             "managementPath", o.ManagementPath; "acl", o.Acl; "serviceVersion", o.ServiceVersion; "observerVersion", o.ObserverVersion; "hostSettings", o.HostSettings; "build", o.Build ] do
            writer.WriteString(name, value)
        writer.WriteEndObject()
    )
    Text.Encoding.UTF8.GetString(stream.ToArray())

/// `host-observe [<host-settings.json>]` and `host-evidence-sign <key.pem> <key id> <record.json>`. The observe command
/// reads the host settings file at the given path or at its fixed location (`HostSettings.defaultPath`) as an
/// administrator-owned setting, owned and writable only by `trusted` SIDs, and prints the observation with the hash of the
/// file. The signing command checks the record against the TRX files in
/// the record's directory. The signing command prints the record and its signature for the
/// local file and the approval and its signature for the trust chain, in base64. Exit code 1 and `host-qualification-refused` on any refusal,
/// including a signing run without GH164_HOST_EVIDENCE_TEST_SIGNING=1.
let internal commandWith (trusted: Set<string>) (name: string) (args: string array) : int =
    let refuse () = Console.Error.Write("host-qualification-refused\n"); 1
    try
        match name, args with
        | "host-observe", ([||] | [| _ |]) ->
            let path = if args.Length = 0 then MeasurementHost.HostSettings.defaultPath () else args[0]
            match MeasurementHost.FormalLock.observeSettings trusted path with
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

/// The commands with the settings file trusted only when BUILTIN\Administrators or SYSTEM own and alone may change it.
let command (name: string) (args: string array) : int = commandWith MeasurementHost.WindowsAclVerification.administratorSids name args
