module MeasurementHost.FilePublicationTests

open System
open System.IO
open System.Reflection
open System.Text
open Xunit

// GH-164 AC-9: publishing never replaces existing bytes, including on a retry.
[<Fact>]
let ``file publisher preserves an existing destination`` () =
    let publisher = Assembly.Load("MeasurementHost").GetType("MeasurementHost.FilePublication")
    Assert.True(not (isNull publisher), "file publication adapter is missing")
    let methodInfo = publisher.GetMethod("Publish")
    Assert.True(not (isNull methodInfo), "file publication entry point is missing")
    let directory = Path.Combine(Path.GetTempPath(), "gh164-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(directory) |> ignore
    try
        let destination = Path.Combine(directory, "result")
        File.WriteAllText(destination, "original")
        let result = methodInfo.Invoke(null, [| box directory; box "result"; box (Encoding.UTF8.GetBytes("new")) |])
        Assert.Equal(box MeasurementHost.FormalAttempt.Uncertain, result)
        Assert.Equal("original", File.ReadAllText(destination))
        let pending = Directory.GetFiles(directory, ".pending-*")
        Assert.Single(pending) |> ignore
        Assert.Equal("new", File.ReadAllText(pending[0]))
    finally
        Directory.Delete(directory, true)


// GH-164 AC-9: a successful publication is complete; a retry cannot alter it.
[<Fact>]
let ``file publisher writes complete bytes and preserves them on retry`` () =
    let directory = Path.Combine(Path.GetTempPath(), "gh164-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(directory) |> ignore
    try
        let expected = Encoding.UTF8.GetBytes("complete payload")
        let first = MeasurementHost.FilePublication.Publish directory "result" expected
        // A platform that cannot flush the directory must not claim durability.
        Assert.True(first = MeasurementHost.FormalAttempt.Durable || first = MeasurementHost.FormalAttempt.Uncertain)
        Assert.Equal<byte>(expected, File.ReadAllBytes(Path.Combine(directory, "result")))
        let second = MeasurementHost.FilePublication.Publish directory "result" (Encoding.UTF8.GetBytes("different"))
        Assert.Equal(MeasurementHost.FormalAttempt.Uncertain, second)
        Assert.Equal<byte>(expected, File.ReadAllBytes(Path.Combine(directory, "result")))
    finally Directory.Delete(directory, true)

// GH-164 AC-9: a caller cannot direct this adapter outside its supplied directory.
[<Fact>]
let ``file publisher rejects non leaf names before writing`` () =
    let directory = Path.Combine(Path.GetTempPath(), "gh164-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(directory) |> ignore
    try
        for name in [ ""; "."; ".."; "../outside"; "child/file"; "child\\file"; "C:outside" ] do
            Assert.Equal(MeasurementHost.FormalAttempt.Failed, MeasurementHost.FilePublication.Publish directory name [| 1uy |])
        Assert.Empty(Directory.GetFileSystemEntries(directory))
    finally Directory.Delete(directory, true)

// GH-164 AC-9: file flush failure precedes the move and preserves the complete temporary file.
[<Fact>]
let ``file flush failure leaves only the temporary file`` () =
    let adapter = Assembly.Load("MeasurementHost").GetType("MeasurementHost.FilePublication")
    let publish = adapter.GetMethod("publishWith", BindingFlags.Static ||| BindingFlags.NonPublic)
    Assert.True(not (isNull publish), "fault injection boundary is missing")
    let directory = Path.Combine(Path.GetTempPath(), "gh164-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(directory) |> ignore
    try
        let expected = Encoding.UTF8.GetBytes("payload")
        let mutable directoryFlushes = 0
        let failFile (_: FileStream) : unit = raise (IOException("injected file flush failure"))
        let flushDirectory (_: string) = directoryFlushes <- directoryFlushes + 1; true
        let result = publish.Invoke(null, [| box failFile; box flushDirectory; box directory; box "result"; box expected |])
        Assert.Equal(box MeasurementHost.FormalAttempt.Failed, result)
        Assert.False(File.Exists(Path.Combine(directory, "result")))
        let files = Directory.GetFiles(directory)
        Assert.Single(files) |> ignore
        Assert.StartsWith(".pending-", Path.GetFileName(files[0]))
        Assert.Equal<byte>(expected, File.ReadAllBytes(files[0]))
        Assert.Equal(0, directoryFlushes)
    finally Directory.Delete(directory, true)

// GH-164 AC-9: directory flush failure after the move cannot be reported as durable or rolled back.
[<Fact>]
let ``directory flush failures preserve the published destination as uncertain`` () =
    let adapter = Assembly.Load("MeasurementHost").GetType("MeasurementHost.FilePublication")
    let publish = adapter.GetMethod("publishWith", BindingFlags.Static ||| BindingFlags.NonPublic)
    Assert.True(not (isNull publish), "fault injection boundary is missing")
    for throws in [ false; true ] do
        let directory = Path.Combine(Path.GetTempPath(), "gh164-" + Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory(directory) |> ignore
        try
            let expected = Encoding.UTF8.GetBytes("payload")
            let mutable calls = 0
            let flushFile (stream: FileStream) = stream.Flush(true)
            let failDirectory (path: string) =
                Assert.Equal(directory, path)
                calls <- calls + 1
                if throws then raise (IOException("injected directory flush failure"))
                false
            let result = publish.Invoke(null, [| box flushFile; box failDirectory; box directory; box "result"; box expected |])
            Assert.Equal(box MeasurementHost.FormalAttempt.Uncertain, result)
            Assert.Equal<byte>(expected, File.ReadAllBytes(Path.Combine(directory, "result")))
            Assert.Equal<string[]>([| "result" |], Directory.GetFiles(directory) |> Array.map Path.GetFileName)
            Assert.Equal(1, calls)
        finally Directory.Delete(directory, true)
// GH-164 AC-9: the file store refuses an unresolved temporary publication.
[<Fact>]
let ``file attempt store refuses leftover temporary files`` () =
    let storeType = Assembly.Load("MeasurementHost").GetType("MeasurementHost.FileAttemptStore")
    Assert.True(not (isNull storeType), "file attempt store is missing")
    let create = storeType.GetMethod("create")
    Assert.True(not (isNull create), "file attempt store factory is missing")
    let directory = Path.Combine(Path.GetTempPath(), "gh164-store-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(Path.Combine(directory, "cold")) |> ignore
    Directory.CreateDirectory(Path.Combine(directory, "warm")) |> ignore
    try
        File.WriteAllText(Path.Combine(directory, "cold", ".pending-incomplete"), "partial")
        let store = create.Invoke(null, [| box directory; box "formal-1" |]) :?> MeasurementHost.FormalAttempt.IAttemptStore
        let result = store.PublishMarker("cold", 0, [| 1uy |])
        Assert.NotEqual(MeasurementHost.FormalAttempt.Durable, result)
        Assert.False(File.Exists(Path.Combine(directory, "cold", "0.start.json")))
    finally Directory.Delete(directory, true)


// GH-164 AC-9: store interfaces keep filenames, reject invalid inputs, and preserve collision bytes.
[<Fact>]
let ``file store publishes without replacement and refuses invalid identities`` () =
    let root = Path.Combine(Path.GetTempPath(), "gh164-store-" + Guid.NewGuid().ToString("N"))
    for name in [ "cold"; "warm" ] do Directory.CreateDirectory(Path.Combine(root, name)) |> ignore
    try
        let store = MeasurementHost.FileAttemptStore.create root "formal-1"
        let marker = store :> MeasurementHost.FormalAttempt.IAttemptStore
        let results = store :> MeasurementHost.FormalRun.IResultStore
        let stops = store :> MeasurementHost.FormalRun.IStopStore
        Assert.Equal(MeasurementHost.FormalAttempt.Failed, marker.PublishMarker("../cold", 0, [| 1uy |]))
        Assert.Equal(MeasurementHost.FormalAttempt.Failed, marker.PublishMarker("cold", -1, [| 1uy |]))
        Assert.Equal(MeasurementHost.FormalAttempt.Failed, results.PublishSamples("cold", 10000, [| 1uy |]))
        Assert.True(stops.Recorded("formal-other"))
        Assert.False(stops.Recorded("formal-1"))
        for runId in [ null; ""; "other"; "formal-" + String('a', 130); "formal-a:b"; "formal-a/b"; "formal-a\\b" ] do
            let invalid = MeasurementHost.FileAttemptStore.create root runId :> MeasurementHost.FormalRun.IStopStore
            Assert.True(invalid.Recorded(runId))
        let first = marker.PublishMarker("cold", 0, [| 1uy |])
        Assert.True(first = MeasurementHost.FormalAttempt.Durable || first = MeasurementHost.FormalAttempt.Uncertain)
        Assert.Equal<byte>([| 1uy |], File.ReadAllBytes(Path.Combine(root, "cold", "0.start.json")))
        Assert.NotEqual(MeasurementHost.FormalAttempt.Durable, marker.PublishMarker("cold", 0, [| 2uy |]))
        Assert.Equal<byte>([| 1uy |], File.ReadAllBytes(Path.Combine(root, "cold", "0.start.json")))
        Assert.True(stops.Recorded("formal-1"))
    finally Directory.Delete(root, true)

// GH-164 AC-9: uncertainty or an exception fences subsequent publications in this store instance.
[<Fact>]
let ``file store fences uncertain publication`` () =
    let root = Path.Combine(Path.GetTempPath(), "gh164-store-" + Guid.NewGuid().ToString("N"))
    for name in [ "cold"; "warm" ] do Directory.CreateDirectory(Path.Combine(root, name)) |> ignore
    try
        for throwInstead in [ false; true ] do
            let mutable calls = 0
            let publish _ _ _ =
                calls <- calls + 1
                if throwInstead then raise (IOException("injected"))
                MeasurementHost.FormalAttempt.Uncertain
            let store = MeasurementHost.FileAttemptStore.Store(root, "formal-1", publish)
            let marker = store :> MeasurementHost.FormalAttempt.IAttemptStore
            let stops = store :> MeasurementHost.FormalRun.IStopStore
            Assert.Equal(MeasurementHost.FormalAttempt.Uncertain, marker.PublishMarker("cold", 0, [| 1uy |]))
            Assert.NotEqual(MeasurementHost.FormalAttempt.Durable, marker.PublishMarker("warm", 0, [| 1uy |]))
            Assert.True(stops.Recorded("formal-1"))
            Assert.Equal(1, calls)
    finally Directory.Delete(root, true)

// GH-164 AC-9: the three interfaces select the contracted paths and pass through uncertainty.
[<Fact>]
let ``file store selects contracted paths`` () =
    let root = Path.Combine(Path.GetTempPath(), "gh164-store-" + Guid.NewGuid().ToString("N"))
    for name in [ "cold"; "warm" ] do Directory.CreateDirectory(Path.Combine(root, name)) |> ignore
    try
        let mutable paths = []
        let publish dir name _ = paths <- paths @ [ Path.Combine(dir, name) ]; MeasurementHost.FormalAttempt.Durable
        let store = MeasurementHost.FileAttemptStore.Store(root, "formal-1", publish)
        let marker = store :> MeasurementHost.FormalAttempt.IAttemptStore
        let results = store :> MeasurementHost.FormalRun.IResultStore
        let stops = store :> MeasurementHost.FormalRun.IStopStore
        Assert.Equal(MeasurementHost.FormalAttempt.Durable, marker.PublishMarker("cold", 0, [| 1uy |]))
        Assert.Equal(MeasurementHost.FormalAttempt.Durable, results.PublishSamples("warm", 1, [| 2uy |]))
        Assert.Equal(MeasurementHost.FormalAttempt.Durable, results.PublishEvidence("warm", 1, [| 3uy |]))
        Assert.Equal(MeasurementHost.FormalAttempt.Durable, stops.PublishStop([| 4uy |]))
        Assert.Equal<string list>([ Path.Combine(root, "cold", "0.start.json"); Path.Combine(root, "warm", "1.samples.json"); Path.Combine(root, "warm", "1.evidence.json"); Path.Combine(root, "run.stopped.json") ], paths)
        File.WriteAllText(Path.Combine(root, "run.stopped.json"), "stop")
        Assert.True(stops.Recorded("formal-1"))
        let emptyRoot = MeasurementHost.FileAttemptStore.create null "formal-1" :> MeasurementHost.FormalAttempt.IAttemptStore
        Assert.Equal(MeasurementHost.FormalAttempt.Failed, emptyRoot.PublishMarker("cold", 0, [| 1uy |]))
    finally Directory.Delete(root, true)

// GH-164 AC-9: missing directories and pending files in any publication directory fail closed.
[<Fact>]
let ``file store refuses missing or pending directories`` () =
    let root = Path.Combine(Path.GetTempPath(), "gh164-store-" + Guid.NewGuid().ToString("N"))
    for name in [ "cold"; "warm" ] do Directory.CreateDirectory(Path.Combine(root, name)) |> ignore
    try
        let store = MeasurementHost.FileAttemptStore.create root "formal-1"
        let marker = store :> MeasurementHost.FormalAttempt.IAttemptStore
        let stops = store :> MeasurementHost.FormalRun.IStopStore
        for dir in [ root; Path.Combine(root, "cold"); Path.Combine(root, "warm") ] do
            let pending = Path.Combine(dir, ".pending-test")
            File.WriteAllText(pending, "partial")
            Assert.True(stops.Recorded("formal-1"))
            Assert.Equal(MeasurementHost.FormalAttempt.Failed, marker.PublishMarker("cold", 0, [| 1uy |]))
            File.Delete(pending)
        Directory.Delete(Path.Combine(root, "warm"))
        Assert.True(stops.Recorded("formal-1"))
        Assert.Equal(MeasurementHost.FormalAttempt.Failed, marker.PublishMarker("cold", 0, [| 1uy |]))
    finally Directory.Delete(root, true)

// GH-164 AC-9: uncertainty after the move must still fence a fresh store after restart.
[<Fact>]
let ``file store refuses restart after uncertain directory flush`` () =
    let root = Path.Combine(Path.GetTempPath(), "gh164-restart-" + Guid.NewGuid().ToString("N"))
    for name in [ "cold"; "warm" ] do Directory.CreateDirectory(Path.Combine(root, name)) |> ignore
    try
        let dir = Path.Combine(root, "cold")
        let destination = Path.Combine(dir, "0.start.json")
        let result = MeasurementHost.FilePublication.publishWith (fun file -> file.Flush(true)) (fun _ -> not (File.Exists(destination))) dir "0.start.json" [| 1uy; 2uy |]
        Assert.Equal(MeasurementHost.FormalAttempt.Uncertain, result)
        Assert.Equal<byte>([| 1uy; 2uy |], File.ReadAllBytes(destination))
        let store = MeasurementHost.FileAttemptStore.create root "formal-1"
        Assert.True((store :> MeasurementHost.FormalRun.IStopStore).Recorded("formal-1"))
        Assert.NotEqual(MeasurementHost.FormalAttempt.Durable, (store :> MeasurementHost.FormalAttempt.IAttemptStore).PublishMarker("warm", 0, [| 3uy |]))
    finally Directory.Delete(root, true)

// GH-164 AC-9: invalid input is a fail-closed result, not an exception.
[<Fact>]
let ``file store null inputs return refusal without side effects`` () =
    let root = Path.Combine(Path.GetTempPath(), "gh164-null-" + Guid.NewGuid().ToString("N"))
    for name in [ "cold"; "warm" ] do Directory.CreateDirectory(Path.Combine(root, name)) |> ignore
    try
        let store = MeasurementHost.FileAttemptStore.create root null :> MeasurementHost.FormalRun.IStopStore
        let error = Record.Exception(Action(fun () -> Assert.True(store.Recorded(null))))
        Assert.Null(error)
        let empty = MeasurementHost.FileAttemptStore.create null "formal-1" :> MeasurementHost.FormalAttempt.IAttemptStore
        let error = Record.Exception(Action(fun () -> Assert.Equal(MeasurementHost.FormalAttempt.Failed, empty.PublishMarker("cold", 0, [| 1uy |]))))
        Assert.Null(error)
        Assert.Empty(Directory.GetFiles(root, "*", SearchOption.AllDirectories))
    finally Directory.Delete(root, true)

// GH-164 AC-9: a stop filename variant is conservatively considered present on every platform.
[<Fact>]
let ``file store detects differently cased stop file`` () =
    let root = Path.Combine(Path.GetTempPath(), "gh164-stop-" + Guid.NewGuid().ToString("N"))
    for name in [ "cold"; "warm" ] do Directory.CreateDirectory(Path.Combine(root, name)) |> ignore
    try
        File.WriteAllText(Path.Combine(root, "RUN.STOPPED.JSON"), "stop")
        let store = MeasurementHost.FileAttemptStore.create root "formal-1" :> MeasurementHost.FormalRun.IStopStore
        Assert.True(store.Recorded("formal-1"))
    finally Directory.Delete(root, true)

// GH-164 AC-9: exercise an existing destination with a fresh store, regardless of platform flush behavior.
[<Fact>]
let ``fresh file store preserves preexisting destination on collision`` () =
    let root = Path.Combine(Path.GetTempPath(), "gh164-collision-" + Guid.NewGuid().ToString("N"))
    for name in [ "cold"; "warm" ] do Directory.CreateDirectory(Path.Combine(root, name)) |> ignore
    try
        let dir = Path.Combine(root, "cold")
        let destination = Path.Combine(dir, "0.start.json")
        File.WriteAllBytes(destination, [| 7uy |])
        let marker = MeasurementHost.FileAttemptStore.create root "formal-1" :> MeasurementHost.FormalAttempt.IAttemptStore
        Assert.NotEqual(MeasurementHost.FormalAttempt.Durable, marker.PublishMarker("cold", 0, [| 8uy |]))
        Assert.Equal<byte>([| 7uy |], File.ReadAllBytes(destination))
        Assert.NotEmpty(Directory.GetFiles(dir, ".pending-*"))
        let restarted = MeasurementHost.FileAttemptStore.create root "formal-1" :> MeasurementHost.FormalRun.IStopStore
        Assert.True(restarted.Recorded("formal-1"))
    finally Directory.Delete(root, true)
