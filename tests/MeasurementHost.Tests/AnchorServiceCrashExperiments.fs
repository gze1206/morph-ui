module MeasurementHost.AnchorServiceCrashExperiments

open System
open System.IO
open System.Diagnostics
open System.Security.Cryptography
open Xunit
open MeasurementHost.AnchorService

let private shouldRun isWindows enabled ci =
    MeasurementHost.PlatformProbe.ShouldRunPublishLockExperiment(isWindows, enabled, ci)

[<AttributeUsage(AttributeTargets.Method)>]
type AnchorCrashFactAttribute() as this =
    inherit FactAttribute()
    do
        let ci = not (String.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")))
        if not (shouldRun (OperatingSystem.IsWindows()) (Environment.GetEnvironmentVariable("GH164_ANCHOR_CRASH_EXPERIMENT") = "1") ci) then
            this.Skip <- "anchor crash experiment requires Windows, explicit opt-in and a non-CI environment"

let private childScript (assembly: string) =
    (sprintf "#r %A\n" (assembly.Replace("\\", "/"))) + """
open System
open System.IO
open System.Text
open System.Security.Cryptography
open MeasurementHost.AnchorService
open MeasurementHost.AnchorContract
open MeasurementHost.FileAnchorCopy

let phase = fsi.CommandLineArgs[1]
let directory = fsi.CommandLineArgs[2]
let headFile = fsi.CommandLineArgs[3]
let keyFile = fsi.CommandLineArgs[4]
let logDirectory = fsi.CommandLineArgs[5]
let genPath sequence = Path.Combine(logDirectory, sprintf "generation-%020d.bin" sequence)
let decisionPath sequence = Path.Combine(logDirectory, sprintf "decision-%020d.bin" sequence)
let writeGeneration (entry: GenerationEntry) =
    let fields = [ string entry.BasedOn.Sequence; entry.BasedOn.Hash; string entry.Previous.Sequence; entry.Previous.Hash; string entry.Head.Sequence; entry.Head.Hash; string entry.Generation; string entry.Fenced ]
    let bytes = Encoding.UTF8.GetBytes(String.concat "|" fields)
    use output = new FileStream(genPath entry.Head.Sequence, FileMode.CreateNew, FileAccess.Write, FileShare.Read)
    output.Write(bytes, 0, bytes.Length)
    output.Flush(true)
let writeDecision (entry: DecisionEntry) =
    let bytes = MeasurementHost.AnchorRecord.encode entry.Record
    use output = new FileStream(decisionPath entry.Head.Sequence, FileMode.CreateNew, FileAccess.Write, FileShare.Read)
    use writer = new BinaryWriter(output, Encoding.UTF8, true)
    writer.Write(bytes.Length)
    writer.Write(bytes)
    writer.Write(entry.Signature)
    writer.Flush()
    output.Flush(true)
let mark point =
    if phase = point then
        printfn "READY %d" Environment.ProcessId
        Console.Out.Flush()
        Threading.Thread.Sleep(Threading.Timeout.Infinite)
let readHead () =
    let fields = File.ReadAllText(headFile).Split('|')
    { Sequence = Int64.Parse(fields[0]); Hash = fields[1] }
let writeHead (head: LogHead) =
    use output = new FileStream(headFile, FileMode.Create, FileAccess.Write, FileShare.Read)
    let bytes = Encoding.UTF8.GetBytes(string head.Sequence + "|" + head.Hash)
    output.Write(bytes, 0, bytes.Length)
    output.Flush(true)
let advance (head: LogHead) = { Sequence = head.Sequence + 1L; Hash = (head.Sequence + 1L).ToString("x").PadLeft(64, '0') }
let initialHead: LogHead = { Sequence = 0L; Hash = String.replicate 64 "a" }
let initial: MeasurementHost.AnchorRecord.AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "b"; KeyId = "key" }
let first = { initial with Sequence = 1L; Hash = String.replicate 64 "c" }
let second = { initial with Sequence = 2L; Hash = String.replicate 64 "d" }
let mutable lastGeneration: GenerationEntry option = None
let mutable lastDecision: DecisionEntry option = None
let mutable decisionWrites = 0
let genlog = { new IGenerationLog with
                   member _.Request(basedOn, generation) =
                       let previous = readHead ()
                       let value = { BasedOn = basedOn; Previous = previous; Head = advance previous; Generation = generation; Fenced = basedOn <> previous }
                       writeGeneration value
                       writeHead value.Head
                       lastGeneration <- Some value
                       Some value
                   member _.Read(sequence) = lastGeneration |> Option.filter (fun value -> value.Head.Sequence = sequence && File.Exists(genPath sequence)) }
let log = { new IDecisionLog with
                member _.Append(record, signature) =
                    mark "before-log"
                    decisionWrites <- decisionWrites + 1
                    let previous = readHead ()
                    let value = { Previous = previous; Head = advance previous; Record = record; Signature = signature }
                    writeDecision value
                    writeHead value.Head
                    lastDecision <- Some value
                    mark "after-log"
                    Some value
                member _.Read(sequence) = lastDecision |> Option.filter (fun value -> value.Head.Sequence = sequence && File.Exists(decisionPath sequence)) }
let store = createStore directory initialHead
let generations = store :> IGenerationCopy
let actual = store :> IDecisionCopy
let decisions = { new IDecisionCopy with
                      member _.ReadDecisions() = actual.ReadDecisions()
                      member _.AppendDecision(value) =
                          mark "before-copy"
                          let saved = actual.AppendDecision(value)
                          mark "after-copy"
                          saved }
use key = ECDsa.Create()
let mutable consumed = 0
key.ImportPkcs8PrivateKey(ReadOnlySpan<byte>(File.ReadAllBytes keyFile), &consumed)
let service = DecisionService(GenerationService(genlog, generations), generations, decisions, log, initial, key, "key")
if phase.StartsWith("verify-") then
    let started = service.Start(2L)
    if phase = "verify-fenced" then
        if started || not lastGeneration.Value.Fenced then failwith "missing fence"
        if service.Compare({ OperationId = "op2"; Expected = initial; Next = first }).IsSome || decisionWrites <> 0 then failwith "CAS sent after fence"
        printfn "RESULT fenced"
    else
        if not started then failwith "matching head did not restart"
        let expected, requested, result = if phase = "verify-advanced" then first, second, "advanced" else initial, first, "initial"
        if service.Compare({ OperationId = "op2"; Expected = expected; Next = requested }) <> Some Applied then failwith "CAS did not resume"
        printfn "RESULT %s" result
else
    if not (service.Start(1L)) then failwith "initial service failed"
    mark "before-calc"
    if service.Compare({ OperationId = "op1"; Expected = initial; Next = first }) <> Some Applied then failwith "decision failed"
    mark "before-response"
    if phase = "after-response" then printfn "RESPONSE applied"; Console.Out.Flush()
    mark "after-response"
    failwith "termination point was not reached"
"""

let private cleanupRoot root cleanable =
    if cleanable then Directory.Delete(root, true)
    not (Directory.Exists(root))

[<Fact>]
let ``anchor crash experiment requires opt in windows and no CI`` () =
    Assert.True(shouldRun true true false)
    Assert.False(shouldRun false true false)
    Assert.False(shouldRun true false false)
    Assert.False(shouldRun true true true)

[<Fact>]
let ``anchor crash experiment removes its scratch directory`` () =
    let root = Path.Combine(Path.GetTempPath(), "gh164-anchor-cleanup-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        File.WriteAllText(Path.Combine(root, "fixture"), "test")
        Assert.True(cleanupRoot root true)
    finally
        if Directory.Exists(root) then Directory.Delete(root, true)

let private observeTermination () : string list =
    let root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "gh164-anchor-kill-" + Guid.NewGuid().ToString("N")))
    let tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + string Path.DirectorySeparatorChar
    if not (root.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase)) || not (Path.GetFileName(root).StartsWith("gh164-anchor-kill-", StringComparison.Ordinal)) then failwith "invalid experiment root"
    Directory.CreateDirectory(root) |> ignore
    let mutable cleanable = true
    let runtime = Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory()
    let dotnetRoot = Path.GetFullPath(Path.Combine(runtime, "..", "..", ".."))
    let dotnet = Path.Combine(dotnetRoot, "dotnet.exe")
    let fsi = Path.Combine(dotnetRoot, "sdk", "11.0.100", "FSharp", "fsi.dll")
    try
        Assert.True(File.Exists(fsi))
        let phases = [ "before-calc", "initial"; "before-log", "initial"; "after-log", "fenced"; "before-copy", "fenced"; "after-copy", "advanced"; "before-response", "advanced"; "after-response", "advanced" ]
        [ for phase, expected in phases do
            let caseDir = Path.Combine(root, phase)
            let local = Path.Combine(caseDir, "local")
            let logDirectory = Path.Combine(caseDir, "log")
            let temp = Path.Combine(caseDir, "temp")
            Directory.CreateDirectory(logDirectory) |> ignore
            Directory.CreateDirectory(local) |> ignore
            Directory.CreateDirectory(temp) |> ignore
            let headFile = Path.Combine(caseDir, "log-head.txt")
            let keyFile = Path.Combine(caseDir, "test-key.bin")
            let script = Path.Combine(caseDir, "child.fsx")
            File.WriteAllText(headFile, "0|" + String.replicate 64 "a")
            use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
            File.WriteAllBytes(keyFile, key.ExportPkcs8PrivateKey())
            File.WriteAllText(script, childScript typeof<LogHead>.Assembly.Location)
            let start argument =
                let info = ProcessStartInfo(dotnet)
                for item in [ "exec"; fsi; "--exec"; script; argument; local; headFile; keyFile; logDirectory ] do info.ArgumentList.Add(item)
                info.UseShellExecute <- false
                info.RedirectStandardOutput <- true
                info.RedirectStandardError <- true
                info.Environment["TEMP"] <- temp
                info.Environment["TMP"] <- temp
                info.Environment["DOTNET_EnableDiagnostics"] <- "0"
                Process.Start(info)
            use child = start phase
            let errors = child.StandardError.ReadToEndAsync()
            try
                let line () =
                    let value = child.StandardOutput.ReadLineAsync()
                    Assert.True(value.Wait(TimeSpan.FromSeconds(60.0)), "service did not reach termination point")
                    if isNull value.Result then
                        Assert.True(child.WaitForExit(30000))
                        failwithf "service exited at %s: %s" phase (errors.GetAwaiter().GetResult())
                    value.Result
                if phase = "after-response" then Assert.Equal("RESPONSE applied", line())
                Assert.Equal(sprintf "READY %d" child.Id, line())
                child.Kill(true)
                Assert.True(child.WaitForExit(30000), "service termination was not confirmed")
            finally
                try
                    if not child.HasExited then child.Kill(true)
                    if not (child.WaitForExit(30000)) then cleanable <- false
                with _ -> cleanable <- false; reraise()
            Assert.True(File.Exists(Path.Combine(logDirectory, "generation-00000000000000000001.bin")), "generation log record is missing")
            let decisionPath = Path.Combine(logDirectory, "decision-00000000000000000002.bin")
            let hasDecision = phase <> "before-calc" && phase <> "before-log"
            Assert.Equal(hasDecision, File.Exists(decisionPath))
            if hasDecision then
                use input = new BinaryReader(File.OpenRead(decisionPath))
                let length = input.ReadInt32()
                Assert.InRange(length, 1, 65536)
                let bytes = input.ReadBytes(length)
                let signature = input.ReadBytes(64)
                Assert.Equal(input.BaseStream.Length, input.BaseStream.Position)
                Assert.True(MeasurementHost.AnchorRecord.verifyForKey "key" key bytes signature)
                Assert.Equal("op1", (MeasurementHost.AnchorRecord.decode bytes).Value.OperationId)
            use verify = start ("verify-" + expected)
            let verifyErrors = verify.StandardError.ReadToEndAsync()
            let output = verify.StandardOutput.ReadToEndAsync()
            try
                Assert.True(verify.WaitForExit(60000), "restart verification timed out")
                if verify.ExitCode <> 0 then failwithf "restart failed at %s: %s" phase (verifyErrors.GetAwaiter().GetResult())
                Assert.Equal("RESULT " + expected, output.GetAwaiter().GetResult().Trim())
            finally
                try
                    if not verify.HasExited then verify.Kill(true)
                    if not (verify.WaitForExit(30000)) then cleanable <- false
                with _ -> cleanable <- false; reraise()
            printfn "OBSERVED %s:%s" phase expected
            yield phase + ":" + expected ]
    finally
        if not (cleanupRoot root cleanable) then failwith "experiment cleanup did not complete"

