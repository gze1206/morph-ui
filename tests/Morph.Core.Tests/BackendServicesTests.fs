module Morph.Core.Backend.Tests

open System
open Xunit
open Morph.Core.Backend

type internal TextHost() =
    let mutable status = FontPending
    let statuses = Collections.Generic.Dictionary<string, FontStatus>()
    let measurements = Collections.Generic.List<TextPolicy * string>()
    let draws = Collections.Generic.List<TextPolicy * string * TextSize>()
    member _.Status with get () = status and set value = status <- value
    member _.SetFontStatus(id, value) = statuses[id] <- value
    member _.Measurements = measurements
    member _.Draws = draws
    interface ITextHost with
        member _.FontStatus(fontId) =
            match statuses.TryGetValue(fontId) with
            | true, value -> value
            | false, _ -> status
        member _.Measure(policy, text) =
            measurements.Add(policy, text)
            { Width = float text.Length * policy.Scale; Height = policy.WrapWidth }
        member _.Draw(policy, text, size) = draws.Add(policy, text, size)

[<Fact>]
let ``GH-46 AC-5 prepared text cannot be copied with unmeasured values`` () =
    let host = TextHost()
    host.Status <- FontReady
    let session = TextSession(host, { FontId = "ui"; Scale = 1.; WrapWidth = 20. })
    let prepared = session.Prepare("hello") |> Result.defaultWith (fun error -> failwith error.Code)
    let preparedType = prepared.GetType()
    let flags = Reflection.BindingFlags.Public ||| Reflection.BindingFlags.NonPublic
    Assert.False(Microsoft.FSharp.Reflection.FSharpType.IsRecord(preparedType, flags), "Prepared text must not support record copying.")
    for property in preparedType.GetProperties() do
        Assert.False(property.CanWrite, property.Name + " must be read-only.")

[<Fact>]
let ``GH-46 AC-5 text readiness and matching measure draw policy`` () =
    let host = TextHost()
    let policy = { FontId = "ui"; Scale = 2.; WrapWidth = 40. }
    let session = TextSession(host, policy)
    match session.Measure("hello") with
    | Error diagnostic -> Assert.Equal("font-pending", diagnostic.Code)
    | Ok _ -> failwith "Pending font must not measure."
    Assert.Empty(host.Measurements)
    match session.Draw("hello") with
    | Error diagnostic -> Assert.Equal("font-pending", diagnostic.Code)
    | Ok () -> failwith "Pending font must not draw."
    Assert.Empty(host.Draws)
    host.Status <- FontFailed "missing"
    match session.Draw("hello") with
    | Error diagnostic -> Assert.Equal("font-failed", diagnostic.Code); Assert.Equal("missing", diagnostic.Cause)
    | Ok () -> failwith "Failed font must not draw."
    host.Status <- FontReady
    let measured = session.Measure("hello") |> Result.defaultWith (fun error -> failwith error.Code)
    session.Draw("hello") |> Result.defaultWith (fun error -> failwith error.Code)
    Assert.Equal(2, host.Measurements.Count)
    Assert.Equal((policy, "hello"), host.Measurements[0])
    let drawnPolicy, drawnText, drawnSize = host.Draws[0]
    Assert.Equal(policy, drawnPolicy)
    Assert.Equal("hello", drawnText)
    Assert.Equal(measured, drawnSize)

[<Fact>]
let ``GH-46 AC-5 explicit fallback retains policy for measurement and drawing`` () =
    let host = TextHost()
    host.SetFontStatus("primary", FontFailed "missing")
    host.SetFontStatus("fallback", FontPending)
    let policy = { FontId = "primary"; Scale = 1.5; WrapWidth = 80. }
    let sink = { new IDiagnosticSink with member _.Emit(_) = () }
    let session = TextSession(host, policy, fallbackFontId = "fallback", diagnosticSink = sink)
    match session.Draw("hello") with
    | Error diagnostic -> Assert.Equal("font-pending", diagnostic.Code); Assert.Equal("fallback", diagnostic.Cause)
    | Ok () -> failwith "Pending fallback must not draw."
    host.SetFontStatus("fallback", FontReady)
    session.Draw("hello") |> Result.defaultWith (fun error -> failwith error.Code)
    let measuredPolicy, _ = host.Measurements[0]
    let drawnPolicy, _, _ = host.Draws[0]
    Assert.Equal("fallback", measuredPolicy.FontId)
    Assert.Equal(1.5, measuredPolicy.Scale)
    Assert.Equal(80., measuredPolicy.WrapWidth)
    Assert.Equal(measuredPolicy, drawnPolicy)

type internal TestLease() =
    let mutable releases = 0
    member _.Releases = releases
    interface IDisposable with member _.Dispose() = releases <- releases + 1

[<Fact>]
let ``GH-46 AC-6 fallback cancellation and late owned results release correctly`` () =
    let doc = Morph.Core.UI.document "resource" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let sink = { new IDiagnosticSink with member _.Emit(_) = () }
    use instance = MemoryBackend().TryCreate(doc, [||], diagnosticSink = sink) |> Result.defaultWith (fun diagnostic -> failwith diagnostic.Code)
    let resources = instance.Resources
    let primary = resources.Begin("primary", fallbackId = "fallback")
    Assert.Equal("primary", primary.Id)
    let fallback =
        match resources.Complete(primary, ResourceFailure "missing") with
        | ResourceRetry ticket -> ticket
        | other -> failwithf "Expected fallback request, got %A" other
    Assert.Equal("fallback", fallback.Id)
    let displayed = new TestLease()
    match resources.Complete(fallback, ResourceSuccess(displayed)) with
    | ResourceApplied -> ()
    | other -> failwithf "Expected applied resource, got %A" other
    let pending = resources.Begin("next")
    Assert.False(pending.Cancellation.IsCancellationRequested)
    Assert.True(instance.Replace(doc))
    Assert.True(pending.Cancellation.IsCancellationRequested)
    Assert.Equal(1, displayed.Releases)
    let late = new TestLease()
    match resources.Complete(pending, ResourceSuccess(late)) with
    | ResourceIgnored -> ()
    | other -> failwithf "Expected stale completion to be ignored, got %A" other
    Assert.Equal(1, late.Releases)
    (instance :> IDisposable).Dispose()
    Assert.Equal(1, displayed.Releases)

[<Fact>]
let ``GH-46 AC-6 failed cancelled and disposed requests report and release owned leases`` () =
    let doc = Morph.Core.UI.document "resource-states" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let instance = MemoryBackend().Create(doc)
    let resources = instance.Resources
    let failed = resources.Begin("missing")
    match resources.Complete(failed, ResourceFailure "not found") with
    | ResourceRejected diagnostic -> Assert.Equal("resource-failed", diagnostic.Code); Assert.Equal("not found", diagnostic.Cause)
    | other -> failwithf "Expected failure, got %A" other
    let cancelled = resources.Begin("cancel")
    match resources.Cancel() with
    | ResourceRejected diagnostic -> Assert.Equal("resource-cancelled", diagnostic.Code)
    | other -> failwithf "Expected cancellation, got %A" other
    Assert.True(cancelled.Cancellation.IsCancellationRequested)
    let accepted = resources.Begin("ok")
    let owned = new TestLease()
    Assert.Equal(ResourceApplied, resources.Complete(accepted, ResourceSuccess owned))
    let pending = resources.Begin("pending")
    (instance :> IDisposable).Dispose()
    (instance :> IDisposable).Dispose()
    Assert.True(pending.Cancellation.IsCancellationRequested)
    Assert.Equal(1, owned.Releases)
    let late = new TestLease()
    Assert.Equal(ResourceIgnored, resources.Complete(pending, ResourceSuccess late))
    Assert.Equal(1, late.Releases)
    Assert.Throws<ObjectDisposedException>(fun () -> resources.Begin("after") |> ignore) |> ignore

[<Fact>]
let ``GH-46 AC-6 cancellation callbacks cannot reenter resource or instance`` () =
    let doc = Morph.Core.UI.document "reentrant-resource" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    use instance = MemoryBackend().Create(doc)
    let resources = instance.Resources
    let ticket = resources.Begin("pending")
    let mutable resourceError: exn = null
    let mutable instanceError: exn = null
    use registration = ticket.Cancellation.Register(Action(fun () ->
        try resources.Begin("nested") |> ignore with error -> resourceError <- error
        try instance.SetState("nested", "value") with error -> instanceError <- error))
    Assert.True(instance.Replace(doc))
    Assert.IsType<InvalidOperationException>(resourceError) |> ignore
    Assert.IsType<InvalidOperationException>(instanceError) |> ignore
    Assert.Null(instance.GetState("nested"))

[<Fact>]
let ``GH-46 AC-6 late lease release cannot reenter the instance`` () =
    let doc = Morph.Core.UI.document "late-resource" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    use instance = MemoryBackend().Create(doc)
    let resources = instance.Resources
    let ticket = resources.Begin("pending")
    resources.Cancel() |> ignore
    let mutable caught: exn = null
    let mutable released = 0
    let late =
        { new IDisposable with
            member _.Dispose() =
                released <- released + 1
                try instance.SetState("nested", "value") with error -> caught <- error }
    Assert.Equal(ResourceIgnored, resources.Complete(ticket, ResourceSuccess late))
    Assert.Equal(1, released)
    Assert.IsType<InvalidOperationException>(caught) |> ignore
    Assert.Null(instance.GetState("nested"))

type internal ThrowingLease() =
    let mutable releases = 0
    member _.Releases = releases
    interface IDisposable with
        member _.Dispose() =
            releases <- releases + 1
            invalidOp "release failed"

[<Fact>]
let ``GH-46 AC-6 replacement release failure does not leak incoming lease`` () =
    let doc = Morph.Core.UI.document "release-failure" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    use instance = MemoryBackend().Create(doc)
    let resources = instance.Resources
    let oldTicket = resources.Begin("old")
    let oldLease = new ThrowingLease()
    Assert.Equal(ResourceApplied, resources.Complete(oldTicket, ResourceSuccess oldLease))
    let newTicket = resources.Begin("new")
    let newLease = new TestLease()
    Assert.Throws<InvalidOperationException>(fun () -> resources.Complete(newTicket, ResourceSuccess newLease) |> ignore) |> ignore
    Assert.Equal(1, oldLease.Releases)
    Assert.Equal(1, newLease.Releases)

[<Fact>]
let ``GH-46 AC-6 duplicate completion cannot release an owned lease twice`` () =
    let doc = Morph.Core.UI.document "duplicate-result" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let instance = MemoryBackend().Create(doc)
    let resources = instance.Resources
    let ticket = resources.Begin("one")
    let lease = new TestLease()
    Assert.Equal(ResourceApplied, resources.Complete(ticket, ResourceSuccess lease))
    Assert.Equal(ResourceIgnored, resources.Complete(ticket, ResourceSuccess lease))
    Assert.Equal(0, lease.Releases)
    (instance :> IDisposable).Dispose()
    Assert.Equal(1, lease.Releases)
    Assert.Equal(ResourceIgnored, resources.Complete(ticket, ResourceSuccess lease))
    Assert.Equal(1, lease.Releases)

[<Fact>]
let ``GH-46 AC-6 independent slots load concurrently and release on instance exit`` () =
    let doc = Morph.Core.UI.document "two-resources" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let instance = MemoryBackend().Create(doc)
    let left = instance.ResourcesFor("left")
    let right = instance.ResourcesFor("right")
    Assert.Same(left, instance.ResourcesFor("left"))
    let leftTicket = left.Begin("left.png")
    let rightTicket = right.Begin("right.png")
    Assert.False(leftTicket.Cancellation.IsCancellationRequested)
    Assert.False(rightTicket.Cancellation.IsCancellationRequested)
    let leftLease = new TestLease()
    let rightLease = new TestLease()
    Assert.Equal(ResourceApplied, right.Complete(rightTicket, ResourceSuccess rightLease))
    Assert.Equal(ResourceApplied, left.Complete(leftTicket, ResourceSuccess leftLease))
    (instance :> IDisposable).Dispose()
    Assert.Equal(1, leftLease.Releases)
    Assert.Equal(1, rightLease.Releases)

