module MeasurementHost.ObserverReplayTests

open System
open System.Security.Cryptography
open Xunit
open MeasurementHost.AnchorService
open MeasurementHost.AnchorRecord
open MeasurementHost.ObserverReplay

// GH-164 AC-9: the observer replays signed decisions against the preceding anchor.
[<Fact>]
let ``observer replay rejects a repeated stale applied decision`` () =
    use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
    let next = { initial with Sequence = 1L; Hash = String.replicate 64 "b" }
    let start: LogHead = { Sequence = 1L; Hash = String.replicate 64 "c" }
    let encodeState state = Convert.ToBase64String(encodeAnchorState state)
    let make (previous: LogHead) operation =
        let record: Record = { HostId = "host"; InstallId = "install"; OperationId = operation; KeyId = "service"; Expected = encodeState initial; Requested = encodeState next; Decision = "applied"; Sequence = previous.Sequence + 1L; PreviousHash = previous.Hash; ServiceGeneration = 7L }
        let signature = sign key (encode record)
        let head: LogHead = { Sequence = record.Sequence; Hash = decisionHash record signature }
        { Previous = previous; Head = head; Record = record; Signature = signature }
    let first = make start "one"
    let second = make first.Head "two"
    match replay start initial 7L "service" key [ first ] with
    | Some result -> Assert.Equal(next, result.State); Assert.Equal(first.Head, result.Head)
    | None -> failwith "valid prefix rejected"
    Assert.True((replay start initial 7L "service" key [ first; second ]).IsNone)

    let rebuild (previous: LogHead) (record: Record) =
        let signature = sign key (encode record)
        { Previous = previous; Head = { Sequence = record.Sequence; Hash = decisionHash record signature }; Record = record; Signature = signature }
    let stale = rebuild first.Head { second.Record with Decision = "not-applied" }
    match replay start initial 7L "service" key [ first; stale ] with
    | Some result -> Assert.Equal(next, result.State); Assert.True(result.Operations = set [ "one"; "two" ])
    | None -> failwith "valid not-applied decision rejected"
    let duplicate = rebuild first.Head { second.Record with OperationId = "one"; Decision = "not-applied" }
    Assert.True((replay start initial 7L "service" key [ first; duplicate ]).IsNone)
    let wrongGeneration = rebuild start { first.Record with ServiceGeneration = 8L }
    Assert.True((replay start initial 7L "service" key [ wrongGeneration ]).IsNone)
    let wrongDecision = rebuild start { first.Record with Decision = "not-applied" }
    Assert.True((replay start initial 7L "service" key [ wrongDecision ]).IsNone)
    let damaged = Array.copy first.Signature
    damaged[0] <- damaged[0] ^^^ 1uy
    let tampered = { first with Signature = damaged; Head = { first.Head with Hash = decisionHash first.Record damaged } }
    Assert.True((replay start initial 7L "service" key [ tampered ]).IsNone)
    Assert.True((replay start initial 7L "service" key [ { first with Head = { first.Head with Hash = String.replicate 64 "d" } } ]).IsNone)
    Assert.True((replay start initial 7L "other" key [ first ]).IsNone)

// GH-164 AC-9: a previous generation's operation ID stays consumed after a restart.
[<Fact>]
let ``observer replay carries operation ids across generations`` () =
    use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let state: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 1L; Hash = String.replicate 64 "a"; KeyId = "service" }
    let head: LogHead = { Sequence = 3L; Hash = String.replicate 64 "b" }
    let prior: Replay = { Head = head; State = state; Operations = set [ "used" ] }
    let expected = { state with Sequence = 0L }
    let encodeState value = Convert.ToBase64String(encodeAnchorState value)
    let record: Record = { HostId = "host"; InstallId = "install"; OperationId = "used"; KeyId = "service"; Expected = encodeState expected; Requested = encodeState state; Decision = "not-applied"; Sequence = 4L; PreviousHash = head.Hash; ServiceGeneration = 8L }
    let signature = sign key (encode record)
    let entry: DecisionEntry = { Previous = head; Head = { Sequence = 4L; Hash = decisionHash record signature }; Record = record; Signature = signature }
    Assert.True((replayFrom prior 8L "service" key [entry]).IsNone)
    let newRecord = { record with OperationId = "new" }
    let newSignature = sign key (encode newRecord)
    let newEntry = { entry with Record = newRecord; Signature = newSignature; Head = { entry.Head with Hash = decisionHash newRecord newSignature } }
    match replayFrom prior 8L "service" key [newEntry] with
    | Some result -> Assert.True(result.Operations = set [ "used"; "new" ])
    | None -> failwith "new operation rejected"
    match replayFrom prior 8L "service" key [] with
    | Some result -> Assert.True(result.Operations = prior.Operations)
    | None -> failwith "empty segment rejected"

// GH-164 AC-9: a signed not-applied decision must be accepted when the expected anchor is stale.
[<Fact>]
let ``observer replay accepts signed not applied`` () =
    use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let current: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 1L; Hash = String.replicate 64 "a"; KeyId = "service" }
    let expected = { current with Sequence = 0L }
    let head: LogHead = { Sequence = 3L; Hash = String.replicate 64 "b" }
    let state value = Convert.ToBase64String(encodeAnchorState value)
    let record: Record = { HostId = "host"; InstallId = "install"; OperationId = "op"; KeyId = "service"; Expected = state expected; Requested = state current; Decision = "not-applied"; Sequence = 4L; PreviousHash = head.Hash; ServiceGeneration = 8L }
    let signature = sign key (encode record)
    let entry: DecisionEntry = { Previous = head; Head = { Sequence = 4L; Hash = decisionHash record signature }; Record = record; Signature = signature }
    let result = replay head current 8L "service" key [entry]
    Assert.True(result.IsSome)
    Assert.Equal(current, result.Value.State)
