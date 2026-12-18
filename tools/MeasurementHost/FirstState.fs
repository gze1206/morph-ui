namespace MeasurementHost

module FirstState =

    // In-memory fixture only. It does not establish real identity, history, ACLs or durability.
    open System
    open System.Security.Cryptography
    open System.Text
    open MeasurementHost.AnchorContract
    open MeasurementHost.AnchorProtocol

    type Proof = {
        Id: string; Host: string; Install: string; Scopes: Set<string>; History: int
        Issued: DateTimeOffset; Expires: DateTimeOffset; Nonce: string; InspectionHash: string
        Issuer: string; Signature: string
    }
    type Inspection = {
        CompleteHistory: bool; CompleteScopes: bool; NoPriorInstall: bool; NoLoss: bool
        AccessHeld: bool; GuardHeld: bool; NormalLockAbsent: bool; RegistryAbsent: bool; ClockTrusted: bool; NotRevoked: bool
        CurrentHash: string
    }
    type State = Virgin | Initializing of string | Active of string
    type Reservation = { Token: string; Host: string; Install: string }
    type Snapshot = {
        Anchor: MeasurementHost.AnchorContract.Snapshot; State: State; Reservation: Reservation option
        UsedNonces: Set<string>; History: int; RestoreRequired: bool
        InitialRegistry: MeasurementHost.CleanupBarrier.Record option; InitialBarrier: MeasurementHost.CleanupBarrier.Record option
    }
    type Fault = NoFault | ConfirmedNotApplied | BeforeCommit | AfterPrepare | AfterDecision | AfterCommit

    let private signature (p: Proof) =
        let fields = [ p.Id; p.Host; p.Install; string p.Scopes.Count ] @ Set.toList p.Scopes @ [ string p.History; p.Issued.ToString("O"); p.Expires.ToString("O"); p.Nonce; p.InspectionHash; p.Issuer ]
        let bytes = fields |> List.map (fun x -> string (Encoding.UTF8.GetByteCount x) + ":" + x) |> String.concat "" |> Encoding.UTF8.GetBytes
        use mac = new HMACSHA256(Encoding.UTF8.GetBytes "first-state-fixture-key")
        mac.ComputeHash bytes |> Convert.ToHexString

    let internal sign (p: Proof) = { p with Signature = signature p }

    // A shared service object represents one authority across runner restarts.
    type internal Service(initial: Snapshot) =
        let gate = obj()
        let mutable state = initial
        member val InitialOwner: obj option = None with get, set
        member _.Gate = gate
        member _.State with get() = state and set value = state <- value
        member val BeforeConsume: unit -> unit = ignore with get, set
        member val BeforeFence: unit -> unit = ignore with get, set

    type internal Fixture(host: string, install: string, scopes: Set<string>, history: int, ?saved: Snapshot, ?service: Service) =
        let initial = saved |> Option.defaultWith (fun () ->
            { Anchor = TestDouble(0).Snapshot(); State = Virgin; Reservation = None
              UsedNonces = Set.empty; History = history; RestoreRequired = false; InitialRegistry = None; InitialBarrier = None })
        let initial = if saved.IsSome && not initial.Anchor.Operations.IsEmpty then { initial with RestoreRequired = true } else initial
        let shared = service |> Option.defaultWith (fun () -> Service(initial))
        let gate = shared.Gate
        // A reservation cannot be adopted after a process restart or lost response.
        let mutable liveReservation = false
        // This handle is intentionally process-local: restored snapshots cannot resume a CAS.
        let mutable inFlight: (TestDouble * Request) option = None
        let mutable confirmationService: TestDouble option = None
        member _.Attach() = Fixture(host, install, scopes, history, service = shared)
        member _.TryServiceGate() =
            let acquired = System.Threading.Monitor.TryEnter(gate)
            if acquired then System.Threading.Monitor.Exit(gate)
            acquired
        member _.BeforeConsume with set value = shared.BeforeConsume <- value
        member _.BeforeFence with set value = shared.BeforeFence <- value
        member _.Snapshot() = lock gate (fun () -> shared.State)
        member _.FinalConfirmationCount = lock gate (fun () -> confirmationService |> Option.map _.ConfirmationCount |> Option.defaultValue 0)
        member _.ReserveWithFault(token: string, fault: Fault) = lock gate (fun () ->
            if String.IsNullOrWhiteSpace token || shared.State.Reservation.IsSome || shared.State.Anchor.Operations.Count <> 0 || shared.State.Anchor.RecoveryFence.IsSome || shared.State.State <> Virgin || shared.State.RestoreRequired then false
            elif fault = ConfirmedNotApplied then false
            elif fault = BeforeCommit then
                shared.State <- { shared.State with RestoreRequired = true }
                false
            else
                shared.State <- { shared.State with Reservation = Some { Token = token; Host = host; Install = install }; RestoreRequired = fault <> NoFault }
                liveReservation <- fault = NoFault
                fault = NoFault)
        member this.Reserve(token: string) = this.ReserveWithFault(token, NoFault)
        member _.FenceReservation(token: string, authorization: RecoveryAuthorization) = lock gate (fun () ->
            let validState = shared.State.State = Virgin || shared.State.State = Initializing token
            if not validState || shared.State.Reservation <> Some { Token = token; Host = host; Install = install }
               || shared.State.Anchor.RecoveryFence.IsSome then false
            else
                let request = { Id = token; Hash = sprintf "%A" (host, install, token); Expected = 0; Next = 1 }
                shared.BeforeFence()
                let service = TestDouble.Restore(shared.State.Anchor)
                if not (service.FenceReservation(request, authorization)) then false
                else
                    shared.State <- { shared.State with Anchor = service.Snapshot() }
                    liveReservation <- false
                    true)
        member _.ChangeHistory(value: int) = lock gate (fun () -> shared.State <- { shared.State with History = value })
        member _.ConsumeWithFault(proof: Proof, inspection: Inspection, now: DateTimeOffset, token: string, fault: Fault) = lock gate (fun () ->
            let nonempty x = not (String.IsNullOrWhiteSpace x)
            let validRequest =
                nonempty proof.Id && nonempty proof.Host && nonempty proof.Install && nonempty proof.Nonce && nonempty proof.InspectionHash &&
                proof.Host = host && proof.Install = install && proof.Scopes = scopes && not (Set.isEmpty scopes) && Set.forall nonempty scopes &&
                proof.Issuer = "fixture-installer" && proof.Signature = signature proof &&
                proof.Issued <= now && now < proof.Expires && proof.Expires > proof.Issued &&
                proof.Expires - proof.Issued <= TimeSpan.FromMinutes(15.0) && not (shared.State.UsedNonces.Contains proof.Nonce) &&
                shared.State.State = Virgin && liveReservation && not shared.State.RestoreRequired &&
                shared.State.Reservation = Some { Token = token; Host = host; Install = install } && shared.State.Anchor.Operations.IsEmpty && shared.State.Anchor.RecoveryFence.IsNone
            let validInspection =
                proof.History = shared.State.History && inspection.ClockTrusted && inspection.NotRevoked && inspection.CompleteHistory &&
                inspection.CompleteScopes && inspection.NoPriorInstall && inspection.NoLoss && inspection.AccessHeld && inspection.GuardHeld &&
                inspection.NormalLockAbsent && inspection.RegistryAbsent && inspection.CurrentHash = proof.InspectionHash
            if not validRequest then false
            elif not validInspection then
                shared.State <- { shared.State with RestoreRequired = true }
                liveReservation <- false
                false
            elif fault = BeforeCommit then
                liveReservation <- false
                false
            else
                shared.BeforeConsume()
                // Prepare and decide on a detached snapshot; publish all fields as one fixture transaction.
                let candidate = TestDouble.Restore(shared.State.Anchor)
                let request = { Id = proof.Id; Hash = signature proof; Expected = 0; Next = 1 }
                if not (candidate.Prepare request) then false
                elif fault = AfterPrepare then liveReservation <- false; false
                elif candidate.Decide request <> Some Applied then false
                elif fault = AfterDecision then liveReservation <- false; false
                else
                    shared.State <- { shared.State with Anchor = candidate.Snapshot(); UsedNonces = shared.State.UsedNonces.Add proof.Nonce; State = Initializing token }
                    if fault = AfterCommit then liveReservation <- false
                    else
                        candidate.SetStorageSink(fun anchor -> shared.State <- { shared.State with Anchor = anchor })
                        inFlight <- Some (candidate, request)
                        confirmationService <- Some candidate
                    fault = NoFault)
        member this.Consume(proof: Proof, inspection: Inspection, now: DateTimeOffset, token: string) =
            this.ConsumeWithFault(proof, inspection, now, token, NoFault)






        // Fault names represent observed fixture boundaries, not actual durable storage.
        member _.CompleteConsumption(token: string, fault: string) = lock gate (fun () ->
            let allowed = Set.ofList [ "none"; "before-decision-delivery"; "before-receipt"; "receipt-lost"; "before-completion"; "completion-lost"; "before-final-confirmation"; "crash-after-receipt-store"; "crash-after-completion-store" ]
            match inFlight with
            | Some (service, request) when allowed.Contains fault && liveReservation && not shared.State.RestoreRequired && shared.State.Anchor.RecoveryFence.IsNone && shared.State.State = Initializing token && shared.State.Reservation |> Option.exists (fun r -> r.Token = token) ->
                let persist () = shared.State <- { shared.State with Anchor = service.Snapshot() }
                let fail () =
                    persist ()
                    shared.State <- { shared.State with RestoreRequired = true }
                    liveReservation <- false
                    inFlight <- None
                    false
                let crash () =
                    liveReservation <- false
                    inFlight <- None
                    false
                let issuer = FixtureIssuer()
                let receipt = issuer.IssueReceipt request
                if fault = "before-decision-delivery" || not (service.DeliverDecision request) then fail ()
                elif fault = "before-receipt" || not (service.SendReceipt request) then fail ()
                elif fault = "receipt-lost" then service.AcknowledgeLostResponse(request, receipt) |> ignore; fail ()
                elif not (service.Acknowledge(request, receipt, true)) then fail ()
                elif fault = "crash-after-receipt-store" then crash ()
                elif fault = "before-completion" then fail ()
                elif fault = "completion-lost" then service.CompleteLostResponse(request, issuer.IssueEvidence receipt) |> ignore; fail ()
                elif not (service.Complete(request, issuer.IssueEvidence receipt, true)) then fail ()
                elif fault = "crash-after-completion-store" then crash ()
                elif fault = "before-final-confirmation" || not (service.ConfirmFinalResponse request) then fail ()
                else
                    persist ()
                    inFlight <- None
                    true
            | _ -> false)

        // Shared publication state belongs to the fixture service, not a runner instance.
        member _.PublishInitial(owner: obj, registry: bool, record: MeasurementHost.CleanupBarrier.Record) = lock gate (fun () ->
            let owns = shared.InitialOwner |> Option.exists (fun existing -> obj.ReferenceEquals(existing, owner))
            if registry && shared.InitialOwner.IsNone && shared.State.InitialRegistry.IsNone && shared.State.InitialBarrier.IsNone then
                shared.InitialOwner <- Some owner
                shared.State <- { shared.State with InitialRegistry = Some record }
                true
            elif not registry && owns && shared.State.InitialRegistry.IsSome && shared.State.InitialBarrier.IsNone then
                shared.State <- { shared.State with InitialBarrier = Some record }
                true
            else false)
        member _.OwnsInitial(owner: obj) = lock gate (fun () ->
            shared.InitialOwner |> Option.exists (fun existing -> obj.ReferenceEquals(existing, owner)))
        // Test-only corruption hook models a changed original without authorizing repair.
        member _.InjectInitial(registry, barrier) = lock gate (fun () ->
            shared.State <- { shared.State with InitialRegistry = registry; InitialBarrier = barrier })
        member _.CanPublish(token: string) = lock gate (fun () ->
            liveReservation && inFlight.IsNone && not shared.State.RestoreRequired && shared.State.Anchor.RecoveryFence.IsNone
            && shared.State.State = Initializing token && shared.State.Reservation = Some { Token = token; Host = host; Install = install }
            && (confirmationService |> Option.exists (fun c -> c.ConfirmationCount = 1)))
        member _.MatchesIdentity(h: string, i: string) = h = host && i = install
        member _.RequireRestore() = lock gate (fun () ->
            shared.State <- { shared.State with RestoreRequired = true }
            liveReservation <- false)

        // This activation is a fixture transaction, not an implementation of the protected service.
        member _.Activate(token: string, baselines: Baselines, fault: string) = lock gate (fun () ->
            let faults = set [ "none"; "after-prepare"; "after-decision"; "decision-lost"; "receipt-lost"; "completion-lost"; "before-final"; "after-final" ]
            match confirmationService with
            | Some service when faults.Contains fault && liveReservation && inFlight.IsNone && not shared.State.RestoreRequired
                                && shared.State.Anchor.RecoveryFence.IsNone && shared.State.State = Initializing token
                                && shared.State.Reservation = Some { Token = token; Host = host; Install = install }
                                && baselines.Host = host && baselines.Install = install && baselines.Token = token
                                && baselines.RegistrySequence = 0L && baselines.BarrierSequence = 0L
                                && service.ConfirmationCount = 1 ->
                let r = { Id = "activate-" + token; Hash = baselineRequestHash baselines; Expected = 1; Next = 2 }
                let fail () =
                    shared.State <- { shared.State with Anchor = service.Snapshot(); RestoreRequired = true }
                    liveReservation <- false
                    false
                if not (service.PrepareInitial r) then fail ()
                elif fault = "after-prepare" then fail ()
                elif service.DecideInitial(r, baselines) <> Some Applied then fail ()
                else
                    // State and both heads are published as a single fixture transaction.
                    shared.State <- { shared.State with Anchor = service.Snapshot(); State = Active token }
                    let issuer = FixtureIssuer()
                    let receipt = issuer.IssueReceipt r
                    if fault = "after-decision" || fault = "decision-lost" || not (service.DeliverDecision r) then fail ()
                    elif not (service.SendReceipt r) then fail ()
                    elif fault = "receipt-lost" then service.AcknowledgeLostResponse(r, receipt) |> ignore; fail ()
                    elif not (service.Acknowledge(r, receipt, true)) then fail ()
                    elif fault = "completion-lost" then service.CompleteLostResponse(r, issuer.IssueEvidence receipt) |> ignore; fail ()
                    elif not (service.Complete(r, issuer.IssueEvidence receipt, true)) then fail ()
                    elif fault = "before-final" || not (service.ConfirmFinalResponse r) then fail ()
                    elif fault = "after-final" then fail ()
                    else shared.State <- { shared.State with Anchor = service.Snapshot() }; true
            | _ -> false)

