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
