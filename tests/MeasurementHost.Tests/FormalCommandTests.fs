module MeasurementHost.FormalCommandTests

open System
open System.IO
open System.Security.Cryptography
open Xunit
open FormalRunner
open MeasurementHost.AnchorRecord
open MeasurementHost.AnchorService
open MeasurementHost.ObserverDirectory
open MeasurementHost.KeyTrust
open MeasurementHost.ObserverSigner
open MeasurementHost.HostQualification
open MeasurementHost.FormalLock
open MeasurementHost.AutoInitialization
open MeasurementHost.CleanupBarrier
open MeasurementHost.CollectionAdapter
open MeasurementHost.FormalAttempt
open MeasurementHost.FormalRun
open MeasurementHost.ProtectedAnchorBoundary
open MeasurementHost.FormalCommand
open MeasurementHost.KeyTrustTests
open MeasurementHost.FormalAttemptTests

// Unit 17 fixture: an installed management directory (normal lock file and the genesis records of the root registry and
// cleanup barrier), an anchor whose value binds those two heads, the real observer signer and anchor service, a host
// evidence record approved in a trust chain, and P-256 test keys generated per run. Children are test doubles; no real
// key, account, browser or deployed service is used.
type internal Setup =
    { QualifyOther: bool; Evidence: string list option; BarrierActive: bool; AnchorSkew: bool; Live: bool }
let internal normal = { QualifyOther = false; Evidence = None; BarrierActive = false; AnchorSkew = false; Live = false }

type internal Fixture(root: string, setup: Setup) =
    let observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let service = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let runner = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let recovery = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let approver = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let dirs = [ "log"; "prepared"; "resolutions"; "trust"; "qualification"; "copy"; "receipts"; "management"; "other"; "run" ] |> List.map (fun name -> name, Path.Combine(root, name)) |> Map.ofList
    do for d in dirs.Values do Directory.CreateDirectory(d) |> ignore
    let management = dirs["management"]
    let genesis kind = { Sequence = 0L; PreviousHash = ""; Event = Genesis(kind, "host", "install") }
    let write (chain: string) (record: Record) =
        let directory = Path.Combine(management, chain)
        Directory.CreateDirectory(directory) |> ignore
        File.WriteAllBytes(Path.Combine(directory, sprintf "%020d.record" record.Sequence), MeasurementHost.FileBarrierLedger.bytes record)
    do
        File.WriteAllBytes(Path.Combine(management, LockName), [||])
        write RegistryDirectory (genesis Registry)
        write BarrierDirectory (genesis Barrier)
    // An active record left by an earlier attempt: the barrier is unresolved. The anchor binds it.
    let barrierHead =
        if setup.BarrierActive then
            let active = { Sequence = 1L; PreviousHash = recordHash (genesis Barrier); Event = Active { Token = "left"; PlanId = plan; RunId = "formal-0"; Series = "cold"; Attempt = 0; Group = "pass-on"; Isolation = "windows-job" } }
            write BarrierDirectory active
            1L, recordHash active
        else 0L, recordHash (genesis Barrier)
    let initial: AnchorState =
        let virgin = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = virginAnchorHash "host" "install"; KeyId = "service" }
        let registrySequence, registryHash = 0L, recordHash (genesis Registry)
        let barrierSequence, barrierHash = barrierHead
        // A skewed anchor binds a barrier head the directory does not have.
        let barrierHash = if setup.AnchorSkew then String.replicate 64 "e" else barrierHash
        { virgin with Sequence = 1L + registrySequence + barrierSequence; Hash = hostChainHeadsHash "host" "install" registrySequence registryHash barrierSequence barrierHash }
    let now = 1_800_000_000_000L
    let checkpoints = MemoryChainCheckpoints()
    let prepared = PreparedLog(DirectoryLog(dirs["prepared"]), "host", "install", observer, "observer", runner, "runner")
    let trust = TrustChain(DirectoryLog(dirs["trust"]), "host", "install", observer, "observer", "root", recovery, (fun () -> now, now), checkpoints)
    let signer = Signer(DirectoryLog(dirs["log"]), initial, observer, "observer", service, "service", prepared = prepared, trust = trust, chainCheckpoints = checkpoints, resolutions = DirectoryLog(dirs["resolutions"]))
    let binding = Binding(signer)
    let publisher dir name (bytes: byte array) = File.WriteAllBytes(Path.Combine(dir, name), bytes); Durable
    let copy = MeasurementHost.FileAnchorCopy.Store(dirs["copy"], signer.Head() |> Option.get, publisher)
    let receipts = MeasurementHost.FileAnchorCopy.ReceiptStore(dirs["receipts"], publisher)
    let decisions = DecisionService(GenerationService(binding :> IGenerationLog, copy), copy, copy, binding, initial, service, "service", receipts = receipts, observerKey = observer, observerKeyId = "observer")
    do if not (decisions.Start(1L)) then failwith "service start"
    let log: LogHead = { Sequence = 3L; Hash = String.replicate 64 "c" }
    let contains (head: LogHead) = head = log
    let qualification = TrustChain(DirectoryLog(dirs["qualification"]), "host", "install", observer, "observer", "root", recovery, (fun () -> now, now), MemoryChainCheckpoints())
    let observe () = observeWindows (if setup.QualifyOther then dirs["other"] else management) "service-1" "observer-1" (String.replicate 64 "5")
    let observed = observe () |> Option.get
    let hashOf (text: string) = SHA256.HashData(Text.Encoding.UTF8.GetBytes text) |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()
    let names = setup.Evidence |> Option.defaultValue (hostFlagEvidence |> List.collect snd)
    let evidence =
        names |> List.distinct |> List.sortWith (fun a b -> String.CompareOrdinal(a, b))
        |> List.map (fun name -> { Name = name; Passed = true; Hash = hashOf name; Run = "0f8fad5b-d9cb-469f-a165-70867728950e" })
    let record: HostEvidence =
        { ScopeVersion = HostScopeVersion; HostId = "host"; InstallId = "install"; OsBuild = observed.OsBuild; FileSystem = observed.FileSystem; Volume = observed.Volume
          Device = observed.Device; Runtime = observed.Runtime; ManagementPath = observed.ManagementPath; Acl = observed.Acl; ServiceVersion = "service-1"; ObserverVersion = "observer-1"; HostSettings = observed.HostSettings
          SourceCommit = String.replicate 40 "a"; Build = observed.Build; Evidence = evidence; Verified = hostFlags evidence; KeyId = "approver" }
    let recordBytes = encodeHostEvidence record
    let recordSignature = sign approver recordBytes
    do
        let current = qualification.Read(contains) |> Option.get
        let registration: KeyRegistration = { RegisteredKeyId = "approver"; Role = "approver"; PublicKey = publicKeyHex approver; Sequence = current.Head.Sequence + 1L; PreviousHash = current.Head.Hash; KeyId = "root" }
        if not (qualification.Register(contains, registration, sign recovery (encodeKeyRegistration registration))) then failwith "approver registration"
        // The service key the boundary checks is registered by the approver; the host reads only its public point.
        let current = qualification.Read(contains) |> Option.get
        let registration: KeyRegistration = { RegisteredKeyId = "service"; Role = "service"; PublicKey = publicKeyHex service; Sequence = current.Head.Sequence + 1L; PreviousHash = current.Head.Hash; KeyId = "approver" }
        if not (qualification.Register(contains, registration, sign approver (encodeKeyRegistration registration))) then failwith "service registration"
        let approval = hostQualificationApproval record
        if not (qualification.Qualify(contains, approval, sign approver (encodeHostQualificationApproval approval))) then failwith "qualification"
    let keys: RunnerKeys = { HostId = "host"; InstallId = "install"; RunnerKey = runner; RunnerKeyId = "runner"; RunnerProcess = "process-1" }
    let peers = qualification.Read(contains) |> Option.bind (fun ledger -> peerKeysOf ledger "service") |> Option.get
    member val Reads = 0 with get, set
    /// When set, the host observation fails from this read on (an in-run change of the host).
    member val FailFrom = Int32.MaxValue with get, set
    member _.Management = management
    member _.Run = dirs["run"]
    member _.Service = decisions
    member _.Initial = initial
    member this.Source: IQualificationSource =
        { new IQualificationSource with
            member _.Record() = recordBytes, recordSignature
            member _.Trust() = qualification.Read(contains)
            member _.Observe() =
                this.Reads <- this.Reads + 1
                // The observation made at construction: observing again on every check costs seconds per run, and live
                // re-observation of the guard and path is covered by the unit 16 tests. The unit 18 trial observes live.
                if this.Reads >= this.FailFrom then None elif setup.Live then observe () else Some observed }
    /// When set, the anchor reads a value this run did not write (another writer moved it).
    member val AnchorMoved = false with get, set
    member this.Anchor: IAnchorStore =
        let inner = ServiceAnchorStore(decisions) :> IAnchorStore
        { new IAnchorStore with
            member _.Read() = if this.AnchorMoved then inner.Read() |> Option.map (fun s -> { s with Hash = String.replicate 64 "f" }) else inner.Read()
            member _.Prepare(request) = inner.Prepare(request)
            member _.Decide(request) = inner.Decide(request)
            member _.Lookup(request) = inner.Lookup(request)
            member _.DeliverDecision(request) = inner.DeliverDecision(request)
            member _.SendReceipt(request) = inner.SendReceipt(request)
            member _.Acknowledge(request, receipt, value) = inner.Acknowledge(request, receipt, value)
            member _.Complete(request, evidence, value) = inner.Complete(request, evidence, value)
            member _.ConfirmFinalResponse(request) = inner.ConfirmFinalResponse(request) }
    member this.Dependencies: FormalDependencies =
        { Directory = management; Qualification = this.Source; Anchor = this.Anchor
          Prepare = preparedBy prepared keys; Completion = LocalCompletionPath(decisions, signer); Runner = keys; Peers = peers }
    interface IDisposable with
        member _.Dispose() = for key in [ observer; service; runner; recovery; approver ] do key.Dispose()

