module MeasurementHost.FormalAttemptTests

open System
open System.IO
open System.Text
open Xunit
open MeasurementHost.CleanupBarrier
open MeasurementHost.CollectionAdapter
open MeasurementHost.FormalAttempt

// Shared event log: marker, barrier publications and launches in the order they happened.
type Log() =
    member val Entries = ResizeArray<string>()
    member this.Add(entry: string) = this.Entries.Add entry
    member this.List = List.ofSeq this.Entries

// In-memory host barrier. Records are chained with CleanupBarrier.recordHash and checked with CleanupBarrier.inspect.
// Faults are injected by publish call number (from 1). Failed appends nothing. Uncertain appends the record and leaves
// the anchor pending, as an anchor advance whose result is unknown would. Throw does the same and then throws, so a
// publisher that fails after writing still leaves the barrier unresolved.
type MemoryLedger(log: Log, faults: Map<int, string>) =
    let genesis = { Sequence = 0L; PreviousHash = ""; Event = Genesis(Barrier, "host", "install") }
    let records = ResizeArray [ genesis ]
    let initial = recordHash genesis
    let mutable anchor = { InitialSequence = 0L; InitialHash = initial; Sequence = 0L; Hash = initial; Pending = false }
    let mutable calls = 0
    let append event pending =
        let record = { Sequence = int64 records.Count; PreviousHash = recordHash records[records.Count - 1]; Event = event }
        records.Add record
        anchor <- { anchor with Sequence = record.Sequence; Hash = recordHash record; Pending = pending }
    member _.Records = List.ofSeq records
    member _.Calls = calls
    interface IBarrierLedger with
        member _.Inspect() = inspect (Some anchor) (List.ofSeq records)
        member _.Publish event =
            calls <- calls + 1
            let name = match event with Active a -> "active:" + a.Group | Resolved(_, r) -> sprintf "resolved:%A" r | Genesis _ -> "genesis"
            match faults.TryFind calls with
            | Some "failed" -> log.Add("failed " + name); Failed
            | Some "uncertain" -> append event true; log.Add("uncertain " + name); Uncertain
            | Some "throw" -> append event true; failwith "ledger unavailable"
            | _ -> append event false; log.Add name; Durable

type MemoryStore(log: Log, result: string) =
    member val Markers = ResizeArray<string * int * byte array>()
    interface IAttemptStore with
        member this.PublishMarker(cache, attempt, bytes) =
            if result = "throw" then failwith "store unavailable"
            this.Markers.Add((cache, attempt, bytes))
            log.Add(sprintf "marker:%s:%d" cache attempt)
            match result with "failed" -> Failed | "uncertain" -> Uncertain | _ -> Durable

type Child(stdout: byte array, exit: int, cleanup: ScopeCleanup, released: unit -> unit) =
    let out = new MemoryStream(stdout)
    let err = new MemoryStream(Array.empty<byte>)
    interface IChild with
        member _.Stdout = out :> Stream
        member _.Stderr = err :> Stream
        member _.WaitForExit _ = true
        member _.ExitCode = exit
        member _.TerminateScope() = cleanup
        member _.ReleaseScope() = released ()

let output (group: string) = Encoding.UTF8.GetBytes("{\"group\":\"" + group + "\"}\n")

type Boundary(log: Log, method: Method, behaviour: Map<string, string>) =
    member val JobHandle = RunnerOnlyKillOnClose with get, set
    // Groups whose scope handle was released, in order.
    member val Released = ResizeArray<string>()
    // Runs after each launch, before the child is returned.
    member val AfterLaunch: string -> unit = ignore with get, set
    interface IIsolationBoundary with
        member _.Method = method
        member this.JobHandle = this.JobHandle
        member this.Launch spec =
            let group = List.item 4 spec.Arguments
            log.Add("launch:" + group)
            this.AfterLaunch group
            let release () = this.Released.Add group
            match behaviour.TryFind group |> Option.defaultValue "ok" with
            | "spawn-error" -> NotStarted SpawnError
            | "lost" -> IsolationLost
            | "unverified" -> Started(Child(output group, 0, Unverified, release))
            | "exit-failed" -> Started(Child(output group, 3, Confirmed, release))
            | "release-fails" -> Started(Child(output group, 0, Confirmed, fun () -> release (); failwith "handle close failed"))
            | _ -> Started(Child(output group, 0, Confirmed, release))

