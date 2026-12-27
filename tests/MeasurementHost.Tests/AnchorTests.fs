module MeasurementHost.AnchorTests

open System
open Xunit
open MeasurementHost.AnchorProtocol
open MeasurementHost.AnchorContract

let private issuer = FixtureIssuer()
// A valid low-S signature over the right bytes from a key the fixture does not accept for that record.
let private otherKeySignature (bytes: byte array) =
    use key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256)
    MeasurementHost.AnchorRecord.sign key bytes |> Convert.ToHexString |> fun x -> x.ToLowerInvariant()
let request id = { Id = id; Hash = "request-hash"; Expected = 0; Next = 1 }
let private prepare service r = Assert.True((service: TestDouble).Prepare r); Assert.Equal(Some Applied, service.Decide r); Assert.True(service.DeliverDecision r)
let private ack (service: TestDouble) r =
    let receipt = issuer.IssueReceipt r
    Assert.True(service.SendReceipt r)
    Assert.True(service.Acknowledge(r, receipt, true))
    receipt
let private complete (service: TestDouble) r receipt = Assert.True(service.Complete(r, issuer.IssueEvidence receipt, true))
let private verifyRestarts (service: TestDouble) r expected =
    let mutable snapshot = service.Snapshot()
    for _ in 1..2 do
        let restored = TestDouble.Restore(snapshot)
        Assert.True(restored.Unresolved)
        Assert.Equal(expected, restored.Find(r.Id).Value.Stage)
        Assert.False(restored.Prepare(request "new"))
        Assert.Equal(None, restored.Decide r)
        snapshot <- restored.Snapshot()

// GH-164 AC-9: each invalid advance and boundary must leave the anchor unchanged.
[<Fact>]
let ``CAS rejects nonmonotonic and overflowing advances`` () =
    for initial, next in [ 0, 0; 0, -1; 0, 100; Int32.MaxValue, Int32.MinValue; Int32.MinValue, Int32.MinValue ] do
        let service = TestDouble(initial)
        let r = { (request (string next)) with Expected = initial; Next = next }
        Assert.True(service.Prepare r)
        Assert.Equal(Some NotApplied, service.Decide r)
        Assert.Equal(initial, service.Current)
    let service = TestDouble(Int32.MaxValue - 1)
    let r = { (request "upper") with Expected = Int32.MaxValue - 1; Next = Int32.MaxValue }
    prepare service r

// GH-164 AC-9: signed fixture receipts bind request, response and authorized issuer.
[<Fact>]
let ``receipt rejects forgery cross operation issuer and replay`` () =
    let service = TestDouble(0)
    let r = request "one"
    prepare service r
    let receipt = issuer.IssueReceipt r
    Assert.True(service.SendReceipt r)
    for bad in [ { receipt with Signature = "forged" }; { receipt with Signature = receipt.Signature.ToUpperInvariant() }; { receipt with Signature = otherKeySignature (receiptBytes receipt) }; issuer.SignReceipt { receipt with OperationId = "other" }; issuer.SignReceipt { receipt with ResponseHash = "other" }; issuer.SignReceipt { receipt with Issuer = "other" }; issuer.IssueReceipt(request "other") ] do
        Assert.False(service.Acknowledge(r, bad, true))
    Assert.True(service.Acknowledge(r, receipt, true))
    Assert.False(service.Acknowledge(r, receipt, true))

// GH-164 AC-9: completion evidence binds the stored receipt including its signature, not only the signed receipt fields.
[<Fact>]
let ``observer evidence rejects a receipt with a changed signature`` () =
    let service = TestDouble(0)
    let r = request "receipt-signature"
    prepare service r
    let receipt = ack service r
    // A second valid low-S signature over the same receipt bytes from the same runner key.
    let resigned = { receipt with Signature = MeasurementHost.AnchorRecord.sign (fixtureKey "fixture-runner") (receiptBytes receipt) |> Convert.ToHexString |> fun x -> x.ToLowerInvariant() }
    Assert.NotEqual<string>(receipt.Signature, resigned.Signature)
    for changed in [ { receipt with Signature = "forged" }; resigned ] do
        Assert.False(service.Complete(r, issuer.IssueEvidence changed, true))
    Assert.True(service.Complete(r, issuer.IssueEvidence receipt, true))

// GH-164 AC-9: completion requires bound independent fixture evidence and cannot replay.
[<Fact>]
let ``observer evidence rejects forgery cross operation issuer and replay`` () =
    let service = TestDouble(0)
    let r = request "one"
    prepare service r
    let receipt = ack service r
    let evidence = issuer.IssueEvidence receipt
    for bad in [ { evidence with Signature = "forged" }; { evidence with Signature = evidence.Signature.ToUpperInvariant() }; { evidence with Signature = otherKeySignature (evidenceBytes evidence) }; issuer.SignEvidence { evidence with OperationId = "other" }; issuer.SignEvidence { evidence with ReceiptHash = "other" }; issuer.SignEvidence { evidence with Issuer = "other" }; issuer.IssueEvidence(issuer.IssueReceipt(request "other")) ] do
        Assert.False(service.Complete(r, bad, true))
    Assert.True(service.Complete(r, evidence, true))
    Assert.False(service.Complete(r, evidence, true))
    Assert.True(service.ConfirmFinalResponse r)
    Assert.False(service.ConfirmFinalResponse r)
    verifyRestarts service r (Completed Applied)

// GH-164 AC-9: persisted snapshots model distinct crash and lost-response boundaries.
[<Fact>]
let ``each uncertain boundary survives reconstruction twice`` () =
    for boundary in 0..5 do
        let service = TestDouble(0)
        let r = request (string boundary)
        Assert.True(service.Prepare r)
        if boundary >= 1 then Assert.Equal(Some Applied, service.Decide r)
        if boundary >= 2 then
            Assert.True(service.DeliverDecision r)
            Assert.True(service.SendReceipt r)
            let receipt = issuer.IssueReceipt r
            if boundary = 2 then Assert.False(service.Acknowledge(r, receipt, false))
            else
                Assert.True(service.Acknowledge(r, receipt, true))
                if boundary >= 4 then complete service r receipt
                if boundary = 5 then Assert.True(service.ConfirmFinalResponse r)
        let expected = match boundary with 0 -> Prepared | 1 | 2 -> Decided Applied | 3 -> Receipt Applied | _ -> Completed Applied
        verifyRestarts service r expected

// GH-164 AC-9: failed receipt storage cannot be retried in the same process.
[<Fact>]
let ``uncertain receipt storage cannot be retried`` () =
    let service = TestDouble(0)
    let r = request "uncertain"
    prepare service r
    let receipt = issuer.IssueReceipt r
    Assert.True(service.SendReceipt r)
    Assert.False(service.Acknowledge(r, receipt, false))
    Assert.False(service.Acknowledge(r, receipt, true))
    Assert.True(service.RunnerUncertain(r.Id))
    Assert.Equal(None, service.Find(r.Id).Value.Receipt)
    verifyRestarts service r (Decided Applied)

// GH-164 AC-9: sealing requires a separate recovery fence and bound approval.
[<Fact>]
let ``sealing requires fenced recovery authorization`` () =
    let first = TestDouble(0)
    let r = request "seal"
    Assert.True(first.Prepare r)
    let auth = issuer.IssueRecoveryAuthorization(r, "recovery-fence")
    Assert.False(first.SealNotApplied(r, auth))
    let service = TestDouble.Restore(first.Snapshot())
    Assert.False(service.SealNotApplied(r, auth))
    Assert.False(service.BeginRecovery(r, { auth with Signature = "forged" }))
    Assert.True(service.BeginRecovery(r, auth))
    for bad in [ { auth with Signature = "forged" }; { auth with Signature = auth.Signature.ToUpperInvariant() }; { auth with Signature = otherKeySignature (authorizationBytes auth) }; issuer.SignRecovery { auth with OperationId = "other" }; issuer.SignRecovery { auth with RequestHash = "other" }; issuer.SignRecovery { auth with Fence = "other" }; issuer.SignRecovery { auth with Issuer = "other" } ] do
        Assert.False(service.SealNotApplied(r, bad))
    Assert.Equal(Prepared, service.Find(r.Id).Value.Stage)
    Assert.True(service.SealNotApplied(r, auth))
    Assert.False(service.SealNotApplied(r, auth))
    Assert.Equal(None, service.Decide r)
    Assert.Equal(0, service.Current)
    verifyRestarts service r (Decided NotApplied)

// GH-164 AC-9: independent preparations are serialized.
[<Fact>]
let ``competing operations cannot both prepare`` () =
    let service = TestDouble(0)
    let tasks = [| for i in 1..16 -> System.Threading.Tasks.Task.Run(fun () -> service.Prepare(request (string i))) |]
    System.Threading.Tasks.Task.WaitAll(tasks |> Array.map (fun t -> t :> System.Threading.Tasks.Task))
    Assert.Equal(1, tasks |> Array.filter (fun t -> t.Result) |> Array.length)

// GH-164 AC-9: a recovery fence rejects a delayed prepared CAS.
[<Fact>]
let ``recovery fence blocks a delayed prepared CAS`` () =
    let service = TestDouble(0)
    let delayed = request "delayed"
    let reservation = request "reservation"
    Assert.True(service.Prepare delayed)
    Assert.True(service.FenceReservation(reservation, issuer.IssueRecoveryAuthorization(reservation, "fence")))
    Assert.Equal(None, service.Decide delayed)
    Assert.Equal(0, service.Current)

// GH-164 AC-9: the fence also blocks completion of an in-flight operation.
[<Fact>]
let ``recovery fence blocks delayed acknowledgements`` () =
    for afterReceipt in [false; true] do
        let service = TestDouble(0)
        let r = request "in-flight"
        prepare service r
        let receipt = issuer.IssueReceipt r
        Assert.True(service.SendReceipt r)
        if afterReceipt then Assert.True(service.Acknowledge(r, receipt, true))
        let reservation = request "reservation"
        Assert.True(service.FenceReservation(reservation, issuer.IssueRecoveryAuthorization(reservation, "fence")))
        if afterReceipt then Assert.False(service.Complete(r, issuer.IssueEvidence receipt, true))
        else Assert.False(service.Acknowledge(r, receipt, true))

// GH-164 AC-9: production anchor is unavailable regardless of fixture evidence.
[<Fact>]
let ``real anchor refuses the protocol`` () =
    let store = MeasurementHost.FormalLock.RefusingAnchorStore() :> MeasurementHost.FormalLock.IAnchorStore
    let fixture = TestDouble(0)
    let fixtureRequest = request "real"
    let state: MeasurementHost.AnchorRecord.AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
    let r: MeasurementHost.AnchorService.CasRequest = { OperationId = "real"; Expected = state; Next = { state with Sequence = 1L; Hash = String.replicate 64 "b" } }
    let receipt = issuer.IssueReceipt fixtureRequest
    let evidence = issuer.IssueEvidence receipt
    Assert.Throws<NotSupportedException>(fun () -> store.Prepare r |> ignore) |> ignore
    Assert.Throws<NotSupportedException>(fun () -> store.Decide r |> ignore) |> ignore
    Assert.Throws<NotSupportedException>(fun () -> store.Acknowledge(r, receipt, true) |> ignore) |> ignore
    Assert.Throws<NotSupportedException>(fun () -> store.Complete(r, evidence, true) |> ignore) |> ignore
    Assert.Throws<NotSupportedException>(fun () -> store.ConfirmFinalResponse r |> ignore) |> ignore

// GH-164 AC-9: decision delivery and receipt transmission have separate observed states.
[<Fact>]
let ``lost decision response and lost receipt transmission preserve distinct boundaries`` () =
    let decisionLost = TestDouble(0)
    let a = request "decision-lost"
    Assert.True(decisionLost.Prepare a)
    Assert.Equal(Some Applied, decisionLost.Decide a)
    Assert.False(decisionLost.RunnerDecisionDelivered(a.Id))
    Assert.False(decisionLost.RunnerReceiptSent(a.Id))
    Assert.False(decisionLost.SendReceipt a)
    verifyRestarts decisionLost a (Decided Applied)
    let receiptLost = TestDouble(0)
    let b = request "receipt-lost"
    prepare receiptLost b
    Assert.True(receiptLost.RunnerDecisionDelivered(b.Id))
    Assert.False(receiptLost.RunnerReceiptSent(b.Id))
    Assert.False(receiptLost.Acknowledge(b, issuer.IssueReceipt b, true))
    verifyRestarts receiptLost b (Decided Applied)
// GH-164 AC-9: uncertain completion storage blocks replay across reconstruction.
[<Fact>]
let ``uncertain completion storage cannot be retried`` () =
    let service = TestDouble(0)
    let r = request "completion-uncertain"
    prepare service r
    let receipt = ack service r
    let evidence = issuer.IssueEvidence receipt
    Assert.False(service.Complete(r, evidence, false))
    Assert.False(service.Complete(r, evidence, true))
    Assert.True(service.RunnerUncertain(r.Id))
    Assert.Equal(None, service.Find(r.Id).Value.Evidence)
    verifyRestarts service r (Receipt Applied)

// GH-164 AC-9: the final response before and after receipt leaves identical external records.
[<Fact>]
let ``final response receipt does not distinguish restarted snapshots`` () =
    let service = TestDouble(0)
    let r = request "final-response"
    prepare service r
    let receipt = ack service r
    complete service r receipt
    let before = service.Snapshot()
    Assert.True(service.ConfirmFinalResponse r)
    let after = service.Snapshot()
    Assert.Equal(before, after)
    verifyRestarts (TestDouble.Restore(before)) r (Completed Applied)
    verifyRestarts (TestDouble.Restore(after)) r (Completed Applied)

// GH-164 AC-9: completed records retain the evidence used to authorize completion.
[<Fact>]
let ``completed snapshot retains observer evidence`` () =
    let service = TestDouble(0)
    let r = request "persisted-evidence"
    prepare service r
    let receipt = ack service r
    let evidence = issuer.IssueEvidence receipt
    Assert.True(service.Complete(r, evidence, true))
    let restored = TestDouble.Restore(service.Snapshot())
    let property = typeof<Operation>.GetProperty("Evidence")
    Assert.NotNull(property)
    Assert.Equal(box (Some evidence), property.GetValue(restored.Find(r.Id).Value))

// GH-164 AC-9: receipt write may succeed while its response is lost.
[<Fact>]
let ``receipt response loss preserves write and blocks progress`` () =
    let service = TestDouble(0)
    let r = request "receipt-response-lost"
    prepare service r
    let receipt = issuer.IssueReceipt r
    Assert.True(service.SendReceipt r)
    Assert.False(service.AcknowledgeLostResponse(r, receipt))
    let op = service.Find(r.Id).Value
    Assert.True(service.RunnerUncertain(r.Id))
    Assert.Equal(Receipt Applied, op.Stage)
    Assert.Equal(Some receipt, op.Receipt)
    Assert.False(service.Acknowledge(r, receipt, true))
    Assert.False(service.Complete(r, issuer.IssueEvidence receipt, true))
    let mutable snapshot = service.Snapshot()
    for _ in 1..2 do
        let restored = TestDouble.Restore(snapshot)
        Assert.True(restored.Unresolved)
        Assert.Equal(Some receipt, restored.Find(r.Id).Value.Receipt)
        Assert.False(restored.Prepare(request "new"))
        Assert.False(restored.Complete(r, issuer.IssueEvidence receipt, true))
        snapshot <- restored.Snapshot()

// GH-164 AC-9: completed write and its evidence survive a lost response and both restarts.
[<Fact>]
let ``completed response loss preserves evidence and blocks progress`` () =
    let service = TestDouble(0)
    let r = request "completion-response-lost"
    prepare service r
    let receipt = ack service r
    let evidence = issuer.IssueEvidence receipt
    Assert.False(service.CompleteLostResponse(r, evidence))
    let op = service.Find(r.Id).Value
    Assert.True(service.RunnerUncertain(r.Id))
    Assert.Equal(Completed Applied, op.Stage)
    Assert.Equal(Some evidence, op.Evidence)
    Assert.False(service.ConfirmFinalResponse r)
    Assert.False(service.Complete(r, evidence, true))
    let mutable snapshot = service.Snapshot()
    for _ in 1..2 do
        let restored = TestDouble.Restore(snapshot)
        Assert.True(restored.Unresolved)
        Assert.Equal(Some evidence, restored.Find(r.Id).Value.Evidence)
        Assert.False(restored.Prepare(request "new"))
        Assert.False(restored.ConfirmFinalResponse r)
        snapshot <- restored.Snapshot()



// GH-164 AC-9: callers of the anchor contract can drive both delivery boundaries.
[<Fact>]
let ``interface exposes the delivery boundaries`` () =
    let fixture = TestDouble(0)
    let store = fixture :> MeasurementHost.FormalLock.IFixtureAnchorStore
    let r = request "interface"
    Assert.True(store.Prepare r)
    Assert.Equal(Some Applied, store.Decide r)
    Assert.True(store.DeliverDecision r)
    Assert.True(store.SendReceipt r)
    let receipt = issuer.IssueReceipt r
    Assert.True(store.Acknowledge(r, receipt, true))
    Assert.True(store.Complete(r, issuer.IssueEvidence receipt, true))
    Assert.True(store.ConfirmFinalResponse r)
    let refusing = MeasurementHost.FormalLock.RefusingAnchorStore() :> MeasurementHost.FormalLock.IFixtureAnchorStore
    Assert.Throws<NotSupportedException>(fun () -> refusing.DeliverDecision r |> ignore) |> ignore
    Assert.Throws<NotSupportedException>(fun () -> refusing.SendReceipt r |> ignore) |> ignore

// GH-164 AC-9: service records cannot reveal whether the receipt response arrived.
[<Fact>]
let ``receipt response loss leaves the same external snapshot`` () =
    let r = request "same-receipt"
    let receipt = issuer.IssueReceipt r
    let received, lost = TestDouble(0), TestDouble(0)
    for service in [received; lost] do
        prepare service r
        Assert.True(service.SendReceipt r)
    Assert.True(received.Acknowledge(r, receipt, true))
    Assert.False(lost.AcknowledgeLostResponse(r, receipt))
    Assert.Equal(received.Snapshot(), lost.Snapshot())
    Assert.False(lost.Complete(r, issuer.IssueEvidence receipt, true))
    verifyRestarts received r (Receipt Applied)
    verifyRestarts lost r (Receipt Applied)
    Assert.True(received.Complete(r, issuer.IssueEvidence receipt, true))

// GH-164 AC-9: service records cannot reveal whether completion response arrived.
[<Fact>]
let ``completion response loss leaves the same external snapshot`` () =
    let r = request "same-completion"
    let received, lost = TestDouble(0), TestDouble(0)
    prepare received r
    prepare lost r
    let receipt = ack received r
    Assert.Equal(receipt, ack lost r)
    let evidence = issuer.IssueEvidence receipt
    Assert.True(received.Complete(r, evidence, true))
    Assert.False(lost.CompleteLostResponse(r, evidence))
    Assert.Equal(received.Snapshot(), lost.Snapshot())
    Assert.False(lost.ConfirmFinalResponse r)
    verifyRestarts received r (Completed Applied)
    verifyRestarts lost r (Completed Applied)
    Assert.True(received.ConfirmFinalResponse r)




// GH-164 AC-9: first-state proof consumption is an explicit fixture contract.
[<Fact>]
let ``first state proof contract is available`` () =
    let assembly = typeof<TestDouble>.Assembly
    Assert.NotNull(assembly.GetType("MeasurementHost.FirstState+Fixture"))

let private now = DateTimeOffset.Parse("2026-01-01T00:00:00Z")
let private goodProof () : MeasurementHost.FirstState.Proof =
    MeasurementHost.FirstState.sign { Id = "proof"; Host = "host"; Install = "install"; Scopes = Set.ofList ["disk"];
                                     History = 7; Issued = now; Expires = now.AddMinutes 15.; Nonce = "nonce"; InspectionHash = "inspection";
                                     Issuer = "fixture-installer"; Signature = "" }
let private goodInspection : MeasurementHost.FirstState.Inspection =
    { CompleteHistory = true; CompleteScopes = true; NoPriorInstall = true; NoLoss = true; AccessHeld = true
      GuardHeld = true; NormalLockAbsent = true; RegistryAbsent = true; ClockTrusted = true; NotRevoked = true; CurrentHash = "inspection" }
let private firstFixture () = MeasurementHost.FirstState.Fixture("host", "install", Set.ofList ["disk"], 7)

// GH-164 AC-9: initialization is an explicit fail-closed fixture entry point.
[<Fact>]
let ``automatic initialization fixture is available`` () =
    Assert.NotNull(typeof<TestDouble>.Assembly.GetType("MeasurementHost.InitialChain+AutoInit+Fixture"))

