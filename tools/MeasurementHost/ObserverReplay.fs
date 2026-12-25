module MeasurementHost.ObserverReplay

open System
open System.Security.Cryptography
open System.Text
open MeasurementHost.AnchorService
open MeasurementHost.AnchorContract
open MeasurementHost.AnchorRecord

// This replays a decision-only segment after a caller-supplied trusted head.
type Replay = { Head: LogHead; State: AnchorState; Operations: Set<string> }
let decisionHash (record: Record) (signature: byte array) =
    let domain = Encoding.UTF8.GetBytes("morph-ui.gh-164.observer-decision.v1\000")
    Array.concat [ domain; encode record; signature ] |> SHA256.HashData |> Convert.ToHexString |> fun s -> s.ToLowerInvariant()

let private decodeState (value: string) =
    try
        let bytes = Convert.FromBase64String value
        if Convert.ToBase64String bytes <> value then None else decodeAnchorState bytes
    with _ -> None

let private validHead (head: LogHead) =
    not (isNull (box head)) && head.Sequence >= 0L && not (isNull head.Hash) && head.Hash.Length = 64 &&
    (head.Hash |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))

let replay (head: LogHead) (initial: AnchorState) (generation: int64) (keyId: string) (key: ECDsa) (entries: DecisionEntry list) : Replay option =
    try
        if not (validHead head) || generation <= 0L || String.IsNullOrWhiteSpace keyId || isNull key || isNull (box entries) ||
           (encodeAnchorState initial |> decodeAnchorState) <> Some initial then None else
        let mutable state = initial
        let mutable previous = head
        let mutable operations = Set.empty
        let mutable valid = true
        for entry in entries do
            if isNull (box entry) || isNull (box entry.Record) || isNull entry.Signature then valid <- false
            else
                let record = entry.Record
                let bytes = encode record
                let signatureValid = verifyForKey keyId key bytes entry.Signature
                let chained = validHead entry.Head && previous.Sequence < Int64.MaxValue && entry.Previous = previous &&
                              record.Sequence = previous.Sequence + 1L && record.PreviousHash = previous.Hash &&
                              entry.Head.Sequence = record.Sequence && entry.Head.Hash = decisionHash record entry.Signature
                if not signatureValid || not chained || record.ServiceGeneration <> generation || operations.Contains record.OperationId ||
                   record.HostId <> state.HostId || record.InstallId <> state.InstallId then valid <- false
                else
                    match decodeState record.Expected, decodeState record.Requested with
                    | Some expected, Some requested ->
                        match calculateAnchorDecision state expected requested, record.Decision with
                        | Some Applied, "applied" -> state <- requested
                        | Some NotApplied, "not-applied" -> ()
                        | _ -> valid <- false
                    | _ -> valid <- false
                operations <- operations.Add record.OperationId
                previous <- entry.Head
        if valid then Some { Head = previous; State = state; Operations = operations } else None
    with _ -> None

let replayFrom (previous: Replay) (generation: int64) (keyId: string) (key: ECDsa) (entries: DecisionEntry list) =
    try
        if isNull (box previous) || isNull (box previous.Operations) || (previous.Operations |> Set.exists String.IsNullOrWhiteSpace) then None else
        match replay previous.Head previous.State generation keyId key entries with
        | Some result when Set.intersect previous.Operations result.Operations |> Set.isEmpty ->
            Some { result with Operations = Set.union previous.Operations result.Operations }
        | _ -> None
    with _ -> None
