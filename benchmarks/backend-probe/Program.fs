module Morph.Backend.Probe

open System
open System.Diagnostics
open Morph.Core.Backend

// A smoke probe only. It does not register or satisfy a #51 measurement plan.
type internal CountingSink() =
    let mutable sum = 0L
    member _.Consume(batch: ReadOnlySpan<DrawCommand>) =
        for i = 0 to batch.Length - 1 do
            sum <- sum + int64 batch[i].NodeIndex
    member _.Sum = sum
    interface IRenderSink with
        member this.Submit(batch) = this.Consume(batch)

let measure (label: string) (action: unit -> int64) =
    let before = GC.GetAllocatedBytesForCurrentThread()
    let timer = Stopwatch.StartNew()
    let result = action ()
    timer.Stop()
    let allocated = GC.GetAllocatedBytesForCurrentThread() - before
    printfn "%s elapsed_ticks=%d allocated_bytes=%d checksum=%d" label timer.ElapsedTicks allocated result
    result

let conformance () =
    let button = Morph.Core.UI.button 20. 10. "Open" "open" |> Morph.Core.UI.named "target" |> Morph.Core.UI.position 5. 5. |> Morph.Core.UI.bindVisible "open"
    let document = Morph.Core.UI.document "fixture" 100. 80. (Morph.Core.UI.panel 100. 80. [button])
    use instance = MemoryBackend().Create(document)
    let key = instance.ResolveNode(document.root.children.Head.id)
    let node = instance.GetNode(key)
    let click = instance.ClickAt(10., 10.) |> Option.get
    instance.SetState("open", "false")
    let sink = MemoryRenderSink()
    instance.SubmitFrame(sink :> IRenderSink)
    let commands = sink.Snapshot()
    let hidden = not commands[1].Visible
    instance.Replace(document) |> ignore
    let staleRejected =
        try instance.GetNode(key) |> ignore; false
        with :? ArgumentException -> true
    let framework = typeof<Morph.Core.Node>.Assembly.GetCustomAttributes(typeof<System.Runtime.Versioning.TargetFrameworkAttribute>, false)[0] :?> System.Runtime.Versioning.TargetFrameworkAttribute
    let result = {| framework = framework.FrameworkName; behavior = {| id = node.Id; x = node.X; event = click.Event; hidden = hidden; staleRejected = staleRejected |} |}
    printfn "%s" (System.Text.Json.JsonSerializer.Serialize(result))
    0

type internal ProbeTextHost() =
    let mutable draws = 0
    member _.Draws = draws
    interface ITextHost with
        member _.FontStatus(_) = FontReady
        member _.Measure(policy, text) = { Width = float text.Length * policy.Scale; Height = policy.WrapWidth }
        member _.Draw(_, _, _) = draws <- draws + 1

type internal ProbeLease() =
    let mutable releases = 0
    member _.Releases = releases
    interface IDisposable with member _.Dispose() = releases <- releases + 1

let serviceConformance () =
    let document = Morph.Core.UI.document "services" 100. 80. (Morph.Core.UI.panel 100. 80. [])
    let backend = MemoryBackend()
    let instance = backend.Create(document)
    let host = ProbeTextHost()
    let text = instance.CreateTextSession(host, { FontId = "ui"; Scale = 2.; WrapWidth = 40. })
    let prepared = text.Prepare("hello") |> Result.defaultWith (fun error -> failwith error.Code)
    text.DrawPrepared(prepared) |> Result.defaultWith (fun error -> failwith error.Code)
    let resource = instance.Resources
    let ticket = resource.Begin("image")
    let lease = new ProbeLease()
    match resource.Complete(ticket, ResourceSuccess lease) with
    | ResourceApplied -> ()
    | other -> failwithf "Unexpected resource result: %A" other
    let unsupported =
        match backend.TryCreate({ document with version = 99 }, [||]) with
        | Error diagnostic -> diagnostic.Code
        | Ok unexpected -> (unexpected :> IDisposable).Dispose(); failwith "Unsupported version accepted."
    let artifacts = Tooling.emit (MemoryArtifactEmitter()) document { Target = "memory"; Required = [||] } |> Result.defaultWith (fun error -> failwith error.Code)
    (instance :> IDisposable).Dispose()
    let framework = typeof<Morph.Core.Node>.Assembly.GetCustomAttributes(typeof<System.Runtime.Versioning.TargetFrameworkAttribute>, false)[0] :?> System.Runtime.Versioning.TargetFrameworkAttribute
    let behavior = {| textWidth = prepared.Size.Width; draws = host.Draws; releases = lease.Releases; unsupported = unsupported; path = artifacts[0].Path; bytes = Convert.ToBase64String(artifacts[0].Bytes) |}
    printfn "%s" (System.Text.Json.JsonSerializer.Serialize({| framework = framework.FrameworkName; behavior = behavior |}))
    0

