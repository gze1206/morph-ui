module MeasurementHost.FormalPlanConfigTests

open System
open System.IO
open System.Security.Cryptography
open System.Text
open Xunit
open MeasurementHost.CollectionAdapter
open MeasurementHost.FormalPublication
open FormalEvidence
open MeasurementHost.FormalRun
open MeasurementHost.FormalCommand

// Remaining list item 9: a formal plan file read into the configuration of one series of a run, and the approval mapping
// check. The plan mirrors the formal schema test plan (tests/gh-164-fsharp-formal-schema.test.mjs); its hashes are test
// values or the hashes of temporary files. No real plan, registration or approval is used.
let internal hex (bytes: byte array) = Convert.ToHexString(SHA256.HashData bytes).ToLowerInvariant()
let private filler = String('a', 64)

type internal Hashes = { Input: string; Collector: string; Node: string; Playwright: string; Browser: string }
let internal fillers = { Input = filler; Collector = filler; Node = filler; Playwright = filler; Browser = filler }

let internal planText (h: Hashes) (platform: string) =
    "{\"schema\":\"gh164-fsharp-formal-v1\",\"generator\":{\"sha256\":\"" + filler + "\",\"runtime\":\"11.0\"}," +
    "\"source\":{\"commit\":\"" + String('b', 40) + "\",\"clean\":true}," +
    "\"browser\":{\"revision\":\"1194\",\"platform\":\"" + platform + "\",\"sha256\":\"" + h.Browser + "\",\"version\":\"1\"}," +
    "\"collector\":{\"id\":\"measurement-collector-v1\",\"sha256\":\"" + h.Collector + "\"}," +
    "\"playwright\":{\"package\":\"Microsoft.Playwright\",\"version\":\"1.56.0\"}," +
    "\"node\":{\"version\":\"22.11.0\",\"platform\":\"" + platform + "\",\"sha256\":\"" + h.Node + "\"}," +
    "\"jsPlaywright\":{\"version\":\"1.56.1\",\"sha256\":\"" + h.Playwright + "\"}," +
    "\"inputs\":[{\"path\":\"input\",\"sha256\":\"" + h.Input + "\"}],\"environment\":{\"os\":\"os\",\"cpu\":\"cpu\"}," +
    "\"formal\":{\"target\":{\"engine\":\"threejs\",\"workload\":\"wrappers\",\"stage\":\"display\"}," +
    "\"groups\":[\"pass-on\",\"pass-off\",\"manual-optimized\"]," +
    "\"metrics\":[{\"name\":\"frame-ms\",\"unit\":\"ms\",\"direction\":\"lower-is-better\"},{\"name\":\"prepare-ms\",\"unit\":\"ms\",\"direction\":\"lower-is-better\"}]," +
    "\"timeoutMs\":1000,\"series\":[{\"cache\":\"cold\",\"warmup\":0,\"validTarget\":30,\"maxAttempts\":48}]," +
    "\"runs\":{\"count\":2,\"minIntervalMinutes\":0,\"ids\":[\"formal-a\",\"formal-b\"]}," +
    "\"comparisons\":[{\"kind\":\"contract\",\"stage\":\"display\",\"baseline\":\"pass-off\",\"candidate\":\"pass-on\"," +
    "\"primary\":{\"metric\":\"frame-ms\",\"unit\":\"ms\",\"direction\":\"lower-is-better\",\"denominator\":\"none\",\"thresholdUnit\":\"ms\",\"workload\":\"wrappers\",\"noise\":{\"value\":0.1,\"unit\":\"ms\",\"method\":\"policy\"},\"minimumGain\":0.2,\"maxRegression\":0.1,\"statistic\":\"p50\"}," +
    "\"guardrails\":[{\"metric\":\"prepare-ms\",\"unit\":\"ms\",\"direction\":\"lower-is-better\",\"denominator\":\"baseline\",\"thresholdUnit\":\"%\",\"zeroDenominator\":\"defer\",\"noise\":{\"value\":1,\"unit\":\"%\",\"method\":\"policy\"},\"maxRegression\":2,\"statistic\":\"p95\"}]," +
    "\"sideCost\":{\"metric\":\"read-parse-ms\",\"unit\":\"ms\",\"group\":\"pass-on\",\"statistic\":\"p50\",\"cap\":16.7,\"method\":\"policy\",\"cache\":\"cold\"}}]," +
    "\"validity\":\"gh51-formal-v1\",\"conformance\":{\"status\":\"passed\",\"evidence\":[{\"ref\":\"evidence.json\",\"sha256\":\"" + filler + "\"}]}," +
    "\"rationale\":{\"pilot\":[{\"ref\":\"pilot.json\",\"sha256\":\"" + filler + "\"}],\"warmup\":\"policy\",\"p95\":\"policy\"}," +
    "\"decision\":{\"target\":{\"tfm\":\"browser-esm\",\"hostRuntime\":\"runtime-1\"},\"affectedTargets\":[{\"tfm\":\"browser-esm\",\"hostRuntime\":\"runtime-1\"}],\"series\":[\"cold\"]}}}\n"
