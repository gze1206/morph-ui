module MeasurementHost.AnchorProtocol

// In-memory fixture: the keys, signatures and storage are test doubles only.
open System
open System.Security.Cryptography
open System.Text
open System.Text.Json
open MeasurementHost.AnchorContract

let private hash (value: string) = SHA256.HashData(Encoding.UTF8.GetBytes(value)) |> Convert.ToHexString
let private digest (bytes: byte array) = SHA256.HashData(bytes) |> Convert.ToHexString |> fun x -> x.ToLowerInvariant()

// P-256 test keys generated per process. They are fixtures, not secrets, and nothing outside this process trusts them.
let private runnerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
let private observerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
let private approverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
let internal fixtureKey (issuer: string) =
    match issuer with
    | "fixture-runner" -> runnerKey
    | "fixture-observer" -> observerKey
    | "fixture-approver" -> approverKey
    | _ -> null

// Canonical anchor-record bytes replace the F# %A text. The issuer name is the key identifier.
let internal responseBytes (r: Request) =
    AnchorRecord.canonical "anchor-response" [ "operationId", AnchorRecord.Text r.Id; "requestHash", AnchorRecord.Text r.Hash; "expected", AnchorRecord.Number(int64 r.Expected); "next", AnchorRecord.Number(int64 r.Next); "decision", AnchorRecord.Text "applied" ]
let internal receiptBytes (r: Receipt) =
    AnchorRecord.canonical "anchor-receipt" [ "operationId", AnchorRecord.Text r.OperationId; "responseHash", AnchorRecord.Text r.ResponseHash; "keyId", AnchorRecord.Text r.Issuer ]
let internal evidenceBytes (e: Evidence) =
    AnchorRecord.canonical "completion-evidence" [ "operationId", AnchorRecord.Text e.OperationId; "receiptHash", AnchorRecord.Text e.ReceiptHash; "keyId", AnchorRecord.Text e.Issuer ]
let internal authorizationBytes (a: RecoveryAuthorization) =
    AnchorRecord.canonical "recovery-authorization" [ "operationId", AnchorRecord.Text a.OperationId; "requestHash", AnchorRecord.Text a.RequestHash; "fence", AnchorRecord.Text a.Fence; "keyId", AnchorRecord.Text a.Issuer ]
let private responseHash (r: Request) = digest (responseBytes r)
// The receipt hash covers the signed fields and the signature itself, so evidence binds one stored receipt exactly.
let internal receiptEnvelopeBytes (r: Receipt) =
    AnchorRecord.canonical "anchor-receipt-envelope" [ "operationId", AnchorRecord.Text r.OperationId; "responseHash", AnchorRecord.Text r.ResponseHash; "keyId", AnchorRecord.Text r.Issuer; "signature", AnchorRecord.Text r.Signature ]
// The envelope is hashed with the same domain prefix that precedes every signed anchor record.
let private receiptHash (r: Receipt) = digest (AnchorRecord.signingInput (receiptEnvelopeBytes r))
// ECDSA is randomized; the fixture reuses one signature per key and canonical bytes so the same record is issued identically.
let private issued = System.Collections.Concurrent.ConcurrentDictionary<struct (ECDsa * string), string>()
let private signWith (key: ECDsa) (bytes: byte array) =
    issued.GetOrAdd(struct (key, Convert.ToHexString bytes), fun _ -> AnchorRecord.sign key bytes |> Convert.ToHexString |> fun x -> x.ToLowerInvariant())
// Accepts only the lowercase hex of a low-S signature by the given test key over the canonical bytes.
let private signedBy (key: ECDsa) (encode: 'a -> byte array) (value: 'a) (signature: string) =
    try not (isNull signature) && signature = signature.ToLowerInvariant() && AnchorRecord.verifySignature key (encode value) (Convert.FromHexString signature)
    with _ -> false
