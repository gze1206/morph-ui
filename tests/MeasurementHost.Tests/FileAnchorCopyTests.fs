module MeasurementHost.FileAnchorCopyTests

open System
open System.IO
open Xunit
open MeasurementHost.AnchorService
open MeasurementHost.AnchorContract
open MeasurementHost.FileAnchorCopy
open MeasurementHost.FormalAttempt

let private inDirectory action =
    let directory = Path.Combine(Path.GetTempPath(), "morph-anchor-copy-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(directory) |> ignore
    try action directory finally Directory.Delete(directory, true)

let private head: LogHead = { Sequence = 0L; Hash = String.replicate 64 "a" }
let private next: LogHead = { Sequence = 1L; Hash = String.replicate 64 "b" }
let private entry = { BasedOn = head; Previous = head; Head = next; Generation = 1L; Fenced = false }
let private publish directory name (bytes: byte array) =
    File.WriteAllBytes(Path.Combine(directory, name), bytes)
    Durable

// GH-164 AC-9: a confirmed generation survives a new copy instance.
[<Fact>]
let ``file copy persists confirmed generation and reloads it`` () = inDirectory (fun directory ->
    let copy = Store(directory, head, publish) :> IGenerationCopy
    Assert.Equal(Some head, copy.ReadHead())
    Assert.True(copy.Append(entry))
    let reopened = Store(directory, head, publish) :> IGenerationCopy
    Assert.Equal(Some next, reopened.ReadHead())
    Assert.False(reopened.Append(entry)))

// GH-164 AC-9: uncertain publication blocks the instance rather than acknowledging a write.
[<Fact>]
let ``uncertain local publication blocks future reads and writes`` () = inDirectory (fun directory ->
    let copy = Store(directory, head, (fun dir name bytes -> publish dir name bytes |> ignore; Uncertain)) :> IGenerationCopy
    Assert.False(copy.Append(entry))
    Assert.Equal(None, copy.ReadHead())
    Assert.False(copy.Append(entry)))


// GH-164 AC-9: altered records, incomplete publication and unknown files block reads.
[<Fact>]
let ``file copy refuses damaged and unexpected files`` () = inDirectory (fun directory ->
    let copy = Store(directory, head, publish) :> IGenerationCopy
    Assert.True(copy.Append(entry))
    let path = Directory.GetFiles(directory) |> Array.exactlyOne
    let bytes = File.ReadAllBytes(path)
    bytes[bytes.Length - 41] <- bytes[bytes.Length - 41] ^^^ 2uy
    File.WriteAllBytes(path, bytes)
    Assert.Equal(None, copy.ReadHead())
    File.Delete(path)
    Assert.Equal(None, copy.ReadHead())
    File.WriteAllText(Path.Combine(directory, ".pending"), "partial")
    let reopened = Store(directory, head, publish) :> IGenerationCopy
    Assert.Equal(None, reopened.ReadHead()))

// GH-164 AC-9: a confirmed fence remains blocked after the copy is reopened.
[<Fact>]
let ``file copy retains fence after restart`` () = inDirectory (fun directory ->
    let other = { head with Hash = String.replicate 64 "c" }
    let fence = { entry with Previous = other; Fenced = true }
    let copy = Store(directory, head, publish) :> IGenerationCopy
    Assert.True(copy.Append(fence))
    Assert.Equal(None, copy.ReadHead())
    let reopened = Store(directory, head, publish) :> IGenerationCopy
    Assert.Equal(None, reopened.ReadHead())
    Assert.False(reopened.Append(entry)))

// GH-164 AC-9: a publisher that stores different bytes must never be acknowledged.
[<Fact>]
let ``file copy checks the exact published entry`` () = inDirectory (fun directory ->
    let changed = { entry with Generation = 2L }
    let publisher _ name (bytes: byte array) =
        let other = Store(directory, head, publish) :> IGenerationCopy
        Assert.True(other.Append(changed))
        Durable
    let copy = Store(directory, head, publisher) :> IGenerationCopy
    Assert.False(copy.Append(entry))
    Assert.Equal(None, copy.ReadHead()))

// GH-164 AC-9: stale entries and incorrectly named files cannot advance a local copy.
[<Fact>]
let ``file copy rejects stale based on and record name`` () =
    inDirectory (fun directory ->
        let copy = Store(directory, head, publish) :> IGenerationCopy
        let stale = { entry with BasedOn = { head with Hash = String.replicate 64 "d" } }
        Assert.False(copy.Append(stale))
        Assert.Equal(None, copy.ReadHead()))
    inDirectory (fun directory ->
        let copy = Store(directory, head, publish) :> IGenerationCopy
        Assert.True(copy.Append(entry))
        let path = Directory.GetFiles(directory) |> Array.exactlyOne
        File.Move(path, Path.Combine(directory, "wrong.record"))
        let reopened = Store(directory, head, publish) :> IGenerationCopy
        Assert.Equal(None, reopened.ReadHead()))

// GH-164 AC-9: generation and decision records share the same persistent log head.
[<Fact>]
let ``file copy persists decision after generation`` () = inDirectory (fun directory ->
    let store = Store(directory, head, publish)
    let generations = store :> IGenerationCopy
    let decisions = store :> IDecisionCopy
    Assert.True(generations.Append(entry))
    let after: LogHead = { Sequence = 2L; Hash = String.replicate 64 "c" }
    let record: MeasurementHost.AnchorRecord.Record = { HostId = "host"; InstallId = "install"; OperationId = "op"; KeyId = "key"; Expected = "old"; Requested = "new"; Decision = "applied"; Sequence = 2L; PreviousHash = next.Hash; ServiceGeneration = 1L }
    use key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256)
    let signature = MeasurementHost.AnchorRecord.sign key (MeasurementHost.AnchorRecord.encode record)
    let decision = { Previous = next; Head = after; Record = record; Signature = signature }
    Assert.True(decisions.AppendDecision(decision))
    Assert.Equal(Some after, generations.ReadHead())
    let reopenedStore = Store(directory, head, publish)
    let reopened = reopenedStore :> IDecisionCopy
    Assert.Equal(Some(after, [decision]), reopened.ReadDecisions())
    let generationHead: LogHead = { Sequence = 3L; Hash = String.replicate 64 "d" }
    let generation = { BasedOn = after; Previous = after; Head = generationHead; Generation = 2L; Fenced = false }
    Assert.True((reopenedStore :> IGenerationCopy).Append(generation))
    Assert.Equal(Some(generationHead, [decision]), reopened.ReadDecisions()))

