module MeasurementHost.AnchorContract

type Decision = Applied | NotApplied
type Stage = Prepared | Decided of Decision | Receipt of Decision | Completed of Decision

type Request = { Id: string; Hash: string; Expected: int; Next: int }
type Receipt = { OperationId: string; ResponseHash: string; Issuer: string; Signature: string }
type Evidence = { OperationId: string; ReceiptHash: string; Issuer: string; Signature: string }
type RecoveryAuthorization = { OperationId: string; RequestHash: string; Fence: string; Issuer: string; Signature: string }
type Operation = { Request: Request; Stage: Stage; Sealed: bool; Uncertain: bool; Receipt: Receipt option; Evidence: Evidence option; DecisionDelivered: bool; ReceiptSent: bool }
type Snapshot = { Current: int; Operations: Map<string, Operation>; RecoveryFence: string option }



