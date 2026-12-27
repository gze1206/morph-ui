module MeasurementHost.ObserverSigner

open System
open System.IO
open System.Text.Json
open System.Security.Cryptography
open MeasurementHost.AnchorRecord
open MeasurementHost.AnchorService
open MeasurementHost.ObserverDirectory
open MeasurementHost.KeyTrust

// This local signer uses injected test keys and a directory stand-in; it is not deployed authentication.
type SignedCheckpoint = { Record: Checkpoint; Signature: byte array }
type AppendReceipt = { OperationId: string; RecordHash: string; Generation: int64; Head: LogHead; ObserverKeyId: string; Signature: byte array }
let private decisionEnvelopeHash (record: Record) (signature: byte array) =
    Array.append (signingInput (encode record)) signature |> SHA256.HashData |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()
let private appendReceiptBytes (receipt: AppendReceipt) =
    canonical "observer-append-receipt" [ "operationId", Text receipt.OperationId; "recordHash", Text receipt.RecordHash; "generation", Number receipt.Generation; "sequence", Number receipt.Head.Sequence; "headHash", Text receipt.Head.Hash; "observerKeyId", Text receipt.ObserverKeyId ]
let verifyAppendReceipt (observerKey: ECDsa) (observerKeyId: string) (record: Record) (signature: byte array) (receipt: AppendReceipt) =
    try
        if isNull observerKey || isNull (box record) || isNull signature || signature.Length <> 64 || isNull (box receipt) || isNull (box receipt.Head) ||
           String.IsNullOrWhiteSpace observerKeyId || receipt.ObserverKeyId <> observerKeyId ||
           decode (encode record) <> Some record || record.Sequence <= 0L || receipt.OperationId <> record.OperationId || receipt.Generation <> record.ServiceGeneration || receipt.Head.Sequence <> record.Sequence ||
           isNull receipt.Head.Hash || receipt.Head.Hash.Length <> 64 ||
           not (receipt.Head.Hash |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) ||
           receipt.RecordHash <> decisionEnvelopeHash record signature then false
        else verifySignature observerKey (appendReceiptBytes receipt) receipt.Signature
    with _ -> false
// One read of the prepared chain: its head, every head on the way and each operation with the head that recorded it.
// Markers maps the prepared sequence of each host key rotation marker to the trust sequence and previous trust hash it names.
type internal PreparedView = { PreparedHead: LogHead; PreparedHeads: Map<int64, string>; Known: Map<string, PreparedRequest * LogHead>; Order: string list; Markers: Map<int64, int64 * string> }
type internal Event =
    | Generation of LogHead * int64 * bool
    | Registration of string * string
    | Decision of byte array * byte array
    | Revocation of byte array * byte array
    | Seal of string
    | Fence
    | ReceiptStored of byte array * byte array * byte array * byte array * byte array
    | Completed of byte array * byte array

type private Snapshot = { Head: LogHead; Anchor: AnchorState; Gate: ObserverGate.State; Registered: bool; LastRegistration: RegistrationEntry option; Generations: Map<int64, GenerationEntry>; Decisions: Map<int64, DecisionEntry>; Heads: Map<int64, string>; Revoked: Set<string>;
                         Receipts: Map<int64, ReceiptEntry>; Proofs: Map<string, StorageProof>; LastProof: string; Completions: Map<int64, CompletionEntry>; Completed: Set<string>;
                         DecidedAt: Map<string, int64>; SealedAt: Map<string, int64>; Prepared: PreparedView option; FencedAt: int64 option }

let internal encodeBody (previous: LogHead) (observerKeyId: string) event =
    use output = new MemoryStream()
    use writer = new Utf8JsonWriter(output)
    writer.WriteStartObject()
    writer.WriteNumber("version", 1)
    writer.WriteString("kind", "observer-entry")
    writer.WriteString("observerKeyId", observerKeyId)
    writer.WriteNumber("sequence", previous.Sequence + 1L)
    writer.WriteString("previousHash", previous.Hash)
    match event with
    | Generation (basedOn, number, fenced) ->
        writer.WriteString("event", if fenced then "restore-fence" else "generation")
        writer.WriteNumber("basedOnSequence", basedOn.Sequence)
        writer.WriteString("basedOnHash", basedOn.Hash)
        writer.WriteNumber("generation", number)
    | Registration (keyId, fingerprint) -> writer.WriteString("event", "test-service-key"); writer.WriteString("keyId", keyId); writer.WriteString("publicKeyHash", fingerprint)
    | Decision (record, signature) ->
        writer.WriteString("event", "decision")
        writer.WriteBase64String("record", ReadOnlySpan<byte>(record))
        writer.WriteBase64String("serviceSignature", ReadOnlySpan<byte>(signature))
    | Revocation (record, signature) ->
        writer.WriteString("event", "key-revocation")
        writer.WriteBase64String("record", ReadOnlySpan<byte>(record))
        writer.WriteBase64String("approvalSignature", ReadOnlySpan<byte>(signature))
    | Seal operation -> writer.WriteString("event", "seal"); writer.WriteString("operationId", operation)
    | Fence -> writer.WriteString("event", "fence")
    | ReceiptStored (receipt, runnerSignature, serviceSignature, proof, proofSignature) ->
        writer.WriteString("event", "receipt")
        writer.WriteBase64String("receipt", ReadOnlySpan<byte>(receipt))
        writer.WriteBase64String("runnerSignature", ReadOnlySpan<byte>(runnerSignature))
        writer.WriteBase64String("serviceSignature", ReadOnlySpan<byte>(serviceSignature))
        writer.WriteBase64String("proof", ReadOnlySpan<byte>(proof))
        writer.WriteBase64String("proofSignature", ReadOnlySpan<byte>(proofSignature))
    | Completed (record, signature) ->
        writer.WriteString("event", "completion")
        writer.WriteBase64String("record", ReadOnlySpan<byte>(record))
        writer.WriteBase64String("serviceSignature", ReadOnlySpan<byte>(signature))
    writer.WriteEndObject()
    writer.Flush()
    output.ToArray()

let private decodeBody (previous: LogHead) (observerKeyId: string) (bytes: byte array) =
    try
        use doc = JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
        let root = doc.RootElement
        if root.GetProperty("observerKeyId").GetString() <> observerKeyId || previous.Sequence = Int64.MaxValue || root.GetProperty("sequence").GetInt64() <> previous.Sequence + 1L || root.GetProperty("previousHash").GetString() <> previous.Hash then None else
        let event =
            match root.GetProperty("event").GetString() with
            | "generation" | "restore-fence" as kind ->
                let basedOn: LogHead = { Sequence = root.GetProperty("basedOnSequence").GetInt64(); Hash = root.GetProperty("basedOnHash").GetString() }
                Generation (basedOn, root.GetProperty("generation").GetInt64(), kind = "restore-fence")
            | "test-service-key" -> Registration (root.GetProperty("keyId").GetString(), root.GetProperty("publicKeyHash").GetString())
            | "decision" -> Decision (root.GetProperty("record").GetBytesFromBase64(), root.GetProperty("serviceSignature").GetBytesFromBase64())
            | "key-revocation" -> Revocation (root.GetProperty("record").GetBytesFromBase64(), root.GetProperty("approvalSignature").GetBytesFromBase64())
            | "seal" -> Seal (root.GetProperty("operationId").GetString())
            | "fence" -> Fence
            | "receipt" -> ReceiptStored (root.GetProperty("receipt").GetBytesFromBase64(), root.GetProperty("runnerSignature").GetBytesFromBase64(), root.GetProperty("serviceSignature").GetBytesFromBase64(), root.GetProperty("proof").GetBytesFromBase64(), root.GetProperty("proofSignature").GetBytesFromBase64())
            | "completion" -> Completed (root.GetProperty("record").GetBytesFromBase64(), root.GetProperty("serviceSignature").GetBytesFromBase64())
            | _ -> failwith "invalid event"
        if encodeBody previous observerKeyId event = bytes then Some event else None
    with _ -> None

let private hash (bytes: byte array) = SHA256.HashData bytes |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()