let private withAuto action =
    let dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"))
    System.IO.Directory.CreateDirectory dir |> ignore
    try
        let service = firstFixture ()
        use handoff = new MeasurementHost.Bootstrap.Handoff(service, System.IO.Path.Combine(dir, "guard"), System.IO.Path.Combine(dir, "lock"))
        action dir service handoff
    finally System.IO.Directory.Delete(dir, true)

// GH-164 AC-9: only a complete first-state proof can activate exactly once.
[<Fact>]
let ``automatic initialization activates once and refuses ambiguity`` () =
    withAuto (fun _ service handoff ->
        let init = MeasurementHost.InitialChain.AutoInit.Fixture(service, handoff)
        Assert.True(init.Run(goodProof (), goodInspection, now, "token", "none"))
        let state = service.Snapshot()
        Assert.Equal(MeasurementHost.FirstState.Active "token", state.State)
        Assert.Equal(MeasurementHost.CleanupBarrier.recordHash state.InitialRegistry.Value, state.Anchor.Baselines.Value.RegistryHash)
        Assert.Equal(MeasurementHost.CleanupBarrier.recordHash state.InitialBarrier.Value, state.Anchor.Baselines.Value.BarrierHash)
        Assert.False(init.Run(goodProof (), goodInspection, now, "token", "none")))
    for inspection in [{ goodInspection with NoLoss = false }; { goodInspection with RegistryAbsent = false }; { goodInspection with CompleteHistory = false }; { goodInspection with AccessHeld = false }] do
        withAuto (fun _ service handoff ->
            let init = MeasurementHost.InitialChain.AutoInit.Fixture(service, handoff)
            Assert.False(init.Run(goodProof (), inspection, now, "token", "none"))
            Assert.True(service.Snapshot().RestoreRequired))
    withAuto (fun _ service handoff ->
        let init = MeasurementHost.InitialChain.AutoInit.Fixture(service, handoff)
        Assert.False(init.Run({ goodProof () with Signature = "forged" }, goodInspection, now, "token", "none"))
        Assert.True(service.Snapshot().RestoreRequired))
    withAuto (fun _ service handoff ->
        let genesis: MeasurementHost.CleanupBarrier.Record = { Sequence = 0L; PreviousHash = ""; Event = MeasurementHost.CleanupBarrier.Genesis(MeasurementHost.CleanupBarrier.Registry, "host", "install") }
        service.InjectInitial(Some genesis, None)
        let init = MeasurementHost.InitialChain.AutoInit.Fixture(service, handoff)
        Assert.False(init.Run(goodProof (), goodInspection, now, "token", "none"))
        Assert.Equal(Some genesis, service.Snapshot().InitialRegistry)
        Assert.True(service.Snapshot().Reservation.IsNone)
        Assert.True(service.Snapshot().RestoreRequired))
    withAuto (fun dir service handoff ->
        let path = System.IO.Path.Combine(dir, "guard")
        System.IO.File.WriteAllText(path, "unexpected")
        let init = MeasurementHost.InitialChain.AutoInit.Fixture(service, handoff)
        Assert.False(init.Run(goodProof (), goodInspection, now, "token", "none"))
        System.IO.File.Delete path
        Assert.True(service.Snapshot().RestoreRequired)
        Assert.False(init.Run(goodProof (), goodInspection, now, "retry", "none")))
    withAuto (fun _ service handoff ->
        let init = MeasurementHost.InitialChain.AutoInit.Fixture(service, handoff)
        Assert.True(init.Run(goodProof (), goodInspection, now, "token", "none"))
        let s = service.Snapshot()
        service.InjectInitial(Some { s.InitialRegistry.Value with PreviousHash = "altered" }, s.InitialBarrier)
        Assert.False(init.Run(goodProof (), goodInspection, now, "token", "none"))
        Assert.True(service.Snapshot().RestoreRequired)
        Assert.True(service.ActiveAnchor().IsNone))

// GH-164 AC-9: interruption leaves no reusable virgin state.
[<Fact>]
let ``automatic initialization fences every interrupted step`` () =
    for fault in ["reservation"; "guard"; "consume"; "confirmation"; "lock"; "registry"; "barrier"; "activation"; "readback"] do
        withAuto (fun _ service handoff ->
            let init = MeasurementHost.InitialChain.AutoInit.Fixture(service, handoff)
            Assert.False(init.Run(goodProof (), goodInspection, now, "token", fault))
            Assert.True(service.Snapshot().RestoreRequired)
            Assert.False(init.Run(goodProof (), goodInspection, now, "retry", "none")))

// GH-164 AC-9: reconstruct the authority after the owner disappears without running fail().
[<Fact>]
let ``automatic initialization restores after abandoned reservation at every boundary`` () =
    for stage in [0..7] do
        withAuto (fun dir service handoff ->
            if stage = 0 then Assert.False(handoff.BeginWithFault("token", "after-reservation"))
            else Assert.True(handoff.Begin "token")
            if stage >= 2 then Assert.True(service.Consume(goodProof (), goodInspection, now, "token"))
            if stage >= 3 then Assert.True(service.CompleteConsumption("token", "none"))
            if stage >= 4 then Assert.True(handoff.AcquireNormal "token")
            let chain = MeasurementHost.InitialChain.Fixture(service, handoff, "host", "install", "token")
            if stage >= 5 then Assert.True(chain.PublishRegistry false)
            if stage >= 6 then Assert.True(chain.PublishBarrier false)
            if stage >= 7 then Assert.True(chain.Activate "none")
            let before = service.Snapshot()
            Assert.False(before.RestoreRequired)
            handoff.Crash()
            let attached = service.Attach()
            use retry = new MeasurementHost.Bootstrap.Handoff(attached, System.IO.Path.Combine(dir, "guard"), System.IO.Path.Combine(dir, "lock"))
            Assert.False(MeasurementHost.InitialChain.AutoInit.Fixture(attached, retry).Run(goodProof (), goodInspection, now, "retry", "none"))
            Assert.True(service.Snapshot().RestoreRequired, sprintf "stage %d shared authority" stage)
            let restored = MeasurementHost.FirstState.Fixture("host", "install", Set.ofList ["disk"], 7, before)
            use retrySaved = new MeasurementHost.Bootstrap.Handoff(restored, System.IO.Path.Combine(dir, "guard"), System.IO.Path.Combine(dir, "lock"))
            Assert.False(MeasurementHost.InitialChain.AutoInit.Fixture(restored, retrySaved).Run(goodProof (), goodInspection, now, "retry", "none"))
            Assert.True(restored.Snapshot().RestoreRequired, sprintf "stage %d restored authority" stage))

[<Fact>]
let ``live initialization contender cannot poison reservation`` () =
    withAuto (fun dir service handoff ->
        Assert.True(handoff.Begin "token")
        let rival = service.Attach()
        use other = new MeasurementHost.Bootstrap.Handoff(rival, System.IO.Path.Combine(dir, "guard"), System.IO.Path.Combine(dir, "lock"))
        Assert.False(MeasurementHost.InitialChain.AutoInit.Fixture(rival, other).Run(goodProof (), goodInspection, now, "rival", "none"))
        Assert.False(service.Snapshot().RestoreRequired)
        Assert.True(service.Consume(goodProof (), goodInspection, now, "token")))

// GH-164 AC-9: a stopped owner must fence the already active anchor immediately.
[<Fact>]
let ``owner abort immediately fences active anchor`` () =
    withAuto (fun _ service handoff ->
        let init = MeasurementHost.InitialChain.AutoInit.Fixture(service, handoff)
        Assert.True(init.Run(goodProof (), goodInspection, now, "token", "none"))
        Assert.True(service.ActiveAnchor().IsSome)
        handoff.Crash()
        Assert.True(service.ActiveAnchor().IsNone)
        Assert.True(service.Snapshot().RestoreRequired))

// GH-164 AC-9: a losing handoff cannot stop the winner sharing its service handle.
[<Fact>]
let ``loser cleanup with shared service preserves winner`` () =
    withAuto (fun dir service winner ->
        Assert.True(winner.Begin "winner")
        use loser = new MeasurementHost.Bootstrap.Handoff(service, System.IO.Path.Combine(dir, "guard"), System.IO.Path.Combine(dir, "lock"))
        Assert.False(loser.Begin "loser")
        loser.Crash()
        let observer = service.Attach()
        use retry = new MeasurementHost.Bootstrap.Handoff(observer, System.IO.Path.Combine(dir, "guard"), System.IO.Path.Combine(dir, "lock"))
        Assert.False(MeasurementHost.InitialChain.AutoInit.Fixture(observer, retry).Run(goodProof (), goodInspection, now, "retry", "none"))
        Assert.False(service.Snapshot().RestoreRequired)
        Assert.True(service.Consume(goodProof (), goodInspection, now, "winner"))
        Assert.True(service.CompleteConsumption("winner", "none"))
        Assert.True(winner.AcquireNormal "winner")
        let chain = MeasurementHost.InitialChain.Fixture(service, winner, "host", "install", "winner")
        Assert.True(chain.PublishRegistry false)
        Assert.True(chain.PublishBarrier false)
        Assert.True(chain.Activate "none"))

// GH-164 AC-9: a shared service serializes first runs and survives deletion of local files.
[<Fact>]
let ``automatic initialization serializes contenders and rejects total local deletion`` () =
    withAuto (fun dir service handoff ->
        let a = MeasurementHost.InitialChain.AutoInit.Fixture(service, handoff)
        let other = service.Attach()
        use rival2 = new MeasurementHost.Bootstrap.Handoff(other, System.IO.Path.Combine(dir, "guard"), System.IO.Path.Combine(dir, "lock"))
        let c = MeasurementHost.InitialChain.AutoInit.Fixture(other, rival2)
        let results = [| System.Threading.Tasks.Task.Run(fun () -> a.Run(goodProof (), goodInspection, now, "a", "none")); System.Threading.Tasks.Task.Run(fun () -> c.Run(goodProof (), goodInspection, now, "c", "none")) |]
        System.Threading.Tasks.Task.WaitAll(results |> Array.map (fun x -> x :> System.Threading.Tasks.Task))
        Assert.Equal(1, results |> Array.filter (fun t -> t.Result) |> Array.length)
        handoff.Crash(); rival2.Crash()
        for path in System.IO.Directory.GetFiles dir do System.IO.File.Delete path
        service.InjectInitial(None, None)
        let attacker = service.Attach()
        use retryForged = new MeasurementHost.Bootstrap.Handoff(attacker, System.IO.Path.Combine(dir, "guard"), System.IO.Path.Combine(dir, "lock"))
        Assert.False(MeasurementHost.InitialChain.AutoInit.Fixture(attacker, retryForged).Run({ goodProof () with Signature = "forged" }, goodInspection, now, "forged", "none"))
        Assert.True(service.Snapshot().RestoreRequired)
        Assert.True(service.ActiveAnchor().IsNone)
        let fresh = service.Attach()
        use retry2 = new MeasurementHost.Bootstrap.Handoff(fresh, System.IO.Path.Combine(dir, "guard"), System.IO.Path.Combine(dir, "lock"))
        Assert.False(MeasurementHost.InitialChain.AutoInit.Fixture(fresh, retry2).Run(goodProof (), goodInspection, now, "new", "none"))
        Assert.True(service.Snapshot().RestoreRequired)
        Assert.True(service.ActiveAnchor().IsNone))

// GH-164 AC-9: absent evidence and altered identity or inspection must not consume virgin state.
[<Fact>]
let ``proof validation fails closed`` () =
    let p = goodProof ()
    let inspect = goodInspection
    let cases = [
        { p with Signature = "forged" }, inspect, now
        MeasurementHost.FirstState.sign { p with Host = "other" }, inspect, now
        MeasurementHost.FirstState.sign { p with Install = "other" }, inspect, now
        MeasurementHost.FirstState.sign { p with Scopes = Set.empty }, inspect, now
        MeasurementHost.FirstState.sign { p with History = 6 }, inspect, now
        MeasurementHost.FirstState.sign { p with Issuer = "other" }, inspect, now
        p, inspect, p.Expires
        p, inspect, now.AddSeconds(-1.)
        p, { inspect with ClockTrusted = false }, now
        p, { inspect with NotRevoked = false }, now
        p, { inspect with CompleteHistory = false }, now
        p, { inspect with CompleteScopes = false }, now
        p, { inspect with NoPriorInstall = false }, now
        p, { inspect with NoLoss = false }, now
        p, { inspect with AccessHeld = false }, now
        p, { inspect with GuardHeld = false }, now
        p, { inspect with NormalLockAbsent = false }, now
        p, { inspect with RegistryAbsent = false }, now
        p, { inspect with CurrentHash = "changed" }, now ]
    for proof, inspection, time in cases do
        let f = firstFixture ()
        Assert.True(f.Reserve "token")
        Assert.False(f.Consume(proof, inspection, time, "token"))
        let s = f.Snapshot()
        Assert.Equal(MeasurementHost.FirstState.Virgin, s.State)
        Assert.Empty(s.UsedNonces)
        Assert.Empty(s.Anchor.Operations)

// GH-164 AC-9: history is checked atomically with one-use nonce and CAS decision.
[<Fact>]
let ``history change and competing consumption cannot advance twice`` () =
    let changed = firstFixture ()
    Assert.True(changed.Reserve "token")
    changed.ChangeHistory 8
    Assert.False(changed.Consume(goodProof (), goodInspection, now, "token"))
    Assert.Empty(changed.Snapshot().UsedNonces)
    let f = firstFixture ()
    Assert.True(f.Reserve "token")
    let tasks = [| for _ in 1..16 -> System.Threading.Tasks.Task.Run(fun () -> f.Consume(goodProof (), goodInspection, now, "token")) |]
    System.Threading.Tasks.Task.WaitAll(tasks |> Array.map (fun t -> t :> System.Threading.Tasks.Task))
    Assert.Equal(1, tasks |> Array.filter (fun t -> t.Result) |> Array.length)
    let s = f.Snapshot()
    Assert.Equal(MeasurementHost.FirstState.Initializing "token", s.State)
    Assert.Contains("nonce", s.UsedNonces)
    Assert.Equal(1, s.Anchor.Current)

// GH-164 AC-9: a reservation or unresolved CAS survives two restarts and is never adopted.
[<Fact>]
let ``reservation and uncertain CAS survive restarts`` () =
    for consume in [false; true] do
        let f = firstFixture ()
        Assert.True(f.Reserve "token")
        if consume then Assert.True(f.Consume(goodProof (), goodInspection, now, "token"))
        let mutable snapshot = f.Snapshot()
        for _ in 1..2 do
            let restored = MeasurementHost.FirstState.Fixture("host", "install", Set.ofList ["disk"], 7, snapshot)
            Assert.False(restored.Reserve "other")
            Assert.False(restored.Consume(goodProof (), goodInspection, now, "token"))
            Assert.Equal({ snapshot with RestoreRequired = consume || snapshot.RestoreRequired }, restored.Snapshot())
            snapshot <- restored.Snapshot()




// GH-164 AC-9: compromised inspection cannot be repaired by a second request.
[<Fact>]
let ``inspection uncertainty requires offline restore`` () =
    let f = firstFixture ()
    Assert.True(f.Reserve "token")
    Assert.False(f.Consume(goodProof (), { goodInspection with AccessHeld = false }, now, "token"))
    Assert.False(f.Consume(goodProof (), goodInspection, now, "token"))

// GH-164 AC-9: decision boundaries must be injectable independently.
[<Fact>]
let ``first state transaction exposes each interruption boundary`` () =
    let cases = Microsoft.FSharp.Reflection.FSharpType.GetUnionCases(typeof<MeasurementHost.FirstState.Fault>) |> Array.map _.Name
    Assert.Contains("AfterPrepare", cases)
    Assert.Contains("AfterDecision", cases)

// GH-164 AC-9: the same nonce must be rejected even without other blocking guards.
[<Fact>]
let ``consumed nonce independently rejects replay`` () =
    let seed = firstFixture ()
    let snapshot = { seed.Snapshot() with UsedNonces = Set.singleton "nonce" }
    let f = MeasurementHost.FirstState.Fixture("host", "install", Set.ofList ["disk"], 7, snapshot)
    Assert.True(f.Reserve "token")
    Assert.False(f.Consume(goodProof (), goodInspection, now, "token"))
    let fresh = MeasurementHost.FirstState.sign { goodProof () with Id = "fresh"; Nonce = "new-nonce" }
    Assert.True(f.Consume(fresh, goodInspection, now, "token"))

// GH-164 AC-9: all contenders start together with distinct tokens and proofs.
[<Fact>]
let ``reservation and claims have one winner under synchronized races`` () =
    let f = firstFixture ()
    let count = 8
    use start = new System.Threading.Barrier(count)
    let tasks = [| for i in 1..count -> System.Threading.Tasks.Task.Factory.StartNew((fun () -> start.SignalAndWait() |> ignore; i, f.Reserve(string i)), System.Threading.Tasks.TaskCreationOptions.LongRunning) |]
    System.Threading.Tasks.Task.WaitAll(tasks |> Array.map (fun t -> t :> System.Threading.Tasks.Task))
    let winners = tasks |> Array.map _.Result |> Array.filter snd
    Assert.Single(winners) |> ignore
    let token = string (fst winners[0])
    use claimStart = new System.Threading.Barrier(count)
    let claim i () =
        let proof = MeasurementHost.FirstState.sign { goodProof () with Id = string i; Nonce = "nonce-" + string i }
        claimStart.SignalAndWait() |> ignore
        f.Consume(proof, goodInspection, now, token)
    let claims = [| for i in 1..count -> System.Threading.Tasks.Task.Factory.StartNew(claim i, System.Threading.Tasks.TaskCreationOptions.LongRunning) |]
    System.Threading.Tasks.Task.WaitAll(claims |> Array.map (fun t -> t :> System.Threading.Tasks.Task))
    Assert.Equal(1, claims |> Array.filter _.Result |> Array.length)
    Assert.Single(f.Snapshot().UsedNonces) |> ignore

// GH-164 AC-9: no observable snapshot may split a CAS decision from its consumed nonce.
[<Fact>]
let ``crash boundaries preserve atomic transaction across two restarts`` () =
    for fault in [MeasurementHost.FirstState.BeforeCommit; MeasurementHost.FirstState.AfterPrepare; MeasurementHost.FirstState.AfterDecision; MeasurementHost.FirstState.AfterCommit] do
        let f = firstFixture ()
        Assert.True(f.Reserve "token")
        Assert.False(f.ConsumeWithFault(goodProof (), goodInspection, now, "token", fault))
        let mutable s = f.Snapshot()
        if fault = MeasurementHost.FirstState.AfterCommit then
            Assert.Equal(1, s.Anchor.Current)
            Assert.Equal(MeasurementHost.FirstState.Initializing "token", s.State)
            Assert.Contains("nonce", s.UsedNonces)
        else
            Assert.Equal(0, s.Anchor.Current)
            Assert.Equal(MeasurementHost.FirstState.Virgin, s.State)
            Assert.Empty(s.UsedNonces)
            Assert.Empty(s.Anchor.Operations)
        for _ in 1..2 do
            let r = MeasurementHost.FirstState.Fixture("host", "install", Set.ofList ["disk"], 7, s)
            Assert.False(r.Reserve "other")
            Assert.False(r.Consume(goodProof (), goodInspection, now, "token"))
            Assert.Equal({ s with RestoreRequired = (not s.Anchor.Operations.IsEmpty) || s.RestoreRequired }, r.Snapshot())
            s <- r.Snapshot()

// GH-164 AC-9: reservation write and lost response are distinguishable only by retained state.
[<Fact>]
let ``reservation faults preserve absence or an unadoptable reservation`` () =
    for fault in [MeasurementHost.FirstState.BeforeCommit; MeasurementHost.FirstState.AfterCommit] do
        let f = firstFixture ()
        Assert.False(f.ReserveWithFault("token", fault))
        let mutable s = f.Snapshot()
        Assert.Equal((fault = MeasurementHost.FirstState.AfterCommit), s.Reservation.IsSome)
        Assert.True(s.RestoreRequired)
        for _ in 1..2 do
            let r = MeasurementHost.FirstState.Fixture("host", "install", Set.ofList ["disk"], 7, s)
            Assert.False(r.Reserve "other")
            Assert.False(r.Consume(goodProof (), goodInspection, now, "token"))
            Assert.Equal(s, r.Snapshot())
            s <- r.Snapshot()

