module MeasurementHost.AnchorAuditTests

open System
open System.IO
open System.Security.Cryptography
open System.Text.Json
open Xunit
open MeasurementHost.AnchorRecord
open MeasurementHost.AnchorService
open MeasurementHost.ObserverDirectory
open MeasurementHost.KeyTrust
open MeasurementHost.ObserverSigner
open MeasurementHost.AnchorAudit
open MeasurementHost.KeyTrustTests

// Unit 13 test doubles: P-256 test keys generated per run, local directory chains and an in-memory checkpoint store.
// The scenario writes every chain through the real signer; tampering edits a copy of the directories.

/// A test binding: the registry head is the anchor's sequence and hash, the barrier head is a fixed test value.
type private TestBinding(barrier: LogHead) =
    interface IHostChainBinding with
        member _.Binds(anchor, host) = host.Registry = { Sequence = anchor.Sequence; Hash = anchor.Hash } && host.Barrier = barrier

let private barrierHead: LogHead = { Sequence = 3L; Hash = String.replicate 64 "e" }

let private entryPath (directory: string) (sequence: int64) = Path.Combine(directory, sequence.ToString("D20"), "entry")
let private readWire (directory: string) (sequence: int64) = let bytes = File.ReadAllBytes(entryPath directory sequence) in bytes[..bytes.Length - 33]
let private writeWire (directory: string) (sequence: int64) (wire: byte array) =
    Directory.CreateDirectory(Path.GetDirectoryName(entryPath directory sequence)) |> ignore
    File.WriteAllBytes(entryPath directory sequence, Array.append wire (SHA256.HashData wire))
let private hashHex (bytes: byte array) = SHA256.HashData bytes |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()
let private lastSequence (directory: string) =
    Directory.GetDirectories(directory) |> Array.map (fun d -> Int64.Parse(Path.GetFileName d)) |> Array.fold max 0L
let private headOf (directory: string) : LogHead =
    let sequence = lastSequence directory
    { Sequence = sequence; Hash = hashHex (readWire directory sequence) }

