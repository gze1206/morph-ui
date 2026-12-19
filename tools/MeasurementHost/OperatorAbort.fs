module MeasurementHost.OperatorAbort

open System
open System.Globalization
open System.IO
open System.Security.Cryptography
open System.Text
open System.Text.Json
open FormalRunner

// The v1 stop vocabulary lives in gh164-formal-attempt-evidence-v1 and is unchanged.
// Operator abort is a separate, explicitly versioned stop record; v1 readers keep refusing it.
let schema = "gh164-formal-stop-v2"
let reason = "operator-abort"

type Record = {
    Schema: string; Reason: string; PlanId: string; RunId: string; HostId: string; InstallId: string
    OperatorId: string; ApproverId: string; ApprovalReference: string; EvidenceSha256: string
    RequestedUtc: DateTimeOffset; ApprovalExpiryUtc: DateTimeOffset; Signature: string
}

type Snapshot = { Published: Map<string, byte array>; Stopped: Set<string> }

let private keys = ["schema"; "reason"; "planId"; "runId"; "hostId"; "installId"; "operatorId"; "approverId"; "approvalReference"; "evidenceSha256"; "requestedUtc"; "approvalExpiryUtc"; "signature"]
let private limit = 64 * 1024
let private timeFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'"
let private strict = UTF8Encoding(false, true)
let private hex (bytes: byte array) = Convert.ToHexString(bytes).ToLowerInvariant()
let private isHash (s: string) = not (isNull s) && s.Length = 64 && Seq.forall (fun c -> c >= '0' && c <= '9' || c >= 'a' && c <= 'f') s
let private isCode (s: string) = not (String.IsNullOrEmpty s) && s.Length <= 128 && Seq.forall (fun c -> c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c = '-') s
let private isText (s: string) =
    not (String.IsNullOrWhiteSpace s) && s = s.Trim() && s.Length <= 256 &&
    (try strict.GetByteCount s |> ignore; true with :? EncoderFallbackException -> false)
let private isRun (s: string) =
    isText s && s.StartsWith("formal-", StringComparison.Ordinal) && strict.GetByteCount s <= 128 && not (s.Contains '/' || s.Contains '\\')
let private isTime (t: DateTimeOffset) = t.Offset = TimeSpan.Zero && t.Ticks % TimeSpan.TicksPerMillisecond = 0L

let private payload (r: Record) =
    use buffer = new MemoryStream()
    do
        use writer = new Utf8JsonWriter(buffer)
        writer.WriteStartObject()
        let values = [r.Schema; r.Reason; r.PlanId; r.RunId; r.HostId; r.InstallId; r.OperatorId; r.ApproverId; r.ApprovalReference; r.EvidenceSha256
                      r.RequestedUtc.ToString(timeFormat, CultureInfo.InvariantCulture); r.ApprovalExpiryUtc.ToString(timeFormat, CultureInfo.InvariantCulture); r.Signature]
        for key, value in List.zip keys values do writer.WriteString(key, value)
        writer.WriteEndObject()
    buffer.WriteByte 10uy
    buffer.ToArray()

// Fixture approval only: a test HMAC stands in for an independent approver signature.
let private approvalSignature (r: Record) =
    use mac = new HMACSHA256(Encoding.UTF8.GetBytes("operator-abort-fixture-approval"))
    mac.ComputeHash(payload { r with Signature = "" }) |> hex
let internal sign (r: Record) = { r with Signature = approvalSignature r }

let private valid (r: Record) =
    not (obj.ReferenceEquals(r, null)) && r.Schema = schema && r.Reason = reason && isHash r.PlanId && isRun r.RunId &&
    isText r.HostId && isText r.InstallId && isCode r.OperatorId && isCode r.ApproverId && r.OperatorId <> r.ApproverId &&
    isCode r.ApprovalReference && isHash r.EvidenceSha256 && isTime r.RequestedUtc && isTime r.ApprovalExpiryUtc &&
    r.RequestedUtc < r.ApprovalExpiryUtc && isHash r.Signature

let serialize (r: Record) : Result<byte array, Error> = if valid r then Ok (payload r) else Error InvalidInput

