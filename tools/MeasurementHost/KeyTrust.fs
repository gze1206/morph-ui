module MeasurementHost.KeyTrust

// Unit 12: key trust judged by log position, the observer clock rule and the four approver actions.
// Keys are injected test keys and the chain is a local directory stand-in; nothing here is deployed or connected to the formal runner.
open System
open System.IO
open System.Text.Json
open System.Security.Cryptography
open MeasurementHost.AnchorRecord
open MeasurementHost.AnchorService
open MeasurementHost.ObserverDirectory

/// Decision 19: allowed difference d between the observer clock and the storage server time. A policy value, not a measurement.
[<Literal>]
let SkewMilliseconds = 300000L

/// Decisions 6 and 20: the waiting time of the restore plan approval and the fence release approval.
[<Literal>]
let WaitMilliseconds = 86400000L

/// The observer-stamped gap that leaves at least 24 hours of real time: 24 hours plus 2d.
let RequiredGap = WaitMilliseconds + 2L * SkewMilliseconds

/// The observer clock rule of section 5. The observer stamps its own time only when it is within d of the server time
/// and not earlier than the previous stamp; otherwise it refuses to write.
let stamp (previous: int64) (signerNow: int64) (serverNow: int64) : int64 option =
    if previous < 0L || signerNow < 0L || serverNow < 0L then None
    elif signerNow < previous then None
    elif abs (signerNow - serverNow) > SkewMilliseconds then None
    else Some signerNow

let private isLowerHex (value: string) = not (isNull value) && value |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))
let private isSha256 (value: string) = not (isNull value) && value.Length = 64 && isLowerHex value
let private present (value: string) = not (String.IsNullOrWhiteSpace value)
let private sha256Hex (bytes: byte array) = SHA256.HashData bytes |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()
let private strictlyOrdered (ids: string list) = ids |> List.pairwise |> List.forall (fun (left, right) -> String.CompareOrdinal(left, right) < 0)

/// The evidence one receipt entry binds. The receipt's plan hash is the hash of these bytes.
/// Cites is the trust chain sequence of the approval of the preceding action (0 for a restore plan).
/// SubjectHash is the record the action approves: the batch restore record for a plan, the completion record for a completion,
/// the fence for a release and the recovery record for a guard removal. DetailHashes carries the remaining evidence hashes.
type ApprovalEvidence = { Action: string; RecoveryId: string; FenceId: string; FenceGeneration: int64; Cites: int64; SubjectHash: string; OperationIds: string list; DetailHashes: string list; ExpiresAt: int64 }

let encodeApprovalEvidence (e: ApprovalEvidence) =
    canonical "approval-evidence" [ "action", Text e.Action; "recoveryId", Text e.RecoveryId; "fenceId", Text e.FenceId; "fenceGeneration", Number e.FenceGeneration
                                    "cites", Number e.Cites; "subjectHash", Text e.SubjectHash; "operationIds", Texts e.OperationIds; "detailHashes", Texts e.DetailHashes; "expiresAt", Number e.ExpiresAt ]

let decodeApprovalEvidence (bytes: byte array) : ApprovalEvidence option =
    try
        if isNull bytes || bytes.Length > 65536 then None else
        use doc = JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
        let root = doc.RootElement
        let texts (name: string) =
            let value = root.GetProperty(name)
            if value.ValueKind <> JsonValueKind.Array then failwith name
            [ for item in value.EnumerateArray() -> if item.ValueKind = JsonValueKind.String then item.GetString() else failwith name ]
        let e = { Action = root.GetProperty("action").GetString(); RecoveryId = root.GetProperty("recoveryId").GetString(); FenceId = root.GetProperty("fenceId").GetString()
                  FenceGeneration = root.GetProperty("fenceGeneration").GetInt64(); Cites = root.GetProperty("cites").GetInt64(); SubjectHash = root.GetProperty("subjectHash").GetString()
                  OperationIds = texts "operationIds"; DetailHashes = texts "detailHashes"; ExpiresAt = root.GetProperty("expiresAt").GetInt64() }
        let plan = e.Action = "restore-plan"
        if not (approvalActions.Contains e.Action) then None
        elif not (present e.RecoveryId && present e.FenceId) || e.FenceGeneration < 0L then None
        elif (plan && e.Cites <> 0L) || (not plan && e.Cites <= 0L) then None
        elif (plan && e.ExpiresAt <= 0L) || (not plan && e.ExpiresAt <> 0L) then None
        elif not (isSha256 e.SubjectHash) || not (List.forall isSha256 e.DetailHashes) then None
        elif List.exists (present >> not) e.OperationIds || not (strictlyOrdered e.OperationIds) then None
        elif (plan || e.Action = "restore-completion") && e.OperationIds.IsEmpty then None
        elif encodeApprovalEvidence e <> bytes then None
        else Some e
    with _ -> None

/// The plan hash of a receipt: the domain-prefixed evidence bytes.
let evidenceHash (bytes: byte array) = signingInput bytes |> sha256Hex

/// The subject hash a restore plan carries for the batch restore record it approves.
let resolutionHash (record: ProcessResolution) = encodeProcessResolution record |> signingInput |> sha256Hex

/// An uncompressed SEC1 P-256 point in lowercase hex, the form key registrations carry.
let publicKeyHex (key: ECDsa) =
    let parameters = key.ExportParameters(false)
    "04" + Convert.ToHexString(parameters.Q.X).ToLowerInvariant() + Convert.ToHexString(parameters.Q.Y).ToLowerInvariant()

/// A public-only P-256 key from an uncompressed SEC1 point in hex, or None when the point is malformed or not on the curve.
/// The caller disposes the key.
let importPoint (hex: string) : ECDsa option =
    try
        let raw = Convert.FromHexString hex
        if raw.Length <> 65 || raw[0] <> 4uy then None
        else Some (ECDsa.Create(ECParameters(Curve = ECCurve.NamedCurves.nistP256, Q = ECPoint(X = raw[1..32], Y = raw[33..]))))
    with _ -> None

