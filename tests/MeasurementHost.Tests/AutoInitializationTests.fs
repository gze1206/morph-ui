module MeasurementHost.AutoInitializationTests

open System
open System.IO
open System.Security.Cryptography
open System.Threading.Tasks
open Xunit
open MeasurementHost.AnchorRecord
open MeasurementHost.AnchorService
open MeasurementHost.ObserverDirectory
open MeasurementHost.KeyTrust
open MeasurementHost.ObserverSigner
open MeasurementHost.AnchorAudit
open MeasurementHost.AutoInitialization
open MeasurementHost.KeyTrustTests

// Unit 14 fixture: the real observer signer with the prepared, resolution and trust chains in local directories, the real
// anchor service over it, P-256 test keys generated per run and a Windows management directory for the guard and files.
type private InitFixture(root: string) =
    let observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let service = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let runner = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let recovery = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let installer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let virgin: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = virginAnchorHash "host" "install"; KeyId = "service" }
    let dirs = [ "log"; "prepared"; "resolutions"; "trust"; "copy"; "management" ] |> List.map (fun name -> name, Path.Combine(root, name)) |> Map.ofList
    do for d in dirs.Values do Directory.CreateDirectory(d) |> ignore
    let checkpoints = MemoryChainCheckpoints()
    let mutable now = 1_800_000_000_000L
    // The identity of the guard the proofs name; Ready sets it to the created guard.
    let mutable guardIdentity = guardIdentityText 1UL 0UL 1UL
    let prepared = PreparedLog(DirectoryLog(dirs["prepared"]), "host", "install", observer, "observer", runner, "runner")
    let trust = TrustChain(DirectoryLog(dirs["trust"]), "host", "install", observer, "observer", "root", recovery, (fun () -> now, now), checkpoints)
    let signer = Signer(DirectoryLog(dirs["log"]), virgin, observer, "observer", service, "service", prepared = prepared, trust = trust, chainCheckpoints = checkpoints, resolutions = DirectoryLog(dirs["resolutions"]))
    let binding = Binding(signer)
    let publisher dir name (bytes: byte array) = File.WriteAllBytes(Path.Combine(dir, name), bytes); MeasurementHost.FormalAttempt.Durable
    let copy = MeasurementHost.FileAnchorCopy.Store(dirs["copy"], signer.Head() |> Option.get, publisher)
    let decisions = DecisionService(GenerationService(binding :> IGenerationLog, copy), copy, copy, binding, virgin, service, "service")
    do
        if not (decisions.Start(1L)) then failwith "service start"
    member _.Signer = signer
    member _.Service = decisions
    /// Appends a service-signed applied decision for `request` straight to the signer, past the service.
    member _.AppendDirect(request: CasRequest) =
        let head = signer.Head() |> Option.get
        let text (state: AnchorState) = Convert.ToBase64String(encodeAnchorState state)
        let record: Record = { HostId = "host"; InstallId = "install"; OperationId = request.OperationId; KeyId = "service"; Expected = text request.Expected; Requested = text request.Next
                               Decision = "applied"; Sequence = head.Sequence + 1L; PreviousHash = head.Hash; ServiceGeneration = 1L }
        signer.Append(record, sign service (encode record))
    member _.Installer = installer
    member _.Virgin = virgin
    member _.Management = dirs["management"]
    member _.Dir(name: string) = dirs[name]
    member _.Checkpoints = checkpoints
    member _.Now with get () = now and set value = now <- value
    member _.Keys: AuditKeys =
        { Observer = observer; ObserverKeyId = "observer"; Service = service; ServiceKeyId = "service"; Runner = runner; RunnerKeyId = "runner"
          Root = recovery; RootKeyId = "root"; Revocation = null; RevocationKeyId = ""; RevocableKeys = Set.empty }
    member _.RegisterInstaller() =
        let ledger = signer.TrustLedger() |> Option.get
        let record: KeyRegistration = { RegisteredKeyId = "installer"; Role = "installer"; PublicKey = publicKeyHex installer; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = "root" }
        Assert.True(signer.RegisterKey(record, sign recovery (encodeKeyRegistration record)))
    member _.Reserve(token: string) =
        let ledger = signer.TrustLedger() |> Option.get
        let record: BootstrapReservation = { HostId = "host"; InstallId = "install"; Token = token; HistoryVersion = 3L; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = "installer" }
        signer.ReserveBootstrap(record, sign installer (encodeBootstrapReservation record))
    member _.GuardIdentity with get () = guardIdentity and set value = guardIdentity <- value
    member _.Proof(issuedAt: int64, lifetime: int64) : FirstStateProof * byte array =
        let proof = { ProofId = "proof-" + Guid.NewGuid().ToString("N"); HostId = "host"; InstallId = "install"; ReservationToken = "reservation"
                      Scopes = [ "C:\\morph"; "D:\\morph" ]; InspectionHash = String.replicate 64 "d"; GuardIdentity = guardIdentity; HistoryVersion = 3L
                      IssuedAt = issuedAt; ExpiresAt = issuedAt + lifetime; Nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes 32).ToLowerInvariant(); KeyId = "installer" }
        proof, sign installer (encodeFirstStateProof proof)
    /// The runner-signed prepared record of a CAS request, written to the prepared chain.
    member _.Prepare(request: CasRequest) =
        let text (state: AnchorState) = Convert.ToBase64String(encodeAnchorState state)
        let record: PreparedRequest = { HostId = "host"; InstallId = "install"; OperationId = request.OperationId; RequestHash = casRequestHash "host" "install" request.OperationId (text request.Expected) (text request.Next)
                                        RunnerProcess = "process-" + request.OperationId; KeyId = "runner" }
        (prepared.Prepare(record, sign runner (encodePreparedRequest record))).IsSome
    member this.Dependencies(token: string, guard: BootstrapGuard.Guard option) : Dependencies =
        { Directory = dirs["management"]; HostId = "host"; InstallId = "install"; RunnerToken = token
          History = SignerInstallHistory(signer); Anchor = ServiceAnchorStore(decisions); Prepare = this.Prepare; Guard = guard }
    /// Registration, reservation and a guard created in the management directory, as the installer leaves them.
    member this.Ready() =
        this.RegisterInstaller()
        Assert.True(this.Reserve "reservation")
        let guard = BootstrapGuard.Guard.Create(dirs["management"]) |> Option.get
        guardIdentity <- guard.IdentityText
        guard
    interface IDisposable with
        member _.Dispose() = for key in [ observer; service; runner; recovery; installer ] do key.Dispose()