let plan = String('a', 64)
let groups = ["pass-on"; "manual-optimized"; "pass-off"]
// Attempt 1 uses the second permutation of the plan's groups.
let order = ["pass-on"; "pass-off"; "manual-optimized"]
let rooted name = Path.Combine(Path.GetTempPath(), name)
let collection = {
    Node = rooted "node"; Collector = rooted "collector.mjs"; Browser = rooted "browser"; Playwright = rooted "index.mjs"
    Workload = "wrappers"; Warmup = 3; WorkingDirectory = Path.GetTempPath(); TimeoutMs = 2000 }
let request = { PlanId = plan; RunId = "formal-1"; Cache = "cold"; Attempt = 1; Groups = groups; Collection = collection }
let lookup (key: string) = if key = "PATH" then "/bin" else null
let started = DateTimeOffset(2026, 12, 19, 1, 2, 3, 456, TimeSpan.Zero)
let counter () =
    let mutable n = 0
    fun () -> n <- n + 1; sprintf "token-%d" n
let private attemptWith tokens (ledger: IBarrierLedger) (store: IAttemptStore) (boundary: IIsolationBoundary) candidate =
    runWith 5000 ledger store boundary lookup (fun () -> started) tokens candidate
let private attempt ledger store boundary candidate = attemptWith (counter ()) ledger store boundary candidate
let setup method faults behaviour =
    let log = Log()
    log, MemoryLedger(log, faults), MemoryStore(log, "durable"), Boundary(log, method, behaviour)
let summary (outcomes: Outcome list) = outcomes |> List.map (fun o -> o.Group, o.Status, o.TreeCleanup)
let private ran = function Ok run -> run | Error e -> failwithf "attempt refused: %A" e
let launches (log: Log) = log.List |> List.filter (fun e -> e.StartsWith "launch:")
let resolutions (ledger: MemoryLedger) = ledger.Records |> List.choose (fun r -> match r.Event with Resolved(t, e) -> Some(t, e) | _ -> None)
let inspected (ledger: MemoryLedger) = (ledger :> IBarrierLedger).Inspect()

// GH-164 AC-9: the start marker, then each group's active record, launch and resolved record, in permutation order.
[<Fact>]
let ``formal attempt publishes the marker and barrier records around every launch`` () =
    let log, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
    let run = attempt ledger store boundary request |> ran
    Assert.Equal(None, run.Stop)
    Assert.Equal<(string * string * string) list>(order |> List.map (fun g -> g, "ok", "confirmed"), summary run.Outcomes)
    for o in run.Outcomes do Assert.True((o.Stdout = Some(output o.Group)))
    Assert.Equal<string list>(
        [ "marker:cold:1"
          for g in order do
            "active:" + g
            "launch:" + g
            "resolved:IsolationEnded" ], log.List)
    let actives = ledger.Records |> List.choose (fun r -> match r.Event with Active a -> Some a | _ -> None)
    let expected : Active list =
        order |> List.mapi (fun i g -> { Token = sprintf "token-%d" (i + 1); PlanId = plan; RunId = "formal-1"; Series = "cold"; Attempt = 1; Group = g; Isolation = "windows-job" })
    Assert.Equal<Active list>(expected, actives)
    Assert.Equal<(string * Resolution) list>([ "token-1", IsolationEnded; "token-2", IsolationEnded; "token-3", IsolationEnded ], resolutions ledger)
    Assert.Equal(Some StructurallyResolved, inspected ledger)
    let cache, number, bytes = store.Markers[0]
    Assert.Equal(("cold", 1), (cache, number))
    Assert.Equal("{\"schema\":\"gh164-formal-attempt-start-v1\",\"planId\":\"" + plan + "\",\"runId\":\"formal-1\",\"cache\":\"cold\",\"attempt\":1,\"startedUtc\":\"2026-12-19T01:02:03.456Z\"}\n", Encoding.UTF8.GetString bytes)
    // The marker time is written in UTC whatever offset the clock reports.
    let local = DateTimeOffset(2026, 12, 19, 10, 2, 3, 456, TimeSpan.FromHours 9.)
    Assert.True((bytes = markerBytes request local))

