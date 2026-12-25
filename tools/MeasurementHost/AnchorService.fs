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
    elif current.HostId <> expected.HostId || current.InstallId <> expected.InstallId || next.HostId <> current.HostId || next.InstallId <> current.InstallId || next.Generation <> current.Generation then None
    elif current.Generation = expected.Generation && current.Sequence = expected.Sequence && current.Hash = expected.Hash && expected.Sequence <> Int64.MaxValue && next.Sequence = expected.Sequence + 1L then Some Applied
    else Some NotApplied

// Generation requests are serialized by the log implementation, not the local copy.
type LogHead = { Sequence: int64; Hash: string }
type GenerationEntry = { BasedOn: LogHead; Previous: LogHead; Head: LogHead; Generation: int64; Fenced: bool }
type IGenerationLog =
    abstract Request: LogHead * int64 -> GenerationEntry option
    abstract Read: int64 -> GenerationEntry option
type IGenerationCopy =
    abstract ReadHead: unit -> LogHead option
    abstract Append: GenerationEntry -> bool

type GenerationService(_log: IGenerationLog, _copy: IGenerationCopy) =
    member _.Start(_generation: int64) = false