type private AuditFixture(root: string) =
    let observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let service = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let runner = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let approver = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let approver2 = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let recovery = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let hostKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let hostKey2 = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
    let live = Path.Combine(root, "live")
    let dirs = [ "log"; "prepared"; "resolutions"; "trust" ] |> List.map (fun name -> name, Path.Combine(live, name)) |> Map.ofList
    do for d in dirs.Values do Directory.CreateDirectory(d) |> ignore
    let checkpoints = MemoryChainCheckpoints()
    let mutable now = 1_800_000_000_000L
    let mutable state = initial
    let prepared = PreparedLog(DirectoryLog(dirs["prepared"]), "host", "install", observer, "observer", runner, "runner")
    let trust = TrustChain(DirectoryLog(dirs["trust"]), "host", "install", observer, "observer", "root", recovery, (fun () -> now, now), checkpoints)
    let signer = Signer(DirectoryLog(dirs["log"]), initial, observer, "observer", service, "service", prepared = prepared, trust = trust, chainCheckpoints = checkpoints, resolutions = DirectoryLog(dirs["resolutions"]))
    let encodeState (value: AnchorState) = Convert.ToBase64String(encodeAnchorState value)
    // Each applied step moves the anchor one sequence on, alternating its hash.
    let nextState (value: AnchorState) = { value with Sequence = value.Sequence + 1L; Hash = (if value.Hash = String.replicate 64 "b" then String.replicate 64 "c" else String.replicate 64 "b") }
    member _.Observer = observer
    member _.Service = service
    member _.Approver = approver
    member _.Approver2 = approver2
    member _.Recovery = recovery
    member _.HostKey = hostKey
    member _.HostKey2 = hostKey2
    member _.Signer = signer
    member _.Prepared = prepared
    member _.Trust = trust
    member _.Checkpoints = checkpoints
    member _.Dir(name: string) = dirs[name]
    member _.Now with get () = now and set value = now <- value
    member _.State = state
    member _.Keys: AuditKeys =
        { Observer = observer; ObserverKeyId = "observer"; Service = service; ServiceKeyId = "service"; Runner = runner; RunnerKeyId = "runner"
          Root = recovery; RootKeyId = "root"; Revocation = null; RevocationKeyId = ""; RevocableKeys = Set.empty }
    member _.Ledger() = signer.TrustLedger() |> Option.get
    member this.Register(key: ECDsa, keyId: string, registered: string, role: string, publicKey: ECDsa) =
        let ledger = this.Ledger()
        let record: KeyRegistration = { RegisteredKeyId = registered; Role = role; PublicKey = publicKeyHex publicKey; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = keyId }
        signer.RegisterKey(record, sign key (encodeKeyRegistration record))
    member this.Revoke(key: ECDsa, keyId: string, revoked: string, reason: string) =
        let ledger = this.Ledger()
        let record: KeyRevocation = { RevokedKeyId = revoked; Reason = reason; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = keyId }
        signer.RevokeKey(record, sign key (encodeTrustRevocation record 0L), 0L)
    member _.PrepareOp(operation: string) =
        let next = nextState state
        let record: PreparedRequest = { HostId = "host"; InstallId = "install"; OperationId = operation; RequestHash = casRequestHash "host" "install" operation (encodeState state) (encodeState next); RunnerProcess = "process-1"; KeyId = "runner" }
        Assert.True((prepared.Prepare(record, sign runner (encodePreparedRequest record))).IsSome)
    /// The decision record the service would sign for the next applied step.
    member _.DecisionRecord(operation: string, head: LogHead) : Record * AnchorState =
        let next = nextState state
        { HostId = "host"; InstallId = "install"; OperationId = operation; KeyId = "service"; Expected = encodeState state; Requested = encodeState next; Decision = "applied"; Sequence = head.Sequence + 1L; PreviousHash = head.Hash; ServiceGeneration = 1L }, next
    member this.Decide(operation: string) =
        let record, next = this.DecisionRecord(operation, signer.Head() |> Option.get)
        let logged = signer.Append(record, sign service (encode record)) |> Option.get
        state <- next
        signer.ReadDecision(logged.Sequence) |> Option.get
    member _.ApproveEvidence(e: ApprovalEvidence) =
        let receipt = signer.ReceivePlan(encodeApprovalEvidence e) |> Option.get
        if e.Action = "restore-plan" || e.Action = "fence-release" then now <- now + RequiredGap
        let ledger = signer.TrustLedger() |> Option.get
        let approval: PlanApproval = { Action = receipt.Action; RecoveryId = receipt.RecoveryId; PlanHash = receipt.PlanHash; ReceiptSequence = receipt.Sequence; ReceiptHash = ledger.Heads[receipt.Sequence]; KeyId = "approver" }
        Assert.True(signer.ApprovePlan(approval, sign approver (encodePlanApproval approval)))
    /// Resolves every unresolved operation of process-1 with a waited restore plan.
    member this.ResolveAll() =
        let ids = signer.Unresolved("process-1") |> Option.get |> List.sort
        let log = signer.Head() |> Option.get
        let preparedHead = prepared.Head() |> Option.get
        let chain = signer.ResolutionHead() |> Option.get
        let record: ProcessResolution = { HostId = "host"; RunnerProcess = "process-1"; ResolvedOperationIds = ids; PreparedSequence = preparedHead.Sequence; PreparedHash = preparedHead.Hash; LogSequence = log.Sequence; LogHash = log.Hash; Sequence = chain.Sequence + 1L; PreviousHash = chain.Hash; KeyId = "approver" }
        this.ApproveEvidence { Action = "restore-plan"; RecoveryId = "recovery-" + Guid.NewGuid().ToString("N"); FenceId = "fence-1"; FenceGeneration = 1L; Cites = 0L
                               SubjectHash = resolutionHash record; OperationIds = ids; DetailHashes = []; ExpiresAt = now + 10L * WaitMilliseconds }
        Assert.True(signer.Resolve(record, sign approver (encodeProcessResolution record)))
    /// Generation, service key, the approver, two prepared operations (one decided, one sealed), their resolution and a host key rotation.
    member this.Build() =
        Assert.True((signer.StartGeneration(signer.Head() |> Option.get, 1L)).IsSome)
        Assert.True(signer.RegisterServiceKey())
        Assert.True(this.Register(recovery, "root", "approver", "approver", approver))
        this.PrepareOp "op-1"
        this.PrepareOp "op-2"
        this.Decide "op-1" |> ignore
        Assert.True(signer.Seal "op-2")
        this.ResolveAll()
        Assert.True(this.Register(approver, "approver", "host-1", "host", hostKey))
    /// Copies the four chains as they are now; the audit reads only copies.
    member _.Copy(name: string) : AuditCopy =
        let target = Path.Combine(root, name)
        for KeyValue(chain, source) in dirs do
            for entry in Directory.GetDirectories(source) do
                let destination = Path.Combine(target, chain, Path.GetFileName entry)
                Directory.CreateDirectory(destination) |> ignore
                File.Copy(Path.Combine(entry, "entry"), Path.Combine(destination, "entry"))
            Directory.CreateDirectory(Path.Combine(target, chain)) |> ignore
        { DecisionLog = Path.Combine(target, "log"); Prepared = Path.Combine(target, "prepared"); Resolutions = Path.Combine(target, "resolutions"); Trust = Path.Combine(target, "trust") }
    member _.SignedAnchor(value: AnchorState) = let bytes = encodeAnchorState value in bytes, sign service bytes
    /// The audit input for a copy with the current anchor, host heads and retained checkpoints.
    member this.Input(copy: AuditCopy) : AuditInput =
        let anchor, signature = this.SignedAnchor(state)
        { Copy = copy; Initial = initial; Keys = this.Keys; ServiceAnchor = anchor; ServiceAnchorSignature = signature
          Host = { HostId = "host"; InstallId = "install"; Registry = { Sequence = state.Sequence; Hash = state.Hash }; Barrier = barrierHead }
          Checkpoints = [ signer.Checkpoint() |> Option.get ]; ChainCheckpoints = checkpoints.Saved |> Map.toList |> List.map snd }
    interface IDisposable with
        member _.Dispose() = for key in [ observer; service; runner; approver; approver2; recovery; hostKey; hostKey2 ] do key.Dispose()