// GH-164 AC-9: compromised evidence stays fenced after retries and restarts.
[<Fact>]
let ``inspection fence survives two restarts`` () =
    for bad in [ { goodInspection with AccessHeld = false }; { goodInspection with CurrentHash = "changed" }; { goodInspection with CompleteHistory = false }; { goodInspection with ClockTrusted = false } ] do
        let f = firstFixture ()
        Assert.True(f.Reserve "token")
        Assert.False(f.Consume(goodProof (), bad, now, "token"))
        Assert.True(f.Snapshot().RestoreRequired)
        Assert.False(f.Consume(goodProof (), goodInspection, now, "token"))
        let mutable s = f.Snapshot()
        for _ in 1..2 do
            let r = MeasurementHost.FirstState.Fixture("host", "install", Set.ofList ["disk"], 7, s)
            Assert.False(r.Reserve "new")
            Assert.False(r.Consume(goodProof (), goodInspection, now, "token"))
            Assert.Equal(s, r.Snapshot())
            s <- r.Snapshot()



// GH-164 AC-9: an unauthenticated malformed request cannot poison a valid reservation.
[<Fact>]
let ``malformed request does not poison inspection`` () =
    let f = firstFixture ()
    Assert.True(f.Reserve "token")
    Assert.False(f.Consume({ goodProof () with Signature = "forged" }, { goodInspection with AccessHeld = false }, now, "token"))
    Assert.False(f.Snapshot().RestoreRequired)
    Assert.True(f.Consume(goodProof (), goodInspection, now, "token"))



// GH-164 AC-9: a confirmed rejection is distinct from a lost response.
[<Fact>]
let ``confirmed unapplied reservation can be attempted again`` () =
    let f = firstFixture ()
    Assert.False(f.ReserveWithFault("token", MeasurementHost.FirstState.ConfirmedNotApplied))
    let s = f.Snapshot()
    Assert.False(s.RestoreRequired)
    Assert.True(s.Reservation.IsNone)
    let r = MeasurementHost.FirstState.Fixture("host", "install", Set.ofList ["disk"], 7, s)
    Assert.True(r.Reserve "other")

// GH-164 AC-9: each persisted reservation guard blocks independently.
[<Fact>]
let ``reservation and uncertainty independently block new reservations`` () =
    let seed = firstFixture ()
    let baseline = seed.Snapshot()
    let reservation: MeasurementHost.FirstState.Reservation = { Token = "token"; Host = "host"; Install = "install" }
    for snapshot in [ { baseline with RestoreRequired = true }; { baseline with Reservation = Some reservation } ] do
        let r = MeasurementHost.FirstState.Fixture("host", "install", Set.ofList ["disk"], 7, snapshot)
        Assert.False(r.Reserve "other")
        Assert.Equal(snapshot, r.Snapshot())


// GH-164 AC-9: completion must use the same live CAS, never adopt it after a crash.
[<Fact>]
let ``first state completion retains live transaction and fences every interruption`` () =
    let methodInfo = typeof<MeasurementHost.FirstState.Fixture>.GetMethod("CompleteConsumption", System.Reflection.BindingFlags.Instance ||| System.Reflection.BindingFlags.Public ||| System.Reflection.BindingFlags.NonPublic)
    Assert.NotNull(methodInfo)
    let call (f: MeasurementHost.FirstState.Fixture) fault = methodInfo.Invoke(f, [| box "token"; box fault |]) :?> bool
    let normal = firstFixture ()
    Assert.True(normal.Reserve "token")
    Assert.True(normal.Consume(goodProof (), goodInspection, now, "token"))
    Assert.False(methodInfo.Invoke(normal, [| box "wrong"; box "none" |]) :?> bool)
    Assert.True(call normal "none")
    Assert.Equal(Completed Applied, normal.Snapshot().Anchor.Operations["proof"].Stage)
    Assert.False(call normal "none")
    for fault in [ "before-decision-delivery"; "before-receipt"; "receipt-lost"; "before-completion"; "completion-lost"; "before-final-confirmation" ] do
        let f = firstFixture ()
        Assert.True(f.Reserve "token")
        Assert.True(f.Consume(goodProof (), goodInspection, now, "token"))
        Assert.False(call f fault)
        Assert.False(call f "none")
        let mutable snapshot = f.Snapshot()
        Assert.True(snapshot.RestoreRequired)
        let expected = if fault = "completion-lost" || fault = "before-final-confirmation" then Completed Applied elif fault = "before-completion" || fault = "receipt-lost" then Receipt Applied else Decided Applied
        Assert.Equal(expected, snapshot.Anchor.Operations["proof"].Stage)
        for _ in 1..2 do
            let restored = MeasurementHost.FirstState.Fixture("host", "install", Set.ofList ["disk"], 7, snapshot)
            Assert.False(call restored "none")
            Assert.False(restored.Reserve "other")
            snapshot <- restored.Snapshot()


// GH-164 AC-9: restart classifies each unproven transaction while retaining evidence.
[<Fact>]
let ``first state restart requires restore before and after final confirmation`` () =
    for finish in [false; true] do
        let f = firstFixture ()
        Assert.True(f.Reserve "token")
        Assert.True(f.Consume(goodProof (), goodInspection, now, "token"))
        if finish then Assert.True(f.CompleteConsumption("token", "none"))
        let original = f.Snapshot()
        let mutable snapshot = original
        for _ in 1..2 do
            let restored = MeasurementHost.FirstState.Fixture("host", "install", Set.ofList ["disk"], 7, snapshot)
            let state = restored.Snapshot()
            Assert.True(state.RestoreRequired)
            Assert.Equal(original.Anchor, state.Anchor)
            Assert.Equal(original.Reservation, state.Reservation)
            Assert.True(original.UsedNonces = state.UsedNonces)
            Assert.False(restored.CompleteConsumption("token", "none"))
            snapshot <- state

// GH-164 AC-9: service storage survives a runner crash before its failure handler runs.
[<Fact>]
let ``first state crash preserves each service write`` () =
    for fault, expected in [ "crash-after-receipt-store", Receipt Applied; "crash-after-completion-store", Completed Applied ] do
        let f = firstFixture ()
        Assert.True(f.Reserve "token")
        Assert.True(f.Consume(goodProof (), goodInspection, now, "token"))
        Assert.False(f.CompleteConsumption("token", fault))
        let original = f.Snapshot()
        Assert.Equal(expected, original.Anchor.Operations["proof"].Stage)
        Assert.False(original.RestoreRequired)
        let mutable state = original
        for _ in 1..2 do
            let restored = MeasurementHost.FirstState.Fixture("host", "install", Set.ofList ["disk"], 7, state)
            state <- restored.Snapshot()
            Assert.True(state.RestoreRequired)
            Assert.Equal(original.Anchor, state.Anchor)
            Assert.Equal(original.Reservation, state.Reservation)
            Assert.True(original.UsedNonces = state.UsedNonces)
            Assert.False(restored.CompleteConsumption("token", "none"))

// GH-164 AC-9: the runner observes exactly one successful final response confirmation.
[<Fact>]
let ``first state success observes exactly one final confirmation`` () =
    let property = typeof<MeasurementHost.FirstState.Fixture>.GetProperty("FinalConfirmationCount", System.Reflection.BindingFlags.Instance ||| System.Reflection.BindingFlags.Public ||| System.Reflection.BindingFlags.NonPublic)
    Assert.NotNull(property)
    let f = firstFixture ()
    Assert.True(f.Reserve "token")
    Assert.True(f.Consume(goodProof (), goodInspection, now, "token"))
    Assert.True(f.CompleteConsumption("token", "none"))
    Assert.Equal(1, property.GetValue(f) :?> int)
    Assert.False(f.CompleteConsumption("token", "none"))
    Assert.Equal(1, property.GetValue(f) :?> int)


// GH-164 AC-9: bootstrap handoff fixture is required.
[<Fact>]
let ``bootstrap handoff fixture is available`` () =
    let fixture = System.Reflection.Assembly.Load("MeasurementHost").GetType("MeasurementHost.Bootstrap+Handoff")
    Assert.NotNull(fixture)

// GH-164 AC-9: lock creation requires a live guard and a confirmed first-state CAS.
[<Fact>]
let ``bootstrap requires confirmed CAS and retains both locks`` () =
    let dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"))
    System.IO.Directory.CreateDirectory(dir) |> ignore
    let guard = System.IO.Path.Combine(dir, "bootstrap.guard")
    let normal = System.IO.Path.Combine(dir, "normal.lock")
    try
        let f = firstFixture ()
        use h = new MeasurementHost.Bootstrap.Handoff(f, guard, normal)
        Assert.True(h.Begin "token")
        Assert.False(h.AcquireNormal "token")
        Assert.False(System.IO.File.Exists normal)
        Assert.True(f.Consume(goodProof (), goodInspection, now, "token"))
        Assert.False(h.AcquireNormal "token")
        Assert.True(f.CompleteConsumption("token", "none"))
        Assert.False(h.AcquireNormal "wrong")
        Assert.True(h.AcquireNormal "token")
        Assert.True(h.BothHeld)
        Assert.Throws<System.IO.IOException>(fun () -> MeasurementHost.FormalLock.observedAcquire normal |> ignore) |> ignore
        Assert.False(h.AcquireNormal "token")
    finally System.IO.Directory.Delete(dir, true)

// GH-164 AC-9: crash preserves the guard and reservation; neither restart can adopt it.
[<Fact>]
let ``bootstrap crash refuses restart at each handoff boundary`` () =
    for boundary in 0..2 do
        let dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"))
        System.IO.Directory.CreateDirectory(dir) |> ignore
        let guard = System.IO.Path.Combine(dir, "bootstrap.guard")
        let normal = System.IO.Path.Combine(dir, "normal.lock")
        try
            let f = firstFixture ()
            use h = new MeasurementHost.Bootstrap.Handoff(f, guard, normal)
            Assert.True(h.Begin "token")
            if boundary >= 1 then
                Assert.True(f.Consume(goodProof (), goodInspection, now, "token"))
                Assert.True(f.CompleteConsumption("token", "none"))
            if boundary >= 2 then Assert.True(h.AcquireNormal "token")
            h.Crash()
            Assert.True(System.IO.File.Exists guard)
            let mutable snapshot = f.Snapshot()
            for _ in 1..2 do
                let restored = MeasurementHost.FirstState.Fixture("host", "install", Set.ofList ["disk"], 7, snapshot)
                use retry = new MeasurementHost.Bootstrap.Handoff(restored, guard, normal)
                Assert.False(retry.Begin "other")
                Assert.False(retry.AcquireNormal "token")
                snapshot <- restored.Snapshot()
        finally System.IO.Directory.Delete(dir, true)

// GH-164 AC-9: separate contenders share a single reservation and guard.
[<Fact>]
let ``bootstrap concurrent reservation has one winner`` () =
    let dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"))
    System.IO.Directory.CreateDirectory(dir) |> ignore
    let guard = System.IO.Path.Combine(dir, "bootstrap.guard")
    let normal = System.IO.Path.Combine(dir, "normal.lock")
    try
        let f = firstFixture ()
        use a = new MeasurementHost.Bootstrap.Handoff(f, guard, normal)
        use b = new MeasurementHost.Bootstrap.Handoff(f, guard, normal)
        use start = new System.Threading.Barrier(2)
        let run (h: MeasurementHost.Bootstrap.Handoff) token =
            System.Threading.Tasks.Task.Factory.StartNew((fun () -> start.SignalAndWait() |> ignore; h.Begin token), System.Threading.Tasks.TaskCreationOptions.LongRunning)
        let one, two = run a "one", run b "two"
        System.Threading.Tasks.Task.WaitAll([| one :> System.Threading.Tasks.Task; two :> System.Threading.Tasks.Task |])
        Assert.Equal(1, [one.Result; two.Result] |> List.filter id |> List.length)
    finally System.IO.Directory.Delete(dir, true)

// GH-164 AC-9: recovery fences the in-flight CAS before opening either lock.
[<Fact>]
let ``recovery fences and verifies stopped processes before lock acquisition`` () =
    let dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"))
    System.IO.Directory.CreateDirectory(dir) |> ignore
    let guard = System.IO.Path.Combine(dir, "bootstrap.guard")
    let normal = System.IO.Path.Combine(dir, "normal.lock")
    try
        System.IO.File.WriteAllText(normal, "evidence")
        let original = TestDouble(0)
        let r = request "recovery-bootstrap"
        Assert.True(original.Prepare r)
        let restored = TestDouble.Restore(original.Snapshot())
        let auth = issuer.IssueRecoveryAuthorization(r, "fence")
        use recovery = new MeasurementHost.Bootstrap.Recovery(restored, r, auth, guard, normal)
        Assert.False(recovery.AcquireGuard true)
        Assert.False(recovery.AcquireNormal())
        Assert.True(recovery.Fence())
        Assert.False(recovery.AcquireGuard false)
        Assert.False(System.IO.File.Exists guard)
        Assert.False(recovery.AcquireNormal())
        Assert.True(recovery.AcquireGuard true)
        Assert.True(recovery.AcquireNormal())
        (recovery :> IDisposable).Dispose()
        Assert.Equal("evidence", System.IO.File.ReadAllText(normal))
        Assert.False(restored.Prepare(request "delayed"))
    finally System.IO.Directory.Delete(dir, true)

// GH-164 AC-9: an uncertain CAS must never create the normal lock.
[<Fact>]
let ``bootstrap refuses uncertain CAS completion`` () =
    let dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"))
    System.IO.Directory.CreateDirectory(dir) |> ignore
    let guard = System.IO.Path.Combine(dir, "bootstrap.guard")
    let normal = System.IO.Path.Combine(dir, "normal.lock")
    try
        let f = firstFixture ()
        use h = new MeasurementHost.Bootstrap.Handoff(f, guard, normal)
        Assert.True(h.Begin "token")
        Assert.True(f.Consume(goodProof (), goodInspection, now, "token"))
        Assert.False(f.CompleteConsumption("token", "completion-lost"))
        Assert.False(h.AcquireNormal "token")
        Assert.False(System.IO.File.Exists normal)
        h.Crash()
        let snapshot = f.Snapshot()
        for _ in 1..2 do
            let restored = MeasurementHost.FirstState.Fixture("host", "install", Set.ofList ["disk"], 7, snapshot)
            use retry = new MeasurementHost.Bootstrap.Handoff(restored, guard, normal)
            Assert.False(retry.Begin "other")
    finally System.IO.Directory.Delete(dir, true)

// GH-164 AC-9: a pre-existing guard or normal lock is preserved and cannot be adopted.
[<Fact>]
let ``bootstrap preserves existing files`` () =
    for existing in ["bootstrap.guard"; "normal.lock"] do
        let dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"))
        System.IO.Directory.CreateDirectory(dir) |> ignore
        let guard = System.IO.Path.Combine(dir, "bootstrap.guard")
        let normal = System.IO.Path.Combine(dir, "normal.lock")
        let target = System.IO.Path.Combine(dir, existing)
        try
            System.IO.File.WriteAllText(target, "original")
            let f = firstFixture ()
            use h = new MeasurementHost.Bootstrap.Handoff(f, guard, normal)
            Assert.False(h.Begin "token")
            Assert.Equal("original", System.IO.File.ReadAllText(target))
            Assert.True(f.Snapshot().Reservation.IsNone)
        finally System.IO.Directory.Delete(dir, true)

// GH-164 AC-9: a crash after reservation or guard creation cannot be retried.
[<Fact>]
let ``bootstrap interrupted reservation or guard requires restore`` () =
    for fault in ["after-reservation"; "after-create"] do
        let dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"))
        System.IO.Directory.CreateDirectory(dir) |> ignore
        let guard = System.IO.Path.Combine(dir, "bootstrap.guard")
        let normal = System.IO.Path.Combine(dir, "normal.lock")
        try
            let f = firstFixture ()
            use h = new MeasurementHost.Bootstrap.Handoff(f, guard, normal)
            Assert.False(h.BeginWithFault("token", fault))
            Assert.True(f.Snapshot().Reservation.IsSome)
            Assert.Equal((fault = "after-create"), System.IO.File.Exists guard)
            Assert.False(h.Begin "token")
            for _ in 1..2 do
                let restored = MeasurementHost.FirstState.Fixture("host", "install", Set.ofList ["disk"], 7, f.Snapshot())
                use retry = new MeasurementHost.Bootstrap.Handoff(restored, guard, normal)
                Assert.False(retry.Begin "other")
                Assert.False(retry.AcquireNormal "token")
        finally System.IO.Directory.Delete(dir, true)

// GH-164 AC-9: a crash between exclusive create and lock leaves the file as evidence.
[<Fact>]
let ``bootstrap create and lock gap requires restore`` () =
    for normalGap in [false; true] do
        let dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"))
        System.IO.Directory.CreateDirectory(dir) |> ignore
        let guard = System.IO.Path.Combine(dir, "bootstrap.guard")
        let normal = System.IO.Path.Combine(dir, "normal.lock")
        try
            let f = firstFixture ()
            use h = new MeasurementHost.Bootstrap.Handoff(f, guard, normal)
            if normalGap then
                Assert.True(h.Begin "token")
                Assert.True(f.Consume(goodProof (), goodInspection, now, "token"))
                Assert.True(f.CompleteConsumption("token", "none"))
                Assert.False(h.AcquireNormalWithFault("token", true))
                Assert.True(System.IO.File.Exists normal)
            else
                Assert.False(h.BeginWithFault("token", "guard-created-before-lock"))
            Assert.True(System.IO.File.Exists guard)
            Assert.False(h.AcquireNormal "token")
            h.Crash()
            let mutable snapshot = f.Snapshot()
            for _ in 1..2 do
                let restored = MeasurementHost.FirstState.Fixture("host", "install", Set.ofList ["disk"], 7, snapshot)
                use retry = new MeasurementHost.Bootstrap.Handoff(restored, guard, normal)
                Assert.False(retry.Begin "new")
                snapshot <- restored.Snapshot()
        finally System.IO.Directory.Delete(dir, true)

// GH-164 AC-9: a recovery fence must serialize with reservation-only initialization.
[<Fact>]
let ``reservation recovery fence blocks the delayed first-state CAS`` () =
    let f = firstFixture ()
    Assert.True(f.Reserve "token")
    let methodInfo = typeof<MeasurementHost.FirstState.Fixture>.GetMethod("FenceReservation", System.Reflection.BindingFlags.Instance ||| System.Reflection.BindingFlags.Public ||| System.Reflection.BindingFlags.NonPublic)
    Assert.NotNull(methodInfo)
    let r = { Id = "token"; Hash = sprintf "%A" ("host", "install", "token"); Expected = 0; Next = 1 }
    let auth = issuer.IssueRecoveryAuthorization(r, "fence")
    Assert.True(methodInfo.Invoke(f, [| box "token"; box auth |]) :?> bool)
    Assert.Equal(Some "fence", f.Snapshot().Anchor.RecoveryFence)
    Assert.False(f.Consume(goodProof (), goodInspection, now, "token"))
    let mutable snapshot = f.Snapshot()
    for _ in 1..2 do
        let restored = MeasurementHost.FirstState.Fixture("host", "install", Set.ofList ["disk"], 7, snapshot)
        Assert.False(restored.Reserve "other")
        Assert.False(restored.Consume(goodProof (), goodInspection, now, "token"))
        snapshot <- restored.Snapshot()
        Assert.Equal(Some "fence", snapshot.Anchor.RecoveryFence)

// GH-164 AC-9: the reservation fence rejects a forged or differently bound approval.
[<Fact>]
let ``reservation fence verifies authorization and identity`` () =
    let f = firstFixture ()
    Assert.True(f.Reserve "token")
    let r = { Id = "token"; Hash = sprintf "%A" ("host", "install", "token"); Expected = 0; Next = 1 }
    let good = issuer.IssueRecoveryAuthorization(r, "fence")
    for bad in [ { good with Signature = "forged" }; issuer.SignRecovery { good with OperationId = "other" }; issuer.SignRecovery { good with RequestHash = "other" }; issuer.SignRecovery { good with Issuer = "other" } ] do
        Assert.False(f.FenceReservation("token", bad))
        Assert.True(f.Snapshot().Anchor.RecoveryFence.IsNone)
    Assert.False(f.FenceReservation("other", good))
    Assert.True(f.FenceReservation("token", good))
    Assert.False(f.FenceReservation("token", good))

