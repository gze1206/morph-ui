module MeasurementHost.AnchorServiceTests

open Xunit
open MeasurementHost.AnchorContract
open MeasurementHost.AnchorService

// GH-164 AC-9: a decision is computed from the current anchor and request.
[<Fact>]
let ``service calculates applied and not applied decisions`` () =
    let request = { Id = "op"; Hash = "hash"; Expected = 4; Next = 5 }
    Assert.Equal(Some Applied, calculateDecision 4 request)
    Assert.Equal(Some NotApplied, calculateDecision 3 request)
    Assert.Equal(Some NotApplied, calculateDecision 4 { request with Next = 6 })
    Assert.Equal(None, calculateDecision 4 { request with Id = "" })
    Assert.Equal(None, calculateDecision 4 { request with Hash = "" })
    Assert.Equal(Some NotApplied, calculateDecision System.Int32.MaxValue { request with Expected = System.Int32.MaxValue; Next = System.Int32.MinValue })