// GH-164 AC-9: an unresolved or unverifiable host barrier refuses the attempt before the marker and any child.
[<Fact>]
let ``formal attempt refuses to start while the host barrier is not resolved`` () =
    let prior : Active = { Token = "prior"; PlanId = plan; RunId = "formal-0"; Series = "warm"; Attempt = 0; Group = "pass-on"; Isolation = "windows-job" }
    let unresolved = MemoryLedger(Log(), Map.empty)
    Assert.Equal(Durable, (unresolved :> IBarrierLedger).Publish(Active prior))
    let pending = MemoryLedger(Log(), Map.ofList [ 1, "uncertain" ])
    Assert.Equal(Uncertain, (pending :> IBarrierLedger).Publish(Active prior))
    let failing = { new IBarrierLedger with
                        member _.Inspect() = failwith "anchor unavailable"
                        member _.Publish _ = Durable }
    for ledger in [ unresolved :> IBarrierLedger; pending; failing; defaultLedger () ] do
        let log = Log()
        let store = MemoryStore(log, "durable")
        Assert.Equal(Error BarrierUnresolved, attempt ledger store (Boundary(log, WindowsJob, Map.empty)) request)
        Assert.Empty(log.Entries)
        Assert.Empty(store.Markers)

// GH-164 AC-9: identities, the collection request and the barrier tokens are all checked before anything is published.
[<Fact>]
let ``formal attempt validates every input before publishing`` () =
    let invalid = [
        { request with PlanId = String('A', 64) }
        { request with PlanId = String('a', 63) }
        { request with RunId = "run-1" }
        { request with RunId = "formal-a/b" }
        { request with RunId = "formal-a\\b" }
        { request with RunId = "formal-x " }
        { request with RunId = "formal-x\000" }
        { request with RunId = "formal-" + string (char 0xD800) }
        { request with RunId = "formal-" + String('x', 122) }
        { request with Cache = "hot" }
        { request with Attempt = -1 }
        { request with Attempt = 10000 }
        { request with Groups = ["pass-on"; "pass-on"; "pass-off"] }
        { request with Groups = ["pass-on"; "pass-off"] }
        // Group names go into the active record, so they must meet the barrier field rules.
        { request with Groups = ["pass-on"; String('g', 257); "pass-off"] }
        { request with Groups = ["pass-on"; "manual" + string (char 0xD800); "pass-off"] }
        { request with Collection = { collection with Node = "node" } }
        { request with Collection = { collection with TimeoutMs = 0 } } ]
    for candidate in invalid do
        let log, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
        Assert.Equal(Error InvalidRequest, attempt ledger store boundary candidate)
        Assert.Empty(log.Entries)
        Assert.Equal(0, ledger.Calls)
    // A run ID of exactly 128 UTF-8 bytes is accepted.
    let _, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
    Assert.True(Result.isOk (attempt ledger store boundary { request with RunId = "formal-" + String('x', 121) }))
    // Each generator but the first returns distinct values, so only the token text check can reject them.
    let distinct (shape: string -> string) = let next = counter () in fun () -> shape (next ())
    let generators = [
        (fun () -> "same")
        distinct (fun t -> " " + t)
        distinct (fun t -> t + "\000")
        distinct (fun t -> t + String('x', 256))
        distinct (fun t -> if t = "token-2" then null else t)
        distinct (fun t -> if t = "token-2" then "" else t)
        (fun () -> failwith "no token") ]
    for tokens in generators do
        let log, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
        Assert.Equal(Error InvalidRequest, attemptWith tokens ledger store boundary request)
        Assert.Empty(log.Entries)