let private verifiedBy (hex: string) (bytes: byte array) (signature: byte array) =
    match importPoint hex with
    | Some key -> (try verifySignature key bytes signature finally key.Dispose())
    | None -> false

type TrustKey = { Role: string; PublicKey: string; RegisteredAt: int64; RevokedAt: int64 option }
type ReceivedPlan = { Receipt: PlanReceipt; Evidence: ApprovalEvidence; EntryHash: string }
type ApprovedPlan = { Approval: PlanApproval; Evidence: ApprovalEvidence; Sequence: int64; ObservedAt: int64; Log: LogHead }

/// The replayed trust chain. Every judgement uses log sequences; times are observer stamps.
type Ledger = {
    RootKeyId: string; RootKey: string; ObserverKeyId: string; ObserverKey: string
    Head: LogHead; Heads: Map<int64, string>; LastObservedAt: int64
    Keys: Map<string, TrustKey>; Receipts: Map<int64, ReceivedPlan>; Approvals: Map<int64, ApprovedPlan>; Approved: Set<int64>
    Done: Set<string * string>; Revocations: Set<int64>; OpenFences: Map<string, int64>; Suspect: Map<string, int64>; Permanent: bool
    // Unit 14 install history: one reservation, one proof consumption and one completion per host and install.
    HostId: string; InstallId: string; Reservation: BootstrapReservation option; Consumption: Consumption option; UsedNonces: Set<string>
    BootstrapCompleted: string option
    // Unit 15: approved host evidence record hashes, with the trust sequence and the approving key id of each.
    Qualifications: Map<string, int64 * string>
}
/// A consumed first-state proof: the proof, the runner token that may make the first CAS and the trust sequence of the entry.
and Consumption = { Proof: FirstStateProof; RunnerToken: string; Sequence: int64; ObservedAt: int64 }

/// The bytes a revoking key signs in the trust chain: the revocation record fields and the last trust chain sequence
/// the operator verified offline, so the suspect range cannot be moved by whoever submits the revocation.
let encodeTrustRevocation (r: KeyRevocation) (verifiedThrough: int64) =
    canonical "trust-revocation" [ "revokedKeyId", Text r.RevokedKeyId; "reason", Text r.Reason; "sequence", Number r.Sequence; "previousHash", Text r.PreviousHash
                                   "keyId", Text r.KeyId; "verifiedThrough", Number verifiedThrough ]

/// One trust chain entry. A revocation carries the last trust chain sequence the operator verified offline.
type TrustEvent =
    | Registered of KeyRegistration * byte array
    | Revoked of KeyRevocation * byte array * int64
    | Received of PlanReceipt * byte array
    | Approved of PlanApproval * byte array * LogHead
    /// Unit 14: the installer reserves the first initialization.
    | Reserved of BootstrapReservation * byte array
    /// Unit 14: a runner consumes the installer's first-state proof; the token is the operation id of the first CAS.
    | Consumed of FirstStateProof * byte array * string
    /// Unit 14: the observer records the activation of the consuming runner token, the active anchor hash and the identity
    /// of the guard whose removal through its handle was confirmed.
    | BootstrapDone of string * string * string
    /// Unit 15: an approver-signed approval of a host evidence record hash of this host and install (decisions 9 and 12).
    /// The record itself is not in the chain.
    | Qualified of HostQualificationApproval * byte array

let start (rootKeyId: string) (rootKey: string) (observerKeyId: string) (observerKey: string) (genesis: LogHead) : Ledger option =
    let point hex = match importPoint hex with Some key -> key.Dispose(); true | None -> false
    if not (present rootKeyId && present observerKeyId) || rootKeyId = observerKeyId || rootKey = observerKey || not (point rootKey && point observerKey) then None
    elif isNull (box genesis) || genesis.Sequence <> 0L || not (isSha256 genesis.Hash) then None
    else Some { RootKeyId = rootKeyId; RootKey = rootKey; ObserverKeyId = observerKeyId; ObserverKey = observerKey; Head = genesis; Heads = Map.ofList [ 0L, genesis.Hash ]; LastObservedAt = 0L
                Keys = Map.empty; Receipts = Map.empty; Approvals = Map.empty; Approved = Set.empty; Done = Set.empty; Revocations = Set.empty
                OpenFences = Map.empty; Suspect = Map.empty; Permanent = false
                HostId = ""; InstallId = ""; Reservation = None; Consumption = None; UsedNonces = Set.empty; BootstrapCompleted = None
                Qualifications = Map.empty }

/// A key signs an entry at `sequence` only when its registration entry is earlier and its revocation entry, if any, is later.
let keyValidAt (ledger: Ledger) (keyId: string) (role: string) (sequence: int64) =
    match ledger.Keys.TryFind keyId with
    | Some key -> key.Role = role && key.RegisteredAt < sequence && (match key.RevokedAt with Some at -> sequence < at | None -> true)
    | None -> false

/// A record outside the trust chain that was checked at trust head `through` needs a key registered at or before that head
/// and not revoked by it. A later revocation does not invalidate it.
let keyValidThrough (ledger: Ledger) (keyId: string) (role: string) (through: int64) =
    match ledger.Keys.TryFind keyId with
    | Some key -> key.Role = role && key.RegisteredAt <= through && (match key.RevokedAt with Some at -> through < at | None -> true)
    | None -> false

/// Entries a compromised key signed after the last offline-verified sequence and before its revocation.
let suspect (ledger: Ledger) (keyId: string) (sequence: int64) =
    match ledger.Suspect.TryFind keyId, ledger.Keys.TryFind keyId with
    | Some from, Some key -> sequence > from && (match key.RevokedAt with Some at -> sequence < at | None -> true)
    | _ -> false

/// New children are allowed only while no revocation fence is open and the recovery root is intact.
let admits (ledger: Ledger) = not ledger.Permanent && ledger.OpenFences.IsEmpty

/// Verifies a signature with a key that is valid for `role` at `sequence`.
let verifyTrusted (ledger: Ledger) (keyId: string) (role: string) (sequence: int64) (bytes: byte array) (signature: byte array) =
    keyValidAt ledger keyId role sequence && verifiedBy ledger.Keys[keyId].PublicKey bytes signature