// GH-164 AC-9: a decision requires the current generation and a unique operation ID.
[<Fact>]
let ``file copy rejects wrong generation and repeated decision`` () =
    let scenario wrong = inDirectory (fun directory ->
        let store = Store(directory, head, publish)
        let generations = store :> IGenerationCopy
        let decisions = store :> IDecisionCopy
        Assert.True(generations.Append(entry))
        let after: LogHead = { Sequence = 2L; Hash = String.replicate 64 "c" }
        let record: MeasurementHost.AnchorRecord.Record = { HostId = "host"; InstallId = "install"; OperationId = "op"; KeyId = "key"; Expected = "old"; Requested = "new"; Decision = "applied"; Sequence = 2L; PreviousHash = next.Hash; ServiceGeneration = if wrong then 2L else 1L }
        use key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256)
        let signed record = MeasurementHost.AnchorRecord.sign key (MeasurementHost.AnchorRecord.encode record)
        let decision = { Previous = next; Head = after; Record = record; Signature = signed record }
        if wrong then Assert.False(decisions.AppendDecision(decision))
        else
            Assert.True(decisions.AppendDecision(decision))
            let later: LogHead = { Sequence = 3L; Hash = String.replicate 64 "d" }
            let duplicate = { record with Sequence = 3L; PreviousHash = after.Hash }
            Assert.False(decisions.AppendDecision({ Previous = after; Head = later; Record = duplicate; Signature = signed duplicate })))
    scenario true
    scenario false