// Prepared records stay in their own observer-signed chain so executor writes do not move the decision log head.
// The decision log restart rule fences any head the service did not write, so it cannot copy executor entries.
// A host key rotation first writes a marker entry naming its trust sequence, so the audit can order prepared entries against it.
// Format v2 (unit 14) added the marker; v1 chains are not read.
type PreparedLog(store: DirectoryLog, hostId: string, installId: string, observerKey: ECDsa, observerKeyId: string, runnerKey: ECDsa, runnerKeyId: string) =
    let gate = obj()
    let hashOf (bytes: byte array) = SHA256.HashData bytes |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()
    let p256 (key: ECDsa) = not (isNull key) && key.ExportParameters(false).Curve.Oid.Value = "1.2.840.10045.3.1.7"
    let configured () =
        not (isNull (box store)) && p256 observerKey && p256 runnerKey &&
        not (String.IsNullOrWhiteSpace hostId || String.IsNullOrWhiteSpace installId || String.IsNullOrWhiteSpace observerKeyId || String.IsNullOrWhiteSpace runnerKeyId) &&
        observerKeyId <> runnerKeyId && observerKey.ExportSubjectPublicKeyInfo() <> runnerKey.ExportSubjectPublicKeyInfo()
    let genesis () : LogHead =
        let prefix = System.Text.Encoding.ASCII.GetBytes("morph-ui.gh-164.observer-prepared-genesis.v2\000")
        { Sequence = 0L; Hash = hashOf (Array.append prefix (canonical "prepared-chain" [ "hostId", Text hostId; "installId", Text installId ])) }
    let body (previous: LogHead) (record: byte array) (signature: byte array) =
        canonical "prepared-entry" [ "observerKeyId", Text observerKeyId; "sequence", Number (previous.Sequence + 1L); "previousHash", Text previous.Hash
                                     "record", Text (Convert.ToBase64String record); "runnerSignature", Text (Convert.ToBase64String signature) ]
    let markerBody (previous: LogHead) (trustSequence: int64) (trustPreviousHash: string) =
        canonical "prepared-rotation" [ "observerKeyId", Text observerKeyId; "sequence", Number (previous.Sequence + 1L); "previousHash", Text previous.Hash
                                        "trustSequence", Number trustSequence; "trustPreviousHash", Text trustPreviousHash ]
    let accepts (known: Map<string, PreparedRequest * LogHead>) (record: PreparedRequest) (signature: byte array) =
        not (isNull (box record)) && not (isNull signature) && record.HostId = hostId && record.InstallId = installId &&
        not (known.ContainsKey record.OperationId) &&
        verifyPreparedRequestForKey runnerKeyId runnerKey (encodePreparedRequest record) signature
    let read () =
        try
            if not (configured ()) then None else
            let mutable head = genesis ()
            let mutable heads = Map.ofList [ head.Sequence, head.Hash ]
            let mutable known: Map<string, PreparedRequest * LogHead> = Map.empty
            let mutable order: string list = []
            let mutable markers: Map<int64, int64 * string> = Map.empty
            let mutable valid = true
            let mutable ended = false
            while valid && not ended && head.Sequence < 1000000L do
                match store.Read(head.Sequence + 1L) with
                | Missing -> ended <- true
                | Corrupt -> valid <- false
                | Found wire ->
                    if wire.Length <= 64 || wire.Length > 1048576 then valid <- false else
                    let entry = wire[..wire.Length - 65]
                    if not (verifySignature observerKey entry wire[wire.Length - 64..]) then valid <- false else
                    use doc = JsonDocument.Parse(ReadOnlyMemory<byte>(entry))
                    let root = doc.RootElement
                    if root.GetProperty("kind").GetString() = "prepared-rotation" then
                        let trustSequence = root.GetProperty("trustSequence").GetInt64()
                        let trustPreviousHash = root.GetProperty("trustPreviousHash").GetString()
                        if markerBody head trustSequence trustPreviousHash = entry && trustSequence > 0L then
                            head <- { Sequence = head.Sequence + 1L; Hash = hashOf wire }
                            heads <- heads.Add(head.Sequence, head.Hash)
                            markers <- markers.Add(head.Sequence, (trustSequence, trustPreviousHash))
                        else valid <- false
                    else
                    let record = root.GetProperty("record").GetString() |> Convert.FromBase64String
                    let signature = root.GetProperty("runnerSignature").GetString() |> Convert.FromBase64String
                    match decodePreparedRequest record with
                    | Some prepared when body head record signature = entry && accepts known prepared signature ->
                        head <- { Sequence = head.Sequence + 1L; Hash = hashOf wire }
                        heads <- heads.Add(head.Sequence, head.Hash)
                        known <- known.Add(prepared.OperationId, (prepared, head))
                        order <- prepared.OperationId :: order
                    | _ -> valid <- false
            if valid && ended then Some { PreparedHead = head; PreparedHeads = heads; Known = known; Order = List.rev order; Markers = markers } else None
        with _ -> None
    member _.Prepare(record: PreparedRequest, signature: byte array) : LogHead option = lock gate (fun () ->
        try
            match read () with
            | Some { PreparedHead = head; Known = known } when not (isNull (box record)) && head.Sequence < Int64.MaxValue ->
                match known.TryFind record.OperationId with
                | Some(existing, at) -> if existing = record then Some at else None
                | None when accepts known record signature ->
                    let bytes = encodePreparedRequest record
                    let entry = body head bytes (Array.copy signature)
                    let wire = Array.append entry (sign observerKey entry)
                    if not (store.TryCreate(head.Sequence + 1L, wire)) then None
                    else
                        match read () with
                        | Some view ->
                            match view.Known.TryFind record.OperationId with
                            | Some(confirmed, at) when confirmed = record && at.Sequence = head.Sequence + 1L && at.Hash = hashOf wire -> Some at
                            | _ -> None
                        | None -> None
                | None -> None
            | _ -> None
        with _ -> None)
    /// Writes a host key rotation marker right after `expected`, naming the trust entry the rotation will write.
    /// It fails when the chain head moved, so no prepared entry falls between the rotation check and the marker.
    member internal _.Mark(expected: LogHead, trustSequence: int64, trustPreviousHash: string) : LogHead option = lock gate (fun () ->
        try
            match read () with
            | Some view when not (isNull (box expected)) && view.PreparedHead = expected && trustSequence > 0L && not (isNull trustPreviousHash) ->
                let entry = markerBody expected trustSequence trustPreviousHash
                let wire = Array.append entry (sign observerKey entry)
                if not (store.TryCreate(expected.Sequence + 1L, wire)) then None
                else
                    match read () with
                    | Some confirmed when confirmed.Markers.TryFind (expected.Sequence + 1L) = Some (trustSequence, trustPreviousHash) &&
                                          confirmed.PreparedHeads.TryFind (expected.Sequence + 1L) = Some (hashOf wire) ->
                        Some { Sequence = expected.Sequence + 1L; Hash = hashOf wire }
                    | _ -> None
            | _ -> None
        with _ -> None)
    member _.Find(operationId: string) : PreparedRequest option = lock gate (fun () ->
        read () |> Option.bind (fun view -> view.Known.TryFind operationId |> Option.map fst))
    // Operations in prepared order; None means the chain could not be read.
    member _.ForProcess(runnerProcess: string) : string list option = lock gate (fun () ->
        if String.IsNullOrWhiteSpace runnerProcess then None else
        read () |> Option.map (fun view -> view.Order |> List.filter (fun id -> (fst view.Known[id]).RunnerProcess = runnerProcess)))
    member _.Head() : LogHead option = lock gate (fun () -> read () |> Option.map (fun view -> view.PreparedHead))
    // The signer reads the chain once per log read so every check sees the same prepared state.
    member internal _.View() : PreparedView option = lock gate (fun () -> read ())
    member _.VerifyReceipt(bytes: byte array, signature: byte array) : CasReceipt option =
        try
            if not (configured ()) || isNull signature then None else
            match decodeCasReceipt bytes with
            | Some receipt when receipt.HostId = hostId && verifyCasReceiptForKey runnerKeyId runnerKey bytes signature -> Some receipt
            | _ -> None
        with _ -> None
    member _.RunnerKey = runnerKey
    member _.RunnerKeyId = runnerKeyId

/// Unit 13: one read of every observer chain for the offline audit. Building it writes nothing.
/// PreparedOrder lists each prepared operation with the prepared chain sequence that recorded it.
/// PreparedMarkers maps each rotation marker's prepared sequence to the trust sequence and previous trust hash it names.
/// ResolutionsAt lists, per resolution entry, the trust sequence it was checked at and the operations it resolved.
type AuditView = {
    Head: LogHead; Heads: Map<int64, string>; Anchor: AnchorState; FencedAt: int64 option
    PreparedHead: LogHead; PreparedHeads: Map<int64, string>; PreparedOrder: (string * int64) list; PreparedMarkers: Map<int64, int64 * string>
    ResolutionHead: LogHead; ResolutionHeads: Map<int64, string>; ResolutionsAt: (int64 * string list) list
    Ledger: Ledger; TrustSteps: TrustStep list
    /// Unit 14: every decision record of the log in sequence order, for the audit's first CAS check.
    Decisions: Record list }