let internal planBytes h = Encoding.UTF8.GetBytes(planText h "win32-x64")

// GH-164 remaining item 9: the plan reader returns the run's part of a plan the formal schema accepts, in the plan's order.
[<Fact>]
let ``formal plan reader returns what one registered run needs`` () =
    let bytes = planBytes fillers
    match MeasurementHost.Program.formalRunPlan bytes "formal-b" with
    | Some plan ->
        Assert.Equal(hex bytes, plan.PlanId)
        Assert.Equal("formal-b", plan.RunId)
        Assert.Equal(String('b', 40), plan.Commit)
        Assert.Equal("1", plan.BrowserVersion)
        Assert.Equal("wrappers", plan.Workload)
        Assert.Equal<string list>([ "pass-on"; "pass-off"; "manual-optimized" ], plan.Groups)
        Assert.Equal<string list>([ "frame-ms"; "prepare-ms" ], plan.Metrics)
        Assert.Equal(1000, plan.TimeoutMs)
        Assert.Equal<PlanSeries list>([ { Cache = "cold"; Warmup = 0; ValidTarget = 30; MaxAttempts = 48 } ], plan.Series)
        Assert.Equal<(string * string) list>([ "input", filler ], plan.Inputs)
        Assert.Equal<string list>([ filler; filler; filler; filler ], [ plan.CollectorSha256; plan.NodeSha256; plan.PlaywrightSha256; plan.BrowserSha256 ])
    | None -> Assert.True(false, "a valid plan was refused")
    let distinct = { Input = String('1', 64); Collector = String('2', 64); Node = String('3', 64); Playwright = String('4', 64); Browser = String('5', 64) }
    match MeasurementHost.Program.formalRunPlan (planBytes distinct) "formal-a" with
    | Some plan ->
        Assert.Equal<(string * string) list>([ "input", distinct.Input ], plan.Inputs)
        Assert.Equal<string list>([ distinct.Collector; distinct.Node; distinct.Playwright; distinct.Browser ], [ plan.CollectorSha256; plan.NodeSha256; plan.PlaywrightSha256; plan.BrowserSha256 ])
    | None -> Assert.True(false, "a valid plan was refused")

// GH-164 remaining item 9: a run ID the plan does not register, or bytes that are not an exact formal plan, are refused.
[<Fact>]
let ``formal plan reader refuses an unregistered run or other bytes`` () =
    let text = planText fillers "win32-x64"
    // An invalid byte inside a free text value: a lenient decoder would read a valid plan.
    let invalidUtf8 =
        let bytes = Encoding.UTF8.GetBytes(text.Replace("\"warmup\":\"policy\"", "\"warmup\":\"p#licy\""))
        bytes[Array.IndexOf(bytes, byte '#')] <- 0xFFuy
        bytes
    let cases =
        [ "unregistered run", Encoding.UTF8.GetBytes text, "formal-c"
          "run id case", Encoding.UTF8.GetBytes text, "FORMAL-A"
          "BOM", Array.append [| 0xEFuy; 0xBBuy; 0xBFuy |] (Encoding.UTF8.GetBytes text), "formal-a"
          "invalid UTF-8", invalidUtf8, "formal-a"
          "extra key", Encoding.UTF8.GetBytes(text.Replace("\"schema\":", "\"extra\":1,\"schema\":")), "formal-a"
          "pilot schema", Encoding.UTF8.GetBytes(text.Replace("gh164-fsharp-formal-v1", "gh164-fsharp-pilot-v2")), "formal-a"
          "empty", [||], "formal-a"
          "null bytes", null, "formal-a"
          "null run", Encoding.UTF8.GetBytes text, null ]
    for name, bytes, run in cases do
        Assert.True((MeasurementHost.Program.formalRunPlan bytes run).IsNone, sprintf "%s was accepted" name)

