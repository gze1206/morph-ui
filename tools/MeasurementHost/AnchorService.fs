module MeasurementHost.AnchorService

open System
open MeasurementHost.AnchorContract

// The service remains disconnected from the formal runner.
let calculateDecision (current: int) (request: Request) : Decision option =
    if String.IsNullOrWhiteSpace request.Id || String.IsNullOrWhiteSpace request.Hash then None
    elif current = request.Expected && request.Expected <> Int32.MaxValue && request.Next = request.Expected + 1 then Some Applied
    else Some NotApplied

// The persisted anchor value has its own canonical record.
let calculateAnchorDecision (current: AnchorRecord.AnchorState) (expected: AnchorRecord.AnchorState) (next: AnchorRecord.AnchorState) : Decision option =
    let valid state =
        try AnchorRecord.encodeAnchorState state |> AnchorRecord.decodeAnchorState |> Option.isSome
        with _ -> false
    if not (valid current && valid expected && valid next) then None
    elif current.HostId <> expected.HostId || current.InstallId <> expected.InstallId || next.HostId <> current.HostId || next.InstallId <> current.InstallId then None
    elif current.Generation <> expected.Generation || current.Sequence <> expected.Sequence || current.Hash <> expected.Hash || current.KeyId <> expected.KeyId then Some NotApplied
    elif next.Generation <> expected.Generation || next.KeyId <> expected.KeyId then None
    elif expected.Sequence <> Int64.MaxValue && next.Sequence = expected.Sequence + 1L then Some Applied
    else Some NotApplied

// Generation requests are serialized by the log implementation, not the local copy.
type LogHead = { Sequence: int64; Hash: string }
type GenerationEntry = { BasedOn: LogHead; Previous: LogHead; Head: LogHead; Generation: int64; Fenced: bool }
type DecisionEntry = { Previous: LogHead; Head: LogHead; Record: AnchorRecord.Record; Signature: byte array }
type RegistrationEntry = { Previous: LogHead; Head: LogHead; Generation: int64; KeyId: string }
type IRegistrationLog =
    abstract Register: int64 -> RegistrationEntry option
    abstract ReadRegistration: int64 -> RegistrationEntry option
type IRegistrationCopy =
    abstract AppendRegistration: RegistrationEntry -> bool
type IDecisionCopy =
    abstract ReadDecisions: unit -> (LogHead * DecisionEntry list) option
    abstract AppendDecision: DecisionEntry -> bool
type IGenerationLog =
    abstract Request: LogHead * int64 -> GenerationEntry option
    abstract Read: int64 -> GenerationEntry option
type IGenerationCopy =
    abstract ReadHead: unit -> LogHead option
    abstract Append: GenerationEntry -> bool

type RefusingDecisionCopy() =
    interface IDecisionCopy with
        member _.ReadDecisions() = None
        member _.AppendDecision(_) = false

type RefusingGenerationLog() =
    interface IGenerationLog with
        member _.Request(_, _) = None
        member _.Read(_) = None

type RefusingGenerationCopy() =
    interface IGenerationCopy with
        member _.ReadHead() = None
        member _.Append(_) = false

