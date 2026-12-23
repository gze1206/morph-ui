module MeasurementHost.ExperimentCleanupTests

open System
open System.Reflection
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
