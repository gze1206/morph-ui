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

// GH-164 AC-3: the public formatter remains callable with a System.Text.Json value.
[<Fact>]
let ``public formatter accepts parsed scalar values`` () =
    use input = JsonDocument.Parse("[true,null,-0]")
    Assert.Equal("[true,null,0]", stringify input.RootElement)

// GH-164 AC-3: direct library callers also get a controlled limit before stack exhaustion.
[<Fact>]
let ``deep values report the depth limit`` () =
    use input = JsonDocument.Parse(System.String('[', 300) + "0" + System.String(']', 300), JsonDocumentOptions(MaxDepth = 8192))
    Assert.Throws<DepthLimit>(fun () -> stringify input.RootElement |> ignore) |> ignore

// GH-164 AC-2: comparison locates differences beyond truncated diagnostic previews.
[<Fact>]
let ``first differing byte is not truncated`` () =
    let expected = Array.create 2048 65uy
    let actual = Array.copy expected
    actual[1500] <- 66uy
    Assert.Equal(1500, firstDifference expected actual)
