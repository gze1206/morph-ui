module MeasurementHost.KeyTrustTests

open System
open System.IO
open System.Security.Cryptography
open Xunit
open MeasurementHost.AnchorRecord
open MeasurementHost.AnchorService
open MeasurementHost.ObserverDirectory
open MeasurementHost.KeyTrust

// Unit 12 test doubles: P-256 test keys generated per run, a local directory chain and an in-memory checkpoint store.
type MemoryChainCheckpoints() =
    let mutable saved: Map<string, SignedChainCheckpoint> = Map.empty
    member val Unavailable = false with get, set
    member val RefuseAdvance = false with get, set
    member _.Saved = saved
    member _.Replace(chain: string, value: SignedChainCheckpoint option) = saved <- (match value with Some v -> saved.Add(chain, v) | None -> saved.Remove chain)
    interface IChainCheckpointStore with
        member this.Read(chain) =
            if this.Unavailable then CheckpointUnavailable
            else match saved.TryFind chain with Some value -> CheckpointSaved value | None -> CheckpointAbsent
        member this.Advance(chain, expected, next) =
            if this.Unavailable || this.RefuseAdvance || saved.TryFind chain <> expected then false
            else saved <- saved.Add(chain, next); true

type private TrustFixture() =
    let root = Path.Combine(Path.GetTempPath(), "morph-trust-" + Guid.NewGuid().ToString("N"))
    do Directory.CreateDirectory(root) |> ignore
    let recovery = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let approver = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let approver2 = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let installer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let host = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let checkpoints = MemoryChainCheckpoints()
    let mutable signerNow = 1_800_000_000_000L
    let mutable serverNow = 1_800_000_000_000L
    let mutable logs: Set<LogHead> = Set.ofList [ { Sequence = 5L; Hash = String.replicate 64 "c" } ]
    let mutable log: LogHead = { Sequence = 5L; Hash = String.replicate 64 "c" }
    let contains (head: LogHead) = logs.Contains head
    let chain = TrustChain(DirectoryLog(root), "host", "install", observer, "observer", "root", recovery, (fun () -> signerNow, serverNow), checkpoints)
    member _.Root = root
    member _.Recovery = recovery
    member _.Observer = observer
    member _.Approver = approver
    member _.Approver2 = approver2
    member _.Installer = installer
    member _.Host = host
    member _.Checkpoints = checkpoints
    member _.Chain = chain
    member _.Contains = contains
    member _.Log with get () = log and set value = log <- value; logs <- logs.Add value
    member _.Clock(signer: int64, server: int64) = signerNow <- signer; serverNow <- server
    member _.SignerNow = signerNow
    member _.Wait(milliseconds: int64) = signerNow <- signerNow + milliseconds; serverNow <- serverNow + milliseconds
    member _.Ledger() = chain.Read(contains) |> Option.get
    member this.Register(key: ECDsa, keyId: string, registered: string, role: string, publicKey: ECDsa) =
        let ledger = this.Ledger()
        let record: KeyRegistration = { RegisteredKeyId = registered; Role = role; PublicKey = publicKeyHex publicKey; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = keyId }
        chain.Register(contains, record, sign key (encodeKeyRegistration record))
    member this.Revoke(key: ECDsa, keyId: string, revoked: string, reason: string, ?through: int64) =
        let ledger = this.Ledger()
        let record: KeyRevocation = { RevokedKeyId = revoked; Reason = reason; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = keyId }
        let through = defaultArg through 0L
        chain.Revoke(contains, record, sign key (encodeTrustRevocation record through), through)
    // Root registers the approver; the approver registers the host key.
    member this.Setup() =
        Assert.True(this.Register(recovery, "root", "approver", "approver", approver))
        Assert.True(this.Register(approver, "approver", "host", "host", host))
    member _.Evidence(action: string, cites: int64, ?recovery: string, ?ids: string list, ?fence: string, ?subject: string, ?expires: int64) =
        let plan = action = "restore-plan"
        encodeApprovalEvidence { Action = action; RecoveryId = defaultArg recovery "recovery-1"; FenceId = defaultArg fence "fence-1"; FenceGeneration = 1L; Cites = cites
                                 SubjectHash = defaultArg subject (String.replicate 64 "d"); OperationIds = defaultArg ids (if plan || action = "restore-completion" then [ "op-1"; "op-2" ] else [])
                                 DetailHashes = [ String.replicate 64 "e" ]; ExpiresAt = (if plan then defaultArg expires (signerNow + 10L * WaitMilliseconds) else 0L) }
    member _.Receive(evidence: byte array) = chain.Receive(contains, evidence)
    member this.Approve(key: ECDsa, keyId: string, receipt: PlanReceipt, ?planHash: string) =
        let ledger = this.Ledger()
        let approval: PlanApproval = { Action = receipt.Action; RecoveryId = receipt.RecoveryId; PlanHash = defaultArg planHash receipt.PlanHash; ReceiptSequence = receipt.Sequence; ReceiptHash = ledger.Heads[receipt.Sequence]; KeyId = keyId }
        chain.Approve(contains, approval, sign key (encodePlanApproval approval), log)
    member this.ApprovalSequence(action: string, recoveryId: string) =
        this.Ledger().Approvals |> Map.toSeq |> Seq.find (fun (_, a) -> a.Approval.Action = action && a.Approval.RecoveryId = recoveryId) |> fst
    // A complete plan approval and completion confirmation for one recovery.
    member this.PlanAndComplete(?recovery: string, ?fence: string) =
        let recovery = defaultArg recovery "recovery-1"
        let fence = defaultArg fence "fence-1"
        let plan = this.Receive(this.Evidence("restore-plan", 0L, recovery, fence = fence)) |> Option.get
        this.Wait(RequiredGap)
        Assert.True(this.Approve(approver, "approver", plan))
        let completion = this.Receive(this.Evidence("restore-completion", this.ApprovalSequence("restore-plan", recovery), recovery, [ "op-1" ], fence)) |> Option.get
        Assert.True(this.Approve(approver, "approver", completion))
        this.ApprovalSequence("restore-completion", recovery)
    interface IDisposable with
        member _.Dispose() =
            for key in [ recovery; observer; approver; approver2; installer; host ] do key.Dispose()
            try Directory.Delete(root, true) with _ -> ()

