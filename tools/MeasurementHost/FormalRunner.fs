module FormalRunner

open System

type Error = InvalidInput | EvidenceConflict
let errorCode = function InvalidInput -> "invalid-input" | EvidenceConflict -> "evidence-conflict"
type StopReason = CleanupUnconfirmed | FixedInputChanged | PrivateEvidence
type InvalidReason = ProcessFailed | CollectorInvalid | FrameMismatch | IsolationChanged | FixedInputMismatch
type Validity = Valid | Invalid of InvalidReason
type Evidence = { Validity: Validity; Stop: StopReason option; Consistent: bool }
type Attempt = { Marker: bool; Samples: bool; Evidence: Evidence option }
type AttemptState = Absent | Finished of Evidence
type Decision = PermanentStop of StopReason | Pause | Complete | Defer | StartNext
type Run = { Started: DateTimeOffset; Ended: DateTimeOffset option }

let permutation groups attempt =
    if List.length groups <> 3 || (Set.ofList groups).Count <> 3 || List.exists (fun g -> String.IsNullOrWhiteSpace g || g <> g.Trim()) groups || attempt < 0 then Error InvalidInput
    else
        let orders = [|[|0;1;2|];[|0;2;1|];[|1;0;2|];[|1;2;0|];[|2;0;1|];[|2;1;0|]|]
        let source = List.toArray groups
        Ok (orders[attempt % 6] |> Array.map (fun i -> source[i]) |> Array.toList)

let classifyAttempt attempt =
    match attempt.Marker, attempt.Samples, attempt.Evidence with
    | false, false, None -> Ok Absent
    | true, true, Some evidence when evidence.Consistent -> Ok (Finished evidence)
    | _ -> Error EvidenceConflict

let decide target maximum limit (attempts: Evidence list) stopped complete =
    if target <= 0 || maximum < target || limit < 0 then Error InvalidInput
    elif complete && Option.isSome stopped then Error EvidenceConflict
    elif attempts |> List.exists (fun x -> not x.Consistent) then Error EvidenceConflict
    else
        let mutable valid = 0
        let mutable terminal = false
        let mutable conflict = false
        for e in attempts do
            if terminal then conflict <- true
            if e.Validity = Valid then valid <- valid + 1
            if e.Stop.IsSome || valid >= target then terminal <- true
        let stops = attempts |> List.choose (fun e -> e.Stop) |> List.distinct
        if attempts.Length > maximum || conflict || stops.Length > 1 || (stopped.IsSome && stops |> List.exists ((<>) stopped.Value)) then Error EvidenceConflict
        elif complete && (stops.Length > 0 || (valid < target && attempts.Length < maximum)) then Error EvidenceConflict
        else
            match stopped, stops with
            | Some reason, _ | None, [reason] -> Ok (PermanentStop reason)
            | _ when valid >= target -> Ok Complete
            | _ when attempts.Length >= maximum -> Ok Defer
            | _ when complete -> Error EvidenceConflict
            | _ when limit = 0 -> Ok Pause
            | _ -> Ok StartNext

let newRunInterval hasGlobalLock minutes now (runs: Run list) =
    if minutes < 0 then Error InvalidInput
    elif not hasGlobalLock then Error EvidenceConflict
    else
        let sorted = runs |> List.sortBy (fun run -> run.Started)
        let duplicate = sorted |> List.pairwise |> List.exists (fun (a,b) -> a.Started = b.Started)
        let invalid = sorted |> List.exists (fun r -> r.Ended.IsNone || r.Ended.Value < r.Started || r.Started >= now || r.Ended.Value > now)
        let badHistory = sorted |> List.pairwise |> List.exists (fun (a,b) -> a.Ended.IsSome && b.Started - a.Ended.Value < TimeSpan.FromMinutes(float minutes))
        if duplicate || invalid || badHistory then Error EvidenceConflict
        else
            match List.tryLast sorted with
            | Some previous when now - previous.Ended.Value < TimeSpan.FromMinutes(float minutes) -> Error EvidenceConflict
            | _ -> Ok ()

// The caller supplies independently checked identity, hashes, and completion-list equality.
let recover (attempts: (int * Attempt) list) (stopped: StopReason option) complete completionMatches hasUnknown =
    if hasUnknown || (complete && (not completionMatches || stopped.IsSome)) then Error EvidenceConflict
    else
        let ordered = attempts |> List.sortBy fst
        if ordered |> List.mapi (fun i (index, _) -> i = index) |> List.exists not then Error EvidenceConflict
        else
            let classified = ordered |> List.map (snd >> classifyAttempt)
            if classified |> List.exists (function Error _ | Ok Absent -> true | _ -> false) then Error EvidenceConflict
            else
                let evidence = classified |> List.choose (function Ok (Finished e) -> Some e | _ -> None)
                let stops = evidence |> List.choose (fun e -> e.Stop) |> List.distinct
                if stops.Length > 1 || (stopped.IsSome && stops |> List.exists ((<>) stopped.Value)) || (complete && not stops.IsEmpty) then Error EvidenceConflict
                else Ok evidence

