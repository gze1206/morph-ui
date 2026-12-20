module MeasurementHost.PublishLockExperiments

open System
open System.Reflection
open Xunit

let private probe () = Assembly.Load("MeasurementHost").GetType("MeasurementHost.PlatformProbe")

let private rejects (validate: MethodInfo) (arguments: bool list) =
    let error = Assert.Throws<TargetInvocationException>(Action(fun () -> validate.Invoke(null, arguments |> List.map box |> List.toArray) |> ignore))
    Assert.IsType<InvalidOperationException>(error.InnerException) |> ignore

// GH-164 AC-9: a publish round whose sources, destination or contenders are unconfirmed is not an observation.
[<Fact>]
let ``publish round validation rejects an unconfirmed round`` () =
    let validate = probe().GetMethod("ValidatePublishRound")
    Assert.True(not (isNull validate), "publish round validation is missing")
    validate.Invoke(null, [| box true; box true; box true; box true |]) |> ignore
    // Each row violates exactly one condition: same directory, complete flushed sources, absent destination, distinct processes.
    for row in [ [ false; true; true; true ]; [ true; false; true; true ]; [ true; true; false; true ]; [ true; true; true; false ] ] do
        rejects validate row

// GH-164 AC-9: a lock round counts only when an existing file is held by another live process that reported the lock.
[<Fact>]
let ``lock round validation rejects an unconfirmed holder`` () =
    let validate = probe().GetMethod("ValidateLockRound")
    Assert.True(not (isNull validate), "lock round validation is missing")
    validate.Invoke(null, [| box true; box true; box true; box true |]) |> ignore
    // Each row violates exactly one condition: existing file, separate holder, reported lock, live holder.
    for row in [ [ false; true; true; true ]; [ true; false; true; true ]; [ true; true; false; true ]; [ true; true; true; false ] ] do
        rejects validate row
