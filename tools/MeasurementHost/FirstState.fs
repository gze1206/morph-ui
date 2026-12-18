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
    type internal Service(initial: Snapshot, abandoned: bool) =
        let gate = obj()
        let mutable state = initial
        member val InitialOwner: obj option = None with get, set
        member val ReservationOwner: obj option = None with get, set
        member val ReservationAbandoned = abandoned with get, set
        member val RecoveryAuthority: TestDouble option = None with get, set
        member _.Gate = gate
        member _.State with get() = state and set value = state <- value
        member val BeforeConsume: unit -> unit = ignore with get, set
        member val BeforeFence: unit -> unit = ignore with get, set

    type internal Fixture(host: string, install: string, scopes: Set<string>, history: int, ?saved: Snapshot, ?service: Service) =
        let initial = saved |> Option.defaultWith (fun () ->
            { Anchor = TestDouble(0).Snapshot(); State = Virgin; Reservation = None
              UsedNonces = Set.empty; History = history; RestoreRequired = false; InitialRegistry = None; InitialBarrier = None })
        let initial = if saved.IsSome && (not initial.Anchor.Operations.IsEmpty || initial.Anchor.RecoveryHead <> "") then { initial with RestoreRequired = true } else initial
        let shared = service |> Option.defaultWith (fun () -> Service(initial, saved.IsSome && initial.Reservation.IsSome))
        let gate = shared.Gate
        let owner = obj ()
        // A reservation cannot be adopted after a process restart or lost response.
        let mutable liveReservation = false
        // This handle is intentionally process-local: restored snapshots cannot resume a CAS.
        let mutable inFlight: (TestDouble * Request) option = None
        let mutable confirmationService: TestDouble option = None
        let mutable activationConfirmed = false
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
                shared.ReservationOwner <- Some owner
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
            if shared.State.RestoreRequired || shared.State.Anchor.RestoreRequired || shared.State.Anchor.RecoveryFence.IsSome then false
            elif registry && shared.InitialOwner.IsNone && shared.State.InitialRegistry.IsNone && shared.State.InitialBarrier.IsNone then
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
        member _.RequireRestoreIfUnreserved() = lock gate (fun () ->
            if shared.State.State = Virgin && shared.State.Reservation.IsNone then
                shared.State <- { shared.State with RestoreRequired = true })
        // The observer is a test double; real process-death evidence is not implemented.
        member _.ObserveOwnerStopped() = lock gate (fun () ->
            if shared.ReservationOwner |> Option.exists (fun x -> obj.ReferenceEquals(x, owner)) then
                shared.ReservationAbandoned <- true
                shared.State <- { shared.State with RestoreRequired = true }
                liveReservation <- false)
        member _.RequireRestoreIfAbandoned() = lock gate (fun () ->
            if shared.ReservationAbandoned && shared.State.Reservation.IsSome then
                shared.State <- { shared.State with RestoreRequired = true })
        member _.RequireRestoreIfActiveLoss(localMissing: unit -> bool) = lock gate (fun () ->
            match shared.State.State with
            | Active token ->
                let valid =
                    match shared.State.Anchor.Baselines, shared.State.InitialRegistry, shared.State.InitialBarrier with
                    | Some b, Some r, Some c ->
                        let genesis kind : MeasurementHost.CleanupBarrier.Record = { Sequence = 0L; PreviousHash = ""; Event = MeasurementHost.CleanupBarrier.Genesis(kind, host, install) }
                        b.Host = host && b.Install = install && b.Token = token && r = genesis MeasurementHost.CleanupBarrier.Registry && c = genesis MeasurementHost.CleanupBarrier.Barrier &&
                        (b.RegistrySequence <> 0L || b.RegistryHash = MeasurementHost.CleanupBarrier.recordHash r) &&
                        (b.BarrierSequence <> 0L || b.BarrierHash = MeasurementHost.CleanupBarrier.recordHash c)
                    | _ -> false
                if localMissing () || not valid then shared.State <- { shared.State with RestoreRequired = true }
            | _ -> ())

        // The live active service retains confirmed operations; a restored snapshot does not.
        member _.ActiveAnchor() = lock gate (fun () ->
            if not shared.State.RestoreRequired && not shared.State.Anchor.RestoreRequired && shared.State.Anchor.RecoveryFence.IsNone then
                match shared.State.State, confirmationService with
                | Active _, Some service when activationConfirmed && not service.Unresolved -> Some service
                | _ -> None
            else None)

        // Both fixture authorities share one lock so release and state adoption are indivisible.
        member _.RecoveryAnchor() = lock gate (fun () ->
            if not shared.State.RestoreRequired then None
            else
                match shared.RecoveryAuthority with
                | Some existing -> Some existing
                | None ->
                    let candidate = TestDouble.Restore(shared.State.Anchor, syncRoot = gate, startBlocked = true)
                    let genesis kind : MeasurementHost.CleanupBarrier.Record = { Sequence = 0L; PreviousHash = ""; Event = MeasurementHost.CleanupBarrier.Genesis(kind, host, install) }
                    let registry = genesis MeasurementHost.CleanupBarrier.Registry
                    let barrier = genesis MeasurementHost.CleanupBarrier.Barrier
                    candidate.SetStorageSink(fun value -> shared.State <- { shared.State with Anchor = value; RestoreRequired = shared.State.RestoreRequired || value.RestoreRequired })
                    candidate.SetRecoveryReleaseSink(fun value ->
                        let token = match shared.State.State with Initializing t | Active t -> Some t | _ -> None
                        let originalMatches (existing: MeasurementHost.CleanupBarrier.Record option) expected = existing.IsNone || existing = Some expected
                        let valid =
                            shared.State.RestoreRequired && value.RecoveryHead <> "" && value.RecoveryReleaseHash <> "" && value.RecoveryFence.IsNone &&
                            not value.RestoreRequired && originalMatches shared.State.InitialRegistry registry && originalMatches shared.State.InitialBarrier barrier &&
                            (value.Baselines |> Option.exists (fun b ->
                                token = Some b.Token && b.Host = host && b.Install = install &&
                                (b.RegistrySequence <> 0L || b.RegistryHash = MeasurementHost.CleanupBarrier.recordHash registry) &&
                                (b.BarrierSequence <> 0L || b.BarrierHash = MeasurementHost.CleanupBarrier.recordHash barrier)))
                        if not valid then false
                        else
                            shared.State <- { shared.State with State = Active token.Value; Anchor = value; RestoreRequired = false; InitialRegistry = Some registry; InitialBarrier = Some barrier }
                            shared.ReservationAbandoned <- false
                            confirmationService <- Some candidate
                            activationConfirmed <- true
                            true)
                    shared.RecoveryAuthority <- Some candidate
                    Some candidate)
        member _.ResumeVerifiedRecovery(candidate: TestDouble) = lock gate (fun () ->
            let owns = shared.RecoveryAuthority |> Option.exists (fun existing -> obj.ReferenceEquals(existing, candidate))
            let anchor = candidate.Snapshot()
            let token = match shared.State.State with Active t -> Some t | _ -> None
            let genesis kind : MeasurementHost.CleanupBarrier.Record = { Sequence = 0L; PreviousHash = ""; Event = MeasurementHost.CleanupBarrier.Genesis(kind, host, install) }
            let matches =
                owns && shared.State.RestoreRequired && shared.State.Anchor = anchor &&
                shared.State.InitialRegistry = Some (genesis MeasurementHost.CleanupBarrier.Registry) &&
                shared.State.InitialBarrier = Some (genesis MeasurementHost.CleanupBarrier.Barrier) &&
                (anchor.Baselines |> Option.exists (fun b -> token = Some b.Token && b.Host = host && b.Install = install))
            if not matches || not (candidate.EnableVerifiedRecovery()) then false
            else
                shared.State <- { shared.State with RestoreRequired = false }
                shared.ReservationAbandoned <- false
                confirmationService <- Some candidate
                activationConfirmed <- true
                true)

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
                    else
                        shared.State <- { shared.State with Anchor = service.Snapshot() }
                        activationConfirmed <- true
                        true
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
        member _.Reserved(value: string) = lock gate (fun () -> token = Some value)
        member _.LocalFilesPresent = System.IO.File.Exists guardPath && System.IO.File.Exists lockPath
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
            if token.IsSome then service.ObserveOwnerStopped()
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