let internal withFixture (setup: Setup) (action: Fixture -> unit) =
    if OperatingSystem.IsWindows() then
        let root = Path.Combine(Path.GetTempPath(), "morph-command-" + Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory(root) |> ignore
        try
            use fixture = new Fixture(root, setup)
            action fixture
        // Best effort: a handle a failed run left open must not replace the assertion that reported it.
        finally try Directory.Delete(root, true) with _ -> ()

let private enabledLookup (key: string) =
    match key with
    | "GH164_FORMAL_RUN" -> "1"
    | "PATH" -> "/bin"
    | _ -> null

// A permitting test protection of the run root's contents; the default refuses registration.
let internal protection (_: string) = Some { new IDisposable with member _.Dispose() = () }

// Remaining list item 9: a test registration of the fixture plan, made before the test clock's start. The clock has a
// sub-millisecond part, which run.json drops.
let internal registration: MeasurementHost.FormalRunRecord.Registration =
    { BlobUrl = "https://github.com/gze1206/morph-ui/blob/" + String('c', 40) + "/docs/benchmarks/gh-164/formal-plan.json"
      BlobSha256 = plan; CommentUrl = "https://github.com/gze1206/morph-ui/pull/1#issuecomment-2"
      CommentCreatedUtc = DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc) }
let internal clock () = DateTime(2026, 12, 27, 1, 2, 3, 456, DateTimeKind.Utc).AddTicks(7L)

let internal configFor (fixture: Fixture) (boundary: IIsolationBoundary) (operator: IOperatorStops) : Config =
    { Lookup = enabledLookup; Dependencies = fixture.Dependencies; RunRoot = fixture.Run; Protection = protection
      Boundary = boundary; Operator = operator; After = MeasurementHost.FormalRunTests.AfterChecks()
      Target = MeasurementHost.FormalRunTests.target; Metrics = [ "frame-ms" ]; Home = "C:\\Users\\alice"; User = "alice"
      Series = { Target = 1; Maximum = 1; Limit = 1 }
      Request = { request with Attempt = 0 }; Authenticate = (fun () -> Some registration); Clock = clock }

let internal noAbort = MeasurementHost.FormalRunTests.OperatorFlag()
// Only the start of the value: an attempt result carries raw child output, and a long dump buries the failure line.
let private unexpected (value: obj) =
    let text = sprintf "%A" value
    Assert.True(false, "unexpected result: " + (if text.Length > 300 then text.Substring(0, 300) else text))
let internal lockFree (fixture: Fixture) =
    try (observedAcquire (Path.Combine(fixture.Management, LockName))).Dispose(); true with :? IOException -> false

// GH-164 unit 17 (contract row 17): without the explicit environment variable, or under CI, the command refuses before it
// reads any dependency, takes the lock or starts a child.
[<Fact>]
let ``formal command refuses before start without the variable or under CI`` () = withFixture normal (fun fixture ->
    let log = Log()
    let boundary = Boundary(log, WindowsJob, Map.empty)
    let config = configFor fixture boundary noAbort
    let lookups =
        [ (fun (_: string) -> null)
          (fun key -> if key = "GH164_FORMAL_RUN" then "true" else null)
          (fun key -> if key = "CI" then "true" else enabledLookup key)
          (fun key -> if key = "GITHUB_ACTIONS" then "true" else enabledLookup key)
          (fun key -> if key = "TF_BUILD" then "True" else enabledLookup key) ]
    for lookup in lookups do
        match execute { config with Lookup = lookup } with
        | Disabled -> ()
        | other -> unexpected other
    Assert.Equal(0, fixture.Reads)
    Assert.Empty(launches log)
    Assert.True(lockFree fixture)
    Assert.False(enabled (fun _ -> null))
    Assert.True(enabled enabledLookup))

// GH-164 unit 17: with the variable on a local host, attempts run through the real lock, anchor, registry, barrier and run
// directory: the root is registered, each attempt publishes its marker, barrier records, samples and evidence, and the anchor
// ends on the value binding the new registry and barrier heads.
[<Fact>]
let ``formal command runs attempts through the real components`` () = withFixture normal (fun fixture ->
    let log = Log()
    let boundary = Boundary(log, WindowsJob, Map.empty)
    // Two attempts: the series decision starts the second after the first invalid one, then defers.
    match execute { configFor fixture boundary noAbort with Series = { Target = 1; Maximum = 2; Limit = 2 } } with
    | Ran results ->
        Assert.Equal(2, results.Length)
        for result in results do match result with Recorded _ -> () | other -> unexpected other
        Assert.Equal(6, (launches log).Length)
        for attempt in [ 0; 1 ] do
            for suffix in [ ".start.json"; ".samples.json"; ".evidence.json" ] do
                Assert.True(File.Exists(Path.Combine(fixture.Run, "cold", string attempt + suffix)), sprintf "missing %d%s" attempt suffix)
        // Genesis plus an active and a resolved record per group and attempt.
        let barrier = Directory.GetFiles(Path.Combine(fixture.Management, BarrierDirectory), "*.record")
        Assert.Equal(13, barrier.Length)
        let registry = Directory.GetFiles(Path.Combine(fixture.Management, RegistryDirectory), "*.record")
        Assert.Equal(2, registry.Length)
        let state = fixture.Service.Read() |> Option.get
        Assert.Equal(1L + 1L + 12L, state.Sequence)
        Assert.True(lockFree fixture)
    | other -> unexpected other)

// Item 192, decision 5: the limit is the number of attempts one call may start. With a limit of one the call stops after
// the first attempt although the series decision would start another, and the run ends normally (both generations close).
[<Fact>]
let ``formal command starts at most the call limit of attempts`` () = withFixture normal (fun fixture ->
    let log = Log()
    let boundary = Boundary(log, WindowsJob, Map.empty)
    match execute { configFor fixture boundary noAbort with Series = { Target = 1; Maximum = 2; Limit = 1 } } with
    | Ran [ Recorded _ ] ->
        Assert.Equal(3, (launches log).Length)
        Assert.False(File.Exists(Path.Combine(fixture.Run, "cold", "1.start.json")))
        Assert.True(lockFree fixture)
    | other -> unexpected other)

// GH-164 unit 17: the guard and the formal lock are held for the whole run, not only around each CAS.
[<Fact>]
let ``formal command holds the formal lock while children run`` () = withFixture normal (fun fixture ->
    let log = Log()
    let boundary = Boundary(log, WindowsJob, Map.empty)
    let held = ResizeArray<bool>()
    boundary.AfterLaunch <- fun _ -> held.Add(not (lockFree fixture))
    match execute (configFor fixture boundary noAbort) with
    | Ran _ ->
        Assert.Equal(3, held.Count)
        Assert.All(held, fun value -> Assert.True(value))
        Assert.True(lockFree fixture)
    | other -> unexpected other)

let private refusesWithoutChild (setup: Setup) (reason: string) = withFixture setup (fun fixture ->
    let log = Log()
    let boundary = Boundary(log, WindowsJob, Map.empty)
    let before = fixture.Service.Read()
    match execute (configFor fixture boundary noAbort) with
    | Refused actual ->
        Assert.Equal(reason, actual)
        Assert.Empty(launches log)
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Run))
        Assert.Equal(before, fixture.Service.Read())
        Assert.True(lockFree fixture)
    | other -> unexpected other)

// GH-164 unit 17: an unresolved barrier (an active record of an earlier attempt) starts no child.
[<Fact>]
let ``formal command starts no child while the barrier is unresolved`` () =
    refusesWithoutChild { normal with BarrierActive = true } "barrier"

// GH-164 unit 17: an anchor value that does not bind the local registry and barrier heads starts no child.
[<Fact>]
let ``formal command starts no child when the anchor does not bind the local chains`` () =
    refusesWithoutChild { normal with AnchorSkew = true } "anchor"

// GH-164 unit 17: a host evidence record for another management directory starts no child.
[<Fact>]
let ``formal command starts no child when the host record does not match`` () =
    refusesWithoutChild { normal with QualifyOther = true } "qualification"

// GH-164 unit 18 (first formal run trial): a request the attempt or the run directory store would refuse is refused as
// input before the run root is registered. The trial found a run ID without the `formal-` prefix registered and the anchor
// advanced before the store refused it.
[<Fact>]
let ``formal command refuses a request the attempt would refuse before registering the run root`` () =
    let requests: (string * (AttemptRequest -> AttemptRequest)) list =
        [ "run", (fun r -> { r with RunId = "trial-1" })
          "run-store", (fun r -> { r with RunId = "formal-a:b" })
          "plan", (fun r -> { r with PlanId = "plan" })
          "cache", (fun r -> { r with Cache = "hot" })
          "groups", (fun r -> { r with Groups = [ "pass-on"; "pass-on"; "pass-off" ] })
          "group-text", (fun r -> { r with Groups = [ "pass-on"; "manual-optimized"; String('g', 257) ] })
          "collection", (fun r -> { r with Collection = { r.Collection with Node = "node" } })
          "workload", (fun r -> { r with Collection = { r.Collection with Workload = "other" } }) ]
    for name, change in requests do
        withFixture normal (fun fixture ->
            let log = Log()
            let boundary = Boundary(log, WindowsJob, Map.empty)
            let config = configFor fixture boundary noAbort
            let before = fixture.Service.Read()
            match execute { config with Request = change config.Request } with
            | Refused "input" ->
                Assert.Empty(launches log)
                Assert.Empty(Directory.GetFileSystemEntries(fixture.Run))
                Assert.Equal(1, Directory.GetFiles(Path.Combine(fixture.Management, RegistryDirectory), "*.record").Length)
                Assert.Equal(before, fixture.Service.Read())
                Assert.Equal(0, fixture.Reads)
                Assert.True(lockFree fixture)
            | other -> Assert.True(false, "unexpected result: " + name + ": " + (let text = sprintf "%A" other in if text.Length > 300 then text.Substring(0, 300) else text)))

