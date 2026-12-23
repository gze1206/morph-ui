module MeasurementHost.PublishLockExperiments

open System
open System.Reflection
open Xunit

let private probe () = Assembly.Load("MeasurementHost").GetType("MeasurementHost.PlatformProbe")

let private rejects (validate: MethodInfo) (arguments: bool list) =
    let error = Assert.Throws<TargetInvocationException>(Action(fun () -> validate.Invoke(null, arguments |> List.map box |> List.toArray) |> ignore))
    Assert.IsType<InvalidOperationException>(error.InnerException) |> ignore

// GH-164 AC-9: a publish round whose sources, destination or contenders are unconfirmed is not an observation.
[<Fact>]
let ``publish round validation rejects an unconfirmed round`` () =
    let validate = probe().GetMethod("ValidatePublishRound")
    Assert.True(not (isNull validate), "publish round validation is missing")
    validate.Invoke(null, [| box true; box true; box true; box true |]) |> ignore
    // Each row violates exactly one condition: same directory, complete flushed sources, absent destination, distinct processes.
    for row in [ [ false; true; true; true ]; [ true; false; true; true ]; [ true; true; false; true ]; [ true; true; true; false ] ] do
        rejects validate row

// GH-164 AC-9: a lock round counts only when an existing file is held by another live process that reported the lock.
[<Fact>]
let ``lock round validation rejects an unconfirmed holder`` () =
    let validate = probe().GetMethod("ValidateLockRound")
    Assert.True(not (isNull validate), "lock round validation is missing")
    validate.Invoke(null, [| box true; box true; box true; box true |]) |> ignore
    // Each row violates exactly one condition: existing file, separate holder, reported lock, live holder.
    for row in [ [ false; true; true; true ]; [ true; false; true; true ]; [ true; true; false; true ]; [ true; true; true; false ] ] do
        rejects validate row

