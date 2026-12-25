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
    let copy = Store(directory, head, (fun _ _ _ -> Uncertain)) :> IGenerationCopy
    Assert.False(copy.Append(entry))
    Assert.Equal(None, copy.ReadHead())
    Assert.False(copy.Append(entry)))