// GH-164 AC-9: changing a stored decision without updating its checksum blocks replay.
[<Fact>]
let ``file copy rejects modified decision bytes`` () = inDirectory (fun directory ->
    let store = Store(directory, head, publish)
    Assert.True((store :> IGenerationCopy).Append(entry))
    let after: LogHead = { Sequence = 2L; Hash = String.replicate 64 "c" }
    let record: MeasurementHost.AnchorRecord.Record = { HostId = "host"; InstallId = "install"; OperationId = "op"; KeyId = "key"; Expected = "old"; Requested = "new"; Decision = "applied"; Sequence = 2L; PreviousHash = next.Hash; ServiceGeneration = 1L }
    use key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256)
    let decision = { Previous = next; Head = after; Record = record; Signature = MeasurementHost.AnchorRecord.sign key (MeasurementHost.AnchorRecord.encode record) }
    Assert.True((store :> IDecisionCopy).AppendDecision(decision))
    let path = Path.Combine(directory, "00000000000000000002.record")
    let bytes = File.ReadAllBytes(path)
    let text = System.Text.Encoding.UTF8.GetBytes("\"op\"")
    let position = [0 .. bytes.Length - text.Length] |> List.find (fun i -> bytes[i..i+text.Length-1] = text)
    bytes[position + 2] <- byte 'q'
    File.WriteAllBytes(path, bytes)
    Assert.Equal(None, (store :> IDecisionCopy).ReadDecisions()))

// Test-only authenticated view of the injected decision log.
let private authenticatedLog (getHead: unit -> LogHead) (inner: IDecisionLog) =
    let mutable history: Map<int64, DecisionEntry> = Map.empty
    { new IDecisionLog with
        member _.Append(record, signature) =
            let result = inner.Append(record, signature)
            result |> Option.iter (fun entry -> history <- history.Add(entry.Head.Sequence, entry))
            result
        member _.Read(sequence) = inner.Read(sequence)
      interface IGenerationDecisionLog with
        member _.IsCurrentGeneration(_) = true
        member _.HeadForGeneration(_) = Some (getHead())
        member _.ReadForGeneration(sequence, _) = history.TryFind sequence
      interface IDecisionPresenceLog with
        member _.DecisionAt(sequence, _) =
            match history.TryFind sequence with
            | Some entry -> DecisionFound entry
            | None -> DecisionAbsent }

// GH-164 AC-9: CAS is sent only after generation confirmation and durable local copying.
[<Fact>]
let ``service commits a confirmed decision after generation`` () = inDirectory (fun directory ->
    let store = Store(directory, head, publish)
    let generationCopy = store :> IGenerationCopy
    let decisionCopy = store :> IDecisionCopy
    let mutable logHead = head
    let mutable generationEntry: GenerationEntry option = None
    let mutable decisionEntry: DecisionEntry option = None
    let mutable sends = 0
    let generationLog = { new IGenerationLog with
                              member _.Request(basedOn, generation) =
                                  let value = { BasedOn = basedOn; Previous = logHead; Head = next; Generation = generation; Fenced = false }
                                  logHead <- next
                                  generationEntry <- Some value
                                  Some value
                              member _.Read(_) = generationEntry }
    let log = { new IDecisionLog with
                    member _.Append(record, signature) =
                        sends <- sends + 1
                        let resultHead: LogHead = { Sequence = logHead.Sequence + 1L; Hash = String.replicate 64 "c" }
                        let value = { Previous = logHead; Head = resultHead; Record = record; Signature = signature }
                        decisionEntry <- Some value
                        logHead <- resultHead
                        Some value
                    member _.Read(_) = decisionEntry }
    let log = authenticatedLog (fun () -> logHead) log
    let initial: MeasurementHost.AnchorRecord.AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "d"; KeyId = "key" }
    let request = { OperationId = "op"; Expected = initial; Next = { initial with Sequence = 1L; Hash = String.replicate 64 "e" } }
    use key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256)
    let service = DecisionService(GenerationService(generationLog, generationCopy), generationCopy, decisionCopy, log, initial, key, "key")
    Assert.Equal(None, service.Compare(request))
    Assert.Equal(0, sends)
    Assert.True(service.Start(1L))
    Assert.Equal(Some Applied, service.Compare(request))
    Assert.Equal(1, sends)
    let savedHead, savedDecisions = decisionCopy.ReadDecisions().Value
    Assert.Equal(logHead, savedHead)
    Assert.Single(savedDecisions) |> ignore
    let current = request.Next
    let next = { current with Sequence = current.Sequence + 1L; Hash = String.replicate 64 "f" }
    let stale = { OperationId = "stale-key"; Expected = { current with KeyId = "other" }; Next = next }
    Assert.Equal(Some NotApplied, service.Compare(stale))
    Assert.Equal("not-applied", decisionEntry.Value.Record.Decision)
    Assert.Equal(2, sends)
    let changed = { OperationId = "changed-key"; Expected = current; Next = { next with KeyId = "other" } }
    Assert.Equal(None, service.Compare(changed))
    Assert.Equal(2, sends))