[<AttributeUsage(AttributeTargets.Method)>]
type PublishLockExperimentFactAttribute() as this =
    inherit FactAttribute()
    do
        let ci = not (String.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")))
        if not (MeasurementHost.PlatformProbe.ShouldRunPublishLockExperiment(OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable("GH164_PUBLISH_LOCK_EXPERIMENT") = "1", ci)) then
            this.Skip <- "publish and lock experiment requires Windows, explicit opt-in and a non-CI environment"

module private Experiment =
    open System.Diagnostics
    open System.IO

    type ProcessOwner(handle: Process, terminateOverride: Action) =
        let mutable disposed = false
        let mutable exitedConfirmed = false
        new(handle: Process) = new ProcessOwner(handle, null)
        member _.Handle = handle
        member _.ExitedConfirmed = exitedConfirmed
        member _.Kill() =
            if not disposed then
                if isNull terminateOverride then
                    if not handle.HasExited then handle.Kill(true)
                    if not (handle.WaitForExit(30000)) then failwith "experiment process did not exit"
                else terminateOverride.Invoke()
                exitedConfirmed <- true
        interface IDisposable with
            member this.Dispose() =
                if not disposed then
                    MeasurementHost.PlatformProbe.DisposeExperimentProcess(
                        Action(fun () -> this.Kill()),
                        Action(fun () -> try handle.Dispose() finally disposed <- true))

    type ProcessScope() =
        let owners = Collections.Generic.List<ProcessOwner>()
        member _.Start(info: ProcessStartInfo) =
            let owner = new ProcessOwner(Process.Start(info))
            owners.Add(owner)
            owner
        member _.CleanupActions() =
            owners |> Seq.rev |> Seq.map (fun owner -> Action(fun () ->
                (owner :> IDisposable).Dispose()
                if not owner.ExitedConfirmed then failwith "experiment process exit was not confirmed")) |> Seq.toArray

    /// A script process started through fsi.dll so that the process id the observer sees is the script itself.
    type Script(scope: ProcessScope, root: string, name: string, body: string list) =
        let path = Path.Combine(root, name + ".fsx")
        do File.WriteAllText(path, String.concat "\n" body)
        let runtimeDirectory = Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory()
        let dotnetRoot = Path.GetFullPath(Path.Combine(runtimeDirectory, "..", "..", ".."))
        let executable = Path.Combine(dotnetRoot, if OperatingSystem.IsWindows() then "dotnet.exe" else "dotnet")
        // A killed child cannot remove its own runtime pipes or fsi symbol files, so each child writes temporary
        // files only below the experiment root, which the observer deletes, and runtime diagnostics stay off.
        let temporary = Directory.CreateDirectory(Path.Combine(root, name + ".tmp")).FullName
        let confine (info: ProcessStartInfo) =
            for variable in [ "TEMP"; "TMP"; "TMPDIR" ] do info.Environment[variable] <- temporary
            info.Environment["DOTNET_EnableDiagnostics"] <- "0"
        let sdkVersion =
            let info = ProcessStartInfo(executable)
            confine info
            info.ArgumentList.Add("--version")
            info.UseShellExecute <- false
            info.RedirectStandardOutput <- true
            info.RedirectStandardError <- true
            use queryOwner = scope.Start(info)
            let query = queryOwner.Handle
            let response = query.StandardOutput.ReadToEndAsync()
            let _errors = query.StandardError.ReadToEndAsync()
            if not (query.WaitForExit(30000)) then failwith "SDK version query timed out"
            if query.ExitCode <> 0 then failwith "SDK version query failed"
            let text = response.GetAwaiter().GetResult().Trim()
            text
        let fsi = Path.Combine(dotnetRoot, "sdk", sdkVersion, "FSharp", "fsi.dll")
        let info = ProcessStartInfo(executable)
        do
            if not (File.Exists(fsi)) then failwith "fsi.dll of the selected SDK is missing"
            for argument in [ "exec"; fsi; "--exec"; path ] do info.ArgumentList.Add(argument)
            info.UseShellExecute <- false
            confine info
            info.RedirectStandardInput <- true
            info.RedirectStandardOutput <- true
            info.RedirectStandardError <- true
        let owner = scope.Start(info)
        let processHandle = owner.Handle
        let stderr = processHandle.StandardError.ReadToEndAsync()
        member _.Id = processHandle.Id
        member _.Alive = not processHandle.HasExited
        member _.Send(line: string) =
            processHandle.StandardInput.WriteLine(line)
            processHandle.StandardInput.Flush()
        member _.Read(seconds: float) =
            let line = processHandle.StandardOutput.ReadLineAsync()
            if not (line.Wait(TimeSpan.FromSeconds(seconds))) then failwithf "%s did not answer within %.0f s" name seconds
            if isNull line.Result then
                stderr.Wait(TimeSpan.FromSeconds(5.0)) |> ignore
                failwithf "%s ended before responding" name
            line.Result
        member _.Kill() =
            owner.Kill()
            true
        interface IDisposable with
            member this.Dispose() =
                (owner :> IDisposable).Dispose()

    let assemblyReference () =
        sprintf "#r %A" (Assembly.Load("MeasurementHost").Location.Replace("\\", "/"))

    let contender scope root (directory: string) label =
        new Script(scope, root, label, [
            assemblyReference ()
            "let t = System.Reflection.Assembly.Load(\"MeasurementHost\").GetType(\"MeasurementHost.PlatformProbe\")"
            sprintf "t.GetMethod(\"RunPublishContender\").Invoke(null, [| box %A; box %A |]) |> ignore" directory label ])

    /// A lock client acquires through the experimental OS primitive on command and reports each outcome.
    let lockClient scope root (lockPath: string) label =
        new Script(scope, root, label, [
            assemblyReference ()
            "open System"
            "let acquire = Reflection.Assembly.Load(\"MeasurementHost\").GetType(\"MeasurementHost.FormalLock\").GetMethod(\"observedAcquire\", Reflection.BindingFlags.Static ||| Reflection.BindingFlags.NonPublic)"
            "let mutable held : IDisposable option = None"
            "let attempt () ="
            sprintf "    try held <- Some (acquire.Invoke(null, [| box %A |]) :?> IDisposable); true" lockPath
            "    with :? Reflection.TargetInvocationException as e when (e.InnerException :? IO.IOException) -> false"
            "printfn \"client pid=%d\" Environment.ProcessId"
            "let mutable running = true"
            "while running do"
            "    match (match Console.In.ReadLine() with null -> \"quit\" | line -> line).Split(' ') with"
            "    | [| \"try\" |] -> printfn \"%s\" (if attempt () then \"acquired\" else \"busy\")"
            "    | [| \"poll\"; limit; interval |] ->"
            "        let clock = Diagnostics.Stopwatch.StartNew()"
            "        let mutable attempts = 0"
            "        let mutable acquired = false"
            "        while not acquired && clock.ElapsedMilliseconds < int64 limit do"
            "            attempts <- attempts + 1"
            "            acquired <- attempt ()"
            "            if not acquired then Threading.Thread.Sleep(int interval)"
            "        printfn \"%s %d %d\" (if acquired then \"acquired\" else \"busy\") clock.ElapsedMilliseconds attempts"
            "    | [| \"release\" |] -> held |> Option.iter (fun h -> h.Dispose()); held <- None; printfn \"released\""
            "    | _ -> running <- false"
            "    Console.Out.Flush()" ])

    let field (line: string) index = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).[index]