// GH-164 AC-9: environment and isolation method failures are defined results, never exceptions.
[<Fact>]
let ``formal attempt turns environment and isolation method failures into results`` () =
    let throwing = { new IIsolationBoundary with
                         member _.Method = failwith "method unavailable"
                         member _.JobHandle = failwith "handle unavailable"
                         member _.Launch _ = failwith "unexpected launch" }
    let log = Log()
    let ledger = MemoryLedger(log, Map.empty)
    Assert.Equal(Error InvalidRequest, attempt ledger (MemoryStore(log, "durable")) throwing request)
    Assert.Empty(log.Entries)
    let failingLookup (_: string) : string = failwith "environment unavailable"
    let log, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
    Assert.Equal(Error InvalidRequest, runWith 5000 ledger store boundary failingLookup (fun () -> started) (counter ()) request)
    Assert.Empty(log.Entries)
    // A lookup that fails only after the start marker stops the attempt with every group not run.
    let mutable paths = 0
    let lateLookup (key: string) =
        if key = "PATH" then
            paths <- paths + 1
            if paths > 1 then failwith "environment changed"
            "/bin"
        else null
    let log, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
    match runWith 5000 ledger store boundary lateLookup (fun () -> started) (counter ()) request with
    | Ok run ->
        Assert.Equal(Some PreparationFailed, run.Stop)
        Assert.Equal<(string * string * string) list>(order |> List.map (fun g -> g, "not-run", "not-started"), summary run.Outcomes)
    | Error e -> failwithf "attempt refused: %A" e
    Assert.Equal<string list>([ "marker:cold:1" ], log.List)
    Assert.Equal(Some StructurallyResolved, inspected ledger)

// GH-164 AC-9: no barrier record or child before the start marker is durable.
[<Fact>]
let ``formal attempt starts nothing unless the start marker is durable`` () =
    for result in [ "failed"; "uncertain"; "throw" ] do
        let log = Log()
        let ledger = MemoryLedger(log, Map.empty)
        Assert.Equal(Error MarkerUnpublished, attempt ledger (MemoryStore(log, result)) (Boundary(log, WindowsJob, Map.empty)) request)
        Assert.Equal(0, ledger.Calls)
        Assert.Empty(launches log)
    let log = Log()
    Assert.Equal(Error MarkerUnpublished, attempt (MemoryLedger(log, Map.empty)) (defaultStore ()) (Boundary(log, WindowsJob, Map.empty)) request)
    Assert.Empty(launches log)

// GH-164 AC-9: a child is launched only after its active record is durable; otherwise the attempt stops there.
[<Fact>]
let ``formal attempt launches no child whose active record is not durable`` () =
    // Calls: 1 active pass-on, 2 resolved pass-on, 3 active pass-off.
    let log, ledger, store, boundary = setup WindowsJob (Map.ofList [ 3, "failed" ]) Map.empty
    let run = attempt ledger store boundary request |> ran
    Assert.Equal(Some(ActiveUnpublished "pass-off"), run.Stop)
    Assert.Equal<(string * string * string) list>([ "pass-on", "ok", "confirmed"; "pass-off", "not-run", "not-started"; "manual-optimized", "not-run", "not-started" ], summary run.Outcomes)
    Assert.Equal<string list>([ "launch:pass-on" ], launches log)
    Assert.Equal(Some StructurallyResolved, inspected ledger)
    for fault in [ "uncertain"; "throw" ] do
        let log, ledger, store, boundary = setup WindowsJob (Map.ofList [ 1, fault ]) Map.empty
        let run = attempt ledger store boundary request |> ran
        Assert.Equal(Some(ActiveUnpublished "pass-on"), run.Stop)
        Assert.True(run.Outcomes |> List.forall (fun o -> o.Status = "not-run" && o.Stdout.IsNone))
        Assert.Empty(launches log)
        Assert.Equal(None, inspected ledger)
        Assert.Equal(Error BarrierUnresolved, attempt ledger store boundary { request with Attempt = 2 })
    // An active record whose publication is uncertain keeps the barrier closed for the next attempt.
    let log, ledger, store, boundary = setup WindowsJob (Map.ofList [ 1, "uncertain" ]) Map.empty
    attempt ledger store boundary request |> ran |> ignore
    Assert.Equal(None, inspected ledger)
    Assert.Equal(Error BarrierUnresolved, attempt ledger store boundary { request with Attempt = 2 })
    Assert.Equal(1, store.Markers.Count)

