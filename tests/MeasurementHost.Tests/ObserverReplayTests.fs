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

