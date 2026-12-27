module MeasurementHost.FormalRunRecord

open System
open System.Globalization
open System.Text
open System.Text.Json
open System.Text.RegularExpressions

// Remaining list item 9: run.json, the start record of one formal run (runner proposal, run directory and file schema).
// It holds `schema`, `planId`, `runId`, `startedUtc` and `registration`, and `registration` holds only the immutable public
// blob and comment identifiers and the plan hash. The bytes are canonical: BOM-free UTF-8, the keys in this order, no
// whitespace and a final LF. The reader accepts only those exact bytes. The registration fields are taken from verified
// registration evidence; this module checks their form, not the registration itself.

/// The public registration of the plan: the blob of the plan bytes at a commit and the comment that froze it.
type Registration = { BlobUrl: string; BlobSha256: string; CommentUrl: string; CommentCreatedUtc: DateTime }

type RunRecord = { PlanId: string; RunId: string; StartedUtc: DateTime; Registration: Registration }

[<Literal>]
let FileName = "run.json"

[<Literal>]
let Schema = "gh164-formal-run-v1"

let private hash = Regex(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant)
let private run = Regex(@"\Aformal-[A-Za-z0-9._-]{1,121}\z", RegexOptions.CultureInvariant)
let private blob = Regex(@"\Ahttps://github\.com/gze1206/morph-ui/blob/[0-9a-f]{40}/(?:[A-Za-z0-9_-][A-Za-z0-9._-]*/)*[A-Za-z0-9_-][A-Za-z0-9._-]*\.json\z", RegexOptions.CultureInvariant)
let private comment = Regex(@"\Ahttps://github\.com/gze1206/morph-ui/pull/[1-9][0-9]*#issuecomment-[1-9][0-9]*\z", RegexOptions.CultureInvariant)
let private utcFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'"
let private strict = UTF8Encoding(false, true)

/// The canonical UTC text of the run files: millisecond precision and Z.
let utcText (value: DateTime) = value.ToString(utcFormat, CultureInfo.InvariantCulture)

// A UTC instant that the canonical text represents exactly.
let private exactUtc (value: DateTime) =
    value.Kind = DateTimeKind.Utc && value.Ticks % TimeSpan.TicksPerMillisecond = 0L && value.Year >= 2000 && value.Year <= 9999

/// The registration belongs to the plan and run and was made before the run started.
let valid (record: RunRecord) =
    not (isNull (box record)) && not (isNull (box record.Registration)) &&
    (let r = record.Registration
     not (isNull record.PlanId || isNull record.RunId || isNull r.BlobUrl || isNull r.BlobSha256 || isNull r.CommentUrl) &&
     hash.IsMatch record.PlanId && run.IsMatch record.RunId && r.BlobSha256 = record.PlanId &&
     blob.IsMatch r.BlobUrl && comment.IsMatch r.CommentUrl &&
     exactUtc record.StartedUtc && exactUtc r.CommentCreatedUtc && r.CommentCreatedUtc < record.StartedUtc)

/// The canonical bytes of a valid record; None otherwise.
let bytes (record: RunRecord) : byte array option =
    if not (valid record) then None else
    let r = record.Registration
    // Every value matches a pattern without characters JSON escapes, so the text is written as is.
    let text =
        sprintf "{\"schema\":\"%s\",\"planId\":\"%s\",\"runId\":\"%s\",\"startedUtc\":\"%s\",\"registration\":{\"blobUrl\":\"%s\",\"blobSha256\":\"%s\",\"commentUrl\":\"%s\",\"commentCreatedUtc\":\"%s\"}}\n"
            Schema record.PlanId record.RunId (utcText record.StartedUtc) r.BlobUrl r.BlobSha256 r.CommentUrl (utcText r.CommentCreatedUtc)
    Some(Encoding.ASCII.GetBytes text)

/// The record of exactly canonical bytes; None for anything else.
let parse (data: byte array) : RunRecord option =
    try
        if isNull data || data.Length = 0 || data.Length > 4096 then None else
        use document = JsonDocument.Parse(strict.GetString data)
        let root = document.RootElement
        let text (x: JsonElement) name = x.GetProperty(name: string).GetString()
        let time (x: JsonElement) name =
            DateTime.ParseExact(text x name, utcFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal ||| DateTimeStyles.AdjustToUniversal)
        let registration = root.GetProperty "registration"
        let record =
            { PlanId = text root "planId"; RunId = text root "runId"; StartedUtc = time root "startedUtc"
              Registration =
                { BlobUrl = text registration "blobUrl"; BlobSha256 = text registration "blobSha256"
                  CommentUrl = text registration "commentUrl"; CommentCreatedUtc = time registration "commentCreatedUtc" } }
        // Rebuilding the bytes rejects other keys, duplicates, order, whitespace, escapes, the schema and the final LF.
        match bytes record with
        | Some canonical when canonical = data -> Some record
        | _ -> None
    with _ -> None

/// The registration has the form a run record of this plan and run needs, for any start after the comment.
let registered (planId: string) (runId: string) (registration: Registration) =
    valid { PlanId = planId; RunId = runId; StartedUtc = DateTime(9999, 12, 31, 0, 0, 0, DateTimeKind.Utc); Registration = registration }