// GH-164 AC-9: without confirmed cleanup no resolved record is published and the barrier blocks the next attempt.
[<Fact>]
let ``formal attempt keeps the barrier active after unconfirmed cleanup`` () =
    for method, behaviour, status in [ WindowsJob, "unverified", "ok"; WindowsJob, "lost", "isolation-failed"; ProcessTree, "exit-failed", "exit-failed" ] do
        let log, ledger, store, boundary = setup method Map.empty (Map.ofList [ "pass-on", behaviour ])
        let run = attempt ledger store boundary request |> ran
        Assert.Equal(Some(CleanupUnconfirmed "pass-on"), run.Stop)
        Assert.Equal(("pass-on", status), (run.Outcomes.Head.Group, run.Outcomes.Head.Status))
        Assert.True(run.Outcomes.Tail |> List.forall (fun o -> o.Status = "not-run"))
        Assert.Empty(resolutions ledger)
        Assert.Equal(Some(Incomplete(Set.ofList [ "token-1" ])), inspected ledger)
        Assert.Equal(Error BarrierUnresolved, attempt ledger store boundary { request with Attempt = 2 })
        Assert.Equal<string list>([ "launch:pass-on" ], launches log)
    // A failed exit with a confirmed empty Job is resolved and the attempt continues.
    let log, ledger, store, boundary = setup WindowsJob Map.empty (Map.ofList [ "pass-on", "exit-failed" ])
    let run = attempt ledger store boundary request |> ran
    Assert.Equal(None, run.Stop)
    Assert.Equal(3, (launches log).Length)
    Assert.Equal(Some StructurallyResolved, inspected ledger)

// GH-164 AC-9: a child that was never created is resolved as not started; a started child as isolation ended.
[<Fact>]
let ``formal attempt records how each active record was resolved`` () =
    let log, ledger, store, boundary = setup ProcessTree Map.empty (Map.ofList [ "pass-on", "spawn-error" ])
    let run = attempt ledger store boundary request |> ran
    Assert.Equal(None, run.Stop)
    Assert.Equal<(string * string * string) list>([ "pass-on", "spawn-error", "not-started"; "pass-off", "ok", "confirmed"; "manual-optimized", "ok", "confirmed" ], summary run.Outcomes)
    Assert.Equal<(string * Resolution) list>([ "token-1", Resolution.NotStarted; "token-2", IsolationEnded; "token-3", IsolationEnded ], resolutions ledger)
    let isolation = ledger.Records |> List.choose (fun r -> match r.Event with Active a -> Some a.Isolation | _ -> None)
    Assert.Equal<string list>([ "process-tree"; "process-tree"; "process-tree" ], isolation)
    Assert.Equal(Some StructurallyResolved, inspected ledger)

// GH-164 AC-9: a resolved record that is not durable stops the attempt and leaves the barrier closed.
[<Fact>]
let ``formal attempt stops when a resolved record is not durable`` () =
    for fault, state in [ "failed", Some(Incomplete(Set.ofList [ "token-1" ])); "uncertain", None; "throw", None ] do
        let log, ledger, store, boundary = setup WindowsJob (Map.ofList [ 2, fault ]) Map.empty
        let run = attempt ledger store boundary request |> ran
        Assert.Equal(Some(ResolvedUnpublished "pass-on"), run.Stop)
        Assert.Equal<(string * string * string) list>([ "pass-on", "ok", "confirmed"; "pass-off", "not-run", "not-started"; "manual-optimized", "not-run", "not-started" ], summary run.Outcomes)
        Assert.Equal<string list>([ "launch:pass-on" ], launches log)
        Assert.Equal(state, inspected ledger)
        Assert.Equal(Error BarrierUnresolved, attempt ledger store boundary { request with Attempt = 2 })

// GH-164 AC-9: the default ledger and store refuse, so no formal attempt can start.
[<Fact>]
let ``default formal attempt wiring refuses to start`` () =
    Assert.Equal(None, (defaultLedger ()).Inspect())
    Assert.Equal(Failed, (defaultLedger ()).Publish(Resolved("token", Resolution.NotStarted)))
    Assert.Equal(Failed, (defaultStore ()).PublishMarker("cold", 0, [| 10uy |]))
    // On Windows the default boundary is a Windows Job without the handle contract, so it is refused first.
    let expected = if OperatingSystem.IsWindows() then JobHandleUnsupported else BarrierUnresolved
    Assert.Equal(Error expected, FormalAttempt.run (defaultLedger ()) (defaultStore ()) (defaultBoundary ()) lookup request)

