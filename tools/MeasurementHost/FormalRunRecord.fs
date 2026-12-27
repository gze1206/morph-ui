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

/// Red stub: not implemented.
let valid (_: RunRecord) = false
let bytes (_: RunRecord) : byte array option = None
let parse (_: byte array) : RunRecord option = None
let registered (_: string) (_: string) (_: Registration) = true