let private withFiles (action: string -> Hashes -> (string * string * string * string) -> unit) =
    let root = Path.Combine(Path.GetTempPath(), "gh164-plan-config-" + Guid.NewGuid().ToString("N"))
    let source = Path.Combine(root, "source")
    Directory.CreateDirectory(source) |> ignore
    try
        let write (path: string) (text: string) =
            File.WriteAllText(path, text)
            hex (File.ReadAllBytes path)
        let input = write (Path.Combine(source, "input")) "input"
        let files = [ "collector.mjs"; "node.exe"; "index.mjs"; "browser.exe" ] |> List.map (fun name -> Path.Combine(root, name))
        let hashes = files |> List.map (fun path -> write path (Path.GetFileName path))
        action source { Input = input; Collector = hashes[0]; Node = hashes[1]; Playwright = hashes[2]; Browser = hashes[3] } (files[0], files[1], files[2], files[3])
    finally try Directory.Delete(root, true) with _ -> ()

let private injected (runRoot: string) =
    let request: MeasurementHost.FormalAttempt.AttemptRequest =
        { PlanId = filler; RunId = "formal-x"; Cache = "warm"; Attempt = 3; Groups = []
          Collection = { Node = ""; Collector = ""; Browser = ""; Playwright = ""; Workload = "hud"; Warmup = 9; WorkingDirectory = ""; TimeoutMs = 5 } }
    let isolation = { new IAfterChecks with
                        member _.IsolationAfter() = "isolation-from-injected"
                        member _.FixedAfter() = None }
    { defaultConfig runRoot request with Home = "C:\\Users\\alice"; User = "alice"; After = isolation }

// GH-164 remaining item 9: the plan gives the request, series, target, metrics and fixed input checks; the host side gives the
// local paths and the call limit; the injected configuration keeps the environment, the dependencies, the isolation and abort
// sources, the isolation after check and the privacy inputs.
[<Fact>]
let ``plan config builds one series of a plan run`` () = withFiles (fun source hashes (collector, node, playwright, browser) ->
    let bytes = planBytes hashes
    let plan = (MeasurementHost.Program.formalRunPlan bytes "formal-a").Value
    let runRoot = Path.Combine(Path.GetDirectoryName source, "run")
    let local = { Source = source; Node = node; Collector = collector; Browser = browser; Playwright = playwright; RunRoot = runRoot; Limit = 4 }
    let registration = { MeasurementHost.FormalCommandTests.registration with BlobSha256 = plan.PlanId }
    let baseConfig = injected (Path.GetTempPath())
    match planConfig plan "cold" local (fun () -> Some registration) baseConfig with
    | Some config ->
        Assert.Equal(runRoot, config.RunRoot)
        Assert.Equal(plan.PlanId, config.Request.PlanId)
        Assert.Equal("formal-a", config.Request.RunId)
        Assert.Equal("cold", config.Request.Cache)
        Assert.Equal(0, config.Request.Attempt)
        Assert.Equal<string list>([ "pass-on"; "pass-off"; "manual-optimized" ], config.Request.Groups)
        Assert.Equal<MeasurementHost.CollectionAdapter.Request>(
            { Node = node; Collector = collector; Browser = browser; Playwright = playwright; Workload = "wrappers"; Warmup = 0; WorkingDirectory = source; TimeoutMs = 1000 },
            config.Request.Collection)
        Assert.Equal({ Target = 30; Maximum = 48; Limit = 4 }, config.Series)
        Assert.Equal<MeasurementHost.FormalPublication.Target>(
            { Engine = "threejs"; Workload = "wrappers"; Stage = "display"; Warmup = 0; Fixed = Some { SourceCommit = String('b', 40); Browser = "1" } }, config.Target)
        Assert.Equal<string list>([ "frame-ms"; "prepare-ms" ], config.Metrics)
        Assert.Equal(Some registration, config.Authenticate ())
        Assert.Equal("C:\\Users\\alice", config.Home)
        Assert.Equal("alice", config.User)
        Assert.Equal("isolation-from-injected", config.After.IsolationAfter())
        // The fixed input checks read the plan's input list and provenance hashes against the local files. The temporary
        // source is not a git checkout, so the source reads as dirty.
        Assert.Equal(Some { Source = "dirty"; Inputs = "unchanged"; External = "unchanged" }, config.After.FixedAfter())
        File.AppendAllText(Path.Combine(source, "input"), "!")
        Assert.Equal(Some { Source = "dirty"; Inputs = "changed"; External = "unchanged" }, config.After.FixedAfter())
        for path in [ collector; node; playwright; browser ] do
            let original = File.ReadAllBytes path
            File.AppendAllText(path, "!")
            Assert.Equal(Some "changed", config.After.FixedAfter() |> Option.map (fun f -> f.External))
            File.WriteAllBytes(path, original)
    | None -> Assert.True(false, "the plan config was refused"))