// GH-164 AC-9: both orders are forced at the service transaction boundary.
[<Fact>]
let ``reservation fence serializes with first state CAS`` () =
    for fenceFirst in [true; false] do
        let runner = firstFixture ()
        Assert.True(runner.Reserve "token")
        let recovery = runner.Attach()
        let r = { Id = "token"; Hash = sprintf "%A" ("host", "install", "token"); Expected = 0; Next = 1 }
        let auth = issuer.IssueRecoveryAuthorization(r, "fence")
        use entered = new System.Threading.ManualResetEventSlim(false)
        use release = new System.Threading.ManualResetEventSlim(false)
        let pause () = entered.Set(); if not (release.Wait(TimeSpan.FromSeconds(10.0))) then failwith "boundary timeout"
        if fenceFirst then recovery.BeforeFence <- pause else runner.BeforeConsume <- pause
        let run work = System.Threading.Tasks.Task.Factory.StartNew((fun () -> work ()), System.Threading.Tasks.TaskCreationOptions.LongRunning)
        let first = run (fun () -> if fenceFirst then recovery.FenceReservation("token", auth) else runner.Consume(goodProof (), goodInspection, now, "token"))
        try
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10.0)), "first operation did not reach boundary")
            Assert.False((if fenceFirst then runner else recovery).TryServiceGate(), "callers do not share the held service boundary")
            release.Set()
            Assert.True(first.Wait(TimeSpan.FromSeconds(10.0)))
            let second = if fenceFirst then runner.Consume(goodProof (), goodInspection, now, "token") else recovery.FenceReservation("token", auth)
            Assert.True(first.Result)
            Assert.Equal(not fenceFirst, second)
            Assert.Equal(Some "fence", runner.Snapshot().Anchor.RecoveryFence)
        finally release.Set()

// GH-164 AC-9: reservation recovery fences the same service before opening the guard.
[<Fact>]
let ``reservation recovery holds fence before guard`` () =
    let dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"))
    System.IO.Directory.CreateDirectory(dir) |> ignore
    let guard = System.IO.Path.Combine(dir, "bootstrap.guard")
    let normal = System.IO.Path.Combine(dir, "normal.lock")
    try
        let f = firstFixture ()
        Assert.True(f.Reserve "token")
        let r = { Id = "token"; Hash = sprintf "%A" ("host", "install", "token"); Expected = 0; Next = 1 }
        let auth = issuer.IssueRecoveryAuthorization(r, "fence")
        use recovery = new MeasurementHost.Bootstrap.Recovery(f, "token", auth, guard, normal)
        Assert.False(recovery.AcquireGuard true)
        Assert.True(recovery.Fence())
        Assert.False(f.Consume(goodProof (), goodInspection, now, "token"))
        Assert.False(recovery.AcquireNormal())
        Assert.True(recovery.AcquireGuard true)
        Assert.True(System.IO.File.Exists guard)
        Assert.False(recovery.AcquireNormal())
    finally System.IO.Directory.Delete(dir, true)

// GH-164 AC-9: a recovery client and a delayed runner share the service fence.
[<Fact>]
let ``recovery fence reaches the original runner through shared service`` () =
    let runner = firstFixture ()
    Assert.True(runner.Reserve "token")
    let attach = typeof<MeasurementHost.FirstState.Fixture>.GetMethod("Attach", System.Reflection.BindingFlags.Instance ||| System.Reflection.BindingFlags.Public ||| System.Reflection.BindingFlags.NonPublic)
    Assert.NotNull(attach)
    let recovery = attach.Invoke(runner, [||]) :?> MeasurementHost.FirstState.Fixture
    let r = { Id = "token"; Hash = sprintf "%A" ("host", "install", "token"); Expected = 0; Next = 1 }
    let auth = issuer.IssueRecoveryAuthorization(r, "shared-fence")
    Assert.True(recovery.FenceReservation("token", auth))
    Assert.False(runner.Consume(goodProof (), goodInspection, now, "token"))
    Assert.Equal(Some "shared-fence", runner.Snapshot().Anchor.RecoveryFence)

// GH-164 AC-9: an applied decision and lost completion remain fenced and unchanged.
[<Fact>]
let ``recovery fences applied first state without discarding its decision`` () =
    for fault in [ "after-decision"; "completion-lost" ] do
        let runner = firstFixture ()
        Assert.True(runner.Reserve "token")
        if fault = "after-decision" then
            Assert.False(runner.ConsumeWithFault(goodProof (), goodInspection, now, "token", MeasurementHost.FirstState.AfterCommit))
        else
            Assert.True(runner.Consume(goodProof (), goodInspection, now, "token"))
            Assert.False(runner.CompleteConsumption("token", "completion-lost"))
        let before = runner.Snapshot()
        let recovered = runner.Attach()
        let r = { Id = "token"; Hash = sprintf "%A" ("host", "install", "token"); Expected = 0; Next = 1 }
        let auth = issuer.IssueRecoveryAuthorization(r, "fence")
        Assert.True(recovered.FenceReservation("token", auth))
        let mutable snapshot = recovered.Snapshot()
        Assert.True(before.Anchor.Operations = snapshot.Anchor.Operations)
        Assert.Equal(before.Anchor.Current, snapshot.Anchor.Current)
        Assert.Equal(Some "fence", snapshot.Anchor.RecoveryFence)
        for _ in 1..2 do
            let restarted = runner.Attach()
            Assert.False(restarted.Consume(goodProof (), goodInspection, now, "token"))
            Assert.False(restarted.CompleteConsumption("token", "none"))
            snapshot <- restarted.Snapshot()
            Assert.Equal(Some "fence", snapshot.Anchor.RecoveryFence)
            Assert.True(before.Anchor.Operations = snapshot.Anchor.Operations)

// GH-164 AC-9: recovery after a confirmed CAS also blocks normal lock handoff.
[<Fact>]
let ``shared fence blocks completion and normal lock handoff`` () =
    let dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"))
    System.IO.Directory.CreateDirectory(dir) |> ignore
    let guard = System.IO.Path.Combine(dir, "bootstrap.guard")
    let normal = System.IO.Path.Combine(dir, "normal.lock")
    try
        let runner = firstFixture ()
        use handoff = new MeasurementHost.Bootstrap.Handoff(runner, guard, normal)
        Assert.True(handoff.Begin "token")
        Assert.True(runner.Consume(goodProof (), goodInspection, now, "token"))
        Assert.True(runner.CompleteConsumption("token", "none"))
        let recovery = runner.Attach()
        let r = { Id = "token"; Hash = sprintf "%A" ("host", "install", "token"); Expected = 0; Next = 1 }
        Assert.True(recovery.FenceReservation("token", issuer.IssueRecoveryAuthorization(r, "fence")))
        Assert.False(handoff.AcquireNormal "token")
        Assert.False(System.IO.File.Exists normal)
    finally System.IO.Directory.Delete(dir, true)

// GH-164 AC-9: an in-flight runner cannot confirm after a recovery fence.
[<Fact>]
let ``shared fence blocks pending CAS completion`` () =
    let runner = firstFixture ()
    Assert.True(runner.Reserve "token")
    Assert.True(runner.Consume(goodProof (), goodInspection, now, "token"))
    let recovery = runner.Attach()
    let r = { Id = "token"; Hash = sprintf "%A" ("host", "install", "token"); Expected = 0; Next = 1 }
    Assert.True(recovery.FenceReservation("token", issuer.IssueRecoveryAuthorization(r, "fence")))
    let before = runner.Snapshot()
    Assert.False(runner.CompleteConsumption("token", "none"))
    Assert.Equal(before, runner.Snapshot())

// GH-164 AC-9: initial baselines and activation are fixture-only and require overlapping locks.
let private withInitial action =
    let dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"))
    System.IO.Directory.CreateDirectory dir |> ignore
    try
        let service = firstFixture ()
        use handoff = new MeasurementHost.Bootstrap.Handoff(service, System.IO.Path.Combine(dir, "bootstrap.guard"), System.IO.Path.Combine(dir, "normal.lock"))
        Assert.True(handoff.Begin "token")
        Assert.True(service.Consume(goodProof (), goodInspection, now, "token"))
        Assert.True(service.CompleteConsumption("token", "none"))
        Assert.True(handoff.AcquireNormal "token")
        let chain = MeasurementHost.InitialChain.Fixture(service, handoff, "host", "install", "token")
        action service handoff chain
    finally System.IO.Directory.Delete(dir, true)

[<Fact>]
let ``initial chains commit distinct bound baseline heads in one service decision`` () =
    withInitial (fun service handoff chain ->
        Assert.True(handoff.BothHeld)
        Assert.True(chain.PublishRegistry false)
        Assert.True(chain.PublishBarrier false)
        Assert.True(chain.Activate "none")
        let local = chain.Snapshot()
        let state = service.Snapshot()
        let heads = state.Anchor.Baselines.Value
        Assert.Equal(MeasurementHost.FirstState.Active "token", state.State)
        Assert.Equal(2, state.Anchor.Current)
        Assert.Equal(0L, heads.RegistrySequence)
        Assert.Equal(0L, heads.BarrierSequence)
        Assert.Equal(MeasurementHost.CleanupBarrier.recordHash local.Registry.Value, heads.RegistryHash)
        Assert.Equal(MeasurementHost.CleanupBarrier.recordHash local.Barrier.Value, heads.BarrierHash)
        Assert.True(heads.RegistryHash <> heads.BarrierHash)
        Assert.Equal("host", heads.Host)
        Assert.Equal("install", heads.Install)
        Assert.Equal("token", heads.Token)
        Assert.Equal(2, state.Anchor.Operations.Count)
        let r = MeasurementHost.FirstState.Fixture("host", "install", Set.ofList ["disk"], 7, state)
        Assert.True(r.Snapshot().RestoreRequired))

// GH-164 AC-9: partial publication and every uncertain CAS boundary retain originals and fence retries.
[<Fact>]
let ``initial chains crash and lost CAS responses require restoration twice`` () =
    for fault in [ "registry"; "barrier"; "after-prepare"; "after-decision"; "decision-lost"; "receipt-lost"; "completion-lost"; "before-final"; "after-final" ] do
        withInitial (fun service handoff chain ->
            if fault = "registry" then Assert.False(chain.PublishRegistry true)
            else
                Assert.True(chain.PublishRegistry false)
                if fault = "barrier" then Assert.False(chain.PublishBarrier true)
                else
                    Assert.True(chain.PublishBarrier false)
                    Assert.False(chain.Activate fault)
            let original = chain.Snapshot()
            Assert.True(original.Stopped)
            Assert.True(original.Registry.IsSome)
            let mutable saved = service.Snapshot()
            Assert.True(saved.RestoreRequired)
            if fault = "after-decision" || fault = "decision-lost" || fault = "receipt-lost" || fault = "completion-lost" || fault = "before-final" || fault = "after-final" then
                Assert.Equal(MeasurementHost.FirstState.Active "token", saved.State)
                Assert.True(saved.Anchor.Baselines.IsSome)
            else Assert.True(saved.Anchor.Baselines.IsNone)
            for _ in 1..2 do
                let restored = MeasurementHost.FirstState.Fixture("host", "install", Set.ofList ["disk"], 7, saved)
                let retry = MeasurementHost.InitialChain.Fixture(restored, handoff, "host", "install", "token", original)
                Assert.False(retry.PublishRegistry false)
                Assert.False(retry.Activate "none")
                Assert.Equal(original, retry.Snapshot())
                Assert.False(restored.Reserve "new")
                saved <- restored.Snapshot())

// GH-164 AC-9: bootstrap handoff loss, duplicate records and missing heads cannot advance the service.
[<Fact>]
let ``initial chains reject missing records duplicates and lost handoff`` () =
    withInitial (fun service _ chain ->
        Assert.False(chain.PublishBarrier false)
        Assert.True(service.Snapshot().RestoreRequired)
        Assert.True(service.Snapshot().Anchor.Baselines.IsNone))
    withInitial (fun service _ chain ->
        Assert.True(chain.PublishRegistry false)
        Assert.False(chain.PublishRegistry false)
        Assert.True(service.Snapshot().Anchor.Baselines.IsNone))
    withInitial (fun service handoff chain ->
        Assert.True(chain.PublishRegistry false)
        handoff.Crash()
        Assert.False(chain.PublishBarrier false)
        Assert.True(service.Snapshot().RestoreRequired)
        Assert.True(service.Snapshot().Anchor.Baselines.IsNone))

// GH-164 AC-9: service must bind both heads to the prepared request and apply them atomically.
[<Fact>]
let ``initial CAS rejects altered payload and retains no partial heads`` () =
    let service = TestDouble(1)
    let h : MeasurementHost.AnchorContract.Baselines = { Host = "host"; Install = "install"; Token = "token"; RegistrySequence = 0L; RegistryHash = String.replicate 64 "a"; BarrierSequence = 0L; BarrierHash = String.replicate 64 "b" }
    let r = { Id = "activate"; Hash = MeasurementHost.AnchorProtocol.baselineRequestHash h; Expected = 1; Next = 2 }
    Assert.True(service.PrepareInitial r)
    Assert.Equal(None, service.Decide r)
    Assert.Equal(None, service.DecideInitial(r, { h with BarrierHash = String.replicate 64 "c" }))
    Assert.Equal(1, service.Current)
    Assert.True(service.Snapshot().Baselines.IsNone)
    Assert.Equal(Some Applied, service.DecideInitial(r, h))
    Assert.Equal(Some h, service.Snapshot().Baselines)
    Assert.Equal(2, service.Current)


// GH-164 AC-9: a lock held for another service or another host cannot authorize publication.
[<Fact>]
let ``initial publication binds handoff and installation identity`` () =
    withInitial (fun service handoff _ ->
        let wrong = MeasurementHost.InitialChain.Fixture(service, handoff, "other", "install", "token")
        Assert.False(wrong.PublishRegistry false)
        Assert.True(wrong.Snapshot().Registry.IsNone)
        Assert.True(service.Snapshot().RestoreRequired))
    withInitial (fun _ handoff _ ->
        let other = firstFixture ()
        let wrong = MeasurementHost.InitialChain.Fixture(other, handoff, "host", "install", "token")
        Assert.False(wrong.PublishRegistry false)
        Assert.True(wrong.Snapshot().Registry.IsNone))

// GH-164 AC-9: baseline hash formats and sequence numbers are validated independently of the request hash.
[<Fact>]
let ``initial CAS rejects invalid baseline values`` () =
    let h : MeasurementHost.AnchorContract.Baselines = { Host = "host"; Install = "install"; Token = "token"; RegistrySequence = 0L; RegistryHash = String.replicate 64 "a"; BarrierSequence = 0L; BarrierHash = String.replicate 64 "b" }
    for bad in [ {h with RegistryHash = "bad"}; {h with BarrierHash = "bad"}; {h with RegistrySequence = 1L}; {h with BarrierSequence = 1L}; {h with Host = ""}; {h with Install = ""}; {h with Token = ""} ] do
        let service = TestDouble(1)
        let r = { Id = "invalid"; Hash = MeasurementHost.AnchorProtocol.baselineRequestHash bad; Expected = 1; Next = 2 }
        Assert.True(service.PrepareInitial r)
        Assert.Equal(None, service.DecideInitial(r, bad))
        Assert.Equal(1, service.Current)
        Assert.True(service.Snapshot().Baselines.IsNone)

// GH-164 AC-9: publishers sharing one installation must not create independent initial chains.
[<Fact>]
let ``initial publishers share creation state across instances`` () =
    withInitial (fun service handoff first ->
        let second = MeasurementHost.InitialChain.Fixture(service, handoff, "host", "install", "token")
        Assert.True(first.PublishRegistry false)
        Assert.False(second.PublishRegistry false)
        Assert.True(first.Snapshot().Registry.IsSome)
        Assert.True(service.Snapshot().RestoreRequired))

// GH-164 AC-9: a newly constructed publisher must not adopt partially published records.
[<Fact>]
let ``initial publisher cannot restart partial publication without saved snapshot`` () =
    withInitial (fun service handoff first ->
        Assert.True(first.PublishRegistry false)
        let second = MeasurementHost.InitialChain.Fixture(service, handoff, "host", "install", "token")
        Assert.False(second.PublishRegistry false)
        Assert.False(second.PublishBarrier false)
        Assert.True(service.Snapshot().RestoreRequired))

// GH-164 AC-9: expected bytes and SHA-256 are independently fixed, not produced by recordHash.
[<Fact>]
let ``initial genesis values match independent serialization vectors`` () =
    withInitial (fun service _ chain ->
        Assert.True(chain.PublishRegistry false)
        Assert.True(chain.PublishBarrier false)
        let local = chain.Snapshot()
        let r = local.Registry.Value
        let b = local.Barrier.Value
        Assert.Equal(0L, r.Sequence)
        Assert.Equal("", r.PreviousHash)
        Assert.Equal(MeasurementHost.CleanupBarrier.Genesis(MeasurementHost.CleanupBarrier.Registry, "host", "install"), r.Event)
        Assert.Equal(0L, b.Sequence)
        Assert.Equal("", b.PreviousHash)
        Assert.Equal(MeasurementHost.CleanupBarrier.Genesis(MeasurementHost.CleanupBarrier.Barrier, "host", "install"), b.Event)
        Assert.True(chain.Activate "none")
        let heads = service.Snapshot().Anchor.Baselines.Value
        // Python hashlib over 000000000000000000000104686f737407696e7374616c6c.
        Assert.Equal("79c7135a896a4b1f8fb411157342233a910e1c393ed5e03a1632e25483efa7e1", heads.RegistryHash)
        // Python hashlib over 000000000000000000000004686f737407696e7374616c6c.
        Assert.Equal("fa588e233bf35bb889793008e40f9c4269d112ba782068b7804f4a21da136978", heads.BarrierHash))

// GH-164 AC-9: concurrent publishers share a single no-replace decision.
[<Fact>]
let ``initial registry publication has one winner across concurrent instances`` () =
    withInitial (fun service handoff first ->
        let second = MeasurementHost.InitialChain.Fixture(service, handoff, "host", "install", "token")
        use start = new System.Threading.Barrier(2)
        let run (chain: MeasurementHost.InitialChain.Fixture) =
            System.Threading.Tasks.Task.Factory.StartNew((fun () -> start.SignalAndWait() |> ignore; chain.PublishRegistry false), System.Threading.Tasks.TaskCreationOptions.LongRunning)
        let a, b = run first, run second
        System.Threading.Tasks.Task.WaitAll([|a :> System.Threading.Tasks.Task; b :> System.Threading.Tasks.Task|])
        Assert.Equal(1, [a.Result; b.Result] |> List.filter id |> List.length)
        Assert.Equal(first.Snapshot().Registry, second.Snapshot().Registry)
        Assert.True(service.Snapshot().RestoreRequired))

// GH-164 AC-9: corrupted or replayed genesis records cannot authorize either baseline.
[<Fact>]
let ``initial activation refuses tampered and replayed genesis records`` () =
    for change in 0..7 do
        withInitial (fun service _ chain ->
            Assert.True(chain.PublishRegistry false)
            Assert.True(chain.PublishBarrier false)
            let original = chain.Snapshot()
            let registry, barrier = original.Registry.Value, original.Barrier.Value
            let corruptedRegistry, corruptedBarrier =
                match change with
                | 0 -> Some {registry with Sequence = 1L}, Some barrier
                | 1 -> Some {registry with PreviousHash = "previous"}, Some barrier
                | 2 -> Some {registry with Event = MeasurementHost.CleanupBarrier.Genesis(MeasurementHost.CleanupBarrier.Registry, "other", "install")}, Some barrier
                | 3 -> Some {registry with Event = MeasurementHost.CleanupBarrier.Genesis(MeasurementHost.CleanupBarrier.Registry, "host", "other")}, Some barrier
                | 4 -> Some barrier, Some registry
                | 5 -> Some registry, Some {barrier with Sequence = 1L}
                | 6 -> Some registry, Some {barrier with PreviousHash = "previous"}
                | _ -> None, Some barrier
            service.InjectInitial(corruptedRegistry, corruptedBarrier)
            Assert.False(chain.Activate "none")
            Assert.Equal(corruptedRegistry, chain.Snapshot().Registry)
            Assert.Equal(corruptedBarrier, chain.Snapshot().Barrier)
            Assert.True(service.Snapshot().RestoreRequired)
            Assert.True(service.Snapshot().Anchor.Baselines.IsNone))

// GH-164 AC-9: service snapshots retain a partial chain across reconstruction twice.
[<Fact>]
let ``initial partial chain remains shared evidence after two service restarts`` () =
    withInitial (fun service _ chain ->
        Assert.False(chain.PublishRegistry true)
        let original = service.Snapshot()
        Assert.True(original.InitialRegistry.IsSome)
        let mutable saved = original
        for _ in 1..2 do
            let restored = MeasurementHost.FirstState.Fixture("host", "install", Set.ofList ["disk"], 7, saved)
            Assert.Equal(original.InitialRegistry, restored.Snapshot().InitialRegistry)
            Assert.True(restored.Snapshot().InitialBarrier.IsNone)
            Assert.False(restored.Reserve "new")
            saved <- restored.Snapshot())

