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