// GH-164 remaining item 9: a cache without a plan series, or local paths the fixed input checks refuse, give no config.
[<Fact>]
let ``plan config refuses a cache without a series or unusable local paths`` () = withFiles (fun source hashes (collector, node, playwright, browser) ->
    let plan = (MeasurementHost.Program.formalRunPlan (planBytes hashes) "formal-a").Value
    let local = { Source = source; Node = node; Collector = collector; Browser = browser; Playwright = playwright; RunRoot = Path.GetTempPath(); Limit = 1 }
    let registration = { MeasurementHost.FormalCommandTests.registration with BlobSha256 = plan.PlanId }
    let baseConfig = injected (Path.GetTempPath())
    let cases =
        [ "warm without a series", plan, "warm", local
          "unknown cache", plan, "hot", local
          "relative source", plan, "cold", { local with Source = "source" }
          "relative node", plan, "cold", { local with Node = "node.exe" }
          "relative collector", plan, "cold", { local with Collector = "collector.mjs" }
          "two series of one cache", { plan with Series = plan.Series @ plan.Series }, "cold", local
          "no inputs", { plan with Inputs = [] }, "cold", local
          "parent input", { plan with Inputs = [ "../input", hashes.Input ] }, "cold", local ]
    for name, plan, cache, local in cases do
        Assert.True((planConfig plan cache local (fun () -> Some registration) baseConfig).IsNone, sprintf "%s was accepted" name))

let private approvals (entries: string) = Encoding.UTF8.GetBytes("{\"version\":1,\"entries\":[],\"fsharpSeries\":[" + entries + "]}\n")
let private entry (planId: string) (platform: string) =
    "{\"planId\":\"" + planId + "\",\"sourceCommit\":\"" + String('b', 40) + "\",\"platforms\":{\"" + platform + "\":{\"measurementHost\":\"" + String('c', 64) + "\",\"measurementBrowser\":\"" + String('d', 64) + "\"}}}"

// GH-164 remaining item 9: a formal plan is approved only by one fsharpSeries entry for its plan ID, source commit and this
// platform's host and browser DLL hashes, on the plan's own platform. The repository mapping has no entry.
[<Fact>]
let ``formal approval needs the plan's own fsharpSeries entry`` () =
    let bytes = planBytes fillers
    let id = hex bytes
    let host, browser = String('c', 64), String('d', 64)
    let approved mapping plan platform h b = MeasurementHost.Program.formalApproved mapping plan platform h b
    Assert.True(approved (approvals (entry id "win32-x64")) bytes "win32-x64" host browser)
    // The repository mapping, when the tests run in a checkout that has it (the mutation harness copies only the sources).
    let rec repository (directory: DirectoryInfo) =
        if isNull directory then None
        elif File.Exists(Path.Combine(directory.FullName, "tools", "measurement-host-approvals.json")) then Some(Path.Combine(directory.FullName, "tools", "measurement-host-approvals.json"))
        else repository directory.Parent
    let mapping = repository (DirectoryInfo AppContext.BaseDirectory) |> Option.map File.ReadAllBytes |> Option.defaultValue (approvals "")
    let linux = Encoding.UTF8.GetBytes(planText fillers "linux-x64")
    let extra = Encoding.UTF8.GetBytes((planText fillers "win32-x64").Replace("\"schema\":", "\"extra\":1,\"schema\":"))
    let cases =
        [ "repository mapping", mapping, bytes, "win32-x64", host, browser
          "empty series", approvals "", bytes, "win32-x64", host, browser
          "other plan", approvals (entry (String('e', 64)) "win32-x64"), bytes, "win32-x64", host, browser
          "two entries", approvals (entry id "win32-x64" + "," + entry id "win32-x64"), bytes, "win32-x64", host, browser
          "other platform entry", approvals (entry id "linux-x64"), bytes, "linux-x64", host, browser
          "plan of another platform", approvals (entry (hex linux) "win32-x64"), linux, "win32-x64", host, browser
          "host hash", approvals (entry id "win32-x64"), bytes, "win32-x64", String('e', 64), browser
          "browser hash", approvals (entry id "win32-x64"), bytes, "win32-x64", host, String('e', 64)
          "source commit", Encoding.UTF8.GetBytes((Encoding.UTF8.GetString(approvals (entry id "win32-x64"))).Replace(String('b', 40), String('f', 40))), bytes, "win32-x64", host, browser
          "mapping BOM", Array.append [| 0xEFuy; 0xBBuy; 0xBFuy |] (approvals (entry id "win32-x64")), bytes, "win32-x64", host, browser
          "duplicate key", Encoding.UTF8.GetBytes((Encoding.UTF8.GetString(approvals (entry id "win32-x64"))).Replace("\"version\":1", "\"version\":1,\"version\":1")), bytes, "win32-x64", host, browser
          "plan not formal", approvals (entry (hex extra) "win32-x64"), extra, "win32-x64", host, browser
          "null mapping", null, bytes, "win32-x64", host, browser ]
    for name, mapping, plan, platform, h, b in cases do
        Assert.False(approved mapping plan platform h b, sprintf "%s was approved" name)

