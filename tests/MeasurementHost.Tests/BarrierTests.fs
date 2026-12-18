module MeasurementHost.BarrierTests

open System
open System.Reflection
open Xunit

// GH-164 AC-9: a missing cleanup barrier implementation must not be treated as clear.
[<Fact>]
let ``cleanup barrier validator exists`` () =
    let validator = Assembly.Load("MeasurementHost").GetType("MeasurementHost.CleanupBarrier")
    Assert.NotNull(validator)
