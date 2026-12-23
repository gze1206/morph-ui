module MeasurementHost.ExperimentCleanupTests

open System
open System.Reflection
open System.Threading
open System.Threading.Tasks
open Xunit

// GH-164 AC-9: cleanup attempts every action and reports failure rather than hiding it.
[<Fact>]
let ``cleanup reports failures after attempting every action`` () =
    let method = Assembly.Load("MeasurementHost").GetType("MeasurementHost.PlatformProbe").GetMethod("RunExperimentCleanup")
    Assert.True(not (isNull method), "experiment cleanup is missing")
    let mutable secondCalled = false
    let actions = [| Action(fun () -> raise (InvalidOperationException("cleanup failed"))); Action(fun () -> secondCalled <- true) |]
    let error = Assert.Throws<TargetInvocationException>(Action(fun () -> method.Invoke(null, [| box actions |]) |> ignore))
    Assert.IsType<AggregateException>(error.InnerException) |> ignore
    Assert.True(secondCalled)

// GH-164 AC-9: an explicit opt-in never enables the experiment in CI.
[<Fact>]
let ``experiment guard refuses CI and missing opt in`` () =
    let method = Assembly.Load("MeasurementHost").GetType("MeasurementHost.PlatformProbe").GetMethod("ShouldRunPublishLockExperiment")
    Assert.True(not (isNull method), "experiment guard is missing")
    let check windows enabled ci = method.Invoke(null, [| box windows; box enabled; box ci |]) :?> bool
    Assert.True(check true true false)
    Assert.False(check false true false)
    Assert.False(check true false false)
    Assert.False(check true true true)

// GH-164 AC-9: termination errors must not leave the process handle open.
[<Fact>]
let ``process cleanup closes handle when termination fails`` () =
    let method = Assembly.Load("MeasurementHost").GetType("MeasurementHost.PlatformProbe").GetMethod("DisposeExperimentProcess")
    Assert.True(not (isNull method), "process cleanup is missing")
    let mutable closed = false
    let error = Assert.Throws<TargetInvocationException>(Action(fun () -> method.Invoke(null, [| box (Action(fun () -> raise (TimeoutException()))); box (Action(fun () -> closed <- true)) |]) |> ignore))
    Assert.IsType<TimeoutException>(error.InnerException) |> ignore
    Assert.True(closed)

// GH-164 AC-9: the actual process owner closes its OS handle even on a timeout.
[<Fact>]
let ``process owner closes real handle after termination timeout`` () =
    let ownerType = Assembly.GetExecutingAssembly().GetTypes() |> Array.find (fun t -> t.Name = "ProcessOwner")
    let constructor = ownerType.GetConstructor([| typeof<Diagnostics.Process>; typeof<Action> |])
    Assert.True(not (isNull constructor), "process owner timeout injection is missing")
    use processHandle = Diagnostics.Process.GetCurrentProcess()
    let osHandle = processHandle.SafeHandle
    let owner = constructor.Invoke([| box processHandle; box (Action(fun () -> raise (TimeoutException()))) |]) :?> IDisposable
    Assert.Throws<TimeoutException>(Action(fun () -> owner.Dispose())) |> ignore
    Assert.True(osHandle.IsClosed)

// GH-164 AC-9: retain the directory if any process termination is unconfirmed, but attempt all processes.
[<Fact>]
let ``failed process cleanup preserves directory and attempts other processes`` () =
    let method = Assembly.Load("MeasurementHost").GetType("MeasurementHost.PlatformProbe").GetMethod("CleanupExperimentScope")
    Assert.True(not (isNull method), "scope cleanup is missing")
    let mutable other = false
    let mutable deleted = false
    let actions = [| Action(fun () -> raise (TimeoutException())); Action(fun () -> other <- true) |]
    let error = Assert.Throws<TargetInvocationException>(Action(fun () -> method.Invoke(null, [| box actions; box (Action(fun () -> deleted <- true)) |]) |> ignore))
    Assert.IsType<AggregateException>(error.InnerException) |> ignore
    Assert.True(other)
    Assert.False(deleted)

// GH-164 AC-9: a timed-out reader must finish before the cleanup caller resumes.
[<Fact>]
let ``reader timeout waits for actual termination before reporting`` () =
    let method = Assembly.Load("MeasurementHost").GetType("MeasurementHost.PlatformProbe").GetMethod("StopExperimentReader")
    Assert.True(not (isNull method), "reader cleanup is missing")
    use cancellation = new CancellationTokenSource()
    let completed = TaskCompletionSource<unit>(TaskCreationOptions.RunContinuationsAsynchronously)
    let call = Task.Run(fun () ->
        try method.Invoke(null, [| box cancellation; box (completed.Task :> Task); box (TimeSpan.FromMilliseconds(30.0)) |]) |> ignore; false
        with :? TargetInvocationException as error -> error.InnerException :? TimeoutException)
    try
        Assert.True(SpinWait.SpinUntil((fun () -> cancellation.IsCancellationRequested), TimeSpan.FromSeconds(5.0)))
        Assert.False(call.Wait(150))
    finally
        completed.TrySetResult(()) |> ignore
    Assert.True(call.Wait(5000))
    Assert.True(call.Result)

// GH-164 AC-9: a same-length corrupted source or a destination from the wrong winner is invalid.
[<Fact>]
let ``publish contents match both sources and the winning contender`` () =
    let probe = Assembly.Load("MeasurementHost").GetType("MeasurementHost.PlatformProbe")
    let sources = probe.GetMethod("PublishSourcesMatch")
    let winner = probe.GetMethod("PublishWinnerMatches")
    Assert.True(not (isNull sources) && not (isNull winner), "publish content validation is missing")
    let expected = [| [| 1uy; 2uy |]; [| 3uy; 4uy |] |]
    let checkSources actual = sources.Invoke(null, [| box expected; box actual |]) :?> bool
    let checkWinner outcomes contents = winner.Invoke(null, [| box expected; box outcomes; box contents |]) :?> bool
    Assert.True(checkSources expected)
    Assert.False(checkSources [| [| 1uy; 9uy |]; expected[1] |])
    Assert.False(checkSources [| expected[0]; [| 3uy; 9uy |] |])
    Assert.True(checkWinner [| true; false |] expected[0])
    Assert.False(checkWinner [| true; false |] expected[1])
    Assert.True(checkWinner [| false; true |] expected[1])
    Assert.False(checkWinner [| false; true |] expected[0])
    Assert.False(checkWinner [| true; true |] expected[0])
