module MeasurementHost.FileBarrierLedgerTests

open System.Reflection
open Xunit

// GH-164 AC-9: the file ledger has an explicit entry point before it is wired to the runner.
[<Fact>]
let ``file barrier ledger exposes its implementation`` () =
    let ledger = Assembly.Load("MeasurementHost").GetType("MeasurementHost.FileBarrierLedger")
    Assert.True(not (isNull ledger), "file barrier ledger is missing")

open System
open System.IO
open MeasurementHost.CleanupBarrier
open MeasurementHost.FormalAttempt
open MeasurementHost.FileBarrierLedger

type InMemoryBarrierAnchorDouble(initial: Anchor) =
    let mutable state = initial
    let mutable owner = None
    let mutable prepared: Operation option = None
    let mutable usedIds = Set.empty
    member _.State = state
    member _.ForceState(value: Anchor) = state <- value
    member val Fault = "" with get, set
    interface IBarrierAnchor with
        member _.Read() = Some { Head = state; Owner = owner; HasOperations = owner.IsSome }
        member this.Prepare(operation) =
            if this.Fault = "offline" || state <> operation.Expected || state.Pending || prepared.IsSome || (owner.IsSome && owner <> Some operation.Generation) ||
               operation.Generation = Guid.Empty || operation.Id = Guid.Empty || usedIds.Contains operation.Id ||
               state.Sequence = Int64.MaxValue || operation.Record.Sequence <> state.Sequence + 1L || operation.Record.PreviousHash <> state.Hash then false
            else
                owner <- Some operation.Generation
                usedIds <- usedIds.Add operation.Id
                prepared <- Some operation
                state <- { state with Pending = true }
                this.Fault <> "prepare"
        member this.Confirm(operation) =
            if this.Fault = "reject" || state <> { operation.Expected with Pending = true } || prepared <> Some operation then false
            else
                if this.Fault = "before" then failwith "stopped before confirmation"
                state <- { state with Sequence = operation.Record.Sequence; Hash = recordHash operation.Record; Pending = false }
                prepared <- None
                if this.Fault = "after" then failwith "stopped after confirmation"
                this.Fault <> "lost"

// GH-164 AC-9: confirmation must be bound to the exact prepared transition.
[<Fact>]
let ``anchor refuses confirmation of an unprepared record`` () =
    let initial = { InitialSequence = 0L; InitialHash = String.replicate 64 "a"; Sequence = 0L; Hash = String.replicate 64 "a"; Pending = false }
    let anchor = InMemoryBarrierAnchorDouble(initial) :> IBarrierAnchor
    let first = { Sequence = 1L; PreviousHash = initial.Hash; Event = Resolved("first", NotStarted) }
    let other = { first with Event = Resolved("other", NotStarted) }
    let operation = { Generation = Guid.NewGuid(); Id = Guid.NewGuid(); Expected = initial; Record = first }
    Assert.True(anchor.Prepare(operation))
    Assert.False(anchor.Confirm({ operation with Record = other }))
    Assert.False(anchor.Confirm({ operation with Id = Guid.NewGuid() }))
    Assert.False(anchor.Confirm({ operation with Generation = Guid.NewGuid() }))
    Assert.False(anchor.Confirm({ operation with Expected = { initial with Hash = String.replicate 64 "b" } }))
    Assert.True(anchor.Confirm(operation))

// GH-164 AC-9: preparation binds the next record to the current head and a fresh operation ID.
[<Fact>]
let ``anchor refuses malformed preparation`` () =
    let initial = { InitialSequence = 0L; InitialHash = String.replicate 64 "a"; Sequence = 0L; Hash = String.replicate 64 "a"; Pending = false }
    let anchor = InMemoryBarrierAnchorDouble(initial) :> IBarrierAnchor
    let record = { Sequence = 1L; PreviousHash = String.replicate 64 "f"; Event = Resolved("first", NotStarted) }
    let operation = { Generation = Guid.NewGuid(); Id = Guid.NewGuid(); Expected = initial; Record = record }
    Assert.False(anchor.Prepare(operation))
    let correct = { operation with Record = { record with PreviousHash = initial.Hash } }
    Assert.True(anchor.Prepare(correct))
    Assert.True(anchor.Confirm(correct))
    let head = (anchor.Read() |> Option.get).Head
    let reused = { correct with Expected = head; Record = { record with Sequence = 2L; PreviousHash = head.Hash } }
    Assert.False(anchor.Prepare(reused))