module RootRegistry =
    // Isolated in-memory model. Paths and identity chains are injected observations, not OS verification.
    open System
    open System.IO
    open System.Text
    open System.Security.Cryptography
    open MeasurementHost.AnchorContract
    open MeasurementHost.AnchorProtocol
    open MeasurementHost.CleanupBarrier

    type Root = { Plan: string; Run: string; Path: string; Volume: string; FileId: string; Ancestors: string list; Created: int64; Empty: bool; Verified: bool }
    type Record = { Sequence: int64; PreviousHash: string; Root: Root }
    type Snapshot = { Records: Record list; Anchor: MeasurementHost.AnchorContract.Snapshot; Stopped: bool }
    let private genesis = { Sequence = 0L; PreviousHash = ""; Event = Genesis(Registry, "host", "install") }
    let private genesisHash = recordHash genesis
    let private digest (r: Record) =
        use stream = new MemoryStream()
        use w = new BinaryWriter(stream, UTF8Encoding(false, true), true)
        w.Write(r.Sequence); w.Write(r.PreviousHash)
        w.Write(r.Root.Plan); w.Write(r.Root.Run); w.Write(r.Root.Path); w.Write(r.Root.Volume); w.Write(r.Root.FileId)
        w.Write(r.Root.Ancestors.Length)
        for id in r.Root.Ancestors do w.Write(id)
        w.Write(r.Root.Created); w.Write(r.Root.Empty); w.Write(r.Root.Verified); w.Flush()
        SHA256.HashData(stream.ToArray()) |> Convert.ToHexString |> fun x -> x.ToLowerInvariant()
    let private textValid (s: string) =
        not (String.IsNullOrWhiteSpace s) && s = s.Trim() && s.Length <= 256 &&
        (try UTF8Encoding(false, true).GetByteCount s |> ignore; true with :? EncoderFallbackException -> false)
    let private rootValid (r: Root) =
        not (obj.ReferenceEquals(r, null)) && [r.Plan; r.Run; r.Path; r.Volume; r.FileId] |> List.forall textValid &&
        r.Path.StartsWith("/", StringComparison.Ordinal) && not (r.Path.EndsWith("/", StringComparison.Ordinal)) &&
        not (r.Path.Contains("//")) && (r.Path.Split('/') |> Array.skip 1 |> Array.forall (fun x -> x <> "." && x <> "..")) &&
        not (obj.ReferenceEquals(r.Ancestors, null)) && (r.Ancestors |> List.forall textValid) &&
        (r.Ancestors |> Set.ofList |> Set.count) = r.Ancestors.Length && not (List.contains r.FileId r.Ancestors) && r.Created >= 0L && r.Empty && r.Verified
    let private overlaps a b =
        (a.Plan = b.Plan && a.Run = b.Run) || a.Path = b.Path ||
        (a.Volume = b.Volume && (a.FileId = b.FileId || List.contains a.FileId b.Ancestors || List.contains b.FileId a.Ancestors)) ||
        a.Path.StartsWith(b.Path + "/", StringComparison.Ordinal) || b.Path.StartsWith(a.Path + "/", StringComparison.Ordinal)
    let internal validRecords (baseline: Baselines) (records: Record list) =
        let genesis = { Sequence = 0L; PreviousHash = ""; Event = Genesis(Registry, baseline.Host, baseline.Install) }
        let mutable previous = recordHash genesis
        let mutable seen = []
        let mutable valid = true
        for i, record in records |> List.indexed do
            if obj.ReferenceEquals(record, null) || record.Sequence <> int64 i + 1L || record.PreviousHash <> previous || not (rootValid record.Root) || List.exists (overlaps record.Root) seen then valid <- false
            else previous <- digest record; seen <- record.Root :: seen
        valid && baseline.RegistrySequence = int64 records.Length && baseline.RegistryHash = previous
    let private baseline = { Host = "host"; Install = "install"; Token = "token"; RegistrySequence = 0L; RegistryHash = genesisHash; BarrierSequence = 0L; BarrierHash = String.replicate 64 "a" }
    let private initial () =
        let anchor = TestDouble(2).Snapshot()
        { Records = []; Anchor = { anchor with Baselines = Some baseline }; Stopped = false }
    type internal Shared(saved: Snapshot option, activeAnchor: TestDouble option) =
        let gate = obj()
        let state = defaultArg saved (initial ())
        let service = activeAnchor |> Option.defaultWith (fun () -> TestDouble.Restore(state.Anchor))
        let mutable records = state.Records
        let mutable stopped = state.Stopped || (saved.IsSome && not state.Anchor.Operations.IsEmpty)
        member _.Gate = gate
        member _.Service = service
        member _.Records with get() = records and set v = records <- v
        member _.Stopped with get() = stopped and set v = stopped <- v
    type internal Fixture(?saved: Snapshot, ?shared: Shared, ?activeAnchor: TestDouble) =
        static let authorities = System.Runtime.CompilerServices.ConditionalWeakTable<TestDouble, Shared>()
        let shared =
            match shared, activeAnchor, saved with
            | Some existing, _, _ -> existing
            | None, Some authority, None -> authorities.GetValue(authority, fun key -> Shared(None, Some key))
            | None, None, state -> Shared(state, None)
            | _ -> invalidArg "saved" "a saved snapshot cannot replace an active authority"
        let service = shared.Service
        let snapshot () = { Records = shared.Records; Anchor = service.Snapshot(); Stopped = shared.Stopped }
        let validChain () =
            let mutable prev = genesisHash
            let mutable seen = []
            let mutable valid = true
            for i, record in shared.Records |> List.indexed do
                if obj.ReferenceEquals(record, null) || record.Sequence <> int64 i + 1L || record.PreviousHash <> prev || not (rootValid record.Root) || List.exists (overlaps record.Root) seen then valid <- false
                else
                    prev <- digest record
                    seen <- record.Root :: seen
            let state = service.Snapshot()
            valid && not state.RestoreRequired && state.RecoveryFence.IsNone && not service.Unresolved &&
            (state.Baselines |> Option.exists (fun b -> b.Host = "host" && b.Install = "install" && b.RegistrySequence = int64 shared.Records.Length && b.RegistryHash = prev))
        member _.InjectRecords(records: Record list) = lock shared.Gate (fun () -> shared.Records <- records)
        member _.Attach() = Fixture(shared = shared)
        member _.Snapshot() = lock shared.Gate snapshot
        member _.Register(root: Root, fault: string) = lock shared.Gate (fun () ->
            let fail () = shared.Stopped <- true; false
            let faults = set ["none"; "before-publish"; "after-publish"; "after-prepare"; "after-decision"; "decision-lost"; "before-receipt"; "receipt-lost"; "after-receipt"; "before-completion"; "completion-lost"; "after-completion"; "before-final"; "after-final"; "readback"]
            if shared.Stopped || not (faults.Contains fault) then false
            elif not (validChain ()) then fail ()
            elif not (rootValid root) || shared.Records |> List.exists (fun x -> overlaps root x.Root) then false
            elif fault = "before-publish" then fail ()
            else
                let b = service.Snapshot().Baselines.Value
                let record = { Sequence = b.RegistrySequence + 1L; PreviousHash = b.RegistryHash; Root = root }
                shared.Records <- shared.Records @ [record]
                if fault = "after-publish" then fail ()
                else
                    let update = { Host = b.Host; Install = b.Install; PreviousSequence = b.RegistrySequence; PreviousHash = b.RegistryHash; Sequence = record.Sequence; Hash = digest record }
                    let r = { Id = Guid.NewGuid().ToString("N"); Hash = registryRequestHash update; Expected = service.Current; Next = service.Current + 1 }
                    let issuer = FixtureIssuer()
                    let receipt = issuer.IssueReceipt r
                    if not (service.PrepareRegistry r) || fault = "after-prepare" then fail ()
                    elif service.DecideRegistry(r, update) <> Some Applied || fault = "after-decision" || fault = "decision-lost" then fail ()
                    elif not (service.DeliverDecision r) || fault = "before-receipt" || not (service.SendReceipt r) then fail ()
                    elif fault = "receipt-lost" then service.AcknowledgeLostResponse(r, receipt) |> ignore; fail ()
                    elif not (service.Acknowledge(r, receipt, true)) || fault = "after-receipt" || fault = "before-completion" then fail ()
                    elif fault = "completion-lost" then service.CompleteLostResponse(r, issuer.IssueEvidence receipt) |> ignore; fail ()
                    elif not (service.Complete(r, issuer.IssueEvidence receipt, true)) || fault = "after-completion" then fail ()
                    elif fault = "before-final" || not (service.ConfirmFinalResponse r) || fault = "after-final" then fail ()
                    elif fault = "readback" || not (validChain ()) then fail ()
                    else true)