[<Fact>]
let ``GH-46 AC-7 unsupported version and required capability return structured errors`` () =
    let doc = Morph.Core.UI.document "capability" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let backend = MemoryBackend()
    match backend.TryCreate({ doc with version = 99 }, [||]) with
    | Error diagnostic ->
        Assert.Equal("unsupported-version", diagnostic.Code)
        Assert.Equal("error", diagnostic.Severity)
        Assert.Equal("version", diagnostic.Field)
        Assert.Equal("99", diagnostic.Cause)
    | Ok instance -> (instance :> IDisposable).Dispose(); failwith "Unknown version must fail."
    match backend.TryCreate(doc, [| BackendCapabilities.Render; BackendCapability("ext.example.unsupported-feature", 1) |]) with
    | Error diagnostic ->
        Assert.Equal("unsupported-capability", diagnostic.Code)
        Assert.Equal("capability", diagnostic.Field)
        Assert.Equal("ext.example.unsupported-feature", diagnostic.Cause)
    | Ok instance -> (instance :> IDisposable).Dispose(); failwith "Missing required capability must fail."
    match backend.TryCreate(doc, [| BackendCapabilities.Render; BackendCapabilities.Pointer |]) with
    | Ok instance -> (instance :> IDisposable).Dispose()
    | Error error -> failwith error.Code

[<Fact>]
let ``GH-46 AC-7 disabled diagnostic sink does not allocate`` () =
    let diagnostic = { Code = "unsupported"; Severity = "error"; NodeId = "node"; Field = "field"; Cause = "reason" }
    let disabled: IDiagnosticSink = null
    for _ = 1 to 1000 do Diagnostics.report disabled diagnostic
    let before = GC.GetAllocatedBytesForCurrentThread()
    for _ = 1 to 10000 do Diagnostics.report disabled diagnostic
    let allocated = GC.GetAllocatedBytesForCurrentThread() - before
    Assert.Equal(0L, allocated)
    let seen = Collections.Generic.List<ServiceDiagnostic>()
    let sink = { new IDiagnosticSink with member _.Emit(item) = seen.Add(item) }
    Diagnostics.report sink diagnostic
    Assert.Single(seen) |> ignore
    Assert.Equal("unsupported", seen[0].Code)

[<Fact>]
let ``GH-46 AC-8 deterministic in-memory artifacts and collisions are atomic`` () =
    let doc = Morph.Core.UI.document "artifact" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let env = { Target = "memory"; Required = [||] }
    let emitter = MemoryArtifactEmitter() :> IArtifactEmitter
    let first = Tooling.emit emitter doc env |> Result.defaultWith (fun diagnostic -> failwith diagnostic.Code)
    let second = Tooling.emit emitter doc env |> Result.defaultWith (fun diagnostic -> failwith diagnostic.Code)
    Assert.Equal(1, first.Length)
    Assert.Equal("document.uil.json", first[0].Path)
    Assert.True((first[0].Bytes = second[0].Bytes))
    first[0].Bytes[0] <- 0uy
    let again = Tooling.emit emitter doc env |> Result.defaultWith (fun diagnostic -> failwith diagnostic.Code)
    Assert.True((again[0].Bytes = second[0].Bytes))
    let collision =
        { new IArtifactEmitter with
            member _.Emit(_, _) = Ok [| { Path = "same.txt"; Bytes = [| 1uy |] }; { Path = "same.txt"; Bytes = [| 2uy |] } |] }
    match Tooling.emit collision doc env with
    | Error diagnostic -> Assert.Equal("artifact-collision", diagnostic.Code); Assert.Equal("same.txt", diagnostic.Cause)
    | Ok _ -> failwith "Collision must not return partial artifacts."

[<Fact>]
let ``GH-46 AC-8 artifact file and descendant paths conflict regardless of case`` () =
    let doc = Morph.Core.UI.document "artifact-conflict" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let env = { Target = "memory"; Required = [||] }
    let collision =
        { new IArtifactEmitter with
            member _.Emit(_, _) = Ok [| { Path = "Dir/file.txt"; Bytes = [| 1uy |] }; { Path = "dir"; Bytes = [| 2uy |] } |] }
    match Tooling.emit collision doc env with
    | Error diagnostic -> Assert.Equal("artifact-collision", diagnostic.Code)
    | Ok _ -> failwith "A file and its descendant cannot be published together."

[<Fact>]
let ``GH-46 AC-5 invalid host text metrics are diagnosed before drawing`` () =
    let mutable draws = 0
    let host =
        { new ITextHost with
            member _.FontStatus(_) = FontReady
            member _.Measure(_, _) = { Width = Double.NaN; Height = 10. }
            member _.Draw(_, _, _) = draws <- draws + 1 }
    let policy = { FontId = "ui"; Scale = 1.; WrapWidth = 40. }
    let session = TextSession(host, policy)
    match session.Measure("text") with
    | Error diagnostic -> Assert.Equal("invalid-text-metrics", diagnostic.Code)
    | Ok _ -> failwith "Invalid measurement must be rejected."
    match session.Draw("text") with
    | Error diagnostic -> Assert.Equal("invalid-text-metrics", diagnostic.Code)
    | Ok () -> failwith "Invalid measurement must not be drawn."
    Assert.Equal(0, draws)

[<Fact>]
let ``GH-46 AC-8 invalid paths failures and artifact order are explicit`` () =
    let doc = Morph.Core.UI.document "tool-errors" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let env = { Target = "memory"; Required = [||] }
    for path in [ "../outside"; "/absolute"; "a\\b"; "C:/absolute"; "a//b" ] do
        let emitter = { new IArtifactEmitter with member _.Emit(_, _) = Ok [| { Path = path; Bytes = [||] } |] }
        match Tooling.emit emitter doc env with
        | Error diagnostic -> Assert.Equal("invalid-artifact-path", diagnostic.Code)
        | Ok _ -> failwithf "Path must be rejected: %s" path
    let throws = { new IArtifactEmitter with member _.Emit(_, _) = failwith "emit failed" }
    match Tooling.emit throws doc env with
    | Error diagnostic -> Assert.Equal("emitter-failed", diagnostic.Code); Assert.Equal("emit failed", diagnostic.Cause)
    | Ok _ -> failwith "Emitter failure must not publish partial output."
    let unordered = { new IArtifactEmitter with member _.Emit(_, _) = Ok [| { Path = "z.txt"; Bytes = [| 2uy |] }; { Path = "a.txt"; Bytes = [| 1uy |] } |] }
    let output = Tooling.emit unordered doc env |> Result.defaultWith (fun error -> failwith error.Code)
    Assert.Equal<string>([| "a.txt"; "z.txt" |], output |> Array.map (fun artifact -> artifact.Path))

[<Fact>]
let ``GH-46 AC-5 prepared text preserves measured font across readiness changes`` () =
    let host = TextHost()
    host.SetFontStatus("primary", FontReady)
    host.SetFontStatus("fallback", FontReady)
    let policy = { FontId = "primary"; Scale = 2.; WrapWidth = 40. }
    let session = TextSession(host, policy, fallbackFontId = "fallback")
    let prepared = session.Prepare("hello") |> Result.defaultWith (fun error -> failwith error.Code)
    Assert.Equal(1, host.Measurements.Count)
    host.SetFontStatus("primary", FontFailed "gone")
    match session.DrawPrepared(prepared) with
    | Error diagnostic -> Assert.Equal("font-failed", diagnostic.Code)
    | Ok () -> failwith "A prepared layout must not silently switch fonts."
    Assert.Empty(host.Draws)
    host.SetFontStatus("primary", FontReady)
    session.DrawPrepared(prepared) |> Result.defaultWith (fun error -> failwith error.Code)
    Assert.Equal(1, host.Measurements.Count)
    let drawnPolicy, _, drawnSize = host.Draws[0]
    Assert.Equal("primary", drawnPolicy.FontId)
    Assert.Equal(prepared.Size, drawnSize)
    let other = TextSession(host, policy)
    Assert.Throws<ArgumentException>(fun () -> other.DrawPrepared(prepared) |> ignore) |> ignore

[<Fact>]
let ``GH-46 AC-5 host text failures return structured errors`` () =
    let policy = { FontId = "ui"; Scale = 1.; WrapWidth = 40. }
    let host failure =
        { new ITextHost with
            member _.FontStatus(_) = if failure = "status" then failwith "status failed" else FontReady
            member _.Measure(_, _) = if failure = "measure" then failwith "measure failed" else { Width = 10.; Height = 10. }
            member _.Draw(_, _, _) = if failure = "draw" then failwith "draw failed" }
    for failure, expected in [ "status", "font-status-failed"; "measure", "text-measure-failed"; "draw", "text-draw-failed" ] do
        let session = TextSession(host failure, policy)
        match session.Draw("text") with
        | Error diagnostic -> Assert.Equal(expected, diagnostic.Code); Assert.Equal("error", diagnostic.Severity)
        | Ok () -> failwithf "Host %s failure must be reported." failure

[<Fact>]
let ``GH-46 AC-6 producer cancellation signals token and idle cancellation is a no-op`` () =
    let doc = Morph.Core.UI.document "cancel-result" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    use instance = MemoryBackend().Create(doc)
    let resources = instance.Resources
    let ticket = resources.Begin("one")
    match resources.Complete(ticket, ResourceCancelled) with
    | ResourceRejected diagnostic -> Assert.Equal("resource-cancelled", diagnostic.Code)
    | other -> failwithf "Expected cancellation, got %A" other
    Assert.True(ticket.Cancellation.IsCancellationRequested)
    Assert.Equal(ResourceIgnored, resources.Cancel())

[<Fact>]
let ``GH-46 AC-6 active fallback remains available until replacement`` () =
    let doc = Morph.Core.UI.document "resource-view" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let sink = { new IDiagnosticSink with member _.Emit(_) = () }
    use instance = MemoryBackend().TryCreate(doc, [||], diagnosticSink = sink) |> Result.defaultWith (fun diagnostic -> failwith diagnostic.Code)
    let resources = instance.Resources
    let primary = resources.Begin("primary", fallbackId = "fallback")
    let retry = match resources.Complete(primary, ResourceFailure "missing") with ResourceRetry ticket -> ticket | _ -> failwith "Expected fallback."
    let lease = new TestLease()
    Assert.Equal(ResourceApplied, resources.Complete(retry, ResourceSuccess lease))
    Assert.Equal("fallback", resources.CurrentId)
    Assert.Same(lease, resources.Current.Value)
    let failed = resources.Begin("other")
    match resources.Complete(failed, ResourceFailure "missing") with ResourceRejected _ -> () | _ -> failwith "Expected failure."
    Assert.Same(lease, resources.Current.Value)
    Assert.True(instance.Replace(doc))
    Assert.True(resources.Current.IsNone)
    Assert.Null(resources.CurrentId)
    Assert.Equal(1, lease.Releases)

[<Fact>]
let ``GH-46 AC-6 invalid completion leaves pending request intact`` () =
    let doc = Morph.Core.UI.document "invalid-result" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    use instance = MemoryBackend().Create(doc)
    let resources = instance.Resources
    let ticket = resources.Begin("image")
    Assert.Throws<ArgumentNullException>(fun () -> resources.Complete(ticket, ResourceSuccess null) |> ignore) |> ignore
    Assert.False(ticket.Cancellation.IsCancellationRequested)
    let lease = new TestLease()
    Assert.Equal(ResourceApplied, resources.Complete(ticket, ResourceSuccess lease))
    Assert.Same(lease, resources.Current.Value)

[<Fact>]
let ``GH-46 AC-6 background completion is marshalled before ownership transfer`` () =
    let doc = Morph.Core.UI.document "async" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let instance = MemoryBackend().Create(doc)
    let resources = instance.Resources
    let ticket = resources.Begin("image")
    let lease = new TestLease()
    let mutable caught: exn = null
    let worker = Threading.Thread(Threading.ThreadStart(fun () ->
        try resources.Complete(ticket, ResourceSuccess lease) |> ignore with error -> caught <- error))
    worker.Start()
    worker.Join()
    Assert.IsType<InvalidOperationException>(caught) |> ignore
    Assert.Equal(0, lease.Releases)
    Assert.Equal(ResourceApplied, resources.Complete(ticket, ResourceSuccess lease))
    (instance :> IDisposable).Dispose()
    Assert.Equal(1, lease.Releases)