let private receiptSigned (r: Receipt) = signedBy runnerKey receiptBytes r r.Signature
let private evidenceSigned (e: Evidence) = signedBy observerKey evidenceBytes e e.Signature
let private authorizationSigned (a: RecoveryAuthorization) = signedBy approverKey authorizationBytes a a.Signature

let internal baselineRequestHash (b: Baselines) =
    let fields = [ b.Host; b.Install; b.Token; string b.RegistrySequence; b.RegistryHash; string b.BarrierSequence; b.BarrierHash ]
    fields |> List.map (fun x -> string (Encoding.UTF8.GetByteCount x) + ":" + x) |> String.concat "" |> hash

let internal registryRequestHash (v: RegistryUpdate) =
    [ v.Host; v.Install; string v.PreviousSequence; v.PreviousHash; string v.Sequence; v.Hash ]
    |> List.map (fun x -> string (Encoding.UTF8.GetByteCount x) + ":" + x) |> String.concat "" |> hash

type internal FixtureIssuer() =
    member _.SignReceipt(receipt: Receipt) =
        { receipt with Signature = signWith runnerKey (receiptBytes receipt) }
    member _.SignEvidence(evidence: Evidence) =
        { evidence with Signature = signWith observerKey (evidenceBytes evidence) }
    member _.SignRecovery(authorization: RecoveryAuthorization) =
        { authorization with Signature = signWith approverKey (authorizationBytes authorization) }
    member _.IssueReceipt(r: Request) =
        let receipt: Receipt = { OperationId = r.Id; ResponseHash = responseHash r; Issuer = "fixture-runner"; Signature = "" }
        { receipt with Signature = signWith runnerKey (receiptBytes receipt) }
    member _.IssueEvidence(receipt: Receipt) =
        let evidence: Evidence = { OperationId = receipt.OperationId; ReceiptHash = receiptHash receipt; Issuer = "fixture-observer"; Signature = "" }
        { evidence with Signature = signWith observerKey (evidenceBytes evidence) }
    member _.IssueRecoveryAuthorization(r: Request, fence: string) =
        let authorization: RecoveryAuthorization = { OperationId = r.Id; RequestHash = r.Hash; Fence = fence; Issuer = "fixture-approver"; Signature = "" }
        { authorization with Signature = signWith approverKey (authorizationBytes authorization) }