// GH-164 AC-9: a refused or unconfirmed log write and a failed local commit cannot return a decision.
[<Theory>]
[<InlineData("generation")>]
[<InlineData("reject")>]
[<InlineData("unconfirmed")>]
[<InlineData("changed")>]
[<InlineData("accepted")>]
[<InlineData("signature")>]
[<InlineData("local")>]
let ``service blocks CAS when generation log confirmation or local copy fails`` (mode: string) = inDirectory (fun directory ->
    let mutable logHead = head
    let mutable generationEntry: GenerationEntry option = None
    let mutable decisionEntry: DecisionEntry option = None
    let mutable sends = 0
    let publisher dir name bytes =
        if mode = "local" && name = "00000000000000000002.record" then
            publish dir name bytes |> ignore
            Uncertain
        else publish dir name bytes
    let store = Store(directory, head, publisher)
    let generationCopy = store :> IGenerationCopy
    let decisionCopy = store :> IDecisionCopy
    let genlog = { new IGenerationLog with
                       member _.Request(basedOn, generation) =
                           if mode = "generation" then None else
                           let value = { BasedOn = basedOn; Previous = logHead; Head = next; Generation = generation; Fenced = false }
                           logHead <- next
                           generationEntry <- Some value
                           Some value
                       member _.Read(_) = generationEntry }
    let log = { new IDecisionLog with
                    member _.Append(record, signature) =
                        sends <- sends + 1
                        if mode = "reject" then None else
                        let after: LogHead = { Sequence = 2L; Hash = String.replicate 64 "c" }
                        let storedRecord = if mode = "accepted" then { record with OperationId = "changed" } else record
                        let storedSignature = Array.copy signature
                        if mode = "signature" then storedSignature[0] <- storedSignature[0] ^^^ 1uy
                        let value = { Previous = logHead; Head = after; Record = storedRecord; Signature = storedSignature }
                        decisionEntry <- Some value
                        logHead <- after
                        Some value
                    member _.Read(_) =
                        if mode = "unconfirmed" then None
                        elif mode = "changed" then decisionEntry |> Option.map (fun e -> { e with Head = { e.Head with Hash = String.replicate 64 "f" } })
                        else decisionEntry }
    let log = authenticatedLog (fun () -> logHead) log
    let initial: MeasurementHost.AnchorRecord.AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "d"; KeyId = "key" }
    let request = { OperationId = "op"; Expected = initial; Next = { initial with Sequence = 1L; Hash = String.replicate 64 "e" } }
    use key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256)
    let service = DecisionService(GenerationService(genlog, generationCopy), generationCopy, decisionCopy, log, initial, key, "key")
    Assert.Equal(mode <> "generation", service.Start(1L))
    Assert.Equal(None, service.Compare(request))
    Assert.Equal(None, service.Compare({ request with OperationId = "another" }))
    Assert.Equal((if mode = "generation" then 0 else 1), sends))