[<Fact>]
let ``GH-46 AC-6 one throwing slot does not prevent other releases`` () =
    let doc = Morph.Core.UI.document "release-all" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let instance = MemoryBackend().Create(doc)
    let bad = instance.ResourcesFor("bad")
    let good = instance.ResourcesFor("good")
    let badLease = new ThrowingLease()
    let goodLease = new TestLease()
    Assert.Equal(ResourceApplied, bad.Complete(bad.Begin("bad"), ResourceSuccess badLease))
    Assert.Equal(ResourceApplied, good.Complete(good.Begin("good"), ResourceSuccess goodLease))
    Assert.Throws<AggregateException>(fun () -> (instance :> IDisposable).Dispose()) |> ignore
    Assert.Equal(1, badLease.Releases)
    Assert.Equal(1, goodLease.Releases)
    (instance :> IDisposable).Dispose()
    Assert.Equal(1, badLease.Releases)
    Assert.Equal(1, goodLease.Releases)

[<Fact>]
let ``GH-46 AC-7 creation reports diagnostics to optional sink and caller`` () =
    let doc = Morph.Core.UI.document "diagnostics" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let seen = Collections.Generic.List<ServiceDiagnostic>()
    let sink = { new IDiagnosticSink with member _.Emit(item) = seen.Add(item) }
    let backend = MemoryBackend()
    match backend.TryCreate({ doc with version = 99 }, [||], diagnosticSink = sink) with
    | Error diagnostic ->
        Assert.Equal("unsupported-version", diagnostic.Code)
        Assert.Single(seen) |> ignore
        Assert.Equal(diagnostic, seen[0])
    | Ok instance -> (instance :> IDisposable).Dispose(); failwith "Unknown version must fail."

[<Fact>]
let ``GH-46 AC-7 failing sink cannot hide creation error`` () =
    let doc = Morph.Core.UI.document "sink-error" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let sink = { new IDiagnosticSink with member _.Emit(_) = failwith "sink failed" }
    match MemoryBackend().TryCreate({ doc with version = 99 }, [||], diagnosticSink = sink) with
    | Error diagnostic ->
        Assert.Equal("unsupported-version", diagnostic.Code)
        Assert.Contains("99", diagnostic.Cause)
        Assert.Contains("sink failed", diagnostic.Cause)
    | Ok instance -> (instance :> IDisposable).Dispose(); failwith "Unknown version must fail."

[<Fact>]
let ``GH-46 AC-5 text host is borrowed and shares instance lifecycle`` () =
    let doc = Morph.Core.UI.document "text-owner" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let instance = MemoryBackend().Create(doc)
    let mutable hostDisposed = false
    let host =
        { new ITextHost with
            member _.FontStatus(_) = FontReady
            member _.Measure(_, _) =
                instance.SetState("nested", "value")
                { Width = 10.; Height = 10. }
            member _.Draw(_, _, _) = ()
          interface IDisposable with
            member _.Dispose() = hostDisposed <- true }
    let policy = { FontId = "ui"; Scale = 1.; WrapWidth = 40. }
    let text = instance.CreateTextSession(host, policy)
    match text.Prepare("hello") with
    | Error diagnostic -> Assert.Equal("text-measure-failed", diagnostic.Code)
    | Ok _ -> failwith "Reentrant host call must be rejected."
    Assert.Null(instance.GetState("nested"))
    (instance :> IDisposable).Dispose()
    Assert.False(hostDisposed)
    Assert.Throws<ObjectDisposedException>(fun () -> text.Prepare("hello") |> ignore) |> ignore

[<Fact>]
let ``GH-46 AC-5 text sessions expire on valid document replacement`` () =
    let doc = Morph.Core.UI.document "text-generation" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    use instance = MemoryBackend().Create(doc)
    let host = TextHost()
    host.Status <- FontReady
    let text = instance.CreateTextSession(host, { FontId = "ui"; Scale = 1.; WrapWidth = 40. })
    let prepared = text.Prepare("hello") |> Result.defaultWith (fun error -> failwith error.Code)
    Assert.False(instance.Replace({ doc with version = 99 }))
    text.DrawPrepared(prepared) |> Result.defaultWith (fun error -> failwith error.Code)
    Assert.True(instance.Replace(doc))
    Assert.Throws<InvalidOperationException>(fun () -> text.DrawPrepared(prepared) |> ignore) |> ignore

[<Fact>]
let ``GH-46 AC-5 empty explicit font fallback is rejected`` () =
    let host = TextHost()
    let policy = { FontId = "primary"; Scale = 1.; WrapWidth = 40. }
    Assert.Throws<ArgumentException>(fun () -> TextSession(host, policy, fallbackFontId = "") |> ignore) |> ignore

[<Fact>]
let ``GH-46 AC-5 frame text uses host font scale and wrap policy`` () =
    let label = Morph.Core.UI.label 40. 20. "" |> Morph.Core.UI.named "caption" |> Morph.Core.UI.bindText "Gold {gold}"
    let doc = Morph.Core.UI.document "text-frame" 100. 80. (Morph.Core.UI.panel 100. 80. [label])
    use instance = MemoryBackend().Create(doc)
    instance.SetState("gold", "7")
    let sink = MemoryRenderSink()
    instance.SubmitFrame(sink :> IRenderSink)
    let caption = sink.Snapshot()[1]
    let host = TextHost()
    host.Status <- FontReady
    let policy = { FontId = "ui"; Scale = 1.5; WrapWidth = caption.Width }
    let text = instance.CreateTextSession(host, policy)
    let prepared = text.Prepare(caption.Text) |> Result.defaultWith (fun error -> failwith error.Code)
    text.DrawPrepared(prepared) |> Result.defaultWith (fun error -> failwith error.Code)
    let drawnPolicy, drawnText, drawnSize = host.Draws[0]
    Assert.Equal("Gold 7", drawnText)
    Assert.Equal(policy, drawnPolicy)
    Assert.Equal(prepared.Size, drawnSize)

[<Fact>]
let ``GH-46 AC-7 invalid node diagnostic identifies the node and field`` () =
    let child = Morph.Core.UI.label 10. 10. "ok" |> Morph.Core.UI.named "caption"
    let doc = Morph.Core.UI.document "invalid-node" 100. 80. (Morph.Core.UI.panel 100. 80. [child])
    let badChild = { doc.root.children.Head with text = null }
    let invalid = { doc with root = { doc.root with children = [badChild] } }
    match MemoryBackend().TryCreate(invalid, [||]) with
    | Error diagnostic ->
        Assert.Equal("invalid-document", diagnostic.Code)
        Assert.Equal(badChild.id, diagnostic.NodeId)
        Assert.Equal("text", diagnostic.Field)
        Assert.False(String.IsNullOrEmpty(diagnostic.Cause))
    | Ok instance -> (instance :> IDisposable).Dispose(); failwith "Missing text must be rejected."

[<Fact>]
let ``GH-46 AC-7 invalid style and duplicate ID diagnostics identify fields`` () =
    let doc = Morph.Core.UI.document "diagnostic-fields" 100. 80. (Morph.Core.UI.panel 100. 80. [Morph.Core.UI.label 10. 10. "ok"])
    let style = { doc.root.style with background = "red" }
    let invalidStyle = { doc with root = { doc.root with style = style } }
    match MemoryBackend().TryCreate(invalidStyle, [||]) with
    | Error diagnostic -> Assert.Equal(doc.root.id, diagnostic.NodeId); Assert.Equal("style.background", diagnostic.Field)
    | Ok instance -> (instance :> IDisposable).Dispose(); failwith "Invalid color must be rejected."
    let duplicate = { doc with root = { doc.root with children = [{ doc.root.children.Head with id = doc.root.id }] } }
    match MemoryBackend().TryCreate(duplicate, [||]) with
    | Error diagnostic -> Assert.Equal(doc.root.id, diagnostic.NodeId); Assert.Equal("id", diagnostic.Field)
    | Ok instance -> (instance :> IDisposable).Dispose(); failwith "Duplicate ID must be rejected."

[<Fact>]
let ``GH-46 AC-7 replacement reports invalid document and preserves active document`` () =
    let doc = Morph.Core.UI.document "active" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let seen = Collections.Generic.List<ServiceDiagnostic>()
    let sink = { new IDiagnosticSink with member _.Emit(diagnostic) = seen.Add(diagnostic) }
    use instance = MemoryBackend().TryCreate(doc, [||], diagnosticSink = sink) |> Result.defaultWith (fun diagnostic -> failwith diagnostic.Code)
    Assert.False(instance.Replace({ doc with version = 99 }))
    Assert.Equal("active", instance.Document.name)
    Assert.Single(seen) |> ignore
    Assert.Equal("unsupported-version", seen[0].Code)
    Assert.Equal("version", seen[0].Field)
    Assert.Equal("99", seen[0].Cause)

[<Fact>]
let ``GH-46 AC-7 replacement returns diagnostic even without a working sink`` () =
    let doc = Morph.Core.UI.document "active" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let sink = { new IDiagnosticSink with member _.Emit(_) = failwith "sink failed" }
    use instance = MemoryBackend().TryCreate(doc, [||], diagnosticSink = sink) |> Result.defaultWith (fun diagnostic -> failwith diagnostic.Code)
    match instance.TryReplace({ doc with version = 99 }) with
    | Error diagnostic ->
        Assert.Equal("unsupported-version", diagnostic.Code)
        Assert.Equal("version", diagnostic.Field)
        Assert.Contains("99", diagnostic.Cause)
        Assert.Contains("sink failed", diagnostic.Cause)
    | Ok () -> failwith "Invalid replacement must fail."
    Assert.Equal("active", instance.Document.name)
    use noSink = MemoryBackend().Create(doc)
    match noSink.TryReplace({ doc with name = null }) with
    | Error diagnostic -> Assert.Equal("name", diagnostic.Field); Assert.False(String.IsNullOrEmpty(diagnostic.Cause))
    | Ok () -> failwith "Invalid replacement must return a diagnostic."

[<Fact>]
let ``GH-46 AC-7 boolean replacement retains diagnostic without sink`` () =
    let doc = Morph.Core.UI.document "active" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    use instance = MemoryBackend().Create(doc)
    Assert.False(instance.Replace({ doc with version = 99 }))
    match instance.LastDiagnostic with
    | Some error -> Assert.Equal("unsupported-version", error.Code); Assert.Equal("version", error.Field); Assert.Equal("99", error.Cause)
    | None -> failwith "Failed replacement must retain its diagnostic."
    Assert.True(instance.Replace(doc))
    Assert.True(instance.LastDiagnostic.IsNone, "Successful replacement clears the last diagnostic.")

[<Fact>]
let ``GH-46 AC-17 capability requirements have a versioned value type`` () =
    let contract = typeof<IBackend>.Assembly.GetType("Morph.Core.Backend.BackendCapability")
    Assert.True(not (isNull contract), "BackendCapability value type is required by the public contract.")
    Assert.True(contract.IsValueType, "Capability requirements must be values.")
    let requirement = typeof<IBackend>.GetMethod("TryCreate").GetParameters().[1].ParameterType
    Assert.Equal(contract.MakeArrayType(), requirement)


let private capabilityFixtureScope (testCase: System.Text.Json.JsonElement) =
    let scope = testCase.GetProperty("scope").GetString()
    Assert.True((scope = "runtime" || scope = "tool"), sprintf "Unknown capability fixture scope: %s" scope)
    scope

[<Fact>]
let ``GH-46 AC-17 capability fixture rejects unknown scope`` () =
    use fixture = System.Text.Json.JsonDocument.Parse("{\"scope\":\"unexpected\"}")
    Assert.ThrowsAny<Exception>(fun () -> capabilityFixtureScope fixture.RootElement |> ignore) |> ignore