module Recovery =

    // All authorities, signatures and storage in this module are test doubles.
    open System
    open System.Security.Cryptography
    open System.Text
    open System.Text.Json
    open MeasurementHost.CleanupBarrier

    type AnchorView = { Revision: int; Baselines: AnchorContract.Baselines option }
    type Attestation = {
        Issuer: string; HostId: string; InstallId: string; OperationId: string; FenceId: string; FenceGeneration: int64
        ServiceGeneration: int64; Anchor: AnchorView; ObserverHead: string; Issued: DateTimeOffset; Signature: string
    }
    type Evidence = {
        ProcessesStopped: bool; DescendantsEnded: bool; BootstrapHeld: bool; NormalLockPresent: bool; NormalLockHeld: bool
        AccessHeld: bool; Offline: bool; ClockTrusted: bool; NotRevoked: bool; SnapshotsSigned: bool
        LogsContinuous: bool; DecisionsSealed: bool; FileIdentityHeld: bool; NoConflict: bool
        EvidenceBytes: byte array list; EvidenceHashes: string list; LocalSnapshotBytes: byte array; LocalSnapshotHash: string
        ObserverHead: string; RegistryHead: string; ServiceGeneration: int64; FenceGeneration: int64
        ServiceSnapshot: Attestation option; ObserverSnapshot: Attestation option
    }

    type Record = {
        SchemaVersion: int; RecoveryId: string; HostId: string; InstallId: string; OperationId: string
        Scope: string; Reason: string; BeforeAnchor: AnchorView; AfterAnchor: AnchorView; RegistryHead: string
        BarrierHead: string; EvidenceHashes: string list; Decision: string; ApproverId: string
        ApprovalTime: DateTimeOffset; ApprovalExpiry: DateTimeOffset; FenceId: string
        FenceGeneration: int64; ServiceGeneration: int64; ObserverHead: string; LocalSnapshotHash: string
        ResolvedOperationIds: string list; PreviousRecoveryHash: string; Signature: string
    }
    type ReleaseEvidence = AnchorContract.ReleaseEvidence
    type ReleaseProof = { RecoveryId: string; Evidence: ReleaseEvidence; Signature: string }

    // Exact fixture bytes are deterministic camel-case JSON in declared field order, encoded as UTF-8.
    let private jsonOptions = JsonSerializerOptions(PropertyNamingPolicy = JsonNamingPolicy.CamelCase)
    let internal recordBytes (record: Record) = JsonSerializer.SerializeToUtf8Bytes(record, jsonOptions)
    let private mac purpose (data: byte array) =
        use hmac = new HMACSHA256(Encoding.UTF8.GetBytes("recovery-fixture-" + purpose))
        hmac.ComputeHash(data) |> Convert.ToHexString |> fun x -> x.ToLowerInvariant()
    let internal sign (record: Record) = { record with Signature = mac "approval" (recordBytes { record with Signature = "" }) }
    let internal releaseSignature record (evidence: ReleaseEvidence) =
        mac "release" (Array.append (recordBytes record) (JsonSerializer.SerializeToUtf8Bytes(evidence, jsonOptions)))
    let private releaseHash (previous: string) record (evidence: ReleaseEvidence) (signature: string) =
        let payload = Array.append (recordBytes record) (JsonSerializer.SerializeToUtf8Bytes(evidence, jsonOptions))
        SHA256.HashData(Array.concat [Encoding.UTF8.GetBytes(previous); payload; Encoding.UTF8.GetBytes(signature)]) |> Convert.ToHexString |> fun x -> x.ToLowerInvariant()
    let private verificationSignature (s: AnchorContract.Snapshot) =
        let value = sprintf "%A" (s.Current, s.Baselines, s.RecoveryHead, s.RecoveryReleaseHash, s.RecoveredOperations, s.RecoveryIds, s.RecoveryFenceGeneration, s.ServiceGeneration)
        use hmac = new HMACSHA256(Encoding.UTF8.GetBytes("recovery-verification-fixture-key"))
        hmac.ComputeHash(Encoding.UTF8.GetBytes(value)) |> Convert.ToHexString
    let internal recordHash record = SHA256.HashData(recordBytes record) |> Convert.ToHexString |> fun x -> x.ToLowerInvariant()
    let private attestationSignature issuer (value: Attestation) =
        mac ("snapshot-" + issuer) (JsonSerializer.SerializeToUtf8Bytes({ value with Signature = "" }, jsonOptions))
    let private makeAttestation issuer (record: Record) =
        let value = { Issuer = issuer; HostId = record.HostId; InstallId = record.InstallId; OperationId = record.OperationId; FenceId = record.FenceId
                      FenceGeneration = record.FenceGeneration; ServiceGeneration = record.ServiceGeneration; Anchor = record.BeforeAnchor
                      ObserverHead = record.ObserverHead; Issued = record.ApprovalTime.AddSeconds(-1.); Signature = "" }
        { value with Signature = attestationSignature issuer value }
    let internal signSnapshots record evidence =
        { evidence with ServiceSnapshot = Some (makeAttestation "fixture-service" record); ObserverSnapshot = Some (makeAttestation "fixture-observer" record) }
    let private validAttestation issuer (record: Record) now value =
        match value with
        | Some a when not (obj.ReferenceEquals(a, null)) ->
            a.Issuer = issuer && a.HostId = record.HostId && a.InstallId = record.InstallId && a.OperationId = record.OperationId && a.FenceId = record.FenceId &&
            a.FenceGeneration = record.FenceGeneration && a.ServiceGeneration = record.ServiceGeneration && a.Anchor = record.BeforeAnchor &&
            a.ObserverHead = record.ObserverHead && a.Issued <= record.ApprovalTime && a.Issued <= now &&
            a.Signature = attestationSignature issuer a
        | _ -> false
    let private validHash (s: string) =
        not (isNull s) && s.Length = 64 && Seq.forall (fun c -> c >= '0' && c <= '9' || c >= 'a' && c <= 'f') s
    let private validCode (s: string) =
        not (String.IsNullOrEmpty s) && s.Length <= 128 &&
        Seq.forall (fun c -> c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c = '-') s
    let private digest (data: byte array) = SHA256.HashData(data) |> Convert.ToHexString |> fun x -> x.ToLowerInvariant()
    let private copyEvidence (evidence: Evidence) =
        { evidence with EvidenceBytes = evidence.EvidenceBytes |> List.map Array.copy; LocalSnapshotBytes = Array.copy evidence.LocalSnapshotBytes }
    let private validEvidenceShape (evidence: Evidence) =
        not (obj.ReferenceEquals(evidence, null)) && not (obj.ReferenceEquals(evidence.EvidenceHashes, null)) &&
        not (obj.ReferenceEquals(evidence.EvidenceBytes, null)) && not (obj.ReferenceEquals(evidence.LocalSnapshotBytes, null)) &&
        not (evidence.EvidenceBytes |> List.exists (fun bytes -> obj.ReferenceEquals(bytes, null)))
    let private validHistory (state: AnchorContract.Snapshot) (records: Record list) =
        let mutable previous = ""
        let mutable seen = Set.empty
        let mutable resolved = Set.empty
        let mutable valid = true
        for record in records do
            if obj.ReferenceEquals(record, null) || obj.ReferenceEquals(record.ResolvedOperationIds, null) then valid <- false
            else
                let ids = Set.ofList record.ResolvedOperationIds
                if record.PreviousRecoveryHash <> previous || seen.Contains record.RecoveryId || record.Signature <> (sign record).Signature ||
                   ids.Count <> record.ResolvedOperationIds.Length || not (Set.intersect ids resolved).IsEmpty then valid <- false
                else previous <- recordHash record; seen <- seen.Add record.RecoveryId; resolved <- Set.union resolved ids
        valid && previous = state.RecoveryHead && seen = state.RecoveryIds && resolved = state.RecoveredOperations
    type Snapshot = { RestoreRequired: bool; Fence: string option; Registry: RootRegistry.Record list; Barrier: MeasurementHost.CleanupBarrier.Record list; Records: Record list; Intent: Record option; ReleaseEvidence: ReleaseEvidence option; ReleaseSignature: string option; ReleaseProofs: ReleaseProof list; NormalLockCreated: bool; GuardRemoved: bool; GuardDeletionDurable: bool; Completed: bool; Stopped: bool; Phase: string; BackupCandidates: string list }

    type internal Shared(anchor: AnchorProtocol.TestDouble, barrier: MeasurementHost.CleanupBarrier.Record list, observation: Evidence, saved: Snapshot option) =
        let gate = obj()
        do if saved.IsNone then anchor.RequireOfflineRecovery()
        member _.Gate = gate
        member _.Anchor = anchor
        member val Registry: RootRegistry.Record list = saved |> Option.map _.Registry |> Option.defaultValue [] with get, set
        member val Barrier = saved |> Option.map _.Barrier |> Option.defaultValue barrier with get, set
        member val Records: Record list = saved |> Option.map _.Records |> Option.defaultValue [] with get, set
        member val Intent: Record option = saved |> Option.bind _.Intent with get, set
        member val ReleaseEvidence: ReleaseEvidence option = saved |> Option.bind _.ReleaseEvidence with get, set
        member val ReleaseSignature: string option = saved |> Option.bind _.ReleaseSignature with get, set
        member val ReleaseProofs: ReleaseProof list = saved |> Option.map _.ReleaseProofs |> Option.defaultValue [] with get, set
        member val NormalLockCreated = saved |> Option.map _.NormalLockCreated |> Option.defaultValue false with get, set
        member val GuardRemoved = saved |> Option.map _.GuardRemoved |> Option.defaultValue false with get, set
        member val GuardDeletionDurable = saved |> Option.map _.GuardDeletionDurable |> Option.defaultValue false with get, set
        member val Completed = saved |> Option.map _.Completed |> Option.defaultValue false with get, set
        member val BackupCandidates = saved |> Option.map _.BackupCandidates |> Option.defaultValue [] with get, set
        member val Observation = copyEvidence observation with get, set
        member val RestoreRequired = saved |> Option.map _.RestoreRequired |> Option.defaultValue true with get, set
        member val Stopped = saved |> Option.map _.Stopped |> Option.defaultValue false with get, set
        member val Phase = saved |> Option.map _.Phase |> Option.defaultValue "required" with get, set

    type internal Fixture private (shared: Shared) =
        static let authorities = System.Runtime.CompilerServices.ConditionalWeakTable<AnchorProtocol.TestDouble, Shared>()
        new(anchor: AnchorProtocol.TestDouble, barrier: MeasurementHost.CleanupBarrier.Record list, observation: Evidence) =
            Fixture(authorities.GetValue(anchor, fun key -> Shared(key, barrier, observation, None)))
        static member Restore(anchor: AnchorProtocol.TestDouble, saved: Snapshot, observation: Evidence) =
            Fixture(authorities.GetValue(anchor, fun key -> Shared(key, saved.Barrier, observation, Some saved)))
        member _.Attach() = Fixture(shared)
        member _.Fence(id: string) = lock shared.Gate (fun () ->
            if shared.Anchor.BeginOfflineRecovery id then shared.Phase <- "fence"; true else false)
        member _.CanRun() = lock shared.Gate (fun () ->
            let state = shared.Anchor.Snapshot()
            let chainValid =
                match state.Baselines, shared.Barrier with
                | Some b, first :: _ when not (obj.ReferenceEquals(first, null)) ->
                    let a = { InitialSequence = 0L; InitialHash = MeasurementHost.CleanupBarrier.recordHash first; Sequence = b.BarrierSequence; Hash = b.BarrierHash; Pending = false }
                    RootRegistry.validRecords b shared.Registry && first.Event = Genesis(Barrier, b.Host, b.Install) && inspect (Some a) shared.Barrier = Some StructurallyResolved
                | _ -> false
            let releaseValid =
                match List.tryLast shared.Records, shared.ReleaseEvidence, shared.ReleaseSignature with
                | Some record, Some proof, Some signature when not (obj.ReferenceEquals(record, null) || obj.ReferenceEquals(proof, null)) && not (isNull signature) ->
                    let mutable previous = ""
                    let mutable proofsValid = shared.Records.Length = shared.ReleaseProofs.Length
                    if proofsValid then
                        for record, entry in List.zip shared.Records shared.ReleaseProofs do
                            if obj.ReferenceEquals(record, null) || obj.ReferenceEquals(entry, null) || obj.ReferenceEquals(entry.Evidence, null) || isNull entry.Signature then proofsValid <- false
                            else
                                let e = entry.Evidence
                                if entry.RecoveryId <> record.RecoveryId || entry.Signature <> releaseSignature record e ||
                                   not (e.GuardIdentityValid && e.RemovalApproved && e.GuardRemoved && e.ParentFlushed && e.NormalLockHeld && e.AccessHeld && e.DescendantsEnded && e.CompletionReviewed) then proofsValid <- false
                                previous <- releaseHash previous record e entry.Signature
                    shared.Completed && shared.GuardRemoved && shared.GuardDeletionDurable && shared.Intent = Some record &&
                    proof.GuardIdentityValid && proof.RemovalApproved && proof.GuardRemoved && proof.ParentFlushed && proof.NormalLockHeld &&
                    proof.AccessHeld && proof.DescendantsEnded && proof.CompletionReviewed && signature = releaseSignature record proof &&
                    proofsValid && state.RecoveryReleaseHash = previous &&
                    (shared.ReleaseProofs |> List.tryLast |> Option.exists (fun last -> last.RecoveryId = record.RecoveryId && last.Evidence = proof && last.Signature = signature))
                | _ -> false
            let observerValid =
                match List.tryLast shared.Records with
                | Some record when not (obj.ReferenceEquals(record, null)) && validEvidenceShape shared.Observation ->
                    let observed = shared.Observation
                    observed.ClockTrusted && observed.NotRevoked && observed.SnapshotsSigned && observed.LogsContinuous && observed.NoConflict &&
                    observed.ObserverHead = record.ObserverHead && observed.ServiceGeneration = record.ServiceGeneration &&
                    observed.ServiceGeneration = state.ServiceGeneration && observed.FenceGeneration = record.FenceGeneration &&
                    state.RecoveryFenceGeneration = record.FenceGeneration &&
                    validAttestation "fixture-service" record record.ApprovalTime observed.ServiceSnapshot &&
                    validAttestation "fixture-observer" record record.ApprovalTime observed.ObserverSnapshot
                | _ -> false
            let valid = not shared.RestoreRequired && not state.RestoreRequired && not shared.Stopped && state.RecoveryFence.IsNone && not shared.Anchor.Unresolved && chainValid && validHistory state shared.Records && releaseValid && observerValid
            valid && shared.Anchor.MarkRecoveryVerified(state.RecoveryHead, verificationSignature state) && shared.Anchor.EnableVerifiedRecoveryIfStandalone())
        member _.Snapshot() = lock shared.Gate (fun () ->
            { RestoreRequired = shared.RestoreRequired; Fence = shared.Anchor.Snapshot().RecoveryFence; Registry = shared.Registry; Barrier = shared.Barrier; Records = shared.Records; Intent = shared.Intent; ReleaseEvidence = shared.ReleaseEvidence; ReleaseSignature = shared.ReleaseSignature; ReleaseProofs = shared.ReleaseProofs; NormalLockCreated = shared.NormalLockCreated; GuardRemoved = shared.GuardRemoved; GuardDeletionDurable = shared.GuardDeletionDurable; Completed = shared.Completed; Stopped = shared.Stopped; Phase = shared.Phase; BackupCandidates = shared.BackupCandidates })
        member _.ChangeObservation(value) = lock shared.Gate (fun () ->
            if value <> shared.Observation then
                shared.Observation <- copyEvidence value
                shared.Anchor.InvalidateRecoveryVerification()
                match shared.Anchor.Snapshot().RecoveryFence with
                | Some id -> shared.Stopped <- true; shared.Anchor.SuspendOfflineRecovery(id) |> ignore
                | None -> ())
        member _.ChangeRegistry(value) = lock shared.Gate (fun () ->
            if value <> shared.Registry then
                shared.Registry <- value
                shared.Anchor.InvalidateRecoveryVerification()
                match shared.Anchor.Snapshot().RecoveryFence with
                | Some id -> shared.Stopped <- true; shared.Anchor.SuspendOfflineRecovery(id) |> ignore
                | None -> ())
        member _.OfferBackup(hash: string) = lock shared.Gate (fun () ->
            if not (validHash hash) then false
            else shared.BackupCandidates <- shared.BackupCandidates @ [hash]; true)
        member _.Recover(operatorId: string, record: Record, evidence: Evidence, now: DateTimeOffset, fault: string) =
          if obj.ReferenceEquals(record, null) || not (validEvidenceShape evidence) || obj.ReferenceEquals(record.BeforeAnchor, null) ||
             obj.ReferenceEquals(record.AfterAnchor, null) || obj.ReferenceEquals(record.ResolvedOperationIds, null) ||
             obj.ReferenceEquals(record.EvidenceHashes, null) then false
          else lock shared.Gate (fun () ->
            let evidence = copyEvidence evidence
            let state = shared.Anchor.Snapshot()
            let fail () = shared.Stopped <- true; shared.Anchor.SuspendOfflineRecovery(record.FenceId) |> ignore; false
            let steps = set ["none"; "after-fence"; "after-containment"; "after-snapshot"; "after-offline"; "after-validation"; "after-intent"; "after-lock"; "after-barrier-publish"; "after-publish"; "after-anchor"; "after-verify"; "after-complete"]
            let validEvidence =
                evidence = shared.Observation && evidence.ProcessesStopped && evidence.DescendantsEnded && evidence.BootstrapHeld &&
                (if evidence.NormalLockPresent then evidence.NormalLockHeld else not evidence.NormalLockHeld && (record.Scope = "host-create-lock" || record.Scope = "host-bootstrap")) &&
                evidence.AccessHeld && evidence.Offline && evidence.ClockTrusted && evidence.NotRevoked && evidence.SnapshotsSigned &&
                evidence.LogsContinuous && evidence.DecisionsSealed && evidence.FileIdentityHeld && evidence.NoConflict &&
                validAttestation "fixture-service" record now evidence.ServiceSnapshot && validAttestation "fixture-observer" record now evidence.ObserverSnapshot &&
                not evidence.EvidenceHashes.IsEmpty && List.forall validHash evidence.EvidenceHashes &&
                evidence.EvidenceBytes.Length = evidence.EvidenceHashes.Length &&
                List.map digest evidence.EvidenceBytes = evidence.EvidenceHashes && digest evidence.LocalSnapshotBytes = evidence.LocalSnapshotHash &&
                validHash evidence.LocalSnapshotHash && validHash evidence.ObserverHead && validHash evidence.RegistryHead
            let ids = Set.ofList record.ResolvedOperationIds
            let pending = state.Operations |> Map.toSeq |> Seq.map fst |> Set.ofSeq |> fun xs -> Set.difference xs state.RecoveredOperations
            let decided = ids |> Set.forall (fun id ->
                state.Operations |> Map.tryFind id |> Option.exists (fun op ->
                    match op.Stage with
                    | AnchorContract.Prepared -> false
                    | AnchorContract.Decided AnchorContract.NotApplied -> op.Sealed
                    | _ -> true))
            let prior = shared.Records |> List.tryLast |> Option.map recordHash |> Option.defaultValue ""
            let approved =
                operatorId = "fixture-operator" && operatorId <> record.ApproverId && record.ApproverId = "fixture-approver" &&
                record.Signature = (sign record).Signature && record.SchemaVersion = 1 && record.RecoveryId = record.FenceId &&
                state.RecoveryFence = Some record.FenceId && not state.RecoverySuspended &&
                ([record.RecoveryId; record.FenceId; record.HostId; record.InstallId; record.OperationId; record.Reason] |> List.forall validCode) &&
                (record.Scope = "barrier" || record.Scope = "host" || record.Scope = "host-create-lock" || record.Scope = "host-bootstrap") && record.Decision = "resolve" &&
                record.BeforeAnchor = { Revision = state.Current; Baselines = state.Baselines } &&
                state.Current < Int32.MaxValue && record.AfterAnchor.Revision = state.Current + 1 && record.RegistryHead = evidence.RegistryHead &&
                record.EvidenceHashes = evidence.EvidenceHashes && record.FenceGeneration = evidence.FenceGeneration && record.FenceGeneration = state.RecoveryFenceGeneration &&
                record.ServiceGeneration = evidence.ServiceGeneration && record.ServiceGeneration = state.ServiceGeneration && record.ObserverHead = evidence.ObserverHead &&
                record.LocalSnapshotHash = evidence.LocalSnapshotHash && record.PreviousRecoveryHash = prior &&
                record.ApprovalTime.Offset = TimeSpan.Zero && record.ApprovalExpiry.Offset = TimeSpan.Zero &&
                record.ApprovalTime <= now && now < record.ApprovalExpiry && ids.Count = record.ResolvedOperationIds.Length && Set.forall validCode ids && ids = pending && decided &&
                (ids.IsEmpty || ids.Contains record.OperationId) && validHistory state shared.Records && prior = state.RecoveryHead &&
                not (shared.Records |> List.exists (fun r -> r.RecoveryId = record.RecoveryId))
            match state.Baselines, shared.Barrier with
            | Some baseline, first :: _ when not (obj.ReferenceEquals(first, null)) && not shared.Stopped && steps.Contains fault && validEvidence && approved &&
                    baseline.Host = record.HostId && baseline.Install = record.InstallId && baseline.RegistryHash = record.RegistryHead && RootRegistry.validRecords baseline shared.Registry &&
                    baseline.BarrierHash = record.BarrierHead && baseline.BarrierSequence < Int64.MaxValue &&
                    first.Event = Genesis(Barrier, record.HostId, record.InstallId) ->
                let barrierAnchor = Some { InitialSequence = 0L; InitialHash = MeasurementHost.CleanupBarrier.recordHash first; Sequence = baseline.BarrierSequence; Hash = baseline.BarrierHash; Pending = false }
                let pendingTokens =
                    match inspect barrierAnchor shared.Barrier with
                    | Some (Incomplete tokens) -> Some tokens
                    | Some StructurallyResolved when record.Scope = "host" || record.Scope = "host-create-lock" -> Some Set.empty
                    | _ -> None
                match pendingTokens with
                | Some tokens when int64 tokens.Count <= Int64.MaxValue - baseline.BarrierSequence ->
                    let mutable sequence = baseline.BarrierSequence
                    let mutable lastHash = baseline.BarrierHash
                    let appended =
                        tokens |> Set.toList |> List.map (fun token ->
                            let resolved = { Sequence = sequence + 1L; PreviousHash = lastHash; Event = Resolved(token, IsolationEnded) }
                            sequence <- resolved.Sequence
                            lastHash <- MeasurementHost.CleanupBarrier.recordHash resolved
                            resolved)
                    let expectedAfter = { Revision = state.Current + 1; Baselines = Some { baseline with BarrierSequence = sequence; BarrierHash = lastHash } }
                    let mutable interrupted = false
                    for phase in ["fence"; "containment"; "snapshot"; "offline"; "validation"] do
                        if not interrupted then
                            shared.Phase <- phase
                            interrupted <- fault = "after-" + phase
                    if interrupted || record.AfterAnchor <> expectedAfter then fail ()
                    else
                        shared.Intent <- Some record
                        shared.Phase <- "intent"
                        if fault = "after-intent" then fail ()
                        else
                            if not evidence.NormalLockPresent then shared.NormalLockCreated <- true
                            shared.Phase <- "lock"
                            if fault = "after-lock" then fail ()
                            else
                                shared.Barrier <- shared.Barrier @ appended
                                shared.Phase <- "barrier-publish"
                                if fault = "after-barrier-publish" then fail ()
                                else
                                    shared.Records <- shared.Records @ [record]
                                    shared.Phase <- "publish"
                                    if fault = "after-publish" then fail ()
                                    elif not (shared.Anchor.ApplyOfflineRecovery(record.FenceId, Some baseline, expectedAfter.Baselines.Value, ids, prior, recordHash record)) then fail ()
                                    else
                                        shared.Phase <- "anchor"
                                        if fault = "after-anchor" then fail ()
                                        elif inspect (Some { barrierAnchor.Value with Sequence = sequence; Hash = lastHash }) shared.Barrier <> Some StructurallyResolved then fail ()
                                        else
                                            shared.Phase <- "verify"
                                            if fault = "after-verify" then fail ()
                                            elif not (shared.Anchor.CompleteOfflineRecovery(record.FenceId, recordHash record)) then fail ()
                                            else
                                                shared.Completed <- true
                                                shared.Phase <- "complete"
                                                if fault = "after-complete" then fail () else true
                | _ -> false
            | None, existing when not shared.Stopped && steps.Contains fault && validEvidence && approved && record.Scope = "host-bootstrap" && state.Current = 1 ->
                let registryGenesis = { Sequence = 0L; PreviousHash = ""; Event = Genesis(Registry, record.HostId, record.InstallId) }
                let barrierGenesis = { Sequence = 0L; PreviousHash = ""; Event = Genesis(Barrier, record.HostId, record.InstallId) }
                match record.AfterAnchor.Baselines with
                | Some target when target.Host = record.HostId && target.Install = record.InstallId && not (String.IsNullOrWhiteSpace target.Token) &&
                        target.RegistrySequence = 0L && target.BarrierSequence = 0L && shared.Registry.IsEmpty &&
                        target.RegistryHash = MeasurementHost.CleanupBarrier.recordHash registryGenesis && target.RegistryHash = record.RegistryHead &&
                        target.BarrierHash = MeasurementHost.CleanupBarrier.recordHash barrierGenesis && target.BarrierHash = record.BarrierHead &&
                        (existing.IsEmpty || existing = [barrierGenesis]) ->
                    let mutable interrupted = false
                    for phase in ["fence"; "containment"; "snapshot"; "offline"; "validation"] do
                        if not interrupted then
                            shared.Phase <- phase
                            interrupted <- fault = "after-" + phase
                    if interrupted then fail ()
                    else
                        shared.Intent <- Some record
                        shared.Phase <- "intent"
                        if fault = "after-intent" then fail ()
                        else
                            if not evidence.NormalLockPresent then shared.NormalLockCreated <- true
                            shared.Phase <- "lock"
                            if fault = "after-lock" then fail ()
                            else
                                if existing.IsEmpty then shared.Barrier <- [barrierGenesis]
                                shared.Phase <- "barrier-publish"
                                if fault = "after-barrier-publish" then fail ()
                                else
                                    shared.Records <- shared.Records @ [record]
                                    shared.Phase <- "publish"
                                    if fault = "after-publish" then fail ()
                                    elif not (shared.Anchor.ApplyOfflineRecovery(record.FenceId, None, target, ids, prior, recordHash record)) then fail ()
                                    else
                                        shared.Phase <- "anchor"
                                        if fault = "after-anchor" then fail ()
                                        else
                                            let a = { InitialSequence = 0L; InitialHash = target.BarrierHash; Sequence = 0L; Hash = target.BarrierHash; Pending = false }
                                            if not (RootRegistry.validRecords target shared.Registry) || inspect (Some a) shared.Barrier <> Some StructurallyResolved then fail ()
                                            else
                                                shared.Phase <- "verify"
                                                if fault = "after-verify" then fail ()
                                                elif not (shared.Anchor.CompleteOfflineRecovery(record.FenceId, recordHash record)) then fail ()
                                                else
                                                    shared.Completed <- true
                                                    shared.Phase <- "complete"
                                                    if fault = "after-complete" then fail () else true
                | _ -> false
            | _ when state.RecoveryFence.IsSome && operatorId = "fixture-operator" && not validEvidence -> fail ()
            | _ -> false)
        member _.Release(operatorId: string, record: Record, evidence: Evidence, completion: ReleaseEvidence, now: DateTimeOffset, release: string, fault: string) =
          if obj.ReferenceEquals(record, null) || not (validEvidenceShape evidence) || obj.ReferenceEquals(completion, null) then false
          else lock shared.Gate (fun () ->
            let evidence = copyEvidence evidence
            let state = shared.Anchor.Snapshot()
            let barrierValid =
                match state.Baselines, shared.Barrier with
                | Some b, first :: _ when not (obj.ReferenceEquals(first, null)) ->
                    let a = { InitialSequence = 0L; InitialHash = MeasurementHost.CleanupBarrier.recordHash first; Sequence = b.BarrierSequence; Hash = b.BarrierHash; Pending = false }
                    b.Host = record.HostId && b.Install = record.InstallId && b.RegistryHash = record.RegistryHead && RootRegistry.validRecords b shared.Registry &&
                    first.Event = Genesis(Barrier, b.Host, b.Install) && inspect (Some a) shared.Barrier = Some StructurallyResolved
                | _ -> false
            let valid =
                operatorId = "fixture-operator" && shared.Completed && not shared.Stopped && shared.Intent = Some record &&
                state.RecoveryFence = Some record.FenceId && state.RecoveryApplied && state.RecoveryCompleted && not state.RecoverySuspended &&
                state.RecoveryFenceGeneration = record.FenceGeneration && state.ServiceGeneration = record.ServiceGeneration &&
                record.AfterAnchor = { Revision = state.Current; Baselines = state.Baselines } && validHistory state shared.Records && barrierValid &&
                evidence = shared.Observation && evidence.AccessHeld && evidence.BootstrapHeld && (evidence.NormalLockHeld || shared.NormalLockCreated) &&
                evidence.ProcessesStopped && evidence.DescendantsEnded && evidence.Offline && evidence.NotRevoked && evidence.ClockTrusted &&
                completion.GuardIdentityValid && completion.RemovalApproved && completion.GuardRemoved && completion.ParentFlushed &&
                completion.NormalLockHeld && completion.AccessHeld && completion.DescendantsEnded && completion.CompletionReviewed &&
                record.ApprovalTime <= now && now < record.ApprovalExpiry && release = releaseSignature record completion
            if not valid && operatorId = "fixture-operator" && shared.Completed && state.RecoveryFence = Some record.FenceId &&
               release = releaseSignature record completion && completion.GuardRemoved && not completion.ParentFlushed then
                shared.GuardRemoved <- true
                shared.Phase <- "guard-remove"
                shared.Stopped <- true
                shared.Anchor.SuspendOfflineRecovery(record.FenceId) |> ignore
                false
            elif not valid || not (set ["none"; "after-guard-remove"; "after-guard-flush"; "release-lost"] |> Set.contains fault) then false
            else
                let fail () = shared.Stopped <- true; shared.Anchor.SuspendOfflineRecovery(record.FenceId) |> ignore; false
                shared.GuardRemoved <- true
                shared.Phase <- "guard-remove"
                if fault = "after-guard-remove" then fail ()
                else
                    shared.GuardDeletionDurable <- true
                    shared.Phase <- "guard-flush"
                    if fault = "after-guard-flush" || fault = "release-lost" then fail ()
                    else
                        shared.ReleaseEvidence <- Some completion
                        shared.ReleaseSignature <- Some release
                        shared.ReleaseProofs <- shared.ReleaseProofs @ [{ RecoveryId = record.RecoveryId; Evidence = completion; Signature = release }]
                        if not (shared.Anchor.ReleaseOfflineRecovery(record.FenceId, operatorId, recordBytes record, completion, now, release)) then fail ()
                        else shared.RestoreRequired <- false; shared.Phase <- "released"; true)