// GH-164 AC-9: the runner releases the scope handle of every child it started, and only of those.
[<Fact>]
let ``formal attempt releases the scope handle of every started child`` () =
    let _, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
    attempt ledger store boundary request |> ran |> ignore
    Assert.Equal<string list>(order, List.ofSeq boundary.Released)
    let _, ledger, store, boundary = setup ProcessTree Map.empty (Map.ofList [ "pass-on", "spawn-error" ])
    attempt ledger store boundary request |> ran |> ignore
    Assert.Equal<string list>([ "pass-off"; "manual-optimized" ], List.ofSeq boundary.Released)

// GH-164 AC-9: a Windows Job boundary must hold the Job handle as the recorded default: runner only, KILL_ON_JOB_CLOSE.
[<Fact>]
let ``formal attempt refuses a Windows Job boundary without the runner-only handle contract`` () =
    let log, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
    boundary.JobHandle <- UnspecifiedJobHandle
    Assert.Equal(Error JobHandleUnsupported, attempt ledger store boundary request)
    Assert.Empty(log.Entries)
    Assert.Equal(0, ledger.Calls)
    Assert.Empty(store.Markers)
    // A handle contract that cannot be read is refused the same way.
    let throwing = { new IIsolationBoundary with
                         member _.Method = WindowsJob
                         member _.JobHandle = failwith "handle unavailable"
                         member _.Launch _ = failwith "unexpected launch" }
    let log = Log()
    Assert.Equal(Error JobHandleUnsupported, attempt (MemoryLedger(log, Map.empty)) (MemoryStore(log, "durable")) throwing request)
    Assert.Empty(log.Entries)
    // The Job handle contract is not read for a process tree.
    let log, ledger, store, boundary = setup ProcessTree Map.empty Map.empty
    boundary.JobHandle <- UnspecifiedJobHandle
    Assert.Equal(Ok None, attempt ledger store boundary request |> Result.map _.Stop)
    Assert.Equal(3, (launches log).Length)

let private guarded (aborted: unit -> bool) ledger store boundary candidate =
    runGuarded 5000 ledger store boundary lookup (fun () -> started) (counter ()) aborted candidate

// GH-164 AC-9: an aborted run, or one whose abort state cannot be read, is refused before anything is published.
[<Fact>]
let ``formal attempt refuses an aborted run before publishing`` () =
    for aborted in [ (fun () -> true); (fun () -> failwith "abort state unavailable") ] do
        let log, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
        Assert.Equal(Error RunAborted, guarded aborted ledger store boundary request)
        Assert.Empty(log.Entries)
        Assert.Equal(0, ledger.Calls)
    let log, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
    Assert.Equal(None, (guarded (fun () -> false) ledger store boundary request |> ran).Stop)
    Assert.Equal(3, (launches log).Length)

// GH-164 AC-9: an operator abort observed during the attempt stops it before the next group's active record and launch.
[<Fact>]
let ``formal attempt launches no child after an operator abort`` () =
    let log, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
    let mutable abort = false
    boundary.AfterLaunch <- fun _ -> abort <- true
    let run = guarded (fun () -> abort) ledger store boundary request |> ran
    Assert.Equal(Some(OperatorAborted "pass-off"), run.Stop)
    Assert.Equal<(string * string * string) list>([ "pass-on", "ok", "confirmed"; "pass-off", "not-run", "not-started"; "manual-optimized", "not-run", "not-started" ], summary run.Outcomes)
    Assert.Equal<string list>([ "marker:cold:1"; "active:pass-on"; "launch:pass-on"; "resolved:IsolationEnded" ], log.List)
    Assert.Equal<string list>([ "pass-on" ], List.ofSeq boundary.Released)
    // The finished group was resolved, so the abort leaves no unresolved barrier record of its own.
    Assert.Equal(Some StructurallyResolved, inspected ledger)
    // An abort state that fails after the marker counts as an abort.
    let mutable calls = 0
    let failing () =
        calls <- calls + 1
        if calls > 1 then failwith "abort state unavailable" else false
    let log, ledger, store, boundary = setup WindowsJob Map.empty Map.empty
    let run = guarded failing ledger store boundary request |> ran
    Assert.Equal(Some(OperatorAborted "pass-on"), run.Stop)
    Assert.Equal<string list>([ "marker:cold:1" ], log.List)
    Assert.Equal(0, ledger.Calls)
