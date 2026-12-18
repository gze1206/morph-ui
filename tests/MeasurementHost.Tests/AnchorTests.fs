module MeasurementHost.AnchorTests

open System
open Xunit
open MeasurementHost.AnchorProtocol
open MeasurementHost.AnchorContract

let private issuer = FixtureIssuer()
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
    for bad in [ { receipt with Signature = "forged" }; issuer.SignReceipt { receipt with OperationId = "other" }; issuer.SignReceipt { receipt with ResponseHash = "other" }; issuer.SignReceipt { receipt with Issuer = "other" }; issuer.IssueReceipt(request "other") ] do
        Assert.False(service.Acknowledge(r, bad, true))
    Assert.True(service.Acknowledge(r, receipt, true))
    Assert.False(service.Acknowledge(r, receipt, true))

// GH-164 AC-9: completion requires bound independent fixture evidence and cannot replay.
[<Fact>]
let ``observer evidence rejects forgery cross operation issuer and replay`` () =
    let service = TestDouble(0)
    let r = request "one"
    prepare service r
    let receipt = ack service r
    let evidence = issuer.IssueEvidence receipt
    for bad in [ { evidence with Signature = "forged" }; issuer.SignEvidence { evidence with OperationId = "other" }; issuer.SignEvidence { evidence with ReceiptHash = "other" }; issuer.SignEvidence { evidence with Issuer = "other" }; issuer.IssueEvidence(issuer.IssueReceipt(request "other")) ] do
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
    for bad in [ { auth with Signature = "forged" }; issuer.SignRecovery { auth with OperationId = "other" }; issuer.SignRecovery { auth with RequestHash = "other" }; issuer.SignRecovery { auth with Fence = "other" }; issuer.SignRecovery { auth with Issuer = "other" } ] do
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

// GH-164 AC-9: production anchor is unavailable regardless of fixture evidence.
[<Fact>]
let ``real anchor refuses the protocol`` () =
    let store = MeasurementHost.FormalLock.RefusingAnchorStore() :> MeasurementHost.FormalLock.IAnchorStore
    let fixture = TestDouble(0)
    let r = request "real"
    let receipt = issuer.IssueReceipt r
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
    let store = fixture :> MeasurementHost.FormalLock.IAnchorStore
    let r = request "interface"
    Assert.True(store.Prepare r)
    Assert.Equal(Some Applied, store.Decide r)
    Assert.True(store.DeliverDecision r)
    Assert.True(store.SendReceipt r)
    let receipt = issuer.IssueReceipt r
    Assert.True(store.Acknowledge(r, receipt, true))
    Assert.True(store.Complete(r, issuer.IssueEvidence receipt, true))
    Assert.True(store.ConfirmFinalResponse r)
    let refusing = MeasurementHost.FormalLock.RefusingAnchorStore() :> MeasurementHost.FormalLock.IAnchorStore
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
