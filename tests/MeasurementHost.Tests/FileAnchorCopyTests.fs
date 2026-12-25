module MeasurementHost.FileAnchorCopyTests

open System
open System.IO
open Xunit
open MeasurementHost.AnchorService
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
    let decision = { Previous = next; Head = after; Record = record; Signature = Array.create 64 1uy }
    Assert.True(decisions.AppendDecision(decision))
    Assert.Equal(Some after, generations.ReadHead())
    let reopened = Store(directory, head, publish) :> IDecisionCopy
    Assert.Equal(Some(after, [decision]), reopened.ReadDecisions()))