let engineBaseline () =
    let fixture = System.IO.File.ReadAllText("tests/fixtures/phase2/wrappers.json")
    let document = System.Text.Json.JsonSerializer.Deserialize<Morph.Core.Document>(fixture)
    use instance = MemoryBackend().Create(document)
    let points = [| (7., 11.); (16., 15.); (32., 15.); (34., 15.); (16., 32.) |]
    let hits () =
        points |> Array.map (fun (x, y) ->
            match instance.ClickAt(x, y) with
            | Some hit -> box {| id = hit.Id; ``event`` = hit.Event |}
            | None -> null)
    let visible = hits ()
    instance.SetState("open", "false")
    let hidden = hits ()
    printfn "%s" (System.Text.Json.JsonSerializer.Serialize({| visible = visible; hidden = hidden |}))
    0

let unityBaseline () =
    let fixture = System.IO.File.ReadAllText("tests/fixtures/uil-v1/behavior.json")
    let document = System.Text.Json.JsonSerializer.Deserialize<Morph.Core.Document>(fixture)
    use instance = MemoryBackend().Create(document)
    let frame = instance.SnapshotFrame()
    let geometry id =
        let node = frame |> Array.find (fun node -> node.Id = id)
        [| node.X; node.Y; node.Width; node.Height |]
    printfn "%s" (System.Text.Json.JsonSerializer.Serialize({| button = geometry "example/open"; counter = geometry "example/counter" |}))
    0
// A measurement wiring probe, not a registered benchmark or performance result.
let compilerProbe () =
    let context = InventoryComponents.viewport InventoryTheme.slotSize 6 24 1280. 720. (List.length Inventory.sortOptions)
    let popup = InventoryPanel.panel context Inventory.sortOptions
    let root = Morph.Core.UI.columnPanel 0. [popup] |> Morph.Core.UI.sizing (Morph.Core.Fixed context.Width) (Morph.Core.Fixed context.Height) |> Morph.Core.UI.justify Morph.Core.Center |> Morph.Core.UI.align Morph.Core.CrossCenter
    let intervals = ResizeArray<_>()
    let sample stage action =
        let beforeBytes = GC.GetAllocatedBytesForCurrentThread()
        let beforeTicks = Stopwatch.GetTimestamp()
        let result = action ()
        let elapsed = Stopwatch.GetTimestamp() - beforeTicks
        let allocated = GC.GetAllocatedBytesForCurrentThread() - beforeBytes
        intervals.Add({| stage = stage; elapsedTicks = elapsed; allocatedBytes = allocated |})
        result
    let semantic = sample "normalize" (fun () -> Morph.Core.SemanticIr.normalize "inventory" context.Width context.Height root)
    // This standalone layout and lower overlap conceptually; no subtraction is valid.
    sample "layout" (fun () -> Morph.Core.LayoutCombinators.resolve context.Width context.Height root) |> ignore
    let document = sample "lower" (fun () -> Morph.Core.SemanticIr.lowerToUilV1 semantic)
    let json = sample "serialize" (fun () -> Morph.Core.Json.serialize document)
    let complete = sample "total" (fun () -> Morph.Core.UI.document "inventory" context.Width context.Height root |> Morph.Core.UI.json)
    let fixture = System.IO.File.ReadAllText("tests/fixtures/inventory/24-6.json")
    let matches = System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(complete), System.Text.Json.Nodes.JsonNode.Parse(fixture)) && json = complete
    let result = {| fixture = "inventory-24"; matchesFixture = matches; overlapping = true; intervals = intervals; outputBytes = System.Text.Encoding.UTF8.GetByteCount(complete) |}
    printfn "%s" (System.Text.Json.JsonSerializer.Serialize(result))
    0