// GH-164 AC-9: a changed current head prevents confirmation even for the prepared operation.
[<Fact>]
let ``anchor refuses confirmation after the head changes`` () =
    let initial = { InitialSequence = 0L; InitialHash = String.replicate 64 "a"; Sequence = 0L; Hash = String.replicate 64 "a"; Pending = false }
    let double = InMemoryBarrierAnchorDouble(initial)
    let anchor = double :> IBarrierAnchor
    let record = { Sequence = 1L; PreviousHash = initial.Hash; Event = Resolved("first", NotStarted) }
    let operation = { Generation = Guid.NewGuid(); Id = Guid.NewGuid(); Expected = initial; Record = record }
    Assert.True(anchor.Prepare(operation))
    double.ForceState({ initial with Pending = true; Hash = String.replicate 64 "b" })
    Assert.False(anchor.Confirm(operation))

let private sample = { Token = "token"; PlanId = "plan"; RunId = "run"; Series = "cold"; Attempt = 0; Group = "group"; Isolation = "job" }
let private fixture (test: string -> InMemoryBarrierAnchorDouble -> IBarrierLedger -> unit) =
    let dir = Path.Combine(Path.GetTempPath(), "gh164-barrier-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(dir) |> ignore
    try
        let genesis = { Sequence = 0L; PreviousHash = ""; Event = Genesis(Barrier, "host", "install") }
        File.WriteAllBytes(Path.Combine(dir, "00000000000000000000.record"), bytes genesis)
        let hash = recordHash genesis
        let anchor = InMemoryBarrierAnchorDouble({ InitialSequence = 0L; InitialHash = hash; Sequence = 0L; Hash = hash; Pending = false })
        let publish directory name (data: byte array) = File.WriteAllBytes(Path.Combine(directory, name), data); Durable
        let ledger = Store(dir, anchor, publish) :> IBarrierLedger
        test dir anchor ledger
    finally Directory.Delete(dir, true)

// Remaining list item 10: the attempt numbers with an active record are read per plan, run and series.
[<Fact>]
let ``active attempts are read per plan, run and series`` () =
    fixture (fun _ _ ledger ->
        let store = ledger :?> Store
        Assert.Equal(Some Set.empty, store.ActiveAttempts("plan", "run", "cold"))
        let records: Active list =
            [ { sample with Token = "a" }; { sample with Token = "b"; Attempt = 2 }; { sample with Token = "c"; Series = "warm"; Attempt = 1 }
              { sample with Token = "d"; RunId = "other"; Attempt = 3 }; { sample with Token = "e"; PlanId = "other"; Attempt = 4 } ]
        for record in records do Assert.Equal(Durable, ledger.Publish(Active record))
        Assert.Equal(Some(set [ 0; 2 ]), store.ActiveAttempts("plan", "run", "cold"))
        Assert.Equal(Some(set [ 1 ]), store.ActiveAttempts("plan", "run", "warm")))

// GH-164 AC-9: missing files, rollback and duplicate sequence names never resolve the barrier.
[<Fact>]
let ``file ledger detects deletion rollback and duplicate records`` () =
    fixture (fun dir _ ledger ->
        Assert.Equal(Some StructurallyResolved, ledger.Inspect())
        Assert.Equal(Durable, ledger.Publish(Active sample))
        Assert.Equal(Some (Incomplete (Set.singleton sample.Token)), ledger.Inspect())
        let active = Path.Combine(dir, "00000000000000000001.record")
        let snapshot = File.ReadAllBytes(active)
        File.Delete(active)
        Assert.Equal(None, ledger.Inspect())
        File.WriteAllBytes(active, snapshot)
        let renamed = Path.Combine(dir, "renamed.record")
        File.Move(active, renamed)
        Assert.Equal(None, ledger.Inspect())
        File.Move(renamed, active)
        File.Copy(active, Path.Combine(dir, "duplicate.record"))
        Assert.Equal(None, ledger.Inspect())
        File.Delete(Path.Combine(dir, "duplicate.record"))
        Assert.Equal(Durable, ledger.Publish(Resolved(sample.Token, IsolationEnded)))
        Assert.Equal(Some StructurallyResolved, ledger.Inspect())
        File.Delete(Path.Combine(dir, "00000000000000000002.record"))
        Assert.Equal(None, ledger.Inspect()))

// GH-164 AC-9: uncertain publication remains pending even when reopened.
[<Fact>]
let ``uncertain publication cannot resolve after reopening`` () =
    fixture (fun dir anchor _ ->
        let publish directory (name: string) (data: byte array) =
            if name.StartsWith(".barrier-generation-") then File.WriteAllBytes(Path.Combine(directory, name), data); Durable
            else Uncertain
        let uncertain = Store(dir, anchor, publish) :> IBarrierLedger
        Assert.Equal(Uncertain, uncertain.Publish(Active sample))
        Assert.Equal(None, uncertain.Inspect())
        let reopened = Store(dir, anchor, fun _ _ _ -> Durable) :> IBarrierLedger
        Assert.Equal(None, reopened.Inspect())
        Assert.Equal(Failed, reopened.Publish(Resolved(sample.Token, IsolationEnded))))

[<Fact>]
let ``uncertain resolution remains blocked after reopening`` () =
    fixture (fun dir anchor _ ->
        let mutable fail = false
        let publish directory name (data: byte array) =
            if fail then Uncertain
            else File.WriteAllBytes(Path.Combine(directory, name), data); Durable
        let ledger = Store(dir, anchor, publish) :> IBarrierLedger
        Assert.Equal(Durable, ledger.Publish(Active sample))
        fail <- true
        Assert.Equal(Uncertain, ledger.Publish(Resolved(sample.Token, IsolationEnded)))
        let reopened = Store(dir, anchor, fun _ _ _ -> Durable) :> IBarrierLedger
        Assert.Equal(None, reopened.Inspect()))

// GH-164 AC-9: a completed transition from a previous process is unresolved after restart.
[<Fact>]
let ``confirmed resolution remains fenced across two process restarts`` () =
    fixture (fun dir anchor ledger ->
        Assert.Equal(Durable, ledger.Publish(Active sample))
        Assert.Equal(Durable, ledger.Publish(Resolved(sample.Token, IsolationEnded)))
        let publish _ _ _ = Durable
        let firstRestart = Store(dir, anchor, publish) :> IBarrierLedger
        Assert.Equal(None, firstRestart.Inspect())
        for marker in Directory.GetFiles(dir, ".barrier-generation-*") do File.Delete(marker)
        let secondRestart = Store(dir, anchor, publish) :> IBarrierLedger
        Assert.Equal(None, secondRestart.Inspect()))

// GH-164 AC-9: interruption at either side of confirmation and a lost response stay fenced.
[<Fact>]
let ``confirmation interruption and lost response stay fenced`` () =
    for fault in [ "before"; "after"; "lost" ] do
        fixture (fun dir anchor ledger ->
            Assert.Equal(Durable, ledger.Publish(Active sample))
            anchor.Fault <- fault
            Assert.Equal(Uncertain, ledger.Publish(Resolved(sample.Token, IsolationEnded)))
            for _ in 1 .. 2 do
                let restarted = Store(dir, anchor, fun _ _ _ -> Durable) :> IBarrierLedger
                Assert.True(restarted.Inspect().IsNone, fault))

// GH-164 AC-9: each invalid file chain or publication is refused through the file ledger.
[<Fact>]
let ``file ledger rejects invalid transitions and chain heads`` () =
    fixture (fun _ _ ledger ->
        Assert.Equal(Failed, ledger.Publish(Resolved(sample.Token, NotStarted)))
        Assert.Equal(Durable, ledger.Publish(Active sample))
        Assert.Equal(Failed, ledger.Publish(Active sample)))
    let inspectChain (build: string -> Record list) headSequence headOverride =
        fixture (fun dir initial _ ->
            let genesisHash = initial.State.Hash
            let records = build genesisHash
            for record in records do
                File.WriteAllBytes(Path.Combine(dir, sprintf "%020d.record" record.Sequence), bytes record)
            let headHash = if headOverride then String.replicate 64 "f" else recordHash (List.last records)
            let state = { initial.State with Sequence = headSequence; Hash = headHash }
            let ledger = Store(dir, InMemoryBarrierAnchorDouble(state), fun _ _ _ -> Durable) :> IBarrierLedger
            Assert.Equal(None, ledger.Inspect()))
    let first previous = { Sequence = 1L; PreviousHash = previous; Event = Active sample }
    inspectChain (fun _ -> [ first (String.replicate 64 "e") ]) 1L false
    inspectChain (fun previous -> [ { first previous with Sequence = 2L } ]) 2L false
    inspectChain (fun previous -> [ first previous ]) 1L true
    inspectChain (fun previous ->
        let a = first previous
        [ a; { Sequence = 2L; PreviousHash = recordHash a; Event = Active sample } ]) 2L false
    inspectChain (fun previous ->
        let a = { Sequence = 1L; PreviousHash = previous; Event = Resolved(sample.Token, NotStarted) }
        [ a; { Sequence = 2L; PreviousHash = recordHash a; Event = Active sample } ]) 2L false

// GH-164 AC-9: a destination created after inspection is not replaced by the real publisher.
[<Fact>]
let ``destination collision preserves original and fences the ledger`` () =
    fixture (fun dir anchor _ ->
        let original = [| 11uy; 22uy; 33uy |]
        let mutable destination = ""
        let mutable publication = Failed
        let collision directory (name: string) (data: byte array) =
            if name.StartsWith(".barrier-generation-") then
                File.WriteAllBytes(Path.Combine(directory, name), data)
                Durable
            else
                destination <- Path.Combine(directory, name)
                File.WriteAllBytes(destination, original)
                publication <- MeasurementHost.FilePublication.Publish directory name data
                publication
        let ledger = Store(dir, anchor, collision) :> IBarrierLedger
        Assert.Equal(Uncertain, ledger.Publish(Active sample))
        Assert.Equal(Uncertain, publication)
        Assert.Equal<byte>(original, File.ReadAllBytes(destination))
        Assert.Equal(None, ledger.Inspect()))

// GH-164 AC-9: refused preparation and confirmation do not produce durable success.
[<Fact>]
let ``anchor preparation and confirmation refusal stop publication`` () =
    for fault in [ "prepare"; "reject" ] do
        fixture (fun dir anchor ledger ->
            anchor.Fault <- fault
            Assert.Equal(Uncertain, ledger.Publish(Active sample))
            Assert.Equal(None, ledger.Inspect())
            let destination = Path.Combine(dir, "00000000000000000001.record")
            Assert.Equal((fault = "reject"), File.Exists(destination))
            for _ in 1 .. 2 do
                let restarted = Store(dir, anchor, fun _ _ _ -> Durable) :> IBarrierLedger
                Assert.Equal(None, restarted.Inspect()))

// GH-164 AC-9: an unavailable anchor cannot erase the caller's uncertain attempt on restart.
[<Fact>]
let ``offline preparation is fenced across restarts`` () =
    fixture (fun dir anchor ledger ->
        anchor.Fault <- "offline"
        Assert.Equal(Uncertain, ledger.Publish(Active sample))
        for _ in 1 .. 2 do
            let restarted = Store(dir, anchor, fun _ _ _ -> Durable) :> IBarrierLedger
            Assert.Equal(None, restarted.Inspect()))

// GH-164 AC-9: real publication and the default anchor remain fail closed.
[<Fact>]
let ``file publication and refusing anchor remain fail closed`` () =
    fixture (fun dir anchor _ ->
        let ledger = create dir anchor
        let result = ledger.Publish(Active sample)
        Assert.True(result = Durable || result = Uncertain)
        if result = Durable then
            Assert.Equal(Some (Incomplete (Set.singleton sample.Token)), ledger.Inspect())
            let path = Path.Combine(dir, "00000000000000000001.record")
            let original = File.ReadAllBytes(path)
            Assert.NotEqual(Durable, ledger.Publish(Active sample))
            Assert.Equal<byte>(original, File.ReadAllBytes(path))
        else Assert.Equal(None, ledger.Inspect())
        let refused = create dir (RefusingAnchor())
        Assert.Equal(None, refused.Inspect())
        Assert.Equal(Failed, refused.Publish(Active sample)))

// Remaining list item 11: the closing file of a barrier generation names the head it closed at.
// It also names the generation, so a closing file copied to another generation's name does not close that generation.
let private closingText (generation: string) (sequence: int64) (hash: string) = sprintf "gh164-generation-closed-v1 barrier %s %d %s\n" generation sequence hash

// Remaining list item 11: a generation that closed normally does not fence a later generation, which reads the chain and
// continues it. The later process is a new store over an anchor that keeps no owner across processes, as HostChains does.
// An open generation, a damaged closing file or a closing file without its marker still refuses.
[<Fact>]
let ``a closed barrier generation lets a later generation continue the chain`` () =
    fixture (fun dir anchor ledger ->
        let store = ledger :?> Store
        let publish directory name (data: byte array) = File.WriteAllBytes(Path.Combine(directory, name), data); Durable
        Assert.Equal(Durable, ledger.Publish(Active sample))
        Assert.Equal(Durable, ledger.Publish(Resolved(sample.Token, IsolationEnded)))
        let later (state: Anchor) = Store(dir, InMemoryBarrierAnchorDouble(state), publish) :> IBarrierLedger
        Assert.True((later anchor.State).Inspect().IsNone, "an open generation was accepted")
        Assert.True(store.Close(), "the generation did not close")
        let marker = Directory.GetFiles(dir, ".barrier-generation-*") |> Array.filter (fun path -> not (path.EndsWith ".closed")) |> Array.exactlyOne
        let closed = marker + ".closed"
        let closingText = closingText (Path.GetFileName(marker).Substring(".barrier-generation-".Length))
        Assert.Equal(closingText 2L anchor.State.Hash, File.ReadAllText closed)
        Assert.Equal(Some StructurallyResolved, (later anchor.State).Inspect())
        // A closed generation reads and writes nothing more, and closes once.
        Assert.Equal(None, ledger.Inspect())
        Assert.Equal(Failed, ledger.Publish(Active sample))
        Assert.False(store.Close(), "a closed generation closed again")
        // It stays closed without its closing file.
        let original = File.ReadAllBytes closed
        File.Delete closed
        Assert.Equal(None, ledger.Inspect())
        File.WriteAllBytes(closed, original)
        // Damaged closing files and markers refuse.
        for damage, text in [ "sequence", closingText 1L anchor.State.Hash; "hash", closingText 2L (String.replicate 64 "e"); "unknown record", closingText 3L anchor.State.Hash
                              "format", (closingText 2L anchor.State.Hash).TrimEnd('\n'); "kind", (closingText 2L anchor.State.Hash).Replace("barrier", "registry")
                              "version", (closingText 2L anchor.State.Hash).Replace("-v1", "-v2") ] do
            File.WriteAllText(closed, text)
            Assert.True((later anchor.State).Inspect().IsNone, sprintf "a closing file with a changed %s was accepted" damage)
        File.WriteAllText(closed, (closingText 2L anchor.State.Hash).Replace(Path.GetFileName(marker).Substring(".barrier-generation-".Length), Guid.NewGuid().ToString("N")))
        Assert.True((later anchor.State).Inspect().IsNone, "a closing file naming another generation was accepted")
        File.WriteAllBytes(closed, original)
        File.Delete closed
        Assert.True((later anchor.State).Inspect().IsNone, "a marker without its closing file was accepted")
        File.WriteAllBytes(closed, original)
        File.Delete marker
        Assert.True((later anchor.State).Inspect().IsNone, "a closing file without its marker was accepted")
        File.WriteAllBytes(marker, [| 1uy |])
        File.WriteAllBytes(marker, [| 2uy |])
        Assert.True((later anchor.State).Inspect().IsNone, "a changed marker of a closed generation was accepted")
        File.WriteAllBytes(marker, [| 1uy |])
        // A marker name that is not the canonical lowercase form is not a generation marker, even with a closing file that
        // names the same form.
        let upperGeneration = Path.GetFileName(marker).Substring(".barrier-generation-".Length).ToUpperInvariant()
        let upper = Path.Combine(dir, ".barrier-generation-" + upperGeneration)
        File.Move(marker, upper)
        File.Delete closed
        File.WriteAllText(upper + ".closed", sprintf "gh164-generation-closed-v1 barrier %s 2 %s\n" upperGeneration anchor.State.Hash)
        Assert.True((later anchor.State).Inspect().IsNone, "a marker with a noncanonical name was accepted")
        File.Move(upper, marker)
        File.Delete(upper + ".closed")
        File.WriteAllBytes(closed, original)
        Assert.Equal(Some StructurallyResolved, (later anchor.State).Inspect())
        // The later generation continues the chain and closes in turn; both closed generations are accepted after it.
        let second = InMemoryBarrierAnchorDouble(anchor.State)
        let next = Store(dir, second, publish)
        Assert.Equal(Durable, (next :> IBarrierLedger).Publish(Active { sample with Token = "second" }))
        Assert.Equal(Durable, (next :> IBarrierLedger).Publish(Resolved("second", NotStarted)))
        Assert.True((later second.State).Inspect().IsNone, "the open second generation was accepted")
        Assert.True(next.Close(), "the second generation did not close")
        Assert.Equal(2, Directory.GetFiles(dir, ".barrier-generation-*.closed").Length)
        Assert.Equal(Some StructurallyResolved, (later second.State).Inspect())
        // The first generation's closing file copied over the second's does not close the second, although the head it names
        // is in the chain.
        let secondClosed = Directory.GetFiles(dir, ".barrier-generation-*.closed") |> Array.filter (fun path -> path <> closed) |> Array.exactlyOne
        let secondOriginal = File.ReadAllBytes secondClosed
        File.Copy(closed, secondClosed, true)
        Assert.True((later second.State).Inspect().IsNone, "a closing file copied from another generation was accepted")
        File.WriteAllBytes(secondClosed, secondOriginal)
        Assert.Equal(Some StructurallyResolved, (later second.State).Inspect()))

// Remaining list item 11: a generation closes only when nothing it did is uncertain and the anchor still holds the head it
// last confirmed; otherwise the generation stays open and later generations stay fenced. A store that wrote nothing has no
// marker, so closing it writes nothing.
[<Fact>]
let ``a barrier generation closes only after confirmed writes`` () =
    fixture (fun dir anchor ledger ->
        let store = ledger :?> Store
        Assert.True(store.Close(), "a store that wrote nothing did not close")
        Assert.Empty(Directory.GetFiles(dir, ".barrier-generation-*"))
        Assert.Equal(Failed, ledger.Publish(Active sample)))
    // An uncertain marker may exist although the store marked nothing.
    fixture (fun dir anchor _ ->
        let publish directory (name: string) (data: byte array) =
            File.WriteAllBytes(Path.Combine(directory, name), data)
            if name.StartsWith ".barrier-generation-" then Uncertain else Durable
        let uncertain = Store(dir, anchor, publish)
        Assert.Equal(Uncertain, (uncertain :> IBarrierLedger).Publish(Active sample))
        Assert.False(uncertain.Close(), "a generation with an uncertain marker closed")
        Assert.Empty(Directory.GetFiles(dir, "*.closed")))
    fixture (fun dir anchor _ ->
        let publish directory (name: string) (data: byte array) =
            File.WriteAllBytes(Path.Combine(directory, name), data)
            if name.EndsWith ".record" && name <> "00000000000000000000.record" then Uncertain else Durable
        let uncertain = Store(dir, anchor, publish)
        Assert.Equal(Uncertain, (uncertain :> IBarrierLedger).Publish(Active sample))
        Assert.False(uncertain.Close(), "a generation with an uncertain write closed")
        Assert.Empty(Directory.GetFiles(dir, "*.closed")))
    fixture (fun dir anchor ledger ->
        let store = ledger :?> Store
        Assert.Equal(Durable, ledger.Publish(Active sample))
        let head = anchor.State
        anchor.ForceState({ head with Hash = String.replicate 64 "b" })
        Assert.False(store.Close(), "a generation closed while the anchor held another head")
        anchor.ForceState(head)
        Assert.False(store.Close(), "a generation closed after a refused close")
        Assert.Empty(Directory.GetFiles(dir, "*.closed")))
    for result in [ Uncertain; Failed ] do
        fixture (fun dir anchor _ ->
            // A failed publication writes nothing; an uncertain one may have written the file.
            let publish directory (name: string) (data: byte array) =
                if not (name.EndsWith ".closed" && result = Failed) then File.WriteAllBytes(Path.Combine(directory, name), data)
                if name.EndsWith ".closed" then result else Durable
            let store = Store(dir, anchor, publish)
            Assert.Equal(Durable, (store :> IBarrierLedger).Publish(Active sample))
            Assert.False(store.Close(), sprintf "a %A closing publication closed the generation" result)
            Assert.Equal(None, (store :> IBarrierLedger).Inspect())
            Assert.Equal(Failed, (store :> IBarrierLedger).Publish(Resolved(sample.Token, IsolationEnded))))

// Remaining list item 11 review: closing files and markers are read up to 16 KiB from one open stream, so a larger file is
// refused without reading it all, also when it grows after the size was seen.
[<Fact>]
let ``closing files and markers are read up to 16 KiB`` () =
    let path = Path.Combine(Path.GetTempPath(), "morph-read-small-" + Guid.NewGuid().ToString("N"))
    try
        File.WriteAllBytes(path, Array.create 16384 1uy)
        Assert.Equal(16384, (readSmall path).Length)
        File.WriteAllBytes(path, Array.create 16385 1uy)
        Assert.Throws<exn>(fun () -> readSmall path |> ignore) |> ignore
        File.WriteAllBytes(path, [||])
        Assert.Empty(readSmall path)
    finally File.Delete path
