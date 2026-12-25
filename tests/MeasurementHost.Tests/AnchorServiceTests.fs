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

// GH-164 AC-9: no generation becomes active before a matching log entry is confirmed and copied.
[<Fact>]
let ``service confirms and copies generation before starting`` () =
    let head: LogHead = { Sequence = 3L; Hash = String.replicate 64 "a" }
    let next: LogHead = { Sequence = 4L; Hash = String.replicate 64 "b" }
    let entry = { BasedOn = head; Previous = head; Head = next; Generation = 2L; Fenced = false }
    let mutable readCount = 0
    let mutable copied = false
    let log = { new IGenerationLog with
                    member _.Request(basedOn, generation) =
                        Assert.Equal(head, basedOn)
                        Assert.Equal(2L, generation)
                        Some entry
                    member _.Read(sequence) =
                        Assert.Equal(4L, sequence)
                        readCount <- readCount + 1
                        Some entry }
    let copy = { new IGenerationCopy with
                     member _.ReadHead() = Some head
                     member _.Append(value) =
                         Assert.True(readCount > 0)
                         Assert.Equal(entry, value)
                         copied <- true
                         true }
    let service = GenerationService(log, copy)
    Assert.True(service.Start(2L))
    Assert.True(copied)

// GH-164 AC-9: refusal, unconfirmed entries, restore fences and local failure cannot start a service.
[<Theory>]
[<InlineData("reject")>]
[<InlineData("unconfirmed")>]
[<InlineData("changed-entry")>]
[<InlineData("local-failure")>]
[<InlineData("fence")>]
[<InlineData("stale-generation")>]
[<InlineData("bad-generation")>]
[<InlineData("bad-based")>]
[<InlineData("bad-sequence")>]
let ``service remains blocked when generation cannot be established`` (mode: string) =
    let head: LogHead = { Sequence = 3L; Hash = String.replicate 64 "a" }
    let next: LogHead = { Sequence = 4L; Hash = String.replicate 64 "b" }
    let previous = if mode = "fence" || mode = "stale-generation" then { head with Hash = String.replicate 64 "c" } else head
    let based = if mode = "bad-based" then { head with Hash = String.replicate 64 "d" } else head
    let finalHead = if mode = "bad-sequence" then { next with Sequence = 5L } else next
    let generation = if mode = "bad-generation" then 3L else 2L
    let entry = { BasedOn = based; Previous = previous; Head = finalHead; Generation = generation; Fenced = mode = "fence" }
    let mutable copied = false
    let log = { new IGenerationLog with
                    member _.Request(_, _) = if mode = "reject" then None else Some entry
                    member _.Read(_) = if mode = "unconfirmed" then None elif mode = "changed-entry" then Some { entry with Generation = 3L } else Some entry }
    let copy = { new IGenerationCopy with
                     member _.ReadHead() = Some head
                     member _.Append(_) = copied <- true; mode <> "local-failure" }
    let service = GenerationService(log, copy)
    Assert.False(service.Start(2L))
    Assert.False(service.Start(2L))
    if mode = "reject" || mode = "unconfirmed" || mode = "changed-entry" || mode = "stale-generation" || mode = "bad-generation" || mode = "bad-based" || mode = "bad-sequence" then Assert.False(copied)

// GH-164 AC-9: the default log and copy do not establish a generation.
[<Fact>]
let ``service defaults refuse generation`` () =
    let service = GenerationService(RefusingGenerationLog(), RefusingGenerationCopy())
    Assert.False(service.Start(1L))

// GH-164 AC-9: a valid request based on an old generation is decided not-applied.
[<Fact>]
let ``old anchor generation produces not applied`` () =
    let current: MeasurementHost.AnchorRecord.AnchorState = { HostId = "host"; InstallId = "install"; Generation = 2L; Sequence = 4L; Hash = String.replicate 64 "a"; KeyId = "key" }
    let expected = { current with Generation = 1L }
    let next = { expected with Sequence = 5L; Hash = String.replicate 64 "b" }
    Assert.Equal(Some NotApplied, calculateAnchorDecision current expected next)

