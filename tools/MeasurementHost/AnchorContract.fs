module MeasurementHost.AnchorContract

type Decision = Applied | NotApplied
type Stage = Prepared | Decided of Decision | Receipt of Decision | Completed of Decision

type Request = { Id: string; Hash: string; Expected: int; Next: int }
type Receipt = { OperationId: string; ResponseHash: string; Issuer: string; Signature: string }
type Evidence = { OperationId: string; ReceiptHash: string; Issuer: string; Signature: string }
type RecoveryAuthorization = { OperationId: string; RequestHash: string; Fence: string; Issuer: string; Signature: string }
type Operation = { Request: Request; Stage: Stage; Sealed: bool; Receipt: Receipt option; Evidence: Evidence option }
type Baselines = { Host: string; Install: string; Token: string; RegistrySequence: int64; RegistryHash: string; BarrierSequence: int64; BarrierHash: string }
type RegistryUpdate = { Host: string; Install: string; PreviousSequence: int64; PreviousHash: string; Sequence: int64; Hash: string }
type ReleaseEvidence = { GuardIdentity: string; GuardIdentityValid: bool; RemovalApproved: bool; GuardRemoved: bool; ParentFlushed: bool; NormalLockHeld: bool; AccessHeld: bool; DescendantsEnded: bool; CompletionReviewed: bool }
type Snapshot = { Current: int; Operations: Map<string, Operation>; RecoveryFence: string option; RecoveryFenceGeneration: int64; ServiceGeneration: int64; Baselines: Baselines option; InitialRequests: Set<string>; RegistryRequests: Set<string>; RecoveredOperations: Set<string>; RecoveryApplied: bool; RecoveryCompleted: bool; RecoverySuspended: bool; RestoreRequired: bool; RecoveryHead: string; RecoveryIds: Set<string>; RecoveryReleaseHash: string }