[<Fact>]
let ``GH-46 AC-17 shared capability fixture validates version negotiation`` () =
    let path = IO.Path.Combine(AppContext.BaseDirectory, "backend-capabilities.json")
    use fixture = System.Text.Json.JsonDocument.Parse(IO.File.ReadAllText(path))
    let document = Morph.Core.UI.document "fixture" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let backend = MemoryBackend()
    for testCase in fixture.RootElement.EnumerateArray() do
      if capabilityFixtureScope testCase = "runtime" then
        let id = testCase.GetProperty("id").GetString()
        let requiredJson = testCase.GetProperty("required")
        let required =
            if requiredJson.ValueKind = System.Text.Json.JsonValueKind.Null then null
            else [| for value in requiredJson.EnumerateArray() -> BackendCapability(value.GetProperty("name").GetString(), value.GetProperty("version").GetInt32()) |]
        let expected = testCase.GetProperty("expected").GetString()
        let mutable renderProperty = Unchecked.defaultof<System.Text.Json.JsonElement>
        let instanceBackend =
            if testCase.TryGetProperty("renderAvailable", &renderProperty) then
                MemoryBackend(renderAvailable = renderProperty.GetBoolean())
            else backend
        let mutable invalidDocument = Unchecked.defaultof<System.Text.Json.JsonElement>
        let inputDocument = if testCase.TryGetProperty("documentInvalid", &invalidDocument) then Unchecked.defaultof<Morph.Core.Document> else document
        match instanceBackend.TryCreate(inputDocument, required) with
        | Ok instance ->
            (instance :> IDisposable).Dispose()
            Assert.True((expected = "ok"), sprintf "%s: expected %s, got success" id expected)
        | Error diagnostic ->
            Assert.True((diagnostic.Code = expected), sprintf "%s: expected %s, got %s" id expected diagnostic.Code)
            Assert.Equal(testCase.GetProperty("field").GetString(), diagnostic.Field)
            Assert.Equal(testCase.GetProperty("severity").GetString(), diagnostic.Severity)
            Assert.False(String.IsNullOrEmpty(diagnostic.Cause))
            let mutable expectedCause = Unchecked.defaultof<System.Text.Json.JsonElement>
            if testCase.TryGetProperty("cause", &expectedCause) then Assert.Equal(expectedCause.GetString(), diagnostic.Cause)

[<Fact>]
let ``GH-46 AC-2 memory backend keeps its parameterless constructor`` () =
    let instance = Activator.CreateInstance(typeof<MemoryBackend>)
    Assert.NotNull(instance)

[<Fact>]
let ``GH-46 AC-17 tooltime has independent capability requirements`` () =
    let requirement = typeof<ToolEnvironment>.GetProperty("Required", Reflection.BindingFlags.Instance ||| Reflection.BindingFlags.Public ||| Reflection.BindingFlags.NonPublic)
    Assert.True(not (isNull requirement), "Tooltime must accept capability requirements independently of runtime rendering.")
    Assert.Equal(typeof<BackendCapability array>, requirement.PropertyType)

[<Fact>]
let ``GH-46 AC-17 tooltime replays independent capability cases`` () =
    let path = IO.Path.Combine(AppContext.BaseDirectory, "backend-capabilities.json")
    use fixture = System.Text.Json.JsonDocument.Parse(IO.File.ReadAllText(path))
    let document = Morph.Core.UI.document "tool-fixture" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let emitter = MemoryArtifactEmitter() :> IArtifactEmitter
    for testCase in fixture.RootElement.EnumerateArray() do
      if capabilityFixtureScope testCase = "tool" then
        let id = testCase.GetProperty("id").GetString()
        let requiredJson = testCase.GetProperty("required")
        let required =
            if requiredJson.ValueKind = System.Text.Json.JsonValueKind.Null then null
            else [| for value in requiredJson.EnumerateArray() -> BackendCapability(value.GetProperty("name").GetString(), value.GetProperty("version").GetInt32()) |]
        let env = { Target = testCase.GetProperty("target").GetString(); Required = required }
        let expected = testCase.GetProperty("expected").GetString()
        match Tooling.emit emitter document env with
        | Ok artifacts ->
            Assert.True((expected = "ok"), sprintf "%s: expected %s, got success" id expected)
            Assert.Single(artifacts) |> ignore
        | Error diagnostic ->
            Assert.True((diagnostic.Code = expected), sprintf "%s: expected %s, got %s" id expected diagnostic.Code)
            Assert.Equal(testCase.GetProperty("field").GetString(), diagnostic.Field)
            Assert.Equal(testCase.GetProperty("severity").GetString(), diagnostic.Severity)
            Assert.False(String.IsNullOrEmpty(diagnostic.Cause))
            let mutable expectedCause = Unchecked.defaultof<System.Text.Json.JsonElement>
            if testCase.TryGetProperty("cause", &expectedCause) then Assert.Equal(expectedCause.GetString(), diagnostic.Cause)

[<Fact>]
let ``GH-46 AC-16 font fallback without diagnostic sink is rejected`` () =
    let host = TextHost()
    host.SetFontStatus("primary", FontFailed "missing")
    host.SetFontStatus("fallback", FontReady)
    let session = TextSession(host, { FontId = "primary"; Scale = 1.; WrapWidth = 40. }, fallbackFontId = "fallback")
    match session.Prepare("hello") with
    | Error diagnostic -> Assert.Equal("diagnostic-required", diagnostic.Code); Assert.Equal("font", diagnostic.Field)
    | Ok _ -> failwith "A fallback warning must not be silently lost."
    Assert.Empty(host.Measurements)

[<Fact>]
let ``GH-46 AC-16 resource fallback without diagnostic sink is rejected`` () =
    use resources = new ResourceSession(CallbackGate())
    let ticket = resources.Begin("primary", fallbackId = "fallback")
    match resources.Complete(ticket, ResourceFailure "missing") with
    | ResourceRejected diagnostic -> Assert.Equal("diagnostic-required", diagnostic.Code); Assert.Equal("resource", diagnostic.Field)
    | _ -> failwith "Resource fallback must not start without an observable warning."
    Assert.Null(resources.CurrentId)

[<Fact>]
let ``GH-46 AC-16 public diagnostic sink is an optional backend interface`` () =
    let assembly = typeof<IBackend>.Assembly
    let sink = assembly.GetType("Morph.Core.Backend.IBackendDiagnosticSink")
    let capability = assembly.GetType("Morph.Core.Backend.IBackendWithDiagnostics")
    Assert.True(not (isNull sink), "The public diagnostic sink is missing.")
    Assert.True(not (isNull capability), "The optional diagnostic backend interface is missing.")
    Assert.False(capability.IsAssignableFrom(typeof<IBackend>), "The base backend must not require the optional interface.")

[<Fact>]
let ``GH-46 AC-16 diagnostic fixture reports failed creation`` () =
    use fixture = System.Text.Json.JsonDocument.Parse(IO.File.ReadAllText(IO.Path.Combine(AppContext.BaseDirectory, "backend-diagnostics.json")))
    let doc = Morph.Core.UI.document "diagnostic-fixture" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    for testCase in fixture.RootElement.EnumerateArray() do
        if testCase.GetProperty("operation").GetString() = "create" then
            let mutable calls = 0
            let mutable observed = None
            let mode = testCase.GetProperty("sink").GetString()
            let sink =
                if mode = "none" then None
                else Some { new IDiagnosticSink with member _.Emit(item) = calls <- calls + 1; observed <- Some item; if mode = "throw" then failwith "sink failed" }
            match MemoryBackend().TryCreate({ doc with version = 99 }, [||], ?diagnosticSink = sink) with
            | Ok instance -> (instance :> IDisposable).Dispose(); failwith "Invalid version must fail."
            | Error diagnostic ->
                Assert.Equal(testCase.GetProperty("expectedCode").GetString(), diagnostic.Code)
                Assert.Equal(testCase.GetProperty("field").GetString(), diagnostic.Field)
                Assert.Equal("error", diagnostic.Severity)
                Assert.Contains(testCase.GetProperty("cause").GetString(), diagnostic.Cause)
                Assert.Equal(testCase.GetProperty("emitted").GetInt32(), calls)
                if calls > 0 then Assert.Equal("unsupported-version", observed.Value.Code)
[<Fact>]
let ``GH-46 AC-16 fallback warnings are ordered and reject callback reentry`` () =
    let doc = Morph.Core.UI.document "warning-order" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let seen = Collections.Generic.List<ServiceDiagnostic>()
    let mutable current: MemoryInstance option = None
    let mutable blocked = 0
    let sink =
        { new IDiagnosticSink with
            member _.Emit(item) =
                seen.Add(item)
                try current.Value.GetState("score") |> ignore
                with :? InvalidOperationException -> blocked <- blocked + 1 }
    use instance = MemoryBackend().TryCreate(doc, [||], diagnosticSink = sink) |> Result.defaultWith (fun error -> failwith error.Code)
    current <- Some instance
    let host = TextHost()
    host.SetFontStatus("primary", FontFailed "missing")
    host.SetFontStatus("fallback", FontReady)
    let text = instance.CreateTextSession(host, { FontId = "primary"; Scale = 1.; WrapWidth = 40. }, fallbackFontId = "fallback")
    text.Prepare("hello") |> Result.defaultWith (fun error -> failwith error.Code) |> ignore
    let resource = instance.Resources
    let ticket = resource.Begin("primary", fallbackId = "fallback")
    let retry = match resource.Complete(ticket, ResourceFailure "missing") with ResourceRetry value -> value | _ -> failwith "Expected observed fallback."
    Assert.Equal<string>([| "font-unavailable"; "font-fallback"; "resource-fallback" |], seen |> Seq.map (fun item -> item.Code) |> Seq.toArray)
    Assert.All(seen, fun item -> Assert.Equal("warning", item.Severity))
    Assert.Equal(3, blocked)
    (instance :> IDisposable).Dispose()
    let late = new TestLease()
    Assert.Equal(ResourceIgnored, resource.Complete(retry, ResourceSuccess late))
    Assert.Equal(1, late.Releases)
    Assert.Equal(3, seen.Count)

[<Fact>]
let ``GH-46 AC-16 sink failure stops font and resource fallback`` () =
    let doc = Morph.Core.UI.document "sink-failure" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let mutable calls = 0
    let sink = { new IDiagnosticSink with member _.Emit(_) = calls <- calls + 1; failwith "sink failed" }
    use instance = MemoryBackend().TryCreate(doc, [||], diagnosticSink = sink) |> Result.defaultWith (fun error -> failwith error.Code)
    let host = TextHost()
    host.SetFontStatus("primary", FontFailed "missing")
    host.SetFontStatus("fallback", FontReady)
    let text = instance.CreateTextSession(host, { FontId = "primary"; Scale = 1.; WrapWidth = 40. }, fallbackFontId = "fallback")
    match text.Prepare("hello") with
    | Error error -> Assert.Equal("diagnostic-sink-failed", error.Code); Assert.Equal("font", error.Field); Assert.Contains("missing", error.Cause); Assert.Contains("fallback", error.Cause)
    | Ok _ -> failwith "A failed sink must stop fallback."
    Assert.Empty(host.Measurements)
    let resource = instance.Resources
    let ticket = resource.Begin("primary", fallbackId = "fallback")
    match resource.Complete(ticket, ResourceFailure "missing") with
    | ResourceRejected error -> Assert.Equal("diagnostic-sink-failed", error.Code); Assert.Equal("resource", error.Field); Assert.Contains("missing", error.Cause); Assert.Contains("fallback", error.Cause)
    | _ -> failwith "A failed sink must stop resource fallback."
    Assert.Null(resource.CurrentId)
    Assert.Equal(2, calls)

[<Fact>]
let ``GH-46 AC-16 one font fallback delivers multiple ordered warnings`` () =
    let host = TextHost()
    host.SetFontStatus("primary", FontFailed "missing")
    host.SetFontStatus("fallback", FontReady)
    let seen = Collections.Generic.List<ServiceDiagnostic>()
    let sink = { new IDiagnosticSink with member _.Emit(item) = seen.Add(item) }
    let session = TextSession(host, { FontId = "primary"; Scale = 1.; WrapWidth = 40. }, fallbackFontId = "fallback", diagnosticSink = sink)
    session.Prepare("hello") |> Result.defaultWith (fun error -> failwith error.Code) |> ignore
    Assert.Equal<string>([| "font-unavailable"; "font-fallback" |], seen |> Seq.map (fun item -> item.Code) |> Seq.toArray)
    Assert.All(seen, fun item -> Assert.Equal("warning", item.Severity))

