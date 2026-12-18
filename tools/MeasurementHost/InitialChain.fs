module MeasurementHost.InitialChain

// In-memory publication and service fixtures only; neither authenticates storage nor enables execution.
open System
open MeasurementHost.AnchorContract
open MeasurementHost.CleanupBarrier

type Snapshot = { Registry: Record option; Barrier: Record option; Stopped: bool }

type internal Fixture(service: FirstState.Fixture, handoff: Bootstrap.Handoff, host: string, install: string, token: string, ?saved: Snapshot) =
    let owner = obj ()
    let mutable stopped = false
    let current () =
        match saved with
        | Some snapshot -> snapshot
        | None ->
            let state = service.Snapshot()
            { Registry = state.InitialRegistry; Barrier = state.InitialBarrier; Stopped = stopped }
    // Reconstructed publishers never adopt an unfinished initialization.
    let mutable live = saved.IsNone
    let validId (s: string) = not (String.IsNullOrWhiteSpace s) && s = s.Trim() && s.Length <= 256
                              && (try System.Text.UTF8Encoding(false, true).GetByteCount(s) |> ignore; true with :? System.Text.EncoderFallbackException -> false)
    let genesis kind = { Sequence = 0L; PreviousHash = ""; Event = Genesis(kind, host, install) }
    let stop () =
        stopped <- true
        live <- false
        service.RequireRestore()
        false
    let guarded action =
        if not live || stopped || not (validId host && validId install && validId token) then false
        elif not (handoff.Owns service) then stop ()
        elif handoff.WhileBothHeld(token, fun () ->
            if service.MatchesIdentity(host, install) && service.CanPublish token && action () then true
            else stop ()) then true
        else stop ()
    member _.Snapshot() = current ()
    member _.PublishRegistry(fault: bool) = guarded (fun () ->
        service.PublishInitial(owner, true, genesis Registry) && not fault)
    member _.PublishBarrier(fault: bool) = guarded (fun () ->
        let local = current ()
        local.Registry = Some (genesis Registry) && service.PublishInitial(owner, false, genesis Barrier) && not fault)
    member _.Activate(fault: string) = guarded (fun () ->
        let local = current ()
        match local.Registry, local.Barrier with
        | Some registry, Some barrier when service.OwnsInitial owner && registry = genesis Registry && barrier = genesis Barrier ->
            let heads = { Host = host; Install = install; Token = token; RegistrySequence = 0L; RegistryHash = recordHash registry
                          BarrierSequence = 0L; BarrierHash = recordHash barrier }
            service.Activate(token, heads, fault) && service.Snapshot().Anchor.Baselines = Some heads
        | _ -> false)
    member _.Crash() = stop () |> ignore

// This coordinator only composes the in-memory fixtures; it does not enable formal runs.
type internal ChainFixture = Fixture
module AutoInit =
    type internal Fixture(service: MeasurementHost.FirstState.Fixture, handoff: MeasurementHost.Bootstrap.Handoff) =
        member _.Run(proof: MeasurementHost.FirstState.Proof, inspection: MeasurementHost.FirstState.Inspection,
                     now: DateTimeOffset, token: string, fault: string) =
            let fail () = service.RequireRestore(); handoff.Crash(); false
            let state = service.Snapshot()
            let pristine = state.State = MeasurementHost.FirstState.Virgin && state.Reservation.IsNone &&
                           state.Anchor.Current = 0 && state.Anchor.Baselines.IsNone && state.Anchor.Operations.IsEmpty &&
                           state.Anchor.RecoveryFence.IsNone && state.UsedNonces.IsEmpty && not state.RestoreRequired &&
                           state.InitialRegistry.IsNone && state.InitialBarrier.IsNone
            let faults = set ["none"; "reservation"; "guard"; "consume"; "confirmation"; "lock"; "registry"; "barrier"; "activation"; "readback"]
            if not (faults.Contains fault) || not (handoff.Owns service) then false
            elif not pristine then
                service.RequireRestoreIfAbandoned()
                service.RequireRestoreIfUnreserved()
                service.RequireRestoreIfActiveLoss(fun () -> not handoff.LocalFilesPresent)
                false
            elif not (handoff.BeginWithFault(token, if fault = "reservation" then "after-reservation" elif fault = "guard" then "after-create" else "none")) then
                if handoff.Reserved token then fail ()
                else service.RequireRestoreIfAbandoned(); service.RequireRestoreIfUnreserved(); false
            elif not (service.ConsumeWithFault(proof, inspection, now, token, if fault = "consume" then MeasurementHost.FirstState.AfterCommit else MeasurementHost.FirstState.NoFault)) then fail ()
            elif not (service.CompleteConsumption(token, if fault = "confirmation" then "crash-after-receipt-store" else "none")) then fail ()
            elif not (handoff.AcquireNormalWithFault(token, (fault = "lock"))) then fail ()
            else
                let chain = ChainFixture(service, handoff, proof.Host, proof.Install, token)
                if not (chain.PublishRegistry((fault = "registry"))) then fail ()
                elif not (chain.PublishBarrier((fault = "barrier"))) then fail ()
                elif not (chain.Activate(if fault = "activation" then "after-decision" else "none")) || fault = "readback" then fail ()
                else
                    let s = service.Snapshot()
                    let local = chain.Snapshot()
                    match s.State, s.Anchor.Baselines, local.Registry, local.Barrier with
                    | MeasurementHost.FirstState.Active t, Some b, Some r, Some c when
                        t = token && b.Host = proof.Host && b.Install = proof.Install && b.Token = token &&
                        b.RegistrySequence = 0L && b.BarrierSequence = 0L &&
                        b.RegistryHash = recordHash r && b.BarrierHash = recordHash c &&
                        not s.RestoreRequired && s.Anchor.RecoveryFence.IsNone && handoff.BothHeld -> true
                    | _ -> fail ()
