module MeasurementHost.FormalRunRecordTests

open System
open System.Text
open Xunit
open MeasurementHost.FormalRunRecord

// Remaining list item 9: run.json, the start record of a formal run. Test values only; no real registration.
let private planId = String('a', 64)
let private registration =
    { BlobUrl = "https://github.com/gze1206/morph-ui/blob/" + String('c', 40) + "/docs/benchmarks/gh-164/formal-plan.json"
      BlobSha256 = planId; CommentUrl = "https://github.com/gze1206/morph-ui/pull/1#issuecomment-2"
      CommentCreatedUtc = DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc) }
let private record =
    { PlanId = planId; RunId = "formal-1"; StartedUtc = DateTime(2026, 12, 27, 1, 2, 3, 456, DateTimeKind.Utc); Registration = registration }
let private canonical =
    "{\"schema\":\"gh164-formal-run-v1\",\"planId\":\"" + planId + "\",\"runId\":\"formal-1\",\"startedUtc\":\"2026-12-27T01:02:03.456Z\"," +
    "\"registration\":{\"blobUrl\":\"https://github.com/gze1206/morph-ui/blob/" + String('c', 40) + "/docs/benchmarks/gh-164/formal-plan.json\"," +
    "\"blobSha256\":\"" + planId + "\",\"commentUrl\":\"https://github.com/gze1206/morph-ui/pull/1#issuecomment-2\"," +
    "\"commentCreatedUtc\":\"2026-12-01T00:00:00.000Z\"}}\n"

// GH-164 remaining item 9: the canonical bytes are the runner proposal's fields in order, without whitespace, with a final
// LF, and the reader returns the same record.
[<Fact>]
let ``run record bytes are canonical and read back`` () =
    match bytes record with
    | Some data ->
        Assert.Equal(canonical, Encoding.UTF8.GetString data)
        Assert.Equal(Some record, parse data)
    | None -> Assert.True(false, "a valid record was refused")

// GH-164 remaining item 9: the reader accepts only the exact canonical bytes.
[<Fact>]
let ``run record reader refuses anything but the canonical bytes`` () =
    let variants =
        [ "extra key", canonical.Replace("\"runId\"", "\"extra\":1,\"runId\"")
          "duplicate key", canonical.Replace("\"runId\"", "\"runId\":\"formal-2\",\"runId\"")
          "order", canonical.Replace("\"planId\":\"" + planId + "\",\"runId\":\"formal-1\"", "\"runId\":\"formal-1\",\"planId\":\"" + planId + "\"")
          "whitespace", canonical.Replace(",\"runId\"", ", \"runId\"")
          "escape", canonical.Replace("formal-1", "\\u0066ormal-1")
          "schema", canonical.Replace("gh164-formal-run-v1", "gh164-formal-run-v2")
          "no final LF", canonical.TrimEnd('\n')
          "CRLF", canonical.TrimEnd('\n') + "\r\n"
          "two LF", canonical + "\n"
          "seconds only", canonical.Replace("01:02:03.456Z", "01:02:03Z")
          "offset", canonical.Replace("01:02:03.456Z", "01:02:03.456+00:00")
          "microseconds", canonical.Replace("01:02:03.456Z", "01:02:03.4560Z")
          "missing registration field", canonical.Replace(",\"blobSha256\":\"" + planId + "\"", "")
          "number", canonical.Replace("\"formal-1\"", "1") ]
    for name, text in variants do
        Assert.True((parse (Encoding.UTF8.GetBytes text)).IsNone, sprintf "%s was accepted" name)
    Assert.True((parse (Array.append [| 0xEFuy; 0xBBuy; 0xBFuy |] (Encoding.UTF8.GetBytes canonical))).IsNone, "a BOM was accepted")
    Assert.True((parse null).IsNone, "no bytes were accepted")
    Assert.True((parse [||]).IsNone, "empty bytes were accepted")

