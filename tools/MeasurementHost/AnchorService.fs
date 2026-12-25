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
    elif current.Generation <> expected.Generation || current.Sequence <> expected.Sequence || current.Hash <> expected.Hash then Some NotApplied
    elif next.Generation <> expected.Generation then None
    elif expected.Sequence <> Int64.MaxValue && next.Sequence = expected.Sequence + 1L then Some Applied
    else Some NotApplied

// Generation requests are serialized by the log implementation, not the local copy.
type LogHead = { Sequence: int64; Hash: string }
type GenerationEntry = { BasedOn: LogHead; Previous: LogHead; Head: LogHead; Generation: int64; Fenced: bool }
type DecisionEntry = { Previous: LogHead; Head: LogHead; Record: AnchorRecord.Record; Signature: byte array }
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
                        stored && not entry.Fenced
                    | _ -> false
                | _ -> false
            | _ -> false
        with _ -> false)

// The decision log remains an injected test boundary until the observer unit.
type CasRequest = { OperationId: string; Expected: AnchorRecord.AnchorState; Next: AnchorRecord.AnchorState }
type IDecisionLog =
    abstract Append: AnchorRecord.Record * byte array -> DecisionEntry option
    abstract Read: int64 -> DecisionEntry option
type RefusingDecisionLog() =
    interface IDecisionLog with
        member _.Append(_, _) = None
        member _.Read(_) = None

type DecisionService(_generation: GenerationService, _generationCopy: IGenerationCopy, _decisionCopy: IDecisionCopy, _log: IDecisionLog, _initial: AnchorRecord.AnchorState, _key: System.Security.Cryptography.ECDsa, _keyId: string) =
    member _.Start(_generationId: int64) = false
    member _.Compare(_request: CasRequest) : Decision option = None
