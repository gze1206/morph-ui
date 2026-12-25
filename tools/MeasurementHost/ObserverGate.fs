module MeasurementHost.ObserverGate

open System
open MeasurementHost.AnchorService

// This pure gate does not append entries or make state durable.
type State = { Generation: int64 option; UsedGenerations: Set<int64>; Fenced: bool; Sealed: Set<string>; Decided: Set<string> }
let initial = { Generation = None; UsedGenerations = Set.empty; Fenced = false; Sealed = Set.empty; Decided = Set.empty }
let private validHead (head: LogHead) =
    not (isNull (box head)) && head.Sequence >= 0L && not (isNull head.Hash) && head.Hash.Length = 64 &&
    (head.Hash |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
let generation (actual: LogHead) (basedOn: LogHead) (number: int64) (state: State) : (State * bool) option =
    if isNull (box state) || state.Fenced || number <= 0L || not (validHead actual && validHead basedOn) then None
    elif actual <> basedOn then Some ({ state with Fenced = true }, true)
    elif state.UsedGenerations.Contains number then None
    else Some ({ state with Generation = Some number; UsedGenerations = state.UsedGenerations.Add number }, false)
let seal (operationId: string) (state: State) : State option =
    if isNull (box state) || state.Fenced || String.IsNullOrWhiteSpace operationId || state.Sealed.Contains operationId || state.Decided.Contains operationId then None
    else Some { state with Sealed = state.Sealed.Add operationId }
let fence (state: State) : State = { state with Fenced = true }
let canDecide (generation: int64) (operationId: string) (state: State) =
    not (isNull (box state)) && not state.Fenced && state.Generation = Some generation &&
    not (String.IsNullOrWhiteSpace operationId) && not (state.Sealed.Contains operationId) && not (state.Decided.Contains operationId)
let decide (generation: int64) (operationId: string) (state: State) =
    if canDecide generation operationId state then Some { state with Decided = state.Decided.Add operationId } else None