// GH-164 unit 18 review: the identity privacy check and the series decision inputs are also checked before registration. A
// run ID naming the user, or a series the decision refuses or defers, registered the root and advanced the anchor first.
[<Fact>]
let ``formal command refuses a private identity or an unstartable series before registering the run root`` () =
    let changes: (string * (Config -> Config)) list =
        [ "identity-run", (fun c -> { c with Request = { c.Request with RunId = "formal-alice" } })
          "identity-metric", (fun c -> { c with Metrics = [ "alice" ] })
          "series-target", (fun c -> { c with Series = { c.Series with Target = 0 } })
          "series-maximum", (fun c -> { c with Series = { Target = 2; Maximum = 1; Limit = 1 } })
          "series-limit", (fun c -> { c with Series = { c.Series with Limit = 0 } }) ]
    for name, change in changes do
        withFixture normal (fun fixture ->
            let log = Log()
            let boundary = Boundary(log, WindowsJob, Map.empty)
            let before = fixture.Service.Read()
            match execute (change (configFor fixture boundary noAbort)) with
            | Refused "input" ->
                Assert.Empty(launches log)
                Assert.Empty(Directory.GetFileSystemEntries(fixture.Run))
                Assert.Equal(1, Directory.GetFiles(Path.Combine(fixture.Management, RegistryDirectory), "*.record").Length)
                Assert.Equal(before, fixture.Service.Read())
                Assert.Equal(0, fixture.Reads)
                Assert.True(lockFree fixture)
            | other -> Assert.True(false, "unexpected result: " + name + ": " + (let text = sprintf "%A" other in if text.Length > 300 then text.Substring(0, 300) else text)))

// GH-164 remaining item 9 (unit 2b review): missing runner keys or missing peer keys are input, refused before the run root
// is registered. Missing peer keys were first refused only by the boundary, after the registry record was written.
[<Fact>]
let ``formal command refuses missing runner or peer keys before registering the run root`` () =
    let changes: (string * (Config -> Config)) list =
        [ "runner", (fun c -> { c with Dependencies = { c.Dependencies with Runner = Unchecked.defaultof<RunnerKeys> } })
          "peers", (fun c -> { c with Dependencies = { c.Dependencies with Peers = Unchecked.defaultof<PeerKeys> } }) ]
    for name, change in changes do
        withFixture normal (fun fixture ->
            let log = Log()
            let boundary = Boundary(log, WindowsJob, Map.empty)
            let before = fixture.Service.Read()
            let registry = Path.Combine(fixture.Management, RegistryDirectory)
            let entries = Directory.GetFileSystemEntries(registry) |> Array.sort
            match execute (change (configFor fixture boundary noAbort)) with
            | Refused "input" ->
                Assert.Empty(launches log)
                Assert.Empty(Directory.GetFileSystemEntries(fixture.Run))
                Assert.Equal<string array>(entries, Directory.GetFileSystemEntries(registry) |> Array.sort)
                Assert.Equal(before, fixture.Service.Read())
                Assert.Equal(0, fixture.Reads)
                Assert.True(lockFree fixture)
            | other -> Assert.True(false, "unexpected result: " + name + ": " + (let text = sprintf "%A" other in if text.Length > 300 then text.Substring(0, 300) else text)))

// GH-164 unit 17: a host evidence record without a prior unit's test record (here unit 3, required by the lock flag) is
// honest but does not qualify the host, so no child starts.
[<Fact>]
let ``formal command starts no child without the prior unit test records`` () =
    let names = hostFlagEvidence |> List.collect snd |> List.filter (fun name -> name <> "unit-3-pass")
    refusesWithoutChild { normal with Evidence = Some names } "qualification"

// GH-164 unit 17 (leftover of unit 15): the host is judged again during the run. When the observation stops matching after
// the first child, no later child starts, nothing more is published and the result reports the lost qualification.
[<Fact>]
let ``formal command requalifies the host during the run`` () = withFixture normal (fun fixture ->
    let log = Log()
    let boundary = Boundary(log, WindowsJob, Map.empty)
    boundary.AfterLaunch <- fun _ -> if fixture.FailFrom = Int32.MaxValue then fixture.FailFrom <- fixture.Reads + 1
    match execute (configFor fixture boundary noAbort) with
    | QualificationLost results ->
        Assert.Equal(1, (launches log).Length)
        Assert.Equal(1, results.Length)
        Assert.False(File.Exists(Path.Combine(fixture.Run, "cold", "0.samples.json")))
        Assert.False(File.Exists(Path.Combine(fixture.Run, "run.stopped.json")))
        Assert.True(lockFree fixture)
    | other -> unexpected other)

// GH-164 unit 17: a run directory that is not empty is not registered and starts no child.
[<Fact>]
let ``formal command refuses a run directory that is not empty`` () = withFixture normal (fun fixture ->
    File.WriteAllBytes(Path.Combine(fixture.Run, "left.json"), [| 1uy |])
    let log = Log()
    match execute (configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort) with
    | Refused "registry" -> Assert.Empty(launches log); Assert.True(lockFree fixture)
    | other -> unexpected other)

// GH-164 unit 17: the default wiring refuses even with the variable set: no qualification, anchor, protection, isolation
// or abort source is configured.
[<Fact>]
let ``default formal command refuses with the variable set`` () =
    let config = { defaultConfig (Path.Combine(Path.GetTempPath(), "morph-unused")) { request with Attempt = 0 } with Lookup = enabledLookup }
    match execute config with
    | Refused _ -> ()
    | other -> unexpected other
    Assert.Equal(Disabled, execute (defaultConfig (Path.GetTempPath()) request))

// GH-164 unit 17: a boundary that borrows a session's guard and lock completes a CAS without releasing them.
[<Fact>]
let ``formal boundary under a session keeps the session lock`` () = withFixture normal (fun fixture ->
    let dependencies = fixture.Dependencies
    match FormalSession.Open(dependencies.Directory, dependencies.Qualification) with
    | Some session ->
        use held = session
        Assert.False(lockFree fixture)
        let state = fixture.Initial
        let next = { state with Sequence = state.Sequence + 1L; Hash = String.replicate 64 "d" }
        Assert.Equal(Some MeasurementHost.AnchorContract.Applied, FormalBoundary(dependencies, Some session).Execute { OperationId = "op-1"; Expected = state; Next = next })
        Assert.False(lockFree fixture)
        Assert.True(session.Check())
        (held :> IDisposable).Dispose()
        Assert.True(lockFree fixture)
        Assert.False(session.Check())
    | None -> Assert.True(false, "session did not open"))

// Records the qualification reads made before the fixed input recheck; the next reads are the in-run checks of the
// samples, evidence or stop publication.
type private RecordingAfter(fixture: Fixture, fixedAfter: FormalEvidence.FixedAfter option) =
    member val At = ResizeArray<int>()
    interface IAfterChecks with
        member _.IsolationAfter() = "unchanged"
        member this.FixedAfter() = this.At.Add fixture.Reads; fixedAfter

// The qualification read count at each launch and at each fixed recheck of a full run. The paths are deterministic, so a
// second fixture can fail exactly one in-run check by its read number.
let private probe (fixedAfter: FormalEvidence.FixedAfter option) =
    let launched = ResizeArray<int>()
    let mutable rechecked = []
    withFixture normal (fun fixture ->
        let boundary = Boundary(Log(), WindowsJob, Map.empty)
        boundary.AfterLaunch <- fun _ -> launched.Add fixture.Reads
        let after = RecordingAfter(fixture, fixedAfter)
        execute { configFor fixture boundary noAbort with After = after } |> ignore
        rechecked <- List.ofSeq after.At)
    List.ofSeq launched, rechecked

let private failingAt (read: int) (fixedAfter: FormalEvidence.FixedAfter option) (assertions: Fixture -> Log -> Outcome -> unit) = withFixture normal (fun fixture ->
    let log = Log()
    fixture.FailFrom <- read
    let after = RecordingAfter(fixture, fixedAfter)
    let outcome = execute { configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort with After = after }
    assertions fixture log outcome
    Assert.True(lockFree fixture))

// An abort source that makes every later qualification read fail on its given call, and reports no abort.
type private FlippingAbort(fixture: Fixture, at: int) =
    member val Calls = 0 with get, set
    interface IOperatorStops with
        member this.Aborted _ =
            this.Calls <- this.Calls + 1
            if this.Calls = at then fixture.FailFrom <- fixture.Reads + 1
            false

// GH-164 unit 17: the host is judged again right before each group's active record. When it stops qualifying between
// groups (here after the abort source is read for the second group), no active record is written for that group, so the
// barrier keeps only anchored records, and no further child starts.
[<Fact>]
let ``formal command requalifies before each group's active record`` () = withFixture normal (fun fixture ->
    let log = Log()
    // Call 1 is the check before registration, call 2 the check before the start marker, call 3 the first group, call 4 the
    // second group.
    match execute (configFor fixture (Boundary(log, WindowsJob, Map.empty)) (FlippingAbort(fixture, 4))) with
    | QualificationLost [ Aborted _ ] ->
        Assert.Equal(1, (launches log).Length)
        // Genesis, the first group's active and resolved records; nothing for the second group.
        Assert.Equal(3, Directory.GetFiles(Path.Combine(fixture.Management, BarrierDirectory), "*.record").Length)
        Assert.True(lockFree fixture)
    | other -> unexpected other)

