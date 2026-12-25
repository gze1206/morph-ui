module MeasurementHost.ObserverSignerTests

open System
open System.IO
open System.Security.Cryptography
open Xunit
open MeasurementHost.AnchorService
open MeasurementHost.AnchorRecord
open MeasurementHost.ObserverDirectory
open MeasurementHost.ObserverSigner

// GH-164 AC-9: the signer persists and replays decisions across generation changes.
[<Fact>]
let ``observer signer binds log generations and checkpoints`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-signer-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use service = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let next = { initial with Sequence = 1L; Hash = String.replicate 64 "b" }
        let store = DirectoryLog(root)
        let signer = Signer(store, initial, observer, "observer", service, "service")
        let genesis = signer.Head() |> Option.get
        let first = signer.StartGeneration(genesis, 7L) |> Option.get
        Assert.False(first.Fenced)
        Assert.True(signer.RegisterServiceKey())
        let encodeState state = Convert.ToBase64String(encodeAnchorState state)
        let decision (head: LogHead) generation operation expected requested decision =
            let record: Record = { HostId = "host"; InstallId = "install"; OperationId = operation; KeyId = "service"; Expected = encodeState expected; Requested = encodeState requested; Decision = decision; Sequence = head.Sequence + 1L; PreviousHash = head.Hash; ServiceGeneration = generation }
            record, sign service (encode record)
        let before = signer.Head() |> Option.get
        let record, signature = decision before 7L "used" initial next "applied"
        let applied = signer.Append(record, signature) |> Option.get
        let nextGeneration = signer.StartGeneration(applied, 8L) |> Option.get
        Assert.False(nextGeneration.Fenced)
        Assert.True(signer.RegisterServiceKey())
        let head = signer.Head() |> Option.get
        let repeated, repeatedSignature = decision head 8L "used" initial next "not-applied"
        Assert.True((signer.Append(repeated, repeatedSignature)).IsNone)
        let restarted = Signer(store, initial, observer, "observer", service, "service")
        Assert.Equal(Some head, restarted.Head())
        Assert.True((restarted.Append(repeated, repeatedSignature)).IsNone)
        let checkpoint = restarted.Checkpoint() |> Option.get
        Assert.Equal(head.Sequence, checkpoint.Record.Sequence)
        Assert.Equal(head.Hash, checkpoint.Record.Hash)
        Assert.True(verifyCheckpointForKey "observer" observer (encodeCheckpoint checkpoint.Record) checkpoint.Signature)
    finally Directory.Delete(root, true)