// `trust` reads the trust chain whose guard removal approvals release an offline recovery (unit 14). Whoever builds the
// anchor injects it; without it every release and every verification of release history is refused.
type internal TestDouble(initial: int, ?saved: Snapshot, ?syncRoot: obj, ?startBlocked: bool, ?trust: unit -> KeyTrust.Ledger option) =
    let gate = defaultArg syncRoot (obj ())
    let trust = defaultArg trust (fun () -> None)
    let removalApproved (recoveryId: string) (fenceId: string) (generation: int64) (recordHash: string) (evidence: ReleaseEvidence) (sequence: int64) =
        try
            if obj.ReferenceEquals(evidence, null) || not (AnchorRecord.isGuardIdentity evidence.GuardIdentity) then None
            else
                trust ()
                // Remaining list item 16: once the chain records the first-state consumption, only the guard that
                // consumption proved can be released. Without a consumption the approval alone decides, as before.
                |> Option.filter (fun ledger -> ledger.Consumption |> Option.forall (fun c -> String.Equals(c.Proof.GuardIdentity, evidence.GuardIdentity, StringComparison.Ordinal)))
                |> Option.bind (fun ledger -> KeyTrust.guardRemovalApproval ledger sequence recoveryId fenceId generation recordHash (KeyTrust.guardRemovalDetails evidence))
        with _ -> None
    let removalFor (record: RecoveryValidation.Record) evidence sequence =
        if obj.ReferenceEquals(record, null) then None
        else removalApproved record.RecoveryId record.FenceId record.FenceGeneration (RecoveryValidation.recordHash record) evidence sequence
    let mutable current = saved |> Option.map _.Current |> Option.defaultValue initial
    let mutable operations = saved |> Option.map _.Operations |> Option.defaultValue Map.empty
    let mutable recoveryFence = saved |> Option.bind _.RecoveryFence
    let mutable fenceGeneration = saved |> Option.map _.RecoveryFenceGeneration |> Option.defaultValue 0L
    let serviceGeneration = saved |> Option.map _.ServiceGeneration |> Option.defaultValue 1L
    let mutable baselines = saved |> Option.bind _.Baselines
    let mutable initialRequests = saved |> Option.map _.InitialRequests |> Option.defaultValue Set.empty
    let mutable registryRequests = saved |> Option.map _.RegistryRequests |> Option.defaultValue Set.empty
    let mutable recoveredOperations = saved |> Option.map _.RecoveredOperations |> Option.defaultValue Set.empty
    let mutable recoveryApplied = saved |> Option.map _.RecoveryApplied |> Option.defaultValue false
    let mutable recoveryCompleted = saved |> Option.map _.RecoveryCompleted |> Option.defaultValue false
    let mutable recoverySuspended = saved |> Option.map (fun s -> s.RecoverySuspended || s.RecoveryFence.IsSome) |> Option.defaultValue false
    let mutable restoreRequired = saved |> Option.map (fun s -> s.RestoreRequired || s.RecoveryFence.IsSome) |> Option.defaultValue false
    let mutable recoveryHead = saved |> Option.map _.RecoveryHead |> Option.defaultValue ""
    let mutable recoveryIds = saved |> Option.map _.RecoveryIds |> Option.defaultValue Set.empty
    let mutable recoveryReleaseHash = saved |> Option.map _.RecoveryReleaseHash |> Option.defaultValue ""
    let mutable live: Set<string> = Set.empty
    let mutable confirmed: Set<string> = Set.empty
    let requiresHandoff = defaultArg startBlocked false
    let hasHistory () = recoveryHead <> "" || recoveryReleaseHash <> "" || not recoveryIds.IsEmpty || not recoveredOperations.IsEmpty || fenceGeneration > 0L || recoveryApplied || recoveryCompleted || recoverySuspended
    let mutable requiresPriorHistoryValidation = saved.IsSome && hasHistory ()
    let mutable localBlocked = requiresHandoff || requiresPriorHistoryValidation
    let mutable verifiedRecovery = false
    let mutable confirmationCount = 0
    let mutable storageSink: (Snapshot -> unit) = ignore
    let mutable recoveryReleaseSink: (Snapshot -> bool) = fun _ -> true
    let snapshot () = { Current = current; Operations = operations; RecoveryFence = recoveryFence; RecoveryFenceGeneration = fenceGeneration; ServiceGeneration = serviceGeneration; Baselines = baselines; InitialRequests = initialRequests; RegistryRequests = registryRequests; RecoveredOperations = recoveredOperations; RecoveryApplied = recoveryApplied; RecoveryCompleted = recoveryCompleted; RecoverySuspended = recoverySuspended; RestoreRequired = restoreRequired; RecoveryHead = recoveryHead; RecoveryIds = recoveryIds; RecoveryReleaseHash = recoveryReleaseHash }
    let publishStorage () = storageSink (snapshot ())
    let mutable runnerUncertain: Set<string> = Set.empty
    let mutable decisionDelivered: Set<string> = Set.empty
    let mutable receiptSent: Set<string> = Set.empty
    let valid (r: Request) = not (String.IsNullOrWhiteSpace r.Id || String.IsNullOrWhiteSpace r.Hash)
    let unresolved () = operations |> Map.exists (fun id _ -> not (confirmed.Contains id || recoveredOperations.Contains id))
    static member Restore(snapshot: Snapshot, ?syncRoot: obj, ?startBlocked: bool, ?trust: unit -> KeyTrust.Ledger option) =
        TestDouble(snapshot.Current, snapshot, ?syncRoot = syncRoot, ?startBlocked = startBlocked, ?trust = trust)
    /// The trust entry hash of the guard removal approval at `sequence` for the record and release evidence, or None.
    member _.GuardRemovalApproved(record: RecoveryValidation.Record, evidence: ReleaseEvidence, sequence: int64) = removalFor record evidence sequence
    /// Remaining list item 15: whether the injected trust chain holds the waited restore plan approval of the record.
    member _.RestorePlanApproved(record: RecoveryValidation.Record) =
        try
            not (obj.ReferenceEquals(record, null)) &&
            trust () |> Option.exists (fun ledger -> KeyTrust.restorePlanApproved ledger record.RecoveryId record.FenceId record.FenceGeneration (RecoveryValidation.recordHash record) record.ApprovalExpiry)
        with _ -> false
    member _.Current = lock gate (fun () -> current)
    member _.SetStorageSink(sink: Snapshot -> unit) = lock gate (fun () -> storageSink <- sink)
    member _.SetRecoveryReleaseSink(sink: Snapshot -> bool) = lock gate (fun () -> recoveryReleaseSink <- sink)
    member _.ConfirmationCount = lock gate (fun () -> confirmationCount)
    member _.Find(id) = lock gate (fun () -> Map.tryFind id operations)
    member _.Snapshot() = lock gate snapshot
    member _.VerifyRecovery(saved: RecoveryValidation.Snapshot, observation: RecoveryValidation.Evidence) = lock gate (fun () ->
        if not (RecoveryValidation.verify (snapshot ()) saved observation (unresolved ()) removalFor) then false
        else verifiedRecovery <- true; requiresPriorHistoryValidation <- false; true)
    member _.InvalidateRecoveryVerification() = lock gate (fun () ->
        verifiedRecovery <- false; requiresPriorHistoryValidation <- hasHistory (); localBlocked <- true; restoreRequired <- true; publishStorage ())
    member _.EnableVerifiedRecovery() = lock gate (fun () ->
        if not verifiedRecovery || restoreRequired || recoveryFence.IsSome || unresolved () then false
        else localBlocked <- false; true)
    member _.EnableVerifiedRecoveryIfStandalone() = lock gate (fun () ->
        if not verifiedRecovery || restoreRequired || recoveryFence.IsSome || unresolved () then false
        else
            if not requiresHandoff then localBlocked <- false
            true)
    member _.RequireOfflineRecovery() = lock gate (fun () -> restoreRequired <- true; publishStorage ())
    // Recovery-only fixture operations share the CAS serialization lock.
    member _.BeginOfflineRecovery(id: string) = lock gate (fun () ->
        if String.IsNullOrWhiteSpace id || recoveryFence.IsSome || recoveryIds.Contains id || fenceGeneration = Int64.MaxValue then false
        else fenceGeneration <- fenceGeneration + 1L; recoveryFence <- Some id; restoreRequired <- true; recoveryApplied <- false; recoveryCompleted <- false; recoverySuspended <- false; publishStorage (); true)
    member _.SuspendOfflineRecovery(id: string) = lock gate (fun () ->
        if recoveryFence <> Some id then false
        else recoverySuspended <- true; publishStorage (); true)
    member _.ApplyOfflineRecovery(id: string, expected: Baselines option, next: Baselines, ids: Set<string>, previousRecovery: string, nextRecovery: string) = lock gate (fun () ->
        let pending = operations |> Map.toSeq |> Seq.map fst |> Set.ofSeq |> fun all -> Set.difference all recoveredOperations
        let decided = ids |> Set.forall (fun opId -> operations |> Map.tryFind opId |> Option.exists (fun op -> op.Stage <> Prepared))
        let monotonic =
            match expected with
            | Some b -> next.Host = b.Host && next.Install = b.Install && next.Token = b.Token && next.RegistrySequence = b.RegistrySequence && next.RegistryHash = b.RegistryHash &&
                        next.BarrierSequence >= b.BarrierSequence && (next.BarrierSequence <> b.BarrierSequence || next.BarrierHash = b.BarrierHash)
            | None -> next.RegistrySequence = 0L && next.BarrierSequence = 0L && not (String.IsNullOrWhiteSpace next.Host || String.IsNullOrWhiteSpace next.Install || String.IsNullOrWhiteSpace next.Token)
        if recoveryFence <> Some id || recoveryApplied || recoverySuspended || baselines <> expected || current = Int32.MaxValue || ids <> pending || not decided || not monotonic ||
           recoveryIds.Contains id || previousRecovery <> recoveryHead || nextRecovery = previousRecovery || String.IsNullOrWhiteSpace nextRecovery then false
        else
            current <- current + 1
            baselines <- Some next
            recoveredOperations <- Set.union recoveredOperations ids
            recoveryHead <- nextRecovery
            recoveryIds <- recoveryIds.Add id
            recoveryApplied <- true
            publishStorage (); true)
    member _.CompleteOfflineRecovery(id: string, expectedHead: string) = lock gate (fun () ->
        if recoveryFence <> Some id || not recoveryApplied || recoveryCompleted || recoverySuspended || expectedHead <> recoveryHead then false
        else recoveryCompleted <- true; publishStorage (); true)
    /// `approval` is the trust chain sequence of the guard removal approval for this record and release evidence.
    member _.ReleaseOfflineRecovery(id: string, operatorId: string, recordBytes: byte array, evidence: ReleaseEvidence, now: DateTimeOffset, approval: int64) = lock gate (fun () ->
        try
            let digest = SHA256.HashData(recordBytes) |> Convert.ToHexString |> fun x -> x.ToLowerInvariant()
            use document = JsonDocument.Parse(recordBytes.AsMemory())
            let issued = document.RootElement.GetProperty("approvalTime").GetDateTimeOffset()
            let expiry = document.RootElement.GetProperty("approvalExpiry").GetDateTimeOffset()
            let recoveryId = document.RootElement.GetProperty("recoveryId").GetString()
            let fenceId = document.RootElement.GetProperty("fenceId").GetString()
            let recordGeneration = document.RootElement.GetProperty("fenceGeneration").GetInt64()
            let options = JsonSerializerOptions(PropertyNamingPolicy = JsonNamingPolicy.CamelCase)
            let payload = Array.append recordBytes (JsonSerializer.SerializeToUtf8Bytes(evidence, options))
            let approvalHash = removalApproved recoveryId fenceId recordGeneration digest evidence approval
            if recoveryFence <> Some id || not recoveryApplied || not recoveryCompleted || recoverySuspended || operatorId <> "fixture-operator" || digest <> recoveryHead ||
               recoveryId <> id || fenceId <> id || recordGeneration <> fenceGeneration || approvalHash.IsNone ||
               issued > now || now >= expiry || not (evidence.GuardIdentityValid && evidence.RemovalApproved && evidence.GuardRemoved && evidence.ParentFlushed && evidence.NormalLockHeld && evidence.AccessHeld && evidence.DescendantsEnded && evidence.CompletionReviewed) then false
            else
                let releaseHash = SHA256.HashData(Array.concat [Encoding.UTF8.GetBytes(recoveryReleaseHash); payload; Encoding.UTF8.GetBytes(Option.defaultValue "" approvalHash)]) |> Convert.ToHexString |> fun x -> x.ToLowerInvariant()
                let proposed = { snapshot () with RecoveryFence = None; RestoreRequired = false; RecoveryApplied = false; RecoveryCompleted = false; RecoverySuspended = false; RecoveryReleaseHash = releaseHash }
                if not (recoveryReleaseSink proposed) then false
                else recoveryFence <- None; restoreRequired <- false; recoveryApplied <- false; recoveryCompleted <- false; recoverySuspended <- false; recoveryReleaseHash <- releaseHash; (if not requiresPriorHistoryValidation then localBlocked <- false); publishStorage (); true
        with :? ArgumentException | :? JsonException | :? InvalidOperationException | :? FormatException | :? System.Collections.Generic.KeyNotFoundException -> false)
    member _.Restart() = lock gate (fun () -> live <- Set.empty; confirmed <- Set.empty; runnerUncertain <- Set.empty; decisionDelivered <- Set.empty; receiptSent <- Set.empty; verifiedRecovery <- false; if hasHistory () then (requiresPriorHistoryValidation <- true; localBlocked <- true))
    member _.Unresolved = lock gate unresolved
    member _.RunnerUncertain(id) = lock gate (fun () -> runnerUncertain.Contains id)
    member _.RunnerDecisionDelivered(id) = lock gate (fun () -> decisionDelivered.Contains id)
    member _.RunnerReceiptSent(id) = lock gate (fun () -> receiptSent.Contains id)
    member _.Prepare(r: Request) = lock gate (fun () ->
        if not (valid r) || localBlocked || restoreRequired || recoveryFence.IsSome || operations.ContainsKey r.Id || unresolved () then false
        else
            operations <- operations.Add(r.Id, { Request = r; Stage = Prepared; Sealed = false; Receipt = None; Evidence = None })
            live <- live.Add r.Id
            true)
    member _.PrepareInitial(r: Request) = lock gate (fun () ->
        if not (valid r) || localBlocked || restoreRequired || recoveryFence.IsSome || operations.ContainsKey r.Id || unresolved () then false
        else
            operations <- operations.Add(r.Id, { Request = r; Stage = Prepared; Sealed = false; Receipt = None; Evidence = None })
            initialRequests <- initialRequests.Add r.Id
            live <- live.Add r.Id
            true)
    member _.Decide(r: Request) = lock gate (fun () ->
        match operations.TryFind r.Id with
        | Some op when op.Request = r && op.Stage = Prepared && not op.Sealed && live.Contains r.Id && not localBlocked && not restoreRequired && recoveryFence.IsNone && not (initialRequests.Contains r.Id) && not (registryRequests.Contains r.Id) ->
            let decision = if current = r.Expected && r.Expected <> Int32.MaxValue && r.Next = r.Expected + 1 then Applied else NotApplied
            if decision = Applied then current <- r.Next
            operations <- operations.Add(r.Id, { op with Stage = Decided decision; Sealed = decision = NotApplied })
            Some decision
        | _ -> None)
    member _.PrepareRegistry(r: Request) = lock gate (fun () ->
        if not (valid r) || localBlocked || restoreRequired || recoveryFence.IsSome || operations.ContainsKey r.Id || unresolved () then false
        else
            operations <- operations.Add(r.Id, { Request = r; Stage = Prepared; Sealed = false; Receipt = None; Evidence = None })
            registryRequests <- registryRequests.Add r.Id
            live <- live.Add r.Id
            true)
    member _.DecideRegistry(r: Request, value: RegistryUpdate) = lock gate (fun () ->
        let hashValid (h: string) = not (isNull h) && h.Length = 64 && Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')) h
        match operations.TryFind r.Id, baselines with
        | Some op, Some b when op.Request = r && op.Stage = Prepared && not op.Sealed && live.Contains r.Id
                               && registryRequests.Contains r.Id && not localBlocked && not restoreRequired && recoveryFence.IsNone && current = r.Expected
                               && r.Expected < Int32.MaxValue && r.Next = r.Expected + 1
                               && b.Host = value.Host && b.Install = value.Install
                               && b.RegistrySequence = value.PreviousSequence && b.RegistryHash = value.PreviousHash
                               && value.PreviousSequence >= 0L && value.PreviousSequence < Int64.MaxValue
                               && value.Sequence = value.PreviousSequence + 1L && hashValid value.Hash
                               && r.Hash = registryRequestHash value ->
            current <- r.Next
            baselines <- Some { b with RegistrySequence = value.Sequence; RegistryHash = value.Hash }
            operations <- operations.Add(r.Id, { op with Stage = Decided Applied })
            Some Applied
        | _ -> None)
    // The baseline payload and decision are committed under the same fixture lock.

    member _.DecideInitial(r: Request, value: Baselines) = lock gate (fun () ->
        match operations.TryFind r.Id with
        | Some op when op.Request = r && op.Stage = Prepared && not op.Sealed && live.Contains r.Id
                       && initialRequests.Contains r.Id && not localBlocked && not restoreRequired && recoveryFence.IsNone && baselines.IsNone && current = r.Expected
                       && r.Expected = 1 && r.Next = 2 && value.RegistrySequence = 0L && value.BarrierSequence = 0L
                       && not (String.IsNullOrWhiteSpace value.Host || String.IsNullOrWhiteSpace value.Install || String.IsNullOrWhiteSpace value.Token)
                       && ([value.RegistryHash; value.BarrierHash] |> List.forall (fun h -> not (isNull h) && h.Length = 64 && (h |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))))
                       && r.Hash = baselineRequestHash value ->
            current <- r.Next
            baselines <- Some value
            operations <- operations.Add(r.Id, { op with Stage = Decided Applied })
            Some Applied
        | _ -> None)
    // Reservation-only fencing shares the same fixture service boundary as CAS.
    member _.FenceReservation(r: Request, authorization: RecoveryAuthorization) = lock gate (fun () ->
        if recoveryFence.IsSome || not (valid r)
           || authorization.OperationId <> r.Id || authorization.RequestHash <> r.Hash
           || String.IsNullOrWhiteSpace authorization.Fence || authorization.Issuer <> "fixture-approver"
           || not (authorizationSigned authorization) then false
        else
            recoveryFence <- Some authorization.Fence
            publishStorage ()
            true)
    member _.BeginRecovery(r: Request, authorization: RecoveryAuthorization) = lock gate (fun () ->
        match operations.TryFind r.Id with
        | Some op when op.Request = r && op.Stage = Prepared && not (live.Contains r.Id) && recoveryFence.IsNone
                       && authorization.OperationId = r.Id && authorization.RequestHash = r.Hash
                       && not (String.IsNullOrWhiteSpace authorization.Fence) && authorization.Issuer = "fixture-approver"
                       && authorizationSigned authorization ->
            recoveryFence <- Some authorization.Fence; true
        | _ -> false)
    member _.SealNotApplied(r: Request, authorization: RecoveryAuthorization) = lock gate (fun () ->
        match operations.TryFind r.Id with
        | Some op when op.Request = r && op.Stage = Prepared && not (live.Contains r.Id)
                       && authorization.OperationId = r.Id && authorization.RequestHash = r.Hash
                       && recoveryFence = Some authorization.Fence && not recoverySuspended && authorization.Issuer = "fixture-approver"
                       && authorizationSigned authorization ->
            operations <- operations.Add(r.Id, { op with Stage = Decided NotApplied; Sealed = true })
            true
        | _ -> false)
    member _.DeliverDecision(r: Request) = lock gate (fun () ->
        match operations.TryFind r.Id with
        | Some op when op.Request = r && op.Stage = Decided Applied && not localBlocked && not restoreRequired && recoveryFence.IsNone && live.Contains r.Id && not (decisionDelivered.Contains r.Id) && not (runnerUncertain.Contains r.Id) ->
            decisionDelivered <- decisionDelivered.Add r.Id; true
        | _ -> false)
    member _.SendReceipt(r: Request) = lock gate (fun () ->
        match operations.TryFind r.Id with
        | Some op when op.Request = r && op.Stage = Decided Applied && not localBlocked && not restoreRequired && recoveryFence.IsNone && live.Contains r.Id && decisionDelivered.Contains r.Id && not (receiptSent.Contains r.Id) && not (runnerUncertain.Contains r.Id) ->
            receiptSent <- receiptSent.Add r.Id; true
        | _ -> false)
    member private _.AcknowledgeCore(r: Request, receipt: Receipt, stored: bool, responseLost: bool) = lock gate (fun () ->
        match operations.TryFind r.Id with
        | Some op when op.Request = r && op.Stage = Decided Applied && not localBlocked && not restoreRequired && recoveryFence.IsNone && live.Contains r.Id && decisionDelivered.Contains r.Id && receiptSent.Contains r.Id && not (runnerUncertain.Contains r.Id)
                       && receipt.OperationId = r.Id && receipt.ResponseHash = responseHash r && receipt.Issuer = "fixture-runner"
                       && receiptSigned receipt ->
            if not stored then
                runnerUncertain <- runnerUncertain.Add r.Id; false
            else
                operations <- operations.Add(r.Id, { op with Stage = Receipt Applied; Receipt = Some receipt })
                publishStorage ()
                if responseLost then runnerUncertain <- runnerUncertain.Add r.Id
                not responseLost
        | _ -> false)
    member this.Acknowledge(r: Request, receipt: Receipt, stored: bool) = this.AcknowledgeCore(r, receipt, stored, false)
    member this.AcknowledgeLostResponse(r: Request, receipt: Receipt) = this.AcknowledgeCore(r, receipt, true, true)
    member private _.CompleteCore(r: Request, evidence: Evidence, stored: bool, responseLost: bool) = lock gate (fun () ->
        match operations.TryFind r.Id with
        | Some op when op.Request = r && op.Stage = Receipt Applied && not localBlocked && not restoreRequired && recoveryFence.IsNone && live.Contains r.Id && not (runnerUncertain.Contains r.Id) && op.Receipt.IsSome ->
            let digest = receiptHash op.Receipt.Value
            if evidence.OperationId = r.Id && evidence.ReceiptHash = digest && evidence.Issuer = "fixture-observer"
               && evidenceSigned evidence then
                if not stored then
                    runnerUncertain <- runnerUncertain.Add r.Id; false
                else
                    operations <- operations.Add(r.Id, { op with Stage = Completed Applied; Evidence = Some evidence })
                    publishStorage ()
                    if responseLost then runnerUncertain <- runnerUncertain.Add r.Id
                    not responseLost
            else false
        | _ -> false)
    member this.Complete(r: Request, evidence: Evidence, stored: bool) = this.CompleteCore(r, evidence, stored, false)
    member this.CompleteLostResponse(r: Request, evidence: Evidence) = this.CompleteCore(r, evidence, true, true)
    member _.ConfirmFinalResponse(r: Request) = lock gate (fun () ->
        confirmationCount <- confirmationCount + 1
        match operations.TryFind r.Id with
        | Some op when op.Request = r && op.Stage = Completed Applied && not localBlocked && not restoreRequired && recoveryFence.IsNone && live.Contains r.Id && not (runnerUncertain.Contains r.Id) && not (confirmed.Contains r.Id) ->
            confirmed <- confirmed.Add r.Id
            true
        | _ -> false)
    interface MeasurementHost.FormalLock.IFixtureAnchorStore with
        member _.Read() = raise (NotSupportedException("fixture cannot provide a trusted anchor"))
        member this.Prepare(r) = this.Prepare(r)
        member this.Decide(r) = this.Decide(r)
        member this.DeliverDecision(r) = this.DeliverDecision(r)
        member this.SendReceipt(r) = this.SendReceipt(r)
        member this.Acknowledge(r, receipt, stored) = this.Acknowledge(r, receipt, stored)
        member this.Complete(r, evidence, stored) = this.Complete(r, evidence, stored)
        member this.ConfirmFinalResponse(r) = this.ConfirmFinalResponse(r)




