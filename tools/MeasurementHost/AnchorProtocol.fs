module MeasurementHost.AnchorProtocol

// In-memory contract fixture only. It provides no authentication, durable storage,
// independent observer, consensus, or authorization for formal execution.
open MeasurementHost.AnchorContract

type internal TestDouble(initial: int) =
    let gate = obj ()
    let mutable current = initial
    let mutable operations: Map<string, Operation> = Map.empty
    let mutable confirmed: Set<string> = Set.empty
    let mutable processEpoch = 0
    let mutable startedEpoch: Map<string, int> = Map.empty
    let valid (r: Request) = not (System.String.IsNullOrWhiteSpace r.Id || System.String.IsNullOrWhiteSpace r.Hash)
    member _.Current = lock gate (fun () -> current)
    member _.Find(id) = lock gate (fun () -> Map.tryFind id operations)
    member _.Restart() = lock gate (fun () -> processEpoch <- processEpoch + 1)
    member _.Unresolved = lock gate (fun () -> operations |> Map.exists (fun id _ -> startedEpoch.[id] <> processEpoch || not (confirmed.Contains id)))
    member _.Prepare(r: Request) = lock gate (fun () ->
        if not (valid r) || operations.ContainsKey r.Id || (operations |> Map.exists (fun id _ -> startedEpoch.[id] <> processEpoch || not (confirmed.Contains id))) then false
        else
            operations <- operations.Add(r.Id, { Request = r; Stage = Prepared; Sealed = false })
            startedEpoch <- startedEpoch.Add(r.Id, processEpoch)
            true)
    member _.Decide(r: Request) = lock gate (fun () ->
        match operations.TryFind r.Id with
        | Some op when op.Request = r && op.Stage = Prepared && not op.Sealed && startedEpoch.[r.Id] = processEpoch ->
            let decision = if current = r.Expected then Applied else NotApplied
            if decision = Applied then current <- r.Next
            operations <- operations.Add(r.Id, { op with Stage = Decided decision; Sealed = decision = NotApplied })
            Some decision
        | _ -> None)
    member _.SealNotApplied(r: Request) = lock gate (fun () ->
        match operations.TryFind r.Id with
        | Some op when op.Request = r && op.Stage = Prepared ->
            operations <- operations.Add(r.Id, { op with Stage = Decided NotApplied; Sealed = true })
            true
        | _ -> false)
    member _.Acknowledge(r: Request) = lock gate (fun () ->
        match operations.TryFind r.Id with
        | Some op when op.Request = r && startedEpoch.[r.Id] = processEpoch ->
            match op.Stage with
            | Decided Applied -> operations <- operations.Add(r.Id, { op with Stage = Receipt Applied }); true
            | _ -> false
        | _ -> false)
    member _.Complete(r: Request, independentEvidence: bool) = lock gate (fun () ->
        match operations.TryFind r.Id with
        | Some op when op.Request = r && op.Stage = Receipt Applied && independentEvidence && startedEpoch.[r.Id] = processEpoch ->
            operations <- operations.Add(r.Id, { op with Stage = Completed Applied }); true
        | _ -> false)
    member _.ConfirmFinalResponse(r: Request) = lock gate (fun () ->
        match operations.TryFind r.Id with
        | Some op when op.Request = r && op.Stage = Completed Applied && startedEpoch.[r.Id] = processEpoch ->
            confirmed <- confirmed.Add r.Id
            true
        | _ -> false)
    interface MeasurementHost.FormalLock.IAnchorStore with
        member _.Read() = raise (System.NotSupportedException("fixture cannot provide a trusted anchor"))
        member this.Prepare(r) = this.Prepare(r)
        member this.Decide(r) = this.Decide(r)
        member this.Acknowledge(r) = this.Acknowledge(r)
        member this.Complete(r, evidence) = this.Complete(r, evidence)
        member this.ConfirmFinalResponse(r) = this.ConfirmFinalResponse(r)