// GH-164 AC-9: another publisher cannot continue a chain whose first record it did not create.
[<Fact>]
let ``initial publisher cannot adopt a competing registry`` () =
    withInitial (fun service handoff first ->
        Assert.True(first.PublishRegistry false)
        let rival = MeasurementHost.InitialChain.Fixture(service, handoff, "host", "install", "token")
        Assert.False(rival.PublishBarrier false)
        Assert.True(first.Snapshot().Barrier.IsNone)
        Assert.True(service.Snapshot().RestoreRequired))

// GH-164 AC-9: an observer cannot replay another publisher's completed local records.
[<Fact>]
let ``initial publisher cannot replay another publisher's completed records`` () =
    withInitial (fun service handoff first ->
        Assert.True(first.PublishRegistry false)
        Assert.True(first.PublishBarrier false)
        let originals = first.Snapshot()
        let rival = MeasurementHost.InitialChain.Fixture(service, handoff, "host", "install", "token")
        Assert.False(rival.Activate "none")
        Assert.Equal(originals.Registry, rival.Snapshot().Registry)
        Assert.Equal(originals.Barrier, rival.Snapshot().Barrier)
        Assert.True(service.Snapshot().RestoreRequired)
        Assert.True(service.Snapshot().Anchor.Baselines.IsNone))

// GH-164 AC-9: the restore fence is visible before a rejected contender releases the handoff locks.
[<Fact>]
let ``initial contender fences before releasing handoff`` () =
    withInitial (fun service handoff first ->
        Assert.True(first.PublishRegistry false)
        let rival = MeasurementHost.InitialChain.Fixture(service, handoff, "host", "install", "token")
        let mutable observed = false
        handoff.BeforeHandoffReturn <- fun () -> observed <- service.Snapshot().RestoreRequired
        Assert.False(rival.PublishRegistry false)
        Assert.True(observed))

// GH-164 AC-9: a registration fixture must be present before roots can be protected.
[<Fact>]
let ``registry implementation exists`` () =
    let registry = typeof<MeasurementHost.AnchorContract.Request>.Assembly.GetType("MeasurementHost.RootRegistry+Fixture")
    Assert.NotNull(registry)

open MeasurementHost.RootRegistryValidation

let private root plan run path id ancestors : MeasurementHost.RootRegistry.Root =
    { Plan = plan; Run = run; Path = path; Volume = "volume"; FileId = id; Ancestors = ancestors; Created = 1L; Empty = true; Verified = true }
let private rootA = root "p" "r" "/a" "a" ["root"]

// GH-164 AC-9: the complete chain and its service head advance together.
[<Fact>]
let ``registry advances protected head and rejects overlaps in either direction`` () =
    let f = MeasurementHost.RootRegistry.Fixture()
    let before = f.Snapshot()
    Assert.True(f.Register(rootA, "none"))
    let after = f.Snapshot()
    Assert.Equal(1, after.Records.Length)
    Assert.Equal(1L, after.Anchor.Baselines.Value.RegistrySequence)
    Assert.True(before.Anchor.Baselines.Value.RegistryHash <> after.Anchor.Baselines.Value.RegistryHash)
    for bad in [ root "p" "r" "/other" "other" ["root"]; root "q" "s" "/a/child" "b" ["root"; "a"]; root "q" "s" "/alias" "a" ["root"]; root "q" "s" "/a" "different" ["root"] ] do
        Assert.False(f.Register(bad, "none"))
    Assert.Equal(after, f.Snapshot())
    let g = MeasurementHost.RootRegistry.Fixture()
    Assert.True(g.Register(root "p" "r" "/a/child" "b" ["root"; "a"], "none"))
    Assert.False(g.Register(root "q" "s" "/a" "a" ["root"], "none"))
    Assert.True(f.Register(root "q" "s" "/ab" "b" ["root"], "none"))

// GH-164 AC-9: every uncertain step preserves evidence and refuses continuation after reconstruction.
[<Fact>]
let ``registry injected crashes remain fenced across restarts`` () =
    for fault in ["before-publish"; "after-publish"; "after-prepare"; "after-decision"; "decision-lost"; "before-receipt"; "receipt-lost"; "after-receipt"; "before-completion"; "completion-lost"; "after-completion"; "before-final"; "after-final"; "readback"] do
        let f = MeasurementHost.RootRegistry.Fixture()
        Assert.False(f.Register(rootA, fault))
        let mutable saved = f.Snapshot()
        Assert.True(saved.Stopped)
        Assert.Equal((if fault = "before-publish" then 0 else 1), saved.Records.Length)
        for _ in 1..2 do
            let restarted = MeasurementHost.RootRegistry.Fixture(saved = saved)
            Assert.False(restarted.Register(root "q" "s" "/b" "b" ["root"], "none"))
            Assert.Equal(saved, restarted.Snapshot())
            saved <- restarted.Snapshot()

// GH-164 AC-9: shared publication serializes overlapping concurrent requests.
[<Fact>]
let ``concurrent registrations serialize the shared chain`` () =
    let first = MeasurementHost.RootRegistry.Fixture()
    let second = first.Attach()
    use barrier = new System.Threading.Barrier(2)
    let run (f: MeasurementHost.RootRegistry.Fixture) item =
        System.Threading.Tasks.Task.Factory.StartNew((fun () -> barrier.SignalAndWait() |> ignore; f.Register(item, "none")), System.Threading.Tasks.TaskCreationOptions.LongRunning)
    let a = run first rootA
    let b = run second (root "q" "s" "/a/child" "b" ["root"; "a"])
    System.Threading.Tasks.Task.WaitAll([|a :> System.Threading.Tasks.Task; b :> System.Threading.Tasks.Task|])
    Assert.Equal(1, [a.Result; b.Result] |> List.filter id |> List.length)
    Assert.Equal(1, first.Snapshot().Records.Length)
    Assert.Equal(first.Snapshot(), second.Snapshot())

// GH-164 AC-9: corrupted or rolled-back local evidence never advances the anchor.
[<Fact>]
let ``registry refuses tampering and stale anchor`` () =
    let f = MeasurementHost.RootRegistry.Fixture()
    Assert.True(f.Register(rootA, "none"))
    let good = f.Snapshot()
    let r = good.Records.Head
    for bad in [ { good with Records = [] }; { good with Records = [{r with PreviousHash = "broken"}] }; { good with Records = [{r with Root = {r.Root with Plan = "changed"}}] } ] do
        let restarted = MeasurementHost.RootRegistry.Fixture(saved = bad)
        Assert.False(restarted.Register(root "q" "s" "/b" "b" ["root"], "none"))
        Assert.True(bad.Records = restarted.Snapshot().Records)

// GH-164 AC-9: atomic head CAS binds old and new values and cannot use the generic decision.
[<Fact>]
let ``registry CAS binds identity sequence and hash atomically`` () =
    let f = MeasurementHost.RootRegistry.Fixture()
    let initial = f.Snapshot().Anchor
    let s = TestDouble.Restore(initial)
    let b = initial.Baselines.Value
    let next : RegistryUpdate = { Host = b.Host; Install = b.Install; PreviousSequence = 0L; PreviousHash = b.RegistryHash; Sequence = 1L; Hash = String.replicate 64 "b" }
    let r = { Id = "registry"; Hash = registryRequestHash next; Expected = 2; Next = 3 }
    Assert.True(s.PrepareRegistry r)
    Assert.Equal(None, s.Decide r)
    for bad in [ {next with Host = "other"}; {next with PreviousHash = String.replicate 64 "c"}; {next with Sequence = 2L}; {next with Hash = "bad"} ] do
        Assert.Equal(None, s.DecideRegistry(r, bad))
        Assert.Equal(Some b, s.Snapshot().Baselines)
    Assert.Equal(Some Applied, s.DecideRegistry(r, next))
    Assert.Equal(3, s.Current)
    Assert.Equal(1L, s.Snapshot().Baselines.Value.RegistrySequence)
    Assert.Equal(next.Hash, s.Snapshot().Baselines.Value.RegistryHash)



// GH-164 AC-9: live local corruption is detected before another publication.
[<Fact>]
let ``registry detects changed local chain while live`` () =
    for change in 0..2 do
        let f = MeasurementHost.RootRegistry.Fixture()
        Assert.True(f.Register(rootA, "none"))
        let r = f.Snapshot().Records.Head
        let bad = match change with 0 -> [] | 1 -> [{r with PreviousHash = "broken"}] | _ -> [{r with Root = {r.Root with Plan = "changed"}}]
        f.InjectRecords bad
        Assert.False(f.Register(root "q" "s" "/b" "b" ["root"], "none"))
        Assert.True(f.Snapshot().Stopped)
        Assert.True(f.Snapshot().Records = bad)

// GH-164 AC-9: an unverified or nonempty candidate never enters the registry.
[<Fact>]
let ``registry rejects unverified nonempty or malformed candidates`` () =
    for bad in [{rootA with Empty = false}; {rootA with Verified = false}; {rootA with Path = "/a/../b"}; {rootA with Ancestors = ["a"]}] do
        let f = MeasurementHost.RootRegistry.Fixture()
        Assert.False(f.Register(bad, "none"))
        Assert.Empty(f.Snapshot().Records)

// GH-164 AC-9: even a correctly hashed request cannot advance a different previous head.
[<Fact>]
let ``registry CAS rejects a correctly bound stale head`` () =
    let initial = MeasurementHost.RootRegistry.Fixture().Snapshot().Anchor
    let s = TestDouble.Restore(initial)
    let b = initial.Baselines.Value
    let update : RegistryUpdate = { Host = b.Host; Install = b.Install; PreviousSequence = 0L; PreviousHash = String.replicate 64 "c"; Sequence = 1L; Hash = String.replicate 64 "b" }
    let r = { Id = "stale"; Hash = registryRequestHash update; Expected = 2; Next = 3 }
    Assert.True(s.PrepareRegistry r)
    Assert.Equal(None, s.DecideRegistry(r, update))
    Assert.Equal(Some b, s.Snapshot().Baselines)


// GH-164 AC-9: the registry advances the same live service activated by both initial chains.
[<Fact>]
let ``registry uses the activated initial chain service`` () =
    withInitial (fun service _ chain ->
        Assert.True(chain.PublishRegistry false)
        Assert.True(chain.PublishBarrier false)
        Assert.True(chain.Activate "none")
        let active = service.ActiveAnchor().Value
        let f = MeasurementHost.RootRegistry.Fixture(activeAnchor = active)
        Assert.True(f.Register(rootA, "none"))
        Assert.Equal(1L, service.Snapshot().Anchor.Baselines.Value.RegistrySequence)
        Assert.Equal(f.Snapshot().Anchor.Baselines, service.Snapshot().Anchor.Baselines))


// GH-164 AC-9: independently constructed runners share the same authority and publication state.
[<Fact>]
let ``registry runners on one active authority cannot overlook published evidence`` () =
    withInitial (fun service _ chain ->
        Assert.True(chain.PublishRegistry false)
        Assert.True(chain.PublishBarrier false)
        Assert.True(chain.Activate "none")
        let authority = service.ActiveAnchor().Value
        let first = MeasurementHost.RootRegistry.Fixture(activeAnchor = authority)
        let second = MeasurementHost.RootRegistry.Fixture(activeAnchor = authority)
        Assert.False(first.Register(rootA, "after-publish"))
        Assert.False(second.Register(root "q" "s" "/b" "b" ["root"], "none"))
        Assert.Equal(first.Snapshot(), second.Snapshot())
        Assert.Single(second.Snapshot().Records) |> ignore)

// GH-164 AC-9: successful registration must not invalidate initialization confirmation.
[<Fact>]
let ``active anchor can be reacquired after completed registry updates`` () =
    withInitial (fun service _ chain ->
        Assert.True(chain.PublishRegistry false)
        Assert.True(chain.PublishBarrier false)
        Assert.True(service.ActiveAnchor().IsNone)
        Assert.True(chain.Activate "none")
        let first = MeasurementHost.RootRegistry.Fixture(activeAnchor = service.ActiveAnchor().Value)
        Assert.True(first.Register(rootA, "none"))
        let again = service.ActiveAnchor()
        Assert.True(again.IsSome)
        let second = MeasurementHost.RootRegistry.Fixture(activeAnchor = again.Value)
        Assert.True(second.Register(root "p2" "r2" "/b" "b" ["root"], "none"))
        Assert.Equal(2L, service.Snapshot().Anchor.Baselines.Value.RegistrySequence))

// GH-164 AC-9: each independent guard rejects an invalid payload even when its request hash matches.
[<Fact>]
let ``registry CAS rejects independently rehashed invalid payloads`` () =
    let initial = MeasurementHost.RootRegistry.Fixture().Snapshot().Anchor
    let b = initial.Baselines.Value
    let good : RegistryUpdate = { Host = b.Host; Install = b.Install; PreviousSequence = 0L; PreviousHash = b.RegistryHash; Sequence = 1L; Hash = String.replicate 64 "b" }
    let cases = [ "host", {good with Host = "other"}; "install", {good with Install = "other"};
                  "previous-sequence", {good with PreviousSequence = 1L; Sequence = 2L};
                  "previous-hash", {good with PreviousHash = String.replicate 64 "c"};
                  "sequence", {good with Sequence = 2L}; "hash", {good with Hash = "bad"} ]
    for name, update in cases do
        let s = TestDouble.Restore(initial)
        let r = { Id = name; Hash = registryRequestHash update; Expected = 2; Next = 3 }
        Assert.True(s.PrepareRegistry r)
        Assert.True(s.DecideRegistry(r, update).IsNone, name)
        Assert.Equal(Some b, s.Snapshot().Baselines)
        Assert.Equal(2, s.Current)

open System
open Xunit
open MeasurementHost.CleanupBarrier
open MeasurementHost.Recovery
open MeasurementHost.RecoveryValidation
open MeasurementHost.AnchorProtocol

let genesis: MeasurementHost.CleanupBarrier.Record = { Sequence = 0L; PreviousHash = ""; Event = Genesis(Barrier, "host", "install") }
let active: MeasurementHost.CleanupBarrier.Record =
    { Sequence = 1L; PreviousHash = MeasurementHost.CleanupBarrier.recordHash genesis; Event = Active { Token = "child"; PlanId = "plan"; RunId = "run"; Series = "warm"; Attempt = 0; Group = "group"; Isolation = "isolation" } }
let recoveryNow = DateTimeOffset.Parse("2026-12-19T00:00:00Z")
let recoveryDigest (bytes: byte array) = System.Security.Cryptography.SHA256.HashData(bytes) |> Convert.ToHexString |> fun x -> x.ToLowerInvariant()
let recoveryEvidenceBytes = [System.Text.Encoding.UTF8.GetBytes("cleanup-evidence")]
let recoveryLocalBytes = System.Text.Encoding.UTF8.GetBytes("local-snapshot")
let recoveryRegistryGenesis: MeasurementHost.CleanupBarrier.Record = { Sequence = 0L; PreviousHash = ""; Event = Genesis(Registry, "host", "install") }
let rawEvidence = { ProcessesStopped = true; DescendantsEnded = true; BootstrapHeld = true; NormalLockPresent = true; NormalLockHeld = true; AccessHeld = true; Offline = true; ClockTrusted = true; NotRevoked = true; SnapshotsSigned = true; LogsContinuous = true; DecisionsSealed = true; FileIdentityHeld = true; NoConflict = true; EvidenceBytes = recoveryEvidenceBytes; EvidenceHashes = List.map recoveryDigest recoveryEvidenceBytes; LocalSnapshotBytes = recoveryLocalBytes; LocalSnapshotHash = recoveryDigest recoveryLocalBytes; ObserverHead = String.replicate 64 "c"; RegistryHead = MeasurementHost.CleanupBarrier.recordHash recoveryRegistryGenesis; ServiceGeneration = 1L; FenceGeneration = 1L; ServiceSnapshot = None; ObserverSnapshot = None }
let releaseEvidence: MeasurementHost.Recovery.ReleaseEvidence = { GuardIdentity = MeasurementHost.AnchorRecord.guardIdentityText 1UL 0UL 2UL; GuardIdentityValid = true; RemovalApproved = true; GuardRemoved = true; ParentFlushed = true; NormalLockHeld = true; AccessHeld = true; DescendantsEnded = true; CompletionReviewed = true }
let recoveryBaseline = { Host = "host"; Install = "install"; Token = "token"; RegistrySequence = 0L; RegistryHash = rawEvidence.RegistryHead; BarrierSequence = 1L; BarrierHash = MeasurementHost.CleanupBarrier.recordHash active }
let recoveryResolved: MeasurementHost.CleanupBarrier.Record = { Sequence = 2L; PreviousHash = recoveryBaseline.BarrierHash; Event = Resolved("child", IsolationEnded) }
let recoveryAfter = { recoveryBaseline with BarrierSequence = 2L; BarrierHash = MeasurementHost.CleanupBarrier.recordHash recoveryResolved }
let approval = { SchemaVersion = 1; RecoveryId = "recovery"; HostId = "host"; InstallId = "install"; OperationId = "operation"; Scope = "barrier"; Reason = "interrupted"; BeforeAnchor = { Revision = 0; Baselines = Some recoveryBaseline }; AfterAnchor = { Revision = 1; Baselines = Some recoveryAfter }; RegistryHead = rawEvidence.RegistryHead; BarrierHead = MeasurementHost.CleanupBarrier.recordHash active; EvidenceHashes = rawEvidence.EvidenceHashes; Decision = "resolve"; ApproverId = "fixture-approver"; ApprovalTime = recoveryNow; ApprovalExpiry = recoveryNow.AddMinutes 5.; FenceId = "recovery"; FenceGeneration = 1L; ServiceGeneration = 1L; ObserverHead = rawEvidence.ObserverHead; LocalSnapshotHash = rawEvidence.LocalSnapshotHash; ResolvedOperationIds = []; PreviousRecoveryHash = ""; Signature = "" }
let evidence = MeasurementHost.Recovery.signSnapshots approval rawEvidence
let private recoveryFixtureWith (trust: MeasurementHost.GuardRemovalTrust.Trust) observed =
    let initial = TestDouble(0).Snapshot()
    let anchor = TestDouble.Restore({ initial with Baselines = Some recoveryBaseline }, trust = trust.Source)
    anchor, MeasurementHost.Recovery.Fixture(anchor, [genesis; active], observed)
let private recoveryFixture trust = recoveryFixtureWith trust evidence
// Remaining list item 15: a recovery is applied only after the waited restore plan approval of its record in the trust
// chain, so the test approves the plan of the record it passes (or reuses the plan of the same recovery) and then recovers.
let private recover (trust: MeasurementHost.GuardRemovalTrust.Trust) (service: MeasurementHost.Recovery.Fixture) (operatorId: string, record: MeasurementHost.Recovery.Record, observed, now, fault: string) =
    if not (obj.ReferenceEquals(record, null)) then trust.ApprovePlan record |> ignore
    service.Recover(operatorId, record, observed, now, fault)