// GH-164 unit 17: the check right before the samples publication refuses it; the evidence is not published either.
[<Fact>]
let ``formal command requalifies before publishing samples and evidence`` () =
    if OperatingSystem.IsWindows() then
        let _, rechecked = probe None
        failingAt (rechecked[0] + 1) None (fun fixture _ outcome ->
            match outcome with
            | QualificationLost [ ResultUnpublished _ ] ->
                Assert.False(File.Exists(Path.Combine(fixture.Run, "cold", "0.samples.json")))
                Assert.False(File.Exists(Path.Combine(fixture.Run, "cold", "0.evidence.json")))
            | other -> unexpected other)
        failingAt (rechecked[0] + 2) None (fun fixture _ outcome ->
            match outcome with
            | QualificationLost [ ResultUnpublished _ ] ->
                Assert.True(File.Exists(Path.Combine(fixture.Run, "cold", "0.samples.json")))
                Assert.False(File.Exists(Path.Combine(fixture.Run, "cold", "0.evidence.json")))
            | other -> unexpected other)

// GH-164 unit 17: the check right before a stop record publication refuses it.
[<Fact>]
let ``formal command requalifies before publishing a stop record`` () =
    if OperatingSystem.IsWindows() then
        let changed = Some ({ Source = "dirty"; Inputs = "unchanged"; External = "unchanged" }: FormalEvidence.FixedAfter)
        let _, rechecked = probe changed
        failingAt (rechecked[0] + 1) changed (fun fixture _ outcome ->
            match outcome with
            | QualificationLost [ StopUnpublished _ ] -> Assert.False(File.Exists(Path.Combine(fixture.Run, "run.stopped.json")))
            | other -> unexpected other)
        withFixture normal (fun fixture ->
            match execute { configFor fixture (Boundary(Log(), WindowsJob, Map.empty)) noAbort with After = RecordingAfter(fixture, changed) } with
            | Ran [ Stopped _ ] -> Assert.True(File.Exists(Path.Combine(fixture.Run, "run.stopped.json")))
            | other -> unexpected other)

// An abort source that reports an abort from its given call on.
type private LateAbort(from: int) =
    member val Calls = 0 with get, set
    interface IOperatorStops with
        member this.Aborted _ =
            this.Calls <- this.Calls + 1
            this.Calls >= from

// GH-164 unit 17: the configured operator abort source is still read in the attempt; an abort there starts no child.
[<Fact>]
let ``formal command reads the operator abort source`` () = withFixture normal (fun fixture ->
    let log = Log()
    match execute (configFor fixture (Boundary(log, WindowsJob, Map.empty)) (LateAbort 2)) with
    | Ran [ AttemptResult.Refused RunAborted ] -> Assert.Empty(launches log); Assert.True(lockFree fixture)
    | other -> unexpected other)

// GH-164 remaining item 7 (pre-registration abort check): an abort for the run, a source that cannot rule one out (the
// default) or a failing source is seen before the run root is registered, so nothing is registered, the anchor does not
// move and the run root stays empty.
[<Fact>]
let ``formal command checks the operator abort source before registering the run root`` () =
    let failing = { new IOperatorStops with member _.Aborted _ = failwith "abort source" }
    let sources: (string * IOperatorStops) list =
        [ "aborted", MeasurementHost.FormalRunTests.OperatorFlag(Aborted = true); "default", defaultOperatorStops (); "failing", failing ]
    for name, source in sources do
        withFixture normal (fun fixture ->
            let log = Log()
            let before = fixture.Service.Read()
            match (try Ok(execute (configFor fixture (Boundary(log, WindowsJob, Map.empty)) source)) with e -> Error e.Message) with
            | Ok(Refused "aborted") ->
                Assert.Empty(launches log)
                Assert.Empty(Directory.GetFileSystemEntries(fixture.Run))
                Assert.Equal(1, Directory.GetFiles(Path.Combine(fixture.Management, RegistryDirectory), "*.record").Length)
                Assert.Equal(before, fixture.Service.Read())
                Assert.True(lockFree fixture)
            | other -> Assert.True(false, "unexpected result: " + name + ": " + (let text = sprintf "%A" other in if text.Length > 300 then text.Substring(0, 300) else text)))

// GH-164 unit 17: when another writer moves the anchor during the run, the barrier refuses the next record before writing it.
[<Fact>]
let ``formal command stops when the anchor moves during the run`` () = withFixture normal (fun fixture ->
    let log = Log()
    let boundary = Boundary(log, WindowsJob, Map.empty)
    boundary.AfterLaunch <- fun _ -> fixture.AnchorMoved <- true
    match execute (configFor fixture boundary noAbort) with
    | QualificationLost [ Held _ ] ->
        Assert.Equal(1, (launches log).Length)
        // Genesis and the first active record; the resolved record was refused before it was written.
        Assert.Equal(2, Directory.GetFiles(Path.Combine(fixture.Management, BarrierDirectory), "*.record").Length)
        Assert.True(lockFree fixture)
    | other -> unexpected other)

// GH-164 unit 17: a boundary borrows a session only for the same qualification source and management directory, and a
// failure under the session fails the session's checks.
[<Fact>]
let ``formal boundary borrows a session only for its own source and directory`` () =
    let attempt (change: FormalDependencies -> FormalDependencies) (stale: bool) (sessionFails: bool) = withFixture normal (fun fixture ->
        let dependencies = fixture.Dependencies
        match FormalSession.Open(dependencies.Directory, dependencies.Qualification) with
        | Some session ->
            use _ = session
            let state = fixture.Initial
            let expected = if stale then { state with Hash = String.replicate 64 "b" } else state
            let next = { state with Sequence = state.Sequence + 1L; Hash = String.replicate 64 "d" }
            Assert.Equal(None, FormalBoundary(change dependencies, Some session).Execute { OperationId = "op-1"; Expected = expected; Next = next })
            Assert.Equal(Some state, fixture.Service.Read())
            // A refusal before the guard is borrowed blocks only the directory the boundary named.
            Assert.Equal(not sessionFails, session.Check())
        | None -> Assert.True(false, "session did not open"))
    attempt (fun d -> { d with Qualification = { new IQualificationSource with
                                                    member _.Record() = d.Qualification.Record()
                                                    member _.Trust() = d.Qualification.Trust()
                                                    member _.Observe() = d.Qualification.Observe() } }) false true
    attempt (fun d -> { d with Directory = Path.Combine(Path.GetDirectoryName(d.Directory), "other") }) false false
    attempt id true true

let private barrierOperation (generation: Guid) (head: ChainHead) (sequence: int64) (previous: string) : MeasurementHost.FileBarrierLedger.Operation =
    let genesis = recordHash { Sequence = 0L; PreviousHash = ""; Event = Genesis(Barrier, "host", "install") }
    { Generation = generation; Id = Guid.NewGuid()
      Expected = { InitialSequence = 0L; InitialHash = genesis; Sequence = head.Sequence; Hash = head.Hash; Pending = false }
      Record = { Sequence = sequence; PreviousHash = previous; Event = Active { Token = "t"; PlanId = plan; RunId = "formal-1"; Series = "cold"; Attempt = 0; Group = "pass-on"; Isolation = "windows-job" } } }

// GH-164 unit 17: the anchored chains accept one prepared operation at a time, from the current head, by the generation that
// owns the chain, and confirm only that operation. Any refusal blocks both chains and the management directory.
[<Fact>]
let ``host chains advance only the prepared operation of the owning generation`` () =
    let scenario (advanced: bool) (steps: HostChains -> ChainHead -> bool) = withFixture normal (fun fixture ->
        let dependencies = fixture.Dependencies
        match FormalSession.Open(dependencies.Directory, dependencies.Qualification) with
        | Some session ->
            use _ = session
            let registry = registryHead (Path.Combine(fixture.Management, RegistryDirectory)) "host" "install" |> Option.get
            let barrier = barrierHead (Path.Combine(fixture.Management, BarrierDirectory)) |> Option.get
            let chains = HostChains(FormalBoundary(dependencies, Some session), dependencies.Anchor, "host", "install", fixture.Initial, registry, barrier)
            Assert.True(chains.Bound())
            let accepted = steps chains barrier
            Assert.False(accepted)
            Assert.Equal(None, chains.Barrier.Read())
            Assert.Equal(not advanced, (fixture.Service.Read() = Some fixture.Initial))
            // The refusal blocks the management directory for the process, as a boundary failure does.
            Assert.False(session.Check())
            (session :> IDisposable).Dispose()
            Assert.True((FormalSession.Open(dependencies.Directory, dependencies.Qualification)).IsNone)
        | None -> Assert.True(false, "session did not open"))
    let first = Guid.NewGuid()
    // A second prepare while one is pending.
    scenario false (fun chains head ->
        let a = barrierOperation first head 1L head.Hash
        Assert.True(chains.Barrier.Prepare a)
        chains.Barrier.Prepare(barrierOperation first head 1L head.Hash))
    // A confirm of an operation that was not prepared.
    scenario false (fun chains head ->
        Assert.True(chains.Barrier.Prepare(barrierOperation first head 1L head.Hash))
        chains.Barrier.Confirm(barrierOperation first head 1L head.Hash))
    // A prepare from a stale head or a record that does not follow it.
    scenario false (fun chains head -> chains.Barrier.Prepare(barrierOperation first { head with Hash = String.replicate 64 "b" } 1L head.Hash))
    scenario false (fun chains head -> chains.Barrier.Prepare(barrierOperation first head 2L head.Hash))
    scenario false (fun chains head -> chains.Barrier.Prepare(barrierOperation first head 1L (String.replicate 64 "b")))
    // Another generation after the chain has an owner.
    scenario true (fun chains head ->
        let a = barrierOperation first head 1L head.Hash
        Assert.True(chains.Barrier.Prepare a)
        Assert.True(chains.Barrier.Confirm a)
        let after = { Sequence = 1L; Hash = recordHash a.Record }
        chains.Barrier.Prepare(barrierOperation (Guid.NewGuid()) after 2L after.Hash))