// GH-164 AC-9: a mismatched generation request records a fence and cannot send CAS.
[<Fact>]
let ``service prevents CAS after a generation fence`` () = inDirectory (fun directory ->
    let store = Store(directory, head, publish)
    let generationCopy = store :> IGenerationCopy
    let decisionCopy = store :> IDecisionCopy
    let previous = { head with Hash = String.replicate 64 "c" }
    let fence = { BasedOn = head; Previous = previous; Head = next; Generation = 1L; Fenced = true }
    let genlog = { new IGenerationLog with
                       member _.Request(_, _) = Some fence
                       member _.Read(_) = Some fence }
    let mutable sends = 0
    let log = { new IDecisionLog with
                    member _.Append(_, _) = sends <- sends + 1; None
                    member _.Read(_) = None }
    let initial: MeasurementHost.AnchorRecord.AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "d"; KeyId = "key" }
    let request = { OperationId = "op"; Expected = initial; Next = { initial with Sequence = 1L; Hash = String.replicate 64 "e" } }
    use key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256)
    let service = DecisionService(GenerationService(genlog, generationCopy), generationCopy, decisionCopy, log, initial, key, "key")
    Assert.False(service.Start(1L))
    Assert.Equal(None, service.Compare(request))
    Assert.Equal(0, sends)
    Assert.Equal(None, generationCopy.ReadHead()))

// GH-164 AC-9: a matching local and log head permits a new generation and continued CAS after restart.
[<Fact>]
let ``service resumes CAS after normal restart`` () = inDirectory (fun directory ->
    let mutable logHead = head
    let mutable generationEntry: GenerationEntry option = None
    let mutable decisionEntry: DecisionEntry option = None
    let advance (previous: LogHead) : LogHead = { Sequence = previous.Sequence + 1L; Hash = (previous.Sequence + 1L).ToString("x").PadLeft(64, '0') }
    let genlog = { new IGenerationLog with
                       member _.Request(basedOn, generation) =
                           let value = { BasedOn = basedOn; Previous = logHead; Head = advance logHead; Generation = generation; Fenced = basedOn <> logHead }
                           logHead <- value.Head
                           generationEntry <- Some value
                           Some value
                       member _.Read(_) = generationEntry }
    let log = { new IDecisionLog with
                    member _.Append(record, signature) =
                        let value = { Previous = logHead; Head = advance logHead; Record = record; Signature = signature }
                        logHead <- value.Head
                        decisionEntry <- Some value
                        Some value
                    member _.Read(_) = decisionEntry }
    let log = authenticatedLog (fun () -> logHead) log
    let initial: MeasurementHost.AnchorRecord.AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "key" }
    let first = { initial with Sequence = 1L; Hash = String.replicate 64 "b" }
    let second = { initial with Sequence = 2L; Hash = String.replicate 64 "c" }
    use key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256)
    let makeService () =
        let store = Store(directory, head, publish)
        let generations = store :> IGenerationCopy
        DecisionService(GenerationService(genlog, generations), generations, store :> IDecisionCopy, log, initial, key, "key")
    let firstService = makeService ()
    Assert.True(firstService.Start(1L))
    Assert.Equal(Some Applied, firstService.Compare({ OperationId = "op1"; Expected = initial; Next = first }))
    let secondService = makeService ()
    Assert.True(secondService.Start(2L))
    Assert.Equal(Some Applied, secondService.Compare({ OperationId = "op2"; Expected = first; Next = second }))
    Assert.Equal(Some NotApplied, secondService.Compare({ OperationId = "op3"; Expected = initial; Next = first }))
    Assert.Equal("not-applied", decisionEntry.Value.Record.Decision)
    let before = logHead
    Assert.Equal(None, secondService.Compare({ OperationId = "op2"; Expected = first; Next = second }))
    Assert.Equal(before, logHead)
    let third = { second with Sequence = 3L; Hash = String.replicate 64 "e" }
    Assert.Equal(Some NotApplied, secondService.Compare({ OperationId = "stale-key"; Expected = { second with KeyId = "other" }; Next = third }))
    Assert.Equal("not-applied", decisionEntry.Value.Record.Decision)
    let thirdService = makeService ()
    Assert.True(thirdService.Start(3L))
    Assert.Equal(Some Applied, thirdService.Compare({ OperationId = "op5"; Expected = second; Next = third })))