let private withInit (action: InitFixture -> unit) =
    if OperatingSystem.IsWindows() then
        let root = Path.Combine(Path.GetTempPath(), "morph-init-" + Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory(root) |> ignore
        try
            use fixture = new InitFixture(root)
            action fixture
        finally Directory.Delete(root, true)

let private guardPath (fixture: InitFixture) = Path.Combine(fixture.Management, BootstrapGuard.FileName)
let private isRestore = function RestoreRequired _ -> true | _ -> false
let private release = function Initialized lock -> lock.Dispose() | _ -> ()
// Releases a lock a mutated run may have taken, so the assertion reports the outcome rather than a held file.
let private settled outcome = release outcome; outcome

// GH-164 unit 14: one run over the real signer, service and trust chain activates the two genesis heads.
[<Fact>]
let ``automatic initialization activates the genesis heads and removes the guard`` () = withInit (fun fixture ->
    use guard = fixture.Ready()
    let proof, signature = fixture.Proof(fixture.Now - 1000L, ProofLifetimeMilliseconds)
    let outcome = run (fixture.Dependencies("runner-a", Some guard)) proof signature NoFault
    use _held = { new IDisposable with member _.Dispose() = release outcome }
    Assert.True((match outcome with Initialized _ -> true | _ -> false), sprintf "unexpected result: %A" outcome)
    let active = activeValue fixture.Virgin
    Assert.Equal(Some active, fixture.Service.Read())
    Assert.False(File.Exists(guardPath fixture))
    let ledger, anchor = fixture.Signer.Bootstrap() |> Option.get
    Assert.Equal(active, anchor)
    Assert.Equal(Some active.Hash, ledger.BootstrapCompleted)
    Assert.Equal(Some "runner-a", ledger.Consumption |> Option.map _.RunnerToken)
    // The genesis records on disk are the heads the anchor binds.
    let registry = File.ReadAllBytes(Path.Combine(fixture.Management, RegistryDirectory, genesisName))
    Assert.Equal<byte>(MeasurementHost.FileBarrierLedger.bytes { Sequence = 0L; PreviousHash = ""; Event = MeasurementHost.CleanupBarrier.Genesis(MeasurementHost.CleanupBarrier.Registry, "host", "install") }, registry)
    // A second run is not a first run.
    let again, againSignature = fixture.Proof(fixture.Now, ProofLifetimeMilliseconds)
    Assert.Equal(Refused "already-initialized", settled (run (fixture.Dependencies("runner-b", None)) again againSignature NoFault)))

// GH-164 unit 14 red: a partial creation followed by a restart requires restore, at every boundary after consumption.
[<Fact>]
let ``partial initialization requires restore after restart`` () =
    for fault in [ AfterConsume; AfterLock; AfterRegistry; AfterBarrier; AfterActivation; AfterGuardDisposition; AfterGuardClose; BeforeCompletion ] do
        withInit (fun fixture ->
            use guard = fixture.Ready()
            let proof, signature = fixture.Proof(fixture.Now - 1000L, ProofLifetimeMilliseconds)
            let first = settled (run (fixture.Dependencies("runner-a", Some guard)) proof signature fault)
            Assert.True(isRestore first, sprintf "unexpected result: %A: %A" fault first)
            let filesBefore = Directory.GetFileSystemEntries(fixture.Management, "*", SearchOption.AllDirectories) |> Array.sort
            // The restarted process has a new token and no guard handle; the same proof and a fresh one both stop.
            for token, (p, s) in [ "runner-b", (proof, signature); "runner-c", fixture.Proof(fixture.Now, ProofLifetimeMilliseconds) ] do
                let restarted = settled (run (fixture.Dependencies(token, None)) p s NoFault)
                Assert.True(isRestore restarted, sprintf "unexpected result: %A restart: %A" fault restarted)
            Assert.Equal<string array>(filesBefore, Directory.GetFileSystemEntries(fixture.Management, "*", SearchOption.AllDirectories) |> Array.sort)
            // The guard file stays unless its deletion was already requested through the handle.
            if fault <> AfterGuardDisposition && fault <> AfterGuardClose && fault <> BeforeCompletion then Assert.True(File.Exists(guardPath fixture), sprintf "unexpected result: %A guard" fault)
            let ledger, _ = fixture.Signer.Bootstrap() |> Option.get
            Assert.True(ledger.BootstrapCompleted.IsNone))

// GH-164 unit 14 red: of two runners that start the first run together, only one proceeds.
[<Fact>]
let ``only one of two concurrent first runs proceeds`` () = withInit (fun fixture ->
    use guard = fixture.Ready()
    let proof, signature = fixture.Proof(fixture.Now - 1000L, ProofLifetimeMilliseconds)
    let start token = Task.Run(fun () -> run (fixture.Dependencies(token, Some guard)) proof signature NoFault)
    let outcomes = Task.WhenAll([| start "runner-a"; start "runner-b" |]).GetAwaiter().GetResult()
    use _held = { new IDisposable with member _.Dispose() = for outcome in outcomes do release outcome }
    let winners = outcomes |> Array.filter (function Initialized _ -> true | _ -> false)
    Assert.True(winners.Length = 1, sprintf "unexpected result: %A" outcomes)
    Assert.True(outcomes |> Array.forall (function Initialized _ -> true | RestoreRequired _ | Refused _ -> true))
    let ledger, anchor = fixture.Signer.Bootstrap() |> Option.get
    Assert.Equal(activeValue fixture.Virgin, anchor)
    Assert.Equal(1, Directory.GetFiles(Path.Combine(fixture.Management, RegistryDirectory)).Length)
    Assert.True(ledger.BootstrapCompleted.IsSome))

// GH-164 unit 14 red: an expired proof, one not yet valid or one valid for too long is refused and leaves nothing behind.
// The observer stamp may be up to d behind the server time, so a proof within d of its expiry is refused too.
[<Fact>]
let ``expired proof is refused before anything is created`` () = withInit (fun fixture ->
    use guard = fixture.Ready()
    let expired, expiredSignature = fixture.Proof(fixture.Now - ProofLifetimeMilliseconds - 1L, ProofLifetimeMilliseconds)
    Assert.Equal(Refused "proof-refused", settled (run (fixture.Dependencies("runner-a", Some guard)) expired expiredSignature NoFault))
    let edge, edgeSignature = fixture.Proof(fixture.Now - ProofLifetimeMilliseconds, ProofLifetimeMilliseconds)
    Assert.Equal(Refused "proof-refused", settled (run (fixture.Dependencies("runner-a", Some guard)) edge edgeSignature NoFault))
    let skew, skewSignature = fixture.Proof(fixture.Now + SkewMilliseconds - ProofLifetimeMilliseconds, ProofLifetimeMilliseconds)
    Assert.Equal(Refused "proof-refused", settled (run (fixture.Dependencies("runner-a", Some guard)) skew skewSignature NoFault))
    let early, earlySignature = fixture.Proof(fixture.Now + 1L, ProofLifetimeMilliseconds)
    Assert.Equal(Refused "proof-refused", settled (run (fixture.Dependencies("runner-a", Some guard)) early earlySignature NoFault))
    let long, longSignature = fixture.Proof(fixture.Now - 1000L, ProofLifetimeMilliseconds + 1L)
    Assert.Equal(Refused "proof-refused", settled (run (fixture.Dependencies("runner-a", Some guard)) long longSignature NoFault))
    Assert.Equal<string array>([| guardPath fixture |], Directory.GetFileSystemEntries(fixture.Management))
    let ledger, anchor = fixture.Signer.Bootstrap() |> Option.get
    Assert.True(ledger.Consumption.IsNone)
    Assert.Equal(fixture.Virgin, anchor)
    // Control: a proof that stays valid for more than d after the observer stamp proceeds.
    let valid, validSignature = fixture.Proof(fixture.Now + SkewMilliseconds - ProofLifetimeMilliseconds + 1L, ProofLifetimeMilliseconds)
    let outcome = run (fixture.Dependencies("runner-a", Some guard)) valid validSignature NoFault
    use _held = { new IDisposable with member _.Dispose() = release outcome }
    Assert.True((match outcome with Initialized _ -> true | _ -> false), sprintf "unexpected result: %A" outcome))

// GH-164 unit 14: the observer refuses the first CAS and the install history entries outside their rules.
[<Fact>]
let ``observer refuses bootstrap entries and the first CAS outside the install history`` () = withInit (fun fixture ->
    let active = activeValue fixture.Virgin
    let request: CasRequest = { OperationId = "runner-a"; Expected = fixture.Virgin; Next = active }
    // Without a consumption the observer refuses the first CAS. A refused log write would stop the service, so the
    // refusals are checked at the signer and the service makes only the accepted CAS.
    Assert.True(fixture.Prepare request)
    Assert.Equal(None, fixture.AppendDirect request)
    fixture.RegisterInstaller()
    // A reservation signed by a key that is not the installer's is refused; a second reservation too.
    let ledger = fixture.Signer.TrustLedger() |> Option.get
    let forged: BootstrapReservation = { HostId = "host"; InstallId = "install"; Token = "reservation"; HistoryVersion = 3L; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = "installer" }
    use other = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    Assert.False(fixture.Signer.ReserveBootstrap(forged, sign other (encodeBootstrapReservation forged)))
    Assert.False(fixture.Signer.ReserveBootstrap({ forged with HostId = "other" }, sign fixture.Installer (encodeBootstrapReservation { forged with HostId = "other" })))
    Assert.True(fixture.Reserve "reservation")
    Assert.False(fixture.Reserve "reservation-2")
    let proof, signature = fixture.Proof(fixture.Now - 1000L, ProofLifetimeMilliseconds)
    Assert.False(fixture.Signer.ConsumeProof({ proof with HistoryVersion = 4L }, sign fixture.Installer (encodeFirstStateProof { proof with HistoryVersion = 4L }), "runner-a"))
    Assert.False(fixture.Signer.ConsumeProof({ proof with ReservationToken = "other" }, sign fixture.Installer (encodeFirstStateProof { proof with ReservationToken = "other" }), "runner-a"))
    Assert.False(fixture.Signer.ConsumeProof(proof, sign other (encodeFirstStateProof proof), "runner-a"))
    Assert.False(fixture.Signer.ConsumeProof(proof, signature, "reservation"))
    Assert.True(fixture.Signer.ConsumeProof(proof, signature, "runner-a"))
    // The proof, its nonce and the history are used once.
    Assert.False(fixture.Signer.ConsumeProof(proof, signature, "runner-b"))
    // Another runner token or another target value is not applied.
    let other: CasRequest = { request with OperationId = "runner-b" }
    Assert.True(fixture.Prepare other)
    Assert.Equal(None, fixture.AppendDirect other)
    let wrongTarget: CasRequest = { OperationId = "runner-a-2"; Expected = fixture.Virgin; Next = { active with Hash = String.replicate 64 "e" } }
    Assert.True(fixture.Prepare wrongTarget)
    Assert.Equal(None, fixture.AppendDirect wrongTarget)
    Assert.Equal(Some fixture.Virgin, fixture.Service.Read())
    Assert.False(fixture.Signer.CompleteBootstrap("runner-a", proof.GuardIdentity))
    // The consuming token activates the genesis heads; reservation and consumption are no longer accepted.
    Assert.Equal(Some MeasurementHost.AnchorContract.Applied, fixture.Service.Compare request)
    Assert.False(fixture.Signer.CompleteBootstrap("runner-b", proof.GuardIdentity))
    // The completion names the guard the proof was issued under.
    Assert.False(fixture.Signer.CompleteBootstrap("runner-a", guardIdentityText 9UL 9UL 9UL))
    Assert.True(fixture.Signer.CompleteBootstrap("runner-a", proof.GuardIdentity))
    Assert.False(fixture.Signer.CompleteBootstrap("runner-a", proof.GuardIdentity)))

// GH-164 unit 14: local state with a virgin anchor and no consumption is not a first run; nothing is consumed.
[<Fact>]
let ``local state before any consumption requires restore`` () =
    for local in [ LockName; RegistryDirectory; BarrierDirectory ] do
        withInit (fun fixture ->
            use guard = fixture.Ready()
            let path = Path.Combine(fixture.Management, local)
            if local = LockName then File.WriteAllBytes(path, [||]) else Directory.CreateDirectory(path) |> ignore
            let proof, signature = fixture.Proof(fixture.Now - 1000L, ProofLifetimeMilliseconds)
            Assert.Equal(RestoreRequired "local-state-present", settled (run (fixture.Dependencies("runner-a", Some guard)) proof signature NoFault))
            let ledger, _ = fixture.Signer.Bootstrap() |> Option.get
            Assert.True(ledger.Consumption.IsNone))

// GH-164 unit 14: a guard handle that is no longer held is refused before the proof is consumed.
[<Fact>]
let ``closed guard handle is refused before consumption`` () = withInit (fun fixture ->
    use guard = fixture.Ready()
    guard.Abandon()
    Assert.True(File.Exists(guardPath fixture))
    let proof, signature = fixture.Proof(fixture.Now - 1000L, ProofLifetimeMilliseconds)
    Assert.Equal(Refused "guard", settled (run (fixture.Dependencies("runner-a", Some guard)) proof signature NoFault))
    let ledger, _ = fixture.Signer.Bootstrap() |> Option.get
    Assert.True(ledger.Consumption.IsNone))

// GH-164 unit 14: the consuming runner token itself cannot move the virgin anchor to anything but the genesis heads.
[<Fact>]
let ``observer refuses a first CAS of the consuming token to another value`` () = withInit (fun fixture ->
    use _guard = fixture.Ready()
    let proof, signature = fixture.Proof(fixture.Now - 1000L, ProofLifetimeMilliseconds)
    Assert.True(fixture.Signer.ConsumeProof(proof, signature, "runner-a"))
    let active = activeValue fixture.Virgin
    let wrongTarget: CasRequest = { OperationId = "runner-a"; Expected = fixture.Virgin; Next = { active with Hash = String.replicate 64 "e" } }
    Assert.True(fixture.Prepare wrongTarget)
    Assert.Equal(None, fixture.AppendDirect wrongTarget)
    Assert.Equal(Some fixture.Virgin, fixture.Service.Read()))

// GH-164 unit 14: the audit binds the host chain heads to the active anchor and checks the install history.
[<Fact>]
let ``audit binds the real host chain heads after initialization`` () = withInit (fun fixture ->
    use guard = fixture.Ready()
    let proof, signature = fixture.Proof(fixture.Now - 1000L, ProofLifetimeMilliseconds)
    let outcome = run (fixture.Dependencies("runner-a", Some guard)) proof signature NoFault
    use _held = { new IDisposable with member _.Dispose() = release outcome }
    let hash kind = MeasurementHost.CleanupBarrier.recordHash { Sequence = 0L; PreviousHash = ""; Event = MeasurementHost.CleanupBarrier.Genesis(kind, "host", "install") }
    let host: HostChainHeads = { HostId = "host"; InstallId = "install"; Registry = { Sequence = 0L; Hash = hash MeasurementHost.CleanupBarrier.Registry }; Barrier = { Sequence = 0L; Hash = hash MeasurementHost.CleanupBarrier.Barrier } }
    let anchor = fixture.Service.Read() |> Option.get
    // The service-signed anchor is the decision log's last requested value, signed with the service key here.
    let input: AuditInput =
        { Copy = { DecisionLog = fixture.Dir "log"; Prepared = fixture.Dir "prepared"; Resolutions = fixture.Dir "resolutions"; Trust = fixture.Dir "trust" }
          Initial = fixture.Virgin; Keys = fixture.Keys; ServiceAnchor = encodeAnchorState anchor; ServiceAnchorSignature = [||]; Host = host
          Checkpoints = [ fixture.Signer.Checkpoint() |> Option.get ]; ChainCheckpoints = fixture.Checkpoints.Saved |> Map.toList |> List.map snd }
    let signed = { input with ServiceAnchorSignature = sign fixture.Keys.Service input.ServiceAnchor }
    let result = audit (HostChainBinding()) signed
    Assert.True(result.Passed, sprintf "unexpected result: %A" result.Failures)
    Assert.Contains("host-chains", (audit (HostChainBinding()) { signed with Host = { host with Barrier = { host.Barrier with Sequence = 1L } } }).Failures)
    Assert.Contains("host-chains", (audit (HostChainBinding()) { signed with Host = { host with Registry = { host.Registry with Hash = String.replicate 64 "f" } } }).Failures))

let private withDirectory (action: string -> unit) =
    if OperatingSystem.IsWindows() then
        let root = Path.Combine(Path.GetTempPath(), "morph-guard-" + Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory(root) |> ignore
        try action root finally Directory.Delete(root, true)

// Whether creating a guard is refused; a guard a mutated build returns is closed so the assertion reports the result.
let private createRefused (directory: string) =
    match BootstrapGuard.Guard.Create(directory) with
    | Some guard -> guard.Abandon(); false
    | None -> true

// GH-164 unit 14: the guard is created exclusively, never adopted, held without sharing and deleted through its handle.
[<Fact>]
let ``bootstrap guard is exclusive and deleted through its own handle`` () = withDirectory (fun root ->
    let path = Path.Combine(root, BootstrapGuard.FileName)
    Assert.True((BootstrapGuard.Guard.Create("relative")).IsNone)
    use guard = BootstrapGuard.Guard.Create(root) |> Option.get
    Assert.True(guard.Matches())
    // A second creator and any other open for access are refused while the handle is held.
    Assert.True(createRefused root)
    Assert.ThrowsAny<IOException>(fun () -> File.OpenRead(path).Dispose()) |> ignore
    // Even an open that shares everything is refused, because the guard handle shares nothing.
    Assert.ThrowsAny<IOException>(fun () -> (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite ||| FileShare.Delete)).Dispose()) |> ignore
    Assert.Equal(BootstrapGuard.Confirmed, guard.Remove())
    Assert.False(File.Exists path)
    Assert.False(guard.Matches())
    Assert.Equal(BootstrapGuard.Uncertain, guard.Remove())
    // An existing file from an earlier run is kept and not adopted.
    File.WriteAllBytes(path, [||])
    Assert.True(createRefused root)
    Assert.True(File.Exists path))

[<Fact>]
let ``bootstrap guard removal stops at an injected boundary and a replaced path`` () = withDirectory (fun root ->
    let path = Path.Combine(root, BootstrapGuard.FileName)
    let first = BootstrapGuard.Guard.Create(root) |> Option.get
    Assert.Equal(BootstrapGuard.Uncertain, first.Remove(BootstrapGuard.AfterDisposition))
    first.Abandon()
    // The delete disposition was set, so closing the last handle removed the file.
    Assert.False(File.Exists path)
    let second = BootstrapGuard.Guard.Create(root) |> Option.get
    Assert.Equal(BootstrapGuard.Uncertain, second.Remove(BootstrapGuard.AfterClose))
    Assert.False(File.Exists path)
    // An abandoned guard keeps its file for restore.
    let third = BootstrapGuard.Guard.Create(root) |> Option.get
    third.Abandon()
    Assert.True(File.Exists path)
    Assert.False(third.Matches())
    Assert.Equal(BootstrapGuard.Uncertain, third.Remove()))

// GH-164 unit 14: the installer signing tool signs only canonical records the decoder accepts, with the named key, and
// only as a test tool: the key id must start with `test-` and the command needs GH164_INSTALLER_TEST_SIGNING=1.
[<Fact>]
let ``installer tool signs reservations and proofs with the named installer key`` () = withDirectory (fun root ->
    use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let keyPath = Path.Combine(root, "installer.pem")
    File.WriteAllText(keyPath, key.ExportPkcs8PrivateKeyPem())
    let proofJson (lifetime: int64) (keyId: string) =
        sprintf "{\"proofId\":\"p\",\"hostId\":\"host\",\"installId\":\"install\",\"reservationToken\":\"r\",\"scopes\":[\"C:\\\\morph\"],\"inspectionHash\":\"%s\",\"guardIdentity\":\"%s\",\"historyVersion\":3,\"issuedAt\":1000,\"expiresAt\":%d,\"nonce\":\"%s\",\"keyId\":\"%s\"}"
            (String.replicate 64 "d") (guardIdentityText 1UL 2UL 3UL) (1000L + lifetime) (String.replicate 64 "a") keyId
    match MeasurementHost.InstallerTool.signRecord "proof" key "test-installer" (proofJson ProofLifetimeMilliseconds "test-installer") with
    | Some (bytes, signature) ->
        Assert.True(verifyFirstStateProofForKey "test-installer" key bytes signature)
        Assert.Equal(Some 1000L, decodeFirstStateProof bytes |> Option.map _.IssuedAt)
    | None -> failwith "proof refused"
    Assert.True((MeasurementHost.InstallerTool.signRecord "proof" key "test-installer" (proofJson (ProofLifetimeMilliseconds + 1L) "test-installer")).IsNone)
    Assert.True((MeasurementHost.InstallerTool.signRecord "proof" key "test-installer" (proofJson ProofLifetimeMilliseconds "other")).IsNone)
    use rsa = ECDsa.Create(ECCurve.NamedCurves.nistP384)
    Assert.True((MeasurementHost.InstallerTool.signRecord "proof" rsa "test-installer" (proofJson ProofLifetimeMilliseconds "test-installer")).IsNone)
    let reservation = sprintf "{\"hostId\":\"host\",\"installId\":\"install\",\"token\":\"r\",\"historyVersion\":3,\"sequence\":2,\"previousHash\":\"%s\",\"keyId\":\"test-installer\"}" (String.replicate 64 "b")
    Assert.True((MeasurementHost.InstallerTool.signRecord "reservation" key "test-installer" reservation).IsSome)
    Assert.True((MeasurementHost.InstallerTool.signRecord "other" key "test-installer" reservation).IsNone)
    // A key id without the test prefix is refused even when the record names it.
    Assert.True((MeasurementHost.InstallerTool.signRecord "reservation" key "installer" (reservation.Replace("test-installer", "installer"))).IsNone)
    Assert.True((MeasurementHost.InstallerTool.signRecord "proof" key "installer" (proofJson ProofLifetimeMilliseconds "installer")).IsNone)
    // The command prints the canonical record and signature, and refuses with exit code 1.
    let recordPath = Path.Combine(root, "reservation.json")
    File.WriteAllText(recordPath, reservation)
    let output = new StringWriter()
    let previous = Console.Out
    let previousFlag = Environment.GetEnvironmentVariable("GH164_INSTALLER_TEST_SIGNING")
    Console.SetOut(output)
    let code, refusedWithoutFlag =
        try
            Environment.SetEnvironmentVariable("GH164_INSTALLER_TEST_SIGNING", null)
            let refused = MeasurementHost.InstallerTool.command [| "reservation"; keyPath; "test-installer"; recordPath |]
            Environment.SetEnvironmentVariable("GH164_INSTALLER_TEST_SIGNING", "1")
            MeasurementHost.InstallerTool.command [| "reservation"; keyPath; "test-installer"; recordPath |], refused
        finally
            Console.SetOut(previous)
            Environment.SetEnvironmentVariable("GH164_INSTALLER_TEST_SIGNING", previousFlag)
    Assert.Equal(1, refusedWithoutFlag)
    Assert.Equal(0, code)
    use doc = System.Text.Json.JsonDocument.Parse(output.ToString())
    let bytes = doc.RootElement.GetProperty("record").GetString() |> Convert.FromBase64String
    Assert.True(verifyBootstrapReservationForKey "test-installer" key bytes (doc.RootElement.GetProperty("signature").GetString() |> Convert.FromBase64String))
    Assert.Equal(1, MeasurementHost.InstallerTool.command [| "reservation"; keyPath; "other"; recordPath |]))

// GH-164 unit 14: an anchor that left the virgin value without the install history is refused by the audit.
[<Fact>]
let ``audit refuses an activation without a recorded consumption or completion`` () = withInit (fun fixture ->
    use guard = fixture.Ready()
    let proof, signature = fixture.Proof(fixture.Now - 1000L, ProofLifetimeMilliseconds)
    Assert.True(isRestore (settled (run (fixture.Dependencies("runner-a", Some guard)) proof signature BeforeCompletion)))
    let hash kind = MeasurementHost.CleanupBarrier.recordHash { Sequence = 0L; PreviousHash = ""; Event = MeasurementHost.CleanupBarrier.Genesis(kind, "host", "install") }
    let anchor = activeValue fixture.Virgin
    let bytes = encodeAnchorState anchor
    let input: AuditInput =
        { Copy = { DecisionLog = fixture.Dir "log"; Prepared = fixture.Dir "prepared"; Resolutions = fixture.Dir "resolutions"; Trust = fixture.Dir "trust" }
          Initial = fixture.Virgin; Keys = fixture.Keys; ServiceAnchor = bytes; ServiceAnchorSignature = sign fixture.Keys.Service bytes
          Host = { HostId = "host"; InstallId = "install"; Registry = { Sequence = 0L; Hash = hash MeasurementHost.CleanupBarrier.Registry }; Barrier = { Sequence = 0L; Hash = hash MeasurementHost.CleanupBarrier.Barrier } }
          Checkpoints = [ fixture.Signer.Checkpoint() |> Option.get ]; ChainCheckpoints = fixture.Checkpoints.Saved |> Map.toList |> List.map snd }
    Assert.Equal<string list>([ "bootstrap-incomplete" ], (audit (HostChainBinding()) input).Failures))

// Trust chain copy helpers for audit tests that forge observer-signed entries the signer would not write.
let private trustEntryPath (directory: string) (sequence: int64) = Path.Combine(directory, sequence.ToString("D20"), "entry")
let private trustWire (directory: string) (sequence: int64) = let bytes = File.ReadAllBytes(trustEntryPath directory sequence) in bytes[..bytes.Length - 33]
let private hashOf (bytes: byte array) = SHA256.HashData bytes |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()
let private trustRoot (directory: string) (sequence: int64) =
    let wire = trustWire directory sequence
    System.Text.Json.JsonDocument.Parse(ReadOnlyMemory<byte>(wire[..wire.Length - 65]))
let private trustSequenceOf (directory: string) (kind: string) =
    Directory.GetDirectories(directory) |> Array.map (fun d -> Int64.Parse(Path.GetFileName d)) |> Array.sort
    |> Array.find (fun at -> use doc = trustRoot directory at in doc.RootElement.GetProperty("event").GetString() = kind)

/// Rewrites the trust chain copy from `sequence` on with `events`, observer-signed with each entry's original stamps, and
/// returns a trust chain checkpoint over the new head.
let private rewriteTrust (fixture: InitFixture) (sequence: int64) (events: TrustEvent list) : SignedChainCheckpoint =
    let directory = fixture.Dir "trust"
    let mutable previous: LogHead = { Sequence = sequence - 1L; Hash = hashOf (trustWire directory (sequence - 1L)) }
    for index, event in List.indexed events do
        let at = sequence + int64 index
        let observedAt, serverAt = (use doc = trustRoot directory at in doc.RootElement.GetProperty("observedAt").GetInt64(), doc.RootElement.GetProperty("serverAt").GetInt64())
        let body = trustEntryBody "observer" previous observedAt serverAt None event
        let wire = Array.append body (sign fixture.Keys.Observer body)
        File.WriteAllBytes(trustEntryPath directory at, Array.append wire (SHA256.HashData wire))
        previous <- { Sequence = at; Hash = hashOf wire }
    let head: ChainCheckpoint = { Chain = "trust"; Sequence = previous.Sequence; Hash = previous.Hash; KeyId = "observer" }
    { Head = head; Signature = sign fixture.Keys.Observer (encodeChainCheckpoint head) }

/// The audit input over the fixture's copies after an initialization to the genesis heads.
let private initializedInput (fixture: InitFixture) (trustCheckpoint: SignedChainCheckpoint option) : AuditInput =
    let hash kind = MeasurementHost.CleanupBarrier.recordHash { Sequence = 0L; PreviousHash = ""; Event = MeasurementHost.CleanupBarrier.Genesis(kind, "host", "install") }
    let bytes = encodeAnchorState (fixture.Service.Read() |> Option.get)
    let saved = fixture.Checkpoints.Saved |> Map.toList |> List.map snd
    { Copy = { DecisionLog = fixture.Dir "log"; Prepared = fixture.Dir "prepared"; Resolutions = fixture.Dir "resolutions"; Trust = fixture.Dir "trust" }
      Initial = fixture.Virgin; Keys = fixture.Keys; ServiceAnchor = bytes; ServiceAnchorSignature = sign fixture.Keys.Service bytes
      Host = { HostId = "host"; InstallId = "install"; Registry = { Sequence = 0L; Hash = hash MeasurementHost.CleanupBarrier.Registry }; Barrier = { Sequence = 0L; Hash = hash MeasurementHost.CleanupBarrier.Barrier } }
      Checkpoints = [ fixture.Signer.Checkpoint() |> Option.get ]
      ChainCheckpoints = match trustCheckpoint with Some c -> c :: (saved |> List.filter (fun s -> s.Head.Chain <> "trust")) | None -> saved }

// GH-164 unit 14 red: the audit recomputes the first CAS rule. An observer-signed history whose consuming token is not the
// operation of the activating CAS, or whose completion names another hash, is refused although each entry is signed.
[<Fact>]
let ``audit recomputes the first CAS token and the completion hash`` () = withInit (fun fixture ->
    use guard = fixture.Ready()
    let proof, signature = fixture.Proof(fixture.Now - 1000L, ProofLifetimeMilliseconds)
    let outcome = run (fixture.Dependencies("runner-a", Some guard)) proof signature NoFault
    use _held = { new IDisposable with member _.Dispose() = release outcome }
    Assert.True((match outcome with Initialized _ -> true | _ -> false), sprintf "unexpected result: %A" outcome)
    let control = audit (HostChainBinding()) (initializedInput fixture None)
    Assert.True(control.Passed, sprintf "unexpected result: %A" control.Failures)
    let active = activeValue fixture.Virgin
    let consumed = trustSequenceOf (fixture.Dir "trust") "bootstrap-consumption"
    // Another runner token in the consumption and the completion than the operation of the activating CAS.
    let forged = rewriteTrust fixture consumed [ Consumed (proof, signature, "runner-z"); BootstrapDone ("runner-z", active.Hash, proof.GuardIdentity) ]
    let result = audit (HostChainBinding()) (initializedInput fixture (Some forged))
    Assert.False(result.Passed)
    Assert.Contains("bootstrap-token", result.Failures))

// GH-164 unit 14 red: a completion entry with another anchor hash or guard identity does not replay.
[<Fact>]
let ``trust replay refuses a completion with another hash or guard`` () = withInit (fun fixture ->
    use guard = fixture.Ready()
    let proof, signature = fixture.Proof(fixture.Now - 1000L, ProofLifetimeMilliseconds)
    let outcome = run (fixture.Dependencies("runner-a", Some guard)) proof signature NoFault
    use _held = { new IDisposable with member _.Dispose() = release outcome }
    Assert.True((match outcome with Initialized _ -> true | _ -> false), sprintf "unexpected result: %A" outcome)
    let active = activeValue fixture.Virgin
    let completed = trustSequenceOf (fixture.Dir "trust") "bootstrap-completion"
    for event in [ BootstrapDone ("runner-a", String.replicate 64 "e", proof.GuardIdentity); BootstrapDone ("runner-a", active.Hash, guardIdentityText 9UL 9UL 9UL) ] do
        let forged = rewriteTrust fixture completed [ event ]
        let result = audit (HostChainBinding()) (initializedInput fixture (Some forged))
        Assert.False(result.Passed, sprintf "unexpected result: %A" event)
        // The signer's own replay over the forged chain and its checkpoint refuses the entry too.
        fixture.Checkpoints.Replace("trust", Some forged)
        Assert.True((fixture.Signer.TrustLedger()).IsNone, sprintf "unexpected result: %A" event))

// GH-164 unit 14: reservation and consumption need a decision log that never decided anything, not only a virgin anchor.
// A not-applied CAS from another expected value leaves the anchor virgin and still closes the install history.
[<Fact>]
let ``reservation is refused after a logged not applied decision`` () = withInit (fun fixture ->
    fixture.RegisterInstaller()
    let other = { fixture.Virgin with Sequence = 4L; Hash = String.replicate 64 "c" }
    let request: CasRequest = { OperationId = "stray"; Expected = other; Next = { other with Sequence = 5L } }
    Assert.True(fixture.Prepare request)
    Assert.Equal(Some MeasurementHost.AnchorContract.NotApplied, fixture.Service.Compare request)
    Assert.Equal(Some fixture.Virgin, fixture.Service.Read())
    Assert.False(fixture.Reserve "reservation"))

// GH-164 unit 14 red: the proof names the guard the installer held; a handed-over guard with another identity is refused
// before consumption, and a reservation whose guard was never created requires restore.
[<Fact>]
let ``guard identity is bound to the proof and a reservation without guard requires restore`` () =
    withInit (fun fixture ->
        use guard = fixture.Ready()
        fixture.GuardIdentity <- guardIdentityText 9UL 9UL 9UL
        let proof, signature = fixture.Proof(fixture.Now - 1000L, ProofLifetimeMilliseconds)
        Assert.Equal(Refused "guard-identity", settled (run (fixture.Dependencies("runner-a", Some guard)) proof signature NoFault))
        let ledger, _ = fixture.Signer.Bootstrap() |> Option.get
        Assert.True(ledger.Consumption.IsNone))
    withInit (fun fixture ->
        fixture.RegisterInstaller()
        Assert.True(fixture.Reserve "reservation")
        let proof, signature = fixture.Proof(fixture.Now - 1000L, ProofLifetimeMilliseconds)
        Assert.Equal(RestoreRequired "reservation-without-guard", settled (run (fixture.Dependencies("runner-a", None)) proof signature NoFault))
        let ledger, _ = fixture.Signer.Bootstrap() |> Option.get
        Assert.True(ledger.Consumption.IsNone))

// GH-164 unit 14 red: after a completed initialization, a part of the local state missing is restored, not reported as done.
[<Fact>]
let ``completed initialization with partial local state requires restore`` () = withInit (fun fixture ->
    use guard = fixture.Ready()
    let proof, signature = fixture.Proof(fixture.Now - 1000L, ProofLifetimeMilliseconds)
    let outcome = run (fixture.Dependencies("runner-a", Some guard)) proof signature NoFault
    Assert.True((match outcome with Initialized _ -> true | _ -> false), sprintf "unexpected result: %A" outcome)
    release outcome
    Directory.Delete(Path.Combine(fixture.Management, BarrierDirectory), true)
    let again, againSignature = fixture.Proof(fixture.Now, ProofLifetimeMilliseconds)
    Assert.True(isRestore (settled (run (fixture.Dependencies("runner-b", None)) again againSignature NoFault))))

// GH-164 unit 14 experiment: separate processes race to create the guard, and a holder is killed at the deletion
// boundaries. Runs only on Windows with GH164_BOOTSTRAP_EXPERIMENT=1 outside CI. Results go to the platform results document.
type BootstrapExperimentFactAttribute() as this =
    inherit FactAttribute()
    do
        let ci = not (String.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")))
        if not (MeasurementHost.PlatformProbe.ShouldRunPublishLockExperiment(OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable("GH164_BOOTSTRAP_EXPERIMENT") = "1", ci)) then
            this.Skip <- "bootstrap experiment requires Windows, explicit opt-in and a non-CI environment"

let private childScript (directory: string) =
    let script = Path.Combine(directory, "guard-child.fsx")
    let assembly = typeof<BootstrapGuard.Removal>.Assembly.Location.Replace("\\", "/")
    File.WriteAllLines(script, [
        sprintf "#r %A" assembly
        "open System"
        "open System.IO"
        "open MeasurementHost"
        "let phase, dir = fsi.CommandLineArgs[1], fsi.CommandLineArgs[2]"
        "let freeze () = Console.Out.Flush(); Threading.Thread.Sleep(Threading.Timeout.Infinite)"
        "if phase = \"race\" then"
        "    printfn \"READY\"; Console.Out.Flush()"
        "    while not (File.Exists(Path.Combine(dir, \"..\", \"go\"))) do Threading.Thread.SpinWait(100)"
        "    match BootstrapGuard.Guard.Create(dir) with"
        "    | Some guard -> printfn \"CREATED\"; Console.Out.Flush(); Threading.Thread.Sleep(2000); guard.Abandon()"
        "    | None -> printfn \"REFUSED\"; Console.Out.Flush()"
        "else"
        "    let guard = (BootstrapGuard.Guard.Create(dir)).Value"
        "    match phase with"
        "    | \"after-disposition\" -> printfn \"READY %A\" (guard.Remove(BootstrapGuard.AfterDisposition))"
        "    | _ -> printfn \"READY held\""
        "    freeze ()" ])
    script

let private startChild (script: string) (phase: string) (directory: string) =
    let runtime = Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory()
    let dotnetRoot = Path.GetFullPath(Path.Combine(runtime, "..", "..", ".."))
    let info = Diagnostics.ProcessStartInfo(Path.Combine(dotnetRoot, "dotnet.exe"))
    for arg in [ "exec"; Path.Combine(dotnetRoot, "sdk", "11.0.100", "FSharp", "fsi.dll"); "--exec"; script; phase; directory ] do info.ArgumentList.Add(arg)
    info.UseShellExecute <- false
    info.RedirectStandardOutput <- true
    info.RedirectStandardError <- true
    info.Environment["DOTNET_EnableDiagnostics"] <- "0"
    Diagnostics.Process.Start(info)

[<BootstrapExperimentFact>]
let ``bootstrap guard separate process race and kill at deletion boundaries`` () =
    let root = Path.Combine(Path.GetTempPath(), "gh164-bootstrap-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        let script = childScript root
        let rounds = 10
        let mutable single = 0
        for round in 1 .. rounds do
            let caseDir = Path.Combine(root, sprintf "race-%d" round, "management")
            Directory.CreateDirectory(caseDir) |> ignore
            let go = Path.Combine(caseDir, "..", "go")
            let children = [ startChild script "race" caseDir; startChild script "race" caseDir ]
            try
                for child in children do Assert.Equal("READY", child.StandardOutput.ReadLine())
                File.WriteAllText(go, "")
                let results = children |> List.map (fun child -> child.StandardOutput.ReadLine())
                for child in children do Assert.True(child.WaitForExit(60000))
                printfn "race %d: %A" round results
                if (results |> List.filter ((=) "CREATED") |> List.length) = 1 && (results |> List.filter ((=) "REFUSED") |> List.length) = 1 then single <- single + 1
            finally for child in children do (try child.Kill(true) with _ -> ()); child.Dispose()
        printfn "race rounds with exactly one creator: %d of %d" single rounds
        Assert.Equal(rounds, single)
        for point in [ "held"; "after-disposition" ] do
            let caseDir = Path.Combine(root, point)
            Directory.CreateDirectory(caseDir) |> ignore
            use child = startChild script point caseDir
            let ready = child.StandardOutput.ReadLine()
            Assert.StartsWith("READY", ready)
            let presentBefore = File.Exists(Path.Combine(caseDir, BootstrapGuard.FileName))
            child.Kill(true)
            Assert.True(child.WaitForExit(30000))
            let presentAfter = File.Exists(Path.Combine(caseDir, BootstrapGuard.FileName))
            let recreated = BootstrapGuard.Guard.Create(caseDir)
            printfn "kill %s: %s; present before kill %b, after kill %b, new guard created %b" point ready presentBefore presentAfter recreated.IsSome
            recreated |> Option.iter (fun guard -> guard.Abandon())
            // A killed holder without a delete disposition leaves the file for restore.
            if point = "held" then Assert.True(presentAfter)
    finally (try Directory.Delete(root, true) with _ -> ())