// Raw in-process samples only; registration, process alternation and persistence
// are supplied by the measurement runner, not by this collector.
let compilerMeasure fixtureName warmupCount sampleCount (outputDir: string option) =
    let count, columns, fixturePath =
        match fixtureName with
        | "inventory-24" -> 24, 6, "tests/fixtures/inventory/24-6.json"
        | "inventory-100" -> 100, 10, "tests/fixtures/inventory/100-10.json"
        | _ -> invalidArg "fixtureName" "Unknown inventory fixture."
    if warmupCount < 0 || sampleCount < 1 then invalidArg "sampleCount" "Invalid iteration counts."
    let context = InventoryComponents.viewport InventoryTheme.slotSize columns count 1280. 720. (List.length Inventory.sortOptions)
    let popup = InventoryPanel.panel context Inventory.sortOptions
    let root = Morph.Core.UI.columnPanel 0. [popup] |> Morph.Core.UI.sizing (Morph.Core.Fixed context.Width) (Morph.Core.Fixed context.Height) |> Morph.Core.UI.justify Morph.Core.Center |> Morph.Core.UI.align Morph.Core.CrossCenter
    let expected = System.IO.File.ReadAllBytes(fixturePath)
    let slash (path: string) = path.Replace(System.IO.Path.DirectorySeparatorChar, '/')
    let sha256 (bytes: byte[]) = System.Security.Cryptography.SHA256.HashData(bytes) |> Convert.ToHexString |> fun s -> s.ToLowerInvariant()
    let dir =
        outputDir |> Option.map (fun path ->
            let full = System.IO.Path.GetFullPath(path)
            if System.IO.Directory.Exists(full) || System.IO.File.Exists(full) then failwithf "Output directory must be new: %s" full
            System.IO.Directory.CreateDirectory(full) |> ignore
            // Another process may have created the directory between the check and the creation.
            if not (Seq.isEmpty (System.IO.Directory.EnumerateFileSystemEntries(full))) then failwithf "Output directory must be new: %s" full
            full)
    let run index series =
        let intervals = ResizeArray<_>()
        let sample stage action =
            let beforeBytes = GC.GetAllocatedBytesForCurrentThread()
            let beforeTicks = Stopwatch.GetTimestamp()
            let result = action ()
            let elapsedTicks = Stopwatch.GetTimestamp() - beforeTicks
            let allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - beforeBytes
            intervals.Add({| stage = stage; elapsedTicks = elapsedTicks; allocatedBytes = allocatedBytes |})
            result
        let semantic = sample "normalize" (fun () -> Morph.Core.SemanticIr.normalize "inventory" context.Width context.Height root)
        sample "layout" (fun () -> Morph.Core.LayoutCombinators.resolve context.Width context.Height root) |> ignore
        let document = sample "lower" (fun () -> Morph.Core.SemanticIr.lowerToUilV1 semantic)
        let separate = sample "serialize" (fun () -> Morph.Core.Json.serialize document)
        let complete = sample "total" (fun () -> Morph.Core.UI.document "inventory" context.Width context.Height root |> Morph.Core.UI.json)
        // The write stage encodes the complete output as UTF-8 and creates a new file; it does not flush to disk.
        let file =
            dir |> Option.map (fun dir ->
                let path = System.IO.Path.Combine(dir, sprintf "%s-%s-%d.uil.json" fixtureName series (abs index))
                sample "write" (fun () ->
                    let encoded = System.Text.Encoding.UTF8.GetBytes(complete)
                    use stream = new System.IO.FileStream(path, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write)
                    stream.Write(encoded, 0, encoded.Length))
                path)
        let bytes = System.Text.Encoding.UTF8.GetBytes(complete)
        let hash = sha256 bytes
        let fileRecord =
            file |> Option.map (fun path -> let written = System.IO.File.ReadAllBytes(path) in box {| path = System.IO.Path.GetFileName(path); bytes = written.Length; sha256 = sha256 written |}) |> Option.toObj
        {| index = index; series = series; intervals = intervals.ToArray(); outputBytes = bytes.Length; outputSha256 = hash; file = fileRecord; matchesFixture = bytes = expected && separate = complete |}
    for warmup = 1 to warmupCount do run (-warmup) "warmup" |> ignore
    let samples = Array.init sampleCount (fun index -> run index (if warmupCount = 0 && index = 0 then "cold" else "warm"))
    // Static bundle: the written UIL file plus static style.image assets resolved like the runtimes (assetBase runtimes/).
    // It is not the deployment size: images bound at run time, fonts and runtime code are listed as excluded.
    let bundle =
        dir |> Option.map (fun dir ->
            let uil = System.IO.Path.Combine(dir, sprintf "%s-%s-0.uil.json" fixtureName samples[0].series)
            let images = ResizeArray<string>()
            let rec walk (node: System.Text.Json.Nodes.JsonNode) =
                match node with
                | null -> ()
                | node ->
                    match node["style"] with
                    | null -> ()
                    | style ->
                        match style["image"] with
                        | null -> ()
                        | image -> let value = image.GetValue<string>() in if not (images.Contains value) then images.Add value
                    match node["children"] with
                    | null -> ()
                    | children -> for child in children.AsArray() do walk child
            walk (System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(uil))["root"])
            let entry role pathBase (path: string) (recorded: string) = let bytes = System.IO.File.ReadAllBytes(path) in {| role = role; ``base`` = pathBase; path = slash recorded; bytes = bytes.Length; sha256 = sha256 bytes |}
            // Paths are resolved against the process directory, which must be the repository root.
            let repository = System.IO.Path.GetFullPath(".")
            let asset (image: string) =
                let full = System.IO.Path.GetFullPath(System.IO.Path.Combine("runtimes", image))
                let relative = System.IO.Path.GetRelativePath(repository, full)
                if image.Contains("://") || System.IO.Path.IsPathRooted(image) || relative = ".." || relative.StartsWith(".." + string System.IO.Path.DirectorySeparatorChar) || System.IO.Path.IsPathRooted(relative) then
                    failwithf "Bundle asset outside the repository: %s" image
                entry "asset" "repository" full relative
            let files =
                [| yield entry "uil" "output" uil (System.IO.Path.GetFileName(uil))
                   for image in images -> asset image |]
            {| scope = "uil+static-style-image"; deploymentSize = false; files = files; bytes = files |> Array.sumBy (fun f -> f.bytes); assetBase = "runtimes/"
               assetConversion = "none: assets are counted at their source size"
               excluded =
                   [| {| item = "bind.image"; reason = "images bound to host state (inventory slot icons and rarity frames) are supplied at run time" |}
                      {| item = "fonts"; reason = "the default font comes from the engine or host" |}
                      {| item = "runtime-code"; reason = "engine runtimes and loaders are not counted" |}
                      {| item = "compression"; reason = "sizes are uncompressed" |}
                      {| item = "engine-packaging"; reason = "engine import or packaging results (for example Unity imports) are not measured" |} |] |})
    let core = typeof<Morph.Core.Node>.Assembly
    let configuration = (core.GetCustomAttributes(typeof<System.Reflection.AssemblyConfigurationAttribute>, false)[0] :?> System.Reflection.AssemblyConfigurationAttribute).Configuration
    let coreTargetFramework = (core.GetCustomAttributes(typeof<System.Runtime.Versioning.TargetFrameworkAttribute>, false)[0] :?> System.Runtime.Versioning.TargetFrameworkAttribute).FrameworkName
    let result = {| fixture = fixtureName; warmupCount = warmupCount; configuration = configuration; coreTargetFramework = coreTargetFramework; runtimeVersion = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription; debuggerAttached = Debugger.IsAttached; stopwatchFrequency = Stopwatch.Frequency; samples = samples; matchesFixture = samples |> Array.forall (fun s -> s.matchesFixture); overlapping = true; externalProcessesIncluded = false; assetConversionIncluded = false
                    intermediateFiles = "none: normalize, layout, lower and serialize keep their results in memory; only the write stage creates a file"
                    bundle = (bundle |> Option.map box |> Option.toObj)
                    staticBundleBytes = (match bundle with Some b -> Nullable<int>(b.bytes) | None -> Nullable<int>()) |}
    printfn "%s" (System.Text.Json.JsonSerializer.Serialize(result))
    0