// GH-164 AC-9: both a lost local commit and an old restored snapshot cause a logged fence.
[<Theory>]
[<InlineData("lost-local")>]
[<InlineData("old-snapshot")>]
let ``service fences a stale local copy after restart`` (mode: string) = inDirectory (fun directory ->
    let mutable logHead = head
    let mutable generationEntry: GenerationEntry option = None
    let mutable decisionEntry: DecisionEntry option = None
    let mutable sends = 0
    let advance (previous: LogHead) : LogHead = { Sequence = previous.Sequence + 1L; Hash = (previous.Sequence + 1L).ToString("x").PadLeft(64, '0') }
    let genlog = { new IGenerationLog with
                       member _.Request(basedOn, generation) =
                           let value = { BasedOn = basedOn; Previous = logHead; Head = advance logHead; Generation = generation; Fenced = basedOn <> logHead }
                           logHead <- value.Head
                           generationEntry <- Some value
                           Some value
                       member _.Read(_) = generationEntry }
    let log = { new IDecisionLog with
                    member _.Append(record, signature) =
                        sends <- sends + 1
                        let value = { Previous = logHead; Head = advance logHead; Record = record; Signature = signature }
                        logHead <- value.Head
                        decisionEntry <- Some value
                        Some value
                    member _.Read(_) = decisionEntry }
    let log = authenticatedLog (fun () -> logHead) log
    let initial: MeasurementHost.AnchorRecord.AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "key" }
    let requested = { initial with Sequence = 1L; Hash = String.replicate 64 "b" }
    let request = { OperationId = "op"; Expected = initial; Next = requested }
    use key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256)
    let makeService publisher =
        let store = Store(directory, head, publisher)
        let generations = store :> IGenerationCopy
        DecisionService(GenerationService(genlog, generations), generations, store :> IDecisionCopy, log, initial, key, "key")
    let publisher dir name bytes = if mode = "lost-local" && name = "00000000000000000002.record" then Failed else publish dir name bytes
    let first = makeService publisher
    Assert.True(first.Start(1L))
    Assert.Equal((if mode = "lost-local" then None else Some Applied), first.Compare(request))
    if mode = "old-snapshot" then File.Delete(Path.Combine(directory, "00000000000000000002.record"))
    let restarted = makeService publish
    Assert.False(restarted.Start(2L))
    Assert.True(generationEntry.Value.Fenced)
    Assert.Equal(None, restarted.Compare({ request with OperationId = "another" }))
    Assert.Equal(1, sends))