// GH-164 AC-9: fixture record bytes use exactly the proposed field names.
[<Fact>]
let ``recovery record serializes the approved fields`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let encoded = MeasurementHost.Recovery.recordBytes approval
    use document = System.Text.Json.JsonDocument.Parse(encoded.AsMemory())
    let actual = document.RootElement.EnumerateObject() |> Seq.map _.Name |> Set.ofSeq
    let expected = set ["schemaVersion"; "recoveryId"; "hostId"; "installId"; "operationId"; "scope"; "reason"; "beforeAnchor"; "afterAnchor"; "registryHead"; "barrierHead"; "evidenceHashes"; "decision"; "approverId"; "approvalTime"; "approvalExpiry"; "fenceId"; "fenceGeneration"; "serviceGeneration"; "observerHead"; "localSnapshotHash"; "resolvedOperationIds"; "previousRecoveryHash"; "signature"]
    Assert.True((actual = expected))
    Assert.Equal(recoveryDigest encoded, MeasurementHost.Recovery.recordHash approval)

// GH-164 AC-9: a fenced host remains closed until an independently approved recovery resolves its active barrier.
[<Fact>]
let ``approved recovery appends a resolution without replacing the original`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, service = recoveryFixture trust
    Assert.False(service.CanRun())
    Assert.False(anchor.Prepare(request "before-fence"))
    Assert.True(service.Fence("recovery"))
    Assert.True(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
    Assert.False(service.CanRun())
    let recordBytes = MeasurementHost.Recovery.recordBytes approval
    Assert.False(anchor.ReleaseOfflineRecovery("recovery", "unauthorized", recordBytes, releaseEvidence, recoveryNow, trust.Approve(approval, releaseEvidence)))
    Assert.False(anchor.ReleaseOfflineRecovery("recovery", "fixture-operator", recordBytes, releaseEvidence, recoveryNow, 0L))
    Assert.False(service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, 0L, "none"))
    Assert.True(service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, trust.Approve(approval, releaseEvidence), "none"))
    let state = service.Snapshot()
    Assert.False(state.RestoreRequired)
    Assert.Equal(None, state.Fence)
    Assert.Equal(3, state.Barrier.Length)
    Assert.Equal(active, state.Barrier.[1])
    Assert.Equal(1, state.Records.Length)
    Assert.True(service.CanRun())
    Assert.False(service.Fence("recovery"))
    let saved = service.Snapshot()
    let withoutHistory = MeasurementHost.Recovery.Fixture.Restore(TestDouble.Restore(anchor.Snapshot(), trust = trust.Source), { saved with Records = [] }, evidence)
    Assert.False(withoutHistory.CanRun())
    let withoutReleaseProof = MeasurementHost.Recovery.Fixture.Restore(TestDouble.Restore(anchor.Snapshot(), trust = trust.Source), { saved with ReleaseEvidence = None }, evidence)
    Assert.False(withoutReleaseProof.CanRun())
    let withoutDurability = MeasurementHost.Recovery.Fixture.Restore(TestDouble.Restore(anchor.Snapshot(), trust = trust.Source), { saved with GuardDeletionDurable = false }, evidence)
    Assert.False(withoutDurability.CanRun())
    let staleObserver = { evidence with ObserverHead = String.replicate 64 "e" }
    let changedObserver = MeasurementHost.Recovery.Fixture.Restore(TestDouble.Restore(anchor.Snapshot(), trust = trust.Source), saved, staleObserver)
    Assert.False(changedObserver.CanRun())
    let staleGeneration = { evidence with ServiceGeneration = 2L }
    let changedGeneration = MeasurementHost.Recovery.Fixture.Restore(TestDouble.Restore(anchor.Snapshot(), trust = trust.Source), saved, staleGeneration)
    Assert.False(changedGeneration.CanRun())
    let oldBarrier = MeasurementHost.Recovery.Fixture.Restore(TestDouble.Restore(anchor.Snapshot(), trust = trust.Source), { saved with Barrier = [genesis; active] }, evidence)
    Assert.False(oldBarrier.CanRun())
    Assert.True(anchor.Prepare(request "after-recovery"))

// GH-164 AC-9: a reconstructed anchor must not accept a CAS before its recovery proof is verified.
[<Fact>]
let ``reconstructed recovery anchor blocks CAS until its proof is verified`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, service = recoveryFixture trust
    Assert.True(service.Fence("recovery"))
    Assert.True(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
    Assert.True(service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, trust.Approve(approval, releaseEvidence), "none"))
    let savedAnchor = anchor.Snapshot()
    let savedRecovery = service.Snapshot()
    let missingHead = TestDouble.Restore({ savedAnchor with RecoveryHead = "" }, trust = trust.Source)
    Assert.False(missingHead.Prepare(request "missing-recovery-head"))
    let onlyGeneration = TestDouble.Restore({ savedAnchor with RecoveryHead = ""; RecoveryReleaseHash = ""; RecoveryIds = Set.empty; RecoveredOperations = Set.empty }, trust = trust.Source)
    Assert.False(onlyGeneration.Prepare(request "recovery-generation-only"))
    let untrusted = TestDouble.Restore(savedAnchor, trust = trust.Source)
    Assert.False(untrusted.EnableVerifiedRecoveryIfStandalone())
    Assert.False(untrusted.Prepare(request "forged-verification"))
    for corrupted in [ { savedRecovery with Records = [] }; { savedRecovery with ReleaseProofs = [] }; { savedRecovery with Barrier = [genesis; active] } ] do
        let reconstructed = TestDouble.Restore(savedAnchor, trust = trust.Source)
        Assert.False(reconstructed.Prepare(request "before-validation"))
        let verifier = MeasurementHost.Recovery.Fixture.Restore(reconstructed, corrupted, evidence)
        Assert.False(verifier.CanRun())
        Assert.False(reconstructed.Prepare(request "after-rejected-validation"))
    let explicitFalse = TestDouble.Restore(savedAnchor, startBlocked = false, trust = trust.Source)
    Assert.False(explicitFalse.Prepare(request "explicit-false"))
    let reconstructed = TestDouble.Restore(savedAnchor, trust = trust.Source)
    let verifier = MeasurementHost.Recovery.Fixture.Restore(reconstructed, savedRecovery, evidence)
    Assert.True(verifier.CanRun())
    Assert.True(reconstructed.Prepare(request "after-validation"))

// GH-164 AC-9: replaying an earlier release record keeps a reconstructed anchor blocked.
[<Fact>]
let ``reconstructed recovery cannot replay a prior release to admit CAS`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, service = recoveryFixture trust
    Assert.True(service.Fence("recovery"))
    Assert.True(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
    Assert.True(service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, trust.Approve(approval, releaseEvidence), "none"))
    let saved = anchor.Snapshot()
    let reconstructed = TestDouble.Restore(saved, trust = trust.Source)
    let pending = Set.difference (saved.Operations |> Map.keys |> Set.ofSeq) saved.RecoveredOperations
    Assert.False(reconstructed.Prepare(request "before-replay"))
    reconstructed.BeginOfflineRecovery("probe-next") |> ignore
    reconstructed.ApplyOfflineRecovery("probe-next", saved.Baselines, saved.Baselines.Value, pending, saved.RecoveryHead, saved.RecoveryHead) |> ignore
    reconstructed.CompleteOfflineRecovery("probe-next", saved.RecoveryHead) |> ignore
    reconstructed.ReleaseOfflineRecovery("probe-next", "fixture-operator", MeasurementHost.Recovery.recordBytes approval, releaseEvidence, recoveryNow, trust.Approve(approval, releaseEvidence)) |> ignore
    let next = request "after-replay"
    Assert.False(reconstructed.Prepare(next))
    Assert.Equal(None, reconstructed.Decide(next))

[<Fact>]
let ``recovery rejects unchanged head after validating prior history`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, service = recoveryFixture trust
    Assert.True(service.Fence("recovery"))
    Assert.True(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
    Assert.True(service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, trust.Approve(approval, releaseEvidence), "none"))
    let saved = anchor.Snapshot()
    let reconstructed = TestDouble.Restore(saved, trust = trust.Source)
    Assert.True(reconstructed.VerifyRecovery(service.Snapshot(), evidence))
    Assert.True(reconstructed.EnableVerifiedRecoveryIfStandalone())
    Assert.True(reconstructed.BeginOfflineRecovery("probe-next"))
    let pending = Set.difference (saved.Operations |> Map.keys |> Set.ofSeq) saved.RecoveredOperations
    Assert.False(reconstructed.ApplyOfflineRecovery("probe-next", saved.Baselines, saved.Baselines.Value, pending, saved.RecoveryHead, saved.RecoveryHead))

// GH-164 AC-9: a fresh release record cannot unblock an anchor whose prior history was not validated.
[<Fact>]
let ``reconstructed recovery stays blocked after releasing a fresh record`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, service = recoveryFixture trust
    Assert.True(service.Fence("recovery"))
    Assert.True(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
    Assert.True(service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, trust.Approve(approval, releaseEvidence), "none"))
    let saved = anchor.Snapshot()
    let reconstructed = TestDouble.Restore(saved, trust = trust.Source)
    let pending = Set.difference (saved.Operations |> Map.keys |> Set.ofSeq) saved.RecoveredOperations
    let fresh = { approval with RecoveryId = "probe-next"; FenceId = "probe-next"; FenceGeneration = saved.RecoveryFenceGeneration + 1L; PreviousRecoveryHash = saved.RecoveryHead }
    let freshHead = MeasurementHost.Recovery.recordHash fresh
    Assert.True(reconstructed.BeginOfflineRecovery("probe-next"))
    Assert.True(reconstructed.ApplyOfflineRecovery("probe-next", saved.Baselines, saved.Baselines.Value, pending, saved.RecoveryHead, freshHead))
    Assert.True(reconstructed.CompleteOfflineRecovery("probe-next", freshHead))
    Assert.True(reconstructed.ReleaseOfflineRecovery("probe-next", "fixture-operator", MeasurementHost.Recovery.recordBytes fresh, releaseEvidence, recoveryNow, trust.Approve(fresh, releaseEvidence)))
    let next = request "after-fresh-release"
    Assert.False(reconstructed.Prepare(next))
    Assert.Equal(None, reconstructed.Decide(next))

let private releaseFreshRecovery (trust: MeasurementHost.GuardRemovalTrust.Trust) (target: TestDouble) (saved: MeasurementHost.AnchorContract.Snapshot) =
    let pending = Set.difference (saved.Operations |> Map.keys |> Set.ofSeq) saved.RecoveredOperations
    let fresh = { approval with RecoveryId = "probe-next"; FenceId = "probe-next"; FenceGeneration = saved.RecoveryFenceGeneration + 1L; PreviousRecoveryHash = saved.RecoveryHead }
    let freshHead = MeasurementHost.Recovery.recordHash fresh
    Assert.True(target.BeginOfflineRecovery("probe-next"))
    Assert.True(target.ApplyOfflineRecovery("probe-next", saved.Baselines, saved.Baselines.Value, pending, saved.RecoveryHead, freshHead))
    Assert.True(target.CompleteOfflineRecovery("probe-next", freshHead))
    Assert.True(target.ReleaseOfflineRecovery("probe-next", "fixture-operator", MeasurementHost.Recovery.recordBytes fresh, releaseEvidence, recoveryNow, trust.Approve(fresh, releaseEvidence)))

// GH-164 AC-9: restarting an anchor with recovery history requires validating that history again.
[<Fact>]
let ``restarted recovery anchor stays blocked after releasing a fresh record`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, service = recoveryFixture trust
    Assert.True(service.Fence("recovery"))
    Assert.True(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
    Assert.True(service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, trust.Approve(approval, releaseEvidence), "none"))
    Assert.True(anchor.Prepare(request "before-restart"))
    Assert.True(anchor.Decide(request "before-restart").IsSome)
    anchor.Restart()
    Assert.False(anchor.Prepare(request "after-restart"))
    releaseFreshRecovery trust anchor (anchor.Snapshot())
    let next = request "after-restart-release"
    Assert.False(anchor.Prepare(next))
    Assert.Equal(None, anchor.Decide(next))

// GH-164 AC-9: invalidating a verified anchor requires validating its history again.
[<Fact>]
let ``invalidated recovery anchor stays blocked after releasing a fresh record`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, service = recoveryFixture trust
    Assert.True(service.Fence("recovery"))
    Assert.True(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
    Assert.True(service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, trust.Approve(approval, releaseEvidence), "none"))
    let saved = anchor.Snapshot()
    let reconstructed = TestDouble.Restore(saved, trust = trust.Source)
    Assert.True(reconstructed.VerifyRecovery(service.Snapshot(), evidence))
    reconstructed.InvalidateRecoveryVerification()
    Assert.False(reconstructed.Prepare(request "after-invalidate"))
    releaseFreshRecovery trust reconstructed saved
    let next = request "after-invalidate-release"
    Assert.False(reconstructed.Prepare(next))
    Assert.Equal(None, reconstructed.Decide(next))

// GH-164 AC-9: recovery input without history or release proofs cannot verify a reconstructed anchor.
[<Fact>]
let ``reconstructed anchor rejects verification without recovery history`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, service = recoveryFixture trust
    Assert.True(service.Fence("recovery"))
    Assert.True(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
    Assert.True(service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, trust.Approve(approval, releaseEvidence), "none"))
    let saved = anchor.Snapshot()
    let recovery = service.Snapshot()
    for corrupted in [ { recovery with Records = [] }; { recovery with ReleaseProofs = [] } ] do
        let candidate = TestDouble.Restore(saved, trust = trust.Source)
        Assert.False(candidate.VerifyRecovery(corrupted, evidence))
        Assert.False(candidate.EnableVerifiedRecoveryIfStandalone())
        Assert.False(candidate.Prepare(request "invalid-recovery-input"))

// GH-164 AC-9: the recovered operation set must match the validated history.
[<Fact>]
let ``recovery verification rejects a changed recovered operation set`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, service = recoveryFixture trust
    Assert.True(service.Fence("recovery"))
    Assert.True(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
    Assert.True(service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, trust.Approve(approval, releaseEvidence), "none"))
    let original = anchor.Snapshot()
    let valid = TestDouble.Restore(original, trust = trust.Source)
    Assert.True(valid.VerifyRecovery(service.Snapshot(), evidence))
    Assert.True(valid.EnableVerifiedRecoveryIfStandalone())
    Assert.True(valid.Prepare(request "valid-history"))
    let operations = set [ for i in 0..199 -> sprintf "id-%03d" i ]
    let reconstructed = TestDouble.Restore({ original with RecoveredOperations = operations }, trust = trust.Source)
    Assert.False(reconstructed.VerifyRecovery(service.Snapshot(), evidence))
    Assert.False(reconstructed.EnableVerifiedRecoveryIfStandalone())
    Assert.False(reconstructed.Prepare(request "stale-history"))

// GH-164 AC-9: missing release evidence cannot release the fence.
[<Fact>]
let ``recovery requires complete independent release evidence`` () =
    for bad in [ { releaseEvidence with GuardIdentityValid = false }; { releaseEvidence with RemovalApproved = false }; { releaseEvidence with GuardRemoved = false }; { releaseEvidence with ParentFlushed = false }; { releaseEvidence with NormalLockHeld = false }; { releaseEvidence with AccessHeld = false }; { releaseEvidence with DescendantsEnded = false }; { releaseEvidence with CompletionReviewed = false } ] do
        use trust = new MeasurementHost.GuardRemovalTrust.Trust()
        let anchor, service = recoveryFixture trust
        Assert.True(service.Fence("recovery"))
        Assert.True(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
        // The chain approves exactly this evidence, so only the evidence check can refuse it.
        let removal = trust.Approve(approval, bad)
        Assert.False(service.Release("fixture-operator", approval, evidence, bad, recoveryNow, removal, "none"))
        Assert.False(service.CanRun())
        if not bad.ParentFlushed then
            Assert.True(anchor.Snapshot().RecoverySuspended)
            Assert.False(service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, removal, "none"))

