module MeasurementHost.FormalCliTests

open System
open System.IO
open System.Text
open Xunit
open FormalRunner
open MeasurementHost.HostSettings
open MeasurementHost.CollectionAdapter
open MeasurementHost.FormalAttempt
open MeasurementHost.FormalRun
open MeasurementHost.FormalCommand

// Item 192, decision 5 (unit 5b): the formal-run and formal-resume commands. The host is replaced: the settings are a
// value with temporary paths, every stage is logged, and the registration is the test registration. No real settings
// file, GitHub request, approval, key or formal run is used.

let private registration = MeasurementHost.FormalCommandTests.registration
let private planBytes = MeasurementHost.FormalPlanConfigTests.planBytes MeasurementHost.FormalPlanConfigTests.fillers
let private twoSeries =
    let text = Encoding.UTF8.GetString planBytes
    let cold = "{\"cache\":\"cold\",\"warmup\":0,\"validTarget\":30,\"maxAttempts\":48}"
    Encoding.UTF8.GetBytes(text.Replace(cold, cold + ",{\"cache\":\"warm\",\"warmup\":1,\"validTarget\":30,\"maxAttempts\":48}"))

type private Workspace = { Root: string; Plan: string; Freeze: string; Start: string; SettingsPath: string; Settings: Settings }

let private withWorkspace (bytes: byte array) (action: Workspace -> unit) =
    let root = Path.Combine(Path.GetTempPath(), "gh164-formal-cli-" + Guid.NewGuid().ToString("N"))
    let directory name =
        let path = Path.Combine(root, name)
        Directory.CreateDirectory path |> ignore
        path
    try
        let management, output, source, settings, evidence = directory "management", directory "output", directory "source", directory "settings", directory "evidence"
        let file (name: string) (text: string) =
            let path = Path.Combine(root, name)
            File.WriteAllText(path, text)
            path
        let plan = Path.Combine(root, "plan.json")
        File.WriteAllBytes(plan, bytes)
        let value =
            { ManagementDirectory = management; HostEvidence = Path.Combine(evidence, "host-evidence.json"); ServiceVersion = "service-1"; ObserverVersion = "observer-1"
              HostKeyThumbprint = String('0', 40)
              Service = { Address = "192.168.10.20"; Port = 8443; ServerName = "anchor.home.arpa"; CaSha256 = String('a', 64); KeySha256 = String('b', 64) }
              Observer = { ReadUrl = "https://observer.example/gh164/log/"; ReadCaSha256 = String('c', 64) }
              Local =
                  { SourceRoot = source; OutputRoot = output; Node = Path.Combine(directory "node", "node.exe"); Collector = Path.Combine(directory "collector", "collector.mjs")
                    Browser = Path.Combine(directory "browser", "browser.exe"); BrowserDll = Path.Combine(directory "dll", "MeasurementBrowser.dll")
                    Playwright = Path.Combine(directory "playwright", "index.mjs") } }
        action { Root = root; Plan = plan; Freeze = file "freeze.json" "{\"freeze\":1}"; Start = file "start.json" "{\"start\":1}"
                 SettingsPath = Path.Combine(settings, FileName); Settings = value }
    finally try Directory.Delete(root, true) with _ -> ()

let private enabledLookup (name: string) = if name = EnableVariable then "1" else null
let private run (outcomes: MeasurementHost.CollectionAdapter.Outcome list) (stop: Stop option) : AttemptRun = { Outcomes = outcomes; Stop = stop; Method = WindowsJob }
let private outcome status : MeasurementHost.CollectionAdapter.Outcome = { Group = "pass-on"; Status = status; TreeCleanup = "confirmed"; Stdout = None; Streams = NoStreams }
let private evidence: Evidence = { Validity = Valid; Stop = None; Consistent = true }
let private recorded = Recorded(run [ outcome "ok" ] None, evidence)

let private released (log: ResizeArray<string>) (name: string) = { new IDisposable with member _.Dispose() = log.Add name }