type Signer(store: DirectoryLog, initial: AnchorState, observerKey: ECDsa, observerKeyId: string, serviceKey: ECDsa, serviceKeyId: string, ?afterCreate: unit -> unit, ?revocationKey: ECDsa, ?revocationKeyId: string, ?revocableKeys: Set<string>, ?prepared: PreparedLog, ?trust: TrustChain, ?chainCheckpoints: IChainCheckpointStore, ?resolutions: DirectoryLog, ?beforeResolution: unit -> unit) =
    let afterCreate = defaultArg afterCreate ignore
    let revocationKey = defaultArg revocationKey null
    let revocationKeyId = defaultArg revocationKeyId ""
    let revocableKeys = defaultArg revocableKeys Set.empty
    let prepared = defaultArg prepared Unchecked.defaultof<PreparedLog>
    let trust = defaultArg trust Unchecked.defaultof<TrustChain>
    let chainCheckpoints = defaultArg chainCheckpoints Unchecked.defaultof<IChainCheckpointStore>
    let beforeResolution = defaultArg beforeResolution ignore
    let resolutions = defaultArg resolutions Unchecked.defaultof<DirectoryLog>
    let gate = obj()
    // Writes hold the decision log directory lock, so two signer instances over the same directories cannot interleave
    // a check of one chain with a write to another. Reads take only the in-process gate.
    let exclusive (refused: 'a) (action: unit -> 'a) : 'a = lock gate (fun () -> if isNull (box store) then refused else store.Exclusive(action, refused))
    let fingerprint () = serviceKey.ExportSubjectPublicKeyInfo() |> hash
    let p256 (key: ECDsa) = key.ExportParameters(false).Curve.Oid.Value = "1.2.840.10045.3.1.7"
    let revocationAuthorityValid () =
        not (isNull revocationKey) && not (String.IsNullOrWhiteSpace revocationKeyId) && not revocableKeys.IsEmpty &&
        not (revocableKeys.Contains revocationKeyId || revocableKeys.Contains observerKeyId) &&
        revocationKeyId <> observerKeyId && revocationKeyId <> serviceKeyId && p256 revocationKey &&
        revocationKey.ExportSubjectPublicKeyInfo() <> observerKey.ExportSubjectPublicKeyInfo() &&
        revocationKey.ExportSubjectPublicKeyInfo() <> serviceKey.ExportSubjectPublicKeyInfo()
    // The completion path needs the prepared chain; without it every receipt is refused.
    let completionReady () =
        not (isNull (box prepared)) && p256 prepared.RunnerKey && prepared.RunnerKeyId <> observerKeyId && prepared.RunnerKeyId <> serviceKeyId &&
        prepared.RunnerKey.ExportSubjectPublicKeyInfo() <> observerKey.ExportSubjectPublicKeyInfo() &&
        prepared.RunnerKey.ExportSubjectPublicKeyInfo() <> serviceKey.ExportSubjectPublicKeyInfo()
    // Unit 12: a resolution needs an approver key that is valid in the trust chain and a waited restore plan approval
    // for the resolution bytes, and the resolution chain needs its retained checkpoint.
    // The injected trust chain must describe this host, installation and observer and share the chain checkpoint store.
    let restoreReady () =
        completionReady () && not (isNull (box trust)) && not (isNull (box chainCheckpoints)) &&
        trust.HostId = initial.HostId && trust.InstallId = initial.InstallId && trust.ObserverKeyId = observerKeyId &&
        trust.ObserverPublicKey = publicKeyHex observerKey && obj.ReferenceEquals(trust.Checkpoints, chainCheckpoints)
    // Section 6 role separation: the trust chain does not hold the service and executor keys, so an approver key is
    // checked against them, and against the observer key, wherever this signer accepts it.
    let signerKeys () = [ publicKeyHex serviceKey; publicKeyHex prepared.RunnerKey; publicKeyHex observerKey ]
    let separated (ledger: Ledger) (keyId: string) =
        match ledger.Keys.TryFind keyId with
        | Some key -> not (List.contains key.PublicKey (signerKeys ()))
        | None -> false
    let decisionFor (snapshot: Snapshot) operationId =
        snapshot.Decisions |> Map.toSeq |> Seq.map snd |> Seq.tryFind (fun entry -> entry.Record.OperationId = operationId)
    // The proof the observer must issue for this receipt at the current head, if the receipt is acceptable.
    // The service signs each submission, so an executor holding only its own key cannot obtain a proof.
    let receiptProof (snapshot: Snapshot) (bytes: byte array) (signature: byte array) (submission: byte array) =
        if not (completionReady ()) || snapshot.Gate.Fenced || not snapshot.Registered || snapshot.Head.Sequence = Int64.MaxValue then None else
        match prepared.VerifyReceipt(bytes, signature), snapshot.Prepared with
        | Some receipt, Some view when snapshot.Gate.Generation = Some receipt.ServiceGeneration && receipt.HostId = initial.HostId &&
                                       not (snapshot.Proofs.ContainsKey receipt.OperationId) &&
                                       verifySignature serviceKey (encodeReceiptSubmission initial.HostId receipt.OperationId (receiptEnvelopeHash bytes signature) receipt.ServiceGeneration serviceKeyId) submission ->
            match view.Known.TryFind receipt.OperationId |> Option.map fst, decisionFor snapshot receipt.OperationId with
            | Some request, Some decision when request.RunnerProcess = receipt.RunnerProcess &&
                                               decision.Head.Sequence = receipt.DecisionSequence && decision.Head.Hash = receipt.DecisionHash &&
                                               decision.Record.Decision = receipt.Decision && decision.Record.ServiceGeneration = receipt.ServiceGeneration ->
                // The decision itself was accepted only with this prepared record's request hash.
                Some { HostId = receipt.HostId; OperationId = receipt.OperationId; ReceiptHash = receiptEnvelopeHash bytes signature; Sequence = snapshot.Head.Sequence + 1L
                       PreviousHash = snapshot.Head.Hash; DecisionSequence = decision.Head.Sequence; PreviousProofHash = snapshot.LastProof
                       ServiceGeneration = receipt.ServiceGeneration; KeyId = observerKeyId }
            | _ -> None
        | _ -> None
    let completionAccepted (snapshot: Snapshot) (record: Completion) (signature: byte array) =
        not (isNull (box record)) && not (isNull signature) && snapshot.Registered && not snapshot.Gate.Fenced &&
        snapshot.Gate.Generation = Some record.ServiceGeneration && record.HostId = initial.HostId &&
        snapshot.Head.Sequence < Int64.MaxValue && record.Sequence = snapshot.Head.Sequence + 1L && record.PreviousHash = snapshot.Head.Hash &&
        not (snapshot.Completed.Contains record.OperationId) &&
        (match snapshot.Proofs.TryFind record.OperationId with
         | Some proof -> proof.ServiceGeneration = record.ServiceGeneration && storageProofHash proof = record.ProofHash
         | None -> false) &&
        verifyCompletionForKey serviceKeyId serviceKey (encodeCompletion record) signature
    // With a prepared chain, a decision needs the prepared record of its operation with the same request hash.
    let preparedFor (view: PreparedView option) (record: Record) =
        match view with
        | None -> isNull (box prepared)
        | Some view ->
            match view.Known.TryFind record.OperationId with
            | Some(request, _) -> request.RequestHash = casRequestHash record.HostId record.InstallId record.OperationId record.Expected record.Requested
            | None -> false
    let settled (snapshot: Snapshot) operationId (at: int64) =
        (snapshot.DecidedAt.TryFind operationId |> Option.exists (fun sequence -> sequence <= at)) ||
        (snapshot.SealedAt.TryFind operationId |> Option.exists (fun sequence -> sequence <= at))
    // A resolution names exactly the unresolved operations of one executor process within the prepared prefix it cites,
    // and each of them was decided or sealed within the decision log prefix it cites. Replay checks only these prefixes.
    // The trust head is the trust chain position the resolution was checked at; key validity and the plan approval are judged there.
    // `observedAt` is the observer time of the resolution entry; the plan must be approved before it and expire after it.
    // A lost or leaked recovery root fences every host for good, so no resolution reads or is written after it.
    // `writing` adds the suspect range: a plan approval that a later compromise made suspect is no basis for a new resolution,
    // while a resolution already written on it stays readable. Every condition is judged on the same plan.
    let resolutionAccepted (writing: bool) (snapshot: Snapshot) (ledger: Ledger option) (trustHead: LogHead) (observedAt: int64) (chain: LogHead) (resolved: Set<string>) (record: ProcessResolution) (signature: byte array) =
        restoreReady () && not (isNull (box record)) && not (isNull signature) && record.HostId = initial.HostId &&
        chain.Sequence < Int64.MaxValue && record.Sequence = chain.Sequence + 1L && record.PreviousHash = chain.Hash &&
        snapshot.Heads.TryFind record.LogSequence = Some record.LogHash &&
        (match snapshot.Prepared with
         | Some view when view.PreparedHeads.TryFind record.PreparedSequence = Some record.PreparedHash ->
            let unresolved =
                view.Order
                |> List.filter (fun id -> let request, at = view.Known[id] in request.RunnerProcess = record.RunnerProcess && at.Sequence <= record.PreparedSequence)
                |> List.filter (fun id -> not (resolved.Contains id)) |> Set.ofList
            // The record's operation ids are non-empty and strictly ordered, so set equality is exact.
            Set.ofList record.ResolvedOperationIds = unresolved &&
            unresolved |> Set.forall (fun id -> settled snapshot id record.LogSequence)
         | _ -> false) &&
        (match ledger with
         | Some ledger when not ledger.Permanent && ledger.Heads.TryFind trustHead.Sequence = Some trustHead.Hash ->
            separated ledger record.KeyId &&
            verifyTrustedThrough ledger record.KeyId "approver" trustHead.Sequence (encodeProcessResolution record) signature &&
            (restorePlansFor ledger (resolutionHash record) trustHead.Sequence
             |> Seq.exists (fun plan -> plan.Evidence.OperationIds = record.ResolvedOperationIds && separated ledger plan.Approval.KeyId &&
                                        plan.ObservedAt <= observedAt && observedAt < plan.Evidence.ExpiresAt &&
                                        (not writing || not (suspect ledger plan.Approval.KeyId plan.Sequence))))
         | _ -> false)
    let genesis () : LogHead =
        let prefix = System.Text.Encoding.ASCII.GetBytes("morph-ui.gh-164.observer-genesis.v1\000")
        { Sequence = 0L; Hash = hash (Array.append prefix (encodeAnchorState initial)) }
    let read () =
        try
            if isNull (box store) || isNull observerKey || isNull serviceKey || String.IsNullOrWhiteSpace observerKeyId || String.IsNullOrWhiteSpace serviceKeyId || not (p256 observerKey && p256 serviceKey) ||
               (encodeAnchorState initial |> decodeAnchorState) <> Some initial then None else
            let view = if isNull (box prepared) then None else (match prepared.View() with Some view -> Some view | None -> failwith "prepared chain unreadable")
            let mutable snapshot = { Head = genesis (); Anchor = initial; Gate = ObserverGate.initial; Registered = false; LastRegistration = None; Generations = Map.empty; Decisions = Map.empty; Heads = Map.ofList [0L, (genesis ()).Hash]; Revoked = Set.empty;
                                Receipts = Map.empty; Proofs = Map.empty; LastProof = noPreviousProof; Completions = Map.empty; Completed = Set.empty;
                                DecidedAt = Map.empty; SealedAt = Map.empty; Prepared = view; FencedAt = None }
            let mutable valid = true
            let mutable ended = false
            while valid && not ended && snapshot.Head.Sequence < 1000000L do
                match store.Read(snapshot.Head.Sequence + 1L) with
                | Missing -> ended <- true
                | Corrupt -> valid <- false
                | Found wire ->
                    if wire.Length <= 64 || wire.Length > 1048576 then valid <- false else
                    let body = wire[..wire.Length - 65]
                    let signature = wire[wire.Length - 64..]
                    if not (verifySignature observerKey body signature) then valid <- false else
                    match decodeBody snapshot.Head observerKeyId body with
                    | None -> valid <- false
                    | Some event ->
                        let newHead: LogHead = { Sequence = snapshot.Head.Sequence + 1L; Hash = hash wire }
                        match event with
                        | Generation (basedOn, generation, fenced) ->
                            match ObserverGate.generation snapshot.Head basedOn generation snapshot.Gate with
                            | Some (next, expectedFence) when fenced = expectedFence ->
                                let entry = { BasedOn = basedOn; Previous = snapshot.Head; Head = newHead; Generation = generation; Fenced = fenced }
                                snapshot <- { snapshot with Head = newHead; Gate = next; Registered = false; LastRegistration = None; Generations = snapshot.Generations.Add(newHead.Sequence, entry)
                                                            FencedAt = (if fenced then Some newHead.Sequence else snapshot.FencedAt) }
                            | _ -> valid <- false
                        | Registration (keyId, publicKeyHash) ->
                            if snapshot.Gate.Fenced || snapshot.Gate.Generation.IsNone || snapshot.Registered || keyId <> serviceKeyId || publicKeyHash <> fingerprint () then valid <- false
                            else snapshot <- { snapshot with Head = newHead; Registered = true; LastRegistration = Some { Previous = snapshot.Head; Head = newHead; Generation = snapshot.Gate.Generation.Value; KeyId = keyId } }
                        | Revocation (bytes, signature) ->
                            match decodeKeyRevocation bytes with
                            | Some record when revocationAuthorityValid () && record.Sequence = newHead.Sequence && record.PreviousHash = snapshot.Head.Hash &&
                                               revocableKeys.Contains record.RevokedKeyId && not (snapshot.Revoked.Contains record.RevokedKeyId) &&
                                               verifyKeyRevocationForKey revocationKeyId revocationKey bytes signature ->
                                snapshot <- { snapshot with Head = newHead; Revoked = snapshot.Revoked.Add record.RevokedKeyId; LastRegistration = None }
                            | _ -> valid <- false
                        | Seal operation ->
                            match ObserverGate.seal operation snapshot.Gate with
                            | Some next -> snapshot <- { snapshot with Head = newHead; Gate = next; LastRegistration = None; SealedAt = snapshot.SealedAt.Add(operation, newHead.Sequence) }
                            | None -> valid <- false
                        | ReceiptStored (receipt, runnerSignature, serviceSignature, proofBytes, proofSignature) ->
                            match receiptProof snapshot receipt runnerSignature serviceSignature, decodeStorageProof proofBytes with
                            | Some expected, Some proof when proof = expected && encodeStorageProof expected = proofBytes &&
                                                             verifyStorageProofForKey observerKeyId observerKey proofBytes proofSignature ->
                                let entry = { Previous = snapshot.Head; Head = newHead; Receipt = receipt; ReceiptSignature = runnerSignature; Proof = proof; ProofSignature = proofSignature; ServiceSignature = serviceSignature }
                                snapshot <- { snapshot with Head = newHead; LastRegistration = None; Receipts = snapshot.Receipts.Add(newHead.Sequence, entry)
                                                            Proofs = snapshot.Proofs.Add(proof.OperationId, proof); LastProof = storageProofHash proof }
                            | _ -> valid <- false
                        | Completed (bytes, signature) ->
                            match decodeCompletion bytes with
                            | Some record when completionAccepted snapshot record signature ->
                                let entry = { Previous = snapshot.Head; Head = newHead; Completion = record; CompletionSignature = signature }
                                snapshot <- { snapshot with Head = newHead; LastRegistration = None; Completions = snapshot.Completions.Add(newHead.Sequence, entry); Completed = snapshot.Completed.Add record.OperationId }
                            | _ -> valid <- false
                        | Fence ->
                            if snapshot.Gate.Fenced then valid <- false
                            else snapshot <- { snapshot with Head = newHead; Gate = ObserverGate.fence snapshot.Gate; LastRegistration = None; FencedAt = Some newHead.Sequence }
                        | Decision (bytes, serviceSignature) ->
                            match decode bytes with
                            | Some record when snapshot.Registered && ObserverGate.canDecide record.ServiceGeneration record.OperationId snapshot.Gate && preparedFor snapshot.Prepared record ->
                                let head: LogHead = { Sequence = record.Sequence; Hash = ObserverReplay.decisionHash record serviceSignature }
                                let entry: DecisionEntry = { Previous = snapshot.Head; Head = head; Record = record; Signature = serviceSignature }
                                let previous: ObserverReplay.Replay = { Head = snapshot.Head; State = snapshot.Anchor; Operations = snapshot.Gate.Decided }
                                match ObserverReplay.replayFrom previous record.ServiceGeneration serviceKeyId serviceKey [entry], ObserverGate.decide record.ServiceGeneration record.OperationId snapshot.Gate with
                                | Some replayed, Some next ->
                                    let logged = { entry with Head = newHead }
                                    snapshot <- { snapshot with Head = newHead; Anchor = replayed.State; Gate = next; LastRegistration = None; Decisions = snapshot.Decisions.Add(newHead.Sequence, logged);
                                                                DecidedAt = snapshot.DecidedAt.Add(record.OperationId, newHead.Sequence) }
                                | _ -> valid <- false
                            | _ -> valid <- false
                        if valid then snapshot <- { snapshot with Heads = snapshot.Heads.Add(newHead.Sequence, newHead.Hash) }
            if valid && ended then Some snapshot else None
        with _ -> None
    let append (snapshot: Snapshot) event =
        try
            if snapshot.Head.Sequence = Int64.MaxValue then None else
            let body = encodeBody snapshot.Head observerKeyId event
            let wire = Array.append body (sign observerKey body)
            let sequence = snapshot.Head.Sequence + 1L
            if not (store.TryCreate(sequence, wire)) then None
            else
                afterCreate ()
                match store.Read sequence with
                | Found confirmed when confirmed = wire ->
                    match read () with
                    | Some after when after.Head.Sequence = sequence && after.Head.Hash = hash wire -> Some after
                    | _ -> None
                | _ -> None
        with _ -> None
    // Resolution records stay in a third observer-signed chain, so a resolution never moves the decision log head.
    let resolutionGenesis () : LogHead =
        // Format v2 (unit 13) records serverAt in every entry; v1 chains are not read.
        let prefix = System.Text.Encoding.ASCII.GetBytes("morph-ui.gh-164.observer-resolution-genesis.v2\000")
        { Sequence = 0L; Hash = hash (Array.append prefix (canonical "resolution-chain" [ "hostId", Text initial.HostId; "installId", Text initial.InstallId ])) }
    let resolutionBody (previous: LogHead) (trustHead: LogHead) (observedAt: int64) (serverAt: int64) (record: byte array) (signature: byte array) =
        canonical "resolution-entry" [ "observerKeyId", Text observerKeyId; "sequence", Number (previous.Sequence + 1L); "previousHash", Text previous.Hash
                                       "trustSequence", Number trustHead.Sequence; "trustHash", Text trustHead.Hash; "observedAt", Number observedAt; "serverAt", Number serverAt
                                       "record", Text (Convert.ToBase64String record); "approvalSignature", Text (Convert.ToBase64String signature) ]
    // The chain head, the resolved operations, the retained checkpoint, the trust ledger and the written records by hash with
    // their operation ids; None when the chain is missing, any entry fails its checks or, with `retained`, the chain does
    // not contain the retained checkpoint.
    // Also returns every chain head and, per entry, the trust sequence it was checked at and the operations it resolved.
    let readResolutionChain (snapshot: Snapshot) (retained: bool) : (LogHead * Set<string> * SignedChainCheckpoint option * Ledger option * Map<string, string list> * (Map<int64, string> * (int64 * string list) list)) option =
        try
            if isNull (box resolutions) then None else
            let containsLog (head: LogHead) = not (isNull (box head)) && snapshot.Heads.TryFind head.Sequence = Some head.Hash
            let ledger = if restoreReady () then (match trust.Read(containsLog) with Some ledger -> Some ledger | None -> failwith "trust chain unreadable") else None
            let mutable chain = resolutionGenesis ()
            let mutable heads = Map.ofList [ chain.Sequence, chain.Hash ]
            let mutable resolved: Set<string> = Set.empty
            let mutable records: Map<string, string list> = Map.empty
            let mutable cited: (int64 * string list) list = []
            let mutable checkedAt: (int64 * string list) list = []
            let mutable valid = true
            let mutable ended = false
            while valid && not ended && chain.Sequence < 1000000L do
                match resolutions.Read(chain.Sequence + 1L) with
                | Missing -> ended <- true
                | Corrupt -> valid <- false
                | Found wire ->
                    if wire.Length <= 64 || wire.Length > 1048576 then valid <- false else
                    let entry = wire[..wire.Length - 65]
                    if not (verifySignature observerKey entry wire[wire.Length - 64..]) then valid <- false else
                    use doc = JsonDocument.Parse(ReadOnlyMemory<byte>(entry))
                    let root = doc.RootElement
                    let bytes = root.GetProperty("record").GetString() |> Convert.FromBase64String
                    let signature = root.GetProperty("approvalSignature").GetString() |> Convert.FromBase64String
                    let trustHead: LogHead = { Sequence = root.GetProperty("trustSequence").GetInt64(); Hash = root.GetProperty("trustHash").GetString() }
                    let observedAt = root.GetProperty("observedAt").GetInt64()
                    let serverAt = root.GetProperty("serverAt").GetInt64()
                    match decodeProcessResolution bytes with
                    | Some record when resolutionBody chain trustHead observedAt serverAt bytes signature = entry && withinSkew observedAt serverAt &&
                                       resolutionAccepted false snapshot ledger trustHead observedAt chain resolved record signature ->
                        records <- records.Add(resolutionHash record, record.ResolvedOperationIds)
                        chain <- { Sequence = chain.Sequence + 1L; Hash = hash wire }
                        heads <- heads.Add(chain.Sequence, chain.Hash)
                        resolved <- Set.union resolved (Set.ofList record.ResolvedOperationIds)
                        cited <- (record.LogSequence, record.ResolvedOperationIds) :: cited
                        checkedAt <- (trustHead.Sequence, record.ResolvedOperationIds) :: checkedAt
                    | _ -> valid <- false
            // No receipt or completion entry after the cited decision log head may name a resolved operation.
            let later (sequence: int64) (operationId: string) =
                cited |> List.exists (fun (at, ids) -> sequence > at && List.contains operationId ids)
            let clean =
                snapshot.Receipts |> Map.forall (fun sequence entry -> not (later sequence entry.Proof.OperationId)) &&
                snapshot.Completions |> Map.forall (fun sequence entry -> not (later sequence entry.Completion.OperationId))
            if valid && ended && clean then
                // Truncating the resolution chain would silently undo resolutions, so a read needs the retained checkpoint.
                if retained && not (isNull (box chainCheckpoints)) then
                    protectedBy chainCheckpoints observerKey observerKeyId "resolution" heads |> Option.map (fun saved -> chain, resolved, saved, ledger, records, (heads, List.rev checkedAt))
                else Some(chain, resolved, None, ledger, records, (heads, List.rev checkedAt))
            else None
        with _ -> None
    let readResolutions (snapshot: Snapshot) (retained: bool) =
        readResolutionChain snapshot retained |> Option.map (fun (chain, resolved, saved, ledger, records, _) -> chain, resolved, saved, ledger, records)
    // Receipts, completions and resolutions read the decision log and the resolution chain together.
    let stateWith retained = read () |> Option.bind (fun snapshot -> readResolutions snapshot retained |> Option.map (fun (chain, resolved, saved, ledger, records) -> snapshot, chain, resolved, saved, ledger, records))
    let state () = stateWith true
    let containsOf (snapshot: Snapshot) (head: LogHead) = not (isNull (box head)) && snapshot.Heads.TryFind head.Sequence = Some head.Hash
    // Section 5: an open revocation fence or a lost recovery root fences every host, so no new decision is accepted.
    // A signer without a trust chain keeps the decision path of units 7 to 11.
    let admitted (snapshot: Snapshot) = isNull (box trust) || (restoreReady () && trust.Read(containsOf snapshot) |> Option.exists admits)
    // Unit 14: the virgin anchor value names this host and install. The first CAS from it needs the proof consumption of its
    // runner token in the trust chain and must move to the active value of the two genesis records of this install.
    let virgin = initial.Sequence = 0L && initial.Hash = virginAnchorHash initial.HostId initial.InstallId
    let genesisHash kind = MeasurementHost.CleanupBarrier.recordHash { Sequence = 0L; PreviousHash = ""; Event = MeasurementHost.CleanupBarrier.Genesis(kind, initial.HostId, initial.InstallId) }
    let activeGenesis (next: AnchorState) =
        bindsHostChainHeads next initial.HostId initial.InstallId 0L (genesisHash MeasurementHost.CleanupBarrier.Registry) 0L (genesisHash MeasurementHost.CleanupBarrier.Barrier)
    let decodeStateText (value: string) = try decodeAnchorState (Convert.FromBase64String value) with _ -> None
    let bootstrapAllowed (snapshot: Snapshot) (record: Record) =
        match decodeStateText record.Expected with
        | Some expected when expected.Sequence = 0L && expected.Hash = virginAnchorHash expected.HostId expected.InstallId ->
            virgin && restoreReady () &&
            (match trust.Read(containsOf snapshot), decodeStateText record.Requested with
             | Some ledger, Some next ->
                ledger.Consumption |> Option.exists (fun c -> c.RunnerToken = record.OperationId) && ledger.BootstrapCompleted.IsNone && activeGenesis next
             | _ -> false)
        | _ -> true
    // Reservation and consumption are accepted only while the decision log still holds the virgin anchor value.
    let stillVirgin (snapshot: Snapshot) = virgin && snapshot.Anchor = initial && snapshot.Gate.Decided.IsEmpty
    // Section 5: a measurement host key is rotated only with no unresolved work and no restore fence. Other trust entries pass.
    // A measurement host key rotation cites the decision log head it was checked at and a prepared chain marker written
    // right after the checked prepared head, for the audit. None refuses the write; Some None is not a rotation.
    let rotationHeads (snapshot: Snapshot) (event: TrustEvent) : RotationHeads option option =
        match trust.Read(containsOf snapshot), snapshot.Prepared with
        | Some ledger, Some view when rotatesHostKey ledger event ->
            prepared.Mark(view.PreparedHead, ledger.Head.Sequence + 1L, ledger.Head.Hash) |> Option.map (fun marker -> Some { Log = snapshot.Head; Prepared = marker })
        | Some ledger, _ when rotatesHostKey ledger event -> None
        | _ -> Some None
    let rotationAllowed (snapshot: Snapshot) (event: TrustEvent) =
        match trust.Read(containsOf snapshot) with
        | Some ledger when rotatesHostKey ledger event ->
            not snapshot.Gate.Fenced && ledger.OpenFences.IsEmpty &&
            (match readResolutions snapshot true, snapshot.Prepared with
             | Some (_, resolved, _, _, _), Some view -> view.Order |> List.forall resolved.Contains
             | _ -> false)
        | Some _ -> true
        | None -> false
    member _.Revoke(record: KeyRevocation, signature: byte array) = exclusive false (fun () ->
        try
            match read () with
            | Some before when not (isNull (box record)) && not (isNull signature) && revocationAuthorityValid () &&
                               before.Head.Sequence < Int64.MaxValue && record.Sequence = before.Head.Sequence + 1L &&
                               record.PreviousHash = before.Head.Hash && revocableKeys.Contains record.RevokedKeyId &&
                               not (before.Revoked.Contains record.RevokedKeyId) ->
                let bytes = encodeKeyRevocation record
                if decodeKeyRevocation bytes <> Some record || not (verifyKeyRevocationForKey revocationKeyId revocationKey bytes signature) then false
                else (append before (Revocation (bytes, Array.copy signature))).IsSome
            | _ -> false
        with _ -> false)
    member _.RevocationState(keyIds: string list) : (LogHead * bool) option = lock gate (fun () ->
        try
            if not (revocationAuthorityValid ()) || isNull (box keyIds) || keyIds.IsEmpty ||
               (keyIds |> List.exists (fun id -> String.IsNullOrWhiteSpace id || not (revocableKeys.Contains id))) then None
            else read () |> Option.map (fun snapshot -> snapshot.Head, (keyIds |> List.forall (fun id -> not (snapshot.Revoked.Contains id))))
        with _ -> None)
    member _.GenerationHead(generation: int64) : LogHead option = lock gate (fun () ->
        read () |> Option.bind (fun state -> if state.Registered && not state.Gate.Fenced && state.Gate.Generation = Some generation then Some state.Head else None))
    member _.GenerationDecision(sequence: int64, generation: int64) : (LogHead * DecisionEntry) option = lock gate (fun () ->
        read () |> Option.bind (fun state ->
            if state.Registered && not state.Gate.Fenced && state.Gate.Generation = Some generation then
                state.Decisions.TryFind sequence |> Option.map (fun entry -> state.Head, entry)
            else None))
    // None means the lookup failed; an absent decision is reported only for a sequence in the current log.
    member _.GenerationDecisionAt(sequence: int64, generation: int64) : (LogHead * DecisionLookup) option = lock gate (fun () ->
        read () |> Option.bind (fun state ->
            if state.Registered && not state.Gate.Fenced && state.Gate.Generation = Some generation then
                match state.Decisions.TryFind sequence with
                | Some entry -> Some(state.Head, DecisionFound entry)
                | None when state.Heads.ContainsKey sequence -> Some(state.Head, DecisionAbsent)
                | None -> None
            else None))
    member _.ReadGeneration(sequence: int64) = lock gate (fun () -> read () |> Option.bind (fun state -> state.Generations.TryFind sequence))
    member _.ReadDecision(sequence: int64) = lock gate (fun () -> read () |> Option.bind (fun state -> state.Decisions.TryFind sequence))
    member _.ContainsHead(head: LogHead) = lock gate (fun () ->
        if isNull (box head) then false else
        read () |> Option.exists (fun state -> state.Heads.TryFind(head.Sequence) = Some head.Hash))
    member _.Head() : LogHead option = lock gate (fun () -> read () |> Option.map (fun s -> s.Head))
    /// The head and whether the same read of the log contains every given head (remaining list item 17: one snapshot, so
    /// no entry can be lost between the head and the containment checks). A read records every entry head up to its head,
    /// so the head itself is always contained and no contained head is past it.
    member internal _.HeadContaining(heads: LogHead list) : (LogHead * bool) option = lock gate (fun () ->
        read () |> Option.map (fun s -> s.Head, heads |> List.forall (fun head -> not (isNull (box head)) && s.Heads.TryFind head.Sequence = Some head.Hash)))
    member _.StartGeneration(basedOn: LogHead, generation: int64) : GenerationEntry option = exclusive None (fun () ->
        try
            match read () with
            | Some before ->
                match ObserverGate.generation before.Head basedOn generation before.Gate with
                | Some (_, fenced) ->
                    match append before (Generation (basedOn, generation, fenced)) with
                    | Some after -> Some { BasedOn = basedOn; Previous = before.Head; Head = after.Head; Generation = generation; Fenced = fenced }
                    | None -> None
                | _ -> None
            | _ -> None
        with _ -> None)
    member _.RegisterServiceKeyEntry(generation: int64) : RegistrationEntry option = exclusive None (fun () ->
        try
            match read () with
            | Some before when not before.Gate.Fenced && before.Gate.Generation = Some generation && not before.Registered ->
                append before (Registration (serviceKeyId, fingerprint ())) |> Option.bind (fun after -> after.LastRegistration)
            | _ -> None
        with _ -> None)
    member this.RegisterServiceKey() = lock gate (fun () ->
        match read () with
        | Some before when before.Gate.Generation.IsSome -> this.RegisterServiceKeyEntry(before.Gate.Generation.Value).IsSome
        | _ -> false)
    member _.ReadRegistration(sequence: int64) = lock gate (fun () ->
        read () |> Option.bind (fun snapshot -> snapshot.LastRegistration) |> Option.filter (fun entry -> entry.Head.Sequence = sequence))
    member _.Append(record: Record, signature: byte array) : LogHead option = exclusive None (fun () ->
        try
            match read () with
            | Some before when not (isNull (box record)) && not (isNull signature) && before.Registered && ObserverGate.canDecide record.ServiceGeneration record.OperationId before.Gate &&
                               preparedFor before.Prepared record && admitted before && bootstrapAllowed before record ->
                let decisionHead: LogHead = { Sequence = record.Sequence; Hash = ObserverReplay.decisionHash record signature }
                let entry: DecisionEntry = { Previous = before.Head; Head = decisionHead; Record = record; Signature = signature }
                let previous: ObserverReplay.Replay = { Head = before.Head; State = before.Anchor; Operations = before.Gate.Decided }
                match ObserverReplay.replayFrom previous record.ServiceGeneration serviceKeyId serviceKey [entry] with
                | None -> None
                | Some _ -> append before (Decision (encode record, Array.copy signature)) |> Option.map (fun after -> after.Head)
            | _ -> None
        with _ -> None)
    member this.AppendWithReceipt(record: Record, signature: byte array) : AppendReceipt option = exclusive None (fun () ->
        try
            if isNull (box record) || isNull signature then None else
            let signed = Array.copy signature
            match this.Append(record, signed) with
            | Some head ->
                match read () with
                | Some snapshot ->
                    match snapshot.Decisions.TryFind head.Sequence with
                    | Some entry when entry.Head = head && entry.Record = record && entry.Signature = signed ->
                        let unsigned = { OperationId = record.OperationId; RecordHash = decisionEnvelopeHash record signed; Generation = record.ServiceGeneration; Head = head; ObserverKeyId = observerKeyId; Signature = [||] }
                        Some { unsigned with Signature = sign observerKey (appendReceiptBytes unsigned) }
                    | _ -> None
                | _ -> None
            | _ -> None
        with _ -> None)
    member _.Seal(operationId: string) = exclusive false (fun () ->
        match read () with
        | Some before when (ObserverGate.seal operationId before.Gate).IsSome -> (append before (Seal operationId)).IsSome
        | _ -> false)
    member _.Fence() = exclusive false (fun () ->
        match read () with
        | Some before when not before.Gate.Fenced -> (append before Fence).IsSome
        | _ -> false)
    // Section 2 step 4: the receipt is appended and its storage proof signed in one serialized step.
    member _.AppendReceipt(bytes: byte array, signature: byte array, submission: byte array) : ReceiptEntry option = exclusive None (fun () ->
        try
            if isNull bytes || isNull signature || isNull submission then None else
            let receipt = Array.copy bytes
            let runnerSignature = Array.copy signature
            let serviceSignature = Array.copy submission
            match state () with
            | Some(before, _, resolved, _, _, _) ->
                match receiptProof before receipt runnerSignature serviceSignature with
                | Some proof when not (resolved.Contains proof.OperationId) ->
                    let proofBytes = encodeStorageProof proof
                    append before (ReceiptStored (receipt, runnerSignature, serviceSignature, proofBytes, sign observerKey proofBytes))
                    |> Option.bind (fun after -> after.Receipts.TryFind after.Head.Sequence)
                    |> Option.filter (fun entry -> entry.Previous = before.Head && entry.Proof = proof)
                | _ -> None
            | None -> None
        with _ -> None)
    member _.ReadReceipt(sequence: int64) : ReceiptEntry option = lock gate (fun () -> read () |> Option.bind (fun state -> state.Receipts.TryFind sequence))
    member _.AppendCompletion(record: Completion, signature: byte array) : CompletionEntry option = exclusive None (fun () ->
        try
            match state () with
            | Some(before, _, resolved, _, _, _) when completionAccepted before record signature && not (resolved.Contains record.OperationId) ->
                append before (Completed (encodeCompletion record, Array.copy signature))
                |> Option.bind (fun after -> after.Completions.TryFind after.Head.Sequence)
                |> Option.filter (fun entry -> entry.Previous = before.Head && entry.Completion = record)
            | _ -> None
        with _ -> None)
    member _.ReadCompletion(sequence: int64) : CompletionEntry option = lock gate (fun () -> read () |> Option.bind (fun state -> state.Completions.TryFind sequence))
    // Every prepared operation of the process stays unresolved until a resolution names it, including completed ones.
    member _.Unresolved(runnerProcess: string) : string list option = lock gate (fun () ->
        try
            if not (completionReady ()) then None else
            if String.IsNullOrWhiteSpace runnerProcess then None else
            match state () with
            | Some({ Prepared = Some view }, _, resolved, _, _, _) ->
                Some (view.Order |> List.filter (fun id -> (fst view.Known[id]).RunnerProcess = runnerProcess && not (resolved.Contains id)))
            | _ -> None
        with _ -> None)
    // The resolution must cite the current prepared head and the current decision log head, and is checked at the current trust head.
    member _.Resolve(record: ProcessResolution, signature: byte array) = exclusive false (fun () ->
        try
            match state () with
            | Some(before, chain, resolved, saved, Some ledger, _) when not (isNull (box record)) && not (isNull signature) &&
                                                 before.Head.Sequence = record.LogSequence && before.Head.Hash = record.LogHash &&
                                                 (match before.Prepared with Some view -> view.PreparedHead.Sequence = record.PreparedSequence && view.PreparedHead.Hash = record.PreparedHash | None -> false) ->
                // The observer stamps the entry by the clock rule; the plan expiry is checked at this time and again on replay.
                match trust.Stamp(containsOf before) with
                | Some (observedAt, serverAt) when resolutionAccepted true before (Some ledger) ledger.Head observedAt chain resolved record signature ->
                    let bytes = encodeProcessResolution record
                    if decodeProcessResolution bytes <> Some record then false else
                    let body = resolutionBody chain ledger.Head observedAt serverAt bytes (Array.copy signature)
                    let wire = Array.append body (sign observerKey body)
                    beforeResolution ()
                    if not (resolutions.TryCreate(chain.Sequence + 1L, wire)) then false
                    else
                        // The new entry is past the retained checkpoint until the checkpoint advances. A false result after the
                        // create leaves the entry in place; the caller treats the resolution as unknown and reads the chain again.
                        let written: LogHead = { Sequence = chain.Sequence + 1L; Hash = hash wire }
                        match stateWith false with
                        | Some(_, after, _, _, _, _) when after = written -> advanceChain chainCheckpoints observerKey observerKeyId "resolution" saved written
                        | _ -> false
                | _ -> false
            | _ -> false
        with _ -> false)
    member _.ResolutionHead() : LogHead option = lock gate (fun () -> state () |> Option.map (fun (_, chain, _, _, _, _) -> chain))
    // Unit 12 trust chain members. Each reads the decision log so approvals cite and replay against its real heads.
    member _.TrustLedger() : Ledger option = lock gate (fun () ->
        if not (restoreReady ()) then None else read () |> Option.bind (fun snapshot -> trust.Read(containsOf snapshot)))
    member _.RegisterKey(record: KeyRegistration, signature: byte array) = exclusive false (fun () ->
        restoreReady () && not (isNull (box record)) && not (isNull signature) &&
        (match read () with
         | Some snapshot ->
            // Approver and installer keys stay apart from the keys this signer verifies.
            not ((record.Role = "approver" || record.Role = "installer") && List.contains record.PublicKey (signerKeys ())) &&
            rotationAllowed snapshot (Registered (record, signature)) &&
            (match rotationHeads snapshot (Registered (record, signature)) with
             | Some (Some cited) -> trust.Register(containsOf snapshot, record, signature, cited)
             | Some None -> trust.Register(containsOf snapshot, record, signature)
             | None -> false)
         | None -> false))
    /// `verifiedThrough` is part of the bytes the revoking key signs (`encodeTrustRevocation`).
    member _.RevokeKey(record: KeyRevocation, signature: byte array, verifiedThrough: int64) = exclusive false (fun () ->
        restoreReady () && not (isNull (box record)) && not (isNull signature) &&
        (match read () with
         | Some snapshot ->
            let event = Revoked (record, signature, verifiedThrough)
            rotationAllowed snapshot event &&
            (match rotationHeads snapshot event with
             | Some (Some cited) -> trust.Revoke(containsOf snapshot, record, signature, verifiedThrough, cited)
             | Some None -> trust.Revoke(containsOf snapshot, record, signature, verifiedThrough)
             | None -> false)
         | None -> false))
    // A completion confirmation names a resolution entry the resolution chain holds, with the same operation ids.
    member _.ReceivePlan(evidence: byte array) : PlanReceipt option = exclusive None (fun () ->
        if not (restoreReady ()) || isNull evidence then None else
        match decodeApprovalEvidence evidence with
        | Some e when e.Action = "restore-completion" ->
            match state () with
            | Some(snapshot, _, _, _, _, records) when records.TryFind e.SubjectHash = Some e.OperationIds -> trust.Receive(containsOf snapshot, evidence)
            | _ -> None
        | Some _ -> read () |> Option.bind (fun snapshot -> trust.Receive(containsOf snapshot, evidence))
        | None -> None)
    // The approval cites the current decision log head, read under the same writer lock as decisions.
    member _.ApprovePlan(approval: PlanApproval, signature: byte array) = exclusive false (fun () ->
        restoreReady () && not (isNull (box approval)) &&
        (match read () with
         | Some snapshot ->
            (trust.Read(containsOf snapshot) |> Option.exists (fun ledger -> separated ledger approval.KeyId)) &&
            trust.Approve(containsOf snapshot, approval, signature, snapshot.Head)
         | None -> false))
    /// Unit 14: the installer's reservation, accepted only while the decision log holds the virgin anchor value.
    member _.ReserveBootstrap(record: BootstrapReservation, signature: byte array) : bool = exclusive false (fun () ->
        restoreReady () && (match read () with
                            | Some snapshot -> stillVirgin snapshot && trust.Reserve(containsOf snapshot, record, signature)
                            | None -> false))
    /// Unit 14: a runner consumes the first-state proof under the same writer lock as decisions, so the anchor is still virgin.
    member _.ConsumeProof(proof: FirstStateProof, signature: byte array, runnerToken: string) : bool = exclusive false (fun () ->
        restoreReady () && (match read () with
                            | Some snapshot -> stillVirgin snapshot && trust.Consume(containsOf snapshot, proof, signature, runnerToken)
                            | None -> false))
    /// Unit 14: records the activation once the decision log holds the applied first CAS of the consuming runner token,
    /// naming the identity of the guard the caller removed. Replay accepts only the identity the proof was issued under.
    member _.CompleteBootstrap(runnerToken: string, guardIdentity: string) : bool = exclusive false (fun () ->
        restoreReady () &&
        (match read () with
         | Some snapshot ->
            let activation =
                snapshot.Decisions |> Map.toList |> List.map snd
                |> List.tryFind (fun entry -> entry.Record.OperationId = runnerToken && entry.Record.Decision = "applied")
                |> Option.bind (fun entry -> decodeStateText entry.Record.Requested)
            match activation, trust.Read(containsOf snapshot) with
            | Some active, Some ledger when activeGenesis active && ledger.Consumption |> Option.exists (fun c -> c.RunnerToken = runnerToken) ->
                trust.CompleteBootstrap(containsOf snapshot, runnerToken, active.Hash, guardIdentity)
            | _ -> false
         | None -> false))
    /// Unit 14: the install history and the current anchor value, for automatic initialization and its restart.
    member _.Bootstrap() : (Ledger * AnchorState) option = lock gate (fun () ->
        if not (restoreReady ()) then None else
        read () |> Option.bind (fun snapshot -> trust.Read(containsOf snapshot) |> Option.map (fun ledger -> ledger, snapshot.Anchor)))
    member _.AuditView() : AuditView option = lock gate (fun () ->
        try
            if not (restoreReady ()) then None else
            match read () with
            | Some snapshot ->
                match snapshot.Prepared, readResolutionChain snapshot true, trust.Steps(containsOf snapshot) with
                | Some view, Some (chain, _, _, Some ledger, _, (heads, checkedAt)), Some (replayed, steps) when replayed = ledger ->
                    Some { Head = snapshot.Head; Heads = snapshot.Heads; Anchor = snapshot.Anchor; FencedAt = snapshot.FencedAt
                           PreparedHead = view.PreparedHead; PreparedHeads = view.PreparedHeads
                           PreparedOrder = view.Order |> List.map (fun id -> id, (snd view.Known[id]).Sequence); PreparedMarkers = view.Markers
                           ResolutionHead = chain; ResolutionHeads = heads; ResolutionsAt = checkedAt; Ledger = ledger; TrustSteps = steps
                           Decisions = snapshot.Decisions |> Map.toList |> List.map (fun (_, entry) -> entry.Record) }
                | _ -> None
            | None -> None
        with _ -> None)
    member _.Checkpoint() : SignedCheckpoint option = lock gate (fun () ->
        try
            match read () with
            | Some snapshot ->
                let checkpoint: Checkpoint = { Sequence = snapshot.Head.Sequence; Hash = snapshot.Head.Hash; KeyId = observerKeyId }
                let bytes = encodeCheckpoint checkpoint
                if decodeCheckpoint bytes <> Some checkpoint then None
                else Some { Record = checkpoint; Signature = sign observerKey bytes }
            | _ -> None
        with _ -> None)

