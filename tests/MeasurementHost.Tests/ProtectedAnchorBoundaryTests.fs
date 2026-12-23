module MeasurementHost.ProtectedAnchorBoundaryTests

open System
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
                 OpenStore = fun () -> service :> IAnchorStore
                 Receipt = issuer.IssueReceipt; Evidence = issuer.IssueEvidence }
    Assert.Equal(Some Applied, Boundary(deps).Execute request)
    Assert.Equal(0, held)
    Assert.Equal(1, service.Current)
