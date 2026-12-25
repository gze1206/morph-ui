module MeasurementHost.ObserverGateTests

open Xunit
open MeasurementHost.AnchorService
open MeasurementHost.ObserverGate

// GH-164 AC-9: generation mismatch fences and a sealed operation cannot be decided.
[<Fact>]
let ``observer gate rejects old generations sealed operations and fences`` () =
    let head: LogHead = { Sequence = 1L; Hash = String.replicate 64 "a" }
    Assert.False(canDecide 1L "op" initial)
    let active, fenced = generation head head 1L initial |> Option.get
    Assert.False(fenced)
    Assert.True(canDecide 1L "op" active)
    let next, fencedAgain = generation head head 2L active |> Option.get
    Assert.False(fencedAgain)
    Assert.False(canDecide 1L "op" next)
    Assert.True(canDecide 2L "op" next)
    let sealedState = seal "op" next |> Option.get
    Assert.False(canDecide 2L "op" sealedState)
    Assert.True(canDecide 2L "other" sealedState)
    Assert.False(canDecide 2L "other" (fence sealedState))
    let mismatch = { head with Hash = String.replicate 64 "b" }
    let restored, wasFenced = generation head mismatch 3L next |> Option.get
    Assert.True(wasFenced)
    Assert.False(canDecide 3L "op" restored)
    Assert.True((generation head head 1L next).IsNone)
    Assert.True((generation head head 3L restored).IsNone)
    let decided = decide 2L "done" next |> Option.get
    Assert.False(canDecide 2L "done" decided)
    Assert.True((seal "done" decided).IsNone)
    Assert.True((seal "op" sealedState).IsNone)

// GH-164 AC-9: a stale restored head takes precedence even if the generation was used.
[<Fact>]
let ``observer gate fences stale head with reused generation`` () =
    let old: LogHead = { Sequence = 0L; Hash = String.replicate 64 "a" }
    let current: LogHead = { Sequence = 2L; Hash = String.replicate 64 "b" }
    let active, _ = generation old old 1L initial |> Option.get
    Assert.True((generation current current 1L active).IsNone)
    match generation current old 1L active with
    | Some (fenced, recorded) -> Assert.True(recorded); Assert.False(canDecide 1L "op" fenced)
    | None -> Assert.Fail("stale reused generation must create a fence")