// GH-164 AC-9: record no-replace publication, flush results and the experimental lock between separate processes.
// The experiment records observations; the only asserted outcomes are fixture validity and cleanup.
type PublishLockExperiment(output: Xunit.Abstractions.ITestOutputHelper) =
    let rounds = 50
    let crashRounds = 3
    let lockRounds = 5
    let size = 1 <<< 20

    [<PublishLockExperimentFact>]
    member _.``publish flush and lock between processes`` () =
        let probe = probe ()
        Assert.True(not (isNull (probe.GetMethod("RunPublishContender"))), "publish contender probe is missing")
        let root = IO.Path.Combine(IO.Path.GetTempPath(), "gh164-publish-" + Guid.NewGuid().ToString("N"))
        let scripts = IO.Path.Combine(root, "scripts")
        let publish = IO.Path.Combine(root, "publish")
        let scope = Experiment.ProcessScope()
        try
            for directory in [ scripts; publish ] do IO.Directory.CreateDirectory(directory) |> ignore
            output.WriteLine("platform os={0} runtime={1} frequency={2}", Runtime.InteropServices.RuntimeInformation.OSDescription, Environment.Version, Diagnostics.Stopwatch.Frequency)
            for line in probe.GetMethod("ObserveFlush").Invoke(null, [| box publish |]) :?> string array do output.WriteLine("flush {0}", line)
            let payload seed = probe.GetMethod("PublishPayload").Invoke(null, [| box seed; box size |]) :?> byte array
            let a = Experiment.contender scope scripts publish "a"
            let b = Experiment.contender scope scripts publish "b"
            let contenders = [| a, 1; b, 2 |]
            for script, _ in contenders do Experiment.field (script.Read(120.0)) 1 |> ignore
            let expected = dict [ 1, payload 1; 2, payload 2 ]
            let mutable singleWinner = 0
            let mutable overlapped = 0
            let mutable reads = 0
            let mutable partialReads = 0
            let loserErrors = Collections.Generic.Dictionary<int, int>()
            for round in 1..rounds do
                let destination = IO.Path.Combine(publish, sprintf "published.%d" round)
                for script, seed in contenders do script.Send(sprintf "prepare %d %d %d" round size seed)
                let ready = [| for script, _ in contenders -> script.Read(60.0) |]
                let sources = [| for line in ready -> IO.Path.Combine(publish, Experiment.field line 2) |]
                let complete =
                    Array.forall2 (fun (line: string) (source: string) -> int64 (Experiment.field line 3) = int64 size && IO.FileInfo(source).Length = int64 size) ready sources
                    && MeasurementHost.PlatformProbe.PublishSourcesMatch([| expected[1]; expected[2] |], sources |> Array.map IO.File.ReadAllBytes)
                probe.GetMethod("ValidatePublishRound").Invoke(null, [|
                    box (sources |> Array.forall (fun s -> IO.Path.GetDirectoryName(s) = IO.Path.GetDirectoryName(destination)))
                    box complete
                    box (not (IO.File.Exists(destination)))
                    box (a.Id <> b.Id && a.Id <> Environment.ProcessId && b.Id <> Environment.ProcessId) |]) |> ignore
                // A reader polls the destination name for the whole round and classifies every successful read.
                use stop = new Threading.CancellationTokenSource()
                let reader = Threading.Tasks.Task.Run(fun () ->
                    let mutable seen = 0
                    let mutable partial = 0
                    while not stop.IsCancellationRequested do
                        try
                            use stream = new IO.FileStream(destination, IO.FileMode.Open, IO.FileAccess.Read, IO.FileShare.ReadWrite ||| IO.FileShare.Delete, 4096, IO.FileOptions.Asynchronous)
                            use copy = new IO.MemoryStream()
                            stream.CopyToAsync(copy, stop.Token).GetAwaiter().GetResult()
                            let bytes = copy.ToArray()
                            seen <- seen + 1
                            if not (bytes = expected[1] || bytes = expected[2]) then partial <- partial + 1
                        with :? IO.IOException | :? UnauthorizedAccessException | :? OperationCanceledException -> ()
                    seen, partial)
                let release = Diagnostics.Stopwatch.GetTimestamp() + Diagnostics.Stopwatch.Frequency / 5L
                let moved =
                    try
                        for script, _ in contenders do script.Send(sprintf "go %d %d %s" round release (IO.Path.GetFileName(destination)))
                        let lines = [| for script, _ in contenders -> script.Read(60.0) |]
                        // Keep reading a little after both calls returned so a late partial state would still be seen.
                        Threading.Thread.Sleep(20)
                        lines
                    finally
                        // The reader must stop on every path so that no handle on the destination outlives the round.
                        MeasurementHost.PlatformProbe.StopExperimentReader(stop, reader :> Threading.Tasks.Task, TimeSpan.FromSeconds(10.0))
                let seen, partial = reader.Result
                reads <- reads + seen
                partialReads <- partialReads + partial
                let results = [| for line in moved -> bool.Parse(Experiment.field line 2), int (Experiment.field line 3), int64 (Experiment.field line 4), int64 (Experiment.field line 5) |]
                let winners = results |> Array.filter (fun (ok, _, _, _) -> ok) |> Array.length
                let (_, _, s1, f1), (_, _, s2, f2) = results[0], results[1]
                // These timestamps bracket the native call in user space; overlapping intervals do not prove kernel concurrency.
                if s1 <= f2 && s2 <= f1 then overlapped <- overlapped + 1
                let final = IO.File.ReadAllBytes(destination)
                let winnerSeed = [ 1; 2 ] |> List.tryFind (fun seed -> final = expected[seed])
                let winnerMatches = MeasurementHost.PlatformProbe.PublishWinnerMatches([| expected[1]; expected[2] |], results |> Array.map (fun (ok, _, _, _) -> ok), final)
                // Contender a wrote seed 1 and contender b seed 2; a loser's temporary file must keep its bytes.
                let losersIntact =
                    results |> Array.mapi (fun index (ok, _, _, _) -> ok || (IO.File.Exists(sources[index]) && IO.File.ReadAllBytes(sources[index]) = expected[index + 1])) |> Array.forall id
                for ok, error, _, _ in results do
                    if not ok then loserErrors[error] <- (match loserErrors.TryGetValue(error) with | true, n -> n + 1 | _ -> 1)
                if winnerMatches && losersIntact then singleWinner <- singleWinner + 1
                output.WriteLine("publish round {0}: winners={1} destination={2} losersIntact={3} overlap={4} errors={5} reads={6} partialReads={7}", round, winners, (match winnerSeed with Some s -> string s | None -> "other"), losersIntact, (s1 <= f2 && s2 <= f1), String.Join(",", results |> Array.map (fun (_, e, _, _) -> e)), seen, partial)
                for source in sources do if IO.File.Exists(source) then IO.File.Delete(source)
                IO.File.Delete(destination)
            output.WriteLine("publish summary rounds={0} singleWinnerWithIntactLoser={1} overlappedCalls={2} destinationReads={3} partialReads={4} loserErrors={5}", rounds, singleWinner, overlapped, reads, partialReads, String.Join(",", loserErrors |> Seq.map (fun pair -> sprintf "%d:%d" pair.Key pair.Value)))
            for script, _ in contenders do script.Send("quit")
            // A contender killed after a half write leaves only its temporary name; the destination never appears.
            for round in 1..crashRounds do
                use crashing = Experiment.contender scope scripts publish (sprintf "crash%d" round)
                crashing.Read(120.0) |> ignore
                crashing.Send(sprintf "partial %d %d 3" round size)
                let line = crashing.Read(60.0)
                let temporary = IO.Path.Combine(publish, Experiment.field line 2)
                Assert.True(crashing.Kill(), "crash contender did not exit")
                let names = IO.Directory.GetFiles(publish) |> Array.map IO.Path.GetFileName
                output.WriteLine("crash round {0}: writtenBytes={1} temporaryBytes={2} filesInDirectory={3}", round, Experiment.field line 3, IO.FileInfo(temporary).Length, String.Join(",", names))
                IO.File.Delete(temporary)
            // Lock: the holder and the contender are both separate processes; the observer also tries once in process.
            let lockPath = IO.Path.Combine(root, "lock")
            let contender = Experiment.lockClient scope scripts lockPath "lockcontender"
            contender.Read(120.0) |> ignore
            IO.File.WriteAllText(lockPath, "existing")
            for round in 1..lockRounds do
                let existed = IO.File.Exists(lockPath)
                use holder = Experiment.lockClient scope scripts lockPath (sprintf "holder%d" round)
                let holderPid = int ((Experiment.field (holder.Read(120.0)) 1).Substring(4))
                holder.Send("try")
                let reported = holder.Read(60.0) = "acquired"
                let alive = holder.Alive
                probe.GetMethod("ValidateLockRound").Invoke(null, [| box existed; box (holderPid = holder.Id && holderPid <> Environment.ProcessId); box reported; box alive |]) |> ignore
                contender.Send("try")
                let otherProcess = contender.Read(60.0)
                let inProcess =
                    try
                        (MeasurementHost.FormalLock.observedAcquire lockPath).Dispose()
                        "acquired"
                    with :? IO.IOException -> "busy"
                // A holder that stays alive but idle is the stale-holder case: there is no expiry in the primitive.
                contender.Send("poll 5000 250")
                let whileAlive = contender.Read(60.0)
                let aliveBeforeKill = holder.Alive
                Assert.True(holder.Kill(), "lock holder did not exit")
                contender.Send("poll 10000 1")
                let afterKill = contender.Read(60.0)
                let leftBehind = IO.File.Exists(lockPath)
                contender.Send("release")
                Assert.Equal("released", contender.Read(60.0))
                let bytes = if leftBehind then IO.File.ReadAllText(lockPath) else ""
                output.WriteLine("lock round {0}: contender={1} observer={2} idleHolder5000ms={3} holderAliveBeforeKill={4} afterKill={5} fileLeft={6} contentUnchanged={7}", round, otherProcess, inProcess, whileAlive, aliveBeforeKill, afterKill, leftBehind, (bytes = "existing"))
            contender.Send("quit")
        finally
            MeasurementHost.PlatformProbe.CleanupExperimentScope(scope.CleanupActions(), Action(fun () -> if IO.Directory.Exists(root) then IO.Directory.Delete(root, true)))