// GH-164 AC-9: loss of a process or a backup snapshot cannot resolve an active token.
[<Fact>]
let ``recovery requires independent cleanup and never adopts a backup`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    for bad in [ { evidence with DescendantsEnded = false }; { evidence with ProcessesStopped = false }; { evidence with AccessHeld = false }; { evidence with BootstrapHeld = false }; { evidence with NormalLockHeld = false }; { evidence with Offline = false }; { evidence with ClockTrusted = false }; { evidence with NotRevoked = false }; { evidence with SnapshotsSigned = false }; { evidence with LogsContinuous = false }; { evidence with DecisionsSealed = false }; { evidence with FileIdentityHeld = false }; { evidence with NoConflict = false }; { evidence with ServiceSnapshot = None }; { evidence with ObserverSnapshot = Some { evidence.ObserverSnapshot.Value with Signature = "forged" } }; { evidence with EvidenceBytes = [System.Text.Encoding.UTF8.GetBytes("changed")] }; { evidence with LocalSnapshotBytes = System.Text.Encoding.UTF8.GetBytes("changed") } ] do
        let anchor, service = recoveryFixtureWith trust bad
        Assert.True(service.Fence("recovery"))
        let before = service.Snapshot()
        Assert.False(recover trust service ("fixture-operator", approval, bad, recoveryNow, "none"))
        let after = service.Snapshot()
        Assert.True((before.Barrier = after.Barrier))
        Assert.True((before.Records = after.Records))
        Assert.True(after.Stopped)
        Assert.False(service.Attach().CanRun())
        Assert.False(anchor.Prepare(request "other-plan"))
        Assert.Equal(active, after.Barrier.[1])
    let anchor, service = recoveryFixture trust
    Assert.True(service.Fence("recovery"))
    let beforeAnchor = anchor.Snapshot()
    let beforeBarrier = service.Snapshot().Barrier
    let backupHash = String.replicate 64 "e"
    Assert.True(service.OfferBackup backupHash)
    Assert.True((beforeAnchor = anchor.Snapshot()))
    Assert.True((beforeBarrier = service.Snapshot().Barrier))
    Assert.Equal<string list>([backupHash], service.Snapshot().BackupCandidates)
    Assert.False(service.CanRun())

// GH-164 AC-9: every recovered value is bound to an authorized independent approval.
[<Fact>]
let ``recovery rejects forged stale and mismatched approval`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let badRecords = [ { approval with Signature = "forged" }; { approval with ApproverId = "fixture-operator" }; { approval with HostId = "other" }; { approval with Reason = "/private/process/path" }; { approval with ObserverHead = String.replicate 64 "e" }; { approval with FenceGeneration = 2L }; { approval with BeforeAnchor = { approval.BeforeAnchor with Revision = 1 } }; { approval with AfterAnchor = approval.BeforeAnchor }; { approval with AfterAnchor = { approval.AfterAnchor with Baselines = Some recoveryBaseline } }; { approval with EvidenceHashes = [String.replicate 64 "f"] }; { approval with ApprovalExpiry = recoveryNow } ]
    for bad in badRecords do
        // Each record gets its own chain, so its plan is approved and the record check itself refuses it.
        use trust = new MeasurementHost.GuardRemovalTrust.Trust()
        let observed = MeasurementHost.Recovery.signSnapshots bad evidence
        let anchor, service = recoveryFixtureWith trust observed
        Assert.True(service.Fence("recovery"))
        Assert.False(recover trust service ("fixture-operator", bad, observed, recoveryNow, "none"))
        Assert.Equal(0, anchor.Current)
        Assert.Empty(service.Snapshot().Records)
        Assert.Equal(None, service.Snapshot().Intent)
        Assert.False(service.CanRun())
    let anchor, service = recoveryFixture trust
    Assert.True(service.Fence("recovery"))
    Assert.False(recover trust service ("unauthorized", approval, evidence, recoveryNow, "none"))
    service.ChangeObservation({ evidence with LocalSnapshotHash = String.replicate 64 "e" })
    Assert.False(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
    Assert.Equal(0, anchor.Current)
    Assert.Equal(2, service.Snapshot().Barrier.Length)
    let changedAnchor = TestDouble.Restore({ (TestDouble(0).Snapshot()) with Baselines = Some recoveryBaseline; ServiceGeneration = 2L }, trust = trust.Source)
    let changed = MeasurementHost.Recovery.Fixture(changedAnchor, [genesis; active], evidence)
    Assert.True(changed.Fence("recovery"))
    Assert.False(recover trust changed ("fixture-operator", approval, evidence, recoveryNow, "none"))
    Assert.Equal(0, changedAnchor.Current)
    Assert.Empty(changed.Snapshot().Records)
    let mutableEvidence = { evidence with EvidenceBytes = evidence.EvidenceBytes |> List.map Array.copy; LocalSnapshotBytes = Array.copy evidence.LocalSnapshotBytes }
    let _, isolated = recoveryFixtureWith trust mutableEvidence
    mutableEvidence.EvidenceBytes.Head.[0] <- mutableEvidence.EvidenceBytes.Head.[0] ^^^ 1uy
    Assert.True(isolated.Fence("recovery"))
    Assert.False(recover trust isolated ("fixture-operator", approval, mutableEvidence, recoveryNow, "none"))
    Assert.Empty(isolated.Snapshot().Records)

// Remaining list item 15: the recovery is applied only with the waited restore plan approval of this record in the trust
// chain. No plan, a plan of another record, fence or fence generation, or a plan whose approver key is in a compromised range
// is refused. A record whose signature field is not empty is refused even with its own plan.
[<Fact>]
let ``recovery requires the restore plan approval of the record in the trust chain`` () =
    let forged = { approval with Signature = "forged" }
    let fineExpiry = { approval with ApprovalExpiry = approval.ApprovalExpiry.AddTicks 1L }
    let cases: (string * (MeasurementHost.GuardRemovalTrust.Trust -> unit) * MeasurementHost.Recovery.Record) list =
        [ "no plan", ignore, approval
          "other record", (fun t -> Assert.True((t.ApprovePlanWith(approval, fun e -> { e with SubjectHash = MeasurementHost.Recovery.recordHash { approval with Reason = "other-reason" } })).IsSome)), approval
          "other fence", (fun t -> Assert.True((t.ApprovePlanWith(approval, fun e -> { e with FenceId = "other-fence" })).IsSome)), approval
          "other generation", (fun t -> Assert.True((t.ApprovePlanWith(approval, fun e -> { e with FenceGeneration = approval.FenceGeneration + 1L })).IsSome)), approval
          "other recovery", (fun t -> Assert.True((t.ApprovePlanWith(approval, fun e -> { e with RecoveryId = "other-recovery" })).IsSome)), approval
          "suspect approver", (fun t -> let s = (t.ApprovePlan approval).Value in Assert.True(t.RevokeApprover(s - 1L))), approval
          // A completion confirmation of the record by a trusted second approver does not stand in for the suspect plan.
          "suspect plan with a completion", (fun t ->
              let s = (t.ApprovePlan approval).Value
              let subject = MeasurementHost.Recovery.recordHash approval
              t.ApproveChain(approval, releaseEvidence, subject, subject, []) |> ignore
              Assert.True(t.RevokeApprover(s - 1L))), approval
          "signature", (fun t -> Assert.True((t.ApprovePlan forged).IsSome)), forged
          "receipt without approval", (fun t -> Assert.True((t.ReceivePlan approval).IsSome)), approval
          // A revoked recovery root leaves the host fenced for good, so a plan approved before it is not applied.
          "revoked root", (fun t -> Assert.True((t.ApprovePlan approval).IsSome); Assert.True(t.RevokeRoot())), approval
          // The plan expiry is the record's approval expiry, so the record's expiry check is the plan's.
          "other expiry", (fun t -> Assert.True((t.ApprovePlanWith(approval, fun e -> { e with ExpiresAt = e.ExpiresAt + 1L })).IsSome)), approval
          // A plan expiry in milliseconds cannot equal a record expiry with a finer part.
          "finer expiry", (fun t -> Assert.True((t.ApprovePlan fineExpiry).IsSome)), fineExpiry ]
    for name, prepare, record in cases do
        use trust = new MeasurementHost.GuardRemovalTrust.Trust()
        let observed = MeasurementHost.Recovery.signSnapshots record evidence
        let anchor, service = recoveryFixtureWith trust observed
        Assert.True(service.Fence("recovery"))
        prepare trust
        Assert.Equal((name, false), (name, service.Recover("fixture-operator", record, observed, recoveryNow, "none")))
        Assert.Equal(0, anchor.Current)
        Assert.Empty(service.Snapshot().Records)
        Assert.Equal(None, service.Snapshot().Intent)
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, service = recoveryFixture trust
    Assert.True(service.Fence("recovery"))
    Assert.True((trust.ApprovePlan approval).IsSome)
    Assert.True(service.Recover("fixture-operator", approval, evidence, recoveryNow, "none"))
    Assert.Equal(1, anchor.Current)

// Remaining list item 15: only a restore plan approval counts. The later actions of the same record carry its hash and a zero
// expiry, which would equal a record approval expiry at the Unix epoch.
[<Fact>]
let ``recovery plan check counts only restore plan approvals`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    Assert.True((trust.ApprovePlan approval).IsSome)
    let subject = MeasurementHost.Recovery.recordHash approval
    trust.ApproveChain(approval, releaseEvidence, subject, subject, []) |> ignore
    let check (expiry: DateTimeOffset) = MeasurementHost.KeyTrust.restorePlanApproved (trust.Ledger()) approval.RecoveryId approval.FenceId approval.FenceGeneration subject expiry
    Assert.True(check approval.ApprovalExpiry)
    Assert.False(check DateTimeOffset.UnixEpoch)

// GH-164 AC-9: malformed fixture inputs fail closed without publishing or releasing a fence.
[<Fact>]
let ``recovery rejects missing evidence and record fields`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, service = recoveryFixture trust
    Assert.True(service.Fence("recovery"))
    let missingRecord = Unchecked.defaultof<MeasurementHost.Recovery.Record>
    let missingEvidence = Unchecked.defaultof<MeasurementHost.Recovery.Evidence>
    Assert.False(recover trust service ("fixture-operator", missingRecord, evidence, recoveryNow, "none"))
    Assert.False(recover trust service ("fixture-operator", approval, missingEvidence, recoveryNow, "none"))
    Assert.False(recover trust service ("fixture-operator", { approval with ResolvedOperationIds = Unchecked.defaultof<_> }, evidence, recoveryNow, "none"))
    Assert.False(recover trust service ("fixture-operator", approval, { evidence with LocalSnapshotBytes = null }, recoveryNow, "none"))
    Assert.Equal(0, anchor.Current)
    Assert.Equal(2, service.Snapshot().Barrier.Length)
    Assert.Equal(Some "recovery", service.Snapshot().Fence)

// GH-164 AC-9: malformed persisted release records are rejected rather than escaping the fixture.
[<Fact>]
let ``recovery rejects a malformed persisted release record`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let bytes = System.Text.Encoding.UTF8.GetBytes("{}")
    let saved = { TestDouble(0).Snapshot() with RecoveryFence = Some "recovery"; RecoveryApplied = true; RecoveryCompleted = true; RecoveryHead = recoveryDigest bytes }
    let anchor = TestDouble.Restore(saved, trust = trust.Source)
    Assert.False(anchor.ReleaseOfflineRecovery("recovery", "fixture-operator", bytes, releaseEvidence, recoveryNow, 0L))
    Assert.Equal(Some "recovery", anchor.Snapshot().RecoveryFence)

// GH-164 AC-9: a lost control invalidates the approval even if the observed value returns.
[<Fact>]
let ``recovery cannot release after a lost lock is reacquired`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, service = recoveryFixture trust
    Assert.True(service.Fence("recovery"))
    Assert.True(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
    service.ChangeObservation({ evidence with NormalLockHeld = false })
    service.ChangeObservation(evidence)
    Assert.True(anchor.Snapshot().RecoverySuspended)
    Assert.False(service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, trust.Approve(approval, releaseEvidence), "none"))
    Assert.False(service.CanRun())

// GH-164 AC-9: interruption preserves the fence and forbids two reconstructed runners.
[<Fact>]
let ``recovery crash boundaries preserve originals and fence`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    for fault in ["after-fence"; "after-containment"; "after-snapshot"; "after-offline"; "after-validation"; "after-intent"; "after-lock"; "after-barrier-publish"; "after-publish"; "after-anchor"; "after-verify"; "after-complete"; "after-guard-remove"; "after-guard-flush"; "release-lost"] do
        let anchor, service = recoveryFixture trust
        Assert.True(service.Fence("recovery"))
        if List.contains fault ["after-guard-remove"; "after-guard-flush"; "release-lost"] then
            Assert.True(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
            Assert.False(service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, trust.Approve(approval, releaseEvidence), fault))
        else Assert.False(recover trust service ("fixture-operator", approval, evidence, recoveryNow, fault))
        let saved = service.Snapshot()
        Assert.Equal(Some "recovery", saved.Fence)
        Assert.Equal(genesis, saved.Barrier.[0])
        Assert.Equal(active, saved.Barrier.[1])
        if fault = "after-guard-remove" then
            Assert.True(saved.GuardRemoved)
            Assert.False(saved.GuardDeletionDurable)
        if fault = "after-guard-flush" || fault = "release-lost" then Assert.True(saved.GuardDeletionDurable)
        Assert.True(anchor.Snapshot().RecoverySuspended)
        Assert.False(anchor.ReleaseOfflineRecovery("recovery", "fixture-operator", MeasurementHost.Recovery.recordBytes approval, releaseEvidence, recoveryNow, trust.Approve(approval, releaseEvidence)))
        for _ in 1..2 do
            let restartedAnchor = TestDouble.Restore(anchor.Snapshot(), trust = trust.Source)
            let restarted = MeasurementHost.Recovery.Fixture.Restore(restartedAnchor, saved, evidence)
            Assert.False(restarted.CanRun())
            Assert.False(recover trust restarted ("fixture-operator", approval, evidence, recoveryNow, "none"))
            Assert.False(restartedAnchor.Prepare(request "restart"))

// GH-164 AC-9: concurrent operators share a single fenced service.
[<Fact>]
let ``concurrent recovery attempts have one winner`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, service = recoveryFixture trust
    let other = MeasurementHost.Recovery.Fixture(anchor, [genesis; active], evidence)
    let contenders = [| for i in 1..16 -> System.Threading.Tasks.Task.Run(fun () -> (if i % 2 = 0 then service else other).Fence("recovery")) |]
    System.Threading.Tasks.Task.WaitAll(contenders |> Array.map (fun t -> t :> System.Threading.Tasks.Task))
    Assert.Equal(1, contenders |> Array.filter (fun t -> t.Result) |> Array.length)
    trust.ApprovePlan approval |> ignore
    let attempts = [| for i in 1..16 -> System.Threading.Tasks.Task.Run(fun () -> (if i % 2 = 0 then service else other).Recover("fixture-operator", approval, evidence, recoveryNow, "none")) |]
    System.Threading.Tasks.Task.WaitAll(attempts |> Array.map (fun t -> t :> System.Threading.Tasks.Task))
    Assert.Equal(1, attempts |> Array.filter (fun t -> t.Result) |> Array.length)
    Assert.False(service.CanRun())
    let removal = trust.Approve(approval, releaseEvidence)
    let releases = [| for _ in 1..16 -> System.Threading.Tasks.Task.Run(fun () -> service.Attach().Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, removal, "none")) |]
    System.Threading.Tasks.Task.WaitAll(releases |> Array.map (fun t -> t :> System.Threading.Tasks.Task))
    Assert.Equal(1, releases |> Array.filter (fun t -> t.Result) |> Array.length)
    Assert.Equal(3, service.Snapshot().Barrier.Length)
    Assert.Equal(1, service.Snapshot().Records.Length)
    Assert.True((service.Snapshot() = other.Snapshot()))

// GH-164 AC-9: fencing and an already prepared CAS share one serialization point.
[<Fact>]
let ``recovery fence serializes against a competing CAS`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    for i in 1..64 do
        let anchor = TestDouble(0)
        let r = request ("race-" + string i)
        Assert.True(anchor.Prepare r)
        use start = new System.Threading.ManualResetEventSlim(false)
        let decision = System.Threading.Tasks.Task.Run(fun () -> start.Wait(); anchor.Decide r)
        let fence = System.Threading.Tasks.Task.Run(fun () -> start.Wait(); anchor.BeginOfflineRecovery("recovery"))
        start.Set()
        System.Threading.Tasks.Task.WaitAll([| decision :> System.Threading.Tasks.Task; fence :> System.Threading.Tasks.Task |])
        Assert.True(fence.Result)
        Assert.True((decision.Result = Some Applied && anchor.Current = 1) || (decision.Result = None && anchor.Current = 0))
        Assert.Equal(None, anchor.Decide r)
        Assert.Equal(Some "recovery", anchor.Snapshot().RecoveryFence)

// GH-164 AC-9: a lost response is not resolved until an approved record binds its operation.
[<Fact>]
let ``recovery records a decided operation across reconstruction`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let original = TestDouble(0)
    let r = request "lost-response"
    Assert.True(original.Prepare r)
    Assert.Equal(Some Applied, original.Decide r)
    let baselines = { Host = "host"; Install = "install"; Token = "token"; RegistrySequence = 0L; RegistryHash = evidence.RegistryHead; BarrierSequence = 1L; BarrierHash = MeasurementHost.CleanupBarrier.recordHash active }
    let anchor = TestDouble.Restore({ original.Snapshot() with Baselines = Some baselines }, trust = trust.Source)
    let decision = { approval with OperationId = r.Id; BeforeAnchor = { approval.BeforeAnchor with Revision = 1 }; AfterAnchor = { approval.AfterAnchor with Revision = 2 }; ResolvedOperationIds = [r.Id] }
    let observed = MeasurementHost.Recovery.signSnapshots decision evidence
    let service = MeasurementHost.Recovery.Fixture(anchor, [genesis; active], observed)
    Assert.True(service.Fence("recovery"))
    Assert.True(recover trust service ("fixture-operator", decision, observed, recoveryNow, "none"))
    Assert.True(service.Release("fixture-operator", decision, observed, releaseEvidence, recoveryNow, trust.Approve(decision, releaseEvidence), "none"))
    let restartedAnchor = TestDouble.Restore(anchor.Snapshot(), trust = trust.Source)
    let restarted = MeasurementHost.Recovery.Fixture.Restore(restartedAnchor, service.Snapshot(), observed)
    Assert.False(restartedAnchor.Unresolved)
    Assert.True(restarted.CanRun())
    let altered = TestDouble.Restore({ anchor.Snapshot() with RecoveredOperations = Set.ofList [r.Id; "unapproved"] }, trust = trust.Source)
    Assert.False(MeasurementHost.Recovery.Fixture.Restore(altered, service.Snapshot(), observed).CanRun())
    Assert.True(restartedAnchor.Prepare({ (request "next") with Expected = 2; Next = 3 }))

// GH-164 AC-9: the entire append-only recovery history is verified, not just its final record.
[<Fact>]
let ``recovery rejects earlier history tampering after a second recovery`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, service = recoveryFixture trust
    Assert.True(service.Fence("recovery"))
    Assert.True(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
    Assert.True(service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, trust.Approve(approval, releaseEvidence), "none"))
    let next = { approval with RecoveryId = "recovery-two"; FenceId = "recovery-two"; FenceGeneration = 2L; OperationId = "operation-two"; Scope = "host"; BeforeAnchor = { Revision = 1; Baselines = Some recoveryAfter }; AfterAnchor = { Revision = 2; Baselines = Some recoveryAfter }; BarrierHead = recoveryAfter.BarrierHash; PreviousRecoveryHash = MeasurementHost.Recovery.recordHash approval }
    let nextEvidence = MeasurementHost.Recovery.signSnapshots next { evidence with FenceGeneration = 2L }
    service.ChangeObservation(nextEvidence)
    Assert.True(service.Fence("recovery-two"))
    Assert.True(recover trust service ("fixture-operator", next, nextEvidence, recoveryNow, "none"))
    Assert.True(service.Release("fixture-operator", next, nextEvidence, releaseEvidence, recoveryNow, trust.Approve(next, releaseEvidence), "none"))
    Assert.True(service.CanRun())
    let saved = service.Snapshot()
    Assert.Equal(2, saved.Records.Length)
    Assert.Equal(2, saved.ReleaseProofs.Length)
    let badProof = { saved.ReleaseProofs.Head with Evidence = { saved.ReleaseProofs.Head.Evidence with GuardRemoved = false } }
    let missingApproval = { saved with ReleaseProofs = [badProof; saved.ReleaseProofs.[1]] }
    Assert.False(MeasurementHost.Recovery.Fixture.Restore(TestDouble.Restore(anchor.Snapshot(), trust = trust.Source), missingApproval, nextEvidence).CanRun())
    let removedApproval = { saved with ReleaseProofs = [saved.ReleaseProofs.[1]] }
    Assert.False(MeasurementHost.Recovery.Fixture.Restore(TestDouble.Restore(anchor.Snapshot(), trust = trust.Source), removedApproval, nextEvidence).CanRun())
    let altered = { saved with Records = [ { saved.Records.Head with Reason = "altered" }; saved.Records.[1] ] }
    let restarted = MeasurementHost.Recovery.Fixture.Restore(TestDouble.Restore(anchor.Snapshot(), trust = trust.Source), altered, nextEvidence)
    Assert.False(restarted.CanRun())

// GH-164 AC-9: a request without a decision must be sealed before it is resolved.
[<Fact>]
let ``recovery cannot resolve an unsealed prepared request`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let original = TestDouble(0)
    let r = request "prepared"
    Assert.True(original.Prepare r)
    let baselines = { Host = "host"; Install = "install"; Token = "token"; RegistrySequence = 0L; RegistryHash = evidence.RegistryHead; BarrierSequence = 1L; BarrierHash = MeasurementHost.CleanupBarrier.recordHash active }
    let decision = { approval with OperationId = r.Id; ResolvedOperationIds = [r.Id] }
    let observed = MeasurementHost.Recovery.signSnapshots decision evidence
    let unsealed = TestDouble.Restore({ original.Snapshot() with Baselines = Some baselines }, trust = trust.Source)
    let refused = MeasurementHost.Recovery.Fixture(unsealed, [genesis; active], observed)
    Assert.True(refused.Fence("recovery"))
    Assert.False(recover trust refused ("fixture-operator", decision, observed, recoveryNow, "none"))
    Assert.Equal(0, unsealed.Current)
    Assert.False(refused.CanRun())
    let anchor = TestDouble.Restore({ original.Snapshot() with Baselines = Some baselines }, trust = trust.Source)
    let service = MeasurementHost.Recovery.Fixture(anchor, [genesis; active], observed)
    Assert.True(service.Fence("recovery"))
    let authorization = issuer.IssueRecoveryAuthorization(r, "recovery")
    Assert.True(anchor.SealNotApplied(r, authorization))
    Assert.True(recover trust service ("fixture-operator", decision, observed, recoveryNow, "none"))
    Assert.True(service.Release("fixture-operator", decision, observed, releaseEvidence, recoveryNow, trust.Approve(decision, releaseEvidence), "none"))
    Assert.False(TestDouble.Restore(anchor.Snapshot(), trust = trust.Source).Unresolved)

// GH-164 AC-9: a missing normal lock is created only when the signed scope permits it.
[<Fact>]
let ``recovery creates a missing normal lock only under an approved plan`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let noLock = { evidence with NormalLockPresent = false; NormalLockHeld = false }
    // The refused barrier-scope record gets its own chain, since a chain holds one plan per recovery.
    use refusedTrust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, refused = recoveryFixtureWith refusedTrust noLock
    Assert.True(refused.Fence("recovery"))
    Assert.False(recover refusedTrust refused ("fixture-operator", approval, noLock, recoveryNow, "none"))
    Assert.False(refused.Snapshot().NormalLockCreated)
    Assert.Equal(0, anchor.Current)
    let _, service = recoveryFixtureWith trust noLock
    let plan = { approval with Scope = "host-create-lock" }
    Assert.True(service.Fence("recovery"))
    Assert.True(recover trust service ("fixture-operator", plan, noLock, recoveryNow, "none"))
    Assert.True(service.Snapshot().NormalLockCreated)
    Assert.True(service.Release("fixture-operator", plan, noLock, releaseEvidence, recoveryNow, trust.Approve(plan, releaseEvidence), "none"))
    let interruptedAnchor, interrupted = recoveryFixtureWith trust noLock
    Assert.True(interrupted.Fence("recovery"))
    Assert.False(recover trust interrupted ("fixture-operator", plan, noLock, recoveryNow, "after-lock"))
    Assert.True(interrupted.Snapshot().NormalLockCreated)
    Assert.Equal(0, interruptedAnchor.Current)
    Assert.Equal(2, interrupted.Snapshot().Barrier.Length)
    Assert.False(MeasurementHost.Recovery.Fixture.Restore(TestDouble.Restore(interruptedAnchor.Snapshot(), trust = trust.Source), interrupted.Snapshot(), noLock).CanRun())

// GH-164 AC-9: an explicitly approved partial initialization publishes the original generation's genesis.
[<Fact>]
let ``recovery advances a partial initialization only under its signed plan`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let noLock = { evidence with NormalLockPresent = false; NormalLockHeld = false }
    let target = { recoveryBaseline with BarrierSequence = 0L; BarrierHash = MeasurementHost.CleanupBarrier.recordHash genesis }
    let plan = { approval with Scope = "host-bootstrap"; BeforeAnchor = { Revision = 1; Baselines = None }; AfterAnchor = { Revision = 2; Baselines = Some target }; BarrierHead = target.BarrierHash }
    let bootstrapEvidence = MeasurementHost.Recovery.signSnapshots plan noLock
    for fault in ["after-fence"; "after-containment"; "after-snapshot"; "after-offline"; "after-validation"; "after-intent"; "after-lock"; "after-barrier-publish"; "after-publish"; "after-anchor"; "after-verify"; "after-complete"; "none"] do
        let anchor = TestDouble(1, trust = trust.Source)
        let service = MeasurementHost.Recovery.Fixture(anchor, [], bootstrapEvidence)
        Assert.True(service.Fence("recovery"))
        let result = recover trust service ("fixture-operator", plan, bootstrapEvidence, recoveryNow, fault)
        if fault = "none" then
            Assert.True(result)
            Assert.True(service.Snapshot().NormalLockCreated)
            Assert.Equal<MeasurementHost.CleanupBarrier.Record list>([genesis], service.Snapshot().Barrier)
            Assert.True(service.Release("fixture-operator", plan, bootstrapEvidence, releaseEvidence, recoveryNow, trust.Approve(plan, releaseEvidence), "none"))
            Assert.True(service.CanRun())
            Assert.Equal(Some target, anchor.Snapshot().Baselines)
        else
            Assert.False(result)
            let saved = service.Snapshot()
            Assert.Equal(Some "recovery", saved.Fence)
            Assert.False(MeasurementHost.Recovery.Fixture.Restore(TestDouble.Restore(anchor.Snapshot(), trust = trust.Source), saved, bootstrapEvidence).CanRun())

