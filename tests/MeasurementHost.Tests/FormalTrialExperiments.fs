module MeasurementHost.FormalTrialExperiments

open System
open System.Diagnostics
open System.IO
open System.Security.Cryptography
open Xunit
open MeasurementHost.AutoInitialization
open MeasurementHost.CollectionAdapter
open MeasurementHost.FormalAttempt
open MeasurementHost.FormalRun
open MeasurementHost.FormalCommand
open MeasurementHost.FormalCommandTests

// Unit 18 (contract wiring plan row 18): the first formal run trial on a Windows PC. The unit 17 command runs with the real
// Windows Job boundary (unit 4), the real collector child (`runtimes/threejs/gh51-browser-runner.mjs` with Node, a local
// Chromium headless shell and Playwright Core), the real fixed input recheck (unit 5), live host observation and the real
// stores, lock, guard, anchor service and observer signer. The trust roots are P-256 test keys generated per run and the
// service and observer run in this process: no real key, certificate, account, home server or object store is used, so the
// trial is not a formal measurement and nothing is registered in `fsharpSeries`. It runs only with GH164_FORMAL_TRIAL=1 and
// the command's own opt-in GH164_FORMAL_RUN=1 on a local Windows host; GH164_NODE, GH164_BROWSER and GH164_PLAYWRIGHT name
// the Node executable, the browser executable and Playwright Core's index.mjs. The test reports observations only through
// its output; raw child output is never printed.

[<Literal>]
let TrialVariable = "GH164_FORMAL_TRIAL"

let private trialPaths = [ "GH164_NODE"; "GH164_BROWSER"; "GH164_PLAYWRIGHT" ]

[<AttributeUsage(AttributeTargets.Method)>]
type FormalTrialFactAttribute() as this =
    inherit FactAttribute()
    do
        if not (OperatingSystem.IsWindows()) then this.Skip <- "the formal trial requires Windows"
        elif Environment.GetEnvironmentVariable(TrialVariable) <> "1" then this.Skip <- "the formal trial runs only when GH164_FORMAL_TRIAL=1"
        // The same CI variables the command refuses: the trial never runs on a CI host.
        elif [ "CI"; "GITHUB_ACTIONS"; "TF_BUILD" ] |> List.exists (fun name -> not (String.IsNullOrEmpty(Environment.GetEnvironmentVariable name))) then
            this.Skip <- "the formal trial does not run on a CI host"
        elif trialPaths |> List.exists (fun name -> String.IsNullOrEmpty(Environment.GetEnvironmentVariable name)) then
            this.Skip <- "the formal trial needs GH164_NODE, GH164_BROWSER and GH164_PLAYWRIGHT"

// The collector's provenance inputs (artifactPaths, the wrappers fixture and the replay in gh51-browser-runner.mjs).
let internal collectorInputs =
    [ "runtimes/threejs/gh51-browser-runner.mjs"; "runtimes/threejs/gh51-runner-support.mjs"; "runtimes/threejs/gh51-wrapper-group.js"
      "runtimes/threejs/gh51-wrapper-compare.js"; "runtimes/threejs/gh51-wrapper-logical.js"; "runtimes/threejs/builder.js"
      "runtimes/threejs/uil-loader.js"; "runtimes/threejs/binding-analysis.js"; "runtimes/threejs/bindings.js"; "runtimes/threejs/benchmark-manual.js"
      "runtimes/threejs/vendor/three.module.min.js"; "runtimes/threejs/gh51-hud-group.js"; "runtimes/threejs/gh51-hud-compare.js"
      "runtimes/threejs/gh51-group-checks.js"; "runtimes/threejs/benchmark-manual-hud.js"; "runtimes/threejs/gh51-inventory-group.js"
      "runtimes/threejs/benchmark-manual-inventory.js"; "tools/phase2-benchmark.mjs"; "tests/fixtures/phase2/wrappers.json"; "tests/fixtures/phase2/replay.json" ]

let private sha256File (path: string) =
    use stream = File.OpenRead path
    Convert.ToHexString(SHA256.HashData stream).ToLowerInvariant()

// The source checkout: the directory above the test output that holds the collector.
let private repositoryRoot () =
    let rec up (directory: DirectoryInfo) =
        if isNull directory then failwith "source checkout not found"
        elif File.Exists(Path.Combine(directory.FullName, "runtimes", "threejs", "gh51-browser-runner.mjs")) then directory.FullName
        else up directory.Parent
    up (DirectoryInfo AppContext.BaseDirectory)

let private gitHead (root: string) =
    use git = new Process()
    git.StartInfo.FileName <- "git"
    git.StartInfo.WorkingDirectory <- root
    git.StartInfo.UseShellExecute <- false
    git.StartInfo.RedirectStandardOutput <- true
    for arg in [ "rev-parse"; "--verify"; "HEAD" ] do git.StartInfo.ArgumentList.Add arg
    git.Start() |> ignore
    let text = git.StandardOutput.ReadToEnd().Trim()
    git.WaitForExit()
    text

