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

// GH-164 AC-9: the persisted anchor compares generation, sequence and hash.
[<Fact>]
let ``service compares complete anchor state`` () =
    let current: MeasurementHost.AnchorRecord.AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 4L; Hash = String.replicate 64 "a"; KeyId = "key" }
    let next = { current with Sequence = 5L; Hash = String.replicate 64 "b" }
    Assert.Equal(Some Applied, calculateAnchorDecision current current next)
    Assert.Equal(Some NotApplied, calculateAnchorDecision current { current with Hash = String.replicate 64 "c" } next)
    Assert.Equal(Some NotApplied, calculateAnchorDecision current { current with Generation = 2L } next)
    Assert.Equal(Some NotApplied, calculateAnchorDecision current { current with Sequence = 3L } next)
    Assert.Equal(Some NotApplied, calculateAnchorDecision current { current with Sequence = 3L } { next with Sequence = 4L })
    Assert.Equal(Some NotApplied, calculateAnchorDecision current current { next with Sequence = 6L })
    Assert.Equal(None, calculateAnchorDecision current current { next with Hash = "invalid" })
    Assert.Equal(None, calculateAnchorDecision current current { next with HostId = "other" })
    Assert.Equal(None, calculateAnchorDecision current current { next with Generation = 2L })
    let atLimit = { current with Sequence = System.Int64.MaxValue }
    Assert.Equal(Some NotApplied, calculateAnchorDecision atLimit atLimit { atLimit with Sequence = 0L })