// A scanner may hold a just-written file briefly on Windows; moving the entry retries for a short time.
let private moveDirectory (source: string) (target: string) =
    let rec attempt remaining =
        try Directory.Move(source, target)
        with :? IOException | :? UnauthorizedAccessException when remaining > 0 -> Threading.Thread.Sleep(50); attempt (remaining - 1)
    attempt 100

let private withTrust (action: TrustFixture -> unit) =
    use fixture = new TrustFixture()
    action fixture

// GH-164 unit 12: decision 19 clock rule.
[<Fact>]
let ``observer clock accepts both ends of d and refuses skew and backward time`` () =
    Assert.Equal(Some 1000L, stamp 0L 1000L (1000L + SkewMilliseconds))
    Assert.Equal(Some (1000L + SkewMilliseconds), stamp 0L (1000L + SkewMilliseconds) 1000L)
    Assert.Equal(None, stamp 0L 1000L (1001L + SkewMilliseconds))
    Assert.Equal(None, stamp 0L (1001L + SkewMilliseconds) 1000L)
    Assert.Equal(None, stamp 2000L 1999L 1999L)
    Assert.Equal(Some 2000L, stamp 2000L 2000L 2000L)
    Assert.Equal(None, stamp 0L -1L 0L)
    Assert.Equal(87_000_000L, RequiredGap)

[<Fact>]
let ``trust chain refuses a write when the observer clock runs backward or drifts`` () =
    withTrust (fun f ->
        Assert.True(f.Register(f.Recovery, "root", "approver", "approver", f.Approver))
        let stamped = f.Ledger().LastObservedAt
        f.Clock(stamped - 1L, stamped - 1L)
        Assert.False(f.Register(f.Approver, "approver", "host", "host", f.Host))
        f.Clock(stamped + 1L, stamped + 2L + SkewMilliseconds)
        Assert.False(f.Register(f.Approver, "approver", "host", "host", f.Host))
        f.Clock(stamped + 1L, stamped + 1L)
        Assert.True(f.Register(f.Approver, "approver", "host", "host", f.Host)))

