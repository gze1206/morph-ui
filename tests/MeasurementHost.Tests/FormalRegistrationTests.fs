module MeasurementHost.FormalRegistrationTests

open System
open System.Net
open System.Net.Http
open System.Text
open System.Text.Json
open System.Threading.Tasks
open Xunit
open MeasurementHost.FormalPlanConfigTests

// Item 192, decision 4: the public registration of a formal plan, authenticated against GitHub records with the pilot
// registration rules and the formal plan schema. GitHub is replaced by injected lookups and a fake HTTP handler; no network,
// token or real registration is used.

let private commit = String('c', 40)
let private created = "2026-12-20T01:02:03Z"
let private recordUrl = "https://github.com/gze1206/morph-ui/pull/164#issuecomment-123456"

/// The registration records of one case: the freeze and start records, the GitHub comment and contents responses, and
/// the plan bytes.
type private Parts = { Freeze: string; Start: string; Comment: string; Contents: string; Bytes: byte array }

let private partsFor (bytes: byte array) (path: string) (blob: byte array) =
    let planId = hex bytes
    let planUrl = "https://github.com/gze1206/morph-ui/blob/" + commit + "/" + path
    { Freeze = sprintf "{\"planId\":\"%s\",\"commit\":\"%s\",\"planUrl\":\"%s\",\"recordUrl\":\"%s\",\"timestamp\":\"%s\"}" planId commit planUrl recordUrl created
      Start = sprintf "{\"planId\":\"%s\",\"timestamp\":\"2026-12-21T00:00:00Z\"}" planId
      Comment =
          sprintf "{\"id\":123456,\"html_url\":\"%s\",\"issue_url\":\"https://api.github.com/repos/gze1206/morph-ui/issues/164\",\"author_association\":\"OWNER\",\"body\":\"Formal plan %s frozen at %s\",\"created_at\":\"%s\",\"updated_at\":\"%s\"}"
              recordUrl planId planUrl created created
      Contents = sprintf "{\"type\":\"file\",\"path\":\"%s\",\"encoding\":\"base64\",\"content\":\"%s\"}" path (Convert.ToBase64String blob)
      Bytes = bytes }

let private planPath = "docs/benchmarks/gh-51/formal-plan.json"
let private valid = partsFor (planBytes fillers) planPath (planBytes fillers)

let private expected: MeasurementHost.FormalRunRecord.Registration =
    { BlobUrl = "https://github.com/gze1206/morph-ui/blob/" + commit + "/" + planPath; BlobSha256 = hex (planBytes fillers)
      CommentUrl = recordUrl; CommentCreatedUtc = DateTime(2026, 12, 20, 1, 2, 3, DateTimeKind.Utc) }

// The GitHub resources of the parts by API path, as the pilot lookup asks for them.
let private responsesOf (parts: Parts) (path: string) =
    let contentsPath =
        use freeze = JsonDocument.Parse(parts.Freeze)
        let url = freeze.RootElement.GetProperty("planUrl").GetString()
        "repos/gze1206/morph-ui/contents/" + url.Substring(("https://github.com/gze1206/morph-ui/blob/" + commit + "/").Length) + "?ref=" + commit
    if path = "repos/gze1206/morph-ui/issues/comments/123456" then Some parts.Comment
    elif path = contentsPath then Some parts.Contents
    else None

let private authenticate (parts: Parts) =
    let lookup path =
        match responsesOf parts path with
        | Some text -> text
        | None -> invalidArg "path" path
    MeasurementHost.Program.formalRegistration lookup parts.Bytes parts.Freeze parts.Start

[<Fact>]
let ``formal registration returns the authenticated blob and comment`` () =
    Assert.Equal(Some expected, authenticate valid)

