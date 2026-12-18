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
