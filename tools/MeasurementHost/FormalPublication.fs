module MeasurementHost.FormalPublication

open System
open System.Globalization
open System.IO
open System.Text
open System.Text.Json
open System.Text.RegularExpressions
open FormalRunner
open FormalEvidence
open MeasurementHost.CollectionAdapter

// Pure parts of attempt publication (platform unit 5, third part): collector stdout normalization, sample and evidence
// bytes, the privacy check of the raw streams, and the stop record. FormalRun joins them to an attempt; only in-memory
// doubles publish anything. Nothing here reads files, starts processes or keeps raw output.

// The fixed source commit and browser of a fixed plan.
type FixedEnvironment = { SourceCommit: string; Browser: string }
// What a collector output must name, and the series warm-up count. Fixed is None for a plan without a fixed section.
type Target = { Engine: string; Workload: string; Stage: string; Warmup: int; Fixed: FixedEnvironment option }

let private lenient = UTF8Encoding(false, false)
let private hashPattern = Regex(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant)

// The last value of a key, as JSON.parse keeps the last of duplicate keys. None when x is not an object.
let private member' (name: string) (x: JsonElement) =
    if x.ValueKind <> JsonValueKind.Object then None
    else x.EnumerateObject() |> Seq.filter (fun p -> p.Name = name) |> Seq.tryLast |> Option.map (fun p -> p.Value)
let private textIs (expected: string) (x: JsonElement option) =
    match x with
    | Some v when v.ValueKind = JsonValueKind.String -> (try v.GetString() = expected with _ -> false)
    | _ -> false
let private isTrue (x: JsonElement option) = match x with Some v -> v.ValueKind = JsonValueKind.True | None -> false
let private finite (x: JsonElement option) =
    match x with
    | Some v when v.ValueKind = JsonValueKind.Number ->
        let mutable n = 0.0
        // + 0.0 writes negative zero as zero, as JSON.stringify does.
        if v.TryGetDouble(&n) && Double.IsFinite n && n >= 0.0 then Some(n + 0.0) else None
    | _ -> None