[<Fact>]
let ``approval evidence decodes only its canonical form`` () =
    withTrust (fun f ->
        let bytes = f.Evidence("restore-plan", 0L)
        let decoded = decodeApprovalEvidence bytes |> Option.get
        Assert.True((bytes = encodeApprovalEvidence decoded))
        Assert.Equal(None, decodeApprovalEvidence (f.Evidence("restore-plan", 3L)))
        Assert.Equal(None, decodeApprovalEvidence (f.Evidence("fence-release", 0L)))
        Assert.Equal(None, decodeApprovalEvidence (f.Evidence("restore-plan", 0L, ids = [])))
        Assert.Equal(None, decodeApprovalEvidence (f.Evidence("restore-plan", 0L, ids = [ "op-2"; "op-1" ])))
        Assert.Equal(None, decodeApprovalEvidence (encodeApprovalEvidence { decoded with Action = "other" }))
        Assert.Equal(None, decodeApprovalEvidence (encodeApprovalEvidence { decoded with SubjectHash = "D" + String.replicate 63 "d" })))

[<Fact>]
let ``chain checkpoint record binds its chain name and signer`` () =
    withTrust (fun f ->
        let head: LogHead = { Sequence = 3L; Hash = String.replicate 64 "a" }
        let signed = signChainCheckpoint f.Observer "observer" "trust" head
        let bytes = encodeChainCheckpoint signed.Head
        Assert.Equal(Some signed.Head, decodeChainCheckpoint bytes)
        Assert.True(verifyChainCheckpointForKey "observer" f.Observer bytes signed.Signature)
        Assert.False(verifyChainCheckpointForKey "observer" f.Approver bytes signed.Signature)
        Assert.False(verifyChainCheckpointForKey "observer" f.Observer (encodeChainCheckpoint { signed.Head with Chain = "resolution" }) signed.Signature)
        Assert.Equal(None, decodeChainCheckpoint (encodeChainCheckpoint { signed.Head with Chain = "decision" }))
        Assert.False(verifyCheckpointForKey "observer" f.Observer bytes signed.Signature))

[<Fact>]
let ``key validity follows the log sequence of registration and revocation`` () =
    withTrust (fun f ->
        f.Setup()
        let plan = f.Receive(f.Evidence("restore-plan", 0L)) |> Option.get
        let before = f.Ledger()
        Assert.True(keyValidAt before "approver" "approver" (before.Head.Sequence + 1L))
        Assert.False(keyValidAt before "approver" "approver" 1L)
        Assert.False(keyValidAt before "approver" "host" (before.Head.Sequence + 1L))
        Assert.True(f.Revoke(f.Recovery, "root", "approver", "rotation"))
        let revokedAt = f.Ledger().Head.Sequence
        f.Wait(RequiredGap)
        // The approval carries no signer time; its log position after the revocation alone refuses it.
        Assert.False(f.Approve(f.Approver, "approver", plan))
        let after = f.Ledger()
        Assert.True(keyValidAt after "approver" "approver" (revokedAt - 1L))
        Assert.False(keyValidAt after "approver" "approver" revokedAt)
        Assert.False(keyValidAt after "approver" "approver" (revokedAt + 1L))
        Assert.True(admits after)
        Assert.True(f.Register(f.Recovery, "root", "approver-2", "approver", f.Approver2))
        Assert.True(f.Approve(f.Approver2, "approver-2", plan)))

[<Fact>]
let ``approver key cannot register or revoke approver keys`` () =
    withTrust (fun f ->
        f.Setup()
        Assert.False(f.Register(f.Approver, "approver", "approver-2", "approver", f.Approver2))
        Assert.False(f.Register(f.Approver, "approver", "installer", "installer", f.Installer))
        Assert.False(f.Revoke(f.Approver, "approver", "approver", "rotation"))
        Assert.False(f.Register(f.Host, "host", "approver-2", "approver", f.Approver2))
        Assert.False(f.Register(f.Recovery, "root", "root-2", "recovery-root", f.Approver2))
        Assert.False(f.Register(f.Approver, "approver", "root-2", "recovery-root", f.Approver2))
        Assert.True(f.Register(f.Recovery, "root", "approver-2", "approver", f.Approver2))
        Assert.True(f.Register(f.Recovery, "root", "installer", "installer", f.Installer))
        Assert.True(f.Revoke(f.Approver2, "approver-2", "host", "rotation"))
        Assert.False(f.Revoke(f.Approver2, "approver-2", "approver", "rotation"))
        Assert.True(f.Revoke(f.Recovery, "root", "approver", "rotation")))