[<Fact>]
let ``GH-46 AC-16 second warning failure stops before measuring`` () =
    let host = TextHost()
    host.SetFontStatus("primary", FontFailed "missing")
    host.SetFontStatus("fallback", FontReady)
    let seen = Collections.Generic.List<string>()
    let sink = { new IDiagnosticSink with member _.Emit(item) = seen.Add(item.Code); if item.Code = "font-fallback" then failwith "second failed" }
    let session = TextSession(host, { FontId = "primary"; Scale = 1.; WrapWidth = 40. }, fallbackFontId = "fallback", diagnosticSink = sink)
    match session.Prepare("hello") with
    | Error error -> Assert.Equal("diagnostic-sink-failed", error.Code); Assert.Contains("second failed", error.Cause)
    | Ok _ -> failwith "A failed second warning must stop the operation."
    Assert.Equal<string>([| "font-unavailable"; "font-fallback" |], seen)
    Assert.Empty(host.Measurements)

[<Fact>]
let ``GH-46 AC-16 resource completion rejects cross-thread callback`` () =
    let mutable calls = 0
    let sink = { new IDiagnosticSink with member _.Emit(_) = calls <- calls + 1 }
    use resources = new ResourceSession(CallbackGate(), diagnosticSink = sink)
    let ticket = resources.Begin("primary", fallbackId = "fallback")
    let mutable rejected = false
    let worker = Threading.Thread(Threading.ThreadStart(fun () ->
        try resources.Complete(ticket, ResourceFailure "missing") |> ignore
        with :? InvalidOperationException -> rejected <- true))
    worker.Start()
    worker.Join()
    Assert.True(rejected)
    Assert.Equal(0, calls)
    match resources.Complete(ticket, ResourceFailure "missing") with
    | ResourceRetry _ -> Assert.Equal(1, calls)
    | _ -> failwith "Owner thread must still process the completion."

[<Fact>]
let ``GH-46 AC-16 diagnostic fixture replays observable font fallback`` () =
    use fixture = System.Text.Json.JsonDocument.Parse(IO.File.ReadAllText(IO.Path.Combine(AppContext.BaseDirectory, "backend-diagnostics.json")))
    for testCase in fixture.RootElement.EnumerateArray() do
      if testCase.GetProperty("operation").GetString() = "font-fallback" then
        let host = TextHost()
        let primaryId = testCase.GetProperty("primaryId").GetString()
        let primaryCause = testCase.GetProperty("primaryCause").GetString()
        let fallbackId = testCase.GetProperty("fallbackId").GetString()
        host.SetFontStatus(primaryId, FontFailed primaryCause)
        host.SetFontStatus(fallbackId, FontReady)
        let seen = Collections.Generic.List<ServiceDiagnostic>()
        let mode = testCase.GetProperty("sink").GetString()
        let sink =
            if mode = "none" then None
            else
                Some { new IDiagnosticSink with
                    member _.Emit(item) =
                        seen.Add(item)
                        if (mode = "throw-first" && seen.Count = 1) || (mode = "throw-second" && seen.Count = 2) then failwith "sink failed" }
        let session = TextSession(host, { FontId = primaryId; Scale = 1.; WrapWidth = 40. }, fallbackFontId = fallbackId, ?diagnosticSink = sink)
        let expected = testCase.GetProperty("expectedCode").GetString()
        match session.Prepare(testCase.GetProperty("text").GetString()) with
        | Ok _ -> Assert.Equal("ok", expected)
        | Error diagnostic ->
            Assert.Equal(expected, diagnostic.Code)
            Assert.Equal("font", diagnostic.Field)
            Assert.Equal("error", diagnostic.Severity)
            Assert.Contains(primaryCause, diagnostic.Cause)
            Assert.Contains(fallbackId, diagnostic.Cause)
        Assert.Equal<string>(testCase.GetProperty("emittedCodes").EnumerateArray() |> Seq.map (fun v -> v.GetString()) |> Seq.toArray, seen |> Seq.map (fun item -> item.Code) |> Seq.toArray)
        Assert.All(seen, fun item -> Assert.Equal("warning", item.Severity))
        Assert.Equal(testCase.GetProperty("measured").GetInt32(), host.Measurements.Count)

[<Fact>]
let ``GH-46 AC-16 stale fallback failure and disposed text do not report`` () =
    let document = Morph.Core.UI.document "late-diagnostic" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let mutable calls = 0
    let sink = { new IDiagnosticSink with member _.Emit(_) = calls <- calls + 1 }
    use instance = MemoryBackend().TryCreate(document, [||], diagnosticSink = sink) |> Result.defaultWith (fun error -> failwith error.Code)
    let resource = instance.Resources
    let ticket = resource.Begin("primary", fallbackId = "fallback")
    Assert.True(instance.Replace(document))
    Assert.Equal(ResourceIgnored, resource.Complete(ticket, ResourceFailure "late"))
    let host = TextHost()
    host.SetFontStatus("primary", FontFailed "missing")
    host.SetFontStatus("fallback", FontReady)
    let text = instance.CreateTextSession(host, { FontId = "primary"; Scale = 1.; WrapWidth = 40. }, fallbackFontId = "fallback")
    (instance :> IDisposable).Dispose()
    Assert.Throws<ObjectDisposedException>(fun () -> text.Prepare("hello") |> ignore) |> ignore
    Assert.Equal(0, calls)

[<Fact>]
let ``GH-46 AC-16 font fallback warnings repeat per preparation`` () =
    let host = TextHost()
    host.SetFontStatus("primary", FontFailed "missing")
    host.SetFontStatus("fallback", FontReady)
    let seen = Collections.Generic.List<string>()
    let sink = { new IDiagnosticSink with member _.Emit(item) = seen.Add(item.Code) }
    let session = TextSession(host, { FontId = "primary"; Scale = 1.; WrapWidth = 40. }, fallbackFontId = "fallback", diagnosticSink = sink)
    for _ in 1..2 do session.Prepare("hello") |> Result.defaultWith (fun error -> failwith error.Code) |> ignore
    Assert.Equal<string>([| "font-unavailable"; "font-fallback"; "font-unavailable"; "font-fallback" |], seen)

[<Fact>]
let ``GH-46 AC-16 diagnostic fixture replays resource completion fallback`` () =
    use fixture = System.Text.Json.JsonDocument.Parse(IO.File.ReadAllText(IO.Path.Combine(AppContext.BaseDirectory, "backend-diagnostics.json")))
    for testCase in fixture.RootElement.EnumerateArray() do
      if testCase.GetProperty("operation").GetString() = "resource-fallback" then
        let seen = Collections.Generic.List<ServiceDiagnostic>()
        let mode = testCase.GetProperty("sink").GetString()
        let sink =
            if mode = "none" then None
            else
                Some { new IDiagnosticSink with
                    member _.Emit(item) =
                        seen.Add(item)
                        if mode = "throw-first" then failwith "sink failed" }
        let document = Morph.Core.UI.document "resource-fixture" 100. 80. (Morph.Core.UI.panel 100. 80. [])
        use instance = MemoryBackend().TryCreate(document, [||], ?diagnosticSink = sink) |> Result.defaultWith (fun error -> failwith error.Code)
        let resource = instance.Resources
        let fallbackId = testCase.GetProperty("fallbackId").GetString()
        let primaryCause = testCase.GetProperty("primaryCause").GetString()
        let ticket = resource.Begin(testCase.GetProperty("primaryId").GetString(), fallbackId = fallbackId)
        if testCase.GetProperty("stale").GetBoolean() then Assert.True(instance.Replace(document))
        let expected = testCase.GetProperty("expectedCode").GetString()
        let mutable started = 0
        match resource.Complete(ticket, ResourceFailure primaryCause) with
        | ResourceRetry retry ->
            Assert.Equal("retry", expected)
            Assert.Equal(fallbackId, retry.Id)
            started <- 1
        | ResourceIgnored -> Assert.Equal("ignored", expected)
        | ResourceRejected error ->
            Assert.Equal(expected, error.Code)
            Assert.Equal("error", error.Severity)
            Assert.Equal("resource", error.Field)
            Assert.Contains(primaryCause, error.Cause)
            Assert.Contains(fallbackId, error.Cause)
        | _ -> failwith "Unexpected resource completion."
        Assert.Equal(testCase.GetProperty("started").GetInt32(), started)
        Assert.Equal<string>(testCase.GetProperty("emittedCodes").EnumerateArray() |> Seq.map (fun v -> v.GetString()) |> Seq.toArray, seen |> Seq.map (fun item -> item.Code) |> Seq.toArray)
        Assert.All(seen, fun item -> Assert.Equal("warning", item.Severity))

[<Fact>]
let ``GH-46 AC-4 input is an optional interface instead of a base requirement`` () =
    let baseType = typeof<IBackendInstance>
    Assert.Null(baseType.GetMethod("TryClickAt"))
    Assert.Null(baseType.GetMethod("TryKeyDown"))
    let input = baseType.Assembly.GetType("Morph.Core.Backend.IBackendInput")
    Assert.True(not (isNull input), "The optional input interface is missing.")
    Assert.False(input.IsAssignableFrom(baseType), "Input must not be required of every instance.")

[<Fact>]
let ``GH-46 AC-4 memory instance exposes negotiated input`` () =
    let document = Morph.Core.UI.document "optional-input" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    use instance = MemoryBackend().Create(document)
    Assert.True((box instance :? IBackendInput), "Memory instance must implement optional input.")

[<Fact>]
let ``GH-46 AC-4 batch input preserves state when output buffer is too small`` () =
    let document = Morph.Core.UI.document "batch" 100. 80. (Morph.Core.UI.panel 100. 80. [Morph.Core.UI.button 50. 30. "Go" "activate"])
    use instance = MemoryBackend().Create(document)
    let input = box instance :?> IBackendInput
    let actions = [| BackendInput.PointerClick(1., 1.); BackendInput.KeyDown("Enter") |]
    let shortBuffer = [| BackendEvent("sentinel", "unchanged") |]
    let mutable count = 0
    let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
    Assert.False(input.TryDispatch(ReadOnlySpan<BackendInput>(actions), Span<BackendEvent>(shortBuffer), &count, &diagnostic))
    Assert.Equal("buffer-too-small", diagnostic.Code)
    Assert.Equal(2, count)
    Assert.Equal("sentinel", shortBuffer[0].Id)
    Assert.Null(input.FocusedId)
    let output = Array.zeroCreate<BackendEvent> count
    Assert.True(input.TryDispatch(ReadOnlySpan<BackendInput>(actions), Span<BackendEvent>(output), &count, &diagnostic))
    Assert.Equal(2, count)
    Assert.Equal<string>([| document.root.children.Head.id; document.root.children.Head.id |], output |> Array.map (fun item -> item.Id))
    Assert.Equal<string>([| "activate"; "activate" |], output |> Array.map (fun item -> item.Event))
    Assert.Equal(document.root.children.Head.id, input.FocusedId)