[<EntryPoint>]
let main args =
    if args = [| "--compiler-probe" |] then compilerProbe ()
    elif args.Length = 4 && args[0] = "--compiler-measure" then compilerMeasure args[1] (Int32.Parse args[2]) (Int32.Parse args[3]) None
    elif args.Length = 6 && args[0] = "--compiler-measure" && args[4] = "--output-dir" then compilerMeasure args[1] (Int32.Parse args[2]) (Int32.Parse args[3]) (Some args[5])
    elif args = [| "--conformance" |] then conformance ()
    elif args = [| "--services-conformance" |] then serviceConformance ()
    elif args = [| "--engine-baseline" |] then engineBaseline ()
    elif args = [| "--unity-baseline" |] then unityBaseline ()
    else
        let commands = Array.init 16 (fun index -> DrawCommand(index, float index))
        let count = 10000
        let direct = CountingSink()
        let indirect = CountingSink()
        let sink = indirect :> IRenderSink
        let directResult = measure "direct" (fun () ->
            for _ = 1 to count do direct.Consume(ReadOnlySpan<DrawCommand>(commands))
            direct.Sum)
        let interfaceResult = measure "interface" (fun () ->
            for _ = 1 to count do sink.Submit(ReadOnlySpan<DrawCommand>(commands))
            indirect.Sum)
        if directResult <> interfaceResult then failwith "Call paths produced different results."
        printfn "Smoke probe only; no performance conclusion."
        0