// A host whose every stage succeeds and is logged; the command runs report one recorded attempt.
let private hostFor (w: Workspace) (log: ResizeArray<string>) : MeasurementHost.Program.FormalHost =
    { Lookup = enabledLookup
      Settings = (fun () -> log.Add "settings"; Some(w.SettingsPath, w.Settings))
      Hold = (fun path _ -> log.Add("hold " + path); Some(released log "release"))
      Apart = (fun path _ -> log.Add("apart " + path); true)
      Approved = (fun bytes plan dll -> log.Add("approved " + plan.RunId + " " + dll); true)
      Registration = (fun _ freeze start -> log.Add("source " + freeze + " " + start); (fun () -> log.Add "authenticate"; Some registration))
      FixedBefore = (fun _ local -> log.Add("fixed " + local.RunRoot); true)
      HoldRoot = (fun root -> log.Add("root " + root); Some(released log "root released"))
      Configure = id
      Execute = (fun _ -> log.Add "execute"; Ran [ recorded ])
      Resume = (fun _ -> log.Add "resume"; Ran [ recorded ]) }

let private args (w: Workspace) = [| w.Plan; w.Freeze; w.Start; "formal-a" |]

// Item 192, decision 5: a new run reads the settings, holds the paths, checks that they are apart, the approval, the
// registration and the fixed inputs, creates and holds the run root under the output root, and runs the command once
// over the plan's configuration. Success is no error code.
[<Fact>]
let ``formal run checks every stage in order and runs the command over the plan and host settings`` () = withWorkspace planBytes (fun w ->
    let log = ResizeArray<string>()
    let mutable seen = None
    let host = { hostFor w log with Execute = (fun config -> log.Add "execute"; seen <- Some config; Ran [ recorded ]) }
    let runRoot = Path.Combine(w.Settings.Local.OutputRoot, "formal-a")
    Assert.Equal(None, MeasurementHost.Program.formalCommandWith host false (args w))
    Assert.Equal<string list>(
        [ "settings"; "hold " + w.SettingsPath; "apart " + w.SettingsPath; "approved formal-a " + w.Settings.Local.BrowserDll
          "source {\"freeze\":1} {\"start\":1}"; "authenticate"; "fixed " + runRoot; "root " + runRoot; "execute"; "root released"; "release" ],
        List.ofSeq log)
    Assert.True(Directory.Exists runRoot)
    let config = seen.Value
    Assert.Equal(runRoot, config.RunRoot)
    Assert.Equal("1", config.Lookup EnableVariable)
    Assert.Equal({ Target = 30; Maximum = 48; Limit = 48 }, config.Series)
    Assert.Equal(MeasurementHost.FormalPlanConfigTests.hex planBytes, config.Request.PlanId)
    Assert.Equal("formal-a", config.Request.RunId)
    Assert.Equal("cold", config.Request.Cache)
    let local = w.Settings.Local
    Assert.Equal<Request>(
        { Node = local.Node; Collector = local.Collector; Browser = local.Browser; Playwright = local.Playwright; Workload = "wrappers"; Warmup = 0
          WorkingDirectory = local.SourceRoot; TimeoutMs = 1000 }, config.Request.Collection)
    // The command authenticates the registration again through the same source.
    Assert.Equal(Some registration, config.Authenticate())
    Assert.Equal("authenticate", log[log.Count - 1])
    // The optional attempt limit of the call.
    for limit, expected in [ "3", 3; "10000", 10000 ] do
        Assert.Equal(None, MeasurementHost.Program.formalCommandWith host false (Array.append (args w) [| limit |]))
        Assert.Equal(expected, seen.Value.Series.Limit))

// Item 192, decision 5: a resume needs the run root, holds it and resumes the command; it creates nothing.
[<Fact>]
let ``formal resume holds the existing run root and resumes the command`` () = withWorkspace planBytes (fun w ->
    let log = ResizeArray<string>()
    let runRoot = Path.Combine(w.Settings.Local.OutputRoot, "formal-a")
    let host = hostFor w log
    Assert.Equal(Some "evidence-conflict", MeasurementHost.Program.formalCommandWith host true (args w))
    Assert.False(Directory.Exists runRoot)
    Assert.DoesNotContain("resume", log)
    Directory.CreateDirectory runRoot |> ignore
    log.Clear()
    Assert.Equal(None, MeasurementHost.Program.formalCommandWith host true (args w))
    Assert.Equal<string list>([ "root " + runRoot; "resume"; "root released"; "release" ], log |> Seq.skip 7 |> List.ofSeq)
    Assert.DoesNotContain("execute", log))