[<Fact>]
let ``GH-46 AC-4 memory replays optional input fixture`` () =
    use fixture = System.Text.Json.JsonDocument.Parse(IO.File.ReadAllText(IO.Path.Combine(AppContext.BaseDirectory, "backend-input.json")))
    let source = Morph.Core.UI.document "input-fixture" 100. 80. (Morph.Core.UI.panel 100. 80. [Morph.Core.UI.button 50. 30. "Go" "activate"])
    let child = { source.root.children.Head with id = "button" }
    let document = { source with root = { source.root with children = [child] } }
    let coordinate (value: System.Text.Json.JsonElement) =
        if value.ValueKind = System.Text.Json.JsonValueKind.String then
            if value.GetString() = "NaN" then Double.NaN else Double.PositiveInfinity
        else value.GetDouble()
    for testCase in fixture.RootElement.EnumerateArray() do
        let mutable property = Unchecked.defaultof<System.Text.Json.JsonElement>
        let pointer = if testCase.TryGetProperty("pointerAvailable", &property) then property.GetBoolean() else true
        let keyboard = if testCase.TryGetProperty("keyboardAvailable", &property) then property.GetBoolean() else true
        use instance = new MemoryInstance(document, pointerAvailable = pointer, keyboardAvailable = keyboard)
        let input = box instance :?> IBackendInput
        Assert.Equal(pointer, input.Supports(BackendCapabilities.Pointer))
        Assert.Equal(keyboard, input.Supports(BackendCapabilities.KeyboardActivate))
        Assert.Equal(keyboard, input.SupportsKey("Enter"))
        Assert.False(input.SupportsKey("Escape"))
        Assert.False(input.SupportsKey(null))
        Assert.False(input.Supports(BackendCapability(BackendCapabilities.Pointer.Name, 2)))
        Assert.False(input.Supports(Unchecked.defaultof<BackendCapability>))
        let actions = [| for item in testCase.GetProperty("actions").EnumerateArray() ->
                            match item.GetProperty("kind").GetString() with
                            | "pointer" -> BackendInput.PointerClick(coordinate (item.GetProperty("x")), coordinate (item.GetProperty("y")))
                            | "key" -> BackendInput.KeyDown(item.GetProperty("key").GetString())
                            | _ -> Unchecked.defaultof<BackendInput> |]
        let output = Array.create (testCase.GetProperty("capacity").GetInt32()) (BackendEvent("sentinel", "unchanged"))
        let mutable count = -1
        let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
        let ok = input.TryDispatch(ReadOnlySpan<BackendInput>(actions), Span<BackendEvent>(output), &count, &diagnostic)
        let expected = testCase.GetProperty("result").GetString()
        Assert.Equal((expected = "ok"), ok)
        Assert.Equal(testCase.GetProperty("count").GetInt32(), count)
        if not ok then
            Assert.Equal(expected, diagnostic.Code)
            Assert.Equal("error", diagnostic.Severity)
            Assert.Equal(testCase.GetProperty("field").GetString(), diagnostic.Field)
            Assert.Contains(testCase.GetProperty("cause").GetString(), diagnostic.Cause)
            let mutable index = Unchecked.defaultof<System.Text.Json.JsonElement>
            if testCase.TryGetProperty("failureIndex", &index) then
                Assert.EndsWith(sprintf " (input[%d])" (index.GetInt32()), diagnostic.Cause)
            if expected = "unsupported-key" then Assert.Equal(sprintf "Unsupported key. (input[%d])" (index.GetInt32()), diagnostic.Cause)
            for item in output do Assert.Equal("sentinel", item.Id)
        else
            let expectedEvents = testCase.GetProperty("events").EnumerateArray() |> Seq.toArray
            Assert.Equal(count, expectedEvents.Length)
            for i in count..output.Length-1 do Assert.Equal("sentinel", output[i].Id)
            for i in 0..count-1 do
                Assert.Equal(expectedEvents[i].GetProperty("id").GetString(), output[i].Id)
                Assert.Equal(expectedEvents[i].GetProperty("event").GetString(), output[i].Event)
        let focusJson = testCase.GetProperty("focus")
        let expectedFocus = if focusJson.ValueKind = System.Text.Json.JsonValueKind.Null then null else focusJson.GetString()
        Assert.Equal(expectedFocus, input.FocusedId)

[<Fact>]
let ``GH-46 AC-4 input failures reach negotiated diagnostic sink`` () =
    let document = Morph.Core.UI.document "input-diagnostic" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let seen = Collections.Generic.List<ServiceDiagnostic>()
    let sink = { new IDiagnosticSink with member _.Emit(item) = seen.Add(item) }
    use instance = MemoryBackend().TryCreate(document, [||], diagnosticSink = sink) |> Result.defaultWith (fun error -> failwith error.Code)
    let input = box instance :?> IBackendInput
    let actions = [| BackendInput.KeyDown("Escape") |]
    let output = Array.zeroCreate<BackendEvent> 1
    let mutable count = -1
    let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
    Assert.False(input.TryDispatch(ReadOnlySpan<BackendInput>(actions), Span<BackendEvent>(output), &count, &diagnostic))
    Assert.Equal("unsupported-key", diagnostic.Code)
    Assert.Single(seen) |> ignore
    Assert.Equal(diagnostic.Code, seen[0].Code)

[<Fact>]
let ``GH-46 AC-4 input kind has a named public enum`` () =
    let kind = typeof<BackendInput>.GetProperty("Kind").PropertyType
    Assert.True(kind.IsEnum, "Input kinds must have named values.")
    Assert.Contains("PointerClick", Enum.GetNames(kind))
    Assert.Contains("KeyDown", Enum.GetNames(kind))

[<Fact>]
let ``GH-46 AC-4 input sink failure preserves focus and event buffer`` () =
    let document = Morph.Core.UI.document "input-sink" 100. 80. (Morph.Core.UI.panel 100. 80. [Morph.Core.UI.button 50. 30. "Go" "activate"])
    let mutable current: IBackendInput option = None
    let mutable blocked = false
    let sink =
        { new IDiagnosticSink with
            member _.Emit(_) =
                try current.Value.FocusedId |> ignore
                with :? InvalidOperationException -> blocked <- true
                failwith "sink failed" }
    use instance = MemoryBackend().TryCreate(document, [||], diagnosticSink = sink) |> Result.defaultWith (fun error -> failwith error.Code)
    let input = box instance :?> IBackendInput
    current <- Some input
    let mutable count = 0
    let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
    let output = Array.create 1 (BackendEvent("sentinel", "unchanged"))
    let hit = [| BackendInput.PointerClick(1., 1.) |]
    Assert.True(input.TryDispatch(ReadOnlySpan<BackendInput>(hit), Span<BackendEvent>(output), &count, &diagnostic))
    let previousFocus = input.FocusedId
    output[0] <- BackendEvent("sentinel", "unchanged")
    let unsupported = [| BackendInput.PointerClick(99., 79.); BackendInput.KeyDown("Escape") |]
    Assert.False(input.TryDispatch(ReadOnlySpan<BackendInput>(unsupported), Span<BackendEvent>(output), &count, &diagnostic))
    Assert.Equal("unsupported-key", diagnostic.Code)
    Assert.Contains("sink failed", diagnostic.Cause)
    Assert.True(blocked)
    Assert.Equal(previousFocus, input.FocusedId)
    Assert.Equal("sentinel", output[0].Id)
    Assert.Equal(0, count)

[<Fact>]
let ``GH-46 AC-4 input focus survives rejected replacement and ends on disposal`` () =
    let document = Morph.Core.UI.document "input-lifetime" 100. 80. (Morph.Core.UI.panel 100. 80. [Morph.Core.UI.button 50. 30. "Go" "activate"])
    use instance = MemoryBackend().Create(document)
    let input = box instance :?> IBackendInput
    let actions = [| BackendInput.PointerClick(1., 1.) |]
    let output = Array.zeroCreate<BackendEvent> 1
    let mutable count = 0
    let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
    Assert.True(input.TryDispatch(ReadOnlySpan<BackendInput>(actions), Span<BackendEvent>(output), &count, &diagnostic))
    let focus = input.FocusedId
    match instance.TryReplace({ document with version = 99 }) with Error _ -> () | Ok () -> failwith "Invalid replacement succeeded."
    Assert.Equal(focus, input.FocusedId)
    match instance.TryReplace(document) with Ok () -> () | Error error -> failwith error.Code
    Assert.Null(input.FocusedId)
    Assert.True(input.TryDispatch(ReadOnlySpan<BackendInput>(actions), Span<BackendEvent>(output), &count, &diagnostic))
    let mutable wrongThreadRejected = false
    let worker = Threading.Thread(Threading.ThreadStart(fun () ->
        try input.FocusedId |> ignore
        with :? InvalidOperationException -> wrongThreadRejected <- true))
    worker.Start(); worker.Join()
    Assert.True(wrongThreadRejected)
    (instance :> IDisposable).Dispose()
    Assert.Throws<ObjectDisposedException>(fun () -> input.FocusedId |> ignore) |> ignore
    let untouched = [| BackendEvent("sentinel", "unchanged") |]
    Assert.Throws<ObjectDisposedException>(fun () ->
        let mutable written = -1
        let mutable error = Unchecked.defaultof<BackendDiagnostic>
        input.TryDispatch(ReadOnlySpan<BackendInput>(actions), Span<BackendEvent>(untouched), &written, &error) |> ignore) |> ignore
    Assert.Equal("sentinel", untouched[0].Id)

[<Fact>]
let ``GH-46 AC-4 input exposes kind and key queries`` () =
    let input = typeof<IBackendInput>
    Assert.NotNull(input.GetMethod("Supports"))
    Assert.NotNull(input.GetMethod("SupportsKey"))

[<Fact>]
let ``GH-46 AC-4 memory supports partial input capabilities`` () =
    let constructor = typeof<MemoryInstance>.GetConstructors() |> Array.tryFind (fun c -> c.GetParameters().Length = 4)
    Assert.True(constructor.IsSome, "Partial input capabilities must be configurable for conformance tests.")

[<Fact>]
let ``GH-46 AC-4 internal input honors unavailable capability and rejects invalid pointer`` () =
    let document = Morph.Core.UI.document "input" 100. 80. (Morph.Core.UI.panel 100. 80. [Morph.Core.UI.button 50. 30. "Go" "activate"])
    use noKeyboard = new MemoryInstance(document, keyboardAvailable = false)
    noKeyboard.ClickAt(1., 1.) |> ignore
    match noKeyboard.KeyDown("Enter") with
    | Unsupported error -> Assert.Equal("unsupported-capability", error.Code)
    | _ -> failwith "Unavailable keyboard must be rejected."
    use noPointer = new MemoryInstance(document, pointerAvailable = false)
    let pointerError = Assert.Throws<InputFailureException>(Action(fun () -> noPointer.ClickAt(1., 1.) |> ignore))
    Assert.Equal("unsupported-capability", pointerError.Diagnostic.Code)
    use available = new MemoryInstance(document)
    available.ClickAt(1., 1.) |> ignore
    let coordinateError = Assert.Throws<InputFailureException>(Action(fun () -> available.ClickAt(Double.NaN, 1.) |> ignore))
    Assert.Equal("invalid-input", coordinateError.Diagnostic.Code)
    Assert.Equal(document.root.children.Head.id, available.FocusedId)

[<Fact>]
let ``GH-46 AC-12 render command exposes immutable semantic values and named factories`` () =
    let assembly = typeof<IBackend>.Assembly
    for name in [| "BackendRect"; "BackendImageSlice"; "BackendRenderImage"; "BackendRenderText"; "BackendRenderCommand" |] do
        let item = assembly.GetType("Morph.Core.Backend." + name)
        Assert.True(not (isNull item), name + " must exist.")
        Assert.True(item.IsValueType, name + " must be a value type.")
        Assert.NotNull(item.GetMethod("Create"))
        Assert.Empty(item.GetConstructors())
        let fields = item.GetFields(Reflection.BindingFlags.Instance ||| Reflection.BindingFlags.Public ||| Reflection.BindingFlags.NonPublic)
        Assert.NotEmpty(fields)
        Assert.True(item.IsDefined(typeof<System.Runtime.CompilerServices.IsReadOnlyAttribute>, false), name + " must be a readonly value type.")
        for field in fields do Assert.False(field.IsPublic, field.Name + " must not be publicly writable.")
        for property in item.GetProperties() do Assert.False(property.CanWrite, property.Name + " must be immutable.")

[<Fact>]
let ``GH-46 AC-3 memory submits semantic render values with alpha and slice`` () =
    let root = Morph.Core.UI.panel 100. 80. [] |> Morph.Core.UI.background "#10203080" |> Morph.Core.UI.image "art.png" |> Morph.Core.UI.tint "#80ffffff" |> Morph.Core.UI.slice (1., 2., 3., 4.)
    let document = Morph.Core.UI.document "render" 100. 80. root
    use instance = MemoryBackend().Create(document)
    let mutable observed = Array.empty<BackendRenderCommand>
    let sink = { new IBackendRenderSink with member _.Submit(commands) = observed <- commands.ToArray() }
    instance.SubmitFrame(sink)
    Assert.Single(observed) |> ignore
    let command = observed[0]
    Assert.Equal(100., command.Bounds.Width)
    Assert.Equal(80., command.Clip.Height)
    Assert.Equal("#10203080", command.Background)
    Assert.Equal("art.png", command.Image.Source)
    Assert.Equal("#80ffffff", command.Image.Tint)
    Assert.True(command.Image.Slice.HasValue)
    Assert.Equal(4., command.Image.Slice.Value.Bottom)