// GH-164 unit 17: a second run on a management directory whose session is open in this process does not start: the formal
// lock is held for the whole run.
[<Fact>]
let ``formal command refuses a concurrent start on the same management directory`` () = withFixture normal (fun fixture ->
    let dependencies = fixture.Dependencies
    match FormalSession.Open(dependencies.Directory, dependencies.Qualification) with
    | Some session ->
        use _ = session
        let log = Log()
        match execute (configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort) with
        | Refused "qualification" ->
            Assert.Empty(launches log)
            Assert.Empty(Directory.GetFileSystemEntries(fixture.Run))
            Assert.Equal(Some fixture.Initial, fixture.Service.Read())
        | other -> unexpected other
    | None -> Assert.True(false, "session did not open"))

let private secondRoot (fixture: Fixture) =
    let root = Path.Combine(Path.GetDirectoryName(fixture.Run), "run-2")
    Directory.CreateDirectory(root) |> ignore
    root

// GH-164 unit 17: after a completed run, a second run in the same process does not start. The registry's process generation
// closed with the first run and is not used again (remaining list item 11), so the registry refuses.
[<Fact>]
let ``formal command refuses an in-process restart after a completed run`` () = withFixture normal (fun fixture ->
    let log = Log()
    match execute (configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort) with
    | Ran _ ->
        let launched = (launches log).Length
        let root = secondRoot fixture
        match execute { configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort with RunRoot = root } with
        | Refused _ ->
            Assert.Equal(launched, (launches log).Length)
            Assert.Empty(Directory.GetFileSystemEntries(root))
            Assert.True(lockFree fixture)
        | other -> unexpected other
    | other -> unexpected other)

// Remaining list item 11: the generation files of a chain directory, without and with the closing suffix.
let private generationFiles (directory: string) (prefix: string) =
    let files = Directory.GetFiles(directory, prefix + "*") |> Array.map Path.GetFileName |> Array.sort
    files |> Array.filter (fun name -> not (name.EndsWith ".closed")), files |> Array.filter (fun name -> name.EndsWith ".closed")

// Remaining list item 11: a completed run closes the process generation of both stores. Each closing file names its
// generation and the head the anchor binds at the end of the run.
[<Fact>]
let ``formal command closes both store generations after a completed run`` () = withFixture normal (fun fixture ->
    let log = Log()
    match execute (configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort) with
    | Ran _ ->
        let registryDirectory = Path.Combine(fixture.Management, RegistryDirectory)
        let barrierDirectory = Path.Combine(fixture.Management, BarrierDirectory)
        for directory, prefix, kind in [ registryDirectory, ".registry-generation-", "registry"; barrierDirectory, ".barrier-generation-", "barrier" ] do
            let markers, closed = generationFiles directory prefix
            Assert.Equal<string array>([| for marker in markers -> marker + ".closed" |], closed)
            Assert.Equal(1, closed.Length)
            let head =
                if kind = "registry" then (registryHead directory "host" "install").Value
                else (barrierHead directory).Value
            let generation = markers[0].Substring(prefix.Length)
            Assert.Equal(sprintf "gh164-generation-closed-v1 %s %s %d %s\n" kind generation head.Sequence head.Hash, File.ReadAllText(Path.Combine(directory, closed[0])))
    | other -> unexpected other)

// Remaining list item 11: after a closed run, a later process starts a new run on the same chains, but not the same run
// again: the registry refuses a second root for the same plan and run. The later process is simulated by giving the closed
// registry generation files another generation ID, in their names and in the closing file, because the registry's
// generation is per process.
[<Fact>]
let ``a later process starts a new run after a closed run but not the same run`` () = withFixture normal (fun fixture ->
    let log = Log()
    match execute (configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort) with
    | Ran _ ->
        let registryDirectory = Path.Combine(fixture.Management, RegistryDirectory)
        let markers, _ = generationFiles registryDirectory ".registry-generation-"
        let renamed = Guid.NewGuid().ToString("N")
        let previous = ".registry-generation-" + renamed
        let closing = File.ReadAllText(Path.Combine(registryDirectory, markers[0] + ".closed"))
        File.Move(Path.Combine(registryDirectory, markers[0]), Path.Combine(registryDirectory, previous))
        File.Delete(Path.Combine(registryDirectory, markers[0] + ".closed"))
        File.WriteAllText(Path.Combine(registryDirectory, previous + ".closed"), closing.Replace(markers[0].Substring(".registry-generation-".Length), renamed))
        let launched = (launches log).Length
        let again = secondRoot fixture
        match execute { configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort with RunRoot = again } with
        | Refused "registry" ->
            Assert.Equal(launched, (launches log).Length)
            Assert.Empty(Directory.GetFileSystemEntries(again))
        | other -> unexpected other
        // The refused registration wrote no generation file.
        Assert.Equal<string array>([| previous |], fst (generationFiles registryDirectory ".registry-generation-"))
        let other = Path.Combine(Path.GetDirectoryName(fixture.Run), "run-3")
        Directory.CreateDirectory(other) |> ignore
        let config = configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort
        match execute { config with RunRoot = other; Request = { config.Request with RunId = "formal-2" } } with
        | Ran results ->
            Assert.NotEmpty(results)
            Assert.True((launches log).Length > launched)
        | other -> unexpected other
    | other -> unexpected other)

// Remaining list item 11: a store that cannot close its generation ends the run as Unclosed and blocks the management
// directory for the process. Here a stray file appears in the registry directory while the children run, so the registry's
// closing read refuses; its generation stays open and fences later processes.
[<Fact>]
let ``formal command reports an unclosed generation and blocks the directory`` () = withFixture normal (fun fixture ->
    let log = Log()
    let boundary = Boundary(log, WindowsJob, Map.empty)
    let registryDirectory = Path.Combine(fixture.Management, RegistryDirectory)
    boundary.AfterLaunch <- fun _ ->
        let markers, _ = generationFiles registryDirectory ".registry-generation-"
        for marker in markers do
            let stray = Path.Combine(registryDirectory, marker + ".closed")
            if not (File.Exists stray) then File.WriteAllText(stray, "stray")
    match execute (configFor fixture boundary noAbort) with
    | Unclosed results ->
        Assert.NotEmpty(results)
        Assert.Empty(snd (generationFiles (Path.Combine(fixture.Management, BarrierDirectory)) ".barrier-generation-"))
        let root = secondRoot fixture
        let config = configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort
        match execute { config with RunRoot = root; Request = { config.Request with RunId = "formal-2" } } with
        | Refused "qualification" -> Assert.Empty(Directory.GetFileSystemEntries(root))
        | other -> unexpected other
    | other -> unexpected other)

// GH-164 unit 17: a run that lost its qualification blocks the management directory for the process, so a retry does not
// start even after the host qualifies again. This does not depend on the stores' generation marks.
[<Fact>]
let ``formal command refuses an in-process restart after a lost run`` () = withFixture normal (fun fixture ->
    let log = Log()
    let boundary = Boundary(log, WindowsJob, Map.empty)
    boundary.AfterLaunch <- fun _ -> if fixture.FailFrom = Int32.MaxValue then fixture.FailFrom <- fixture.Reads + 1
    match execute (configFor fixture boundary noAbort) with
    | QualificationLost _ ->
        fixture.FailFrom <- Int32.MaxValue
        let root = secondRoot fixture
        match execute { configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort with RunRoot = root } with
        | Refused "qualification" ->
            Assert.Equal(1, (launches log).Length)
            Assert.Empty(Directory.GetFileSystemEntries(root))
        | other -> unexpected other
    | other -> unexpected other)

// GH-164 remaining item 9: run.json records the verified registration, so a registration of another plan or run, one
// without the form run.json needs, or a host clock whose start run.json cannot hold after the comment, is refused before
// the run root is registered.
[<Fact>]
let ``formal command refuses a registration run.json cannot record before registering the run root`` () =
    let changes: (string * (Config -> Config)) list =
        [ "default", (fun c -> { c with Authenticate = (defaultConfig c.RunRoot c.Request).Authenticate })
          "blob hash", (fun c -> { c with Authenticate = fun () -> Some { registration with BlobSha256 = String('b', 64) } })
          "blob url", (fun c -> { c with Authenticate = fun () -> Some { registration with BlobUrl = "https://example.com/plan.json" } })
          "comment url", (fun c -> { c with Authenticate = fun () -> Some { registration with CommentUrl = "https://github.com/gze1206/morph-ui/pull/1" } })
          "comment time", (fun c -> { c with Authenticate = fun () -> Some { registration with CommentCreatedUtc = DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Local) } })
          "null", (fun c -> { c with Authenticate = fun () -> Some Unchecked.defaultof<MeasurementHost.FormalRunRecord.Registration> })
          "null source", (fun c -> { c with Authenticate = Unchecked.defaultof<unit -> MeasurementHost.FormalRunRecord.Registration option> })
          "clock before comment", (fun c -> { c with Clock = fun () -> registration.CommentCreatedUtc.AddMilliseconds -1.0 })
          "clock at comment", (fun c -> { c with Clock = fun () -> registration.CommentCreatedUtc })
          "local clock", (fun c -> { c with Clock = fun () -> DateTime(2026, 12, 27, 1, 2, 3, DateTimeKind.Local) })
          "clock throws", (fun c -> { c with Clock = fun () -> failwith "clock" }) ]
    for name, change in changes do
        withFixture normal (fun fixture ->
            let log = Log()
            let before = fixture.Service.Read()
            match execute (change (configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort)) with
            | Refused "input" ->
                Assert.Empty(launches log)
                Assert.Empty(Directory.GetFileSystemEntries(fixture.Run))
                Assert.Equal(1, Directory.GetFiles(Path.Combine(fixture.Management, RegistryDirectory), "*.record").Length)
                Assert.Equal(before, fixture.Service.Read())
                Assert.Equal(0, fixture.Reads)
            | other -> Assert.True(false, "unexpected result: " + name + ": " + (let text = sprintf "%A" other in if text.Length > 300 then text.Substring(0, 300) else text)))

