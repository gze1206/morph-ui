module MeasurementHost.ProtectedAnchorBoundaryTests

open System
open System.IO
open Xunit
open MeasurementHost.AnchorContract
open MeasurementHost.AnchorProtocol
open MeasurementHost.FormalLock
open MeasurementHost.ProtectedAnchorBoundary

let private request = { Id = "one"; Hash = "hash"; Expected = 0; Next = 1 }

// GH-164 AC-9: the test boundary completes the fixture protocol while both leases are held.
[<Fact>]
let ``fixture completes under guard and lock`` () =
    let issuer = FixtureIssuer()
    let service = TestDouble(0)
    let mutable held = 0
    let lease () = held <- held + 1; { new IDisposable with member _.Dispose() = held <- held - 1 }
    let deps = { Verify = fun () -> held = 0 || held = 2
                 AcquireGuard = lease; AcquireLock = lease
                 OpenStore = fun () -> service :> IFixtureAnchorStore
                 Receipt = issuer.IssueReceipt; Evidence = issuer.IssueEvidence }
    Assert.Equal(Some Applied, Boundary(deps).Execute request)
    Assert.Equal(0, held)
    Assert.Equal(1, service.Current)

// GH-164 AC-9: a reentrant callback must poison the outer operation before it mutates the service.
[<Fact>]
let ``reentrant verification blocks the outer operation`` () =
    let issuer = FixtureIssuer()
    let service = TestDouble(0)
    let mutable checks = 0
    let mutable nested = Some Applied
    let mutable boundary: Boundary option = None
    let mutable releases = 0
    let lease () = { new IDisposable with member _.Dispose() = releases <- releases + 1 }
    let deps = { Verify = fun () ->
                    checks <- checks + 1
                    if checks = 3 then nested <- boundary.Value.Execute Unchecked.defaultof<Request>
                    true
                 AcquireGuard = lease; AcquireLock = lease
                 OpenStore = fun () -> service :> IFixtureAnchorStore
                 Receipt = issuer.IssueReceipt; Evidence = issuer.IssueEvidence }
    let current = Boundary(deps)
    boundary <- Some current
    let result = current.Execute request
    Assert.Equal(None, nested)
    Assert.Equal(None, result)
    Assert.Equal(0, service.Current)
    Assert.True(service.Find(request.Id).IsNone)
    Assert.Equal(2, releases)
    Assert.Equal(None, current.Execute request)

// GH-164 AC-9: reentry from every injected callback rejects even a valid nested request.
[<Fact>]
let ``reentry from each callback stops later work and poisons the boundary`` () =
    let callbacks = ["verify"; "guard"; "lock"; "open"; "prepare"; "decide"; "deliver"; "send"; "receipt"; "ack"; "evidence"; "complete"; "confirm"; "lock-dispose"; "guard-dispose"]
    for trigger in callbacks do
        let issuer = FixtureIssuer()
        let events = ResizeArray<string>()
        let mutable boundary: Boundary option = None
        let mutable nested = Some Applied
        let mutable invoked = false
        let record name =
            events.Add name
            if name = trigger && not invoked then
                invoked <- true
                nested <- boundary.Value.Execute request
        let lease name = { new IDisposable with member _.Dispose() = record (name + "-dispose") }
        let store = { new IFixtureAnchorStore with
                        member _.Read() = raise (NotSupportedException())
                        member _.Prepare _ = record "prepare"; true
                        member _.Decide _ = record "decide"; Some Applied
                        member _.DeliverDecision _ = record "deliver"; true
                        member _.SendReceipt _ = record "send"; true
                        member _.Acknowledge(_, _, _) = record "ack"; true
                        member _.Complete(_, _, _) = record "complete"; true
                        member _.ConfirmFinalResponse _ = record "confirm"; true }
        let deps = { Verify = fun () -> record "verify"; true
                     AcquireGuard = fun () -> record "guard"; lease "guard"
                     AcquireLock = fun () -> record "lock"; lease "lock"
                     OpenStore = fun () -> record "open"; store
                     Receipt = fun r -> record "receipt"; issuer.IssueReceipt r
                     Evidence = fun r -> record "evidence"; issuer.IssueEvidence r }
        let current = Boundary(deps)
        boundary <- Some current
        let result = current.Execute request
        Assert.True(invoked, trigger)
        Assert.Equal(None, nested)
        Assert.Equal(None, result)
        let after = events |> Seq.skip ((events |> Seq.findIndex ((=) trigger)) + 1) |> Seq.toList
        Assert.True(after |> List.forall (fun event -> event.EndsWith("-dispose")), trigger)
        let count = events.Count
        Assert.Equal(None, current.Execute request)
        Assert.Equal(count, events.Count)

