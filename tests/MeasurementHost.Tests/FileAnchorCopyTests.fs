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
    Assert.Single(savedDecisions) |> ignore)