// Collector stdout to the evidence collector object, or None when the output is not a JSON object naming this group and
// the plan target with a metrics object (targetMatch). Mirrors classifyGh51FormalAttempt and collectorMismatch in
// tools/gh51-formal.mjs and tools/gh51-pilot.mjs: the bytes are read as UTF-8 like Buffer.toString, duplicate keys keep
// the last value, and only an exact true passes replayPass and hasPixels. The raw output is not kept.
let normalizeCollector (target: Target) (metrics: string list) (group: string) (stdout: byte array) : Collector option =
    try
        if isNull stdout then None else
        // A leading byte order mark is kept as text, so the parser refuses it as JSON.parse does.
        let text = lenient.GetString stdout
        use document = JsonDocument.Parse(text, JsonDocumentOptions(MaxDepth = 1024))
        let data = document.RootElement
        if data.ValueKind <> JsonValueKind.Object then None else
        let values = member' "metrics" data
        let targetMatch =
            textIs group (member' "group" data) && textIs target.Engine (member' "engine" data) &&
            textIs target.Workload (member' "workload" data) && textIs target.Stage (member' "stage" data) &&
            (match values with Some v -> v.ValueKind = JsonValueKind.Object | None -> false)
        if not targetMatch then None else
        let warmup = match finite (member' "warmup" data) with Some n -> n = float target.Warmup | None -> false
        let source, browser =
            match target.Fixed with
            | None -> true, true
            | Some f -> textIs f.SourceCommit (member' "sourceCommit" data) && isTrue (member' "sourceClean" data), textIs f.Browser (member' "browser" data)
        let frame =
            match member' "frameSha256" data with
            | Some v when v.ValueKind = JsonValueKind.String ->
                (try (let s = v.GetString() in if hashPattern.IsMatch s then Some s else None) with _ -> None)
            | _ -> None
        Some { Warmup = warmup; Source = source; Browser = browser; Replay = isTrue (member' "replayPass" data); Pixels = isTrue (member' "hasPixels" data)
               Frame = frame; Metrics = metrics |> List.map (fun name -> { Name = name; Value = finite (member' name values.Value) }) }
    with _ -> None

let private unconfirmedProcess method (p: Process) =
    p.Status = "not-run" || p.Cleanup = "unverified" ||
    (match method with WindowsJob -> not (List.contains p.Cleanup ["confirmed"; "not-started"]) | ProcessTree -> p.Status = "exit-failed")

// One adapter outcome as an evidence process. The collector is parsed only for an ok group with confirmed cleanup.
let processOf (target: Target) (metrics: string list) (method: Method) (o: Outcome) : Process =
    let proc = { Group = o.Group; Status = o.Status; Cleanup = o.TreeCleanup; Collector = None }
    if o.Status = "ok" && not (unconfirmedProcess method proc) then
        { proc with Collector = o.Stdout |> Option.bind (normalizeCollector target metrics o.Group) }
    else proc

let private timeText (t: DateTimeOffset) = t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)
let private json (write: Utf8JsonWriter -> unit) =
    use buffer = new MemoryStream()
    do
        use writer = new Utf8JsonWriter(buffer)
        write writer
    buffer.WriteByte 10uy
    buffer.ToArray()
let private number (writer: Utf8JsonWriter) (name: string) (value: float option) =
    match value with Some v -> writer.WriteNumber(name, v) | None -> writer.WriteNull name
let private sha256 (bytes: byte array) = Convert.ToHexString(Security.Cryptography.SHA256.HashData bytes).ToLowerInvariant()

let private changed (f: FixedAfter) = f.Source <> "clean" || f.Inputs <> "unchanged" || f.External <> "unchanged"
let private good (plan: Plan) (c: Collector) =
    c.Warmup && (not plan.Fixed || (c.Source && c.Browser)) && c.Replay && c.Pixels && List.forall (fun (m: Metric) -> m.Value.IsSome) c.Metrics

// Samples and evidence bytes for one attempt under gh164-formal-samples-v1 and gh164-formal-attempt-evidence-v1, computed
// with the evidence contract's rules. The bytes are then read back with FormalEvidence.validate, so a file that the
// validator would refuse (an invalid plan, more than 1 MiB, a rule mismatch) is never returned.
let buildAttempt (plan: Plan) (method: Method) (isolationAfter: string) (fixedAfter: FixedAfter option) (ended: DateTimeOffset) (processes: Process list)
    : Result<byte array * byte array * Evidence, unit> =
    try
        let methodText = methodName method
        let unconfirmed = unconfirmedProcess method
        let badProcess = processes |> List.exists (fun p -> p.Status <> "ok" || unconfirmed p)
        let badCollector = processes |> List.exists (fun p -> p.Collector |> Option.forall (good plan >> not))
        let collectors = processes |> List.choose (fun p -> p.Collector)
        let frameBad = collectors.Length = 3 && (collectors |> List.exists (fun c -> c.Frame.IsNone) || (collectors |> List.map (fun c -> c.Frame) |> List.distinct).Length <> 1)
        let fixedBad = (plan.Fixed && fixedAfter.IsNone) || (fixedAfter |> Option.exists changed)
        let valid = not (badProcess || badCollector || frameBad || isolationAfter <> "unchanged" || fixedBad)
        let stop =
            if processes |> List.exists unconfirmed then Some "cleanup-unconfirmed"
            elif fixedAfter |> Option.exists changed then Some "fixed-input-changed"
            else None
        let samples =
            [ for p in processes do
                for name in plan.Metrics do
                    if p.Status = "not-run" then yield p.Group, name, "missing", None
                    elif p.Status <> "ok" || unconfirmed p || p.Collector |> Option.forall (good plan >> not) then yield p.Group, name, "failed", None
                    else
                        let value = (p.Collector.Value.Metrics |> List.find (fun m -> m.Name = name)).Value
                        yield p.Group, name, (if valid then "ok" else "excluded"), value ]
        let identity (writer: Utf8JsonWriter) schema =
            writer.WriteString("schema", (schema: string))
            writer.WriteString("planId", plan.PlanId)
            writer.WriteString("runId", plan.RunId)
            writer.WriteString("cache", plan.Cache)
            writer.WriteNumber("attempt", plan.Attempt)
        let sampleBytes =
            json (fun writer ->
                writer.WriteStartObject()
                identity writer "gh164-formal-samples-v1"
                writer.WriteStartArray "samples"
                for group, metric, status, value in samples do
                    writer.WriteStartObject()
                    writer.WriteString("group", (group: string))
                    writer.WriteString("metric", (metric: string))
                    writer.WriteString("status", (status: string))
                    number writer "value" value
                    writer.WriteEndObject()
                writer.WriteEndArray()
                writer.WriteEndObject())
        let evidenceBytes =
            json (fun writer ->
                writer.WriteStartObject()
                identity writer "gh164-formal-attempt-evidence-v1"
                writer.WriteString("endedUtc", timeText ended)
                writer.WriteString("samplesSha256", sha256 sampleBytes)
                writer.WriteBoolean("valid", valid)
                match stop with Some s -> writer.WriteString("stop", s) | None -> writer.WriteNull "stop"
                writer.WriteString("isolationMethod", methodText)
                writer.WriteString("isolationAfter", isolationAfter)
                writer.WriteStartArray "processes"
                for p in processes do
                    writer.WriteStartObject()
                    writer.WriteString("group", p.Group)
                    writer.WriteString("status", p.Status)
                    writer.WriteString("treeCleanup", p.Cleanup)
                    match p.Collector with
                    | None -> writer.WriteNull "collector"
                    | Some c ->
                        writer.WriteStartObject "collector"
                        writer.WriteBoolean("targetMatch", true)
                        writer.WriteBoolean("warmupMatch", c.Warmup)
                        writer.WriteBoolean("sourceMatch", c.Source)
                        writer.WriteBoolean("browserMatch", c.Browser)
                        writer.WriteBoolean("replayPass", c.Replay)
                        writer.WriteBoolean("hasPixels", c.Pixels)
                        match c.Frame with Some f -> writer.WriteString("frameSha256", f) | None -> writer.WriteNull "frameSha256"
                        writer.WriteStartArray "metrics"
                        for m in c.Metrics do
                            writer.WriteStartObject()
                            writer.WriteString("name", m.Name)
                            number writer "value" m.Value
                            writer.WriteEndObject()
                        writer.WriteEndArray()
                        writer.WriteEndObject()
                    writer.WriteEndObject()
                writer.WriteEndArray()
                match fixedAfter with
                | None -> writer.WriteNull "fixedAfter"
                | Some f ->
                    writer.WriteStartObject "fixedAfter"
                    writer.WriteString("source", f.Source)
                    writer.WriteString("inputs", f.Inputs)
                    writer.WriteString("external", f.External)
                    writer.WriteEndObject()
                writer.WriteEndObject())
        // The validator requires the written valid and stop fields to match its own computation, so an Ok here agrees
        // with what was written.
        match validate plan sampleBytes evidenceBytes with
        | Ok evidence -> Ok(sampleBytes, evidenceBytes, evidence)
        | Error _ -> Error()
    with _ -> Error()

// A raw stream the UTF-8 check would read but not as written: a NUL byte (UTF-16 text, whose ASCII range is valid UTF-8
// with a NUL after each character, so a path in it does not match) or a leading UTF-8 BOM. A UTF-16 BOM (FF FE, FE FF)
// is already invalid UTF-8.
let private unreadable (bytes: byte array) =
    Array.contains 0uy bytes || (bytes.Length >= 3 && bytes[0] = 0xEFuy && bytes[1] = 0xBBuy && bytes[2] = 0xBFuy)

let private inspectRaw home user (bytes: byte array) = if unreadable bytes then Hold else inspectPublic home user bytes

// The privacy check of every launched child's raw stdout and stderr, before any normalization. A stream that was not read
// completely (output limit, drain timeout, read failure), is not valid UTF-8, holds a NUL byte or starts with a BOM is
// held: whether it hides a private path cannot be known, and that policy is an open decision of the evidence contract.
let scanStreams (home: string) (user: string) (outcomes: Outcome list) : PrivacyResult =
    let results =
        outcomes |> List.collect (fun o ->
            match o.Streams with
            | NoStreams -> []
            | Unfinished -> [ Hold ]
            | Complete(stdout, stderr) -> [ inspectRaw home user stdout; inspectRaw home user stderr ])
    if List.contains Hold results then Hold
    elif List.contains Private results then Private
    else Public

// Every plan-supplied text that a start marker, an active record, the files or a stop record would carry: the plan and
// run IDs, the series, the group names and the metric names. Each is checked in both written forms: the raw UTF-8 bytes
// (the barrier ledger writes strings as length-prefixed UTF-8) and a JSON string value written by Utf8JsonWriter with the
// default options (the marker, the files and the stop record). Some checks look only at quoted JSON strings, so a text
// can pass raw and fail as written.
let identityPublic (home: string) (user: string) (texts: string list) =
    let check bytes = try inspectPublic home user bytes = Public with _ -> false
    texts |> List.forall (fun (text: string) ->
        not (isNull text) && check (Encoding.UTF8.GetBytes text)
        && check (json (fun writer -> writer.WriteStartArray(); writer.WriteStringValue text; writer.WriteEndArray())))

let reasonCode = function
    | StopReason.CleanupUnconfirmed -> "cleanup-unconfirmed"
    | FixedInputChanged -> "fixed-input-changed"
    | PrivateEvidence -> "private-evidence"

// Automatic stop reasons of one attempt. Unconfirmed cleanup comes before a fixed input change, as in the evidence
// contract, and the fixed inputs are not rechecked after unconfirmed cleanup. A private path found in the same attempt
// is recorded as well (operator decision: both reasons, not one winner).
let stopReasons (cleanup: bool) (fixedChanged: bool) (privateFound: bool) =
    [ if cleanup then StopReason.CleanupUnconfirmed
      elif fixedChanged then FixedInputChanged
      if privateFound then PrivateEvidence ]

// A reason list a stop record can carry: one reason (v1), or a cleanup or fixed input reason followed by private-evidence (v3).
let canonicalReasons (reasons: StopReason list) =
    match reasons with
    | [ _ ] -> true
    | [ StopReason.CleanupUnconfirmed; PrivateEvidence ] | [ FixedInputChanged; PrivateEvidence ] -> true
    | _ -> false

let stopSchemaV1 = "gh164-formal-stop-v1"
let stopSchemaV3 = "gh164-formal-stop-v3"

// run.stopped.json bytes, UTF-8 without BOM, with a final LF, time in UTC. One reason keeps the unchanged v1 format
// (schema, planId, runId, reason, stoppedUtc). Two reasons use v3, which replaces reason with the reasons array.
// v2 stays the operator abort record. Any other reason list is refused with ArgumentException.
let stopRecordBytes (planId: string) (runId: string) (reasons: StopReason list) (stopped: DateTimeOffset) =
    if not (canonicalReasons reasons) then raise (ArgumentException "stop reasons")
    json (fun writer ->
        writer.WriteStartObject()
        writer.WriteString("schema", if reasons.Length = 1 then stopSchemaV1 else stopSchemaV3)
        writer.WriteString("planId", planId)
        writer.WriteString("runId", runId)
        match reasons with
        | [ reason ] -> writer.WriteString("reason", reasonCode reason)
        | _ ->
            writer.WriteStartArray "reasons"
            for reason in reasons do writer.WriteStringValue(reasonCode reason)
            writer.WriteEndArray()
        writer.WriteString("stoppedUtc", timeText stopped)
        writer.WriteEndObject())

type StopRecord = { PlanId: string; RunId: string; Reasons: StopReason list; StoppedUtc: DateTimeOffset }

let private strict = UTF8Encoding(false, true)
let private reasonOf = function
    | "cleanup-unconfirmed" -> Some StopReason.CleanupUnconfirmed
    | "fixed-input-changed" -> Some FixedInputChanged
    | "private-evidence" -> Some PrivateEvidence
    | _ -> None

// Strict reader of v1 and v3 automatic stop records. The bytes must be exactly what stopRecordBytes writes for the parsed
// values: key order, no duplicate or unknown keys, a canonical reason list, a final LF and no BOM. v2 (operator abort)
// and every other schema are refused; OperatorAbort.parse reads v2.
let parseStopRecord (bytes: byte array) : Result<StopRecord, unit> =
    try
        if isNull bytes || bytes.Length = 0 || bytes.Length > 64 * 1024 || bytes[bytes.Length - 1] <> 10uy then Error() else
        strict.GetString bytes |> ignore
        use document = JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
        let root = document.RootElement
        let text (name: string) = root.GetProperty(name).GetString()
        let reasons =
            match text "schema" with
            | s when s = stopSchemaV1 -> [ reasonOf (text "reason") ]
            | s when s = stopSchemaV3 -> [ for r in root.GetProperty("reasons").EnumerateArray() -> reasonOf (r.GetString()) ]
            | _ -> [ None ]
        let mutable stopped = DateTimeOffset.MinValue
        let timeRead = DateTimeOffset.TryParseExact(text "stoppedUtc", "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture,
                                                    DateTimeStyles.AssumeUniversal ||| DateTimeStyles.AdjustToUniversal, &stopped)
        let planId, runId = text "planId", text "runId"
        let isHash = not (isNull planId) && hashPattern.IsMatch planId
        let isRun = not (isNull runId) && runId.StartsWith("formal-", StringComparison.Ordinal) && strict.GetByteCount runId <= 128 && not (runId.Contains '/' || runId.Contains '\\')
        if not timeRead || not isHash || not isRun || List.contains None reasons then Error() else
        let reasons = List.choose id reasons
        // Rewriting the parsed values must give the same bytes; this rejects other key orders, extra or duplicate keys,
        // escapes and spacing.
        if canonicalReasons reasons && stopRecordBytes planId runId reasons stopped = bytes then
            Ok { PlanId = planId; RunId = runId; Reasons = reasons; StoppedUtc = stopped }
        else Error()
    with _ -> Error()