/// Verifies a signature of a record checked at trust head `through` with a key valid for `role` there.
let verifyTrustedThrough (ledger: Ledger) (keyId: string) (role: string) (through: int64) (bytes: byte array) (signature: byte array) =
    keyValidThrough ledger keyId role through && verifiedBy ledger.Keys[keyId].PublicKey bytes signature

/// The fence a compromise or loss revocation opens. It closes only through a fence release approval that names it.
let revocationFence (sequence: int64) = "revocation-" + string sequence

/// The approved restore plans for a subject, approved no later than `through`.
let restorePlansFor (ledger: Ledger) (subjectHash: string) (through: int64) =
    ledger.Approvals |> Map.toSeq |> Seq.map snd
    |> Seq.filter (fun a -> a.Approval.Action = "restore-plan" && a.Evidence.SubjectHash = subjectHash && a.Sequence <= through)

/// The first approved restore plan for a subject, approved no later than `through`.
let restorePlanFor (ledger: Ledger) (subjectHash: string) (through: int64) = restorePlansFor ledger subjectHash through |> Seq.tryHead

/// Remaining list item 15: whether the chain holds the waited restore plan approval of one offline recovery record. The
/// approval names the recovery, its fence and fence generation and carries the record hash as its subject, and its key is
/// not in a compromised range. The ledger accepted it only after the wait and before its expiry. Its expiry is the record's
/// approval expiry, so the record's expiry check at apply time is the plan's. A revoked recovery root fences for good.
let restorePlanApproved (ledger: Ledger) (recoveryId: string) (fenceId: string) (fenceGeneration: int64) (recordHash: string) (approvalExpiry: DateTimeOffset) =
    not (isNull (box ledger)) && not ledger.Permanent && approvalExpiry.UtcTicks % TimeSpan.TicksPerMillisecond = 0L &&
    ledger.Approvals |> Map.exists (fun _ a ->
        a.Approval.Action = "restore-plan" && a.Approval.RecoveryId = recoveryId && a.Evidence.FenceId = fenceId &&
        a.Evidence.FenceGeneration = fenceGeneration && a.Evidence.ExpiresAt = approvalExpiry.ToUnixTimeMilliseconds() &&
        a.Evidence.SubjectHash = recordHash && not (suspect ledger a.Approval.KeyId a.Sequence))

/// Unit 14: the detail hashes a guard removal approval carries for an offline recovery release. The first binds the guard file
/// identity and the second the release evidence the operator reports: guard identity checked, removal approved, guard removed
/// through its handle and its parent flushed, normal lock and access held, descendants ended and the completion reviewed.
let guardRemovalDetails (e: MeasurementHost.AnchorContract.ReleaseEvidence) : string list =
    let flag value = Number (if value then 1L else 0L)
    [ canonical "guard-identity" [ "guardIdentity", Text e.GuardIdentity ] |> signingInput |> sha256Hex
      canonical "guard-release-evidence" [ "guardIdentityValid", flag e.GuardIdentityValid; "removalApproved", flag e.RemovalApproved; "guardRemoved", flag e.GuardRemoved
                                           "parentFlushed", flag e.ParentFlushed; "normalLockHeld", flag e.NormalLockHeld; "accessHeld", flag e.AccessHeld
                                           "descendantsEnded", flag e.DescendantsEnded; "completionReviewed", flag e.CompletionReviewed ] |> signingInput |> sha256Hex ]

/// Unit 14: the trust entry hash of the approved guard removal at `sequence` for one offline recovery record. The approval names
/// the recovery, its fence and fence generation, carries the record hash as its subject and `details` as its detail hashes, and
/// cites a completion confirmation of the same record; the ledger accepted it only after the fence release of that recovery.
/// A permanently closed chain, an open revocation fence or a suspect approval refuses. Suspect is checked again here for every
/// approval the removal depends on, because a compromise revocation can make them suspect after they were cited: the cited
/// completion, the restore plan it cites and the fence release that cites it. None refuses the release.
let guardRemovalApproval (ledger: Ledger) (sequence: int64) (recoveryId: string) (fenceId: string) (fenceGeneration: int64) (recordHash: string) (details: string list) : string option =
    if isNull (box ledger) || not (admits ledger) || not (present recoveryId && present fenceId && isSha256 recordHash) then None else
    let trusted (a: ApprovedPlan) = not (suspect ledger a.Approval.KeyId a.Sequence)
    match ledger.Approvals.TryFind sequence with
    | Some a when a.Approval.Action = "guard-removal" && a.Approval.RecoveryId = recoveryId && a.Evidence.RecoveryId = recoveryId && a.Evidence.FenceId = fenceId &&
                  a.Evidence.FenceGeneration = fenceGeneration && a.Evidence.SubjectHash = recordHash && a.Evidence.DetailHashes = details &&
                  not (suspect ledger a.Approval.KeyId a.Sequence) && ledger.Done.Contains(recoveryId, "fence-release") ->
        match ledger.Approvals.TryFind a.Evidence.Cites with
        | Some completion when completion.Approval.Action = "restore-completion" && completion.Evidence.SubjectHash = recordHash && trusted completion ->
            let planTrusted = ledger.Approvals.TryFind completion.Evidence.Cites |> Option.exists trusted
            let releaseTrusted =
                ledger.Approvals |> Map.exists (fun _ r -> r.Approval.Action = "fence-release" && r.Approval.RecoveryId = recoveryId && r.Evidence.Cites = completion.Sequence && trusted r)
            if planTrusted && releaseTrusted then ledger.Heads.TryFind sequence else None
        | _ -> None
    | _ -> None

let private cited (ledger: Ledger) (e: ApprovalEvidence) (action: string) =
    match ledger.Approvals.TryFind e.Cites with
    | Some a when a.Approval.Action = action && a.Approval.RecoveryId = e.RecoveryId && a.Evidence.FenceId = e.FenceId &&
                  a.Evidence.FenceGeneration = e.FenceGeneration && not (suspect ledger a.Approval.KeyId a.Sequence) -> Some a
    | _ -> None