// GH-164 AC-9: service process termination must preserve the log authority and restoration fence.
[<AnchorCrashFact>]
let ``anchor service process termination preserves the log boundary`` () =
    let expected = [ "before-calc:initial"; "before-log:initial"; "after-log:fenced"; "before-copy:fenced"; "after-copy:advanced"; "before-response:advanced"; "after-response:advanced" ]
    Assert.Equal<string list>(expected, observeTermination())

[<AttributeUsage(AttributeTargets.Method)>]
type CoupledCrashFactAttribute() as this =
    inherit FactAttribute()
    do
        let ci = not (String.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")))
        if not (shouldRun (OperatingSystem.IsWindows()) (Environment.GetEnvironmentVariable("GH164_COUPLED_CRASH_EXPERIMENT") = "1") ci) then
            this.Skip <- "coupled crash experiment requires Windows, explicit opt-in and a non-CI environment"

let private coupledChildScript (assembly: string) =
    (sprintf "#r %A\n" (assembly.Replace("\\", "/"))) + """
open System
open System.IO
open System.Security.Cryptography
open MeasurementHost.AnchorService
open MeasurementHost.AnchorContract
open MeasurementHost.AnchorRecord
open MeasurementHost.ObserverSigner
open MeasurementHost.ObserverDirectory
open MeasurementHost.FileAnchorCopy

let phase, local, logDir = fsi.CommandLineArgs[1], fsi.CommandLineArgs[2], fsi.CommandLineArgs[3]
let observerFile, serviceFile, genesisHash = fsi.CommandLineArgs[4], fsi.CommandLineArgs[5], fsi.CommandLineArgs[6]
let key path =
    let result = ECDsa.Create()
    let mutable consumed = 0
    result.ImportPkcs8PrivateKey(ReadOnlySpan<byte>(File.ReadAllBytes(path)), &consumed)
    result
use observer = key observerFile
use serviceKey = key serviceFile
let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
let first = { initial with Sequence = 1L; Hash = String.replicate 64 "b" }
let second = { first with Sequence = 2L; Hash = String.replicate 64 "c" }
let third = { second with Sequence = 3L; Hash = String.replicate 64 "d" }
let signer = Signer(DirectoryLog(logDir), initial, observer, "observer", serviceKey, "service")
let binding = Binding(signer)
let mark point =
    if phase = point then
        printfn "READY %d" Environment.ProcessId
        Console.Out.Flush()
        Threading.Thread.Sleep(Threading.Timeout.Infinite)
let actualLog = binding :> IDecisionLog
let log = { new IDecisionLog with
    member _.Append(record, signature) =
        mark "before-log"
        let value = actualLog.Append(record, signature)
        mark "after-log"
        value
    member _.Read(sequence) = actualLog.Read(sequence) }
let genesis: LogHead = { Sequence = 0L; Hash = genesisHash }
let copy = createStore local genesis
let generations = copy :> IGenerationCopy
let actualCopy = copy :> IDecisionCopy
let decisions = { new IDecisionCopy with
    member _.ReadDecisions() = actualCopy.ReadDecisions()
    member _.AppendDecision(entry) =
        mark "before-copy"
        let result = actualCopy.AppendDecision(entry)
        mark "after-copy"
        result }
let service = DecisionService(GenerationService(binding :> IGenerationLog, generations), generations, decisions, log, initial, serviceKey, "service")
let generation = if phase = "verify-third" then 3L elif phase.StartsWith("verify-") || phase = "kill-second" then 2L else 1L
let started = service.Start(generation)
if phase = "verify-fenced" then
    if started || service.Compare({ OperationId = "blocked"; Expected = initial; Next = first }).IsSome then failwith "fence missing"
    printfn "RESULT fenced"
else
    if not started then failwith "service did not start"
    let expected, next =
        if phase = "verify-advanced" || phase = "kill-second" then first, second
        elif phase = "verify-third" then second, third
        else initial, first
    let operation = if generation = 1L then "op1" elif generation = 2L then "op2" else "op3"
    if service.Compare({ OperationId = operation; Expected = expected; Next = next }) <> Some Applied then failwith "decision not applied"
    if phase = "kill-second" then
        printfn "READY %d" Environment.ProcessId
        Console.Out.Flush()
        Threading.Thread.Sleep(Threading.Timeout.Infinite)
    elif phase.StartsWith("verify-") then printfn "RESULT applied"
    else failwith "termination point not reached"
"""

// GH-164 AC-9: forced termination observes the coupled local signer and service history.
[<CoupledCrashFact>]
let ``coupled service and observer survive injected termination`` () =
    let root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "gh164-coupled-kill-" + Guid.NewGuid().ToString("N")))
    let tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + string Path.DirectorySeparatorChar
    if not (root.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase)) || not (Path.GetFileName(root).StartsWith("gh164-coupled-kill-", StringComparison.Ordinal)) then failwith "invalid experiment root"
    Directory.CreateDirectory(root) |> ignore
    let mutable cleanable = true
    let runtime = Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory()
    let dotnetRoot = Path.GetFullPath(Path.Combine(runtime, "..", "..", ".."))
    let dotnet = Path.Combine(dotnetRoot, "dotnet.exe")
    let fsi = Path.Combine(dotnetRoot, "sdk", "11.0.100", "FSharp", "fsi.dll")
    try
        Assert.True(File.Exists(fsi))
        for phase, expected in [ "before-log", "initial"; "after-log", "fenced"; "before-copy", "fenced"; "after-copy", "advanced" ] do
            let caseDir = Path.Combine(root, phase)
            let local, logDir, temp = Path.Combine(caseDir, "local"), Path.Combine(caseDir, "log"), Path.Combine(caseDir, "temp")
            Directory.CreateDirectory(local) |> ignore
            Directory.CreateDirectory(logDir) |> ignore
            Directory.CreateDirectory(temp) |> ignore
            use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
            use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
            let observerFile, serviceFile, script = Path.Combine(caseDir, "observer-key"), Path.Combine(caseDir, "service-key"), Path.Combine(caseDir, "child.fsx")
            File.WriteAllBytes(observerFile, observer.ExportPkcs8PrivateKey())
            File.WriteAllBytes(serviceFile, serviceKey.ExportPkcs8PrivateKey())
            File.WriteAllText(script, coupledChildScript typeof<LogHead>.Assembly.Location)
            let initial: MeasurementHost.AnchorRecord.AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
            let signer = MeasurementHost.ObserverSigner.Signer(MeasurementHost.ObserverDirectory.DirectoryLog(logDir), initial, observer, "observer", serviceKey, "service")
            let genesis = signer.Head().Value
            let start argument =
                let info = ProcessStartInfo(dotnet)
                for item in [ "exec"; fsi; "--exec"; script; argument; local; logDir; observerFile; serviceFile; genesis.Hash ] do info.ArgumentList.Add(item)
                info.UseShellExecute <- false
                info.RedirectStandardOutput <- true
                info.RedirectStandardError <- true
                info.Environment["TEMP"] <- temp
                info.Environment["TMP"] <- temp
                info.Environment["DOTNET_EnableDiagnostics"] <- "0"
                Process.Start(info)
            let stopAt argument =
                use child = start argument
                let errors = child.StandardError.ReadToEndAsync()
                try
                    let line = child.StandardOutput.ReadLineAsync()
                    Assert.True(line.Wait(TimeSpan.FromSeconds(60.0)), "coupled service did not reach termination point")
                    if isNull line.Result then
                        Assert.True(child.WaitForExit(30000))
                        failwithf "coupled service exited at %s: %s" argument (errors.GetAwaiter().GetResult())
                    Assert.Equal(sprintf "READY %d" child.Id, line.Result)
                    child.Kill(true)
                    Assert.True(child.WaitForExit(30000), "coupled termination was not confirmed")
                finally
                    try
                        if not child.HasExited then child.Kill(true)
                        if not (child.WaitForExit(30000)) then cleanable <- false
                    with _ -> cleanable <- false; reraise()
            let verify argument result =
                use child = start argument
                let errors = child.StandardError.ReadToEndAsync()
                let output = child.StandardOutput.ReadToEndAsync()
                try
                    Assert.True(child.WaitForExit(60000), "coupled restart timed out")
                    if child.ExitCode <> 0 then failwithf "coupled restart failed at %s: %s" argument (errors.GetAwaiter().GetResult())
                    Assert.Equal("RESULT " + result, output.GetAwaiter().GetResult().Trim())
                finally
                    try
                        if not child.HasExited then child.Kill(true)
                        if not (child.WaitForExit(30000)) then cleanable <- false
                    with _ -> cleanable <- false; reraise()
            stopAt phase
            let firstDecision = signer.ReadDecision(3L)
            Assert.Equal(phase <> "before-log", firstDecision.IsSome)
            if firstDecision.IsSome then Assert.Equal("applied", firstDecision.Value.Record.Decision)
            if phase = "after-copy" then
                stopAt "kill-second"
                verify "verify-third" "applied"
            else verify ("verify-" + expected) (if expected = "fenced" then "fenced" else "applied")
            let head = signer.Head().Value
            let decisions = [ for sequence in 1L..head.Sequence do match signer.ReadDecision(sequence) with | Some entry -> yield entry | None -> () ]
            let expectedIds =
                match phase with
                | "before-log" -> [ "op2" ]
                | "after-log" | "before-copy" -> [ "op1" ]
                | "after-copy" -> [ "op1"; "op2"; "op3" ]
                | _ -> failwith "unexpected phase"
            Assert.Equal<string list>(expectedIds, decisions |> List.map (fun entry -> entry.Record.OperationId))
            Assert.Equal<string list>(List.replicate expectedIds.Length "applied", decisions |> List.map (fun entry -> entry.Record.Decision))
            printfn "OBSERVED coupled %s:%s decisions=%d" phase expected decisions.Length
    finally
        if not (cleanupRoot root cleanable) then failwith "coupled experiment cleanup did not complete"
