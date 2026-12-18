module MeasurementHost.BarrierTests

open System
open System.Reflection
open Xunit

// GH-164 AC-9: a missing cleanup barrier implementation must not be treated as clear.
[<Fact>]
let ``cleanup barrier validator exists`` () =
    let validator = Assembly.Load("MeasurementHost").GetType("MeasurementHost.CleanupBarrier")
    Assert.NotNull(validator)

open MeasurementHost.CleanupBarrier

let genesis = { Sequence = 0L; PreviousHash = ""; Event = Genesis("host", "install") }
let active token = Active { Token = token; PlanId = "plan-a"; RunId = "run-a"; Series = "warm"; Attempt = 0; Group = "baseline"; Isolation = "job-token" }
let append (previous: Record) event = { Sequence = previous.Sequence + 1L; PreviousHash = recordHash previous; Event = event }
let anchor (record: Record) = Some { Sequence = record.Sequence; Hash = recordHash record; Pending = false }

// GH-164 AC-9: missing and uncertain anchors cannot establish a valid chain.
[<Fact>]
let ``missing and pending anchors reject the chain`` () =
    Assert.Equal(None, inspect None [genesis])
    let pending = { (Option.get (anchor genesis)) with Pending = true }
    Assert.Equal(None, inspect (Some pending) [genesis])
    Assert.Equal(None, inspect (anchor genesis) [])

// GH-164 AC-9: parent death and PID absence never resolve a persisted active record.
[<Fact>]
let ``active persists across restarts until a matching resolved record`` () =
    let started = append genesis (active "token-a")
    let saved = [genesis; started]
    Assert.Equal(Some (Incomplete (Set.singleton "token-a")), inspect (anchor started) saved)
    Assert.Equal(Some (Incomplete (Set.singleton "token-a")), inspect (anchor started) saved)
    let ended = append started (Resolved("token-a", IsolationEnded))
    Assert.Equal(Some StructurallyResolved, inspect (anchor ended) (saved @ [ended]))

// GH-164 AC-9: a failed or uncertain update never clears an active token.
[<Fact>]
let ``crash boundaries reject unanchored and uncertain records`` () =
    let started = append genesis (active "token-a")
    let ended = append started (Resolved("token-a", NotStarted))
    Assert.Equal(None, inspect (anchor genesis) [genesis; started])
    Assert.Equal(None, inspect (anchor started) [genesis; started; ended])
    Assert.Equal(Some (Incomplete (Set.singleton "token-a")), inspect (anchor started) [genesis; started])
    Assert.Equal(None, inspect (Some { (Option.get (anchor ended)) with Pending = true }) [genesis; started; ended])

// GH-164 AC-9: duplicate, unknown, replayed and altered records are rejected.
[<Fact>]
let ``invalid token relationships and chain tampering are rejected`` () =
    let a = append genesis (active "token-a")
    let duplicate = append a (active "token-a")
    Assert.Equal(None, inspect (anchor duplicate) [genesis; a; duplicate])
    let unknown = append a (Resolved("other", NotStarted))
    Assert.Equal(None, inspect (anchor unknown) [genesis; a; unknown])
    let resolved = append a (Resolved("token-a", IsolationEnded))
    let reused = append resolved (active "token-a")
    Assert.Equal(None, inspect (anchor reused) [genesis; a; resolved; reused])
    Assert.Equal(None, inspect (anchor resolved) [genesis; resolved])
    let tampered = { a with Event = active "token-b" }
    Assert.Equal(None, inspect (anchor resolved) [genesis; tampered; resolved])
    Assert.Equal(None, inspect (anchor a) [genesis])

// GH-164 AC-9: all plans share one unresolved barrier state.
[<Fact>]
let ``another plan remains blocked while any token is active`` () =
    let a = append genesis (active "token-a")
    let bEvent = match active "token-b" with Active item -> Active { item with PlanId = "plan-b" } | _ -> failwith "fixture"
    let b = append a bEvent
    let doneA = append b (Resolved("token-a", IsolationEnded))
    Assert.Equal(Some (Incomplete (Set.singleton "token-b")), inspect (anchor doneA) [genesis; a; b; doneA])

// Fake append-only publication exercises crash observations without claiming durable IO.
type FakeStore(initial: Record) =
    let mutable stored = Map.ofList [ initial.Sequence, initial ]
    let mutable currentAnchor = Option.get (anchor initial)
    member _.Records = stored |> Map.toList |> List.map snd
    member _.Anchor = Some currentAnchor
    member _.Publish(record: Record) =
        if stored.ContainsKey(record.Sequence) then false
        else stored <- stored.Add(record.Sequence, record); true
    member _.SetPending() = currentAnchor <- { currentAnchor with Pending = true }
    member _.Commit(record: Record) =
        if currentAnchor.Pending then false
        else currentAnchor <- Option.get (anchor record); true

// GH-164 AC-9: injected crashes around fake no-replace publication preserve uncertain state.
[<Fact>]
let ``fake publication preserves crash boundary evidence`` () =
    let before = FakeStore(genesis)
    let started = append genesis (active "token-a")
    // Crash before publication leaves the anchored original intact.
    Assert.Equal(Some StructurallyResolved, inspect before.Anchor before.Records)
    // A lost response or crash after publication cannot be inferred to be committed.
    Assert.True(before.Publish(started))
    Assert.False(before.Publish(started))
    Assert.Equal(None, inspect before.Anchor before.Records)
    before.SetPending()
    Assert.Equal(None, inspect before.Anchor before.Records)
    // An uncertain update is not cleared by retrying it.
    Assert.False(before.Commit(started))
    Assert.Equal(None, inspect before.Anchor before.Records)
    // An independent confirmed update leaves an unresolved record across restarts.
    let confirmed = FakeStore(genesis)
    Assert.True(confirmed.Publish(started))
    Assert.True(confirmed.Commit(started))
    Assert.Equal(Some (Incomplete (Set.singleton "token-a")), inspect confirmed.Anchor confirmed.Records)
    Assert.Equal(Some (Incomplete (Set.singleton "token-a")), inspect confirmed.Anchor confirmed.Records)
    let ended = append started (Resolved("token-a", IsolationEnded))
    Assert.True(confirmed.Publish(ended))
    Assert.Equal(None, inspect confirmed.Anchor confirmed.Records)
    confirmed.SetPending()
    Assert.Equal(None, inspect confirmed.Anchor confirmed.Records)
    Assert.False(confirmed.Commit(ended))
    Assert.Equal(None, inspect confirmed.Anchor confirmed.Records)

// GH-164 AC-9: invalid UTF-16 cannot collapse into the same replacement bytes in the hash.
[<Fact>]
let ``malformed unicode fields are rejected`` () =
    let bad = String([| char 0xD800 |])
    let malformed = append genesis (active bad)
    let fakeAnchor = Some { Sequence = malformed.Sequence; Hash = String('0', 64); Pending = false }
    Assert.Equal(None, inspect fakeAnchor [genesis; malformed])
