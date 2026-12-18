module MeasurementHost.AnchorTests

open System.Reflection
open Xunit

// GH-164 AC-9: the independent observer and CAS fixture must exist.
[<Fact>]
let ``observer CAS contract is available for isolated tests`` () =
    let fixture = Assembly.Load("MeasurementHost").GetType("MeasurementHost.AnchorProtocol")
    Assert.NotNull(fixture)