// Review of #324: the command authenticates the registration again; a failure there (None or an exception) is the
// registration stage's code, not the command's input refusal.
[<Fact>]
let ``a failed second registration authentication is registration-failed`` () = withWorkspace planBytes (fun w ->
    for name, second in [ "none", (fun () -> None); "exception", (fun () -> failwith "github") ] do
        for resume in [ false; true ] do
            let runRoot = Path.Combine(w.Settings.Local.OutputRoot, "formal-a")
            Directory.CreateDirectory runRoot |> ignore
            let calls = ref 0
            let source () =
                calls.Value <- calls.Value + 1
                if calls.Value = 1 then Some registration else second ()
            let command (config: Config) = match (try config.Authenticate() with _ -> None) with Some _ -> Ran [ recorded ] | None -> FormalCommand.Outcome.Refused "input"
            let host = { hostFor w (ResizeArray()) with Registration = (fun _ _ _ -> source); Execute = command; Resume = command }
            Assert.Equal((name, resume, Some "registration-failed"), (name, resume, MeasurementHost.Program.formalCommandWith host resume (args w)))
            Assert.Equal(2, calls.Value)
    // A command input refusal with both authentications succeeding stays invalid-input.
    let host = { hostFor w (ResizeArray()) with Execute = (fun config -> config.Authenticate() |> ignore; FormalCommand.Outcome.Refused "input") }
    Assert.Equal(Some "invalid-input", MeasurementHost.Program.formalCommandWith host false (args w)))

// Item 192, decision 5: GH164_FORMAL_RUN=1 and a host that is not CI are checked before anything is read.
[<Fact>]
let ``formal commands refuse before reading anything unless enabled on a host that is not CI`` () = withWorkspace planBytes (fun w ->
    let lookups =
        [ "unset", (fun (_: string) -> null)
          "zero", (fun name -> if name = EnableVariable then "0" else null)
          "CI", (fun name -> if name = EnableVariable then "1" elif name = "CI" then "true" else null)
          "GITHUB_ACTIONS", (fun name -> if name = EnableVariable then "1" elif name = "GITHUB_ACTIONS" then "true" else null)
          "TF_BUILD", (fun name -> if name = EnableVariable then "1" elif name = "TF_BUILD" then "True" else null) ]
    for name, lookup in lookups do
        for resume in [ false; true ] do
            let log = ResizeArray<string>()
            Assert.Equal((name, Some "invalid-input"), (name, MeasurementHost.Program.formalCommandWith { hostFor w log with Lookup = lookup } resume (args w)))
            Assert.Empty(log))

// Item 192, decision 5: four arguments and an optional attempt limit, a decimal integer from 1 to 10000 without a sign,
// leading zeros or spaces. Anything else is refused before the settings are read.
[<Fact>]
let ``formal commands refuse arguments they cannot use`` () = withWorkspace planBytes (fun w ->
    let cases =
        [ [||]; [| w.Plan; w.Freeze; w.Start |]; Array.append (args w) [| "1"; "2" |] ] @
        ([ "0"; "01"; "+1"; "-1"; "1.0"; " 1"; "1 "; "10001"; "x"; "" ] |> List.map (fun limit -> Array.append (args w) [| limit |]))
    for case in cases do
        let log = ResizeArray<string>()
        Assert.Equal((String.Join("|", case), Some "invalid-input"), (String.Join("|", case), MeasurementHost.Program.formalCommandWith (hostFor w log) false case))
        Assert.Empty(log))