[<Fact>]
let ``one key cannot be registered for two roles`` () =
    withTrust (fun f ->
        f.Setup()
        Assert.False(f.Register(f.Approver, "approver", "host-2", "service", f.Host))
        Assert.False(f.Register(f.Recovery, "root", "installer", "installer", f.Approver))
        Assert.False(f.Register(f.Approver, "approver", "host", "service", f.Installer))
        Assert.False(f.Register(f.Approver, "approver", "service", "service", f.Recovery))
        Assert.False(f.Register(f.Approver, "approver", "service", "service", f.Observer))
        Assert.False(f.Register(f.Approver, "approver", "observer", "service", f.Installer))
        Assert.True(f.Register(f.Approver, "approver", "service", "service", f.Installer)))

[<Fact>]
let ``restore plan approval waits 24 hours plus 2d at both clock ends`` () =
    for receiptSkew, approvalSkew in [ SkewMilliseconds, -SkewMilliseconds; -SkewMilliseconds, SkewMilliseconds ] do
        withTrust (fun f ->
            f.Setup()
            let server = f.SignerNow + 1_000_000L
            f.Clock(server + receiptSkew, server)
            let plan = f.Receive(f.Evidence("restore-plan", 0L)) |> Option.get
            Assert.Equal(server + receiptSkew, plan.ObservedAt)
            let early = plan.ObservedAt + RequiredGap - 1L
            f.Clock(early, early - approvalSkew)
            Assert.False(f.Approve(f.Approver, "approver", plan))
            let due = plan.ObservedAt + RequiredGap
            f.Clock(due, due - approvalSkew)
            Assert.True(f.Approve(f.Approver, "approver", plan)))

[<Fact>]
let ``a changed plan starts a new wait and an old receipt cannot approve it`` () =
    withTrust (fun f ->
        f.Setup()
        let first = f.Receive(f.Evidence("restore-plan", 0L)) |> Option.get
        f.Wait(WaitMilliseconds / 2L)
        let changed = f.Receive(f.Evidence("restore-plan", 0L, subject = String.replicate 64 "f")) |> Option.get
        f.Wait(RequiredGap - WaitMilliseconds / 2L)
        Assert.False(f.Approve(f.Approver, "approver", first, changed.PlanHash))
        Assert.False(f.Approve(f.Approver, "approver", changed))
        f.Wait(WaitMilliseconds / 2L)
        Assert.True(f.Approve(f.Approver, "approver", changed))
        Assert.False(f.Approve(f.Approver, "approver", first)))

[<Fact>]
let ``host key and expired plan cannot approve`` () =
    withTrust (fun f ->
        f.Setup()
        let plan = f.Receive(f.Evidence("restore-plan", 0L)) |> Option.get
        f.Wait(RequiredGap)
        Assert.False(f.Approve(f.Host, "host", plan))
        Assert.False(f.Approve(f.Host, "approver", plan))
        let expiring = f.Receive(f.Evidence("restore-plan", 0L, "recovery-2", expires = f.SignerNow + RequiredGap)) |> Option.get
        f.Wait(RequiredGap)
        Assert.False(f.Approve(f.Approver, "approver", expiring))
        Assert.True(f.Approve(f.Approver, "approver", plan)))