// GH-164 remaining item 9: a configuration built from a plan file runs through the formal command: run.json names the plan
// bytes' hash and the registered run, the attempt runs the plan's three groups, and the plan's fixed input checks judge it.
// The temporary source is not a git checkout, so the source check reads dirty and the run stops with fixed-input-changed.
[<Fact>]
let ``plan config runs through the formal command`` () =
    MeasurementHost.FormalCommandTests.withFixture MeasurementHost.FormalCommandTests.normal (fun fixture ->
        withFiles (fun source hashes (collector, node, playwright, browser) ->
            let plan = (MeasurementHost.Program.formalRunPlan (planBytes hashes) "formal-a").Value
            let log = MeasurementHost.FormalAttemptTests.Log()
            let boundary = MeasurementHost.FormalAttemptTests.Boundary(log, WindowsJob, Map.empty)
            let injected = MeasurementHost.FormalCommandTests.configFor fixture boundary MeasurementHost.FormalCommandTests.noAbort
            let local = { Source = source; Node = node; Collector = collector; Browser = browser; Playwright = playwright; RunRoot = fixture.Run; Limit = 1 }
            let registration = { MeasurementHost.FormalCommandTests.registration with BlobSha256 = plan.PlanId }
            // One attempt: the plan's series (30 valid of at most 48) would keep a run of invalid attempts going.
            match planConfig plan "cold" local (fun () -> Some registration) injected |> Option.map (fun c -> execute { c with Series = { Target = 1; Maximum = 1; Limit = 1 } }) with
            | Some(Ran [ MeasurementHost.FormalRun.Stopped _ ]) ->
                match MeasurementHost.FormalRunRecord.parse (File.ReadAllBytes(Path.Combine(fixture.Run, MeasurementHost.FormalRunRecord.FileName))) with
                | Some record ->
                    Assert.Equal(plan.PlanId, record.PlanId)
                    Assert.Equal("formal-a", record.RunId)
                | None -> Assert.True(false, "run.json was not read")
                Assert.Equal(3, (MeasurementHost.FormalAttemptTests.launches log).Length)
                let stop = File.ReadAllText(Path.Combine(fixture.Run, "run.stopped.json"))
                Assert.Contains("\"fixed-input-changed\"", stop)
                Assert.Contains(plan.PlanId, stop)
            | other ->
                let text =
                    match other with
                    | Some(Ran results) -> sprintf "Ran %A" (results |> List.map (fun r -> match r with MeasurementHost.FormalRun.Recorded _ -> "Recorded" | r -> (sprintf "%A" r).Split('\n')[0]))
                    | other -> (sprintf "%A" other).Replace("\n", " ")
                Assert.True(false, "unexpected result: " + (if text.Length > 300 then text.Substring(0, 300) else text))))