// Item 192, decision 4: a new run authenticates the plan registration before the run root is registered. A registration
// source that refuses or throws, or a registration run.json cannot record for this plan, is refused as input, and nothing
// is registered or written.
[<Fact>]
let ``formal command authenticates the registration before registering the run root`` () =
    let sources: (string * (unit -> MeasurementHost.FormalRunRecord.Registration option)) list =
        [ "refused", (fun () -> None)
          "throws", (fun () -> raise (Net.Http.HttpRequestException "offline"))
          "other plan", (fun () -> Some { registration with BlobSha256 = String('b', 64) })
          "after start", (fun () -> Some { registration with CommentCreatedUtc = clock().AddDays 1.0 }) ]
    for name, source in sources do
        withFixture normal (fun fixture ->
            let log = Log()
            let before = fixture.Service.Read()
            let calls = ref 0
            let config = { configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort with Authenticate = fun () -> calls.Value <- calls.Value + 1; source () }
            match execute config with
            | Refused "input" ->
                Assert.Equal((name, 1), (name, calls.Value))
                Assert.Empty(launches log)
                Assert.Empty(Directory.GetFileSystemEntries(fixture.Run))
                Assert.Equal(1, Directory.GetFiles(Path.Combine(fixture.Management, RegistryDirectory), "*.record").Length)
                Assert.Equal(before, fixture.Service.Read())
                Assert.Equal(0, fixture.Reads)
            | other -> Assert.True(false, "unexpected result: " + name + ": " + (let text = sprintf "%A" other in if text.Length > 300 then text.Substring(0, 300) else text)))

// Decision 4: run.json holds only the authenticated registration, authenticated once for the new run.
[<Fact>]
let ``formal command records the authenticated registration in run.json`` () = withFixture normal (fun fixture ->
    let log = Log()
    let authenticated = { registration with CommentUrl = "https://github.com/gze1206/morph-ui/pull/1#issuecomment-3"; CommentCreatedUtc = DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc) }
    let calls = ref 0
    let config = { configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort with Authenticate = fun () -> calls.Value <- calls.Value + 1; Some authenticated }
    match execute config with
    | Ran _ ->
        let recorded = MeasurementHost.FormalRunRecord.parse (File.ReadAllBytes(Path.Combine(fixture.Run, MeasurementHost.FormalRunRecord.FileName)))
        Assert.Equal(Some authenticated, recorded |> Option.map (fun r -> r.Registration))
        Assert.Equal(1, calls.Value)
    | other -> unexpected other)

// GH-164 remaining item 9 (platform proposal: a new run publishes run.json durably before its first start marker): the
// run root holds run.json, with the start truncated to milliseconds, before the first child starts.
[<Fact>]
let ``formal command publishes run.json before the first attempt`` () = withFixture normal (fun fixture ->
    let log = Log()
    let boundary = Boundary(log, WindowsJob, Map.empty)
    let seen = ResizeArray<string list>()
    boundary.AfterLaunch <- fun _ -> seen.Add(Directory.GetFileSystemEntries(fixture.Run) |> Array.map Path.GetFileName |> Array.sort |> List.ofArray)
    match execute (configFor fixture boundary noAbort) with
    | Ran _ ->
        let path = Path.Combine(fixture.Run, MeasurementHost.FormalRunRecord.FileName)
        Assert.True(File.Exists path, "run.json was not published")
        let expected: MeasurementHost.FormalRunRecord.RunRecord =
            { PlanId = plan; RunId = "formal-1"; StartedUtc = DateTime(2026, 12, 27, 1, 2, 3, 456, DateTimeKind.Utc); Registration = registration }
        Assert.True(MeasurementHost.FormalRunRecord.bytes expected = Some(File.ReadAllBytes path), "run.json does not hold the run record")
        Assert.Equal(Some expected, MeasurementHost.FormalRunRecord.parse (File.ReadAllBytes path))
        Assert.NotEmpty(seen)
        Assert.All(seen, fun names -> Assert.Contains(MeasurementHost.FormalRunRecord.FileName, names))
        Assert.Equal<string list>([ "cold"; "run.json"; "warm" ], seen[0])
    | other -> unexpected other)

// GH-164 remaining item 9: when run.json is not published durably after the registration (an uncertain or failed
// publication, a failing publisher, or a clock that passed the check before registration and then gives a start run.json
// cannot hold), no child starts, nothing else is written to the run root, and the management directory is blocked for the
// process.
[<Fact>]
let ``formal command blocks the directory when run.json is not published`` () =
    let durable = MeasurementHost.FilePublication.Publish
    // The clock gives the test start at the check before registration and the later value afterwards.
    let later (value: unit -> DateTime) =
        let calls = ref 0
        fun () ->
            calls.Value <- calls.Value + 1
            if calls.Value = 1 then clock () else value ()
    let cases: (string * (string -> string -> byte array -> Publication) * (unit -> unit -> DateTime)) list =
        [ "uncertain", (fun d n b -> durable d n b |> ignore; Uncertain), (fun () -> clock)
          "failed", (fun _ _ _ -> Failed), (fun () -> clock)
          "throws", (fun _ _ _ -> failwith "publication"), (fun () -> clock)
          "clock back to comment", durable, (fun () -> later (fun () -> registration.CommentCreatedUtc))
          "local clock later", durable, (fun () -> later (fun () -> DateTime(2026, 12, 27, 1, 2, 3, DateTimeKind.Local)))
          "clock throws later", durable, (fun () -> later (fun () -> failwith "clock")) ]
    for name, publish, time in cases do
        withFixture normal (fun fixture ->
            let log = Log()
            let config = { configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort with Clock = time () }
            match (try executeWith publish config with e -> failwithf "unexpected exception: %s: %s" name e.Message) with
            | Refused "run" ->
                Assert.Empty(launches log)
                let names = Directory.GetFileSystemEntries(fixture.Run) |> Array.map Path.GetFileName
                Assert.True(names |> Array.forall (fun n -> n = MeasurementHost.FormalRunRecord.FileName), sprintf "%s: the run root holds %A" name names)
                Assert.Equal(2, Directory.GetFiles(Path.Combine(fixture.Management, RegistryDirectory), "*.record").Length)
                Assert.True(lockFree fixture)
                match execute { configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort with RunRoot = secondRoot fixture } with
                | Refused "qualification" -> Assert.Empty(launches log)
                | other -> Assert.True(false, "unexpected restart: " + name + ": " + (sprintf "%A" other))
            | other -> Assert.True(false, "unexpected result: " + name + ": " + (let text = sprintf "%A" other in if text.Length > 300 then text.Substring(0, 300) else text)))

// GH-164 remaining item 9: run.json is a publication, so the in-run re-judgement comes first. A qualification lost when the
// registration ends publishes no run.json.
[<Fact>]
let ``formal command publishes no run.json after the qualification is lost`` () = withFixture normal (fun fixture ->
    let log = Log()
    let lease (_: string) = Some { new IDisposable with member _.Dispose() = fixture.FailFrom <- fixture.Reads }
    match execute { configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort with Protection = lease } with
    | Refused "run" ->
        Assert.Empty(launches log)
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Run))
    | other -> unexpected other)

// GH-164 unit 17: the home directory and the user name are the host-specific inputs of the privacy scan, so a run without
// them does not start.
[<Fact>]
let ``formal command refuses a run without the home directory or the user name`` () = withFixture normal (fun fixture ->
    let log = Log()
    let config = configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort
    for home, user in [ "", "alice"; " C:\\Users\\alice", "alice"; "C:\\Users\\alice", ""; "C:\\Users\\alice", null ] do
        match execute { config with Home = home; User = user } with
        | Refused "input" -> ()
        | other -> unexpected other
    Assert.Equal(0, fixture.Reads)
    Assert.Empty(launches log)
    Assert.True(lockFree fixture))

// GH-164 unit 17: an exception inside an attempt ends the run as a lost qualification and blocks the management directory,
// instead of escaping the command.
[<Fact>]
let ``formal command fails closed on an exception inside an attempt`` () = withFixture normal (fun fixture ->
    let log = Log()
    let boundary = Boundary(log, WindowsJob, Map.empty)
    // No publication target: building the evidence after the children ran throws.
    let config = { configFor fixture boundary noAbort with Target = Unchecked.defaultof<MeasurementHost.FormalPublication.Target> }
    match (try Ok(execute config) with e -> Error e.Message) with
    | Ok(QualificationLost _) ->
        Assert.True(lockFree fixture)
        let dependencies = fixture.Dependencies
        Assert.True((FormalSession.Open(dependencies.Directory, dependencies.Qualification)).IsNone)
    | other -> unexpected other)

// Remaining list item 10: a run the first call left open, seen by a later process. The first call runs one attempt with a
// series maximum of one, so the series decision defers; the resume raises the maximum to two, which stands in for an attempt
// the first process could not start. The later process is simulated as in the closed-generation test above: the closed
// registry generation files get another generation ID.
let private openRun (fixture: Fixture) (log: Log) =
    match execute (configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort) with
    | Ran [ Recorded _ ] ->
        let registryDirectory = Path.Combine(fixture.Management, RegistryDirectory)
        let markers, _ = generationFiles registryDirectory ".registry-generation-"
        let renamed = Guid.NewGuid().ToString("N")
        let previous = ".registry-generation-" + renamed
        let closing = File.ReadAllText(Path.Combine(registryDirectory, markers[0] + ".closed"))
        File.Move(Path.Combine(registryDirectory, markers[0]), Path.Combine(registryDirectory, previous))
        File.Delete(Path.Combine(registryDirectory, markers[0] + ".closed"))
        File.WriteAllText(Path.Combine(registryDirectory, previous + ".closed"), closing.Replace(markers[0].Substring(".registry-generation-".Length), renamed))
        { configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort with Series = { Target = 1; Maximum = 2; Limit = 1 } }
    | other -> unexpected other; Unchecked.defaultof<Config>