[<Fact>]
let ``completion confirmation needs the plan approval of the same recovery within its scope`` () =
    withTrust (fun f ->
        f.Setup()
        Assert.Equal(None, f.Receive(f.Evidence("restore-completion", 3L)))
        let plan = f.Receive(f.Evidence("restore-plan", 0L)) |> Option.get
        f.Wait(RequiredGap)
        Assert.True(f.Approve(f.Approver, "approver", plan))
        let planAt = f.ApprovalSequence("restore-plan", "recovery-1")
        Assert.Equal(None, f.Receive(f.Evidence("restore-completion", planAt, "recovery-2")))
        Assert.Equal(None, f.Receive(f.Evidence("restore-completion", planAt, ids = [ "op-1"; "op-3" ])))
        Assert.Equal(None, f.Receive(f.Evidence("restore-completion", planAt, fence = "fence-2")))
        // The completion names the record the plan approved.
        Assert.Equal(None, f.Receive(f.Evidence("restore-completion", planAt, subject = String.replicate 64 "f")))
        let completion = f.Receive(f.Evidence("restore-completion", planAt)) |> Option.get
        // No wait for the completion confirmation.
        Assert.True(f.Approve(f.Approver, "approver", completion))
        Assert.Equal(None, f.Receive(f.Evidence("restore-completion", planAt))))

[<Fact>]
let ``fence release needs a completion confirmation and its own wait`` () =
    withTrust (fun f ->
        f.Setup()
        Assert.Equal(None, f.Receive(f.Evidence("fence-release", 4L)))
        let completedAt = f.PlanAndComplete()
        let release = f.Receive(f.Evidence("fence-release", completedAt)) |> Option.get
        f.Wait(RequiredGap - 1L)
        Assert.False(f.Approve(f.Approver, "approver", release))
        f.Wait(1L)
        Assert.True(f.Approve(f.Approver, "approver", release))
        Assert.True(f.Ledger().Done.Contains("recovery-1", "fence-release")))

[<Fact>]
let ``fence release is refused after a new decision or a key revocation`` () =
    withTrust (fun f ->
        f.Setup()
        let completedAt = f.PlanAndComplete()
        let release = f.Receive(f.Evidence("fence-release", completedAt)) |> Option.get
        f.Wait(RequiredGap)
        f.Log <- { Sequence = 6L; Hash = String.replicate 64 "9" }
        Assert.False(f.Approve(f.Approver, "approver", release))
        f.Log <- { Sequence = 5L; Hash = String.replicate 64 "c" }
        Assert.True(f.Revoke(f.Approver, "approver", "host", "rotation"))
        Assert.False(f.Approve(f.Approver, "approver", release)))

[<Fact>]
let ``guard removal needs the release approval and takes no wait`` () =
    withTrust (fun f ->
        f.Setup()
        let completedAt = f.PlanAndComplete()
        Assert.Equal(None, f.Receive(f.Evidence("guard-removal", completedAt)))
        let release = f.Receive(f.Evidence("fence-release", completedAt)) |> Option.get
        f.Wait(RequiredGap)
        Assert.True(f.Approve(f.Approver, "approver", release))
        Assert.Equal(None, f.Receive(f.Evidence("guard-removal", completedAt, "recovery-2")))
        let guard = f.Receive(f.Evidence("guard-removal", completedAt)) |> Option.get
        Assert.True(f.Approve(f.Approver, "approver", guard)))

[<Fact>]
let ``a compromised approver opens a fence and its suspect approvals cannot be cited`` () =
    withTrust (fun f ->
        f.Setup()
        let verified = f.Ledger().Head.Sequence
        let plan = f.Receive(f.Evidence("restore-plan", 0L)) |> Option.get
        f.Wait(RequiredGap)
        Assert.True(f.Approve(f.Approver, "approver", plan))
        let planAt = f.ApprovalSequence("restore-plan", "recovery-1")
        Assert.True(f.Revoke(f.Recovery, "root", "approver", "compromise", verified))
        let ledger = f.Ledger()
        let fence = revocationFence ledger.Head.Sequence
        Assert.False(admits ledger)
        Assert.True(suspect ledger "approver" planAt)
        Assert.False(suspect ledger "approver" verified)
        Assert.True(f.Register(f.Recovery, "root", "approver-2", "approver", f.Approver2))
        Assert.Equal(None, f.Receive(f.Evidence("restore-completion", planAt)))
        // A new restore cycle by the replacement approver releases the revocation fence.
        let review = f.Receive(f.Evidence("restore-plan", 0L, "review", fence = fence)) |> Option.get
        f.Wait(RequiredGap)
        Assert.True(f.Approve(f.Approver2, "approver-2", review))
        let completion = f.Receive(f.Evidence("restore-completion", f.ApprovalSequence("restore-plan", "review"), "review", fence = fence)) |> Option.get
        Assert.True(f.Approve(f.Approver2, "approver-2", completion))
        let release = f.Receive(f.Evidence("fence-release", f.ApprovalSequence("restore-completion", "review"), "review", fence = fence)) |> Option.get
        f.Wait(RequiredGap)
        Assert.True(f.Approve(f.Approver2, "approver-2", release))
        Assert.True(admits (f.Ledger())))

