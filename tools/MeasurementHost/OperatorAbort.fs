module MeasurementHost.OperatorAbort

open System
open FormalRunner

let schema = "gh164-formal-stop-v2"
let reason = "operator-abort"

type Record = {
    Schema: string; Reason: string; PlanId: string; RunId: string; HostId: string; InstallId: string
    OperatorId: string; ApproverId: string; ApprovalReference: string; EvidenceSha256: string
    RequestedUtc: DateTimeOffset; ApprovalExpiryUtc: DateTimeOffset; Signature: string
}

type Snapshot = { Published: Map<string, byte array>; Stopped: Set<string> }

let internal sign (record: Record) = record
let serialize (_: Record) : Result<byte array, Error> = Error InvalidInput
let parse (_: byte array) : Result<Record, Error> = Error InvalidInput
let read (_: byte array) (_: byte array) : Result<Record, Error> = Error InvalidInput

type internal Fixture private (anchor: MeasurementHost.AnchorProtocol.TestDouble, recovery: MeasurementHost.Recovery.Fixture, saved: Snapshot option) =
    new(anchor, recovery) = Fixture(anchor, recovery, None)
    static member Restore(anchor, recovery, saved: Snapshot) = Fixture(anchor, recovery, Some saved)
    member _.Abort(_operatorId: string, _record: Record, _evidence: byte array, _childExited: bool, _now: DateTimeOffset, _fault: string) = false
    member _.CanStartChild(_runId: string) = false
    member _.Snapshot() = { Published = Map.empty; Stopped = Set.empty }