[<Fact>]
let ``GH-46 AC-3 memory replays render and alpha fixture`` () =
    use fixture = System.Text.Json.JsonDocument.Parse(IO.File.ReadAllText(IO.Path.Combine(AppContext.BaseDirectory, "backend-render.json")))
    for testCase in fixture.RootElement.EnumerateArray() do
        let getString (name: string) = testCase.GetProperty(name).GetString()
        let background, image, tint, color = getString "background", getString "image", getString "tint", getString "color"
        let sliceJson = testCase.GetProperty("slice")
        let slice = if sliceJson.ValueKind = System.Text.Json.JsonValueKind.Null then null else sliceJson.EnumerateArray() |> Seq.map (fun x -> x.GetDouble()) |> Seq.toArray
        let root = Morph.Core.UI.panel 100. 80. []
        let mutable extra = Unchecked.defaultof<System.Text.Json.JsonElement>
        let hasExtra = testCase.TryGetProperty("extra", &extra)
        let mutable property = Unchecked.defaultof<System.Text.Json.JsonElement>
        let has (name: string) = hasExtra && extra.TryGetProperty(name, &property)
        let clip = has "clip" && property.GetBoolean()
        let fontSize = if has "fontSize" then Nullable(property.GetDouble()) else Nullable()
        let textAlign = if has "textAlign" then property.GetString() else null
        let verticalAlign = if has "verticalAlign" then property.GetString() else null
        let binding: Morph.Core.Binding = if has "bind" then { text = property.GetString(); width = null; visible = null; image = null } else Unchecked.defaultof<_>
        let events: Morph.Core.Events = if has "event" then { click = property.GetString() } else Unchecked.defaultof<_>
        let text = if has "text" then property.GetString() else null
        let icon = if has "icon" then property.GetString() else null
        let style = { root.style with background = background; image = image; imageTint = tint; imageSlice = slice; color = color; clip = clip; fontSize = fontSize; textAlign = textAlign; verticalAlign = verticalAlign }
        let document = Morph.Core.UI.document "fixture" 100. 80. { root with style = style; bind = binding; events = events; text = text; icon = icon }
        use instance = MemoryBackend().Create(document)
        let mutable commands = Array.empty<BackendRenderCommand>
        let sink = { new IBackendRenderSink with member _.Submit(batch) = commands <- batch.ToArray() }
        instance.SubmitFrame(sink)
        Assert.Single(commands) |> ignore
        let command = commands[0]
        Assert.Equal("panel", command.Kind)
        Assert.Equal(100., command.Bounds.Width)
        Assert.Equal(80., command.Clip.Height)
        Assert.True(command.Visible)
        Assert.Equal(background, command.Background)
        Assert.Equal(image, command.Image.Source)
        Assert.Equal(tint, command.Image.Tint)
        Assert.Equal(color, command.Text.Color)
        Assert.Equal(not (isNull slice), command.Image.Slice.HasValue)
        if not (isNull slice) then
            let borders = command.Image.Slice.Value
            Assert.Equal<float>(slice, [|borders.Left; borders.Top; borders.Right; borders.Bottom|])

[<Fact>]
let ``GH-46 AC-3 semantic frames retain order clip visibility and reject sink reentrancy`` () =
    let child = Morph.Core.UI.panel 20. 20. [] |> Morph.Core.UI.named "child" |> Morph.Core.UI.position 90. 70. |> Morph.Core.UI.clip |> Morph.Core.UI.bindVisible "show"
    let document = Morph.Core.UI.document "clip" 100. 80. (Morph.Core.UI.panel 100. 80. [child])
    use instance = MemoryBackend().Create(document)
    instance.SetState("show", "false")
    let mutable commands = Array.empty<BackendRenderCommand>
    let mutable rejected = false
    let sink =
        { new IBackendRenderSink with
            member _.Submit(batch) =
                commands <- batch.ToArray()
                try instance.SetState("show", "true") with :? InvalidOperationException -> rejected <- true }
    instance.SubmitFrame(sink)
    Assert.True(rejected)
    Assert.Equal<string>([| document.root.id; document.root.children.Head.id |], commands |> Array.map (fun command -> command.NodeId))
    Assert.False(commands[1].Visible)
    Assert.Equal((90., 70., 10., 10.), (commands[1].Clip.X, commands[1].Clip.Y, commands[1].Clip.Width, commands[1].Clip.Height))
    Assert.Equal("false", instance.GetState("show"))

[<Fact>]
let ``GH-46 AC-12 render factories reject invalid values`` () =
    Assert.Throws<ArgumentException>(Action(fun () -> BackendRect.Create(Double.NaN, 0., 1., 1.) |> ignore)) |> ignore
    Assert.Throws<ArgumentException>(Action(fun () -> BackendRect.Create(0., 0., -1., 1.) |> ignore)) |> ignore
    Assert.Throws<ArgumentException>(Action(fun () -> BackendRect.Create(0., Double.PositiveInfinity, 1., 1.) |> ignore)) |> ignore
    Assert.Throws<ArgumentException>(Action(fun () -> BackendImageSlice.Create(0., 0.5, 0., 0.) |> ignore)) |> ignore
    Assert.Throws<ArgumentException>(Action(fun () -> BackendImageSlice.Create(-1., 0., 0., 0.) |> ignore)) |> ignore
    Assert.Throws<ArgumentException>(Action(fun () -> BackendRenderImage.Create(null, "red", Nullable()) |> ignore)) |> ignore
    Assert.Throws<ArgumentException>(Action(fun () -> BackendRenderText.Create(null, null, null, Nullable(-1.), null, null) |> ignore)) |> ignore
    Assert.Throws<ArgumentException>(Action(fun () -> BackendRenderText.Create(null, null, "#12gg00", Nullable(), null, null) |> ignore)) |> ignore
    Assert.Throws<ArgumentException>(Action(fun () -> BackendRenderText.Create(null, null, null, Nullable(), "wrong", null) |> ignore)) |> ignore
    Assert.Throws<ArgumentException>(Action(fun () -> BackendRenderCommand.Create(null, "panel", BackendRect.Create(0., 0., 1., 1.), BackendRect.Create(0., 0., 1., 1.), true, null, Unchecked.defaultof<BackendRenderImage>, Unchecked.defaultof<BackendRenderText>) |> ignore)) |> ignore
    let empty = Unchecked.defaultof<BackendRenderCommand>
    Assert.Null(empty.NodeId)

[<Fact>]
let ``GH-46 AC-3 render sink failure propagates and releases reentrancy guard`` () =
    let document = Morph.Core.UI.document "sink" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    use instance = MemoryBackend().Create(document)
    let sink = { new IBackendRenderSink with member _.Submit(_) = invalidOp "host failed" }
    let error = Assert.Throws<InvalidOperationException>(Action(fun () -> instance.SubmitFrame(sink)))
    Assert.Equal("host failed", error.Message)
    instance.SetState("score", "7")
    Assert.Equal("7", instance.GetState("score"))

[<Fact>]
let ``GH-46 AC-1 AC-3 overflow geometry is rejected before frame submission`` () =
    let document = Morph.Core.UI.document "finite" 100. 80. (Morph.Core.UI.panel 100. 80. [Morph.Core.UI.panel 10. 10. []])
    let root = document.root
    let child = root.children.Head
    let childAt x y = { child with layout = { child.layout with x = x; y = y } }
    let cases =
        [ { root with layout = { root.layout with x = 1e308 }; children = [childAt 1e308 0.] }, "layout.x"
          { root with layout = { root.layout with y = -1e308 }; children = [childAt 0. -1e308] }, "layout.y"
          { root with layout = { root.layout with x = 1e308; width = 1e308 } }, "layout.width"
          { root with layout = { root.layout with y = 1e308; height = 1e308 } }, "layout.height" ]
    use current = MemoryBackend().Create(document)
    current.SetState("value", "before")
    for invalidRoot, field in cases do
        let candidate = { document with root = invalidRoot }
        match MemoryBackend().TryCreate(candidate, [||]) with
        | Error error -> Assert.Equal("invalid-document", error.Code); Assert.Equal(field, error.Field)
        | Ok instance -> (instance :> IDisposable).Dispose(); failwithf "Overflow %s was accepted at creation." field
        match current.TryReplace(candidate) with
        | Error error -> Assert.Equal("invalid-document", error.Code); Assert.Equal(field, error.Field)
        | Ok () -> failwithf "Overflow %s was accepted at replacement." field
        Assert.Equal("before", current.GetState("value"))
    let mutable submitted = false
    let sink = { new IBackendRenderSink with member _.Submit(_) = submitted <- true }
    current.SubmitFrame(sink)
    Assert.True(submitted)

[<Fact>]
let ``GH-46 AC-12 rectangle factory rejects nonfinite far edges`` () =
    Assert.Throws<ArgumentException>(Action(fun () -> BackendRect.Create(1e308, 0., 1e308, 1.) |> ignore)) |> ignore
    Assert.Throws<ArgumentException>(Action(fun () -> BackendRect.Create(0., 1e308, 1., 1e308) |> ignore)) |> ignore

[<Fact>]
let ``GH-46 AC-11 memory backend implements the public runtime and diagnostics contracts`` () =
    let adapterType = typeof<InMemoryBackend>
    Assert.True(adapterType.IsPublic, "The adapter must be available to package consumers.")
    Assert.True(typeof<IBackendWithDiagnostics>.IsAssignableFrom(adapterType))
    let backend = InMemoryBackend() :> IBackendWithDiagnostics
    let document = Morph.Core.UI.document "public-memory" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let mutable instance = Unchecked.defaultof<IBackendInstance>
    let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
    let observed = Collections.Generic.List<BackendDiagnostic>()
    let sink = { new IBackendDiagnosticSink with member _.Emit(value) = observed.Add(value) }
    Assert.True(backend.TryCreateWithDiagnostics(document, [| BackendCapabilities.Render |], sink, &instance, &diagnostic))
    use instance = instance
    Assert.True(instance :? IBackendInput)
    instance.SetState("score", "7")
    let mutable count = 0
    let renderer = { new IBackendRenderSink with member _.Submit(commands) = count <- commands.Length }
    instance.SubmitFrame(renderer)
    Assert.Equal(1, count)
    Assert.False(instance.TryReplace(Unchecked.defaultof<Morph.Core.Document>, &diagnostic))
    Assert.Equal("invalid-document", diagnostic.Code)
    Assert.Equal("invalid-document", observed[0].Code)
    Assert.Equal("7", instance.GetState("score"))

[<Fact>]
let ``GH-46 AC-11 public memory backend reports creation failure and isolates instances`` () =
    let backend = InMemoryBackend() :> IBackendWithDiagnostics
    let document = Morph.Core.UI.document "memory-public" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let observed = Collections.Generic.List<BackendDiagnostic>()
    let sink = { new IBackendDiagnosticSink with member _.Emit(value) = observed.Add(value); failwith "sink failed" }
    let mutable instance = Unchecked.defaultof<IBackendInstance>
    let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
    Assert.False(backend.TryCreateWithDiagnostics({ document with version = 99 }, [||], sink, &instance, &diagnostic))
    Assert.True(isNull (box instance))
    Assert.Equal("unsupported-version", diagnostic.Code)
    Assert.Equal("version", diagnostic.Field)
    Assert.Contains("99", diagnostic.Cause)
    Assert.Contains("sink failed", diagnostic.Cause)
    Assert.Single(observed) |> ignore
    let plain = backend :> IBackend
    let mutable left = Unchecked.defaultof<IBackendInstance>
    let mutable right = Unchecked.defaultof<IBackendInstance>
    Assert.True(plain.TryCreate(document, [||], &left, &diagnostic))
    Assert.True(isNull (box diagnostic))
    Assert.True(plain.TryCreate(document, [| BackendCapabilities.Pointer; BackendCapabilities.KeyboardActivate |], &right, &diagnostic))
    left.SetState("score", "left")
    right.SetState("score", "right")
    Assert.Equal("left", left.GetState("score"))
    Assert.Equal("right", right.GetState("score"))
    left.Dispose()
    left.Dispose()
    Assert.Throws<ObjectDisposedException>(fun () -> left.GetState("score") |> ignore) |> ignore
    Assert.Equal("right", right.GetState("score"))
    let mutable wrongThreadRejected = false
    let worker = Threading.Thread(Threading.ThreadStart(fun () ->
        try right.GetState("score") |> ignore
        with :? InvalidOperationException -> wrongThreadRejected <- true))
    worker.Start()
    worker.Join()
    Assert.True(wrongThreadRejected)
    right.Dispose()