// GH-164 AC-9: failures at any service stage are sticky and never advance to a later stage.
[<Fact>]
let ``service failures stop the fixture boundary and release leases`` () =
    let stages = ["prepare"; "decide"; "deliver"; "send"; "receipt"; "ack"; "evidence"; "complete"; "confirm"]
    for failed in stages do
        for throws in [false; true] do
            let calls = ResizeArray<string>()
            let releases = ResizeArray<string>()
            let issuer = FixtureIssuer()
            let step name =
                calls.Add name
                if name = failed && throws then raise (IOException name)
                name <> failed
            let lease name = { new IDisposable with member _.Dispose() = releases.Add name }
            let store = { new IFixtureAnchorStore with
                            member _.Read() = raise (NotSupportedException())
                            member _.Prepare _ = step "prepare"
                            member _.Decide _ = if step "decide" then Some Applied else None
                            member _.DeliverDecision _ = step "deliver"
                            member _.SendReceipt _ = step "send"
                            member _.Acknowledge(_, _, _) = step "ack"
                            member _.Complete(_, _, _) = step "complete"
                            member _.ConfirmFinalResponse _ = step "confirm" }
            let deps = { Verify = fun () -> true
                         AcquireGuard = fun () -> lease "guard"
                         AcquireLock = fun () -> lease "lock"
                         OpenStore = fun () -> store
                         Receipt = fun r -> if step "receipt" then issuer.IssueReceipt r else Unchecked.defaultof<Receipt>
                         Evidence = fun r -> if step "evidence" then issuer.IssueEvidence r else Unchecked.defaultof<Evidence> }
            let boundary = Boundary(deps)
            Assert.Equal(None, boundary.Execute request)
            Assert.Equal<string list>(stages |> List.take ((List.findIndex ((=) failed) stages) + 1), List.ofSeq calls)
            Assert.Equal<string list>(["lock"; "guard"], List.ofSeq releases)
            let count = calls.Count
            Assert.Equal(None, boundary.Execute request)
            Assert.Equal(count, calls.Count)

// GH-164 AC-9: each observation is checked again and uncertainty blocks all later calls.
[<Fact>]
let ``verification failures and exceptions poison the boundary`` () =
    for failureCheck in 1 .. 12 do
        for throws in [false; true] do
            let issuer = FixtureIssuer()
            let service = TestDouble(0)
            let mutable checks = 0
            let mutable opens = 0
            let mutable releases = 0
            let lease () = { new IDisposable with member _.Dispose() = releases <- releases + 1 }
            let deps = { Verify = fun () ->
                            checks <- checks + 1
                            if checks = failureCheck && throws then raise (IOException())
                            checks <> failureCheck
                         AcquireGuard = lease; AcquireLock = lease
                         OpenStore = fun () -> opens <- opens + 1; service :> IFixtureAnchorStore
                         Receipt = issuer.IssueReceipt; Evidence = issuer.IssueEvidence }
            let boundary = Boundary(deps)
            Assert.Equal(None, boundary.Execute request)
            Assert.Equal((if failureCheck = 1 then 0 else 2), releases)
            let previous = opens
            Assert.Equal(None, boundary.Execute request)
            Assert.Equal(previous, opens)

// GH-164 AC-9: setup, cleanup and the default implementation fail closed.
[<Fact>]
let ``acquisition and disposal failures cannot return success`` () =
    let issuer = FixtureIssuer()
    for failure in ["guard"; "lock"; "open"; "lock-dispose"; "guard-dispose"] do
        let mutable guardDisposed = false
        let mutable lockDisposed = false
        let lease name =
            if failure = name then raise (IOException name)
            { new IDisposable with
                member _.Dispose() =
                    if name = "guard" then guardDisposed <- true else lockDisposed <- true
                    if failure = name + "-dispose" then raise (IOException name) }
        let deps = { Verify = fun () -> true
                     AcquireGuard = fun () -> lease "guard"
                     AcquireLock = fun () -> lease "lock"
                     OpenStore = fun () -> if failure = "open" then raise (IOException()) else TestDouble(0) :> IFixtureAnchorStore
                     Receipt = issuer.IssueReceipt; Evidence = issuer.IssueEvidence }
        let boundary = Boundary(deps)
        Assert.Equal(None, boundary.Execute request)
        Assert.Equal(failure <> "guard", guardDisposed)
        Assert.Equal(failure <> "guard" && failure <> "lock", lockDisposed)
        Assert.Equal(None, boundary.Execute request)
    Assert.Equal(None, (refusing()).Execute request)

// GH-164 AC-9: a lost response after a service mutation is never treated as a retry permit.
[<Fact>]
let ``lost responses preserve unresolved fixture operations across restart`` () =
    for lost in ["prepare"; "decide"; "deliver"; "send"; "ack"; "complete"; "confirm"] do
        let issuer = FixtureIssuer()
        let service = TestDouble(0)
        let real = service :> IFixtureAnchorStore
        let store = { new IFixtureAnchorStore with
                        member _.Read() = real.Read()
                        member _.Prepare r = let value = real.Prepare r in value && lost <> "prepare"
                        member _.Decide r = let value = real.Decide r in if lost = "decide" then None else value
                        member _.DeliverDecision r = let value = real.DeliverDecision r in value && lost <> "deliver"
                        member _.SendReceipt r = let value = real.SendReceipt r in value && lost <> "send"
                        member _.Acknowledge(r, receipt, durable) = let value = real.Acknowledge(r, receipt, durable) in value && lost <> "ack"
                        member _.Complete(r, evidence, durable) = let value = real.Complete(r, evidence, durable) in value && lost <> "complete"
                        member _.ConfirmFinalResponse r = let value = real.ConfirmFinalResponse r in value && lost <> "confirm" }
        let lease () = { new IDisposable with member _.Dispose() = () }
        let deps = { Verify = (fun () -> true); AcquireGuard = lease; AcquireLock = lease
                     OpenStore = (fun () -> store); Receipt = issuer.IssueReceipt; Evidence = issuer.IssueEvidence }
        let boundary = Boundary(deps)
        Assert.Equal(None, boundary.Execute request)
        Assert.Equal(None, boundary.Execute { request with Id = "other" })
        let mutable snapshot = service.Snapshot()
        for _ in 1 .. 2 do
            let restored = TestDouble.Restore(snapshot)
            Assert.True(restored.Unresolved)
            Assert.False(restored.Prepare { request with Id = "other" })
            snapshot <- restored.Snapshot()