// The preceding approval of the same recovery must already be in the log; checked at receipt and again at approval.
let private predecessorReady (ledger: Ledger) (e: ApprovalEvidence) =
    match e.Action with
    | "restore-plan" -> true
    | "restore-completion" ->
        cited ledger e "restore-plan" |> Option.exists (fun plan -> plan.Evidence.SubjectHash = e.SubjectHash && Set.isSubset (Set.ofList e.OperationIds) (Set.ofList plan.Evidence.OperationIds))
    | "fence-release" -> (cited ledger e "restore-completion").IsSome
    | "guard-removal" -> (cited ledger e "restore-completion").IsSome && ledger.Done.Contains(e.RecoveryId, "fence-release")
    | _ -> false

let private waited (action: string) (receivedAt: int64) (approvedAt: int64) =
    if action = "restore-plan" || action = "fence-release" then approvedAt - receivedAt >= RequiredGap else true

let private actionReady (ledger: Ledger) (e: ApprovalEvidence) (sequence: int64) (observedAt: int64) (log: LogHead) =
    match e.Action with
    | "restore-plan" -> observedAt < e.ExpiresAt
    | "fence-release" ->
        // No key revocation and no new decision between the completion confirmation and the release.
        match cited ledger e "restore-completion" with
        | Some completion -> completion.Log = log && not (ledger.Revocations |> Set.exists (fun at -> at > completion.Sequence && at < sequence))
        | None -> false
    | _ -> predecessorReady ledger e

