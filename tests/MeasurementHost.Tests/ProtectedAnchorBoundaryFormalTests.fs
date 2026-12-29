module MeasurementHost.ProtectedAnchorBoundaryFormalTests

open System
open System.IO
open System.Security.Cryptography
open Xunit
open MeasurementHost.AnchorRecord
open MeasurementHost.AnchorService
open MeasurementHost.ObserverDirectory
open MeasurementHost.KeyTrust
open MeasurementHost.ObserverSigner
open MeasurementHost.HostQualification
open MeasurementHost.FormalLock
open MeasurementHost.AutoInitialization
open MeasurementHost.ProtectedAnchorBoundary
open MeasurementHost.KeyTrustTests

// Unit 16 fixture: the real observer signer with prepared and trust chains in local directories, the real anchor service
// with a file copy and receipt store, a host evidence record built from the Windows observation of a management directory
// and approved in a trust chain, and P-256 test keys generated per run. No real key, account or deployed service is used.
type private Fixture(root: string, ?qualifyDirectory: string) =
    let observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let service = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let runner = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let recovery = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let approver = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
    let dirs = [ "log"; "prepared"; "resolutions"; "trust"; "qualification"; "copy"; "receipts"; "management"; "other" ] |> List.map (fun name -> name, Path.Combine(root, name)) |> Map.ofList
    do for d in dirs.Values do Directory.CreateDirectory(d) |> ignore
    do File.WriteAllBytes(Path.Combine(dirs["management"], LockName), [||])
    let now = 1_800_000_000_000L
    let checkpoints = MemoryChainCheckpoints()
    let prepared = PreparedLog(DirectoryLog(dirs["prepared"]), "host", "install", observer, "observer", runner, "runner")
    let trust = TrustChain(DirectoryLog(dirs["trust"]), "host", "install", observer, "observer", "root", recovery, (fun () -> now, now), checkpoints)
    let signer = Signer(DirectoryLog(dirs["log"]), initial, observer, "observer", service, "service", prepared = prepared, trust = trust, chainCheckpoints = checkpoints, resolutions = DirectoryLog(dirs["resolutions"]))
    let binding = Binding(signer)
    let publisher dir name (bytes: byte array) = File.WriteAllBytes(Path.Combine(dir, name), bytes); MeasurementHost.FormalAttempt.Durable
    let copy = MeasurementHost.FileAnchorCopy.Store(dirs["copy"], signer.Head() |> Option.get, publisher)
    let receipts = MeasurementHost.FileAnchorCopy.ReceiptStore(dirs["receipts"], publisher)
    let decisions = DecisionService(GenerationService(binding :> IGenerationLog, copy), copy, copy, binding, initial, service, "service", receipts = receipts, observerKey = observer, observerKeyId = "observer")
    do if not (decisions.Start(1L)) then failwith "service start"
    // The host qualification chain: the recovery root registers the approver, which approves the observed record.
    let log: LogHead = { Sequence = 3L; Hash = String.replicate 64 "c" }
    let contains (head: LogHead) = head = log
    let qualification = TrustChain(DirectoryLog(dirs["qualification"]), "host", "install", observer, "observer", "root", recovery, (fun () -> now, now), MemoryChainCheckpoints())
    let observe () = observeWindows (defaultArg qualifyDirectory dirs["management"]) "service-1" "observer-1" (String.replicate 64 "5")
    let observed = observe () |> Option.get
    let hashOf (text: string) = SHA256.HashData(Text.Encoding.UTF8.GetBytes text) |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()
    let evidence =
        hostFlagEvidence |> List.collect snd |> List.sortWith (fun a b -> String.CompareOrdinal(a, b))
        |> List.map (fun name -> { Name = name; Passed = true; Hash = hashOf name; Run = "0f8fad5b-d9cb-469f-a165-70867728950e" })
    let record: HostEvidence =
        { ScopeVersion = HostScopeVersion; HostId = "host"; InstallId = "install"; OsBuild = observed.OsBuild; FileSystem = observed.FileSystem; Volume = observed.Volume
          Device = observed.Device; Runtime = observed.Runtime; ManagementPath = observed.ManagementPath; Acl = observed.Acl; ServiceVersion = "service-1"; ObserverVersion = "observer-1"; HostSettings = observed.HostSettings
          SourceCommit = String.replicate 40 "a"; Build = observed.Build; Evidence = evidence; Verified = allFlags; KeyId = "approver" }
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
    let peers = qualification.Read(contains) |> Option.bind (fun ledger -> peerKeysOf ledger "service") |> Option.get
    let mutable state = initial
    member _.Management = dirs["management"]
    member _.Other = dirs["other"]
    member _.Signer = signer
    member _.Service = decisions
    member _.State = state
    member _.Observed = observed
    member _.Source: IQualificationSource =
        { new IQualificationSource with
            member _.Record() = recordBytes, recordSignature
            member _.Trust() = qualification.Read(contains)
            member _.Observe() = observe () }
    member _.Runner: RunnerKeys = { HostId = "host"; InstallId = "install"; RunnerKey = runner; RunnerKeyId = "runner"; RunnerProcess = "process-1" }
    member _.Peers = peers
    /// The private service and observer keys stay with the fixture, which plays the service and the observer.
    member _.ServiceKey = service
    member _.ObserverKey = observer
    /// The approver revokes the service key in the qualification chain for `reason`.
    member _.RevokeService(reason: string) =
        let current = qualification.Read(contains) |> Option.get
        let record: KeyRevocation = { RevokedKeyId = "service"; Reason = reason; Sequence = current.Head.Sequence + 1L; PreviousHash = current.Head.Hash; KeyId = "approver" }
        let through = current.Head.Sequence
        qualification.Revoke(contains, record, sign approver (encodeTrustRevocation record through), through)
    member this.Dependencies: FormalDependencies =
        { Directory = dirs["management"]; Qualification = this.Source; Anchor = ServiceAnchorStore(decisions)
          Prepare = preparedBy prepared this.Runner; Completion = LocalCompletionPath(decisions, signer); Runner = this.Runner; Peers = this.Peers }
    /// The next CAS request from the current anchor value.
    member _.Next(operation: string) : CasRequest =
        let next = { state with Sequence = state.Sequence + 1L; Hash = (sprintf "%064x" (state.Sequence + 1L)) }
        { OperationId = operation; Expected = state; Next = next }
    member _.Advance(request: CasRequest) = state <- request.Next
    member _.Completed(operation: string) =
        let head = signer.Head() |> Option.get
        [ for sequence in 1L .. head.Sequence do match signer.ReadCompletion(sequence) with Some entry when entry.Completion.OperationId = operation -> yield entry | _ -> () ]
    interface IDisposable with
        member _.Dispose() = for key in [ observer; service; runner; recovery; approver ] do key.Dispose()