// GH-164 AC-9: KeyId is part of the expected state, and ordinary CAS cannot rotate it.
[<Fact>]
let ``anchor decision compares expected key id`` () =
    let current: MeasurementHost.AnchorRecord.AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 4L; Hash = String.replicate 64 "a"; KeyId = "key" }
    let next = { current with Sequence = 5L; Hash = String.replicate 64 "b" }
    Assert.Equal(Some NotApplied, calculateAnchorDecision current { current with KeyId = "other" } next)

// GH-164 AC-9: a key transition is not an ordinary CAS update.
[<Fact>]
let ``anchor decision refuses next key change`` () =
    let current: MeasurementHost.AnchorRecord.AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 4L; Hash = String.replicate 64 "a"; KeyId = "key" }
    let next = { current with Sequence = 5L; Hash = String.replicate 64 "b"; KeyId = "other" }
    Assert.Equal(None, calculateAnchorDecision current current next)
// GH-164 AC-9: the real store contract carries complete anchor states rather than fixture integers.
[<Fact>]
let ``anchor store contract carries complete state`` () =
    let contract = typeof<MeasurementHost.FormalLock.IAnchorStore>
    let decide = contract.GetMethod("Decide")
    Assert.Equal(typeof<MeasurementHost.AnchorService.CasRequest>, (decide.GetParameters()).[0].ParameterType)
    Assert.Equal(typeof<MeasurementHost.AnchorRecord.AnchorState option>, contract.GetMethod("Read").ReturnType)
    Assert.NotNull(contract.GetMethod("Lookup"))
    Assert.False(box (MeasurementHost.AnchorProtocol.TestDouble(0)) :? MeasurementHost.FormalLock.IAnchorStore)
    let initial: MeasurementHost.AnchorRecord.AnchorState = { HostId = "host"; InstallId = "install"; Generation = 7L; Sequence = 3L; Hash = String.replicate 64 "a"; KeyId = "service" }
    let request: MeasurementHost.AnchorService.CasRequest = { OperationId = "operation"; Expected = initial; Next = { initial with Sequence = 4L; Hash = String.replicate 64 "b" } }
    let store = MeasurementHost.FormalLock.RefusingAnchorStore() :> MeasurementHost.FormalLock.IAnchorStore
    Assert.Throws<System.NotSupportedException>(fun () -> store.Lookup(request) |> ignore) |> ignore
    Assert.Throws<System.NotSupportedException>(fun () -> store.Decide(request) |> ignore) |> ignore

// GH-164 AC-9: an unauthenticated decision log cannot activate a service.
[<Fact>]
let ``decision service refuses local history without authenticated log`` () =
    let head: LogHead = { Sequence = 0L; Hash = String.replicate 64 "a" }
    let next: LogHead = { Sequence = 1L; Hash = String.replicate 64 "b" }
    let entry = { BasedOn = head; Previous = head; Head = next; Generation = 1L; Fenced = false }
    let mutable local = head
    let generationLog = { new IGenerationLog with
                            member _.Request(_, _) = Some entry
                            member _.Read(_) = Some entry }
    let copy = { new IGenerationCopy with
                    member _.ReadHead() = Some local
                    member _.Append(value) = local <- value.Head; true }
    let decisions = { new IDecisionCopy with
                        member _.ReadDecisions() = Some (local, [])
                        member _.AppendDecision(_) = true }
    let log = { new IDecisionLog with
                    member _.Append(_, _) = None
                    member _.Read(_) = None }
    let initial: MeasurementHost.AnchorRecord.AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "c"; KeyId = "key" }
    use key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256)
    let service = DecisionService(GenerationService(generationLog, copy), copy, decisions, log, initial, key, "key")
    Assert.False(service.Start(1L))