// Strict reader: exact keys, string values, exact schema and reason, canonical bytes only.
let parse (bytes: byte array) : Result<Record, Error> =
    try
        if isNull bytes || bytes.Length = 0 || bytes.Length > limit || bytes[bytes.Length - 1] <> 10uy then Error InvalidInput
        elif bytes.Length >= 3 && bytes[0] = 0xefuy && bytes[1] = 0xbbuy && bytes[2] = 0xbfuy then Error InvalidInput
        else
            strict.GetString bytes |> ignore
            use document = JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
            let root = document.RootElement
            if root.ValueKind <> JsonValueKind.Object then Error InvalidInput
            else
                let names = root.EnumerateObject() |> Seq.map _.Name |> Seq.toList
                if names <> keys || root.EnumerateObject() |> Seq.exists (fun p -> p.Value.ValueKind <> JsonValueKind.String) then Error InvalidInput
                else
                    let get (key: string) = root.GetProperty(key).GetString()
                    let time key =
                        let mutable value = DateTimeOffset.MinValue
                        if DateTimeOffset.TryParseExact(get key, timeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal ||| DateTimeStyles.AdjustToUniversal, &value) then Some value else None
                    match time "requestedUtc", time "approvalExpiryUtc" with
                    | Some requested, Some expiry ->
                        let r = { Schema = get "schema"; Reason = get "reason"; PlanId = get "planId"; RunId = get "runId"; HostId = get "hostId"; InstallId = get "installId"
                                  OperatorId = get "operatorId"; ApproverId = get "approverId"; ApprovalReference = get "approvalReference"; EvidenceSha256 = get "evidenceSha256"
                                  RequestedUtc = requested; ApprovalExpiryUtc = expiry; Signature = get "signature" }
                        if valid r && payload r = bytes then Ok r else Error InvalidInput
                    | _ -> Error InvalidInput
    with :? JsonException | :? DecoderFallbackException | :? ArgumentException | :? InvalidOperationException -> Error InvalidInput

// The evidence hash must match the exact evidence bytes the operator supplied.
let read (bytes: byte array) (evidence: byte array) : Result<Record, Error> =
    if isNull evidence then Error InvalidInput
    else
        match parse bytes with
        | Ok r when r.EvidenceSha256 = hex (SHA256.HashData evidence) -> Ok r
        | _ -> Error InvalidInput

let private copy (s: Snapshot) = { s with Published = s.Published |> Map.map (fun _ v -> Array.copy v) }

// In-memory double only. Publication models an atomic no-replace create keyed by run;
// real storage, durability, process termination and signatures are not exercised here.
type internal Fixture private (anchor: MeasurementHost.AnchorProtocol.TestDouble, recovery: MeasurementHost.Recovery.Fixture, saved: Snapshot option) =
    let gate = obj ()
    let mutable published = saved |> Option.map (fun s -> (copy s).Published) |> Option.defaultValue Map.empty
    let mutable stopped = saved |> Option.map _.Stopped |> Option.defaultValue Set.empty
    // Any unreadable or misfiled record blocks every run; it is never repaired automatically.
    let corrupt = published |> Map.exists (fun key bytes -> match parse bytes with Ok r -> r.RunId <> key | Error _ -> true)
    new(anchor, recovery) = Fixture(anchor, recovery, None)
    static member Restore(anchor, recovery, saved: Snapshot) = Fixture(anchor, recovery, Some saved)
    member _.Snapshot() = lock gate (fun () -> copy { Published = published; Stopped = stopped })
    // Test hook between the existence check and publication, inside the publication lock.
    member val BeforePublish: unit -> unit = ignore with get, set
    // childExited is the runner's own observation (for example PID absence). It is deliberately unused:
    // only a resolved barrier record may end a child, and this double does not model child start records.
    member this.Abort(operatorId: string, record: Record, evidence: byte array, childExited: bool, now: DateTimeOffset, fault: string) =
        ignore childExited
        let state = anchor.Snapshot()
        let identity = state.Baselines |> Option.exists (fun b -> not (obj.ReferenceEquals(record, null)) && b.Host = record.HostId && b.Install = record.InstallId)
        let authorized =
            operatorId = "fixture-operator" && identity &&
            (match read (match serialize record with Ok b -> b | Error _ -> null) evidence with Ok r -> r = record | Error _ -> false) &&
            record.OperatorId = operatorId && record.ApproverId = "fixture-approver" && record.Signature = approvalSignature record &&
            record.RequestedUtc <= now && now < record.ApprovalExpiryUtc
        if not authorized || not (List.contains fault ["none"; "before-publish"; "publish-lost"]) then false
        else lock gate (fun () ->
            // The stop takes effect before publication, so a failed or uncertain publish still forbids resuming.
            stopped <- stopped.Add record.RunId
            if published.ContainsKey record.RunId then false
            elif fault = "before-publish" then false
            else
                this.BeforePublish ()
                published <- published.Add(record.RunId, payload record)
                fault <> "publish-lost")
    // A run may start a child only if it was never aborted and the shared recovery gate verifies a resolved barrier.
    member _.CanStartChild(runId: string) =
        let blocked = lock gate (fun () -> corrupt || stopped.Contains runId || published.ContainsKey runId)
        not blocked && recovery.CanRun()
