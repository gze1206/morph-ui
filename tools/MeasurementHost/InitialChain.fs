module MeasurementHost.InitialChain

// In-memory publication and service fixtures only; neither authenticates storage nor enables execution.
open System
open MeasurementHost.AnchorContract
open MeasurementHost.CleanupBarrier

type Snapshot = { Registry: Record option; Barrier: Record option; Stopped: bool }

type internal Fixture(service: FirstState.Fixture, handoff: Bootstrap.Handoff, host: string, install: string, token: string, ?saved: Snapshot) =
    let mutable local = saved |> Option.defaultValue { Registry = None; Barrier = None; Stopped = false }
    // Reconstructed publishers never adopt an unfinished initialization.
    let mutable live = saved.IsNone
    let validId (s: string) = not (String.IsNullOrWhiteSpace s) && s = s.Trim() && s.Length <= 256
                              && (try System.Text.UTF8Encoding(false, true).GetByteCount(s) |> ignore; true with :? System.Text.EncoderFallbackException -> false)
    let genesis kind = { Sequence = 0L; PreviousHash = ""; Event = Genesis(kind, host, install) }
    let stop () =
        local <- { local with Stopped = true }
        live <- false
        service.RequireRestore()
        false
    let guarded action =
        if not live || local.Stopped || not (validId host && validId install && validId token) then false
        elif not (handoff.Owns service) || not (service.MatchesIdentity(host, install)) then stop ()
        elif not (handoff.WhileBothHeld(token, fun () -> service.CanPublish token && action ())) then stop ()
        else true
    member _.Snapshot() = local
    member _.PublishRegistry(fault: bool) = guarded (fun () ->
        if local.Registry.IsSome || local.Barrier.IsSome then false
        else
            local <- { local with Registry = Some (genesis Registry) }
            not fault)
    member _.PublishBarrier(fault: bool) = guarded (fun () ->
        if local.Registry <> Some (genesis Registry) || local.Barrier.IsSome then false
        else
            local <- { local with Barrier = Some (genesis Barrier) }
            not fault)
    member _.Activate(fault: string) = guarded (fun () ->
        match local.Registry, local.Barrier with
        | Some registry, Some barrier when registry = genesis Registry && barrier = genesis Barrier ->
            let heads = { Host = host; Install = install; Token = token; RegistrySequence = 0L; RegistryHash = recordHash registry
                          BarrierSequence = 0L; BarrierHash = recordHash barrier }
            service.Activate(token, heads, fault) && service.Snapshot().Anchor.Baselines = Some heads
        | _ -> false)
    member _.Crash() = stop () |> ignore