[<Fact>]
let ``a lost approver fences every host until a release`` () =
    withTrust (fun f ->
        f.Setup()
        Assert.True(f.Revoke(f.Recovery, "root", "approver", "loss"))
        let ledger = f.Ledger()
        Assert.False(admits ledger)
        Assert.True(ledger.OpenFences.ContainsKey(revocationFence ledger.Head.Sequence))
        Assert.True(ledger.Suspect.IsEmpty))

// GH-164 unit 12 review: the revoking key signs the verified-through point, so the submitter cannot narrow the suspect range.
[<Fact>]
let ``revocation signature binds the verified-through point`` () =
    withTrust (fun f ->
        f.Setup()
        let verified = f.Ledger().Head.Sequence
        let ledger = f.Ledger()
        let record: KeyRevocation = { RevokedKeyId = "approver"; Reason = "compromise"; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = "root" }
        // The record alone, or the record with another verified-through point, does not authorize this revocation.
        Assert.False(f.Chain.Revoke(f.Contains, record, sign f.Recovery (encodeKeyRevocation record), 0L))
        Assert.False(f.Chain.Revoke(f.Contains, record, sign f.Recovery (encodeTrustRevocation record 0L), verified))
        Assert.True(f.Chain.Revoke(f.Contains, record, sign f.Recovery (encodeTrustRevocation record verified), verified))
        Assert.Equal(Some verified, f.Ledger().Suspect.TryFind "approver"))

// GH-164 unit 12 review, section 5: a host key registration and a host key rotation are host key rotations; a compromise is not.
[<Fact>]
let ``host key rotation is told apart from a compromise revocation`` () =
    withTrust (fun f ->
        f.Setup()
        let ledger = f.Ledger()
        let registration role: KeyRegistration = { RegisteredKeyId = "key-2"; Role = role; PublicKey = publicKeyHex f.Approver2; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = "approver" }
        let revocation keyId reason: KeyRevocation = { RevokedKeyId = keyId; Reason = reason; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = "approver" }
        Assert.True(rotatesHostKey ledger (Registered (registration "host", [||])))
        Assert.False(rotatesHostKey ledger (Registered (registration "service", [||])))
        Assert.True(rotatesHostKey ledger (Revoked (revocation "host" "rotation", [||], 0L)))
        Assert.False(rotatesHostKey ledger (Revoked (revocation "host" "compromise", [||], 0L)))
        Assert.False(rotatesHostKey ledger (Revoked (revocation "approver" "rotation", [||], 0L))))

[<Fact>]
let ``a lost or leaked recovery root fences permanently`` () =
    withTrust (fun f ->
        f.Setup()
        Assert.False(f.Revoke(f.Recovery, "root", "root", "rotation"))
        Assert.True(f.Revoke(f.Approver, "approver", "root", "compromise"))
        Assert.False(f.Chain.Read(f.Contains) |> Option.exists admits)
        Assert.False(f.Register(f.Recovery, "root", "approver-2", "approver", f.Approver2)))