/// Applies one entry at `sequence`. None refuses the entry; a refused entry makes a replayed chain unreadable.
let apply (ledger: Ledger) (sequence: int64) (observedAt: int64) (entryHash: string) (event: TrustEvent) : Ledger option =
    try
        if isNull (box ledger) || isNull (box event) || ledger.Permanent || ledger.Head.Sequence = Int64.MaxValue || sequence <> ledger.Head.Sequence + 1L then None
        elif not (isSha256 entryHash) || observedAt < ledger.LastObservedAt then None
        else
        let advanced = { ledger with Head = { Sequence = sequence; Hash = entryHash }; Heads = ledger.Heads.Add(sequence, entryHash); LastObservedAt = observedAt }
        // A suspect range lies before the revocation, and keyValidAt already refuses a revoked key for a new entry,
        // so a new entry cannot be signed inside a suspect range; suspect entries are refused where they are cited.
        let byApprover (keyId: string) (bytes: byte array) (signature: byte array) = verifyTrusted ledger keyId "approver" sequence bytes signature
        let byRoot (keyId: string) (bytes: byte array) (signature: byte array) = keyId = ledger.RootKeyId && verifiedBy ledger.RootKey bytes signature
        match event with
        | Registered (r, signature) ->
            let bytes = encodeKeyRegistration r
            // Approver and installer keys come only from the recovery root, so an approver key cannot replace itself.
            let authority = if r.Role = "approver" || r.Role = "installer" then byRoot r.KeyId bytes signature else byApprover r.KeyId bytes signature
            let fresh =
                not ([ ledger.RootKeyId; ledger.ObserverKeyId ] |> List.contains r.RegisteredKeyId) && not (ledger.Keys.ContainsKey r.RegisteredKeyId) &&
                r.PublicKey <> ledger.RootKey && r.PublicKey <> ledger.ObserverKey && not (ledger.Keys |> Map.exists (fun _ key -> key.PublicKey = r.PublicKey))
            if decodeKeyRegistration bytes = Some r && r.Sequence = sequence && r.PreviousHash = ledger.Head.Hash && r.Role <> "recovery-root" && fresh && authority then
                Some { advanced with Keys = advanced.Keys.Add(r.RegisteredKeyId, { Role = r.Role; PublicKey = r.PublicKey; RegisteredAt = sequence; RevokedAt = None }) }
            else None
        | Revoked (r, signature, verifiedThrough) ->
            let bytes = encodeTrustRevocation r verifiedThrough
            let shaped = decodeKeyRevocation (encodeKeyRevocation r) = Some r && r.Sequence = sequence && r.PreviousHash = ledger.Head.Hash && verifiedThrough >= 0L && verifiedThrough < sequence
            let signer = byRoot r.KeyId bytes signature || (r.KeyId <> ledger.RootKeyId && byApprover r.KeyId bytes signature)
            if not (shaped && signer) then None
            elif r.RevokedKeyId = ledger.RootKeyId then
                // A lost or leaked recovery root leaves every host fenced for good; rotation needs a new install generation.
                if r.Reason = "rotation" then None else Some { advanced with Permanent = true; Revocations = advanced.Revocations.Add sequence }
            else
                match ledger.Keys.TryFind r.RevokedKeyId with
                | Some key when key.RevokedAt.IsNone && (r.KeyId = ledger.RootKeyId || not (key.Role = "approver" || key.Role = "installer")) ->
                    let fences = if r.Reason = "rotation" then advanced.OpenFences else advanced.OpenFences.Add(revocationFence sequence, sequence)
                    let suspects = if r.Reason = "compromise" then advanced.Suspect.Add(r.RevokedKeyId, verifiedThrough) else advanced.Suspect
                    Some { advanced with Keys = advanced.Keys.Add(r.RevokedKeyId, { key with RevokedAt = Some sequence }); OpenFences = fences; Suspect = suspects
                                         Revocations = advanced.Revocations.Add sequence }
                | _ -> None
        | Received (receipt, evidenceBytes) ->
            match decodeApprovalEvidence evidenceBytes with
            | Some e when decodePlanReceipt (encodePlanReceipt receipt) = Some receipt && receipt.Sequence = sequence && receipt.PreviousHash = ledger.Head.Hash &&
                          receipt.ObservedAt = observedAt && receipt.KeyId = ledger.ObserverKeyId && receipt.PlanHash = evidenceHash evidenceBytes &&
                          receipt.Action = e.Action && receipt.RecoveryId = e.RecoveryId && not (ledger.Done.Contains(e.RecoveryId, e.Action)) && predecessorReady ledger e ->
                Some { advanced with Receipts = advanced.Receipts.Add(sequence, { Receipt = receipt; Evidence = e; EntryHash = entryHash }) }
            | _ -> None
        | Approved (a, signature, log) ->
            let bytes = encodePlanApproval a
            match ledger.Receipts.TryFind a.ReceiptSequence with
            | Some received when decodePlanApproval bytes = Some a && not (ledger.Approved.Contains a.ReceiptSequence) && received.EntryHash = a.ReceiptHash &&
                                 received.Receipt.Action = a.Action && received.Receipt.RecoveryId = a.RecoveryId && received.Receipt.PlanHash = a.PlanHash &&
                                 not (ledger.Done.Contains(a.RecoveryId, a.Action)) && byApprover a.KeyId bytes signature &&
                                 not (isNull (box log)) && log.Sequence >= 0L && isSha256 log.Hash &&
                                 waited a.Action received.Receipt.ObservedAt observedAt && actionReady ledger received.Evidence sequence observedAt log ->
                let entry = { Approval = a; Evidence = received.Evidence; Sequence = sequence; ObservedAt = observedAt; Log = log }
                let fences = if a.Action = "fence-release" then advanced.OpenFences.Remove received.Evidence.FenceId else advanced.OpenFences
                Some { advanced with Approvals = advanced.Approvals.Add(sequence, entry); Approved = advanced.Approved.Add a.ReceiptSequence
                                     Done = advanced.Done.Add(a.RecoveryId, a.Action); OpenFences = fences }
            | _ -> None
        | Reserved (r, signature) ->
            let bytes = encodeBootstrapReservation r
            // The installer key comes only from the recovery root; a second reservation of the same install is refused.
            if decodeBootstrapReservation bytes = Some r && r.Sequence = sequence && r.PreviousHash = ledger.Head.Hash && present ledger.HostId &&
               r.HostId = ledger.HostId && r.InstallId = ledger.InstallId && ledger.Reservation.IsNone && admits ledger &&
               verifyTrusted ledger r.KeyId "installer" sequence bytes signature then
                Some { advanced with Reservation = Some r }
            else None
        | Consumed (p, signature, token) ->
            let bytes = encodeFirstStateProof p
            // Platform proposal: signature, issuer authority, identity binding, expiry, single-use nonce, the reserved history
            // version and no earlier consumption. Retries and elapsed time never reuse a proof. The proposal checks expiry by
            // the service's trusted clock; the observer stamp may differ from the server time by up to d, so the stamp must be
            // more than d before expiry and a proof is never accepted after its expiry by the server time.
            match ledger.Reservation with
            | Some r when decodeFirstStateProof bytes = Some p && ledger.Consumption.IsNone && admits ledger &&
                          p.HostId = r.HostId && p.InstallId = r.InstallId && p.ReservationToken = r.Token && p.HistoryVersion = r.HistoryVersion &&
                          p.IssuedAt <= observedAt && observedAt + SkewMilliseconds < p.ExpiresAt && not (ledger.UsedNonces.Contains p.Nonce) &&
                          present token && token <> r.Token && token.Length <= 256 &&
                          verifyTrusted ledger p.KeyId "installer" sequence bytes signature && not (suspect ledger p.KeyId sequence) ->
                Some { advanced with Consumption = Some { Proof = p; RunnerToken = token; Sequence = sequence; ObservedAt = observedAt }; UsedNonces = advanced.UsedNonces.Add p.Nonce }
            | _ -> None
        | BootstrapDone (token, anchorHash, guard) ->
            // The completion names the consuming token, the genesis active value of this host and install, and the guard
            // identity the proof was issued under. Replay and the audit recompute all three.
            let active = genesisActiveState ({ HostId = ledger.HostId; InstallId = ledger.InstallId; Generation = 0L; Sequence = 0L; Hash = ""; KeyId = "" }: AnchorState)
            match ledger.Consumption with
            | Some c when c.RunnerToken = token && ledger.BootstrapCompleted.IsNone && anchorHash = active.Hash && guard = c.Proof.GuardIdentity ->
                Some { advanced with BootstrapCompleted = Some anchorHash }
            | _ -> None
        | Qualified (a, signature) ->
            let bytes = encodeHostQualificationApproval a
            // Decision 12: an approver key valid at this sequence signs an approval for this host and install; a fenced chain refuses.
            if decodeHostQualificationApproval bytes = Some a && a.HostId = ledger.HostId && a.InstallId = ledger.InstallId && admits ledger && byApprover a.KeyId bytes signature then
                Some { advanced with Qualifications = advanced.Qualifications.Add(a.EvidenceHash, (sequence, a.KeyId)) }
            else None

    with _ -> None

/// Section 5: whether an entry rotates a measurement host key, which is allowed only with no unresolved work and no restore fence.
let rotatesHostKey (ledger: Ledger) (event: TrustEvent) =
    match event with
    | Registered (r, _) -> not (isNull (box r)) && r.Role = "host"
    | Revoked (r, _, _) -> not (isNull (box r)) && r.Reason = "rotation" && (ledger.Keys.TryFind r.RevokedKeyId |> Option.exists (fun key -> key.Role = "host"))
    | _ -> false

/// The heads a measurement host key rotation cites: the decision log head and the prepared chain head when it was written.
/// The audit re-checks the section 5 rotation conditions at these heads.
type RotationHeads = { Log: LogHead; Prepared: LogHead }