// The binding is explicit and uses only the injected local signer and test keys.
type Binding(signer: Signer) =
    interface IGenerationLog with
        member _.Request(head, generation) =
            if isNull (box signer) then None else signer.StartGeneration(head, generation)
        member _.Read(sequence) =
            if isNull (box signer) then None else signer.ReadGeneration(sequence)
    interface IRegistrationLog with
        member _.Register(generation) =
            if isNull (box signer) then None else signer.RegisterServiceKeyEntry(generation)
        member _.ReadRegistration(sequence) =
            if isNull (box signer) then None else signer.ReadRegistration(sequence)
    interface IGenerationDecisionLog with
        member _.IsCurrentGeneration(generation) = not (isNull (box signer)) && signer.GenerationHead(generation).IsSome
        member _.HeadForGeneration(generation) = if isNull (box signer) then None else signer.GenerationHead(generation)
        member _.ReadForGeneration(sequence, generation) =
            if isNull (box signer) then None else signer.GenerationDecision(sequence, generation) |> Option.map snd
    interface IDecisionPresenceLog with
        member _.DecisionAt(sequence, generation) =
            if isNull (box signer) then DecisionUnavailable
            else signer.GenerationDecisionAt(sequence, generation) |> Option.map snd |> Option.defaultValue DecisionUnavailable
    interface ICompletionLog with
        member _.AppendReceipt(bytes, signature, submission) = if isNull (box signer) then None else signer.AppendReceipt(bytes, signature, submission)
        member _.ReadReceipt(sequence) = if isNull (box signer) then None else signer.ReadReceipt(sequence)
        member _.AppendCompletion(record, signature) = if isNull (box signer) then None else signer.AppendCompletion(record, signature)
        member _.ReadCompletion(sequence) = if isNull (box signer) then None else signer.ReadCompletion(sequence)
    interface IDecisionLog with
        member _.Append(record, signature) =
            if isNull (box signer) then None else
            match signer.Head() with
            | None -> None
            | Some previous ->
                signer.Append(record, signature) |> Option.bind (fun head ->
                    signer.ReadDecision(head.Sequence) |> Option.filter (fun entry -> entry.Previous = previous && entry.Record = record && entry.Signature = signature))
        member _.Read(sequence) =
            if isNull (box signer) then None else signer.ReadDecision(sequence)