type GenerationService(log: IGenerationLog, copy: IGenerationCopy) =
    let gate = obj()
    let mutable attempted = false
    let validHead head =
        not (isNull (box head)) && head.Sequence >= 0L && not (isNull head.Hash) && head.Hash.Length = 64 &&
        (head.Hash |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
    member _.Start(generation: int64) = lock gate (fun () ->
        if attempted then false else
        attempted <- true
        try
            if isNull (box log) || isNull (box copy) || generation <= 0L then false else
            match copy.ReadHead() with
            | Some basedOn when validHead basedOn ->
                match log.Request(basedOn, generation) with
                | Some entry when not (isNull (box entry)) && entry.BasedOn = basedOn && entry.Generation = generation &&
                                  validHead entry.Previous && validHead entry.Head && entry.Previous.Sequence < Int64.MaxValue &&
                                  entry.Head.Sequence = entry.Previous.Sequence + 1L &&
                                  (entry.Fenced || entry.Previous = basedOn) ->
                    match log.Read(entry.Head.Sequence) with
                    | Some confirmed when confirmed = entry ->
                        let stored = copy.Append(entry)
                        if not stored || entry.Fenced then false
                        else
                            match log, copy with
                            | (:? IRegistrationLog as registrations), (:? IRegistrationCopy as registrationCopy) ->
                                match registrations.Register(generation) with
                                | Some registered when registered.Previous = entry.Head && registered.Generation = generation && validHead registered.Head && registered.Head.Sequence = entry.Head.Sequence + 1L && not (String.IsNullOrWhiteSpace registered.KeyId) ->
                                    match registrations.ReadRegistration(registered.Head.Sequence) with
                                    | Some confirmed when confirmed = registered -> registrationCopy.AppendRegistration(registered)
                                    | _ -> false
                                | _ -> false
                            | (:? IRegistrationLog), _ -> false
                            | _ -> true
                    | _ -> false
                | _ -> false
            | _ -> false
        with _ -> false)

// The decision log remains an injected test boundary until the observer unit.
type CasRequest = { OperationId: string; Expected: AnchorRecord.AnchorState; Next: AnchorRecord.AnchorState }
type ReplayResult = ReplayUnavailable | ReplayConflict | ReplayDecision of Decision
type IGenerationDecisionLog =
    abstract IsCurrentGeneration: int64 -> bool
    abstract HeadForGeneration: int64 -> LogHead option
    abstract ReadForGeneration: int64 * int64 -> DecisionEntry option
// None from ReadForGeneration means either absence or a failed lookup; restart needs positive evidence.
type DecisionLookup = DecisionFound of DecisionEntry | DecisionAbsent | DecisionUnavailable
type IDecisionPresenceLog =
    abstract DecisionAt: int64 * int64 -> DecisionLookup
type IDecisionLog =
    abstract Append: AnchorRecord.Record * byte array -> DecisionEntry option
    abstract Read: int64 -> DecisionEntry option
// Unit 11 completion entries. A receipt entry carries the executor receipt and the observer storage proof.
type ReceiptEntry = { Previous: LogHead; Head: LogHead; Receipt: byte array; ReceiptSignature: byte array; Proof: AnchorRecord.StorageProof; ProofSignature: byte array; ServiceSignature: byte array }
type CompletionEntry = { Previous: LogHead; Head: LogHead; Completion: AnchorRecord.Completion; CompletionSignature: byte array }
type ICompletionLog =
    abstract AppendReceipt: byte array * byte array * byte array -> ReceiptEntry option
    abstract ReadReceipt: int64 -> ReceiptEntry option
    abstract AppendCompletion: AnchorRecord.Completion * byte array -> CompletionEntry option
    abstract ReadCompletion: int64 -> CompletionEntry option
// Section 2 step 2: the service keeps each receipt durably before asking the observer.
type IReceiptStore =
    abstract Save: string * byte array * byte array -> bool
// The local copy keeps receipt and completion entries in the same sequence chain as decisions.
type ICompletionCopy =
    abstract ReadCompletions: unit -> (LogHead * ReceiptEntry list * CompletionEntry list) option
    abstract AppendReceipt: ReceiptEntry -> bool
    abstract AppendCompletion: CompletionEntry -> bool
type RefusingDecisionLog() =
    interface IDecisionLog with
        member _.Append(_, _) = None
        member _.Read(_) = None

// Local history is accepted only after the generation log authenticates every decision.
type DecisionService(generation: GenerationService, generationCopy: IGenerationCopy, decisionCopy: IDecisionCopy, log: IDecisionLog, initial: AnchorRecord.AnchorState, key: System.Security.Cryptography.ECDsa, keyId: string, ?receipts: IReceiptStore, ?observerKey: System.Security.Cryptography.ECDsa, ?observerKeyId: string) =
    let gate = obj()
    let mutable attempted = false
    let mutable active = false
    let mutable serviceGeneration = 0L
    let mutable localHead: LogHead option = None
    let mutable current = initial
    let mutable history: DecisionEntry list = []
    let receipts = defaultArg receipts Unchecked.defaultof<IReceiptStore>
    let observerKey = defaultArg observerKey null
    let observerKeyId = defaultArg observerKeyId ""
    let mutable lastProof = AnchorRecord.noPreviousProof
    let mutable receipted: Set<string> = Set.empty
    let mutable completed: Set<string> = Set.empty
    let validHead (head: LogHead) =
        not (isNull (box head)) && head.Sequence >= 0L && not (isNull head.Hash) && head.Hash.Length = 64 &&
        (head.Hash |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
    let encoded state = AnchorRecord.encodeAnchorState state |> Convert.ToBase64String
    let decodeState (value: string) =
        try
            let bytes = Convert.FromBase64String value
            if Convert.ToBase64String(bytes) <> value then None else AnchorRecord.decodeAnchorState bytes
        with _ -> None
    let replay entries =
        try
            let mutable value = initial
            let mutable valid = (AnchorRecord.encodeAnchorState initial |> AnchorRecord.decodeAnchorState) = Some initial
            for entry in entries do
                let record = entry.Record
                match decodeState record.Expected, decodeState record.Requested with
                | Some expected, Some next when record.HostId = value.HostId && record.InstallId = value.InstallId &&
                                                AnchorRecord.verifyForKey keyId key (AnchorRecord.encode record) entry.Signature ->
                    match calculateAnchorDecision value expected next, record.Decision with
                    | Some Applied, "applied" -> value <- next
                    | Some NotApplied, "not-applied" -> ()
                    | _ -> valid <- false
                | _ -> valid <- false
            if valid then Some value else None
        with _ -> None
    member _.Start(generationId: int64) = lock gate (fun () ->
        if attempted then false else
        attempted <- true
        try
            if isNull (box generation) || isNull (box generationCopy) || isNull (box decisionCopy) || isNull (box log) || isNull key || String.IsNullOrWhiteSpace keyId || generationId <= 0L then false
            elif not (generation.Start(generationId)) then false
            else
                // The local copy has only an unkeyed checksum, so a matching head does not authenticate its decisions.
                // With an authenticated log, every sequence up to the head must hold the same decision on both sides.
                // A failed lookup is not evidence of absence, so the log must also report presence.
                let matches (local: Map<int64, DecisionEntry>) sequence lookup =
                    match lookup, local.TryFind sequence with
                    | DecisionFound remote, Some entry -> remote = entry
                    | DecisionAbsent, None -> true
                    | _ -> false
                let bound (head: LogHead) (entries: DecisionEntry list) =
                    match log with
                    | :? IGenerationDecisionLog as generationLog ->
                        match log with
                        | :? IDecisionPresenceLog as presence ->
                            let local = entries |> List.map (fun entry -> entry.Head.Sequence, entry) |> Map.ofList
                            generationLog.HeadForGeneration(generationId) = Some head && local.Count = entries.Length &&
                            Seq.forall (fun sequence -> matches local sequence (presence.DecisionAt(sequence, generationId))) { 0L .. head.Sequence } &&
                            generationLog.HeadForGeneration(generationId) = Some head
                        | _ -> false
                    | _ -> false
                // Receipt and completion entries in the copy must be the log's own entries at the same sequences.
                let completions (head: LogHead) =
                    match decisionCopy with
                    | :? ICompletionCopy as copy ->
                        match copy.ReadCompletions() with
                        | Some(copyHead, stored, done') when copyHead = head ->
                            if stored.IsEmpty && done'.IsEmpty then Some(AnchorRecord.noPreviousProof, Set.empty, Set.empty)
                            else
                                match log with
                                | :? ICompletionLog as completionLog when
                                        (stored |> List.forall (fun entry -> completionLog.ReadReceipt(entry.Head.Sequence) = Some entry)) &&
                                        (done' |> List.forall (fun entry -> completionLog.ReadCompletion(entry.Head.Sequence) = Some entry)) ->
                                    let proof = match List.tryLast stored with Some entry -> AnchorRecord.storageProofHash entry.Proof | None -> AnchorRecord.noPreviousProof
                                    Some(proof, stored |> List.map (fun entry -> entry.Proof.OperationId) |> Set.ofList, done' |> List.map (fun entry -> entry.Completion.OperationId) |> Set.ofList)
                                | _ -> None
                        | _ -> None
                    | _ -> Some(AnchorRecord.noPreviousProof, Set.empty, Set.empty)
                match generationCopy.ReadHead(), decisionCopy.ReadDecisions() with
                | Some head, Some(copyHead, entries) when head = copyHead && validHead head && bound head entries ->
                    match replay entries, completions head with
                    | Some anchor, Some(proof, stored, done') ->
                        lastProof <- proof
                        receipted <- stored
                        completed <- done'
                        serviceGeneration <- generationId
                        localHead <- Some head
                        current <- anchor
                        history <- entries
                        active <- true
                        true
                    | _ -> false
                | _ -> false
        with _ -> false)
    member _.MatchesService(generationId: int64, expectedKeyId: string, publicKey: System.Security.Cryptography.ECDsa) = lock gate (fun () ->
        try active && generationId = serviceGeneration && expectedKeyId = keyId && not (isNull publicKey) &&
            key.ExportSubjectPublicKeyInfo() = publicKey.ExportSubjectPublicKeyInfo() &&
            (match log with | :? IGenerationDecisionLog as current -> current.IsCurrentGeneration(serviceGeneration) | _ -> false)
        with _ -> false)
    member _.Read() = lock gate (fun () ->
        try
            match active, localHead, log with
            | true, Some expected, (:? IGenerationDecisionLog as generationLog) when generationLog.HeadForGeneration(serviceGeneration) = Some expected -> Some current
            | _ -> None
        with _ -> None)
    member _.Lookup(request: CasRequest) : ReplayResult = lock gate (fun () ->
        try
            if not active || isNull (box request) || String.IsNullOrWhiteSpace request.OperationId || isNull (box request.Expected) || isNull (box request.Next) then ReplayUnavailable
            elif (AnchorRecord.encodeAnchorState request.Expected |> AnchorRecord.decodeAnchorState) <> Some request.Expected ||
                 (AnchorRecord.encodeAnchorState request.Next |> AnchorRecord.decodeAnchorState) <> Some request.Next then ReplayUnavailable
            else
                match history |> List.tryFind (fun entry -> entry.Record.OperationId = request.OperationId) with
                | None -> ReplayUnavailable
                | Some entry ->
                    let confirmed =
                        match log with
                        | :? IGenerationDecisionLog as current -> current.ReadForGeneration(entry.Head.Sequence, serviceGeneration)
                        | _ -> None
                    match confirmed with
                    | Some confirmed when confirmed = entry ->
                        if entry.Record.Expected <> encoded request.Expected || entry.Record.Requested <> encoded request.Next then ReplayConflict
                        elif entry.Record.Decision = "applied" then ReplayDecision Applied
                        elif entry.Record.Decision = "not-applied" then ReplayDecision NotApplied
                        else ReplayUnavailable
                    | _ -> ReplayUnavailable
        with _ -> ReplayUnavailable)
    member _.Compare(request: CasRequest) : Decision option = lock gate (fun () ->
        let rec attempt remaining =
            if not active || isNull (box request) || String.IsNullOrWhiteSpace request.OperationId || (history |> List.exists (fun entry -> entry.Record.OperationId = request.OperationId)) then None
            else
                match localHead, calculateAnchorDecision current request.Expected request.Next with
                | Some previous, Some decision when previous.Sequence < Int64.MaxValue ->
                    let record: AnchorRecord.Record = { HostId = current.HostId; InstallId = current.InstallId; OperationId = request.OperationId; KeyId = keyId; Expected = encoded request.Expected; Requested = encoded request.Next; Decision = (if decision = Applied then "applied" else "not-applied"); Sequence = previous.Sequence + 1L; PreviousHash = previous.Hash; ServiceGeneration = serviceGeneration }
                    let bytes = AnchorRecord.encode record
                    let signature = AnchorRecord.sign key bytes
                    match log.Append(record, Array.copy signature) with
                    | Some accepted when not (isNull (box accepted)) && accepted.Previous = previous && validHead accepted.Head && accepted.Head.Sequence = record.Sequence && accepted.Record = record && accepted.Signature = signature ->
                        match log.Read(accepted.Head.Sequence) with
                        | Some confirmed when confirmed = accepted ->
                            if not (decisionCopy.AppendDecision(accepted)) then active <- false; None
                            else
                                match generationCopy.ReadHead(), decisionCopy.ReadDecisions() with
                                | Some head, Some(copyHead, entries) when head = accepted.Head && copyHead = head && entries = history @ [accepted] ->
                                    localHead <- Some head
                                    history <- entries
                                    if decision = Applied then current <- request.Next
                                    Some decision
                                | _ -> active <- false; None
                        | _ -> active <- false; None
                    | None when remaining > 0 ->
                        // A rejected write is a conflict only if the next confirmed decision can be replayed.
                        match log.Read(previous.Sequence + 1L) with
                        | Some other when not (isNull (box other)) && other.Previous = previous && validHead other.Head &&
                                          other.Head.Sequence = previous.Sequence + 1L && not (isNull (box other.Record)) &&
                                          other.Record.Sequence = other.Head.Sequence && other.Record.PreviousHash = previous.Hash &&
                                          other.Record.ServiceGeneration = serviceGeneration && other.Record.OperationId <> request.OperationId &&
                                          not (history |> List.exists (fun entry -> entry.Record.OperationId = other.Record.OperationId)) ->
                            match replay (history @ [other]) with
                            | Some next when decisionCopy.AppendDecision(other) ->
                                match generationCopy.ReadHead(), decisionCopy.ReadDecisions() with
                                | Some head, Some(copyHead, entries) when head = other.Head && copyHead = head && entries = history @ [other] ->
                                    localHead <- Some head
                                    history <- entries
                                    current <- next
                                    attempt (remaining - 1)
                                | _ -> active <- false; None
                            | _ -> active <- false; None
                        | _ -> active <- false; None
                    | _ -> active <- false; None
                | _ -> None
        try attempt 3 with _ -> active <- false; None)
    // Section 2 steps 2-5. Any failure after the observer may have written leaves the operation pending and stops the service.
    member _.Complete(receiptBytes: byte array, receiptSignature: byte array) : CompletionEntry option = lock gate (fun () ->
        try
            match log, decisionCopy with
            | (:? ICompletionLog as completionLog), (:? ICompletionCopy as completionCopy) when
                    active && not (isNull (box receipts)) && not (isNull observerKey) && not (String.IsNullOrWhiteSpace observerKeyId) &&
                    not (isNull receiptBytes) && not (isNull receiptSignature) && receiptSignature.Length = 64 ->
                let bytes = Array.copy receiptBytes
                let signature = Array.copy receiptSignature
                match AnchorRecord.decodeCasReceipt bytes, localHead with
                | Some receipt, Some previous when previous.Sequence < Int64.MaxValue - 1L && receipt.HostId = current.HostId && receipt.ServiceGeneration = serviceGeneration &&
                                                   not (receipted.Contains receipt.OperationId) && not (completed.Contains receipt.OperationId) ->
                    match history |> List.tryFind (fun entry -> entry.Record.OperationId = receipt.OperationId) with
                    | Some decision when decision.Head.Sequence = receipt.DecisionSequence && decision.Head.Hash = receipt.DecisionHash && decision.Record.Decision = receipt.Decision ->
                        // Step 2: without a durable local receipt nothing is sent and the operation stays pending.
                        if not (receipts.Save(receipt.OperationId, bytes, signature)) then None else
                        let expectedProof (proof: AnchorRecord.StorageProof) (head: LogHead) =
                            proof.HostId = current.HostId && proof.OperationId = receipt.OperationId && proof.ReceiptHash = AnchorRecord.receiptEnvelopeHash bytes signature &&
                            proof.Sequence = head.Sequence && proof.PreviousHash = previous.Hash && proof.DecisionSequence = decision.Head.Sequence &&
                            proof.PreviousProofHash = lastProof && proof.ServiceGeneration = serviceGeneration && proof.KeyId = observerKeyId
                        let stop () = active <- false; None
                        // Steps 3-4: the observer appends the receipt and signs the storage proof.
                        let submission = AnchorRecord.sign key (AnchorRecord.encodeReceiptSubmission current.HostId receipt.OperationId (AnchorRecord.receiptEnvelopeHash bytes signature) serviceGeneration keyId)
                        match completionLog.AppendReceipt(bytes, signature, Array.copy submission) with
                        | Some stored when not (isNull (box stored)) && stored.Previous = previous && validHead stored.Head && stored.Head.Sequence = previous.Sequence + 1L &&
                                           stored.Receipt = bytes && stored.ReceiptSignature = signature && stored.ServiceSignature = submission && not (isNull (box stored.Proof)) && expectedProof stored.Proof stored.Head &&
                                           AnchorRecord.verifyStorageProofForKey observerKeyId observerKey (AnchorRecord.encodeStorageProof stored.Proof) stored.ProofSignature ->
                            match completionLog.ReadReceipt(stored.Head.Sequence) with
                            | Some confirmed when confirmed = stored && completionCopy.AppendReceipt(stored) ->
                                match completionCopy.ReadCompletions() with
                                | Some(head, _, _) when head = stored.Head ->
                                    localHead <- Some head
                                    lastProof <- AnchorRecord.storageProofHash stored.Proof
                                    receipted <- receipted.Add receipt.OperationId
                                    // Step 5: the completion entry cites the verified proof; only its confirmed copy completes the operation.
                                    let record: AnchorRecord.Completion = { HostId = current.HostId; OperationId = receipt.OperationId; ProofHash = lastProof; Sequence = head.Sequence + 1L; PreviousHash = head.Hash; ServiceGeneration = serviceGeneration; KeyId = keyId }
                                    let completionSignature = AnchorRecord.sign key (AnchorRecord.encodeCompletion record)
                                    match completionLog.AppendCompletion(record, Array.copy completionSignature) with
                                    | Some entry when not (isNull (box entry)) && entry.Previous = head && validHead entry.Head && entry.Head.Sequence = record.Sequence &&
                                                      entry.Completion = record && entry.CompletionSignature = completionSignature ->
                                        match completionLog.ReadCompletion(entry.Head.Sequence) with
                                        | Some confirmed when confirmed = entry && completionCopy.AppendCompletion(entry) ->
                                            match completionCopy.ReadCompletions() with
                                            | Some(after, _, _) when after = entry.Head ->
                                                localHead <- Some after
                                                completed <- completed.Add receipt.OperationId
                                                Some entry
                                            | _ -> stop ()
                                        | _ -> stop ()
                                    | _ -> stop ()
                                | _ -> stop ()
                            | _ -> stop ()
                        | _ -> stop ()
                    | _ -> None
                | _ -> None
            | _ -> None
        with _ -> active <- false; None)
