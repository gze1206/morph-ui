module MeasurementHost.AnchorContract

type Decision = Applied | NotApplied
type Stage = Prepared | Decided of Decision | Receipt of Decision | Completed of Decision

type Request = { Id: string; Hash: string; Expected: int; Next: int }
type Operation = { Request: Request; Stage: Stage; Sealed: bool }