/// One trust chain entry body. `serverAt` is the server time the observer compared its clock with; `cited` is set only on
/// measurement host key rotations. The observer key signs these bytes.
let internal trustEntryBody (observerKeyId: string) (previous: LogHead) (observedAt: int64) (serverAt: int64) (cited: RotationHeads option) (event: TrustEvent) =
    let kind, record, signature, evidence, log, through =
        match event with
        | Registered (r, s) -> "key-registration", encodeKeyRegistration r, s, [||], (cited |> Option.map (fun c -> c.Log)), 0L
        | Revoked (r, s, t) -> "key-revocation", encodeKeyRevocation r, s, [||], (cited |> Option.map (fun c -> c.Log)), t
        | Received (r, e) -> "plan-receipt", encodePlanReceipt r, [||], e, None, 0L
        | Approved (a, s, l) -> "plan-approval", encodePlanApproval a, s, [||], Some l, 0L
        | Reserved (r, s) -> "bootstrap-reservation", encodeBootstrapReservation r, s, [||], None, 0L
        | Consumed (p, s, token) -> "bootstrap-consumption", encodeFirstStateProof p, s, System.Text.Encoding.UTF8.GetBytes(token: string), None, 0L
        | BootstrapDone (token, hash, guard) -> "bootstrap-completion", canonical "bootstrap-completion" [ "runnerToken", Text token; "anchorHash", Text hash; "guardIdentity", Text guard ], [||], [||], None, 0L
        | Qualified (a, s) -> "host-qualification", encodeHostQualificationApproval a, s, [||], None, 0L
    let prepared = cited |> Option.map (fun c -> c.Prepared)
    canonical "trust-entry" [ "observerKeyId", Text observerKeyId; "sequence", Number (previous.Sequence + 1L); "previousHash", Text previous.Hash; "observedAt", Number observedAt
                              "serverAt", Number serverAt; "event", Text kind; "record", Text (Convert.ToBase64String record); "signature", Text (Convert.ToBase64String signature)
                              "evidence", Text (Convert.ToBase64String evidence); "logSequence", Number (match log with Some l -> l.Sequence | None -> -1L)
                              "logHash", Text (match log with Some l -> l.Hash | None -> ""); "preparedSequence", Number (match prepared with Some p -> p.Sequence | None -> -1L)
                              "preparedHash", Text (match prepared with Some p -> p.Hash | None -> ""); "verifiedThrough", Number through ]

/// One replayed trust chain entry for the audit: the ledger before it, its event, its stamps and the heads it cites.
type TrustStep = { Sequence: int64; Before: Ledger; Event: TrustEvent; ObservedAt: int64; ServerAt: int64; Cited: RotationHeads option }

/// Whether a recorded observer stamp is within d of the recorded server time.
let internal withinSkew (observedAt: int64) (serverAt: int64) = serverAt >= 0L && abs (observedAt - serverAt) <= SkewMilliseconds

/// What a checkpoint store returns for one chain. Absent is accepted only while the chain holds no entry.
type SignedChainCheckpoint = { Head: ChainCheckpoint; Signature: byte array }
type ChainCheckpointRead = CheckpointAbsent | CheckpointSaved of SignedChainCheckpoint | CheckpointUnavailable

/// A separately retained store of chain checkpoints. Advance replaces the expected value only.
type IChainCheckpointStore =
    abstract Read: string -> ChainCheckpointRead
    abstract Advance: string * SignedChainCheckpoint option * SignedChainCheckpoint -> bool

type RefusingChainCheckpointStore() =
    interface IChainCheckpointStore with
        member _.Read(_) = CheckpointUnavailable
        member _.Advance(_, _, _) = false

let signChainCheckpoint (observerKey: ECDsa) (observerKeyId: string) (chain: string) (head: LogHead) =
    let record = { Chain = chain; Sequence = head.Sequence; Hash = head.Hash; KeyId = observerKeyId }
    { Head = record; Signature = sign observerKey (encodeChainCheckpoint record) }

/// The retained checkpoint of `chain` when the replayed heads contain it. Some None means an empty chain with no checkpoint yet.
/// None refuses the read: a truncated chain, a missing checkpoint for a non-empty chain or an unreadable store.
let internal protectedBy (checkpoints: IChainCheckpointStore) (observerKey: ECDsa) (observerKeyId: string) (chain: string) (heads: Map<int64, string>) : SignedChainCheckpoint option option =
    try
        match checkpoints.Read chain with
        | CheckpointAbsent when heads.Count = 1 && heads.ContainsKey 0L -> Some None
        | CheckpointSaved saved when not (isNull (box saved)) && not (isNull (box saved.Head)) && saved.Head.Chain = chain &&
                                     verifyChainCheckpointForKey observerKeyId observerKey (encodeChainCheckpoint saved.Head) saved.Signature &&
                                     heads.TryFind saved.Head.Sequence = Some saved.Head.Hash -> Some (Some saved)
        | _ -> None
    with _ -> None

/// Moves the retained checkpoint to `head` and confirms the stored value.
let internal advanceChain (checkpoints: IChainCheckpointStore) (observerKey: ECDsa) (observerKeyId: string) (chain: string) (saved: SignedChainCheckpoint option) (head: LogHead) =
    try
        let next = signChainCheckpoint observerKey observerKeyId chain head
        checkpoints.Advance(chain, saved, next) &&
        (match checkpoints.Read chain with CheckpointSaved confirmed -> confirmed.Head = next.Head && confirmed.Signature = next.Signature | _ -> false)
    with _ -> false