[<Fact>]
let ``GH-46 AC-11 public memory adapter rejects callback reentry`` () =
    let backend = InMemoryBackend() :> IBackendWithDiagnostics
    let document = Morph.Core.UI.document "memory-guard" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let mutable instance = Unchecked.defaultof<IBackendInstance>
    let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
    let mutable blocked = false
    let sink =
        { new IBackendDiagnosticSink with
            member _.Emit(_) =
                try instance.SetState("score", "changed")
                with :? InvalidOperationException -> blocked <- true }
    Assert.True(backend.TryCreateWithDiagnostics(document, [||], sink, &instance, &diagnostic))
    use instance = instance
    instance.SetState("score", "old")
    Assert.False(instance.TryReplace(Unchecked.defaultof<Morph.Core.Document>, &diagnostic))
    Assert.Equal("invalid-document", diagnostic.Code)
    Assert.Equal("document", diagnostic.Field)
    Assert.True(blocked)
    Assert.Equal("old", instance.GetState("score"))

[<Fact>]
let ``GH-46 AC-11 public memory adapter returns capability failures without an instance`` () =
    let backend = InMemoryBackend() :> IBackend
    let document = Morph.Core.UI.document "memory-capabilities" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let mutable instance = Unchecked.defaultof<IBackendInstance>
    let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
    Assert.False(backend.TryCreate(document, null, &instance, &diagnostic))
    Assert.True(isNull (box instance))
    Assert.Equal("invalid-capabilities", diagnostic.Code)
    Assert.Equal("capability", diagnostic.Field)
    Assert.False(backend.TryCreate(document, [| BackendCapability("ext.example.missing", 1) |], &instance, &diagnostic))
    Assert.True(isNull (box instance))
    Assert.Equal("unsupported-capability", diagnostic.Code)
    Assert.Equal("ext.example.missing", diagnostic.Cause)
    Assert.False(backend.TryCreate(document, [| BackendCapability(BackendCapabilities.Pointer.Name, 2) |], &instance, &diagnostic))
    Assert.True(isNull (box instance))
    Assert.Equal("unsupported-capability-version", diagnostic.Code)
    Assert.Equal("morph.pointer@2", diagnostic.Cause)

[<Fact>]
let ``GH-46 AC-11 public memory adapter propagates fatal sink failures`` () =
    let backend = InMemoryBackend() :> IBackendWithDiagnostics
    let document = Morph.Core.UI.document "fatal-sink" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let sink = { new IBackendDiagnosticSink with member _.Emit(_) = raise (OutOfMemoryException("simulated")) }
    let mutable instance = Unchecked.defaultof<IBackendInstance>
    let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
    Assert.Throws<OutOfMemoryException>(fun () -> backend.TryCreateWithDiagnostics({ document with version = 99 }, [||], sink, &instance, &diagnostic) |> ignore) |> ignore
    Assert.True(backend.TryCreateWithDiagnostics(document, [||], sink, &instance, &diagnostic))
    use instance = instance
    instance.SetState("score", "before")
    Assert.Throws<OutOfMemoryException>(fun () -> instance.TryReplace(Unchecked.defaultof<Morph.Core.Document>, &diagnostic) |> ignore) |> ignore
    Assert.Equal("before", instance.GetState("score"))

[<Fact>]
let ``GH-46 AC-11 public memory adapter replays supported input fixture`` () =
    use fixture = System.Text.Json.JsonDocument.Parse(IO.File.ReadAllText(IO.Path.Combine(AppContext.BaseDirectory, "backend-input.json")))
    let source = Morph.Core.UI.document "input-fixture" 100. 80. (Morph.Core.UI.panel 100. 80. [Morph.Core.UI.button 50. 30. "Go" "activate"])
    let child = { source.root.children.Head with id = "button" }
    let document = { source with root = { source.root with children = [child] } }
    let coordinate (value: System.Text.Json.JsonElement) =
        if value.ValueKind = System.Text.Json.JsonValueKind.String then
            if value.GetString() = "NaN" then Double.NaN else Double.PositiveInfinity
        else value.GetDouble()
    let cases = fixture.RootElement.EnumerateArray() |> Seq.toArray
    let supported (testCase: System.Text.Json.JsonElement) =
        let mutable property = Unchecked.defaultof<System.Text.Json.JsonElement>
        let pointer = if testCase.TryGetProperty("pointerAvailable", &property) then property.GetBoolean() else true
        let keyboard = if testCase.TryGetProperty("keyboardAvailable", &property) then property.GetBoolean() else true
        pointer && keyboard
    let skipped = cases |> Array.filter (supported >> not) |> Array.map (fun item -> item.GetProperty("id").GetString())
    Assert.Equal<string>([| "pointer-unavailable"; "keyboard-unavailable"; "partial-atomic-after-click" |], skipped)
    let backend = InMemoryBackend() :> IBackend
    for testCase in cases |> Array.filter supported do
        let mutable property = Unchecked.defaultof<System.Text.Json.JsonElement>
        let pointer = if testCase.TryGetProperty("pointerAvailable", &property) then property.GetBoolean() else true
        let keyboard = if testCase.TryGetProperty("keyboardAvailable", &property) then property.GetBoolean() else true
        let mutable created = Unchecked.defaultof<IBackendInstance>
        let mutable creationDiagnostic = Unchecked.defaultof<BackendDiagnostic>
        Assert.True(backend.TryCreate(document, [| BackendCapabilities.Pointer; BackendCapabilities.KeyboardActivate |], &created, &creationDiagnostic))
        Assert.Null(creationDiagnostic)
        use instance = created
        let input = instance :?> IBackendInput
        Assert.Equal(pointer, input.Supports(BackendCapabilities.Pointer))
        Assert.Equal(keyboard, input.Supports(BackendCapabilities.KeyboardActivate))
        Assert.Equal(keyboard, input.SupportsKey("Enter"))
        Assert.False(input.SupportsKey("Escape"))
        Assert.False(input.SupportsKey(null))
        Assert.False(input.Supports(BackendCapability(BackendCapabilities.Pointer.Name, 2)))
        Assert.False(input.Supports(Unchecked.defaultof<BackendCapability>))
        let actions = [| for item in testCase.GetProperty("actions").EnumerateArray() ->
                            match item.GetProperty("kind").GetString() with
                            | "pointer" -> BackendInput.PointerClick(coordinate (item.GetProperty("x")), coordinate (item.GetProperty("y")))
                            | "key" -> BackendInput.KeyDown(item.GetProperty("key").GetString())
                            | _ -> Unchecked.defaultof<BackendInput> |]
        let output = Array.create (testCase.GetProperty("capacity").GetInt32()) (BackendEvent("sentinel", "unchanged"))
        let mutable count = -1
        let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
        let ok = input.TryDispatch(ReadOnlySpan<BackendInput>(actions), Span<BackendEvent>(output), &count, &diagnostic)
        let expected = testCase.GetProperty("result").GetString()
        Assert.Equal((expected = "ok"), ok)
        Assert.Equal(testCase.GetProperty("count").GetInt32(), count)
        if not ok then
            Assert.Equal(expected, diagnostic.Code)
            Assert.Equal("error", diagnostic.Severity)
            Assert.Equal(testCase.GetProperty("field").GetString(), diagnostic.Field)
            Assert.Contains(testCase.GetProperty("cause").GetString(), diagnostic.Cause)
            let mutable index = Unchecked.defaultof<System.Text.Json.JsonElement>
            if testCase.TryGetProperty("failureIndex", &index) then
                Assert.EndsWith(sprintf " (input[%d])" (index.GetInt32()), diagnostic.Cause)
            if expected = "unsupported-key" then Assert.Equal(sprintf "Unsupported key. (input[%d])" (index.GetInt32()), diagnostic.Cause)
            for item in output do Assert.Equal("sentinel", item.Id)
        else
            let expectedEvents = testCase.GetProperty("events").EnumerateArray() |> Seq.toArray
            Assert.Equal(count, expectedEvents.Length)
            for i in count..output.Length-1 do Assert.Equal("sentinel", output[i].Id)
            for i in 0..count-1 do
                Assert.Equal(expectedEvents[i].GetProperty("id").GetString(), output[i].Id)
                Assert.Equal(expectedEvents[i].GetProperty("event").GetString(), output[i].Event)
        let focusJson = testCase.GetProperty("focus")
        let expectedFocus = if focusJson.ValueKind = System.Text.Json.JsonValueKind.Null then null else focusJson.GetString()
        Assert.Equal(expectedFocus, input.FocusedId)


[<Fact>]
let ``GH-46 AC-11 public memory adapter replays supported capability fixture`` () =
    use fixture = System.Text.Json.JsonDocument.Parse(IO.File.ReadAllText(IO.Path.Combine(AppContext.BaseDirectory, "backend-capabilities.json")))
    let document = Morph.Core.UI.document "public-fixture" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let backend = InMemoryBackend() :> IBackend
    let skipped = Collections.Generic.List<string>()
    let mutable exercised = 0
    for testCase in fixture.RootElement.EnumerateArray() do
        if capabilityFixtureScope testCase = "runtime" then
            let id = testCase.GetProperty("id").GetString()
            let mutable render = Unchecked.defaultof<System.Text.Json.JsonElement>
            if testCase.TryGetProperty("renderAvailable", &render) && not (render.GetBoolean()) then
                skipped.Add(id)
            else
                exercised <- exercised + 1
                let requiredJson = testCase.GetProperty("required")
                let required =
                    if requiredJson.ValueKind = System.Text.Json.JsonValueKind.Null then null
                    else [| for value in requiredJson.EnumerateArray() -> BackendCapability(value.GetProperty("name").GetString(), value.GetProperty("version").GetInt32()) |]
                let mutable invalid = Unchecked.defaultof<System.Text.Json.JsonElement>
                let candidate = if testCase.TryGetProperty("documentInvalid", &invalid) then Unchecked.defaultof<Morph.Core.Document> else document
                let mutable instance = Unchecked.defaultof<IBackendInstance>
                let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
                let ok = backend.TryCreate(candidate, required, &instance, &diagnostic)
                let expected = testCase.GetProperty("expected").GetString()
                Assert.True((ok = (expected = "ok")), sprintf "%s: expected %s" id expected)
                if ok then
                    Assert.Null(diagnostic)
                    Assert.NotNull(instance)
                    instance.Dispose()
                else
                    Assert.Null(instance)
                    Assert.Equal(expected, diagnostic.Code)
                    Assert.Equal(testCase.GetProperty("field").GetString(), diagnostic.Field)
                    Assert.Equal(testCase.GetProperty("severity").GetString(), diagnostic.Severity)
                    Assert.False(String.IsNullOrEmpty(diagnostic.Cause))
                    let mutable cause = Unchecked.defaultof<System.Text.Json.JsonElement>
                    if testCase.TryGetProperty("cause", &cause) then Assert.Equal(cause.GetString(), diagnostic.Cause)
    Assert.Equal<string>([| "missing-base-render" |], skipped.ToArray())
    Assert.Equal(24, exercised)

[<Fact>]
let ``GH-46 AC-5 public text capability is negotiated and exposes optional service`` () =
    let document = Morph.Core.UI.document "text" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let backend = InMemoryBackend() :> IBackend
    let mutable instance = Unchecked.defaultof<IBackendInstance>
    let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
    let ok = backend.TryCreate(document, [| BackendCapability("morph.text", 1) |], &instance, &diagnostic)
    Assert.True(ok, if isNull (box diagnostic) then "text capability rejected" else diagnostic.Code)
    use owned = instance
    Assert.IsAssignableFrom<IBackendText>(instance) |> ignore

[<Fact>]
let ``GH-46 AC-6 public resource capability is negotiated and exposes optional service`` () =
    let document = Morph.Core.UI.document "resource" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let backend = InMemoryBackend() :> IBackend
    let mutable instance = Unchecked.defaultof<IBackendInstance>
    let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
    let ok = backend.TryCreate(document, [| BackendCapability("morph.resource", 1) |], &instance, &diagnostic)
    Assert.True(ok, if isNull (box diagnostic) then "resource capability rejected" else diagnostic.Code)
    use owned = instance
    let contract = typeof<IBackend>.Assembly.GetType("Morph.Core.Backend.IBackendResources")
    Assert.NotNull(contract)
    Assert.True(contract.IsInstanceOfType(instance), "Negotiated resource service is absent.")