// GH-164 AC-9: the first-state authority adopts the approved recovery atomically with fence release.
[<Fact>]
let ``recovery hands partial initialization back to the shared first-state authority`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let initial = MeasurementHost.FirstState.Fixture("host", "install", set ["scope"], 1).Snapshot()
    let reservation: MeasurementHost.FirstState.Reservation = { Token = "token"; Host = "host"; Install = "install" }
    let saved = { initial with Anchor = TestDouble(1).Snapshot(); State = MeasurementHost.FirstState.Initializing "token"; Reservation = Some reservation; RestoreRequired = true }
    let first = MeasurementHost.FirstState.Fixture("host", "install", set ["scope"], 1, saved = saved, trust = trust.Source)
    let anchor = first.RecoveryAnchor().Value
    let noLock = { evidence with NormalLockPresent = false; NormalLockHeld = false }
    let target = { recoveryBaseline with BarrierSequence = 0L; BarrierHash = MeasurementHost.CleanupBarrier.recordHash genesis }
    let plan = { approval with Scope = "host-bootstrap"; BeforeAnchor = { Revision = 1; Baselines = None }; AfterAnchor = { Revision = 2; Baselines = Some target }; BarrierHead = target.BarrierHash }
    let bootstrapEvidence = MeasurementHost.Recovery.signSnapshots plan noLock
    let recovery = MeasurementHost.Recovery.Fixture(anchor, [], bootstrapEvidence)
    Assert.True(recovery.Fence("recovery"))
    Assert.True(recover trust recovery ("fixture-operator", plan, bootstrapEvidence, recoveryNow, "none"))
    Assert.True(first.ActiveAnchor().IsNone)
    Assert.True(first.Snapshot().RestoreRequired)
    Assert.False(anchor.Prepare(request "before-adoption"))
    Assert.True(recovery.Release("fixture-operator", plan, bootstrapEvidence, releaseEvidence, recoveryNow, trust.Approve(plan, releaseEvidence), "none"))
    Assert.Equal(MeasurementHost.FirstState.Active "token", first.Snapshot().State)
    Assert.False(first.Snapshot().RestoreRequired)
    Assert.True(first.ActiveAnchor().IsSome)
    let stale = MeasurementHost.FirstState.Fixture("host", "install", set ["scope"], 1, saved = first.Snapshot(), trust = trust.Source)
    let staleAnchor = stale.RecoveryAnchor().Value
    let staleVerifier = MeasurementHost.Recovery.Fixture.Restore(staleAnchor, recovery.Snapshot(), bootstrapEvidence)
    Assert.True(staleVerifier.CanRun())
    staleVerifier.ChangeObservation({ bootstrapEvidence with AccessHeld = false })
    Assert.False(stale.ResumeVerifiedRecovery(staleAnchor))
    Assert.False(staleAnchor.Prepare({ (request "after-change") with Expected = 2; Next = 3 }))
    let restarted = MeasurementHost.FirstState.Fixture("host", "install", set ["scope"], 1, saved = first.Snapshot(), trust = trust.Source)
    let restartedAnchor = restarted.RecoveryAnchor().Value
    Assert.False(restartedAnchor.Prepare({ (request "before-verification") with Expected = 2; Next = 3 }))
    Assert.False(restarted.ResumeVerifiedRecovery(restartedAnchor))
    let verifier = MeasurementHost.Recovery.Fixture.Restore(restartedAnchor, recovery.Snapshot(), bootstrapEvidence)
    Assert.True(verifier.CanRun())
    Assert.True(restarted.ResumeVerifiedRecovery(restartedAnchor))
    Assert.True(restarted.ActiveAnchor().Value.Prepare({ (request "after-adoption") with Expected = 2; Next = 3 }))

// GH-164 AC-9: recovery checks the actual registry records against the anchored head.
[<Fact>]
let ``recovery rejects a modified registry and accepts the intact chain`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let registry = MeasurementHost.RootRegistry.Fixture()
    Assert.True(registry.Register(rootA, "none"))
    let source = registry.Snapshot()
    let baseline = { source.Anchor.Baselines.Value with BarrierSequence = 1L; BarrierHash = MeasurementHost.CleanupBarrier.recordHash active }
    let next = { baseline with BarrierSequence = 2L; BarrierHash = MeasurementHost.CleanupBarrier.recordHash recoveryResolved }
    let observedBase = { evidence with RegistryHead = baseline.RegistryHash }
    let operationIds = source.Anchor.Operations |> Map.toList |> List.map fst
    let plan = { approval with OperationId = operationIds.Head; BeforeAnchor = { Revision = source.Anchor.Current; Baselines = Some baseline }; AfterAnchor = { Revision = source.Anchor.Current + 1; Baselines = Some next }; RegistryHead = baseline.RegistryHash; ResolvedOperationIds = operationIds }
    let observed = MeasurementHost.Recovery.signSnapshots plan observedBase
    for tamper in [true; false] do
        let anchor = TestDouble.Restore({ source.Anchor with Baselines = Some baseline }, trust = trust.Source)
        let service = MeasurementHost.Recovery.Fixture(anchor, [genesis; active], observed)
        let records = if tamper then [ { source.Records.Head with PreviousHash = String.replicate 64 "f" } ] else source.Records
        service.ChangeRegistry records
        Assert.True(service.Fence("recovery"))
        let result = recover trust service ("fixture-operator", plan, observed, recoveryNow, "none")
        if tamper then
            Assert.False(result)
            Assert.Equal(source.Anchor.Current, anchor.Current)
            Assert.Equal(2, service.Snapshot().Barrier.Length)
        else
            Assert.True(result)
            Assert.True(service.Release("fixture-operator", plan, observed, releaseEvidence, recoveryNow, trust.Approve(plan, releaseEvidence), "none"))
            Assert.True(service.CanRun())

// GH-164 unit 14: an offline recovery is released only through a guard removal approval in the trust chain.
[<Fact>]
let ``recovery release requires a trust chain guard removal approval`` () =
    let initial = TestDouble(0).Snapshot()
    // Remaining list item 15: without a trust chain the recovery itself is refused, since no plan approval can be read.
    let chainless = MeasurementHost.Recovery.Fixture(TestDouble.Restore({ initial with Baselines = Some recoveryBaseline }), [genesis; active], evidence)
    Assert.True(chainless.Fence("recovery"))
    Assert.False(chainless.Recover("fixture-operator", approval, evidence, recoveryNow, "none"))
    // A chain that holds only the plan approval recovers, and a release approved in another chain is refused.
    use planOnly = new MeasurementHost.GuardRemovalTrust.Trust()
    let untrusted = TestDouble.Restore({ initial with Baselines = Some recoveryBaseline }, trust = planOnly.Source)
    let refused = MeasurementHost.Recovery.Fixture(untrusted, [genesis; active], evidence)
    Assert.True(refused.Fence("recovery"))
    Assert.True(recover planOnly refused ("fixture-operator", approval, evidence, recoveryNow, "none"))
    use other = new MeasurementHost.GuardRemovalTrust.Trust()
    let foreign = other.Approve(approval, releaseEvidence)
    Assert.False(untrusted.ReleaseOfflineRecovery("recovery", "fixture-operator", MeasurementHost.Recovery.recordBytes approval, releaseEvidence, recoveryNow, foreign))
    Assert.False(refused.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, foreign, "none"))
    Assert.Equal(Some "recovery", untrusted.Snapshot().RecoveryFence)
    Assert.False(refused.CanRun())
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, service = recoveryFixture trust
    Assert.True(service.Fence("recovery"))
    Assert.True(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
    let completion = trust.ApproveUntilRelease approval
    let ledger = trust.Ledger()
    // No earlier approval of the same recovery and no unrelated entry releases the fence.
    for sequence in 0L :: (ledger.Approvals |> Map.toList |> List.map fst) do
        Assert.False(service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, sequence, "none"))
    let receipt = trust.ReceiveRemoval(approval, completion, releaseEvidence) |> Option.get
    Assert.False(service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, receipt.Sequence, "none"))
    Assert.False(anchor.ReleaseOfflineRecovery("recovery", "fixture-operator", MeasurementHost.Recovery.recordBytes approval, releaseEvidence, recoveryNow, receipt.Sequence))
    Assert.Equal(Some "recovery", anchor.Snapshot().RecoveryFence)
    Assert.False(service.Snapshot().GuardRemoved)
    let removal = trust.ApproveRemoval(approval, completion, releaseEvidence)
    Assert.True(service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, removal, "none"))
    Assert.Equal(None, anchor.Snapshot().RecoveryFence)
    Assert.True(service.CanRun())

// GH-164 unit 14: the approval binds the recovery record, its fence generation, the guard identity and the release evidence.
[<Fact>]
let ``recovery release refuses a guard removal approval of other evidence or another record`` () =
    let otherGuard = { releaseEvidence with GuardIdentity = MeasurementHost.AnchorRecord.guardIdentityText 1UL 0UL 3UL }
    let otherRecord = { approval with RecoveryId = "recovery-other"; FenceId = "recovery-other" }
    let otherGeneration = { approval with FenceGeneration = 2L }
    let malformed = { releaseEvidence with GuardIdentity = "not-a-guard" }
    let otherReason = { approval with Reason = "other-reason" }
    for approved, release in [ approval, otherGuard; approval, { releaseEvidence with CompletionReviewed = false }; otherRecord, releaseEvidence; otherGeneration, releaseEvidence; otherReason, releaseEvidence; approval, malformed ] do
        use trust = new MeasurementHost.GuardRemovalTrust.Trust()
        let anchor, service = recoveryFixture trust
        Assert.True(service.Fence("recovery"))
        Assert.True(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
        // Remaining list item 15: the plan approved before the recovery names the applied record, so the ledger refuses the
        // completion of another record of the same recovery when it is received, and no removal approval exists for it.
        match (try Some (trust.Approve(approved, release)) with _ -> None) with
        | Some removal ->
            Assert.False(anchor.ReleaseOfflineRecovery("recovery", "fixture-operator", MeasurementHost.Recovery.recordBytes approval, releaseEvidence, recoveryNow, removal))
            Assert.False(service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, removal, "none"))
            if release = malformed then Assert.False(service.Release("fixture-operator", approval, evidence, malformed, recoveryNow, removal, "none"))
        | None ->
            Assert.True(approved.RecoveryId = approval.RecoveryId && approved <> approval, "the chain refused an approval of the applied record")
            // The ledger refused the completion receipt itself; nothing else failed.
            Assert.Equal(0, trust.Ledger().Receipts |> Map.filter (fun _ r -> r.Evidence.Action = "restore-completion") |> Map.count)
        Assert.Equal(Some "recovery", anchor.Snapshot().RecoveryFence)
        Assert.False(service.CanRun())

// GH-164 remaining list item 16: when the trust chain records the first-state consumption, a release is admitted only for
// the guard identity that consumption proved; with no consumption the existing rule stays.
[<Fact>]
let ``recovery release requires the guard identity of the recorded consumption`` () =
    let consumption (guard: string) : MeasurementHost.KeyTrust.Consumption =
        let proof: MeasurementHost.AnchorRecord.FirstStateProof =
            { ProofId = "proof"; HostId = "host"; InstallId = "install"; ReservationToken = "token"; Scopes = []; InspectionHash = String.replicate 64 "a"
              GuardIdentity = guard; HistoryVersion = 0L; IssuedAt = 0L; ExpiresAt = 0L; Nonce = "nonce"; KeyId = "installer" }
        { Proof = proof; RunnerToken = "token"; Sequence = 1L; ObservedAt = 0L }
    let same = releaseEvidence.GuardIdentity
    let other = MeasurementHost.AnchorRecord.guardIdentityText 1UL 0UL 3UL
    for name, recorded, expected in [ "absent", None, true; "same", Some same, true; "other", Some other, false ] do
        use trust = new MeasurementHost.GuardRemovalTrust.Trust()
        let source () = trust.Source () |> Option.map (fun ledger -> { ledger with Consumption = recorded |> Option.map consumption })
        let initial = TestDouble(0).Snapshot()
        let anchor = TestDouble.Restore({ initial with Baselines = Some recoveryBaseline }, trust = source)
        let service = MeasurementHost.Recovery.Fixture(anchor, [genesis; active], evidence)
        Assert.True(service.Fence("recovery"))
        Assert.True(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
        let removal = trust.Approve(approval, releaseEvidence)
        let released = service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, removal, "none")
        Assert.True((released = expected), $"{name}: release was {released}")
        Assert.Equal((if expected then None else Some "recovery"), anchor.Snapshot().RecoveryFence)
        Assert.Equal(expected, service.CanRun())
        if expected then
            let restored = MeasurementHost.Recovery.Fixture.Restore(TestDouble.Restore(anchor.Snapshot(), trust = source), service.Snapshot(), evidence)
            Assert.True(restored.CanRun(), $"{name}: restored history was refused")
            // History released before the consumption was recorded is re-checked against it on restore.
            let otherSource () = trust.Source () |> Option.map (fun ledger -> { ledger with Consumption = Some (consumption other) })
            let refused = MeasurementHost.Recovery.Fixture.Restore(TestDouble.Restore(anchor.Snapshot(), trust = otherSource), service.Snapshot(), evidence)
            Assert.False(refused.CanRun(), $"{name}: restored history of another guard was admitted")
        else
            Assert.False(anchor.ReleaseOfflineRecovery("recovery", "fixture-operator", MeasurementHost.Recovery.recordBytes approval, releaseEvidence, recoveryNow, removal))

// GH-164 unit 14: a restored anchor re-checks every release against the trust chain before it admits a CAS.
[<Fact>]
let ``recovery release history is verified against the trust chain`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, service = recoveryFixture trust
    Assert.True(service.Fence("recovery"))
    Assert.True(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
    let removal = trust.Approve(approval, releaseEvidence)
    Assert.True(service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, removal, "none"))
    let saved = service.Snapshot()
    Assert.Equal(Some removal, saved.ReleaseApproval)
    let restore (source: (unit -> MeasurementHost.KeyTrust.Ledger option) option) recovery =
        let restored = match source with Some read -> TestDouble.Restore(anchor.Snapshot(), trust = read) | None -> TestDouble.Restore(anchor.Snapshot())
        MeasurementHost.Recovery.Fixture.Restore(restored, recovery, evidence).CanRun()
    Assert.True(restore (Some trust.Source) saved)
    Assert.False(restore None saved)
    use other = new MeasurementHost.GuardRemovalTrust.Trust()
    other.Approve(approval, releaseEvidence) |> ignore
    Assert.False(restore (Some other.Source) saved)
    let proof = saved.ReleaseProofs.Head
    Assert.False(restore (Some trust.Source) { saved with ReleaseProofs = [ { proof with ApprovalHash = String.replicate 64 "0" } ] })
    Assert.False(restore (Some trust.Source) { saved with ReleaseProofs = [ { proof with Approval = removal - 1L } ]; ReleaseApproval = Some (removal - 1L) })
    Assert.False(restore (Some trust.Source) { saved with ReleaseApproval = Some (removal - 1L) })
    // A later compromise revocation opens a fence, and the restored anchor no longer admits.
    Assert.True(trust.RevokeApprover(0L))
    Assert.False(restore (Some trust.Source) saved)

// GH-164 unit 14: an open revocation fence refuses a release even with a guard removal approval.
[<Fact>]
let ``recovery release is refused while a revocation fence is open`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, service = recoveryFixture trust
    Assert.True(service.Fence("recovery"))
    Assert.True(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
    let removal = trust.Approve(approval, releaseEvidence)
    Assert.True(trust.RevokeApprover(removal))
    Assert.False(service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, removal, "none"))
    Assert.Equal(Some "recovery", anchor.Snapshot().RecoveryFence)
    Assert.False(service.CanRun())

// GH-164 unit 14: an approval inside a compromised approver's suspect range stays refused after the revocation fence closes.
[<Fact>]
let ``recovery release refuses a suspect guard removal approval`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, service = recoveryFixture trust
    Assert.True(service.Fence("recovery"))
    Assert.True(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
    let removal = trust.Approve(approval, releaseEvidence)
    Assert.True(trust.RevokeApprover(removal - 1L))
    let revokedAt = trust.Ledger().Head.Sequence
    Assert.True(trust.CloseRevocationFence(revokedAt, approval))
    Assert.True(MeasurementHost.KeyTrust.suspect (trust.Ledger()) "approver" removal)
    Assert.False(service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, removal, "none"))
    Assert.Equal(Some "recovery", anchor.Snapshot().RecoveryFence)
    Assert.False(service.Snapshot().GuardRemoved)

// Unit 14: every approval the guard removal depends on must be outside a compromised key's suspect range: the restore plan
// the completion cites, the cited completion and the fence release of that completion. "none" signs them all with keys
// that stay trusted and is released.
[<Theory>]
[<InlineData("none")>]
[<InlineData("restore-plan")>]
[<InlineData("restore-completion")>]
[<InlineData("fence-release")>]
let ``recovery release refuses a guard removal whose dependency approval is suspect`` (compromised: string) =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, service = recoveryFixture trust
    Assert.True(service.Fence("recovery"))
    Assert.True(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
    let subject = MeasurementHost.Recovery.recordHash approval
    let actions = if compromised = "none" then [] else [ compromised ]
    let sequences = trust.ApproveChain(approval, releaseEvidence, subject, subject, actions)
    let removal = sequences["guard-removal"]
    if compromised <> "none" then
        Assert.True(trust.RevokeApprover(sequences[compromised] - 1L))
        let revokedAt = trust.Ledger().Head.Sequence
        Assert.True(trust.CloseRevocationFence(revokedAt, approval))
        Assert.True(MeasurementHost.KeyTrust.suspect (trust.Ledger()) "approver" sequences[compromised])
        Assert.False(MeasurementHost.KeyTrust.suspect (trust.Ledger()) "second" removal)
    let released = compromised = "none"
    Assert.Equal(released, service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, removal, "none"))
    Assert.Equal((if released then None else Some "recovery"), anchor.Snapshot().RecoveryFence)
    Assert.Equal(released, service.Snapshot().GuardRemoved)

// Unit 14: the guard removal and the completion it cites must both carry the released record as their subject. "completion"
// cites a completion of another record of the same recovery, "removal" approves the removal of another record, "none" is
// released. Since remaining list item 15 the plan approved before the recovery names the record, so the ledger already
// refuses the completion of another record when it is received.
[<Theory>]
[<InlineData("none")>]
[<InlineData("completion")>]
[<InlineData("removal")>]
let ``recovery release refuses a guard removal whose chain names another record`` (other: string) =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, service = recoveryFixture trust
    Assert.True(service.Fence("recovery"))
    Assert.True(recover trust service ("fixture-operator", approval, evidence, recoveryNow, "none"))
    let subject = MeasurementHost.Recovery.recordHash approval
    let otherSubject = MeasurementHost.Recovery.recordHash { approval with OperationId = "other-operation" }
    Assert.NotEqual<string>(subject, otherSubject)
    let completion = if other = "completion" then otherSubject else subject
    let removalSubject = if other = "removal" then otherSubject else subject
    if other = "completion" then
        Assert.ThrowsAny<exn>(fun () -> trust.ApproveChain(approval, releaseEvidence, completion, removalSubject, []) |> ignore) |> ignore
        Assert.Equal(Some "recovery", anchor.Snapshot().RecoveryFence)
        Assert.False(service.Snapshot().GuardRemoved)
        // A chain whose plan and completion name another record, with a removal of this record citing that completion,
        // approves no removal of this record.
        use planned = new MeasurementHost.GuardRemovalTrust.Trust()
        Assert.True((planned.ApprovePlanWith(approval, fun e -> { e with SubjectHash = otherSubject })).IsSome)
        let foreign = planned.ApproveChain(approval, releaseEvidence, otherSubject, subject, [])["guard-removal"]
        let probe = TestDouble.Restore(anchor.Snapshot(), trust = planned.Source)
        Assert.Equal(None, probe.GuardRemovalApproved(approval, releaseEvidence, foreign))
    else
    let removal = trust.ApproveChain(approval, releaseEvidence, completion, removalSubject, [])["guard-removal"]
    let released = other = "none"
    Assert.Equal(released, service.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, removal, "none"))
    Assert.Equal((if released then None else Some "recovery"), anchor.Snapshot().RecoveryFence)
    Assert.Equal(released, service.Snapshot().GuardRemoved)