// A result without the raw child streams: case, isolation method, each group's status and cleanup, the stop and reasons.
let private describe (result: AttemptResult) =
    let run (r: AttemptRun) =
        let groups = r.Outcomes |> List.map (fun o -> sprintf "%s:%s:%s" o.Group o.Status o.TreeCleanup) |> String.concat ","
        sprintf "method=%s groups=[%s] stop=%s" (methodName r.Method) groups (match r.Stop with Some s -> sprintf "%A" s | None -> "none")
    match result with
    | AttemptResult.Refused refusal -> sprintf "Refused %A" refusal
    | Recorded(r, _) -> "Recorded " + run r
    | Held r -> "Held " + run r
    | Stopped(r, reasons) -> sprintf "Stopped %s reasons=%A" (run r) reasons
    | StopUnpublished(r, reasons) -> sprintf "StopUnpublished %s reasons=%A" (run r) reasons
    | StopWithheld(r, reasons) -> sprintf "StopWithheld %s reasons=%A" (run r) reasons
    | Withheld(r, withholding) -> sprintf "Withheld %s withholding=%A" (run r) withholding
    | ResultUnpublished r -> "ResultUnpublished " + run r
    | Aborted r -> "Aborted " + run r
    | other -> sprintf "%A" other

let private outcomeText (outcome: Outcome) =
    match outcome with
    | Disabled -> "Disabled"
    | Refused reason -> "Refused " + reason
    | Ran results -> "Ran " + (results |> List.map describe |> String.concat " | ")
    | QualificationLost results -> "QualificationLost " + (results |> List.map describe |> String.concat " | ")
    | Unclosed results -> "Unclosed " + (results |> List.map describe |> String.concat " | ")

// No operator abort source is wired (unit 17 carry-over): the trial reads an empty snapshot through the real check. The
// default source counts every run as aborted, which the trial records as a refusal.
let private noAbortPublished () : MeasurementHost.OperatorAbort.Snapshot = { Published = Map.empty; Stopped = Set.empty }

