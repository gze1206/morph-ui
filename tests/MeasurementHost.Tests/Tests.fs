module MeasurementHost.Tests

open System.Text.Json
open Xunit
open MeasurementHost.Program

// GH-164 AC-3: JavaScript renders negative zero as zero and switches to exponent form at 1e21.
[<Fact>]
let ``number formatting follows the fixed JavaScript boundary cases`` () =
    Assert.Equal("0", number -0.0)
    Assert.Equal("1e+21", number 1e21)
    Assert.Equal("0.000001", number 1e-6)

// GH-164 AC-3: parsing duplicate names retains the last value and first key position.
[<Fact>]
let ``duplicate properties retain JavaScript ordering`` () =
    use input = JsonDocument.Parse("{\"b\":0,\"a\":1,\"b\":2}")
    Assert.Equal("{\"b\":2,\"a\":1}", stringify input.RootElement)
