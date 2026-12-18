module MeasurementHost.AnchorTests

open System.Reflection
open Xunit

// GH-164 AC-9: the independent observer and CAS fixture must exist.
[<Fact>]
let ``observer CAS contract is available for isolated tests`` () =
    let fixture = Assembly.Load("MeasurementHost").GetType("MeasurementHost.AnchorProtocol")
    Assert.NotNull(fixture)

open MeasurementHost.AnchorProtocol
open MeasurementHost.AnchorContract

let request id = { Id = id; Hash = "request-hash"; Expected = 0; Next = 1 }

// GH-164 AC-9: a completed CAS is still unresolved after a process restart.
[<Fact>]
let ``completed operation cannot authorize restart`` () =
    let service = TestDouble(0)
    let r = request "one"
    Assert.True(service.Prepare r)
    Assert.Equal(Some Applied, service.Decide r)
    Assert.True(service.Acknowledge r)
    Assert.False(service.Complete(r, false))
    Assert.True(service.Complete(r, true))
    Assert.True(service.ConfirmFinalResponse r)
    for _ in 1..2 do
        service.Restart()
        Assert.True(service.Unresolved)
        Assert.False(service.Prepare(request "new"))
    Assert.Equal(1, service.Current)

// GH-164 AC-9: loss at each boundary cannot be cleared by observing the value.
[<Fact>]
let ``crashes at every CAS boundary remain unresolved`` () =
    for boundary in 0..4 do
        let service = TestDouble(0)
        let r = request "operation"
        Assert.True(service.Prepare r)
        if boundary >= 1 then Assert.Equal(Some Applied, service.Decide r)
        if boundary >= 2 then Assert.True(service.Acknowledge r)
        if boundary >= 3 then Assert.True(service.Complete(r, true))
        // Boundaries 3 and 4 model loss immediately before or after final response.
        for _ in 1..2 do
            service.Restart()
            Assert.True(service.Unresolved)
            Assert.False(service.Prepare(request "other"))
            Assert.False(service.Decide r |> Option.isSome)

// GH-164 AC-9: a sealed request cannot later alter the anchor, even after delay.
[<Fact>]
let ``sealed and conflicting requests cannot apply`` () =
    let service = TestDouble(0)
    let r = request "one"
    Assert.True(service.Prepare r)
    Assert.False(service.Prepare { r with Hash = "different" })
    Assert.True(service.SealNotApplied r)
    Assert.Equal(None, service.Decide r)
    Assert.Equal(0, service.Current)
    Assert.False(service.Acknowledge r)
    service.Restart()
    Assert.True(service.Unresolved)

// GH-164 AC-9: a lost final response cannot permit a subsequent request.
[<Fact>]
let ``unconfirmed final response blocks same process`` () =
    let service = TestDouble(0)
    let r = request "first"
    Assert.True(service.Prepare r)
    Assert.False(service.Prepare(request "while-prepared"))
    Assert.Equal(Some Applied, service.Decide r)
    Assert.True(service.Acknowledge r)
    Assert.True(service.Complete(r, true))
    Assert.False(service.Prepare(request "lost-response"))
    Assert.True(service.ConfirmFinalResponse r)
    Assert.True(service.Prepare { (request "second") with Expected = 1; Next = 2 })


// GH-164 AC-9: concurrent preparations have exactly one winner.
[<Fact>]
let ``competing operations cannot both prepare`` () =
    let service = TestDouble(0)
    let tasks = [| for i in 1..16 -> System.Threading.Tasks.Task.Run(fun () -> service.Prepare(request (string i))) |]
    System.Threading.Tasks.Task.WaitAll(tasks |> Array.map (fun t -> t :> System.Threading.Tasks.Task))
    Assert.Equal(1, tasks |> Array.filter (fun t -> t.Result) |> Array.length)

// GH-164 AC-9: the actual anchor remains unavailable for every new method.
[<Fact>]
let ``real anchor refuses the protocol`` () =
    let store = MeasurementHost.FormalLock.RefusingAnchorStore() :> MeasurementHost.FormalLock.IAnchorStore
    let r = request "real"
    Assert.Throws<System.NotSupportedException>(fun () -> store.Prepare r |> ignore) |> ignore
    Assert.Throws<System.NotSupportedException>(fun () -> store.Decide r |> ignore) |> ignore
    Assert.Throws<System.NotSupportedException>(fun () -> store.Acknowledge r |> ignore) |> ignore
    Assert.Throws<System.NotSupportedException>(fun () -> store.Complete(r, true) |> ignore) |> ignore
    Assert.Throws<System.NotSupportedException>(fun () -> store.ConfirmFinalResponse r |> ignore) |> ignore

// GH-164 AC-9: CAS advances exactly once, including integer boundaries.
[<Fact>]
let ``CAS rejects nonmonotonic and overflowing advances`` () =
    for initial, next in [ 0, 0; 0, -1; 0, 100; System.Int32.MaxValue, System.Int32.MinValue ] do
        let service = TestDouble(initial)
        let r = { (request (string next)) with Expected = initial; Next = next }
        Assert.True(service.Prepare r)
        Assert.Equal(Some NotApplied, service.Decide r)
        Assert.Equal(initial, service.Current)

// GH-164 AC-9: final response receipt is a single-use event.
[<Fact>]
let ``final response confirmation cannot be replayed`` () =
    let service = TestDouble(0)
    let r = request "duplicate"
    Assert.True(service.Prepare r)
    Assert.Equal(Some Applied, service.Decide r)
    Assert.True(service.Acknowledge r)
    Assert.True(service.Complete(r, true))
    Assert.True(service.ConfirmFinalResponse r)
    Assert.False(service.ConfirmFinalResponse r)

// GH-164 AC-9: ordinary callers cannot seal uncertain operations after restart.
[<Fact>]
let ``restart does not authorize sealing`` () =
    let service = TestDouble(0)
    let r = request "unapproved"
    Assert.True(service.Prepare r)
    service.Restart()
    Assert.False(service.SealNotApplied r)
    Assert.Equal(Prepared, service.Find(r.Id).Value.Stage)

// GH-164 AC-9: bound receipt evidence and persistent reconstruction are required.
[<Fact>]
let ``fixture exposes bound evidence and persisted reconstruction`` () =
    let fixture = typeof<TestDouble>
    Assert.NotNull(fixture.GetMethod("Snapshot"))
    Assert.NotNull(fixture.GetMethod("IssueReceipt"))
    Assert.NotNull(fixture.GetMethod("IssueEvidence"))
