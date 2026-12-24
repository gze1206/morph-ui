module MeasurementHost.FileBarrierLedgerTests

open System.Reflection
open Xunit

// GH-164 AC-9: the file ledger has an explicit entry point before it is wired to the runner.
[<Fact>]
let ``file barrier ledger exposes its implementation`` () =
    let ledger = Assembly.Load("MeasurementHost").GetType("MeasurementHost.FileBarrierLedger")
    Assert.True(not (isNull ledger), "file barrier ledger is missing")