let private withFixture (qualifyOther: bool) (action: Fixture -> unit) =
    if OperatingSystem.IsWindows() then
        let root = Path.Combine(Path.GetTempPath(), "morph-boundary-" + Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory(root) |> ignore
        try
            use fixture = new Fixture(root, ?qualifyDirectory = (if qualifyOther then Some (Path.Combine(root, "other")) else None))
            action fixture
        // Best effort: a handle a failed run left open must not replace the assertion that reported it.
        finally try Directory.Delete(root, true) with _ -> ()

let private lockFree (fixture: Fixture) =
    try (observedAcquire (Path.Combine(fixture.Management, LockName))).Dispose(); true with :? IOException -> false

// GH-164 unit 16: one request completes through the real guard, formal lock, anchor client, receipt and storage proof.
[<Fact>]
let ``formal boundary completes a CAS with receipt and storage proof`` () = withFixture false (fun fixture ->
    let boundary = FormalBoundary(fixture.Dependencies)
    let first = fixture.Next "op-1"
    Assert.Equal(Some MeasurementHost.AnchorContract.Applied, boundary.Execute first)
    Assert.Equal(Some first.Next, fixture.Service.Read())
    Assert.Equal(1, (fixture.Completed "op-1").Length)
    Assert.True(lockFree fixture)
    fixture.Advance first
    // A success does not block the boundary; the next request continues from the new anchor value.
    let second = fixture.Next "op-2"
    Assert.Equal(Some MeasurementHost.AnchorContract.Applied, boundary.Execute second)
    Assert.Equal(Some second.Next, fixture.Service.Read())
    Assert.Equal(1, (fixture.Completed "op-2").Length))

// GH-164 unit 16: while the boundary holds them, the management directory cannot be renamed and the lock cannot be taken.
[<Fact>]
let ``formal boundary holds the management directory and the lock during the operation`` () = withFixture false (fun fixture ->
    let mutable renamed: exn = null
    let mutable locked = true
    let inner = fixture.Dependencies
    let deps =
        { inner with
            Prepare = fun request ->
                renamed <- Record.Exception(fun () -> Directory.Move(fixture.Management, fixture.Management + "-moved"))
                locked <- not (lockFree fixture)
                inner.Prepare request }
    Assert.Equal(Some MeasurementHost.AnchorContract.Applied, FormalBoundary(deps).Execute(fixture.Next "op-1"))
    Assert.True(renamed :? IOException || renamed :? UnauthorizedAccessException, sprintf "rename was not refused: %A" renamed)
    Assert.True(Directory.Exists fixture.Management)
    Assert.True(locked)
    // After the operation both are released.
    Directory.Move(fixture.Management, fixture.Management + "-moved")
    Directory.Move(fixture.Management + "-moved", fixture.Management))

// GH-164 remaining item 9 (unit 2b review): the boundary keeps the peer keys it was built with. A service key revoked
// during the run for compromise or loss opens a revocation fence, which the host qualification checked at every step
// refuses. A rotation opens no fence, so the boundary still accepts the old key; this is the gap decision 5 closes. Reading
// the peer keys again refuses all three.
[<Fact>]
let ``formal boundary keeps its peer keys when the service key is revoked during the run`` () =
    for reason, expected in [ "compromise", None; "loss", None; "rotation", Some MeasurementHost.AnchorContract.Applied ] do
        withFixture false (fun fixture ->
            let boundary = FormalBoundary(fixture.Dependencies)
            let first = fixture.Next "op-1"
            Assert.Equal(Some MeasurementHost.AnchorContract.Applied, boundary.Execute first)
            fixture.Advance first
            Assert.True(fixture.RevokeService reason)
            Assert.Equal((reason, expected), (reason, boundary.Execute(fixture.Next "op-2")))
            let again = fixture.Source.Trust() |> Option.bind (fun ledger -> peerKeysOf ledger "service")
            Assert.Equal((reason, true), (reason, again.IsNone)))

// Injected failure of one real dependency: `false` returns a refusal (or a wrong value), `true` throws. `Stage` names the
// last dependency step that returned; `VerifyAt` makes the qualification observation fail only right after that step, so
// each re-check after a step is exercised on its own.
type private Faults() =
    member val Fault = "" with get, set
    member val Throws = false with get, set
    member val Calls = 0 with get, set
    member val Reads = 0 with get, set
    member val Stage = "" with get, set
    member val VerifyAt = "" with get, set
    member this.Hit(name: string) =
        this.Calls <- this.Calls + 1
        if this.Fault = name && this.Throws then raise (IOException name)
        this.Fault = name

let private faulty (fixture: Fixture) (faults: Faults) : FormalDependencies =
    let inner = fixture.Dependencies
    let source = inner.Qualification
    let flip (bytes: byte array) = let copy = Array.copy bytes in copy[copy.Length - 1] <- copy[copy.Length - 1] ^^^ 1uy; copy
    let text (state: AnchorState) = Convert.ToBase64String(encodeAnchorState state)
    let other (state: AnchorState) = text { state with Hash = String.replicate 64 "e" }
    // A decision, completion or proof that changes one bound field and is signed again with the right key, so only the
    // field binding, not the signature, can refuse it.
    let decisionFault (e: DecisionEntry) =
        let r = e.Record
        let changed =
            match faults.Fault with
            | "decision-operation" -> Some { r with OperationId = "other" }
            | "decision-host" -> Some { r with HostId = "other" }
            | "decision-install" -> Some { r with InstallId = "other" }
            | "decision-applied" -> Some { r with Decision = "not-applied" }
            | "decision-expected" -> Some { r with Expected = other fixture.State }
            | "decision-requested" -> Some { r with Requested = other fixture.State }
            | _ -> None
        match changed with
        | Some record -> faults.Hit faults.Fault |> ignore; { e with Record = record; Signature = sign fixture.ServiceKey (encode record) }
        | None -> e
    let mutable stored: ReceiptEntry option = None
    let completionFault (c: CompletionEntry) =
        let resign (record: Completion) = { c with Completion = record; CompletionSignature = sign fixture.ServiceKey (encodeCompletion record) }
        let proofChange (p: StorageProof) =
            match faults.Fault with
            | "proof-operation" -> Some { p with OperationId = "other" }
            | "proof-host" -> Some { p with HostId = "other" }
            | "proof-decision-sequence" -> Some { p with DecisionSequence = p.DecisionSequence + 1L }
            | "proof-generation" -> Some { p with ServiceGeneration = p.ServiceGeneration + 1L }
            | "proof-receipt-hash" -> Some { p with ReceiptHash = String.replicate 64 "e" }
            | _ -> None
        match faults.Fault with
        | "completion-operation" -> faults.Hit faults.Fault |> ignore; resign { c.Completion with OperationId = "other" }
        | "completion-host" -> faults.Hit faults.Fault |> ignore; resign { c.Completion with HostId = "other" }
        | "completion-generation" -> faults.Hit faults.Fault |> ignore; resign { c.Completion with ServiceGeneration = c.Completion.ServiceGeneration + 1L }
        | name when name.StartsWith("proof-") || name.StartsWith("stored-") ->
            let entry = inner.Completion.Receipt(c.Previous.Sequence) |> Option.get
            match proofChange entry.Proof with
            | Some proof ->
                // The observer signs the changed proof and the service signs a completion citing its hash.
                faults.Hit faults.Fault |> ignore
                stored <- Some { entry with Proof = proof; ProofSignature = sign fixture.ObserverKey (encodeStorageProof proof) }
                resign { c.Completion with ProofHash = storageProofHash proof }
            | None ->
                let changed =
                    match name with
                    | "stored-receipt" -> Some { entry with Receipt = flip entry.Receipt }
                    | "stored-signature" -> Some { entry with ReceiptSignature = flip entry.ReceiptSignature }
                    | "stored-head" -> Some { entry with Head = { entry.Head with Hash = String.replicate 64 "e" } }
                    | _ -> None
                if changed.IsSome then faults.Hit faults.Fault |> ignore
                stored <- changed
                c
        | _ -> c
    let after (stage: string) value = faults.Stage <- stage; value
    { inner with
        Qualification =
            { new IQualificationSource with
                member _.Record() = let bytes, signature = source.Record() in if faults.Hit "record" then bytes, flip signature else bytes, signature
                member _.Trust() = if faults.Hit "trust" then None else source.Trust()
                member _.Observe() =
                    if faults.Hit "observe" || (faults.VerifyAt <> "" && faults.VerifyAt = faults.Stage) then None else source.Observe() }
        Anchor =
            { new IAnchorStore with
                member _.Read() =
                    let value = inner.Anchor.Read()
                    faults.Reads <- faults.Reads + 1
                    // "read" alters the read under the lock before the CAS, "read-after" the read after completion.
                    let stage = if faults.Reads = 1 then "read" else "read-after"
                    after stage (if faults.Hit stage then value |> Option.map (fun state -> { state with Hash = String.replicate 64 "e" }) else value)
                member _.Prepare(r) = inner.Anchor.Prepare(r)
                member _.Decide(r) =
                    // A lost or misreported response: the service decided, the boundary sees no decision or NotApplied.
                    after "decide" (
                        if faults.Hit "decide-not-applied" then (inner.Anchor.Decide(r) |> ignore; Some MeasurementHost.AnchorContract.NotApplied)
                        elif faults.Hit "decide" then (inner.Anchor.Decide(r) |> ignore; None) else inner.Anchor.Decide(r))
                member _.Lookup(r) = inner.Anchor.Lookup(r)
                member _.DeliverDecision(r) = inner.Anchor.DeliverDecision(r)
                member _.SendReceipt(r) = inner.Anchor.SendReceipt(r)
                member _.Acknowledge(r, receipt, durable) = inner.Anchor.Acknowledge(r, receipt, durable)
                member _.Complete(r, evidence, durable) = inner.Anchor.Complete(r, evidence, durable)
                member _.ConfirmFinalResponse(r) = inner.Anchor.ConfirmFinalResponse(r) }
        // A lost response: the prepared record is written and the boundary sees a refusal.
        Prepare = fun request -> after "prepare" (if faults.Hit "prepare" then (inner.Prepare request |> ignore; false) else inner.Prepare request)
        Completion =
            { new ICompletionPath with
                member _.Decision(operation) =
                    let value = inner.Completion.Decision(operation)
                    after "decision" (if faults.Hit "decision" then value |> Option.map (fun entry -> { entry with Signature = flip entry.Signature }) else value |> Option.map decisionFault)
                member _.Complete(bytes, signature) =
                    after "complete" (
                        if faults.Hit "complete" then None
                        else
                            let value = inner.Completion.Complete(bytes, signature)
                            if faults.Hit "completion-signature" then value |> Option.map (fun entry -> { entry with CompletionSignature = flip entry.CompletionSignature })
                            else value |> Option.map completionFault)
                member _.Receipt(sequence) =
                    let value = match stored with Some entry -> Some entry | None -> inner.Completion.Receipt(sequence)
                    after "proof" (if faults.Hit "proof" then value |> Option.map (fun entry -> { entry with ProofSignature = flip entry.ProofSignature }) else value) } }

// GH-164 unit 16 (contract row 16): a failure of any one dependency blocks the boundary for good; the next request of the
// same process is refused without calling any dependency.
[<Fact>]
let ``each dependency failure blocks the boundary permanently`` () =
    let cases = [ for name in [ "record"; "trust"; "observe"; "read"; "prepare"; "decide"; "decision"; "complete"; "completion-signature"; "proof"; "read-after" ] do
                    yield name, false
                    yield name, true
                  for name in [ "decide-not-applied"; "decision-operation"; "decision-host"; "decision-install"; "decision-applied"; "decision-expected"
                                "decision-requested"; "completion-operation"; "completion-host"; "completion-generation"; "proof-operation"; "proof-host"
                                "proof-decision-sequence"; "proof-generation"; "proof-receipt-hash"; "stored-receipt"; "stored-signature"; "stored-head" ] do
                    yield name, false ]
    for fault, throws in cases do
        withFixture false (fun fixture ->
            let faults = Faults(Fault = fault, Throws = throws)
            let boundary = FormalBoundary(faulty fixture faults)
            let request = fixture.Next "op-1"
            Assert.True((boundary.Execute request).IsNone, sprintf "%s %b was not refused" fault throws)
            Assert.True(faults.Calls > 0, fault)
            Assert.True(lockFree fixture, sprintf "%s %b left the lock held" fault throws)
            // Before the receipt submission nothing completes. A bad completion signature, storage proof or final read is seen
            // after the service completed, so the completion exists while the boundary still refuses.
            if fault.StartsWith("completion-") || fault.StartsWith("proof") || fault.StartsWith("stored-") || fault = "read-after" then Assert.Equal(1, (fixture.Completed "op-1").Length) else Assert.Empty(fixture.Completed "op-1")
            faults.Fault <- ""
            let calls = faults.Calls
            Assert.True((boundary.Execute request).IsNone, sprintf "%s %b: the next request was not refused" fault throws)
            Assert.True((boundary.Execute(fixture.Next "op-2")).IsNone, fault)
            Assert.True((calls = faults.Calls), sprintf "%s %b: a blocked boundary called a dependency" fault throws))

// GH-164 unit 16: a guard that cannot be held, a bootstrap guard that appears and a held lock each block the boundary.
[<Fact>]
let ``guard and lock failures block the boundary permanently`` () =
    for case in [ "bootstrap-before"; "bootstrap-during"; "lock-held"; "missing-directory" ] do
        withFixture false (fun fixture ->
            let faults = Faults()
            let deps = faulty fixture faults
            let bootstrap = Path.Combine(fixture.Management, MeasurementHost.BootstrapGuard.FileName)
            let mutable other: IDisposable = null
            let deps =
                match case with
                | "bootstrap-before" -> File.WriteAllBytes(bootstrap, [||]); deps
                | "bootstrap-during" -> { deps with Prepare = fun request -> File.WriteAllBytes(bootstrap, [||]); deps.Prepare request }
                | "lock-held" -> other <- observedAcquire (Path.Combine(fixture.Management, LockName)); deps
                | _ -> { deps with Directory = Path.Combine(fixture.Management, "missing") }
            let boundary = FormalBoundary(deps)
            Assert.True((boundary.Execute(fixture.Next "op-1")).IsNone, case)
            if not (isNull other) then other.Dispose()
            if File.Exists bootstrap then File.Delete bootstrap
            Assert.Empty(fixture.Completed "op-1")
            let calls = faults.Calls
            Assert.True((boundary.Execute(fixture.Next "op-1")).IsNone, case)
            Assert.True((calls = faults.Calls), case))

// GH-164 unit 16: a host record qualified for another directory does not qualify the held management directory.
[<Fact>]
let ``a record qualified for another directory blocks the boundary`` () = withFixture true (fun fixture ->
    let boundary = FormalBoundary(fixture.Dependencies)
    Assert.Equal(None, boundary.Execute(fixture.Next "op-1"))
    Assert.Equal(Some fixture.State, fixture.Service.Read())
    Assert.Equal(None, boundary.Execute(fixture.Next "op-1")))

// GH-164 unit 16: a request from inside a dependency is refused and blocks the outer request too.
[<Fact>]
let ``reentry from a dependency blocks the boundary`` () = withFixture false (fun fixture ->
    let mutable boundary: FormalBoundary option = None
    let mutable nested = Some MeasurementHost.AnchorContract.Applied
    let inner = fixture.Dependencies
    let deps = { inner with Prepare = fun request -> nested <- boundary.Value.Execute(fixture.Next "op-2"); inner.Prepare request }
    boundary <- Some (FormalBoundary(deps))
    Assert.Equal(None, boundary.Value.Execute(fixture.Next "op-1"))
    Assert.Equal(None, nested)
    Assert.Equal(Some fixture.State, fixture.Service.Read())
    Assert.True(lockFree fixture)
    Assert.Equal(None, boundary.Value.Execute(fixture.Next "op-1")))

// GH-164 unit 16: requests for another host or install, and the default boundary, are refused before any dependency.
[<Fact>]
let ``formal boundary refuses other identities and by default`` () =
    // A refusal blocks the whole management directory, so each case gets its own fixture and directory.
    let changes: (CasRequest -> CasRequest) list =
        [ (fun r -> { r with Expected = { r.Expected with HostId = "other" } }); (fun r -> { r with Expected = { r.Expected with InstallId = "other" } })
          (fun r -> { r with Next = { r.Next with HostId = "other" } }); (fun r -> { r with Next = { r.Next with InstallId = "other" } })
          (fun r -> { r with OperationId = " " }) ]
    for change in changes do
        withFixture false (fun fixture ->
            let faults = Faults()
            let request = fixture.Next "op-1"
            let boundary = FormalBoundary(faulty fixture faults)
            Assert.Equal(None, boundary.Execute(change request))
            Assert.Equal(0, faults.Calls)
            Assert.Equal(None, boundary.Execute request)
            Assert.Equal(Some fixture.State, fixture.Service.Read()))
    withFixture false (fun fixture ->
        Assert.Equal(None, (refusingFormal ()).Execute(fixture.Next "op-1"))
        Assert.Equal(Some fixture.State, fixture.Service.Read()))

// GH-164 unit 16: the management guard needs an existing fully qualified directory without a bootstrap guard.
[<Fact>]
let ``management guard opens only a plain management directory`` () = withFixture false (fun fixture ->
    // The guard alone, without the lock file open inside the directory, blocks renaming the directory.
    let alone = ManagementGuard.Open(fixture.Management) |> Option.get
    let renamed = Record.Exception(fun () -> Directory.Move(fixture.Management, fixture.Management + "-moved"))
    (alone :> IDisposable).Dispose()
    Assert.True(renamed :? IOException || renamed :? UnauthorizedAccessException, sprintf "rename was not refused: %A" renamed)
    Assert.True(Directory.Exists fixture.Management)
    Directory.Move(fixture.Management, fixture.Management + "-moved")
    Directory.Move(fixture.Management + "-moved", fixture.Management)
    use guard = ManagementGuard.Open(fixture.Management) |> Option.get
    Assert.True(guard.Matches())
    Assert.Equal(fixture.Observed.ManagementPath, guard.IdentityText)
    Assert.True((ManagementGuard.Open("relative")).IsNone)
    Assert.True((ManagementGuard.Open(Path.Combine(fixture.Management, "missing"))).IsNone)
    Assert.True((ManagementGuard.Open(Path.Combine(fixture.Management, LockName))).IsNone)
    File.WriteAllBytes(Path.Combine(fixture.Management, MeasurementHost.BootstrapGuard.FileName), [||])
    Assert.False(guard.Matches())
    Assert.True((ManagementGuard.Open(fixture.Management)).IsNone))

// GH-164 unit 16: the qualification is checked again after each step; a failure seen only right after one step blocks.
[<Fact>]
let ``a qualification failure after any single step blocks the boundary`` () =
    for stage in [ "read"; "prepare"; "decide"; "decision"; "complete"; "proof"; "read-after" ] do
        withFixture false (fun fixture ->
            let faults = Faults(VerifyAt = stage)
            let boundary = FormalBoundary(faulty fixture faults)
            Assert.True((boundary.Execute(fixture.Next "op-1")).IsNone, sprintf "a failure after %s was not refused" stage)
            Assert.True(lockFree fixture, sprintf "%s left the lock held" stage)
            faults.VerifyAt <- ""
            let calls = faults.Calls
            Assert.True((boundary.Execute(fixture.Next "op-2")).IsNone, sprintf "%s: the next request was not refused" stage)
            Assert.True((calls = faults.Calls), sprintf "%s: a blocked boundary called a dependency" stage))

// GH-164 unit 16 (contract row 16): a failure blocks every boundary of the same management directory in the process,
// including one created afterwards with the same or a differently spelled path.
[<Fact>]
let ``a failure blocks the management directory for the whole process`` () = withFixture false (fun fixture ->
    let faults = Faults(Fault = "prepare")
    Assert.True((FormalBoundary(faulty fixture faults).Execute(fixture.Next "op-1")).IsNone, "prepare was not refused")
    faults.Fault <- ""
    let calls = faults.Calls
    Assert.True((FormalBoundary(faulty fixture faults).Execute(fixture.Next "op-2")).IsNone, "a new boundary was not refused")
    let spelled = { faulty fixture faults with Directory = fixture.Management.ToUpperInvariant() + string Path.DirectorySeparatorChar }
    Assert.True((FormalBoundary(spelled).Execute(fixture.Next "op-2")).IsNone, "another spelling was not refused")
    Assert.True((calls = faults.Calls), "a blocked directory called a dependency")
    Assert.Equal(Some fixture.State, fixture.Service.Read()))

// GH-164 unit 16: a junction used as the management directory is not held as a guard.
[<Fact>]
let ``management guard refuses a junction`` () = withFixture false (fun fixture ->
    let junction = fixture.Management + "-junction"
    let started = Diagnostics.Process.Start(Diagnostics.ProcessStartInfo("cmd.exe", sprintf "/c mklink /J \"%s\" \"%s\"" junction fixture.Management, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true))
    started.WaitForExit()
    Assert.Equal(0, started.ExitCode)
    try
        Assert.True(Directory.Exists junction)
        Assert.True((ManagementGuard.Open(junction)).IsNone)
    finally Directory.Delete(junction))

// GH-164 unit 16: when another boundary of the same directory fails during an operation, the running one stops too.
[<Fact>]
let ``a failure of another boundary of the directory stops a running operation`` () = withFixture false (fun fixture ->
    let inner = fixture.Dependencies
    let mutable other = Some MeasurementHost.AnchorContract.Applied
    // The second boundary cannot take the lock the first one holds, so it fails and blocks the directory.
    let deps = { inner with Prepare = fun request -> other <- FormalBoundary(fixture.Dependencies).Execute(fixture.Next "op-2"); inner.Prepare request }
    Assert.Equal(None, FormalBoundary(deps).Execute(fixture.Next "op-1"))
    Assert.Equal(None, other)
    Assert.Equal(Some fixture.State, fixture.Service.Read()))

// GH-164 unit 16: the process-wide block follows the file identity of the management directory, so a failure seen under
// one spelling blocks every other spelling that opens the same directory: the `\\?\` prefix, the `\\localhost\C$` share,
// case and trailing separator changes and a parent junction. A junction as the directory itself is refused by the guard.
[<Fact>]
let ``a failure blocks every spelling of the management directory`` () =
    let aliases: (string * (string -> string)) list =
        [ "extended", (fun m -> @"\\?\" + m)
          "unc", (fun m -> sprintf @"\\localhost\%c$%s" m[0] (m.Substring 2))
          "case-separator", (fun m -> m.ToUpperInvariant() + string Path.DirectorySeparatorChar)
          "parent-junction", (fun m -> Path.Combine(Path.GetDirectoryName(m) + "-link", Path.GetFileName m)) ]
    let junction (management: string) =
        let parent = Path.GetDirectoryName management
        let link = parent + "-link"
        let started = Diagnostics.Process.Start(Diagnostics.ProcessStartInfo("cmd.exe", sprintf "/c mklink /J \"%s\" \"%s\"" link parent, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true))
        started.WaitForExit()
        Assert.Equal(0, started.ExitCode)
        link
    for name, alias in aliases do
        for aliasFirst in [ false; true ] do
            withFixture false (fun fixture ->
                let link = if name = "parent-junction" then Some (junction fixture.Management) else None
                try
                    let spelled = alias fixture.Management
                    Assert.True(Directory.Exists spelled, sprintf "%s: %s is not reachable" name spelled)
                    let faults = Faults(Fault = "prepare")
                    let failing = faulty fixture faults
                    let first = if aliasFirst then { failing with Directory = spelled } else failing
                    Assert.True((FormalBoundary(first).Execute(fixture.Next "op-1")).IsNone, sprintf "%s %b: prepare was not refused" name aliasFirst)
                    faults.Fault <- ""
                    let calls = faults.Calls
                    let clean = faulty fixture faults
                    let second = if aliasFirst then clean else { clean with Directory = spelled }
                    Assert.True((FormalBoundary(second).Execute(fixture.Next "op-2")).IsNone, sprintf "%s %b: another spelling was not refused" name aliasFirst)
                    Assert.True((calls = faults.Calls), sprintf "%s %b: a blocked directory called a dependency" name aliasFirst)
                    Assert.Equal(Some fixture.State, fixture.Service.Read())
                finally link |> Option.iter Directory.Delete)

[<Fact>]
let ``a failure before the identity is read still blocks the normalized path`` () =
    withFixture false (fun fixture ->
        let aside = fixture.Management + "-aside"
        Directory.Move(fixture.Management, aside)
        let faults = Faults()
        try
            Assert.True((FormalBoundary(faulty fixture faults).Execute(fixture.Next "op-1")).IsNone, "a missing directory was not refused")
        finally Directory.Move(aside, fixture.Management)
        let calls = faults.Calls
        let spelled = fixture.Management.ToUpperInvariant() + string Path.DirectorySeparatorChar
        Assert.True((FormalBoundary({ faulty fixture faults with Directory = spelled }).Execute(fixture.Next "op-2")).IsNone, "another spelling of the path was not refused")
        Assert.True((calls = faults.Calls), "a blocked path called a dependency")
        Assert.Equal(Some fixture.State, fixture.Service.Read()))

// Spellings of the local drive through IPv6 loopback administrative shares. They name no drive the resolved key can map
// to, so a boundary under them has no resolved key. Each is used only where this host reaches it.
let private loopbackAliases: (string * (string -> string)) list =
    let share (host: string) (m: string) = sprintf @"\\%s\%c$%s" host m[0] (m.Substring 2)
    [ "ipv6", share "[::1]"
      "ipv6-bare", share "::1"
      "ipv6-full", share "0:0:0:0:0:0:0:1"
      "ipv6-full-bracket", share "[0:0:0:0:0:0:0:1]"
      "ipv6-literal", share "0--1.ipv6-literal.net"
      "ipv6-unc-extended", (fun m -> @"\\?\UNC" + (share "[::1]" m).Substring 1) ]

// Remaining list item 18: a failure seen before the identity can be read (the directory is away) records the path under a
// spelling-independent key: the extended prefix and the local administrative share are removed and the deepest existing
// ancestor is resolved to its final path, so the other spellings, the parent junction included, are refused once the
// directory is back.
[<Fact>]
let ``a failure before the identity is read blocks every spelling of the path`` () =
    let aliases: (string * (string -> string)) list =
        [ "extended", (fun m -> @"\\?\" + m)
          "unc", (fun m -> sprintf @"\\localhost\%c$%s" m[0] (m.Substring 2))
          "unc-extended", (fun m -> sprintf @"\\?\UNC\localhost\%c$%s" m[0] (m.Substring 2))
          "parent-junction", (fun m -> Path.Combine(Path.GetDirectoryName(m) + "-link", Path.GetFileName m)) ]
    let junction (management: string) =
        let parent = Path.GetDirectoryName management
        let link = parent + "-link"
        let started = Diagnostics.Process.Start(Diagnostics.ProcessStartInfo("cmd.exe", sprintf "/c mklink /J \"%s\" \"%s\"" link parent, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true))
        started.WaitForExit()
        Assert.Equal(0, started.ExitCode)
        link
    // A loopback spelling is refused on its own (it has no resolved key), so it is used only after the failure.
    let cases =
        [ for name, alias in aliases do for aliasFirst in [ false; true ] -> name, alias, aliasFirst, false ] @
        [ for name, alias in loopbackAliases -> name, alias, false, true ]
    for name, alias, aliasFirst, optional in cases do
            withFixture false (fun fixture ->
                let link = if name = "parent-junction" then Some (junction fixture.Management) else None
                try
                    let spelled = alias fixture.Management
                    if optional && not (Directory.Exists spelled) then () else
                    let aside = fixture.Management + "-aside"
                    Directory.Move(fixture.Management, aside)
                    let faults = Faults()
                    try
                        let failing = faulty fixture faults
                        let first = if aliasFirst then { failing with Directory = spelled } else failing
                        Assert.True((FormalBoundary(first).Execute(fixture.Next "op-1")).IsNone, sprintf "%s %b: a missing directory was not refused" name aliasFirst)
                    finally Directory.Move(aside, fixture.Management)
                    Assert.True(Directory.Exists spelled, sprintf "%s: %s is not reachable" name spelled)
                    let calls = faults.Calls
                    let clean = faulty fixture faults
                    let second = if aliasFirst then clean else { clean with Directory = spelled }
                    Assert.True((FormalBoundary(second).Execute(fixture.Next "op-2")).IsNone, sprintf "%s %b: another spelling of the path was not refused" name aliasFirst)
                    Assert.True((calls = faults.Calls), sprintf "%s %b: a blocked path called a dependency" name aliasFirst)
                    Assert.Equal(Some fixture.State, fixture.Service.Read())
                finally link |> Option.iter Directory.Delete)

// Remaining list item 18: the identity keys still block a directory that was moved after the failure, which no path key
// reaches: the identity the path opened when the failure came before the guard was held ("path"), and the identity of the
// held guard when the directory was away at the start ("guard").
[<Fact>]
let ``a failure blocks the moved directory by its identity`` () =
    for case in [ "path"; "guard" ] do
        withFixture false (fun fixture ->
            let faults = Faults(Fault = (if case = "guard" then "prepare" else ""))
            let failing = faulty fixture faults
            let source = failing.Qualification
            let aside = fixture.Management + "-aside"
            if case = "guard" then Directory.Move(fixture.Management, aside)
            let qualification =
                { new IQualificationSource with
                    member _.Record() =
                        if case = "path" then raise (IOException "record")
                        if Directory.Exists aside then Directory.Move(aside, fixture.Management)
                        source.Record()
                    member _.Trust() = source.Trust()
                    member _.Observe() = source.Observe() }
            try
                Assert.True((FormalBoundary({ failing with Qualification = qualification }).Execute(fixture.Next "op-1")).IsNone, sprintf "%s: the failure was not refused" case)
            finally if Directory.Exists aside then Directory.Move(aside, fixture.Management)
            if case = "guard" then Assert.True(faults.Stage = "prepare", sprintf "the boundary stopped before prepare (%s)" faults.Stage)
            let moved = fixture.Management + "-moved"
            Directory.Move(fixture.Management, moved)
            faults.Fault <- ""
            let calls = faults.Calls
            let mutable reads = 0
            let counted =
                { new IQualificationSource with
                    member _.Record() = reads <- reads + 1; source.Record()
                    member _.Trust() = reads <- reads + 1; source.Trust()
                    member _.Observe() = reads <- reads + 1; source.Observe() }
            Assert.True((FormalBoundary({ faulty fixture faults with Directory = moved; Qualification = counted }).Execute(fixture.Next "op-2")).IsNone, sprintf "%s: the moved directory was not refused" case)
            Assert.True((calls = faults.Calls && reads = 0), sprintf "%s: a blocked directory called a dependency" case)
            Directory.Move(moved, fixture.Management))

// Remaining list item 18 (review of #310): a spelling with no resolved key (an IPv6 loopback share, a drive that does not
// exist) is refused before any dependency is called, by the boundary and by the session. Like any refusal it blocks the
// keys it has, so when the identity of the directory can be read under that spelling the directory itself is blocked too.
[<Fact>]
let ``a spelling without a resolved key is refused before any dependency`` () =
    let used = DriveInfo.GetDrives() |> Array.map (fun d -> Char.ToUpperInvariant d.Name[0]) |> Set.ofArray
    let missing = [ 'Q' .. 'Z' ] |> List.tryFind (fun letter -> not (used.Contains letter)) |> Option.map (fun letter -> sprintf @"%c:\morph-missing-%s\management" letter (Guid.NewGuid().ToString("N")))
    let cases = [ for name, alias in loopbackAliases -> name, Some alias ] @ (missing |> Option.map (fun path -> "missing-drive", Some (fun (_: string) -> path)) |> Option.toList)
    let mutable checkedCases = 0
    for name, alias in cases do
        withFixture false (fun fixture ->
            let spelled = alias.Value fixture.Management
            if name <> "missing-drive" && not (Directory.Exists spelled) then () else
            checkedCases <- checkedCases + 1
            let faults = Faults()
            let mutable reads = 0
            let source = fixture.Source
            let counted =
                { new IQualificationSource with
                    member _.Record() = reads <- reads + 1; source.Record()
                    member _.Trust() = reads <- reads + 1; source.Trust()
                    member _.Observe() = reads <- reads + 1; source.Observe() }
            // The session first: the boundary's refusal below blocks the keys it has, which would hide the session's check.
            match FormalSession.Open(spelled, counted) with
            | Some session -> (session :> IDisposable).Dispose(); Assert.Fail(sprintf "%s: the session was opened" name)
            | None -> ()
            Assert.True((reads = 0), sprintf "%s: the session read the qualification" name)
            let deps = { faulty fixture faults with Directory = spelled; Qualification = counted }
            Assert.True((FormalBoundary(deps).Execute(fixture.Next "op-1")).IsNone, sprintf "%s: the boundary was not refused" name)
            Assert.True((faults.Calls = 0 && reads = 0), sprintf "%s: an unresolved spelling called a dependency" name))
    // The fixture runs only on Windows; elsewhere no case runs and nothing is checked.
    if OperatingSystem.IsWindows() then Assert.True(checkedCases > 0, "no spelling without a resolved key was reachable")

// Remaining list item 18: the normalized path key blocks a spelling even after it opens another directory (its parent
// junction is retargeted), where neither the resolved key nor the identity keys reach.
[<Fact>]
let ``a failure blocks its spelling after the spelling opens another directory`` () =
    withFixture false (fun fixture ->
        let parent = Path.GetDirectoryName fixture.Management
        let link = parent + "-retarget"
        let elsewhere = parent + "-elsewhere"
        Directory.CreateDirectory(Path.Combine(elsewhere, Path.GetFileName fixture.Management)) |> ignore
        let mklink (target: string) =
            let started = Diagnostics.Process.Start(Diagnostics.ProcessStartInfo("cmd.exe", sprintf "/c mklink /J \"%s\" \"%s\"" link target, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true))
            started.WaitForExit()
            Assert.Equal(0, started.ExitCode)
        mklink parent
        try
            let spelled = Path.Combine(link, Path.GetFileName fixture.Management)
            let faults = Faults(Fault = "prepare")
            Assert.True((FormalBoundary({ faulty fixture faults with Directory = spelled }).Execute(fixture.Next "op-1")).IsNone, "prepare was not refused")
            Directory.Delete link
            mklink elsewhere
            faults.Fault <- ""
            let calls = faults.Calls
            let mutable reads = 0
            let source = fixture.Source
            let counted =
                { new IQualificationSource with
                    member _.Record() = reads <- reads + 1; source.Record()
                    member _.Trust() = reads <- reads + 1; source.Trust()
                    member _.Observe() = reads <- reads + 1; source.Observe() }
            let respelled = Path.Combine(link, ".", Path.GetFileName fixture.Management) + string Path.DirectorySeparatorChar
            Assert.True((FormalBoundary({ faulty fixture faults with Directory = respelled; Qualification = counted }).Execute(fixture.Next "op-2")).IsNone, "the retargeted spelling was not refused")
            Assert.True((calls = faults.Calls && reads = 0), "a blocked spelling called a dependency")
        finally
            if Directory.Exists link then Directory.Delete link
            try Directory.Delete(elsewhere, true) with _ -> ())

[<Fact>]
let ``a failure blocks the identity of the held guard`` () =
    withFixture false (fun fixture ->
        // The directory is away when the boundary starts, so only the held guard can give its identity.
        let aside = fixture.Management + "-aside"
        Directory.Move(fixture.Management, aside)
        let faults = Faults(Fault = "prepare")
        let failing = faulty fixture faults
        let source = failing.Qualification
        let returning =
            { new IQualificationSource with
                member _.Record() = (if Directory.Exists aside then Directory.Move(aside, fixture.Management)); source.Record()
                member _.Trust() = source.Trust()
                member _.Observe() = source.Observe() }
        try
            Assert.True((FormalBoundary({ failing with Qualification = returning }).Execute(fixture.Next "op-1")).IsNone, "prepare was not refused")
        finally if Directory.Exists aside then Directory.Move(aside, fixture.Management)
        Assert.True(faults.Stage = "prepare", sprintf "the boundary stopped before prepare (%s)" faults.Stage)
        faults.Fault <- ""
        let calls = faults.Calls
        let spelled = @"\\?\" + fixture.Management
        Assert.True((FormalBoundary({ faulty fixture faults with Directory = spelled }).Execute(fixture.Next "op-2")).IsNone, "another spelling of the guard was not refused")
        Assert.True((calls = faults.Calls), "a blocked guard called a dependency")
        Assert.Equal(Some fixture.State, fixture.Service.Read()))

// GH-164 remaining item 9 (unit 2b): the service and observer public keys the boundary checks come from trust chain key
// registrations, and the boundary holds no private key of either.
let private peerLedger (root: ECDsa) (observer: ECDsa) (keys: (string * TrustKey) list) =
    let genesis: LogHead = { Sequence = 0L; Hash = String.replicate 64 "b" }
    let ledger = MeasurementHost.KeyTrust.start "root" (publicKeyHex root) "observer" (publicKeyHex observer) genesis |> Option.get
    let head: LogHead = { Sequence = 2L; Hash = String.replicate 64 "d" }
    { ledger with Head = head; Keys = Map.ofList keys }

let private registered (role: string) (key: ECDsa) (at: int64) (revoked: int64 option) : TrustKey =
    { Role = role; PublicKey = publicKeyHex key; RegisteredAt = at; RevokedAt = revoked }

[<Fact>]
let ``peer keys come from the registered service key and the genesis observer key`` () =
    use root = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    use service = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    use approver = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let ledger = peerLedger root observer [ "service", registered "service" service 1L None; "approver", registered "approver" approver 1L None ]
    let peers = peerKeysOf ledger "service" |> Option.map (fun p -> p.ServiceKeyId, p.ServicePublicKey, p.ObserverKeyId, p.ObserverPublicKey)
    Assert.Equal(Some ("service", publicKeyHex service, "observer", publicKeyHex observer), peers)
    // A registration through the head is enough: registered at the head and revoked after it.
    let atHead = peerLedger root observer [ "service", registered "service" service 2L (Some 3L) ]
    Assert.Equal(Some "service", peerKeysOf atHead "service" |> Option.map (fun p -> p.ServiceKeyId))

[<Fact>]
let ``peer keys refuse a service key that is not a valid service registration`` () =
    use root = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    use service = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    use approver = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let valid = peerLedger root observer [ "service", registered "service" service 1L None; "approver", registered "approver" approver 1L None ]
    let cases =
        [ "unknown", (fun () -> peerKeysOf valid "other")
          "role", (fun () -> peerKeysOf valid "approver")
          "observer id", (fun () -> peerKeysOf valid "observer")
          "root id", (fun () -> peerKeysOf valid "root")
          "blank", (fun () -> peerKeysOf valid " ")
          "padded", (fun () -> peerKeysOf valid " service")
          "null id", (fun () -> peerKeysOf valid null)
          "null ledger", (fun () -> peerKeysOf (Unchecked.defaultof<_>) "service")
          "revoked", (fun () -> peerKeysOf (peerLedger root observer [ "service", registered "service" service 1L (Some 2L) ]) "service")
          "later", (fun () -> peerKeysOf (peerLedger root observer [ "service", registered "service" service 3L None ]) "service")
          "observer point", (fun () -> peerKeysOf (peerLedger root observer [ "service", registered "service" observer 1L None ]) "service")
          "bad point", (fun () -> peerKeysOf { valid with Keys = valid.Keys.Add("service", { valid.Keys["service"] with PublicKey = "04" + String.replicate 128 "0" }) } "service")
          "bad observer", (fun () -> peerKeysOf { valid with ObserverKey = "04" } "service")
          // Ledgers the trust chain replay does not build, so each check stands on its own.
          "observer id registered", (fun () -> peerKeysOf (peerLedger root observer [ "observer", registered "service" service 1L None ]) "observer")
          "padded registered", (fun () -> peerKeysOf (peerLedger root observer [ " service", registered "service" service 1L None ]) " service")
          "blank observer id", (fun () -> peerKeysOf { valid with ObserverKeyId = " " } "service") ]
    let accepted = cases |> List.filter (fun (_, read) -> (try (read ()).IsSome with _ -> true)) |> List.map fst
    Assert.Equal<string list>([], accepted)
    Assert.True((peerKeysOf valid "service").IsSome)

[<Fact>]
let ``peer keys hold no private key`` () =
    let flags = Reflection.BindingFlags.Instance ||| Reflection.BindingFlags.Public ||| Reflection.BindingFlags.NonPublic
    let held =
        [ for f in typeof<PeerKeys>.GetFields(flags) -> f.Name, f.FieldType
          for p in typeof<PeerKeys>.GetProperties(flags) -> p.Name, p.PropertyType ]
    Assert.NotEmpty(held)
    Assert.Equal<string list>([], held |> List.filter (fun (_, t) -> t <> typeof<string>) |> List.map fst)