/// The fourth observer-signed chain: key registrations and revocations and the receipt and approval pairs of the four approver actions.
/// It stays outside the decision log for the same reason as the unit 11 chains. Approval entries cite the decision log head.
/// Every read checks the observer signature of each entry, replays the ledger and requires the retained chain checkpoint.
/// Writes stamp the observer time by the clock rule, take the directory writer lock and advance the checkpoint.
type TrustChain(store: DirectoryLog, hostId: string, installId: string, observerKey: ECDsa, observerKeyId: string, rootKeyId: string, rootKey: ECDsa, clock: unit -> int64 * int64, checkpoints: IChainCheckpointStore) =
    let gate = obj()
    let p256 (key: ECDsa) = not (isNull key) && (try key.ExportParameters(false).Curve.Oid.Value = "1.2.840.10045.3.1.7" with _ -> false)
    let configured () =
        not (isNull (box store)) && not (isNull (box checkpoints)) && not (isNull (box clock)) && p256 observerKey && p256 rootKey &&
        present hostId && present installId && present observerKeyId && present rootKeyId && observerKeyId <> rootKeyId &&
        publicKeyHex observerKey <> publicKeyHex rootKey
    let genesis () : LogHead =
        // Format v2 (unit 13) records serverAt and the cited rotation heads in every entry; v1 chains are not read.
        let prefix = System.Text.Encoding.ASCII.GetBytes("morph-ui.gh-164.observer-trust-genesis.v2\000")
        let identity = canonical "trust-chain" [ "hostId", Text hostId; "installId", Text installId; "rootKeyId", Text rootKeyId; "rootKey", Text (publicKeyHex rootKey) ]
        { Sequence = 0L; Hash = sha256Hex (Array.append prefix identity) }
    let decodeEvent (root: JsonElement) =
        let bytes (name: string) = root.GetProperty(name).GetString() |> Convert.FromBase64String
        let log: LogHead = { Sequence = root.GetProperty("logSequence").GetInt64(); Hash = root.GetProperty("logHash").GetString() }
        let prepared: LogHead = { Sequence = root.GetProperty("preparedSequence").GetInt64(); Hash = root.GetProperty("preparedHash").GetString() }
        let cited = if log.Sequence < 0L && prepared.Sequence < 0L then None else Some { Log = log; Prepared = prepared }
        match root.GetProperty("event").GetString() with
        | "key-registration" -> decodeKeyRegistration (bytes "record") |> Option.map (fun r -> Registered (r, bytes "signature"), cited)
        | "key-revocation" -> decodeKeyRevocation (bytes "record") |> Option.map (fun r -> Revoked (r, bytes "signature", root.GetProperty("verifiedThrough").GetInt64()), cited)
        | "plan-receipt" -> decodePlanReceipt (bytes "record") |> Option.map (fun r -> Received (r, bytes "evidence"), None)
        | "plan-approval" -> decodePlanApproval (bytes "record") |> Option.map (fun a -> Approved (a, bytes "signature", log), None)
        | "bootstrap-reservation" -> decodeBootstrapReservation (bytes "record") |> Option.map (fun r -> Reserved (r, bytes "signature"), None)
        | "bootstrap-consumption" ->
            decodeFirstStateProof (bytes "record") |> Option.map (fun p -> Consumed (p, bytes "signature", System.Text.UTF8Encoding(false, true).GetString(bytes "evidence")), None)
        | "bootstrap-completion" ->
            use completion = JsonDocument.Parse(ReadOnlyMemory<byte>(bytes "record"))
            let field (name: string) = completion.RootElement.GetProperty(name).GetString()
            Some (BootstrapDone (field "runnerToken", field "anchorHash", field "guardIdentity"), None)
        | "host-qualification" -> decodeHostQualificationApproval (bytes "record") |> Option.map (fun a -> Qualified (a, bytes "signature"), None)
        | _ -> None
    // Replays every entry and keeps each step for the audit.
    let replaySteps (containsLog: LogHead -> bool) : (Ledger * TrustStep list) option =
        try
            if not (configured ()) || isNull (box containsLog) then None else
            match start rootKeyId (publicKeyHex rootKey) observerKeyId (publicKeyHex observerKey) (genesis ()) with
            | None -> None
            | Some started ->
                let initial = { started with HostId = hostId; InstallId = installId }
                let mutable ledger = initial
                let mutable steps: TrustStep list = []
                let mutable valid = true
                let mutable ended = false
                while valid && not ended && ledger.Head.Sequence < 1000000L do
                    match store.Read(ledger.Head.Sequence + 1L) with
                    | Missing -> ended <- true
                    | Corrupt -> valid <- false
                    | Found wire ->
                        if wire.Length <= 64 || wire.Length > 1048576 then valid <- false else
                        let entry = wire[..wire.Length - 65]
                        if not (verifySignature observerKey entry wire[wire.Length - 64..]) then valid <- false else
                        use doc = JsonDocument.Parse(ReadOnlyMemory<byte>(entry))
                        let root = doc.RootElement
                        let observedAt = root.GetProperty("observedAt").GetInt64()
                        let serverAt = root.GetProperty("serverAt").GetInt64()
                        match decodeEvent root with
                        | Some (event, cited) when trustEntryBody observerKeyId ledger.Head observedAt serverAt cited event = entry && withinSkew observedAt serverAt &&
                                                   (match event with Approved (_, _, log) -> containsLog log | _ -> true) &&
                                                   (cited |> Option.forall (fun c -> containsLog c.Log)) ->
                            match apply ledger (ledger.Head.Sequence + 1L) observedAt (sha256Hex wire) event with
                            | Some next ->
                                steps <- { Sequence = next.Head.Sequence; Before = ledger; Event = event; ObservedAt = observedAt; ServerAt = serverAt; Cited = cited } :: steps
                                ledger <- next
                            | None -> valid <- false
                        | _ -> valid <- false
                if valid && ended then Some (ledger, List.rev steps) else None
        with _ -> None
    let replay (containsLog: LogHead -> bool) : Ledger option = replaySteps containsLog |> Option.map fst
    let read (containsLog: LogHead -> bool) : (Ledger * SignedChainCheckpoint option) option =
        replay containsLog |> Option.bind (fun ledger -> protectedBy checkpoints observerKey observerKeyId "trust" ledger.Heads |> Option.map (fun saved -> ledger, saved))
    // Stamps, checks the entry against the replayed ledger, creates it, re-reads it and advances the checkpoint.
    let write (containsLog: LogHead -> bool) (cited: RotationHeads option) (make: Ledger -> int64 -> TrustEvent option) : Ledger option =
        if not (configured ()) then None else
        store.Exclusive((fun () ->
            try
                match read containsLog with
                | Some (ledger, saved) when ledger.Head.Sequence < Int64.MaxValue ->
                    let signerNow, serverNow = clock ()
                    match stamp ledger.LastObservedAt signerNow serverNow |> Option.bind (fun observedAt -> make ledger observedAt |> Option.map (fun event -> observedAt, event)) with
                    | Some (observedAt, event) when cited |> Option.forall (fun c -> not (isNull (box c)) && containsLog c.Log) ->
                        let entry = trustEntryBody observerKeyId ledger.Head observedAt serverNow cited event
                        let wire = Array.append entry (sign observerKey entry)
                        let next: LogHead = { Sequence = ledger.Head.Sequence + 1L; Hash = sha256Hex wire }
                        if (apply ledger next.Sequence observedAt next.Hash event).IsNone || not (store.TryCreate(next.Sequence, wire)) then None
                        else
                            // The new entry is past the retained checkpoint until the checkpoint advances.
                            match replay containsLog with
                            | Some after when after.Head = next && advanceChain checkpoints observerKey observerKeyId "trust" saved next -> Some after
                            | _ -> None
                    | _ -> None
                | _ -> None
            with _ -> None), None)
    member _.Read(containsLog: LogHead -> bool) : Ledger option = lock gate (fun () -> read containsLog |> Option.map fst)
    /// Unit 13: every replayed step and the final ledger, for the audit. Requires the retained chain checkpoint like Read.
    member internal _.Steps(containsLog: LogHead -> bool) : (Ledger * TrustStep list) option = lock gate (fun () ->
        match read containsLog, replaySteps containsLog with
        | Some (ledger, _), Some (replayed, steps) when replayed = ledger -> Some (ledger, steps)
        | _ -> None)
    member _.HostId = hostId
    member _.InstallId = installId
    member _.ObserverKeyId = observerKeyId
    member _.ObserverPublicKey = if isNull observerKey then "" else publicKeyHex observerKey
    member _.Checkpoints = checkpoints
    /// The observer time for a record outside the trust chain, stamped by the clock rule after the last trust entry.
    member this.Now(containsLog: LogHead -> bool) : int64 option = this.Stamp(containsLog) |> Option.map fst
    /// The observer stamp and the server time it was compared with, for a record outside the trust chain that keeps both.
    member _.Stamp(containsLog: LogHead -> bool) : (int64 * int64) option = lock gate (fun () ->
        try
            match read containsLog with
            | Some (ledger, _) -> let signerNow, serverNow = clock () in stamp ledger.LastObservedAt signerNow serverNow |> Option.map (fun observedAt -> observedAt, serverNow)
            | None -> None
        with _ -> None)
    /// `cited` carries the decision log and prepared chain heads of a measurement host key rotation; the signer passes them.
    member _.Register(containsLog: LogHead -> bool, record: KeyRegistration, signature: byte array, ?cited: RotationHeads) : bool = lock gate (fun () ->
        if isNull (box record) || isNull signature then false
        else (write containsLog cited (fun _ _ -> Some (Registered (record, Array.copy signature)))).IsSome)
    member _.Revoke(containsLog: LogHead -> bool, record: KeyRevocation, signature: byte array, verifiedThrough: int64, ?cited: RotationHeads) : bool = lock gate (fun () ->
        if isNull (box record) || isNull signature then false
        else (write containsLog cited (fun _ _ -> Some (Revoked (record, Array.copy signature, verifiedThrough)))).IsSome)
    /// The observer receives an evidence document and stamps the receipt; the waiting time counts from this stamp.
    member _.Receive(containsLog: LogHead -> bool, evidence: byte array) : PlanReceipt option = lock gate (fun () ->
        if isNull evidence then None else
        let bytes = Array.copy evidence
        write containsLog None (fun ledger observedAt ->
            decodeApprovalEvidence bytes |> Option.map (fun e ->
                Received ({ Action = e.Action; RecoveryId = e.RecoveryId; PlanHash = evidenceHash bytes; Sequence = ledger.Head.Sequence + 1L
                            PreviousHash = ledger.Head.Hash; ObservedAt = observedAt; KeyId = observerKeyId }, bytes)))
        |> Option.bind (fun after -> after.Receipts.TryFind after.Head.Sequence |> Option.map (fun received -> received.Receipt)))
    /// `log` is the decision log head the approval cites; the caller passes its current head.
    member _.Approve(containsLog: LogHead -> bool, approval: PlanApproval, signature: byte array, log: LogHead) : bool = lock gate (fun () ->
        if isNull (box approval) || isNull signature || isNull (box log) || not (containsLog log) then false
        else (write containsLog None (fun _ _ -> Some (Approved (approval, Array.copy signature, log)))).IsSome)
    /// Unit 14: records the installer's reservation. Sequence and PreviousHash in the record name the next trust entry.
    member _.Reserve(containsLog: LogHead -> bool, record: BootstrapReservation, signature: byte array) : bool = lock gate (fun () ->
        if isNull (box record) || isNull signature then false
        else (write containsLog None (fun _ _ -> Some (Reserved (record, Array.copy signature)))).IsSome)
    /// Unit 14: consumes a first-state proof for `runnerToken`; the observer stamp must lie inside the proof validity.
    member _.Consume(containsLog: LogHead -> bool, proof: FirstStateProof, signature: byte array, runnerToken: string) : bool = lock gate (fun () ->
        if isNull (box proof) || isNull signature || String.IsNullOrWhiteSpace runnerToken then false
        else (write containsLog None (fun _ _ -> Some (Consumed (proof, Array.copy signature, runnerToken)))).IsSome)
    /// Unit 14: records the activation; the signer passes the active anchor hash it read from the decision log and the
    /// identity of the removed guard.
    member internal _.CompleteBootstrap(containsLog: LogHead -> bool, runnerToken: string, anchorHash: string, guardIdentity: string) : bool = lock gate (fun () ->
        if String.IsNullOrWhiteSpace runnerToken || isNull anchorHash || isNull guardIdentity then false
        else (write containsLog None (fun _ _ -> Some (BootstrapDone (runnerToken, anchorHash, guardIdentity)))).IsSome)
    /// Unit 15: records an approver-signed approval of a host evidence record hash. The formal lock opens only for a local
    /// record whose hash is approved here.
    member _.Qualify(containsLog: LogHead -> bool, approval: HostQualificationApproval, signature: byte array) : bool = lock gate (fun () ->
        if isNull (box approval) || isNull signature then false
        else (write containsLog None (fun _ _ -> Some (Qualified (approval, Array.copy signature)))).IsSome)