// GH-164 remaining item 9: a record is written only for a registration of its plan made before the run started, with the
// identifiers and times run.json can hold exactly.
[<Fact>]
let ``run record refuses a registration of another plan or time`` () =
    let blob = "https://github.com/gze1206/morph-ui/blob/" + String('c', 40) + "/"
    let changes: (string * RunRecord) list =
        [ "plan id case", { record with PlanId = planId.ToUpperInvariant(); Registration = { registration with BlobSha256 = planId.ToUpperInvariant() } }
          "run id prefix", { record with RunId = "trial-1" }
          "run id path", { record with RunId = "formal-1/x" }
          "run id length", { record with RunId = "formal-" + String('r', 122) }
          "blob hash", { record with Registration = { registration with BlobSha256 = String('b', 64) } }
          "blob repository", { record with Registration = { registration with BlobUrl = registration.BlobUrl.Replace("gze1206/morph-ui", "other/morph-ui") } }
          "blob scheme", { record with Registration = { registration with BlobUrl = registration.BlobUrl.Replace("https:", "http:") } }
          "blob commit", { record with Registration = { registration with BlobUrl = registration.BlobUrl.Replace(String('c', 40), String('c', 39)) } }
          "blob parent", { record with Registration = { registration with BlobUrl = blob + "docs/../plan.json" } }
          "blob extension", { record with Registration = { registration with BlobUrl = blob + "docs/plan.txt" } }
          "blob query", { record with Registration = { registration with BlobUrl = registration.BlobUrl + "?raw=1" } }
          "blob repository suffix", { record with Registration = { registration with BlobUrl = registration.BlobUrl.Replace("gze1206/morph-ui/", "gze1206/morph-ui-x/") } }
          "blob userinfo", { record with Registration = { registration with BlobUrl = registration.BlobUrl.Replace("https://", "https://u@") } }
          "blob port", { record with Registration = { registration with BlobUrl = registration.BlobUrl.Replace("github.com", "github.com:443") } }
          "blob host case", { record with Registration = { registration with BlobUrl = registration.BlobUrl.Replace("github.com", "GitHub.com") } }
          "blob fragment", { record with Registration = { registration with BlobUrl = registration.BlobUrl + "#L1" } }
          "blob final LF", { record with Registration = { registration with BlobUrl = registration.BlobUrl + "\n" } }
          "blob encoded slash", { record with Registration = { registration with BlobUrl = blob + "docs%2Fplan.json" } }
          "blob dot segment", { record with Registration = { registration with BlobUrl = blob + ".git/plan.json" } }
          "comment issue", { record with Registration = { registration with CommentUrl = "https://github.com/gze1206/morph-ui/issues/1#issuecomment-2" } }
          "comment zero", { record with Registration = { registration with CommentUrl = "https://github.com/gze1206/morph-ui/pull/0#issuecomment-2" } }
          "comment leading zero", { record with Registration = { registration with CommentUrl = "https://github.com/gze1206/morph-ui/pull/01#issuecomment-2" } }
          "comment repository suffix", { record with Registration = { registration with CommentUrl = registration.CommentUrl.Replace("gze1206/morph-ui/", "gze1206/morph-ui-x/") } }
          "comment files", { record with Registration = { registration with CommentUrl = "https://github.com/gze1206/morph-ui/pull/1/files#issuecomment-2" } }
          "comment port", { record with Registration = { registration with CommentUrl = registration.CommentUrl.Replace("github.com", "github.com:443") } }
          "comment final LF", { record with Registration = { registration with CommentUrl = registration.CommentUrl + "\n" } }
          "comment at start", { record with Registration = { registration with CommentCreatedUtc = record.StartedUtc } }
          "comment after start", { record with Registration = { registration with CommentCreatedUtc = record.StartedUtc.AddMilliseconds 1.0 } }
          "local start", { record with StartedUtc = DateTime(2026, 12, 27, 1, 2, 3, 456, DateTimeKind.Local) }
          "unspecified comment", { record with Registration = { registration with CommentCreatedUtc = DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Unspecified) } }
          "sub-millisecond start", { record with StartedUtc = record.StartedUtc.AddTicks 1L }
          "null run id", { record with RunId = null }
          "null registration", { record with Registration = Unchecked.defaultof<Registration> } ]
    for name, changed in changes do
        Assert.True((try (bytes changed).IsNone with _ -> false), sprintf "%s was accepted" name)
        Assert.False((try valid changed with _ -> true), sprintf "%s was valid" name)
    Assert.True(registered planId "formal-1" registration)
    Assert.False(registered (String('b', 64)) "formal-1" registration)
    Assert.False(registered planId "trial-1" registration)
    Assert.False((try registered planId "formal-1" Unchecked.defaultof<Registration> with _ -> true), "a missing registration was registered")

// GH-164 remaining item 9: run.json is at most 4096 bytes. The writer refuses a longer record and the reader refuses
// longer bytes before decoding them.
[<Fact>]
let ``run record bytes are capped`` () =
    let cap = 4096
    let withPath n = { record with Registration = { registration with BlobUrl = "https://github.com/gze1206/morph-ui/blob/" + String('c', 40) + "/" + String('p', n) + ".json" } }
    let short = (bytes (withPath 1)).Value.Length
    let fits = withPath (cap - short + 1)
    match bytes fits with
    | Some data ->
        Assert.Equal(cap, data.Length)
        Assert.Equal(Some fits, parse data)
        let longer = Encoding.ASCII.GetBytes((Encoding.ASCII.GetString data).Replace(".json\"", "p.json\""))
        Assert.Equal(cap + 1, longer.Length)
        Assert.True((parse longer).IsNone, "bytes over the cap were read")
    | None -> Assert.True(false, "a record of the cap was refused")
    Assert.True((bytes (withPath (cap - short + 2))).IsNone, "a record over the cap was accepted")