// Item 192, decision 5: settings that cannot be read, a plan, run ID or record that cannot be used, and a plan with two
// series (owner decision pending) are invalid input; nothing is held.
[<Fact>]
let ``formal commands refuse settings, plans and records they cannot use as invalid input`` () = withWorkspace planBytes (fun w ->
    let check name (host: MeasurementHost.Program.FormalHost) (arguments: string array) =
        let log = ResizeArray<string>()
        let host = { host with Settings = (fun () -> log.Add "settings"; host.Settings()) }
        Assert.Equal((name, Some "invalid-input"), (name, MeasurementHost.Program.formalCommandWith host false arguments))
        Assert.DoesNotContain(log, fun entry -> entry.StartsWith "hold")
    let quiet = hostFor w (ResizeArray())
    check "no settings" { quiet with Settings = (fun () -> None) } (args w)
    check "missing plan" quiet [| Path.Combine(w.Root, "missing.json"); w.Freeze; w.Start; "formal-a" |]
    check "unregistered run" quiet [| w.Plan; w.Freeze; w.Start; "formal-z" |]
    check "missing freeze" quiet [| w.Plan; Path.Combine(w.Root, "missing.json"); w.Start; "formal-a" |]
    check "missing start" quiet [| w.Plan; w.Freeze; Path.Combine(w.Root, "missing.json"); "formal-a" |]
    let invalid = Path.Combine(w.Root, "invalid.json")
    File.WriteAllText(invalid, "{")
    check "invalid plan" quiet [| invalid; w.Freeze; w.Start; "formal-a" |]
    let two = Path.Combine(w.Root, "two.json")
    File.WriteAllBytes(two, twoSeries)
    Assert.True((MeasurementHost.Program.formalRunPlan twoSeries "formal-a").IsSome)
    check "two series" quiet [| two; w.Freeze; w.Start; "formal-a" |]
    // Review of #324: the schema accepts a run ID ending with a dot, which Windows drops from a directory name, so it would
    // name another run's directory. Such an ID is refused before anything is created.
    for id in [ "formal-a."; "formal-a.." ] do
        let dotted = Path.Combine(w.Root, "dotted.json")
        let bytes = Encoding.UTF8.GetBytes((Encoding.UTF8.GetString planBytes).Replace("\"formal-b\"", "\"" + id + "\""))
        File.WriteAllBytes(dotted, bytes)
        Assert.True((MeasurementHost.Program.formalRunPlan bytes id).IsSome, id + ": the plan reader refused the ID")
        check id quiet [| dotted; w.Freeze; w.Start; id |]
    Assert.Empty(Directory.GetFileSystemEntries w.Settings.Local.OutputRoot)
    // A run root that leaves no room for the longest name the run writes below it; one character shorter is used.
    Assert.Equal(("\\cold\\.pending-intent-" + Guid.NewGuid().ToString("N")).Length, MeasurementHost.Program.formalRunNameRoom)
    let room = 260 - MeasurementHost.Program.formalRunNameRoom - "\\formal-a".Length
    let output length = { w.Settings with Local = { w.Settings.Local with OutputRoot = @"C:\" + String('o', length - 3) } }
    check "long run root" { quiet with Settings = (fun () -> Some(w.SettingsPath, output room)) } (args w)
    let log = ResizeArray<string>()
    let shorter = { hostFor w log with Settings = (fun () -> Some(w.SettingsPath, output (room - 1))); Hold = (fun _ _ -> log.Add "hold"; None) }
    Assert.Equal(Some "invalid-input", MeasurementHost.Program.formalCommandWith shorter false (args w))
    Assert.Contains("hold", log))

// Item 192, decision 5: each later stage ends with its own code, and nothing after it runs: paths not held or not apart
// (invalid-input), the approval (unapproved-implementation), the registration (registration-failed), the fixed inputs and
// the plan configuration (provenance-failed) and the run root (provenance-failed for a new run, evidence-conflict for a
// resume). Nothing is created under the output root before the fixed inputs are confirmed.
[<Fact>]
let ``formal commands end at the first stage that refuses with its error code`` () = withWorkspace planBytes (fun w ->
    let runRoot = Path.Combine(w.Settings.Local.OutputRoot, "formal-a")
    let cases: (string * bool * (ResizeArray<string> -> MeasurementHost.Program.FormalHost -> MeasurementHost.Program.FormalHost) * string * string) list =
        [ "not held", false, (fun log h -> { h with Hold = (fun _ _ -> log.Add "unheld"; None) }), "invalid-input", "apart"
          "not apart", false, (fun log h -> { h with Apart = (fun _ _ -> log.Add "apart"; false) }), "invalid-input", "approved"
          "apart throws", false, (fun log h -> { h with Apart = (fun _ _ -> failwith "apart") }), "invalid-input", "approved"
          "unapproved", false, (fun log h -> { h with Approved = (fun _ _ _ -> log.Add "approved"; false) }), "unapproved-implementation", "source"
          "approval throws", false, (fun log h -> { h with Approved = (fun _ _ _ -> failwith "approval") }), "unapproved-implementation", "source"
          "unregistered", false, (fun log h -> { h with Registration = (fun _ _ _ -> fun () -> log.Add "authenticate"; None) }), "registration-failed", "fixed"
          "registration throws", false, (fun log h -> { h with Registration = (fun _ _ _ -> fun () -> failwith "github") }), "registration-failed", "fixed"
          "fixed inputs changed", false, (fun log h -> { h with FixedBefore = (fun _ _ -> log.Add "fixed"; false) }), "provenance-failed", "root"
          "fixed inputs throw", false, (fun log h -> { h with FixedBefore = (fun _ _ -> failwith "fixed") }), "provenance-failed", "root"
          "no plan config", false, (fun log h -> { h with Settings = (fun () -> Some(w.SettingsPath, { w.Settings with Local = { w.Settings.Local with SourceRoot = "source" } })) }), "provenance-failed", "root"
          "run root not held", false, (fun log h -> { h with HoldRoot = (fun _ -> log.Add "root"; None) }), "provenance-failed", "execute"
          "resume root not held", true, (fun log h -> { h with HoldRoot = (fun _ -> log.Add "root"; None) }), "evidence-conflict", "resume" ]
    for name, resume, change, code, absent in cases do
        if resume then Directory.CreateDirectory runRoot |> ignore
        else if Directory.Exists runRoot then Directory.Delete runRoot
        let log = ResizeArray<string>()
        let host = change log (hostFor w log)
        Assert.Equal((name, Some code), (name, MeasurementHost.Program.formalCommandWith host resume (args w)))
        Assert.DoesNotContain(log, fun entry -> entry.StartsWith absent)
        if not resume && absent <> "execute" then Assert.False(Directory.Exists runRoot, name + ": the run root was created")
        // Whatever was held is released.
        Assert.Equal(log |> Seq.filter (fun entry -> entry.StartsWith "hold") |> Seq.length, log |> Seq.filter ((=) "release") |> Seq.length))


// Item 192, decision 5: the approved error mapping of the command outcomes, and of the last attempt of a run.
[<Fact>]
let ``formal command outcomes map to the approved error codes`` () =
    let attempt = run [ outcome "ok" ] None
    let cases: (string * FormalCommand.Outcome * string option) list =
        [ "disabled", Disabled, Some "invalid-input"
          "input", FormalCommand.Outcome.Refused "input", Some "invalid-input"
          "qualification", FormalCommand.Outcome.Refused "qualification", Some "provenance-failed"
          "chains", FormalCommand.Outcome.Refused "chains", Some "provenance-failed"
          "anchor", FormalCommand.Outcome.Refused "anchor", Some "provenance-failed"
          "registry", FormalCommand.Outcome.Refused "registry", Some "provenance-failed"
          "aborted", FormalCommand.Outcome.Refused "aborted", Some "provenance-failed"
          "barrier", FormalCommand.Outcome.Refused "barrier", Some "cleanup-unconfirmed"
          "resume", FormalCommand.Outcome.Refused "resume", Some "evidence-conflict"
          "run", FormalCommand.Outcome.Refused "run", Some "evidence-conflict"
          "qualification lost", QualificationLost [ recorded ], Some "evidence-conflict"
          "unclosed", Unclosed [ recorded ], Some "evidence-conflict"
          // Review of #324: no attempt is not success; the run started nothing it should have.
          "no attempt", Ran [], Some "evidence-conflict"
          "recorded", Ran [ recorded; recorded ], None
          "stopped cleanup", Ran [ recorded; Stopped(attempt, [ FixedInputChanged; StopReason.CleanupUnconfirmed ]) ], Some "cleanup-unconfirmed"
          "stopped fixed", Ran [ Stopped(attempt, [ FixedInputChanged ]) ], Some "provenance-failed"
          "stopped private", Ran [ Stopped(attempt, [ PrivateEvidence ]) ], Some "evidence-conflict"
          "held cleanup", Ran [ Held(run [ outcome "ok" ] (Some(Stop.CleanupUnconfirmed "pass-on"))) ], Some "cleanup-unconfirmed"
          "held", Ran [ Held(run [ outcome "ok" ] (Some PreparationFailed)) ], Some "evidence-conflict"
          "withheld timeout", Ran [ Withheld(run [ outcome "ok"; outcome "timeout" ] None, OutputUnchecked) ], Some "collector-timeout"
          "withheld output", Ran [ Withheld(run [ outcome "output-limit" ] None, OutputUnchecked) ], Some "collector-failed"
          "withheld after", Ran [ Withheld(attempt, AfterCheckFailed) ], Some "provenance-failed"
          "withheld unbuilt", Ran [ Withheld(attempt, EvidenceUnbuilt) ], Some "evidence-conflict"
          "refused barrier", Ran [ AttemptResult.Refused BarrierUnresolved ], Some "cleanup-unconfirmed"
          "refused job", Ran [ AttemptResult.Refused JobHandleUnsupported ], Some "cleanup-unconfirmed"
          "refused aborted", Ran [ AttemptResult.Refused RunAborted ], Some "provenance-failed"
          "refused request", Ran [ AttemptResult.Refused InvalidRequest ], Some "invalid-input"
          "refused marker", Ran [ AttemptResult.Refused MarkerUnpublished ], Some "evidence-conflict"
          "aborted attempt", Ran [ Aborted attempt ], Some "provenance-failed"
          "stop unpublished", Ran [ StopUnpublished(attempt, [ PrivateEvidence ]) ], Some "evidence-conflict"
          "stop withheld", Ran [ StopWithheld(attempt, [ PrivateEvidence ]) ], Some "evidence-conflict"
          "result unpublished", Ran [ ResultUnpublished attempt ], Some "evidence-conflict"
          "not permitted", Ran [ NotPermitted ], Some "evidence-conflict"
          "stop recorded", Ran [ StopRecorded ], Some "evidence-conflict"
          "private identity", Ran [ PrivateIdentity ], Some "evidence-conflict" ]
    for name, value, code in cases do
        Assert.Equal((name, code), (name, MeasurementHost.Program.formalExit value))

// Item 192, decision 5: the default host holds a run root and the directories above it without delete sharing, so none of
// them can be renamed while the command runs; the registry's read of the root and a publication into it still work. The
// handles are released afterwards.
[<Fact>]
let ``the default run root hold blocks renames and lets the registry and publication work`` () = withWorkspace planBytes (fun w ->
    let runRoot = Path.Combine(w.Settings.Local.OutputRoot, "formal-a")
    Directory.CreateDirectory runRoot |> ignore
    let host = MeasurementHost.Program.formalHost ()
    if not (OperatingSystem.IsWindows()) then Assert.True((host.HoldRoot runRoot).IsNone)
    else
        match host.HoldRoot runRoot with
        | None -> Assert.True(false, "the run root was not held")
        | Some held ->
            try
                Assert.ThrowsAny<IOException>(fun () -> Directory.Move(runRoot, runRoot + "-moved")) |> ignore
                Assert.ThrowsAny<IOException>(fun () -> Directory.Move(w.Settings.Local.OutputRoot, w.Settings.Local.OutputRoot + "-moved")) |> ignore
                match MeasurementHost.FileRootRegistry.observeWindows runRoot with
                | Some observation -> observation.Lease.Dispose()
                | None -> Assert.True(false, "the registry could not observe the held run root")
                Assert.Equal(Durable, MeasurementHost.FilePublication.Publish runRoot "probe.json" [| 1uy |])
            finally held.Dispose()
            Directory.Move(runRoot, runRoot + "-moved")
            Assert.True(Directory.Exists(runRoot + "-moved"))
            Assert.True((host.HoldRoot runRoot).IsNone, "a missing run root was held"))

// Item 192, decision 5: the default host holds every configured directory and the directory of every configured file, so
// none of them can be renamed while the command runs, and refuses when one is missing.
[<Fact>]
let ``the default path hold covers every configured directory and file`` () = withWorkspace planBytes (fun w ->
    let host = MeasurementHost.Program.formalHost ()
    if not (OperatingSystem.IsWindows()) then Assert.True((host.Hold w.SettingsPath w.Settings).IsNone)
    else
        match host.Hold w.SettingsPath w.Settings with
        | None -> Assert.True(false, "the paths were not held")
        | Some held ->
            try
                for directory in [ "management"; "output"; "source"; "settings"; "evidence"; "node"; "collector"; "browser"; "dll"; "playwright" ] do
                    let path = Path.Combine(w.Root, directory)
                    Assert.ThrowsAny<IOException>(fun () -> Directory.Move(path, path + "-moved")) |> ignore
            finally held.Dispose()
            Directory.Move(Path.Combine(w.Root, "playwright"), Path.Combine(w.Root, "playwright-moved"))
            Assert.True((host.Hold w.SettingsPath w.Settings).IsNone, "a missing directory was held"))

// Item 192, decision 5: the default approval reads the mapping at the Git HEAD of the checkout that holds the host; the
// repository mapping has no fsharpSeries entry, so it refuses, also for a browser DLL that does not exist.
[<Fact>]
let ``the default approval refuses with the repository mapping`` () = withWorkspace planBytes (fun w ->
    let host = MeasurementHost.Program.formalHost ()
    let plan = (MeasurementHost.Program.formalRunPlan planBytes "formal-a").Value
    let dll = w.Settings.Local.BrowserDll
    Assert.False(host.Approved planBytes plan dll)
    File.WriteAllText(dll, "dll")
    Assert.False(host.Approved planBytes plan dll))

// Runs git in `root` with a fixed test identity and no GIT_ variables; the trimmed output, or an exception.
let private git (root: string) (arguments: string list) =
    let info = Diagnostics.ProcessStartInfo("git", WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true)
    for name in info.Environment.Keys |> Seq.toArray do
        if name.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase) then info.Environment.Remove name |> ignore
    for argument in [ "-c"; "user.name=gh164-test"; "-c"; "user.email=gh164-test@example.invalid"; "-c"; "commit.gpgsign=false"; "-c"; "core.autocrlf=false" ] @ arguments do
        info.ArgumentList.Add argument
    use child = Diagnostics.Process.Start info
    let output = child.StandardOutput.ReadToEndAsync()
    child.StandardError.ReadToEnd() |> ignore
    child.WaitForExit()
    if child.ExitCode <> 0 then failwithf "git %s failed" (String.Join(" ", arguments))
    output.Result.Trim()

// Review of #324: the default approval reads the committed mapping at the Git HEAD of a clean host checkout whose host
// and browser sources did not change after the plan commit, and compares the host file and browser DLL hashes. A
// temporary repository stands for the host checkout; its mapping is a test entry.
[<Fact>]
let ``the default approval needs the committed mapping of a clean host checkout`` () = withWorkspace planBytes (fun w ->
    let repo = Path.Combine(w.Root, "checkout")
    let hostSources = Path.Combine(repo, "tools", "MeasurementHost")
    Directory.CreateDirectory hostSources |> ignore
    git repo [ "init"; "-q" ] |> ignore
    File.WriteAllText(Path.Combine(hostSources, "MeasurementHost.fsproj"), "<Project />")
    let commitAll message =
        git repo [ "add"; "-A" ] |> ignore
        git repo [ "commit"; "-q"; "-m"; message ] |> ignore
    commitAll "plan commit"
    let commit = git repo [ "rev-parse"; "HEAD" ]
    let os = if OperatingSystem.IsWindows() then "win32" elif OperatingSystem.IsLinux() then "linux" else "unknown"
    let platform = os + "-" + Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()
    let text = MeasurementHost.FormalPlanConfigTests.planText MeasurementHost.FormalPlanConfigTests.fillers platform
    let bytes = Encoding.UTF8.GetBytes(text.Replace(String('b', 40), commit))
    let plan = (MeasurementHost.Program.formalRunPlan bytes "formal-a").Value
    let hostFile = Path.Combine(w.Root, "MeasurementHost.dll")
    File.WriteAllText(hostFile, "host")
    let dll = w.Settings.Local.BrowserDll
    File.WriteAllText(dll, "browser")
    let sha path = MeasurementHost.FormalPlanConfigTests.hex (File.ReadAllBytes path)
    let mapping =
        "{\"version\":1,\"entries\":[],\"fsharpSeries\":[{\"planId\":\"" + MeasurementHost.FormalPlanConfigTests.hex bytes + "\",\"sourceCommit\":\"" + commit +
        "\",\"platforms\":{\"" + platform + "\":{\"measurementHost\":\"" + sha hostFile + "\",\"measurementBrowser\":\"" + sha dll + "\"}}}]}\n"
    let approved () = MeasurementHost.Program.formalApprovedAt repo hostFile bytes plan dll
    File.WriteAllText(Path.Combine(repo, "tools", "measurement-host-approvals.json"), mapping)
    Assert.False(approved (), "a mapping only in the working tree approved")
    commitAll "approval"
    Assert.True(approved (), "the committed mapping did not approve")
    let untracked = Path.Combine(repo, "untracked.txt")
    File.WriteAllText(untracked, "x")
    Assert.False(approved (), "a dirty checkout approved")
    File.Delete untracked
    for path in [ dll; hostFile ] do
        let original = File.ReadAllText path
        File.WriteAllText(path, original + "!")
        Assert.False(approved (), Path.GetFileName path + ": other bytes approved")
        File.WriteAllText(path, original)
    Assert.True(approved (), "the restored files did not approve")
    File.WriteAllText(Path.Combine(hostSources, "Changed.fs"), "changed")
    commitAll "host change"
    Assert.False(approved (), "a host change after the plan commit approved"))

// Item 192, decision 5: the default fixed input check before the run needs a clean source at the plan commit and the
// plan's input and executable hashes; a temporary directory is not a checkout of the plan commit.
[<Fact>]
let ``the default fixed input check refuses a source that is not the plan commit`` () = withWorkspace planBytes (fun w ->
    let host = MeasurementHost.Program.formalHost ()
    let plan = (MeasurementHost.Program.formalRunPlan planBytes "formal-a").Value
    let l = w.Settings.Local
    let local = { Source = l.SourceRoot; Node = l.Node; Collector = l.Collector; Browser = l.Browser; Playwright = l.Playwright; RunRoot = Path.Combine(l.OutputRoot, "formal-a"); Limit = 1 }
    Assert.False(host.FixedBefore plan local))

// Item 192, decision 5: the default host runs the command over the refusing dependencies.
[<Fact>]
let ``the default host commands refuse over the refusing dependencies`` () = withWorkspace planBytes (fun w ->
    let host = MeasurementHost.Program.formalHost ()
    let request: AttemptRequest =
        { PlanId = String('a', 64); RunId = "formal-a"; Cache = "cold"; Attempt = 0; Groups = [ "pass-on"; "pass-off"; "manual-optimized" ]
          Collection = { Node = ""; Collector = ""; Browser = ""; Playwright = ""; Workload = "wrappers"; Warmup = 0; WorkingDirectory = ""; TimeoutMs = 1000 } }
    let config = { host.Configure (defaultConfig (Path.Combine(w.Root, "run")) request) with Lookup = enabledLookup }
    Assert.Equal(FormalCommand.Outcome.Refused "input", host.Execute config)
    Assert.Equal(FormalCommand.Outcome.Refused "input", host.Resume config))