[<Fact>]
let ``trust chain read requires the retained checkpoint and intact entries`` () =
    withTrust (fun f ->
        f.Setup()
        let head = f.Ledger().Head
        let entries = Directory.GetDirectories(f.Root) |> Array.sort
        Assert.Equal(2, entries.Length)
        // Truncating the tail below the checkpoint makes the chain unreadable.
        let last = entries[1]
        let saved = Path.Combine(Path.GetTempPath(), "morph-trust-saved-" + Guid.NewGuid().ToString("N"))
        moveDirectory last saved
        Assert.Equal(None, f.Chain.Read(f.Contains))
        moveDirectory saved last
        Assert.True(f.Chain.Read(f.Contains).IsSome)
        // A missing checkpoint for a non-empty chain and an unreadable store refuse the read.
        let kept = f.Checkpoints.Saved.TryFind "trust"
        f.Checkpoints.Replace("trust", None)
        Assert.Equal(None, f.Chain.Read(f.Contains))
        f.Checkpoints.Replace("trust", kept)
        f.Checkpoints.Unavailable <- true
        Assert.Equal(None, f.Chain.Read(f.Contains))
        f.Checkpoints.Unavailable <- false
        // A checkpoint signed by another key or for another chain is refused.
        f.Checkpoints.Replace("trust", Some (signChainCheckpoint f.Approver "observer" "trust" head))
        Assert.Equal(None, f.Chain.Read(f.Contains))
        f.Checkpoints.Replace("trust", Some (signChainCheckpoint f.Observer "observer" "resolution" head))
        Assert.Equal(None, f.Chain.Read(f.Contains))
        f.Checkpoints.Replace("trust", Some (signChainCheckpoint f.Observer "observer" "trust" head))
        Assert.True(f.Chain.Read(f.Contains).IsSome)
        f.Checkpoints.Replace("trust", kept)
        let file = Path.Combine(last, "entry")
        let bytes = File.ReadAllBytes file
        bytes[10] <- bytes[10] ^^^ 1uy
        File.WriteAllBytes(file, bytes)
        Assert.Equal(None, f.Chain.Read(f.Contains)))

[<Fact>]
let ``trust chain write that cannot advance its checkpoint is not confirmed`` () =
    withTrust (fun f ->
        Assert.True(f.Register(f.Recovery, "root", "approver", "approver", f.Approver))
        // A confirmed write leaves the retained checkpoint at the new head.
        Assert.Equal(Some 1L, f.Checkpoints.Saved.TryFind "trust" |> Option.map (fun saved -> saved.Head.Sequence))
        f.Checkpoints.RefuseAdvance <- true
        Assert.False(f.Register(f.Approver, "approver", "host", "host", f.Host))
        f.Checkpoints.RefuseAdvance <- false
        // The entry exists past the retained checkpoint; the chain stays readable and the tail is outside checkpoint protection.
        Assert.Equal(2L, f.Ledger().Head.Sequence))

[<Fact>]
let ``approvals cite a known decision log head`` () =
    withTrust (fun f ->
        f.Setup()
        let plan = f.Receive(f.Evidence("restore-plan", 0L)) |> Option.get
        f.Wait(RequiredGap)
        let ledger = f.Ledger()
        let approval: PlanApproval = { Action = plan.Action; RecoveryId = plan.RecoveryId; PlanHash = plan.PlanHash; ReceiptSequence = plan.Sequence; ReceiptHash = ledger.Heads[plan.Sequence]; KeyId = "approver" }
        let signature = sign f.Approver (encodePlanApproval approval)
        Assert.False(f.Chain.Approve(f.Contains, approval, signature, { Sequence = 9L; Hash = String.replicate 64 "9" }))
        Assert.True(f.Chain.Approve(f.Contains, approval, signature, f.Log))
        Assert.Equal(None, f.Chain.Read(fun _ -> false)))

[<Fact>]
let ``refusing checkpoint store refuses every trust action`` () =
    use recovery = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let root = Path.Combine(Path.GetTempPath(), "morph-trust-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        let chain = TrustChain(DirectoryLog(root), "host", "install", observer, "observer", "root", recovery, (fun () -> 1000L, 1000L), RefusingChainCheckpointStore())
        let genesis: LogHead = { Sequence = 0L; Hash = String.replicate 64 "0" }
        let record: KeyRegistration = { RegisteredKeyId = "approver"; Role = "approver"; PublicKey = publicKeyHex observer; Sequence = 1L; PreviousHash = genesis.Hash; KeyId = "root" }
        Assert.Equal(None, chain.Read(fun _ -> true))
        Assert.False(chain.Register((fun _ -> true), record, sign recovery (encodeKeyRegistration record)))
        Assert.Empty(Directory.GetDirectories(root))
    finally Directory.Delete(root, true)