// GH-164 AC-9: replay does not trust a decision signed by a different test key,
// even when the authenticated log holds the same entry at the same sequence.
[<Theory>]
[<InlineData("same")>]
[<InlineData("other")>]
let ``service rejects a decision signed by a different test key on restart`` (signer: string) = inDirectory (fun directory ->
    let store = Store(directory, head, publish)
    let generations = store :> IGenerationCopy
    let decisions = store :> IDecisionCopy
    Assert.True(generations.Append(entry))
    let initial: MeasurementHost.AnchorRecord.AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "key" }
    let requested = { initial with Sequence = 1L; Hash = String.replicate 64 "b" }
    let encoded value = MeasurementHost.AnchorRecord.encodeAnchorState value |> Convert.ToBase64String
    let after: LogHead = { Sequence = 2L; Hash = String.replicate 64 "c" }
    let record: MeasurementHost.AnchorRecord.Record = { HostId = "host"; InstallId = "install"; OperationId = "op"; KeyId = "key"; Expected = encoded initial; Requested = encoded requested; Decision = "applied"; Sequence = 2L; PreviousHash = next.Hash; ServiceGeneration = 1L }
    use key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256)
    use other = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256)
    let signed = MeasurementHost.AnchorRecord.sign (if signer = "same" then key else other) (MeasurementHost.AnchorRecord.encode record)
    let decision = { Previous = next; Head = after; Record = record; Signature = signed }
    Assert.True(decisions.AppendDecision(decision))
    let finalHead: LogHead = { Sequence = 3L; Hash = String.replicate 64 "d" }
    let generation = { BasedOn = after; Previous = after; Head = finalHead; Generation = 2L; Fenced = false }
    let genlog = { new IGenerationLog with
                       member _.Request(_, _) = Some generation
                       member _.Read(_) = Some generation }
    let mutable sends = 0
    let log = { new IDecisionLog with
                    member _.Append(_, _) = sends <- sends + 1; None
                    member _.Read(_) = None
                  interface IGenerationDecisionLog with
                    member _.IsCurrentGeneration(_) = true
                    member _.HeadForGeneration(_) = Some finalHead
                    member _.ReadForGeneration(sequence, _) = if sequence = after.Sequence then Some decision else None
                  interface IDecisionPresenceLog with
                    member _.DecisionAt(sequence, _) = if sequence = after.Sequence then DecisionFound decision else DecisionAbsent }
    let service = DecisionService(GenerationService(genlog, generations), generations, decisions, log, initial, key, "key")
    Assert.Equal((signer = "same"), service.Start(2L))
    if signer = "other" then
        Assert.Equal(None, service.Compare({ OperationId = "another"; Expected = initial; Next = requested }))
    Assert.Equal(0, sends))

// GH-164 AC-9: replay rejects a signed applied record whose state key differs or changes.
[<Theory>]
[<InlineData("expected")>]
[<InlineData("next")>]
let ``service replay rejects an applied record with changed state key`` (caseName: string) = inDirectory (fun directory ->
    let store = Store(directory, head, publish)
    let generations = store :> IGenerationCopy
    let decisions = store :> IDecisionCopy
    Assert.True(generations.Append(entry))
    let initial: MeasurementHost.AnchorRecord.AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "key" }
    let expected = if caseName = "expected" then { initial with KeyId = "other" } else initial
    let requested = { initial with Sequence = 1L; Hash = String.replicate 64 "b"; KeyId = if caseName = "next" then "other" else initial.KeyId }
    let encoded value = MeasurementHost.AnchorRecord.encodeAnchorState value |> Convert.ToBase64String
    let after: LogHead = { Sequence = 2L; Hash = String.replicate 64 "c" }
    let record: MeasurementHost.AnchorRecord.Record = { HostId = "host"; InstallId = "install"; OperationId = "op"; KeyId = "key"; Expected = encoded expected; Requested = encoded requested; Decision = "applied"; Sequence = 2L; PreviousHash = next.Hash; ServiceGeneration = 1L }
    use key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256)
    let signature = MeasurementHost.AnchorRecord.sign key (MeasurementHost.AnchorRecord.encode record)
    Assert.True(decisions.AppendDecision({ Previous = next; Head = after; Record = record; Signature = signature }))
    let finalHead: LogHead = { Sequence = 3L; Hash = String.replicate 64 "d" }
    let generation = { BasedOn = after; Previous = after; Head = finalHead; Generation = 2L; Fenced = false }
    let genlog = { new IGenerationLog with
                       member _.Request(_, _) = Some generation
                       member _.Read(_) = Some generation }
    let mutable sends = 0
    let log = { new IDecisionLog with
                    member _.Append(_, _) = sends <- sends + 1; None
                    member _.Read(_) = None }
    let service = DecisionService(GenerationService(genlog, generations), generations, decisions, log, initial, key, "key")
    Assert.False(service.Start(2L))
    Assert.Equal(None, service.Compare({ OperationId = "another"; Expected = initial; Next = requested }))
    Assert.Equal(0, sends))