let private withAudit (action: AuditFixture -> unit) =
    let root = Path.Combine(Path.GetTempPath(), "morph-audit-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use fixture = new AuditFixture(root)
        fixture.Build()
        action fixture
    finally Directory.Delete(root, true)

let private run (input: AuditInput) = audit (TestBinding(barrierHead)) input
let private passes (input: AuditInput) =
    let result = run input
    Assert.True(result.Passed, sprintf "unexpected result: %A" result.Failures)
let private refused (input: AuditInput) = Assert.False((run input).Passed)
let private refusedWith (code: string) (input: AuditInput) =
    let result = run input
    Assert.False(result.Passed)
    Assert.Contains(code, result.Failures)

/// Re-signs a decision log entry body with the observer key and writes it at its sequence.
let private writeDecisionEntry (fixture: AuditFixture) (directory: string) (previous: LogHead) (event: Event) =
    let body = encodeBody previous "observer" event
    let wire = Array.append body (sign fixture.Observer body)
    writeWire directory (previous.Sequence + 1L) wire
    ({ Sequence = previous.Sequence + 1L; Hash = hashHex wire }: LogHead)

/// A decision log checkpoint over the copy's last entry, signed with the observer key.
let private checkpointOf (fixture: AuditFixture) (directory: string) : SignedCheckpoint =
    let head = headOf directory
    let record: Checkpoint = { Sequence = head.Sequence; Hash = head.Hash; KeyId = "observer" }
    { Record = record; Signature = sign fixture.Observer (encodeCheckpoint record) }

/// Writes an observer-signed trust chain entry after the copy's last entry.
let private writeTrustEntry (fixture: AuditFixture) (directory: string) (observedAt: int64) (serverAt: int64) (cited: RotationHeads option) (event: TrustEvent) =
    let previous = headOf directory
    let body = trustEntryBody "observer" previous observedAt serverAt cited event
    writeWire directory (previous.Sequence + 1L) (Array.append body (sign fixture.Observer body))

/// Writes an observer-signed host key rotation marker after the copy's prepared head, naming the next entry of `trust`.
let private writeMarker (fixture: AuditFixture) (prepared: string) (trust: string) (shift: int64) : LogHead =
    let previous = if lastSequence prepared = 0L then failwith "the prepared chain is empty" else headOf prepared
    let trustHead = headOf trust
    let body = canonical "prepared-rotation" [ "observerKeyId", Text "observer"; "sequence", Number (previous.Sequence + 1L); "previousHash", Text previous.Hash
                                               "trustSequence", Number (trustHead.Sequence + 1L + shift); "trustPreviousHash", Text trustHead.Hash ]
    let wire = Array.append body (sign fixture.Observer body)
    writeWire prepared (previous.Sequence + 1L) wire
    { Sequence = previous.Sequence + 1L; Hash = hashHex wire }

/// Re-signs entry `sequence` of a chain copy with `key` and keeps its body.
let private resign (key: ECDsa) (directory: string) (sequence: int64) =
    let wire = readWire directory sequence
    let body = wire[..wire.Length - 65]
    writeWire directory sequence (Array.append body (sign key body))

let private lastObservedAt (directory: string) =
    use doc = JsonDocument.Parse(readWire directory (lastSequence directory) |> fun wire -> wire[..wire.Length - 65])
    doc.RootElement.GetProperty("observedAt").GetInt64()

// GH-164 unit 13: a copy written by the real signer recomputes to the same anchor, heads and checkpoints.
// The host chain binding is left to unit 14, so the default binding refuses.
[<Fact>]
let ``audit passes a consistent copy and refuses host chains by default`` () = withAudit (fun fixture ->
    let input = fixture.Input(fixture.Copy "copy")
    passes input
    let result = audit (RefusingHostChainBinding()) input
    Assert.False(result.Passed)
    Assert.Equal<string list>([ "host-chains" ], result.Failures)
    refusedWith "host-chains" { input with Host = { input.Host with Barrier = { barrierHead with Sequence = 4L } } }
    refusedWith "host-chains" { input with Host = { input.Host with HostId = "other" } }
    refusedWith "input" { input with Copy = { input.Copy with Trust = input.Copy.DecisionLog } })

[<Fact>]
let ``audit refuses a deleted or reordered decision log entry`` () = withAudit (fun fixture ->
    let deleted = fixture.Copy "deleted"
    Directory.Delete(Path.GetDirectoryName(entryPath deleted.DecisionLog 2L), true)
    refused (fixture.Input deleted)
    let tail = fixture.Copy "tail"
    Directory.Delete(Path.GetDirectoryName(entryPath tail.DecisionLog (lastSequence tail.DecisionLog)), true)
    refused (fixture.Input tail)
    let swapped = fixture.Copy "swapped"
    let second, third = readWire swapped.DecisionLog 2L, readWire swapped.DecisionLog 3L
    writeWire swapped.DecisionLog 2L third
    writeWire swapped.DecisionLog 3L second
    refusedWith "decision-log" (fixture.Input swapped))

[<Fact>]
let ``audit refuses an earlier snapshot against later checkpoints and anchor`` () = withAudit (fun fixture ->
    let earlier = fixture.Copy "earlier"
    fixture.PrepareOp "op-3"
    fixture.Decide "op-3" |> ignore
    let input = { fixture.Input(fixture.Copy "later") with Copy = earlier }
    let result = run input
    Assert.False(result.Passed)
    Assert.Contains("checkpoint-not-contained", result.Failures)
    Assert.Contains("anchor-mismatch", result.Failures)
    passes (fixture.Input(fixture.Copy "current")))

[<Fact>]
let ``audit refuses a tampered service signature under a valid observer signature`` () = withAudit (fun fixture ->
    fixture.PrepareOp "op-3"
    let entry = fixture.Decide "op-3"
    let copy = fixture.Copy "tampered"
    let signature = Array.copy entry.Signature
    signature[5] <- signature[5] ^^^ 1uy
    writeDecisionEntry fixture copy.DecisionLog entry.Previous (Event.Decision (encode entry.Record, signature)) |> ignore
    refusedWith "decision-log" (fixture.Input copy)
    // Control: the same rewrite with the original signature is the original entry.
    let control = fixture.Copy "control"
    writeDecisionEntry fixture control.DecisionLog entry.Previous (Event.Decision (encode entry.Record, entry.Signature)) |> ignore
    passes { fixture.Input control with Checkpoints = [ checkpointOf fixture control.DecisionLog ] })

[<Fact>]
let ``audit refuses a decision for a sealed operation`` () = withAudit (fun fixture ->
    let copy = fixture.Copy "sealed"
    let head = headOf copy.DecisionLog
    let record, _ = fixture.DecisionRecord("op-2", head)
    writeDecisionEntry fixture copy.DecisionLog head (Event.Decision (encode record, sign fixture.Service (encode record))) |> ignore
    refusedWith "decision-log" (fixture.Input copy)
    // Control: the same forged entry for a prepared operation that was never sealed replays.
    fixture.PrepareOp "op-4"
    let control = fixture.Copy "control"
    let record, next = fixture.DecisionRecord("op-4", head)
    writeDecisionEntry fixture control.DecisionLog head (Event.Decision (encode record, sign fixture.Service (encode record))) |> ignore
    let anchor, signature = fixture.SignedAnchor next
    let input = { fixture.Input control with ServiceAnchor = anchor; ServiceAnchorSignature = signature; Host = { fixture.Input(control).Host with Registry = { Sequence = next.Sequence; Hash = next.Hash } } }
    passes input)

[<Fact>]
let ``audit refuses retained checkpoints the log does not contain`` () = withAudit (fun fixture ->
    let input = fixture.Input(fixture.Copy "copy")
    let saved = input.Checkpoints.Head
    let fork = { saved.Record with Hash = String.replicate 64 "f" }
    refusedWith "checkpoint-not-contained" { input with Checkpoints = [ saved; { Record = fork; Signature = sign fixture.Observer (encodeCheckpoint fork) } ] }
    refusedWith "checkpoint-signature" { input with Checkpoints = [ { saved with Signature = sign fixture.Service (encodeCheckpoint saved.Record) } ] }
    refusedWith "checkpoint-missing" { input with Checkpoints = [] }
    // A checkpoint store rolled back together with the log is caught by a longer copy retained elsewhere.
    let older = fixture.Copy "older"
    let olderCheckpoint = fixture.Signer.Checkpoint() |> Option.get
    fixture.PrepareOp "op-3"
    fixture.Decide "op-3" |> ignore
    let later = fixture.Signer.Checkpoint() |> Option.get
    let rolledBack = { fixture.Input older with Checkpoints = [ olderCheckpoint ] }
    refusedWith "anchor-mismatch" rolledBack
    refusedWith "checkpoint-not-contained" { rolledBack with Checkpoints = [ olderCheckpoint; later ] })

[<Fact>]
let ``audit refuses a trust chain cut below a checkpoint retained elsewhere`` () = withAudit (fun fixture ->
    let older = fixture.Copy "older"
    let olderTrust = fixture.Checkpoints.Saved["trust"]
    Assert.True(fixture.Register(fixture.Recovery, "root", "approver-2", "approver", fixture.Approver2))
    let input = fixture.Input(fixture.Copy "later")
    passes input
    let laterTrust = fixture.Checkpoints.Saved["trust"]
    let resolution = fixture.Checkpoints.Saved["resolution"]
    // The trust chain and one checkpoint store rolled back together: only a longer retained copy shows it.
    passes { input with Copy = { input.Copy with Trust = older.Trust }; ChainCheckpoints = [ olderTrust; resolution ] }
    refusedWith "trust-chain" { input with Copy = { input.Copy with Trust = older.Trust }; ChainCheckpoints = [ olderTrust; laterTrust; resolution ] }
    let fork = { laterTrust.Head with Hash = String.replicate 64 "f" }
    refusedWith "chain-checkpoint-not-contained" { input with ChainCheckpoints = [ laterTrust; resolution; { Head = { fork with Sequence = fork.Sequence - 1L }; Signature = sign fixture.Observer (encodeChainCheckpoint { fork with Sequence = fork.Sequence - 1L }) } ] }
    refusedWith "chain-checkpoint-signature" { input with ChainCheckpoints = [ laterTrust; resolution; { laterTrust with Signature = sign fixture.Service (encodeChainCheckpoint laterTrust.Head) } ] }
    let truncated = fixture.Copy "truncated"
    Directory.Delete(Path.GetDirectoryName(entryPath truncated.Resolutions 1L), true)
    refusedWith "resolution-chain" (fixture.Input truncated))

[<Fact>]
let ``audit refuses an approval before the wait and passes one after it`` () = withAudit (fun fixture ->
    let evidence = encodeApprovalEvidence { Action = "restore-plan"; RecoveryId = "recovery-late"; FenceId = "fence-1"; FenceGeneration = 1L; Cites = 0L
                                            SubjectHash = String.replicate 64 "d"; OperationIds = [ "op-9" ]; DetailHashes = []; ExpiresAt = fixture.Now + 10L * WaitMilliseconds }
    let receipt = fixture.Signer.ReceivePlan(evidence) |> Option.get
    let ledger = fixture.Ledger()
    let approval: PlanApproval = { Action = receipt.Action; RecoveryId = receipt.RecoveryId; PlanHash = receipt.PlanHash; ReceiptSequence = receipt.Sequence; ReceiptHash = ledger.Heads[receipt.Sequence]; KeyId = "approver" }
    let event = Approved (approval, sign fixture.Approver (encodePlanApproval approval), fixture.Signer.Head() |> Option.get)
    let early = fixture.Copy "early"
    let at = receipt.ObservedAt + RequiredGap - 1L
    writeTrustEntry fixture early.Trust at at None event
    refusedWith "trust-chain" (fixture.Input early)
    let waited = fixture.Copy "waited"
    writeTrustEntry fixture waited.Trust (at + 1L) (at + 1L) None event
    passes (fixture.Input waited))

[<Fact>]
let ``audit refuses a signature by a key after its revocation`` () = withAudit (fun fixture ->
    Assert.True(fixture.Register(fixture.Recovery, "root", "approver-2", "approver", fixture.Approver2))
    Assert.True(fixture.Revoke(fixture.Recovery, "root", "approver-2", "rotation"))
    let ledger = fixture.Ledger()
    let registration signerId : KeyRegistration = { RegisteredKeyId = "service-2"; Role = "service"; PublicKey = publicKeyHex fixture.HostKey2; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = signerId }
    let at = lastObservedAt (fixture.Dir "trust") + 1L
    let revoked = fixture.Copy "revoked"
    let byRevoked = registration "approver-2"
    writeTrustEntry fixture revoked.Trust at at None (Registered (byRevoked, sign fixture.Approver2 (encodeKeyRegistration byRevoked)))
    refusedWith "trust-chain" (fixture.Input revoked)
    let valid = fixture.Copy "valid"
    let byValid = registration "approver"
    writeTrustEntry fixture valid.Trust at at None (Registered (byValid, sign fixture.Approver (encodeKeyRegistration byValid)))
    passes (fixture.Input valid))

[<Fact>]
let ``audit refuses a recorded server time outside d`` () = withAudit (fun fixture ->
    let ledger = fixture.Ledger()
    let record: KeyRegistration = { RegisteredKeyId = "service-2"; Role = "service"; PublicKey = publicKeyHex fixture.HostKey2; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = "approver" }
    let event = Registered (record, sign fixture.Approver (encodeKeyRegistration record))
    let at = lastObservedAt (fixture.Dir "trust") + 1L
    let skewed = fixture.Copy "skewed"
    writeTrustEntry fixture skewed.Trust at (at + SkewMilliseconds + 1L) None event
    refusedWith "trust-chain" (fixture.Input skewed)
    let edge = fixture.Copy "edge"
    writeTrustEntry fixture edge.Trust at (at - SkewMilliseconds) None event
    passes (fixture.Input edge)
    // The resolution chain records the server time too. The rewritten entry gets a checkpoint over its new head.
    let resolutionAt (name: string) (shift: int64) =
        let copy = fixture.Copy name
        let wire = readWire copy.Resolutions 1L
        let body = Text.Encoding.UTF8.GetString(wire[..wire.Length - 65])
        use doc = JsonDocument.Parse(body)
        let root = doc.RootElement
        let observedAt = root.GetProperty("observedAt").GetInt64()
        let stamp = root.GetProperty("serverAt").GetInt64()
        let changed = Text.Encoding.UTF8.GetBytes(body.Replace(sprintf "\"serverAt\":%d" stamp, sprintf "\"serverAt\":%d" (observedAt + shift)))
        writeWire copy.Resolutions 1L (Array.append changed (sign fixture.Observer changed))
        let resolution = signChainCheckpoint fixture.Observer "observer" "resolution" (headOf copy.Resolutions)
        { fixture.Input copy with ChainCheckpoints = [ fixture.Checkpoints.Saved["trust"]; resolution ] }
    refusedWith "resolution-chain" (resolutionAt "resolution-skewed" (-SkewMilliseconds - 1L))
    passes (resolutionAt "resolution-edge" SkewMilliseconds))

[<Fact>]
let ``audit refuses a changed or unsigned service anchor`` () = withAudit (fun fixture ->
    let input = fixture.Input(fixture.Copy "copy")
    let changed = { fixture.State with Sequence = fixture.State.Sequence + 1L }
    let bytes, signature = fixture.SignedAnchor changed
    refusedWith "anchor-mismatch" { input with ServiceAnchor = bytes; ServiceAnchorSignature = signature }
    refusedWith "anchor-mismatch" { input with ServiceAnchorSignature = sign fixture.Observer input.ServiceAnchor })

[<Fact>]
let ``audit re-checks host key rotation at its cited heads`` () = withAudit (fun fixture ->
    let rotation (fixture: AuditFixture) (directory: string) =
        let ledger = fixture.Ledger()
        let record: KeyRegistration = { RegisteredKeyId = "host-2"; Role = "host"; PublicKey = publicKeyHex fixture.HostKey2; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = "approver" }
        Registered (record, sign fixture.Approver (encodeKeyRegistration record)), lastObservedAt directory + 1L
    let resolvedPrepared = fixture.Prepared.Head() |> Option.get
    let log = fixture.Signer.Head() |> Option.get
    fixture.PrepareOp "op-5"
    // A stale prepared head: its operations were all resolved, but op-5 was prepared before the rotation. The audit cannot
    // order op-5 against an entry that cites no marker, so it fails closed.
    let stale = fixture.Copy "stale"
    let event, at = rotation fixture stale.Trust
    writeTrustEntry fixture stale.Trust at at (Some { Log = log; Prepared = resolvedPrepared }) event
    refusedWith "host-rotation-stale-prepared" (fixture.Input stale)
    // The current prepared head without a marker fails closed too.
    let unmarked = fixture.Copy "unmarked"
    writeTrustEntry fixture unmarked.Trust at at (Some { Log = log; Prepared = fixture.Prepared.Head() |> Option.get }) event
    refusedWith "host-rotation-stale-prepared" (fixture.Input unmarked)
    // A marker that names another trust entry.
    let otherEntry = fixture.Copy "other-entry"
    let wrongMarker = writeMarker fixture otherEntry.Prepared otherEntry.Trust 1L
    writeTrustEntry fixture otherEntry.Trust at at (Some { Log = log; Prepared = wrongMarker }) event
    refusedWith "host-rotation-stale-prepared" (fixture.Input otherEntry)
    // A marker after op-5 orders it before the rotation, so the unresolved operation is found.
    let unresolved = fixture.Copy "unresolved"
    let marker = writeMarker fixture unresolved.Prepared unresolved.Trust 0L
    writeTrustEntry fixture unresolved.Trust at at (Some { Log = log; Prepared = marker }) event
    let result = run (fixture.Input unresolved)
    Assert.Equal<string list>([ "host-rotation-unresolved" ], result.Failures)
    let unknown = fixture.Copy "unknown"
    writeTrustEntry fixture unknown.Trust at at (Some { Log = log; Prepared = { resolvedPrepared with Hash = String.replicate 64 "f" } }) event
    refusedWith "host-rotation-prepared" (fixture.Input unknown)
    // A cited decision log head that is not in the log makes the trust chain unreadable.
    let unknownLog = fixture.Copy "unknown-log"
    writeTrustEntry fixture unknownLog.Trust at at (Some { Log = { log with Hash = String.replicate 64 "f" }; Prepared = resolvedPrepared }) event
    refusedWith "trust-chain" (fixture.Input unknownLog)
    let uncited = fixture.Copy "uncited"
    writeTrustEntry fixture uncited.Trust at at None event
    refusedWith "host-rotation-uncited" (fixture.Input uncited)
    // A rotation written directly to the trust chain, past the signer, carries no cited heads.
    let record, signature = match event with Registered (r, s) -> r, s | _ -> failwith "registration"
    // The trust chain refuses to write cited heads outside the decision log and leaves the chain readable.
    Assert.False(fixture.Trust.Register(fixture.Signer.ContainsHead, record, signature, { Log = { log with Hash = String.replicate 64 "f" }; Prepared = resolvedPrepared }))
    Assert.True((fixture.Signer.TrustLedger()).IsSome)
    Assert.True(fixture.Trust.Register(fixture.Signer.ContainsHead, record, signature))
    refusedWith "host-rotation-uncited" (fixture.Input(fixture.Copy "direct")))

[<Fact>]
let ``audit refuses host key rotation under a decision log or revocation fence`` () = withAudit (fun fixture ->
    let rotation (fixture: AuditFixture) =
        let ledger = fixture.Ledger()
        let record: KeyRegistration = { RegisteredKeyId = "host-2"; Role = "host"; PublicKey = publicKeyHex fixture.HostKey2; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = "approver" }
        Registered (record, sign fixture.Approver (encodeKeyRegistration record))
    let prepared = fixture.Prepared.Head() |> Option.get
    Assert.True(fixture.Register(fixture.Recovery, "root", "approver-2", "approver", fixture.Approver2))
    Assert.True(fixture.Revoke(fixture.Recovery, "root", "approver-2", "loss"))
    let fenced = fixture.Copy "revocation"
    let at = lastObservedAt fenced.Trust + 1L
    writeTrustEntry fixture fenced.Trust at at (Some { Log = fixture.Signer.Head() |> Option.get; Prepared = prepared }) (rotation fixture)
    refusedWith "host-rotation-revocation-fence" (fixture.Input fenced)
    Assert.True(fixture.Signer.Fence())
    let decisionFence = fixture.Copy "decision"
    writeTrustEntry fixture decisionFence.Trust at at (Some { Log = fixture.Signer.Head() |> Option.get; Prepared = prepared }) (rotation fixture)
    refusedWith "host-rotation-decision-fence" (fixture.Input decisionFence))

[<Fact>]
let ``audit counts only resolutions checked before a host key rotation`` () = withAudit (fun fixture ->
    fixture.PrepareOp "op-5"
    let ledger = fixture.Ledger()
    let record: KeyRegistration = { RegisteredKeyId = "host-2"; Role = "host"; PublicKey = publicKeyHex fixture.HostKey2; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = "approver" }
    // The rotation is written past the signer with op-5 unresolved; op-5 is resolved only after it.
    let at = lastObservedAt (fixture.Dir "trust") + 1L
    let marker = writeMarker fixture (fixture.Dir "prepared") (fixture.Dir "trust") 0L
    writeTrustEntry fixture (fixture.Dir "trust") at at (Some { Log = fixture.Signer.Head() |> Option.get; Prepared = marker })
                    (Registered (record, sign fixture.Approver (encodeKeyRegistration record)))
    fixture.Now <- at
    Assert.True(fixture.Signer.Seal "op-5")
    fixture.ResolveAll()
    refusedWith "host-rotation-unresolved" (fixture.Input(fixture.Copy "copy")))

[<Fact>]
let ``audit refuses host key rotation after a restore fence generation`` () = withAudit (fun fixture ->
    let prepared = fixture.Prepared.Head() |> Option.get
    let stale: LogHead = { Sequence = 1L; Hash = readWire (fixture.Dir "log") 1L |> hashHex }
    let fenced = fixture.Signer.StartGeneration(stale, 2L) |> Option.get
    Assert.True(fenced.Fenced)
    let ledger = fixture.Ledger()
    let record: KeyRegistration = { RegisteredKeyId = "host-2"; Role = "host"; PublicKey = publicKeyHex fixture.HostKey2; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = "approver" }
    let copy = fixture.Copy "copy"
    let at = lastObservedAt copy.Trust + 1L
    writeTrustEntry fixture copy.Trust at at (Some { Log = fenced.Head; Prepared = prepared }) (Registered (record, sign fixture.Approver (encodeKeyRegistration record)))
    refusedWith "host-rotation-decision-fence" (fixture.Input copy))

// Unit 13 review: the rotation the signer writes cites a marker it put right after the checked prepared head.
[<Fact>]
let ``audit passes a rotation the signer marked and refuses one with work prepared before it`` () = withAudit (fun fixture ->
    let view = (audit (TestBinding(barrierHead)) (fixture.Input(fixture.Copy "copy"))).View |> Option.get
    let rotation = view.TrustSteps |> List.filter (fun step -> rotatesHostKey step.Before step.Event) |> List.exactlyOne
    let cited = rotation.Cited |> Option.get
    Assert.Equal(Some (rotation.Sequence, rotation.Before.Head.Hash), view.PreparedMarkers.TryFind cited.Prepared.Sequence)
    Assert.Equal(view.PreparedHead, cited.Prepared)
    // A second rotation through the signer refuses while op-5 is unresolved and writes no marker.
    fixture.PrepareOp "op-5"
    let before = fixture.Prepared.Head() |> Option.get
    Assert.False(fixture.Register(fixture.Approver, "approver", "host-2", "host", fixture.HostKey2))
    Assert.Equal(before, fixture.Prepared.Head() |> Option.get)
    Assert.True(fixture.Signer.Seal "op-5")
    fixture.ResolveAll()
    Assert.True(fixture.Register(fixture.Approver, "approver", "host-2", "host", fixture.HostKey2))
    passes (fixture.Input(fixture.Copy "rotated")))

// Unit 13 review: audit-level tampering of the prepared chain, the starting domain, splices and foreign signatures.
[<Fact>]
let ``audit refuses a tampered or cut prepared chain`` () = withAudit (fun fixture ->
    let runner = fixture.Copy "runner"
    let wire = readWire runner.Prepared 1L
    let body = Text.Encoding.UTF8.GetString(wire[..wire.Length - 65])
    use doc = JsonDocument.Parse(body)
    let signature = doc.RootElement.GetProperty("runnerSignature").GetString() |> Convert.FromBase64String
    signature[3] <- signature[3] ^^^ 1uy
    let changed = Text.Encoding.UTF8.GetBytes(body.Replace(doc.RootElement.GetProperty("runnerSignature").GetString(), Convert.ToBase64String signature))
    writeWire runner.Prepared 1L (Array.append changed (sign fixture.Observer changed))
    refusedWith "prepared-chain" (fixture.Input runner)
    let foreign = fixture.Copy "foreign"
    resign fixture.Service foreign.Prepared 1L
    refusedWith "prepared-chain" (fixture.Input foreign)
    // Deleting the prepared entry of a decided operation leaves a shorter prepared chain the decision log cannot replay.
    let deleted = fixture.Copy "deleted"
    Directory.Delete(Path.GetDirectoryName(entryPath deleted.Prepared 1L), true)
    refusedWith "decision-log" (fixture.Input deleted))

[<Fact>]
let ``audit refuses another host or install and a different starting state`` () = withAudit (fun fixture ->
    let input = fixture.Input(fixture.Copy "copy")
    refusedWith "host-chains" { input with Host = { input.Host with InstallId = "other" } }
    // The starting domains of every chain bind the host and install, so another Initial reads none of them.
    refusedWith "prepared-chain" { input with Initial = { input.Initial with InstallId = "other" } }
    refusedWith "prepared-chain" { input with Initial = { input.Initial with HostId = "other" }; Host = { input.Host with HostId = "other" } }
    refused { input with Initial = { input.Initial with Hash = String.replicate 64 "9" } }
    // Missing host heads are refused by the audit itself, even under a binding that accepts anything.
    let anything = { new IHostChainBinding with member _.Binds(_, _) = true }
    Assert.True((audit anything input).Passed)
    Assert.Contains("host-chains", (audit anything { input with Host = { input.Host with Registry = Unchecked.defaultof<LogHead> } }).Failures)
    Assert.Contains("host-chains", (audit anything { input with Host = { input.Host with Barrier = Unchecked.defaultof<LogHead> } }).Failures)
    Assert.Contains("host-chains", (audit anything { input with Host = { input.Host with InstallId = "other" } }).Failures))

[<Fact>]
let ``audit refuses an entry spliced from another copy`` () = withAudit (fun fixture ->
    // A fork shares the prefix and holds a different observer-signed entry at the next sequence.
    let fork = fixture.Copy "fork"
    let head = headOf fork.DecisionLog
    writeDecisionEntry fixture fork.DecisionLog head Event.Fence |> ignore
    fixture.PrepareOp "op-3"
    fixture.Decide "op-3" |> ignore
    fixture.PrepareOp "op-4"
    fixture.Decide "op-4" |> ignore
    let spliced = fixture.Copy "spliced"
    writeWire spliced.DecisionLog (head.Sequence + 1L) (readWire fork.DecisionLog (head.Sequence + 1L))
    refusedWith "decision-log" (fixture.Input spliced)
    passes (fixture.Input(fixture.Copy "control")))

[<Fact>]
let ``audit refuses trust and resolution entries signed by a key other than the observer`` () = withAudit (fun fixture ->
    let trust = fixture.Copy "trust"
    resign fixture.Approver trust.Trust (lastSequence trust.Trust)
    let trustOnly = signChainCheckpoint fixture.Observer "observer" "trust" (headOf trust.Trust)
    refusedWith "trust-chain" { fixture.Input trust with ChainCheckpoints = [ trustOnly; fixture.Checkpoints.Saved["resolution"] ] }
    let resolution = fixture.Copy "resolution"
    resign fixture.Service resolution.Resolutions 1L
    let checkpoint = signChainCheckpoint fixture.Observer "observer" "resolution" (headOf resolution.Resolutions)
    refusedWith "resolution-chain" { fixture.Input resolution with ChainCheckpoints = [ fixture.Checkpoints.Saved["trust"]; checkpoint ] }
    // Control: re-signing with the observer key keeps both chains readable.
    let control = fixture.Copy "control"
    resign fixture.Observer control.Trust (lastSequence control.Trust)
    resign fixture.Observer control.Resolutions 1L
    let trustCheckpoint = signChainCheckpoint fixture.Observer "observer" "trust" (headOf control.Trust)
    let resolutionCheckpoint = signChainCheckpoint fixture.Observer "observer" "resolution" (headOf control.Resolutions)
    passes { fixture.Input control with ChainCheckpoints = [ trustCheckpoint; resolutionCheckpoint ] })