[<Fact>]
let ``formal registration refuses records that do not authenticate`` () =
    let pilot = Encoding.UTF8.GetBytes((planText fillers "win32-x64").Replace("gh164-fsharp-formal-v1", "gh164-fsharp-pilot-v1"))
    let other = planBytes { fillers with Input = String('d', 64) }
    let home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).Replace(@"\", @"\\")
    let replace (old: string) (value: string) (text: string) =
        if not (text.Contains old) then failwithf "case does not apply: %s" old
        text.Replace(old, value)
    let cases =
        [ // The plan path rule of the pilot: docs/benchmarks/gh-51/<name>.json.
          "plan directory", partsFor valid.Bytes "docs/benchmarks/formal-plan.json" valid.Bytes
          "plan subdirectory", partsFor valid.Bytes "docs/benchmarks/gh-51/formal/plan.json" valid.Bytes
          "plan extension", partsFor valid.Bytes "docs/benchmarks/gh-51/formal-plan.txt" valid.Bytes
          // The formal schema, not the pilot schema.
          "pilot plan", partsFor pilot planPath pilot
          // The blob at the commit is the plan.
          "blob", partsFor valid.Bytes planPath other
          "contents type", { valid with Contents = replace "\"type\":\"file\"" "\"type\":\"dir\"" valid.Contents }
          "contents path", { valid with Contents = replace ("\"path\":\"" + planPath) "\"path\":\"docs/benchmarks/gh-51/other.json" valid.Contents }
          // An unedited comment of an authorized author, at the freeze time, naming only this plan and blob.
          "author", { valid with Comment = replace "\"OWNER\"" "\"CONTRIBUTOR\"" valid.Comment }
          "no association", { valid with Comment = replace "\"OWNER\"" "\"NONE\"" valid.Comment }
          "edited", { valid with Comment = replace ("\"updated_at\":\"" + created) "\"updated_at\":\"2026-12-20T01:02:04Z" valid.Comment }
          "freeze time", { valid with Freeze = replace created "2026-12-20T01:02:04Z" valid.Freeze }
          "comment id", { valid with Comment = replace "\"id\":123456" "\"id\":123457" valid.Comment }
          "html url", { valid with Comment = replace ("\"html_url\":\"" + recordUrl) ("\"html_url\":\"" + recordUrl + "0") valid.Comment }
          "issue url", { valid with Comment = replace "issues/164\"" "issues/165\"" valid.Comment }
          "two ids", { valid with Comment = replace "Formal plan " ("Formal plan " + String('e', 64) + " ") valid.Comment }
          "no link", { valid with Comment = replace " frozen at https://" " frozen at http:/" valid.Comment }
          "duplicate key", { valid with Comment = replace "{\"id\":123456," "{\"id\":123456,\"id\":123456," valid.Comment }
          "private path", { valid with Comment = replace "Formal plan " ("Formal plan " + home + " ") valid.Comment }
          // The freeze and start records.
          "start order", { valid with Start = replace "2026-12-21T00:00:00Z" created valid.Start }
          "start plan", { valid with Start = replace (hex valid.Bytes) (String('f', 64)) valid.Start }
          "freeze plan", { valid with Freeze = replace (hex valid.Bytes) (String('f', 64)) valid.Freeze }
          "freeze key", { valid with Freeze = replace "{\"planId\"" "{\"extra\":1,\"planId\"" valid.Freeze }
          "freeze json", { valid with Freeze = valid.Freeze + "}" }
          "freeze bom", { valid with Freeze = "\uFEFF" + valid.Freeze }
          "freeze array", { valid with Freeze = "[" + valid.Freeze + "]" }
          "plan bytes", { valid with Bytes = Array.append valid.Bytes [| 0x20uy |] }
          // A plan over the plan reader's limit, registered at GitHub with its own hash.
          "plan size", (let big = Array.append valid.Bytes (Array.create (MeasurementHost.Program.rawLimit + 1 - valid.Bytes.Length) 0x20uy) in partsFor big planPath big)
          "no bytes", { valid with Bytes = null }
          "no freeze", { valid with Freeze = null } ]
    let accepted = cases |> List.filter (fun (_, parts) -> (try (authenticate parts).IsSome with _ -> true)) |> List.map fst
    Assert.Equal<string list>([], accepted)
    // A lookup that fails (network, permission, rate limit) refuses.
    let failing = MeasurementHost.Program.formalRegistration (fun _ -> raise (HttpRequestException "offline")) valid.Bytes valid.Freeze valid.Start
    Assert.Equal(None, failing)

// A fake GitHub API: answers the parts' resources with `status`, and counts the requests.
type private FakeGitHub(parts: Parts, status: HttpStatusCode) =
    inherit HttpMessageHandler()
    member val Requests = ResizeArray<string>()
    override this.SendAsync(request, _) =
        this.Requests.Add(request.RequestUri.AbsoluteUri)
        let path = request.RequestUri.PathAndQuery.TrimStart('/')
        let response = new HttpResponseMessage(status)
        response.Content <- new StringContent(defaultArg (responsesOf parts path) "{}", Encoding.UTF8, "application/json")
        Task.FromResult response

[<Fact>]
let ``formal registration source authenticates against the GitHub API on every call`` () =
    use github = new FakeGitHub(valid, HttpStatusCode.OK)
    let source = MeasurementHost.Program.formalRegistrationOver github 1000 valid.Bytes valid.Freeze valid.Start
    Assert.Equal(Some expected, source ())
    Assert.Equal(Some expected, source ())
    // Two GitHub resources per authentication, both on the fixed API host, read again on the second call.
    Assert.Equal(4, github.Requests.Count)
    Assert.True(github.Requests |> Seq.forall (fun url -> url.StartsWith("https://api.github.com/repos/gze1206/morph-ui/", StringComparison.Ordinal)))
    for status in [ HttpStatusCode.NotFound; HttpStatusCode.Forbidden; HttpStatusCode.InternalServerError ] do
        use failing = new FakeGitHub(valid, status)
        Assert.Equal((status, None), (status, MeasurementHost.Program.formalRegistrationOver failing 1000 valid.Bytes valid.Freeze valid.Start ()))
    // The source keeps its own copy of the plan bytes.
    let bytes = Array.copy valid.Bytes
    use copied = new FakeGitHub(valid, HttpStatusCode.OK)
    let kept = MeasurementHost.Program.formalRegistrationOver copied 1000 bytes valid.Freeze valid.Start
    bytes[0] <- 0x20uy
    Assert.Equal(Some expected, kept ())

[<Fact>]
let ``GitHub registration source uses a new handler without redirects or cookies and a 30 second limit`` () =
    // Only the settings are read; no request is sent.
    use first = MeasurementHost.Program.githubRegistrationHandler ()
    use second = MeasurementHost.Program.githubRegistrationHandler ()
    Assert.False(first.AllowAutoRedirect)
    Assert.False(first.UseCookies)
    Assert.False(Object.ReferenceEquals(first, second))
    Assert.Equal(30000, MeasurementHost.Program.githubRegistrationTimeoutMs)