// The files of a run root, relative to it, for comparing a refused resume with the run root before it.
let private runFiles (root: string) =
    Directory.GetFiles(root, "*", SearchOption.AllDirectories) |> Array.map (fun path -> Path.GetRelativePath(root, path), File.ReadAllBytes path) |> Array.sortBy fst

// Remaining list item 10: a later process resumes a registered run from its next attempt. It registers nothing, keeps
// run.json, runs attempt 1 through the same components and closes both store generations.
[<Fact>]
let ``formal command resumes a registered open run from its next attempt`` () = withFixture normal (fun fixture ->
    let log = Log()
    let config = openRun fixture log
    let runJson = File.ReadAllBytes(Path.Combine(fixture.Run, MeasurementHost.FormalRunRecord.FileName))
    let launched = (launches log).Length
    match resume config with
    | Ran [ Recorded _ ] ->
        Assert.Equal(launched + 3, (launches log).Length)
        for suffix in [ ".start.json"; ".samples.json"; ".evidence.json" ] do
            Assert.True(File.Exists(Path.Combine(fixture.Run, "cold", "1" + suffix)), sprintf "missing 1%s" suffix)
        Assert.Equal<byte>(runJson, File.ReadAllBytes(Path.Combine(fixture.Run, MeasurementHost.FormalRunRecord.FileName)))
        Assert.Equal(2, Directory.GetFiles(Path.Combine(fixture.Management, RegistryDirectory), "*.record").Length)
        Assert.Equal(2, (snd (generationFiles (Path.Combine(fixture.Management, BarrierDirectory)) ".barrier-generation-")).Length)
        Assert.True(lockFree fixture)
        // The series is deferred now, so a further resume starts nothing. It gets past the registry in this process because
        // openRun gave the first call's registry generation another ID and resume writes no registry record, so the refusal
        // is the series decision's.
        match resume config with
        | Refused "resume" -> Assert.Equal(launched + 3, (launches log).Length)
        | other -> unexpected other
    | other -> unexpected other)

// Item 192, decision 4 (runner proposal: a resume checks the registration again): a resume authenticates the registration
// again before it opens the session, and continues only when run.json holds exactly the authenticated registration. A
// refused or throwing source is refused as input; another registration than run.json's is refused as a resume. Nothing is
// launched or written.
[<Fact>]
let ``formal command resume authenticates the registration again`` () =
    let sources: (string * (unit -> MeasurementHost.FormalRunRecord.Registration option) * string) list =
        [ "refused", (fun () -> None), "input"
          "throws", (fun () -> raise (Net.Http.HttpRequestException "offline")), "input"
          "other comment", (fun () -> Some { registration with CommentUrl = "https://github.com/gze1206/morph-ui/pull/1#issuecomment-3" }), "resume"
          "other time", (fun () -> Some { registration with CommentCreatedUtc = registration.CommentCreatedUtc.AddSeconds 1.0 }), "resume" ]
    for name, source, refusal in sources do
        withFixture normal (fun fixture ->
            let log = Log()
            let config = openRun fixture log
            let files = runFiles fixture.Run
            let launched = (launches log).Length
            let calls = ref 0
            match resume { config with Authenticate = fun () -> calls.Value <- calls.Value + 1; source () } with
            | Refused reason when reason = refusal ->
                Assert.Equal((name, 1), (name, calls.Value))
                Assert.Equal(launched, (launches log).Length)
                Assert.True((runFiles fixture.Run = files), name + ": the run root changed")
                Assert.True(lockFree fixture)
            | other -> Assert.True(false, "unexpected result: " + name + ": " + (let text = sprintf "%A" other in if text.Length > 300 then text.Substring(0, 300) else text)))
    // The authenticated registration resumes, authenticated once.
    withFixture normal (fun fixture ->
        let log = Log()
        let config = openRun fixture log
        let calls = ref 0
        match resume { config with Authenticate = fun () -> calls.Value <- calls.Value + 1; Some registration } with
        | Ran [ Recorded _ ] -> Assert.Equal(1, calls.Value)
        | other -> unexpected other)

// Remaining list item 10: resume has the opt-in, input, session, anchor and barrier checks of execute, and the default
// configuration refuses.
[<Fact>]
let ``formal command resume refuses without the variable, with bad input or by default`` () = withFixture normal (fun fixture ->
    let log = Log()
    let config = configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort
    match resume { config with Lookup = fun _ -> null } with
    | Disabled -> ()
    | other -> unexpected other
    for change in [ (fun (c: Config) -> { c with Home = "" }); (fun c -> { c with Request = { c.Request with Attempt = 1 } }); (fun c -> { c with RunRoot = "run" })
                    (fun c -> { c with Series = { Target = 0; Maximum = 1; Limit = 1 } })
                    // Only the run directory store refuses this run ID. execute also refuses it through run.json, which resume
                    // does not write, so only resume tells the store check apart.
                    (fun c -> { c with Request = { c.Request with RunId = "formal-a:b" } }) ] do
        match resume (change config) with
        | Refused "input" -> ()
        | other -> unexpected other
    Assert.Equal(0, fixture.Reads)
    match resume { defaultConfig fixture.Run config.Request with Lookup = config.Lookup } with
    | Refused _ -> ()
    | other -> unexpected other
    Assert.Empty(launches log)
    Assert.True(lockFree fixture))

// Remaining list item 10: an unresolved barrier refuses a resume as it refuses a new run.
[<Fact>]
let ``formal command resume starts no child while the barrier is unresolved`` () = withFixture { normal with BarrierActive = true } (fun fixture ->
    let log = Log()
    match resume (configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort) with
    | Refused "barrier" -> Assert.Empty(launches log)
    | other -> unexpected other)

// Remaining list item 10: only a root the registry holds for the same plan, run and path is resumed, and only while the
// contents protection is held for reading it.
[<Fact>]
let ``formal command resume refuses a root the registry does not hold`` () = withFixture normal (fun fixture ->
    let log = Log()
    let config = openRun fixture log
    let launched = (launches log).Length
    let before = fixture.Service.Read()
    let other = secondRoot fixture
    for name, changed in [ "root", { config with RunRoot = other }; "run", { config with Request = { config.Request with RunId = "formal-2" } }
                           "protection", { config with Protection = fun _ -> None } ] do
        match resume changed with
        | Refused "registry" -> ()
        | result -> Assert.True(false, "unexpected result: " + name + ": " + (let text = sprintf "%A" result in if text.Length > 300 then text.Substring(0, 300) else text))
    Assert.Equal(launched, (launches log).Length)
    Assert.Equal(before, fixture.Service.Read())
    Assert.True(lockFree fixture))

// Remaining list item 10: a qualification lost while the run root is read back refuses before any child.
[<Fact>]
let ``formal command resume refuses when the qualification is lost while reading the run root`` () = withFixture normal (fun fixture ->
    let log = Log()
    let config = openRun fixture log
    let launched = (launches log).Length
    let lease (_: string) = Some { new IDisposable with member _.Dispose() = fixture.FailFrom <- fixture.Reads }
    match resume { config with Protection = lease } with
    | Refused "qualification" -> Assert.Equal(launched, (launches log).Length)
    | other -> unexpected other)

// Remaining list item 10: a run that is complete or deferred, stopped, or aborted by the operator, or whose abort cannot be
// ruled out, is refused before any child, and its run root is not changed.
[<Fact>]
let ``formal command resume refuses an ended run`` () = withFixture normal (fun fixture ->
    let log = Log()
    let config = openRun fixture log
    let launched = (launches log).Length
    let files = runFiles fixture.Run
    let aborted = MeasurementHost.FormalRunTests.OperatorFlag()
    aborted.Aborted <- true
    let throwing = { new IOperatorStops with member _.Aborted _ = failwith "source" }
    for name, changed in [ "deferred", { config with Series = { Target = 1; Maximum = 1; Limit = 1 } }; "operator abort", { config with Operator = aborted }
                           "abort unknown", { config with Operator = throwing } ] do
        match resume changed with
        | Refused "resume" -> ()
        | result -> Assert.True(false, "unexpected result: " + name + ": " + (let text = sprintf "%A" result in if text.Length > 300 then text.Substring(0, 300) else text))
    let stopped = Path.Combine(fixture.Run, "run.stopped.json")
    File.WriteAllBytes(stopped, stopBytes plan "formal-1" FixedInputChanged (DateTimeOffset(2026, 12, 27, 2, 0, 0, TimeSpan.Zero)))
    match resume config with
    | Refused "resume" -> ()
    | other -> unexpected other
    // An operator abort record (v2) as run.stopped.json is not a stop record the run root may hold, so it refuses too.
    match MeasurementHost.OperatorAbort.serialize MeasurementHost.OperatorAbortTests.abortRecord with
    | Ok bytes -> File.WriteAllBytes(stopped, bytes)
    | Error e -> failwithf "abort record not serialized: %A" e
    match resume config with
    | Refused "resume" -> ()
    | other -> unexpected other
    File.Delete stopped
    Assert.Equal(launched, (launches log).Length)
    Assert.Equal<(string * byte array) array>(files, runFiles fixture.Run)
    Assert.True(lockFree fixture))

// Remaining list item 10: the run root must hold exactly the attempts the anchored barrier chain recorded as launched. Here
// the files of attempt 0 are removed, so the run root alone would let attempt 0 run again under the same number.
[<Fact>]
let ``formal command resume refuses a run root that lost an anchored attempt`` () = withFixture normal (fun fixture ->
    let log = Log()
    let config = openRun fixture log
    let launched = (launches log).Length
    let saved = runFiles fixture.Run
    for file in Directory.GetFiles(Path.Combine(fixture.Run, "cold")) do File.Delete file
    match resume config with
    | Refused "resume" -> Assert.Equal(launched, (launches log).Length)
    | other -> unexpected other
    for relative, bytes in saved do File.WriteAllBytes(Path.Combine(fixture.Run, relative), bytes)
    match resume config with
    | Ran [ Recorded _ ] -> ()
    | other -> unexpected other)