type FormalTrialExperiment(output: Xunit.Abstractions.ITestOutputHelper) =
    // GH-164 unit 18: one new formal run through every real local component, and the refusals the same host gives: a run
    // ID the store refuses, the default operator abort source, no opt-in, the default configuration and a second run in
    // the same process.
    [<FormalTrialFact>]
    member _.``first formal run trial on a Windows PC`` () =
        let root = repositoryRoot ()
        let commit = gitHead root
        let node, browser, playwright = Environment.GetEnvironmentVariable "GH164_NODE", Environment.GetEnvironmentVariable "GH164_BROWSER", Environment.GetEnvironmentVariable "GH164_PLAYWRIGHT"
        let inputs = collectorInputs |> List.map (fun path -> path, sha256File (Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)))) |> List.toArray
        let external = [| for path in [ node; browser; playwright ] -> Path.GetFullPath path, sha256File path |]
        let after = MeasurementHost.FixedInputChecks.FixedInputChecks(root, commit, inputs, external)
        let lookup (name: string) = Environment.GetEnvironmentVariable name
        output.WriteLine(sprintf "source commit=%s os=%s runtime=%s" commit Environment.OSVersion.VersionString (string Environment.Version))
        let collection: Request =
            { Node = node; Collector = Path.Combine(root, "runtimes", "threejs", "gh51-browser-runner.mjs"); Browser = browser; Playwright = playwright
              Workload = "wrappers"; Warmup = 0; WorkingDirectory = root; TimeoutMs = 120000 }
        let request: AttemptRequest =
            { PlanId = MeasurementHost.FormalAttemptTests.plan; RunId = "formal-trial-1"; Cache = "cold"; Attempt = 0
              Groups = MeasurementHost.FormalAttemptTests.groups; Collection = collection }
        let configOf (fixture: Fixture) : Config =
            { Lookup = lookup; Dependencies = fixture.Dependencies; RunRoot = fixture.Run; Protection = protection
              Boundary = MeasurementHost.WindowsJobBoundary.Boundary(); Operator = operatorStops noAbortPublished; After = after
              Target = { Engine = "threejs"; Workload = "wrappers"; Stage = "display"; Warmup = 0; Fixed = None }
              Metrics = [ "frame-ms" ]; Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); User = Environment.UserName
              Series = { Target = 1; Maximum = 1; Limit = 1 }; Request = request
              Registration = MeasurementHost.FormalCommandTests.registration; Authenticate = (fun () -> Some MeasurementHost.FormalCommandTests.registration)
              Clock = (fun () -> DateTime.UtcNow) }
        let registryRecords (fixture: Fixture) = Directory.GetFiles(Path.Combine(fixture.Management, RegistryDirectory), "*.record").Length
        // Each refusal below runs in its own management directory: a registration consumes the directory's process generation.
        // A run ID without the `formal-` prefix (the trial's first finding) is refused as input before registration.
        withFixture { normal with Live = true } (fun fixture ->
            let refused = execute { configOf fixture with Request = { request with RunId = "trial-1" } }
            output.WriteLine(sprintf "run id without prefix: %s registry records=%d" (outcomeText refused) (registryRecords fixture))
            Assert.True((match refused with Refused "input" -> true | _ -> false), "a run ID the store refuses was not refused as input")
            Assert.Equal(1, registryRecords fixture))
        // The default operator abort source counts every run as aborted: the run is refused before its root is registered
        // (remaining list item 7), so the registry and the anchor do not move and the run root stays empty.
        withFixture { normal with Live = true } (fun fixture ->
            let before = fixture.Service.Read() |> Option.get
            let aborted = execute { configOf fixture with Operator = defaultOperatorStops () }
            let state = fixture.Service.Read() |> Option.get
            output.WriteLine(sprintf "default operator abort source: %s registry records=%d anchor sequence before=%d after=%d run root entries=%d"
                                 (outcomeText aborted) (registryRecords fixture) before.Sequence state.Sequence (Directory.GetFileSystemEntries fixture.Run).Length)
            Assert.True((match aborted with Refused "aborted" -> true | _ -> false), "the default abort source did not refuse the run")
            Assert.Equal(1, registryRecords fixture)
            Assert.Equal(before.Sequence, state.Sequence)
            Assert.Empty(Directory.GetFileSystemEntries fixture.Run)
            Assert.True(lockFree fixture))
        withFixture { normal with Live = true } (fun fixture ->
            let config = configOf fixture
            // Refusals before the run: without the opt-in, and with the default configuration.
            let hidden = execute { config with Lookup = fun name -> if name = EnableVariable then null else lookup name }
            output.WriteLine("without opt-in: " + outcomeText hidden)
            Assert.True((match hidden with Disabled -> true | _ -> false), "the command ran without the opt-in")
            let defaults = execute { defaultConfig fixture.Run request with Lookup = lookup }
            output.WriteLine("default configuration: " + outcomeText defaults)
            Assert.True((match defaults with Refused "input" -> true | _ -> false), "the default configuration was not refused as input")
            Assert.Empty(Directory.GetFileSystemEntries fixture.Run)
            let before = fixture.Service.Read() |> Option.get
            let clock = Stopwatch.StartNew()
            let ran = execute config
            clock.Stop()
            output.WriteLine(sprintf "trial run: %s" (outcomeText ran))
            output.WriteLine(sprintf "trial run wall clock ms=%d host observations=%d" clock.ElapsedMilliseconds fixture.Reads)
            let state = fixture.Service.Read() |> Option.get
            output.WriteLine(sprintf "anchor sequence before=%d after=%d" before.Sequence state.Sequence)
            for chain in [ RegistryDirectory; BarrierDirectory ] do
                output.WriteLine(sprintf "%s records=%d" chain (Directory.GetFiles(Path.Combine(fixture.Management, chain), "*.record").Length))
            for file in Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories) |> Array.sort do
                output.WriteLine(sprintf "published %s bytes=%d" (Path.GetRelativePath(fixture.Run, file)) (FileInfo(file).Length))
            for file in Directory.GetFiles(Path.Combine(fixture.Run, "cold"), "*.evidence.json") do
                output.WriteLine("evidence: " + File.ReadAllText file)
            Assert.True(lockFree fixture)
            // One recorded attempt whose evidence is invalid: no post-run isolation check exists, so a trial with test keys
            // must never produce valid evidence. A valid result here means the isolation check changed and the trial needs review.
            match ran with
            | Ran [ Recorded(_, evidence) ] when evidence.Validity <> FormalRunner.Valid -> ()
            | other -> Assert.Fail("the trial did not record one invalid attempt: " + outcomeText other)
            let published = File.ReadAllText(Path.Combine(fixture.Run, "cold", "0.evidence.json"))
            use document = Text.Json.JsonDocument.Parse(published)
            Assert.False(document.RootElement.GetProperty("valid").GetBoolean(), "the trial published valid evidence")
            Assert.Equal("unverified", document.RootElement.GetProperty("isolationAfter").GetString())
            // A second new run of the same process on the same management directory. The first run closed both store
            // generations (remaining list item 11); the registry's process generation is not used again, so the registry
            // refuses.
            let second = Path.Combine(Path.GetDirectoryName fixture.Run, "run-2")
            Directory.CreateDirectory second |> ignore
            let again = execute { config with RunRoot = second; Request = { request with RunId = "formal-trial-2" } }
            output.WriteLine("second run in the same process: " + outcomeText again)
            match again with
            | Refused "registry" -> ()
            | other -> Assert.Fail("the second run was not refused at the registry: " + outcomeText other)
            Assert.Empty(Directory.GetFileSystemEntries second)
            Assert.True(lockFree fixture))
