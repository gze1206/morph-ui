module MeasurementHost.ObserverGate

open MeasurementHost.AnchorService

type State = { Generation: int64 option; Fenced: bool; Sealed: Set<string> }
let initial = { Generation = None; Fenced = false; Sealed = Set.empty }
let generation (actual: LogHead) (basedOn: LogHead) (number: int64) (state: State) : (State * bool) option = None
let seal (operationId: string) (state: State) : State option = None
let fence (state: State) : State = state
let canDecide (generation: int64) (operationId: string) (state: State) = false