// The independent checkpoint store is injected; the default refuses every operation.
type ICheckpointStore =
    abstract Read: unit -> SignedCheckpoint option
    abstract Advance: SignedCheckpoint * SignedCheckpoint -> bool

type RefusingCheckpointStore() =
    interface ICheckpointStore with
        member _.Read() = None
        member _.Advance(_, _) = false

type CheckpointBinding(signer: Signer, checkpoints: ICheckpointStore, observerKey: ECDsa, observerKeyId: string, ?observe: unit -> SignedCheckpoint option) =
    let gate = obj()
    let mutable blocked = false
    let binding = Binding(signer)
    let observe = defaultArg observe (fun () -> signer.Checkpoint())
    let verify (value: SignedCheckpoint) =
        not (isNull (box value)) && not (isNull (box value.Record)) &&
        verifyCheckpointForKey observerKeyId observerKey (encodeCheckpoint value.Record) value.Signature
    // Preserve a verified confirmed head before fencing when the observation is stale.
    let rememberAndFence (saved: SignedCheckpoint) (required: LogHead option) =
        try
            match signer.Checkpoint(), signer.Head() with
            | Some latest, Some actual when verify latest ->
                let previous: LogHead = { Sequence = saved.Record.Sequence; Hash = saved.Record.Hash }
                let candidate: LogHead = { Sequence = latest.Record.Sequence; Hash = latest.Record.Hash }
                if candidate = actual && candidate.Sequence > previous.Sequence && signer.ContainsHead(previous) &&
                   signer.ContainsHead(candidate) && (required |> Option.forall signer.ContainsHead) then
                    checkpoints.Advance(saved, latest) |> ignore
            | _ -> ()
        with _ -> ()
        try
            if signer.Fence() then
                match checkpoints.Read(), signer.Checkpoint(), signer.Head() with
                | Some previous, Some fenced, Some actual when verify previous && verify fenced ->
                    let prior: LogHead = { Sequence = previous.Record.Sequence; Hash = previous.Record.Hash }
                    let head: LogHead = { Sequence = fenced.Record.Sequence; Hash = fenced.Record.Hash }
                    if head = actual && head.Sequence > prior.Sequence && signer.ContainsHead(prior) then
                        checkpoints.Advance(previous, fenced) |> ignore
                | _ -> ()
        with _ -> ()
        blocked <- true
    let check () =
        if blocked || isNull (box signer) || isNull (box checkpoints) || isNull observerKey || String.IsNullOrWhiteSpace observerKeyId then None else
        match checkpoints.Read(), observe () with
        | Some saved, Some current when verify saved && verify current ->
            let prior: LogHead = { Sequence = saved.Record.Sequence; Hash = saved.Record.Hash }
            let observed: LogHead = { Sequence = current.Record.Sequence; Hash = current.Record.Hash }
            // One read of the log gives the head and whether it contains the saved checkpoint. The observed checkpoint must
            // be that head, so it is contained as well, and a contained checkpoint is never past the head.
            match signer.HeadContaining [ prior ] with
            | Some (actual, true) when observed = actual -> Some saved
            | Some _ -> rememberAndFence saved None; None
            | None -> blocked <- true; None
        | _ -> blocked <- true; None
    let advance saved (required: LogHead) =
        try
            match observe (), signer.Head() with
            | Some current, Some actual when verify current ->
                let observed: LogHead = { Sequence = current.Record.Sequence; Hash = current.Record.Hash }
                if observed <> actual || current.Record.Sequence < required.Sequence || not (signer.ContainsHead(required)) ||
                   current.Record.Sequence < saved.Record.Sequence ||
                   not (signer.ContainsHead({ Sequence = saved.Record.Sequence; Hash = saved.Record.Hash })) ||
                   not (signer.ContainsHead({ Sequence = current.Record.Sequence; Hash = current.Record.Hash })) then
                    rememberAndFence saved (Some required)
                    false
                elif checkpoints.Advance(saved, current) then
                    match checkpoints.Read() with
                    | Some confirmed when confirmed = current -> true
                    | _ -> rememberAndFence saved (Some required); false
                else rememberAndFence saved (Some required); false
            | _ -> rememberAndFence saved (Some required); false
        with _ -> rememberAndFence saved (Some required); false
    let write action headOf = lock gate (fun () ->
        try
            match check () with
            | Some saved ->
                match action () with
                | Some value -> if advance saved (headOf value) then Some value else None
                | None -> rememberAndFence saved None; None
            | _ -> None
        with _ -> blocked <- true; None)
    let read action = lock gate (fun () ->
        try
            match check () with
            | None -> None
            | Some saved ->
                try
                    match signer.Head() with
                    | None -> rememberAndFence saved None; None
                    | Some prior when advance saved prior ->
                        let result = action ()
                        match checkpoints.Read(), signer.Head() with
                        | Some confirmed, Some head when verify confirmed && confirmed.Record.Sequence = head.Sequence && confirmed.Record.Hash = head.Hash -> result
                        | Some confirmed, _ when verify confirmed -> rememberAndFence confirmed None; None
                        | _ -> rememberAndFence saved None; None
                    | _ -> None
                with _ -> rememberAndFence saved None; None
        with _ -> blocked <- true; None)
    let generationRead _generation (action: unit -> (LogHead * 'a) option) =
        let rec attempt remaining =
            if remaining <= 0 then
                try
                    match checkpoints.Read() with
                    | Some saved when verify saved -> rememberAndFence saved None
                    | _ -> blocked <- true
                with _ -> blocked <- true
                None
            else
                match check () with
                | None -> None
                | Some saved ->
                    try
                        match signer.Head() with
                        | None -> rememberAndFence saved None; None
                        | Some prior ->
                            if not (advance saved prior) then None else
                            let observed = action ()
                            match checkpoints.Read(), signer.Head() with
                            | Some confirmed, Some head when verify confirmed && confirmed.Record.Sequence = head.Sequence && confirmed.Record.Hash = head.Hash ->
                                match observed with
                                | Some (observedHead, value) when observedHead = head -> Some value
                                | None -> None
                                | _ -> attempt (remaining - 1)
                            | _ -> attempt (remaining - 1)
                    with _ -> rememberAndFence saved None; None
        try attempt 3 with _ -> blocked <- true; None
    interface IGenerationDecisionLog with
        member _.IsCurrentGeneration(generation) = lock gate (fun () -> generationRead generation (fun () -> signer.GenerationHead(generation) |> Option.map (fun head -> head, ())) |> Option.isSome)
        member _.HeadForGeneration(generation) = lock gate (fun () -> generationRead generation (fun () -> signer.GenerationHead(generation) |> Option.map (fun head -> head, head)))
        member _.ReadForGeneration(sequence, generation) = lock gate (fun () -> generationRead generation (fun () -> signer.GenerationDecision(sequence, generation)))
    interface IDecisionPresenceLog with
        member _.DecisionAt(sequence, generation) = lock gate (fun () ->
            generationRead generation (fun () -> signer.GenerationDecisionAt(sequence, generation)) |> Option.defaultValue DecisionUnavailable)
    member _.AppendWithReceipt(record: Record, signature: byte array) =
        write (fun () -> signer.AppendWithReceipt(record, signature)) (fun receipt -> receipt.Head)
    member _.Revoke(record: KeyRevocation, signature: byte array) =
        write (fun () -> if signer.Revoke(record, signature) then signer.Head() else None) id |> Option.isSome
    member _.RevocationClear(keyIds: string list) = lock gate (fun () ->
        try generationRead 0L (fun () -> signer.RevocationState(keyIds)) |> Option.defaultValue false
        with _ -> blocked <- true; false)
    interface IGenerationLog with
        member _.Request(head, generation) = write (fun () -> (binding :> IGenerationLog).Request(head, generation)) (fun (entry: GenerationEntry) -> entry.Head)
        member _.Read(sequence) = read (fun () -> (binding :> IGenerationLog).Read(sequence))
    interface IRegistrationLog with
        member _.Register(generation) = write (fun () -> (binding :> IRegistrationLog).Register(generation)) (fun (entry: RegistrationEntry) -> entry.Head)
        member _.ReadRegistration(sequence) = read (fun () -> (binding :> IRegistrationLog).ReadRegistration(sequence))
    interface IDecisionLog with
        member _.Append(record, signature) = write (fun () -> (binding :> IDecisionLog).Append(record, signature)) (fun (entry: DecisionEntry) -> entry.Head)
        member _.Read(sequence) = read (fun () -> (binding :> IDecisionLog).Read(sequence))
