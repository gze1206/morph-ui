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

// The last value of a key, as JSON.parse keeps the last of duplicate keys.
let private member' (name: string) (x: JsonElement) =
    x.EnumerateObject() |> Seq.filter (fun p -> p.Name = name) |> Seq.tryLast |> Option.map (fun p -> p.Value)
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
    raise (NotImplementedException())

let private unconfirmedProcess method (p: Process) =
    p.Status = "not-run" || p.Cleanup = "unverified" ||
    (match method with WindowsJob -> not (List.contains p.Cleanup ["confirmed"; "not-started"]) | ProcessTree -> p.Status = "exit-failed")

// One adapter outcome as an evidence process. The collector is parsed only for an ok group with confirmed cleanup.
let processOf (target: Target) (metrics: string list) (method: Method) (o: Outcome) : Process =
    raise (NotImplementedException())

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
    raise (NotImplementedException())

// The privacy check of every launched child's raw stdout and stderr, before any normalization. A stream that was not read
// completely (output limit, drain timeout, read failure) or is not valid UTF-8 is held: whether it hides a private path
// cannot be known, and that policy is an open decision of the evidence contract.
let scanStreams (home: string) (user: string) (outcomes: Outcome list) : PrivacyResult =
    raise (NotImplementedException())

let reasonCode = function
    | StopReason.CleanupUnconfirmed -> "cleanup-unconfirmed"
    | FixedInputChanged -> "fixed-input-changed"
    | PrivateEvidence -> "private-evidence"

// Automatic stop reasons of one attempt. Unconfirmed cleanup comes before a fixed input change, as in the evidence
// contract, and the fixed inputs are not rechecked after unconfirmed cleanup. A private path found in the same attempt
// is recorded as well (operator decision: both reasons, not one winner).
let stopReasons (cleanup: bool) (fixedChanged: bool) (privateFound: bool) : StopReason list =
    raise (NotImplementedException())

// A reason list a stop record can carry: one reason (v1), or a cleanup or fixed input reason followed by private-evidence (v3).
let canonicalReasons (reasons: StopReason list) =
    match reasons with
    | [ _ ] -> true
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
    raise (NotImplementedException())