module Bootstrap =
    open System
    open System.IO
    open System.Runtime.InteropServices

    [<DllImport("libc", SetLastError = true, EntryPoint = "flock")>]
    extern int private flock(int fd, int operation)

    // Isolated fixture only. It does not validate file identity, ACLs or durability.
    let private createHeld path injectBeforeLock =
        let file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None)
        try
            if injectBeforeLock then raise (IOException("injected crash after exclusive create"))
            if OperatingSystem.IsLinux() && flock(file.SafeFileHandle.DangerousGetHandle().ToInt32(), 6) <> 0 then
                raise (IOException("exclusive lock unavailable"))
            file.Flush(true)
            file
        with _ ->
            file.Dispose()
            reraise()

    type internal Handoff(service: FirstState.Fixture, guardPath: string, lockPath: string) =
        let gate = obj ()
        let mutable guard: FileStream option = None
        let mutable normal: FileStream option = None
        let mutable token: string option = None
        let mutable failed = false
        member _.BeginWithFault(value: string, fault: string) = lock gate (fun () ->
            if not (Set.contains fault (set [ "none"; "after-reservation"; "after-create"; "guard-created-before-lock" ])) || failed || token.IsSome || File.Exists guardPath || File.Exists lockPath then false
            elif not (service.Reserve value) then false
            else
                token <- Some value
                if fault = "after-reservation" then failed <- true; false
                else
                    try
                        guard <- Some (createHeld guardPath (fault = "guard-created-before-lock"))
                        if fault = "after-create" then
                            guard.Value.Dispose()
                            guard <- None
                            failed <- true
                            false
                        else true
                    with _ -> failed <- true; false)
        member this.Begin(value: string) = this.BeginWithFault(value, "none")
        member _.AcquireNormalWithFault(value: string, fault: bool) = lock gate (fun () ->
            let state = service.Snapshot()
            let liveGuard = guard |> Option.exists (fun g -> not g.SafeFileHandle.IsClosed)
            if failed || token <> Some value || not liveGuard || normal.IsSome ||
               state.RestoreRequired || state.Anchor.RecoveryFence.IsSome || state.State <> FirstState.Initializing value ||
               service.FinalConfirmationCount <> 1 then false
            else
                try
                    normal <- Some (createHeld lockPath fault)
                    true
                with _ -> failed <- true; false)
        member this.AcquireNormal(value: string) = this.AcquireNormalWithFault(value, false)
        member _.BothHeld = lock gate (fun () ->
            (guard |> Option.exists (fun g -> not g.SafeFileHandle.IsClosed)) &&
            (normal |> Option.exists (fun g -> not g.SafeFileHandle.IsClosed)))
        member _.Owns(value: FirstState.Fixture) = obj.ReferenceEquals(service, value)
        member val BeforeHandoffReturn: unit -> unit = ignore with get, set
        member this.WhileBothHeld(value: string, action: unit -> bool) = lock gate (fun () ->
            if failed || token <> Some value || not (guard |> Option.exists (fun g -> not g.SafeFileHandle.IsClosed))
               || not (normal |> Option.exists (fun g -> not g.SafeFileHandle.IsClosed)) then false
            else
                let result = action ()
                this.BeforeHandoffReturn()
                result)
        member _.Crash() = lock gate (fun () ->
            failed <- true
            normal |> Option.iter (fun x -> x.Dispose())
            guard |> Option.iter (fun x -> x.Dispose())
            normal <- None
            guard <- None)
        interface IDisposable with member this.Dispose() = this.Crash()

    // Recovery simulation: the authorization and stopped-process evidence are fixtures.
    // It never releases the service fence or removes either file.
    type internal Recovery private (acquireFence: unit -> bool, guardPath: string, lockPath: string) =
        let mutable fenced = false
        let mutable stopped = false
        let mutable guard: IDisposable option = None
        let mutable normal: IDisposable option = None
        new(service: AnchorProtocol.TestDouble, request: AnchorContract.Request, authorization: AnchorContract.RecoveryAuthorization, guardPath: string, lockPath: string) =
            new Recovery((fun () -> service.BeginRecovery(request, authorization)), guardPath, lockPath)
        new(service: FirstState.Fixture, token: string, authorization: AnchorContract.RecoveryAuthorization, guardPath: string, lockPath: string) =
            new Recovery((fun () -> service.FenceReservation(token, authorization)), guardPath, lockPath)
        member _.Fence() =
            if fenced || stopped then false
            else
                fenced <- acquireFence ()
                fenced
        member _.AcquireGuard(processesStopped: bool) =
            if stopped || not fenced || not processesStopped || guard.IsSome then false
            else
                try
                    let held = if File.Exists guardPath then FormalLock.observedAcquire guardPath else createHeld guardPath false :> IDisposable
                    guard <- Some held
                    true
                with _ -> stopped <- true; false
        member _.AcquireNormal() =
            if stopped || not fenced || guard.IsNone || normal.IsSome || not (File.Exists lockPath) then false
            else
                try normal <- Some (FormalLock.observedAcquire lockPath); true
                with _ -> stopped <- true; false
        interface IDisposable with
            member _.Dispose() =
                stopped <- true
                normal |> Option.iter (fun h -> h.Dispose())
                guard |> Option.iter (fun h -> h.Dispose())
                normal <- None
                guard <- None
