module MeasurementHost.GuardRemovalTrust

open System
open System.IO
open System.Security.Cryptography
open Xunit
open MeasurementHost.AnchorRecord
open MeasurementHost.AnchorService
open MeasurementHost.ObserverDirectory
open MeasurementHost.KeyTrust

// Unit 14 test double: one trust chain in a temporary directory with P-256 test keys generated per run, an in-memory
// checkpoint store and an injected clock. It records the four approver actions for an offline recovery record so the
// anchor double can release it only through a guard removal approval.
type private Checkpoints() =
    let mutable saved: Map<string, SignedChainCheckpoint> = Map.empty
    interface IChainCheckpointStore with
        member _.Read(chain) = match saved.TryFind chain with Some value -> CheckpointSaved value | None -> CheckpointAbsent
        member _.Advance(chain, expected, next) =
            if saved.TryFind chain <> expected then false else saved <- saved.Add(chain, next); true

type Trust() =
    let root = Path.Combine(Path.GetTempPath(), "morph-guard-removal-" + Guid.NewGuid().ToString("N"))
    do Directory.CreateDirectory(root) |> ignore
    let recovery = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let approver = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let reviewer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let second = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let mutable secondRegistered = false
    // The chain clock starts before the recovery records' approval time, so a restore plan can carry the record's approval
    // expiry as its own expiry and still be waited and approved before it.
    let mutable now = DateTimeOffset.Parse("2026-11-01T00:00:00Z").ToUnixTimeMilliseconds()
    let log: LogHead = { Sequence = 3L; Hash = String.replicate 64 "c" }
    let contains (head: LogHead) = head = log
    let approved = System.Collections.Generic.Dictionary<string * string list, int64>()
    let chain = TrustChain(DirectoryLog(root), "host", "install", observer, "observer", "root", recovery, (fun () -> now, now), Checkpoints())
    let ledger () = chain.Read(contains) |> Option.get
    let register (key: ECDsa) (keyId: string) (registered: string) (role: string) (publicKey: ECDsa) =
        let current = ledger ()
        let record: KeyRegistration = { RegisteredKeyId = registered; Role = role; PublicKey = publicKeyHex publicKey; Sequence = current.Head.Sequence + 1L; PreviousHash = current.Head.Hash; KeyId = keyId }
        chain.Register(contains, record, sign key (encodeKeyRegistration record))
    do if not (register recovery "root" "approver" "approver" approver) then failwith "approver registration refused"
    let mutable signer = approver, "approver"
    let approve (receipt: PlanReceipt) =
        let current = ledger ()
        let key, keyId = signer
        let approval: PlanApproval = { Action = receipt.Action; RecoveryId = receipt.RecoveryId; PlanHash = receipt.PlanHash; ReceiptSequence = receipt.Sequence; ReceiptHash = current.Heads[receipt.Sequence]; KeyId = keyId }
        chain.Approve(contains, approval, sign key (encodePlanApproval approval), log)
    let sequenceOf (action: string) (recoveryId: string) =
        ledger().Approvals |> Map.toSeq |> Seq.find (fun (_, a) -> a.Approval.Action = action && a.Approval.RecoveryId = recoveryId) |> fst
    let approvedPlan (recoveryId: string) =
        ledger().Approvals |> Map.toSeq |> Seq.tryFind (fun (_, a) -> a.Approval.Action = "restore-plan" && a.Approval.RecoveryId = recoveryId) |> Option.map fst
    let evidence (action: string) (record: MeasurementHost.Recovery.Record) (cites: int64) (subject: string) (details: string list) =
        let ids = if action = "restore-plan" || action = "restore-completion" then [ record.OperationId ] else []
        encodeApprovalEvidence { Action = action; RecoveryId = record.RecoveryId; FenceId = record.FenceId; FenceGeneration = record.FenceGeneration; Cites = cites
                                 SubjectHash = subject; OperationIds = ids; DetailHashes = details
                                 ExpiresAt = (if action = "restore-plan" then record.ApprovalExpiry.ToUnixTimeMilliseconds() else 0L) }
    let step (action: string) (record: MeasurementHost.Recovery.Record) (cites: int64) (subject: string) (details: string list) (wait: bool) =
        let receipt = chain.Receive(contains, evidence action record cites subject details) |> Option.get
        if wait then now <- now + RequiredGap
        Assert.True(approve receipt)
        sequenceOf action record.RecoveryId
    // Remaining list item 15: a recovery is applied only after its waited restore plan approval, so the plan comes first and
    // later steps reuse it. A recovery has one plan in a chain; a record the ledger refuses gets none.
    let plan (record: MeasurementHost.Recovery.Record) (change: ApprovalEvidence -> ApprovalEvidence) =
        match approvedPlan record.RecoveryId with
        | Some sequence -> Some sequence
        | None ->
            try
                let e = change (decodeApprovalEvidence (evidence "restore-plan" record 0L (MeasurementHost.Recovery.recordHash record) []) |> Option.get)
                match chain.Receive(contains, encodeApprovalEvidence e) with
                | Some receipt ->
                    now <- now + RequiredGap
                    if approve receipt then Some (ledger().Head.Sequence) else None
                | None -> None
            with _ -> None
    /// The trust chain read the anchor double is given.
    member _.Source : unit -> Ledger option = fun () -> chain.Read(contains)
    member _.Ledger() = ledger ()
    /// The waited restore plan approval of one recovery record, made before the recovery is applied, or the existing plan of
    /// the same recovery. None when the ledger refuses it.
    member _.ApprovePlan(record: MeasurementHost.Recovery.Record) = plan record id
    /// The restore plan receipt of one recovery record alone, without the waited approval.
    member _.ReceivePlan(record: MeasurementHost.Recovery.Record) =
        chain.Receive(contains, evidence "restore-plan" record 0L (MeasurementHost.Recovery.recordHash record) [])
    /// A plan whose evidence `change` alters, to show which plans the recovery refuses.
    member _.ApprovePlanWith(record: MeasurementHost.Recovery.Record, change: ApprovalEvidence -> ApprovalEvidence) = plan record change
    /// Plan approval (waited), completion confirmation and fence release approval (waited) for one recovery record.
    /// Returns the completion confirmation sequence the guard removal cites.
    member _.ApproveUntilRelease(record: MeasurementHost.Recovery.Record) =
        let subject = MeasurementHost.Recovery.recordHash record
        let plan = plan record id |> Option.get
        let completion = step "restore-completion" record plan subject [] false
        step "fence-release" record completion subject [] true |> ignore
        completion
    /// The guard removal approval of a recovery whose fence release is approved; returns its trust chain sequence.
    member _.ApproveRemoval(record: MeasurementHost.Recovery.Record, completion: int64, release: MeasurementHost.Recovery.ReleaseEvidence) =
        step "guard-removal" record completion (MeasurementHost.Recovery.recordHash record) (guardRemovalDetails release) false
    /// The guard removal receipt alone, without its approval.
    member _.ReceiveRemoval(record: MeasurementHost.Recovery.Record, completion: int64, release: MeasurementHost.Recovery.ReleaseEvidence) =
        chain.Receive(contains, evidence "guard-removal" record completion (MeasurementHost.Recovery.recordHash record) (guardRemovalDetails release))
    /// All four approver actions for one recovery record; returns the guard removal approval sequence. A recovery is approved
    /// once per chain, so the same record and release evidence return the same sequence.
    member this.Approve(record: MeasurementHost.Recovery.Record, release: MeasurementHost.Recovery.ReleaseEvidence) =
        lock approved (fun () ->
            let key = MeasurementHost.Recovery.recordHash record, guardRemovalDetails release
            match approved.TryGetValue key with
            | true, sequence -> sequence
            | _ ->
                let sequence = this.ApproveRemoval(record, this.ApproveUntilRelease record, release)
                approved[key] <- sequence
                sequence)
    /// The approver actions after the plan for one recovery record with a chosen signer per action: actions in `compromised`
    /// are signed by the approver `RevokeApprover` revokes and the rest by a second approver. The plan is the one approved
    /// before the recovery was applied, which the revoked approver always signed; `compromised` does not change it. The completion carries `completionSubject` (the ledger requires it to match the
    /// plan), the fence release the record hash and the guard removal `removalSubject`. Returns the trust chain sequence of
    /// each action.
    member _.ApproveChain(record: MeasurementHost.Recovery.Record, release: MeasurementHost.Recovery.ReleaseEvidence, completionSubject: string, removalSubject: string, compromised: string list) =
        if not secondRegistered then
            if not (register recovery "root" "second" "approver" second) then failwith "second approver registration refused"
            secondRegistered <- true
        let signedBy action = signer <- (if List.contains action compromised then approver, "approver" else second, "second")
        let subject = MeasurementHost.Recovery.recordHash record
        let plan = approvedPlan record.RecoveryId |> Option.get
        signedBy "restore-completion"
        let completion = step "restore-completion" record plan completionSubject [] false
        signedBy "fence-release"
        let fence = step "fence-release" record completion subject [] true
        signedBy "guard-removal"
        let removal = step "guard-removal" record completion removalSubject (guardRemovalDetails release) false
        signer <- approver, "approver"
        Map [ "restore-plan", plan; "restore-completion", completion; "fence-release", fence; "guard-removal", removal ]
    /// A compromise revocation of the recovery root; the ledger stays fenced for good.
    member _.RevokeRoot() =
        let current = ledger ()
        let record: KeyRevocation = { RevokedKeyId = "root"; Reason = "compromise"; Sequence = current.Head.Sequence + 1L; PreviousHash = current.Head.Hash; KeyId = "root" }
        chain.Revoke(contains, record, sign recovery (encodeTrustRevocation record current.Head.Sequence), current.Head.Sequence)
    /// A compromise revocation of the approver; the fence it opens refuses every later release.
    member _.RevokeApprover(verifiedThrough: int64) =
        let current = ledger ()
        let record: KeyRevocation = { RevokedKeyId = "approver"; Reason = "compromise"; Sequence = current.Head.Sequence + 1L; PreviousHash = current.Head.Hash; KeyId = "root" }
        chain.Revoke(contains, record, sign recovery (encodeTrustRevocation record verifiedThrough), verifiedThrough)
    /// Closes the fence a compromise revocation at `revokedAt` opened: the root registers a second approver, which approves a
    /// review recovery of that fence through its fence release. Later approvals are signed by the second approver.
    member this.CloseRevocationFence(revokedAt: int64, template: MeasurementHost.Recovery.Record) =
        if not (register recovery "root" "reviewer" "approver" reviewer) then failwith "reviewer registration refused"
        signer <- reviewer, "reviewer"
        let review = { template with RecoveryId = "review"; FenceId = revocationFence revokedAt; OperationId = "review" }
        this.ApproveUntilRelease review |> ignore
        admits (ledger ())
    interface IDisposable with
        member _.Dispose() =
            for key in [ recovery; observer; approver; reviewer; second ] do key.Dispose()
            try Directory.Delete(root, true) with _ -> ()