// Remaining list item 10: the other direction of the same check. A complete attempt the barrier never recorded as launched
// is added to the run root: its marker, samples and evidence are canonical, because they come from attempt 1 of the same
// plan and run in another fixture, and evidence carries no signature. With a series that would start another attempt, only
// the comparison with the anchored attempts refuses it.
[<Fact>]
let ``formal command resume refuses a run root with an attempt the barrier did not record`` () =
    let mutable extra: (string * byte array) array = [||]
    withFixture normal (fun fixture ->
        let log = Log()
        match resume (openRun fixture log) with
        | Ran [ Recorded _ ] -> extra <- Directory.GetFiles(Path.Combine(fixture.Run, "cold"), "1.*") |> Array.map (fun path -> Path.GetFileName path, File.ReadAllBytes path)
        | other -> unexpected other)
    if OperatingSystem.IsWindows() then Assert.Equal(3, extra.Length)
    withFixture normal (fun fixture ->
        let log = Log()
        let config = { openRun fixture log with Series = { Target = 3; Maximum = 3; Limit = 1 } }
        let launched = (launches log).Length
        for name, bytes in extra do File.WriteAllBytes(Path.Combine(fixture.Run, "cold", name), bytes)
        match resume config with
        | Refused "resume" -> Assert.Equal(launched, (launches log).Length)
        | other -> unexpected other)

// Remaining list item 10: run directory files are read up to their bound from one open stream; one byte more, a directory
// or a missing file is refused.
[<Fact>]
let ``run root files are read up to their bound`` () =
    let directory = Path.Combine(Path.GetTempPath(), "morph-bounded-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(directory) |> ignore
    try
        let file = Path.Combine(directory, "file")
        File.WriteAllBytes(file, Array.create 8 7uy)
        Assert.Equal<byte>(Array.create 8 7uy, readBounded 8 file)
        File.WriteAllBytes(file, [||])
        Assert.Empty(readBounded 8 file)
        File.WriteAllBytes(file, Array.create 9 7uy)
        Assert.ThrowsAny<exn>(fun () -> readBounded 8 file |> ignore) |> ignore
        Assert.ThrowsAny<exn>(fun () -> readBounded 8 directory |> ignore) |> ignore
        Assert.ThrowsAny<exn>(fun () -> readBounded 8 (Path.Combine(directory, "missing")) |> ignore) |> ignore
    finally Directory.Delete(directory, true)

// Remaining list item 10: a resume in the process that ran the first call is refused at the registry, because that
// process's registry generation already holds the run root; no child starts.
[<Fact>]
let ``formal command resume in the same process is refused at the registry`` () = withFixture normal (fun fixture ->
    let log = Log()
    let config = configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort
    match execute config with
    | Ran [ Recorded _ ] ->
        let launched = (launches log).Length
        match resume { config with Series = { Target = 1; Maximum = 2; Limit = 1 } } with
        | Refused "registry" -> Assert.Equal(launched, (launches log).Length)
        | other -> unexpected other
    | other -> unexpected other)

// Remaining list item 10: evidence whose publication is uncertain may have reached the run root, so the run does not close
// the store generations: it ends as Unclosed and blocks the management directory. A resume in this process is refused at
// the session. A later process cannot be simulated here, because the block is kept per directory identity for the life of
// the process; it meets the open generations, which the remaining list item 11 tests show fence later processes.
[<Fact>]
let ``formal command leaves the generations open when the evidence publication is uncertain`` () = withFixture normal (fun fixture ->
    let log = Log()
    let durable = MeasurementHost.FilePublication.Publish
    let publish directory (name: string) bytes =
        let result = durable directory name bytes
        if name.EndsWith(".evidence.json", StringComparison.Ordinal) then Uncertain else result
    match executeWith publish (configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort) with
    | Unclosed [ ResultUnpublished _ ] ->
        Assert.True(File.Exists(Path.Combine(fixture.Run, "cold", "0.evidence.json")), "the evidence was not written")
        for directory in [ RegistryDirectory; BarrierDirectory ] do
            Assert.Empty(Directory.GetFiles(Path.Combine(fixture.Management, directory), "*.closed"))
        Assert.True(lockFree fixture)
        let dependencies = fixture.Dependencies
        Assert.True((FormalSession.Open(dependencies.Directory, dependencies.Qualification)).IsNone)
        let launched = (launches log).Length
        match resume { configFor fixture (Boundary(log, WindowsJob, Map.empty)) noAbort with Series = { Target = 1; Maximum = 2; Limit = 1 } } with
        | Refused "qualification" -> Assert.Equal(launched, (launches log).Length)
        | other -> unexpected other
    | other -> unexpected other)

// Remaining list item 10: the run root may hold only run.json for the same plan, run and registration, the two cache
// directories with start markers, samples and evidence numbered from 0 without gaps in the resumed series, and an optional
// stop record. Anything else, an unfinished or changed attempt, or files in the other series refuses before any child.
[<Fact>]
let ``formal command resume refuses a run root it cannot read back`` () = withFixture normal (fun fixture ->
    let log = Log()
    let config = openRun fixture log
    let launched = (launches log).Length
    let before = fixture.Service.Read()
    let path (relative: string) = Path.Combine(fixture.Run, relative)
    let cases: (string * (unit -> unit)) list =
        [ "pending file", (fun () -> File.WriteAllBytes(path ".pending-x", [| 1uy |]))
          "unknown root file", (fun () -> File.WriteAllBytes(path "notes.txt", [| 1uy |]))
          "unknown cache file", (fun () -> File.WriteAllBytes(path "cold\\0.notes.json", [| 1uy |]))
          "noncanonical number", (fun () -> File.Copy(path "cold\\0.start.json", path "cold\\00.start.json"))
          "directory in cache", (fun () -> Directory.CreateDirectory(path "cold\\1.start.json") |> ignore)
          "other series", (fun () -> File.Copy(path "cold\\0.start.json", path "warm\\0.start.json"))
          "gap", (fun () -> for suffix in [ ".start.json"; ".samples.json"; ".evidence.json" ] do File.Copy(path ("cold\\0" + suffix), path ("cold\\2" + suffix)))
          "marker only", (fun () -> File.Copy(path "cold\\0.start.json", path "cold\\1.start.json"))
          "no samples", (fun () -> File.Delete(path "cold\\0.samples.json"))
          "no evidence", (fun () -> File.Delete(path "cold\\0.evidence.json"))
          "changed evidence", (fun () -> File.WriteAllBytes(path "cold\\0.evidence.json", Array.append (File.ReadAllBytes(path "cold\\0.evidence.json")) [| 32uy |]))
          "changed marker", (fun () -> File.WriteAllText(path "cold\\0.start.json", File.ReadAllText(path "cold\\0.start.json").Replace("\"attempt\":0", "\"attempt\":1")))
          "no run.json", (fun () -> File.Delete(path "run.json"))
          "other registration", (fun () ->
              let record = (MeasurementHost.FormalRunRecord.parse (File.ReadAllBytes(path "run.json"))).Value
              File.WriteAllBytes(path "run.json", (MeasurementHost.FormalRunRecord.bytes { record with Registration = { record.Registration with CommentUrl = "https://github.com/gze1206/morph-ui/pull/1#issuecomment-3" } }).Value))
          "damaged stop record", (fun () -> File.WriteAllBytes(path "run.stopped.json", [| 123uy |]))
          // A junction in place of the series directory, to a copy of it outside the run root. mklink /J needs no privilege.
          "junction series", (fun () ->
              let target = Path.Combine(Path.GetDirectoryName(fixture.Run), "cold-elsewhere")
              if Directory.Exists target then Directory.Delete(target, true)
              Directory.CreateDirectory(target) |> ignore
              for file in Directory.GetFiles(path "cold") do File.Copy(file, Path.Combine(target, Path.GetFileName file))
              Directory.Delete(path "cold", true)
              let link = Diagnostics.Process.Start(Diagnostics.ProcessStartInfo("cmd.exe", sprintf "/d /c mklink /J \"%s\" \"%s\"" (path "cold") target, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true))
              link.WaitForExit()
              Assert.True(link.ExitCode = 0 && (File.GetAttributes(path "cold") &&& FileAttributes.ReparsePoint) = FileAttributes.ReparsePoint, "the junction was not made")) ]
    for name, damage in cases do
        let saved = runFiles fixture.Run
        damage ()
        match resume config with
        | Refused "resume" -> ()
        | result -> Assert.True(false, "unexpected result: " + name + ": " + (let text = sprintf "%A" result in if text.Length > 300 then text.Substring(0, 300) else text))
        // Restore the run root. A junction is removed without following it.
        if (File.GetAttributes(path "cold") &&& FileAttributes.ReparsePoint) = FileAttributes.ReparsePoint then
            Directory.Delete(path "cold")
            Directory.CreateDirectory(path "cold") |> ignore
        for directory in Directory.GetDirectories(fixture.Run, "*", SearchOption.AllDirectories) |> Array.sortDescending do
            if Path.GetFileName(Path.GetDirectoryName(directory)) = "cold" then Directory.Delete(directory)
        for file in Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories) do File.Delete file
        for relative, bytes in saved do File.WriteAllBytes(path relative, bytes)
    // Evidence that fails the public check for this host's user name refuses. The input check does not see the name,
    // because it is not in the plan, run, series, group or metric names; the evidence holds it as a JSON key.
    match resume { config with User = "schema" } with
    | Refused "resume" -> ()
    | other -> unexpected other
    Assert.Equal(launched, (launches log).Length)
    Assert.Equal(before, fixture.Service.Read())
    // The restored run root still resumes.
    match resume config with
    | Ran [ Recorded _ ] -> ()
    | other -> unexpected other)
