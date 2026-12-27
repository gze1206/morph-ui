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
type private Setup =
    { QualifyOther: bool; Evidence: string list option; BarrierActive: bool; AnchorSkew: bool }
let private normal = { QualifyOther = false; Evidence = None; BarrierActive = false; AnchorSkew = false }

type private Fixture(root: string, setup: Setup) =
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
    let observe () = observeWindows (if setup.QualifyOther then dirs["other"] else management) "service-1" "observer-1"
    let observed = observe () |> Option.get
    let hashOf (text: string) = SHA256.HashData(Text.Encoding.UTF8.GetBytes text) |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()
    let names = setup.Evidence |> Option.defaultValue (hostFlagEvidence |> List.collect snd)
    let evidence =
        names |> List.distinct |> List.sortWith (fun a b -> String.CompareOrdinal(a, b))
        |> List.map (fun name -> { Name = name; Passed = true; Hash = hashOf name; Run = "0f8fad5b-d9cb-469f-a165-70867728950e" })
    let record: HostEvidence =
        { ScopeVersion = HostScopeVersion; HostId = "host"; InstallId = "install"; OsBuild = observed.OsBuild; FileSystem = observed.FileSystem; Volume = observed.Volume
          Device = observed.Device; Runtime = observed.Runtime; ManagementPath = observed.ManagementPath; Acl = observed.Acl; ServiceVersion = "service-1"; ObserverVersion = "observer-1"
          SourceCommit = String.replicate 40 "a"; Build = observed.Build; Evidence = evidence; Verified = hostFlags evidence; KeyId = "approver" }
    let recordBytes = encodeHostEvidence record
    let recordSignature = sign approver recordBytes
    do
        let current = qualification.Read(contains) |> Option.get
        let registration: KeyRegistration = { RegisteredKeyId = "approver"; Role = "approver"; PublicKey = publicKeyHex approver; Sequence = current.Head.Sequence + 1L; PreviousHash = current.Head.Hash; KeyId = "root" }
        if not (qualification.Register(contains, registration, sign recovery (encodeKeyRegistration registration))) then failwith "approver registration"
        let approval = hostQualificationApproval record
        if not (qualification.Qualify(contains, approval, sign approver (encodeHostQualificationApproval approval))) then failwith "qualification"
    let keys: FormalKeys =
        { HostId = "host"; InstallId = "install"; RunnerKey = runner; RunnerKeyId = "runner"; RunnerProcess = "process-1"
          ServiceKey = service; ServiceKeyId = "service"; ObserverKey = observer; ObserverKeyId = "observer" }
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
                if this.Reads >= this.FailFrom then None else observe () }
    member this.Dependencies: FormalDependencies =
        { Directory = management; Qualification = this.Source; Anchor = ServiceAnchorStore(decisions)
          Prepare = preparedBy prepared keys; Completion = LocalCompletionPath(decisions, signer); Keys = keys }
    interface IDisposable with
        member _.Dispose() = for key in [ observer; service; runner; recovery; approver ] do key.Dispose()

let private withFixture (setup: Setup) (action: Fixture -> unit) =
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
let private protection (_: string) = Some { new IDisposable with member _.Dispose() = () }

let private configFor (fixture: Fixture) (boundary: IIsolationBoundary) (operator: IOperatorStops) : Config =
    { Lookup = enabledLookup; Dependencies = fixture.Dependencies; RunRoot = fixture.Run; Protection = protection
      Boundary = boundary; Operator = operator; After = MeasurementHost.FormalRunTests.AfterChecks()
      Target = MeasurementHost.FormalRunTests.target; Metrics = [ "frame-ms" ]; Home = "C:\\Users\\alice"; User = "alice"
      Series = { Target = 1; Maximum = 2; Limit = 1 }
      Request = { request with Attempt = 0 } }

let private noAbort = MeasurementHost.FormalRunTests.OperatorFlag()
let private unexpected (value: obj) = Assert.True(false, sprintf "unexpected result: %A" value)
let private lockFree (fixture: Fixture) =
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
          (fun key -> if key = "GITHUB_ACTIONS" then "true" else enabledLookup key) ]
    for lookup in lookups do
        Assert.Equal(Disabled, execute { config with Lookup = lookup })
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
    match execute (configFor fixture boundary noAbort) with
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

// GH-164 unit 17: the guard and the formal lock are held for the whole run, not only around each CAS.
[<Fact>]
let ``formal command holds the formal lock while children run`` () = withFixture normal (fun fixture ->
    let log = Log()
    let boundary = Boundary(log, WindowsJob, Map.empty)
    let held = ResizeArray<bool>()
    boundary.AfterLaunch <- fun _ -> held.Add(not (lockFree fixture))
    match execute (configFor fixture boundary noAbort) with
    | Ran _ ->
        Assert.Equal(6, held.Count)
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
