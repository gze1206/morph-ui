module MeasurementHost.ObserverSignerTests

open System
open System.IO
open System.Security.Cryptography
open Xunit
open MeasurementHost.AnchorService
open MeasurementHost.AnchorRecord
open MeasurementHost.ObserverDirectory
open MeasurementHost.ObserverSigner
open MeasurementHost.KeyTrust
open MeasurementHost.KeyTrustTests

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
        let changed = { checkpoint.Record with Hash = String.replicate 64 "d" }
        Assert.False(verifyCheckpointForKey "observer" observer (encodeCheckpoint changed) checkpoint.Signature)
    finally Directory.Delete(root, true)

// GH-164 AC-9: the registered test key identity includes its public key, not just its name.
[<Fact>]
let ``observer signer rejects a replacement service key`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-signer-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use service = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use replacement = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let store = DirectoryLog(root)
        let signer = Signer(store, initial, observer, "observer", service, "service")
        let genesis = signer.Head() |> Option.get
        Assert.True((signer.StartGeneration(genesis, 1L)).IsSome)
        Assert.True(signer.RegisterServiceKey())
        let altered = Signer(store, initial, observer, "observer", replacement, "service")
        Assert.True((altered.Head()).IsNone)
    finally Directory.Delete(root, true)

// GH-164 AC-9: sealing, stale decisions, and restore fences refuse subsequent writes.
[<Fact>]
let ``observer signer enforces seals generations and restore fences`` () =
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
        let generation = signer.StartGeneration(genesis, 7L) |> Option.get
        let make (head: LogHead) id generation =
            let encodeState value = Convert.ToBase64String(encodeAnchorState value)
            let record: Record = { HostId = "host"; InstallId = "install"; OperationId = id; KeyId = "service"; Expected = encodeState initial; Requested = encodeState next; Decision = "applied"; Sequence = head.Sequence + 1L; PreviousHash = head.Hash; ServiceGeneration = generation }
            record, sign service (encode record)
        let noKey, noKeySig = make generation.Head "pre" 7L
        Assert.True((signer.Append(noKey, noKeySig)).IsNone)
        Assert.True(signer.RegisterServiceKey())
        let registered = signer.Head() |> Option.get
        let oldGeneration, oldSignature = make registered "old" 6L
        Assert.True((signer.Append(oldGeneration, oldSignature)).IsNone)
        let applied, appliedSignature = make registered "first" 7L
        let damaged = Array.copy appliedSignature
        damaged[0] <- damaged[0] ^^^ 1uy
        Assert.True((signer.Append(applied, damaged)).IsNone)
        Assert.Equal(Some registered, signer.Head())
        let after = signer.Append(applied, appliedSignature) |> Option.get
        Assert.False(signer.Seal("first"))
        let stale, staleSignature = make after "stale" 7L
        Assert.True((signer.Append(stale, staleSignature)).IsNone)
        Assert.True(signer.Seal("sealed"))
        let sealedHead = signer.Head() |> Option.get
        let sealedDecision, sealedSignature = make sealedHead "sealed" 7L
        Assert.True((signer.Append(sealedDecision, sealedSignature)).IsNone)
        let wrong = { sealedHead with Hash = String.replicate 64 "c" }
        let fenced = signer.StartGeneration(wrong, 8L) |> Option.get
        Assert.True(fenced.Fenced)
        Assert.False(signer.RegisterServiceKey())
        let blocked, blockedSignature = make fenced.Head "blocked" 7L
        Assert.True((signer.Append(blocked, blockedSignature)).IsNone)
        let restart = Signer(store, initial, observer, "observer", service, "service")
        Assert.Equal(Some fenced.Head, restart.Head())
        Assert.False(restart.RegisterServiceKey())
        let entry = Path.Combine(root, "00000000000000000001", "entry")
        let bytes = File.ReadAllBytes(entry)
        bytes[0] <- bytes[0] ^^^ 1uy
        File.WriteAllBytes(entry, bytes)
        Assert.True((restart.Head()).IsNone)
        Assert.True((restart.Checkpoint()).IsNone)
    finally Directory.Delete(root, true)

// GH-164 AC-9: concurrent signers cannot both append the same next sequence.
[<Fact>]
let ``observer signer conditional create selects one concurrent decision`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-signer-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use observer2 = ECDsa.Create(observer.ExportParameters(true))
        use service = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use service2 = ECDsa.Create(service.ExportParameters(true))
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let next = { initial with Sequence = 1L; Hash = String.replicate 64 "b" }
        let store = DirectoryLog(root)
        let first = Signer(store, initial, observer, "observer", service, "service")
        let second = Signer(store, initial, observer2, "observer", service2, "service")
        let genesis = first.Head() |> Option.get
        Assert.True((first.StartGeneration(genesis, 7L)).IsSome)
        Assert.True(first.RegisterServiceKey())
        let head = first.Head() |> Option.get
        let encodeState value = Convert.ToBase64String(encodeAnchorState value)
        let make operation =
            let record: Record = { HostId = "host"; InstallId = "install"; OperationId = operation; KeyId = "service"; Expected = encodeState initial; Requested = encodeState next; Decision = "applied"; Sequence = head.Sequence + 1L; PreviousHash = head.Hash; ServiceGeneration = 7L }
            record, sign service (encode record)
        let one, oneSignature = make "one"
        let two, twoSignature = make "two"
        let task1 = System.Threading.Tasks.Task.Run(fun () -> first.Append(one, oneSignature))
        let task2 = System.Threading.Tasks.Task.Run(fun () -> second.Append(two, twoSignature))
        System.Threading.Tasks.Task.WaitAll([| task1 :> System.Threading.Tasks.Task; task2 :> System.Threading.Tasks.Task |])
        Assert.Equal(1, [task1.Result; task2.Result] |> List.filter Option.isSome |> List.length)
    finally Directory.Delete(root, true)

// GH-164 AC-9: observer identity and signature remain bound after persistence.
[<Fact>]
let ``observer signer binds observer identity and rejects signature tampering`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-signer-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use service = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let store = DirectoryLog(root)
        let signer = Signer(store, initial, observer, "observer", service, "service")
        let genesis = signer.Head() |> Option.get
        Assert.True((signer.StartGeneration(genesis, 1L)).IsSome)
        let renamed = Signer(store, initial, observer, "renamed", service, "service")
        Assert.True((renamed.Head()).IsNone)
        let path = Path.Combine(root, "00000000000000000001", "entry")
        let bytes = File.ReadAllBytes(path)
        bytes[bytes.Length - 33] <- bytes[bytes.Length - 33] ^^^ 1uy
        let payload = bytes[..bytes.Length - 33]
        let checksum = SHA256.HashData(payload)
        Array.Copy(checksum, 0, bytes, bytes.Length - 32, checksum.Length)
        File.WriteAllBytes(path, bytes)
        Assert.True((signer.Head()).IsNone)
        Assert.True((signer.Checkpoint()).IsNone)
    finally Directory.Delete(root, true)

// GH-164 AC-9: an explicit fence is persisted and blocks later decisions after restart.
[<Fact>]
let ``observer signer persists explicit fence`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-signer-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use service = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let store = DirectoryLog(root)
        let signer = Signer(store, initial, observer, "observer", service, "service")
        let genesis = signer.Head() |> Option.get
        Assert.True((signer.StartGeneration(genesis, 1L)).IsSome)
        Assert.True(signer.RegisterServiceKey())
        Assert.True(signer.Fence())
        Assert.False(signer.Fence())
        let head = signer.Head() |> Option.get
        let restart = Signer(store, initial, observer, "observer", service, "service")
        Assert.True((restart.StartGeneration(head, 2L)).IsNone)
        Assert.False(restart.RegisterServiceKey())
    finally Directory.Delete(root, true)

// GH-164 AC-9: restoring an old copy while reusing a generation persists a fence.
[<Fact>]
let ``observer signer persists stale reused generation fence`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-signer-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use service = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let next = { initial with Sequence = 1L; Hash = String.replicate 64 "b" }
        let store = DirectoryLog(root)
        let signer = Signer(store, initial, observer, "observer", service, "service")
        let old = signer.Head() |> Option.get
        let first = signer.StartGeneration(old, 1L) |> Option.get
        Assert.False(first.Fenced)
        Assert.True(signer.RegisterServiceKey())
        let current = signer.Head() |> Option.get
        Assert.True((signer.StartGeneration(current, 1L)).IsNone)
        let fence = signer.StartGeneration(old, 1L)
        Assert.True(fence.IsSome, "stale reused generation must create a fence")
        let fence = fence.Value
        Assert.True(fence.Fenced)
        Assert.Equal(current, fence.Previous)
        let restart = Signer(store, initial, observer, "observer", service, "service")
        Assert.Equal(Some fence.Head, restart.Head())
        let state value = Convert.ToBase64String(encodeAnchorState value)
        let record: Record = { HostId = "host"; InstallId = "install"; OperationId = "op"; KeyId = "service"; Expected = state initial; Requested = state next; Decision = "applied"; Sequence = fence.Head.Sequence + 1L; PreviousHash = fence.Head.Hash; ServiceGeneration = 1L }
        let signature = sign service (encode record)
        Assert.True((restart.Append(record, signature)).IsNone)
        Assert.False(restart.RegisterServiceKey())
    finally Directory.Delete(root, true)

// GH-164 AC-9: registration must be included in the service copy before the first decision.
[<Fact>]
let ``service copy follows observer registration before deciding`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-binding-" + Guid.NewGuid().ToString("N"))
    let observerDir = Path.Combine(root, "observer")
    let copyDir = Path.Combine(root, "copy")
    Directory.CreateDirectory(observerDir) |> ignore
    Directory.CreateDirectory(copyDir) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(observerDir), initial, observer, "observer", serviceKey, "service")
        let genesis = signer.Head() |> Option.get
        let binding = Binding(signer)
        let generationLog = binding :> IGenerationLog
        let decisionLog = binding :> IDecisionLog
        let publisher dir name (bytes: byte array) = File.WriteAllBytes(Path.Combine(dir, name), bytes); MeasurementHost.FormalAttempt.Durable
        let copy = MeasurementHost.FileAnchorCopy.Store(copyDir, genesis, publisher)
        let generationCopy = copy :> IGenerationCopy
        let service = DecisionService(GenerationService(generationLog, generationCopy), generationCopy, copy :> IDecisionCopy, decisionLog, initial, serviceKey, "service")
        Assert.True(service.Start(1L))
        Assert.Equal(signer.Head(), generationCopy.ReadHead())
        let next = { initial with Sequence = 1L; Hash = String.replicate 64 "b" }
        Assert.Equal(Some MeasurementHost.AnchorContract.Applied, service.Compare({ OperationId = "op"; Expected = initial; Next = next }))
        let reopened = MeasurementHost.FileAnchorCopy.Store(copyDir, genesis, publisher)
        let restartedSigner = Signer(DirectoryLog(observerDir), initial, observer, "observer", serviceKey, "service")
        let restartedBinding = Binding(restartedSigner)
        let reopenedGeneration = reopened :> IGenerationCopy
        let restarted = DecisionService(GenerationService(restartedBinding :> IGenerationLog, reopenedGeneration), reopenedGeneration, reopened :> IDecisionCopy, restartedBinding :> IDecisionLog, initial, serviceKey, "service")
        Assert.True(restarted.Start(2L))
        Assert.Equal(restartedSigner.Head(), reopenedGeneration.ReadHead())
        let third = { next with Sequence = 2L; Hash = String.replicate 64 "c" }
        Assert.Equal(Some MeasurementHost.AnchorContract.Applied, restarted.Compare({ OperationId = "op2"; Expected = next; Next = third }))
    finally Directory.Delete(root, true)


// GH-164 AC-9: a competing logged decision must be replayed before recalculation.
[<Fact>]
let ``service recalculates after a competing decision`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-binding-conflict-" + Guid.NewGuid().ToString("N"))
    let observerDir, copyDir = Path.Combine(root, "observer"), Path.Combine(root, "copy")
    Directory.CreateDirectory(observerDir) |> ignore
    Directory.CreateDirectory(copyDir) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let winner = { initial with Sequence = 1L; Hash = String.replicate 64 "b" }
        let loser = { winner with Hash = String.replicate 64 "c" }
        let signer = Signer(DirectoryLog(observerDir), initial, observer, "observer", serviceKey, "service")
        let genesis = signer.Head() |> Option.get
        let binding = Binding(signer)
        let publisher dir name (bytes: byte array) = File.WriteAllBytes(Path.Combine(dir, name), bytes); MeasurementHost.FormalAttempt.Durable
        let copy = MeasurementHost.FileAnchorCopy.Store(copyDir, genesis, publisher)
        let genCopy = copy :> IGenerationCopy
        let service = DecisionService(GenerationService(binding :> IGenerationLog, genCopy), genCopy, copy :> IDecisionCopy, binding :> IDecisionLog, initial, serviceKey, "service")
        Assert.True(service.Start(1L))
        let head = signer.Head() |> Option.get
        let state value = Convert.ToBase64String(encodeAnchorState value)
        let record: Record = { HostId = "host"; InstallId = "install"; OperationId = "winner"; KeyId = "service"; Expected = state initial; Requested = state winner; Decision = "applied"; Sequence = head.Sequence + 1L; PreviousHash = head.Hash; ServiceGeneration = 1L }
        Assert.True((signer.Append(record, sign serviceKey (encode record))).IsSome)
        Assert.Equal(Some MeasurementHost.AnchorContract.NotApplied, service.Compare({ OperationId = "loser"; Expected = initial; Next = loser }))
        Assert.Equal(signer.Head(), genCopy.ReadHead())
    finally Directory.Delete(root, true)


// GH-164 AC-9: no more than three conflicts are replayed for one request.
[<Theory>]
[<InlineData(3, true)>]
[<InlineData(4, false)>]
let ``service limits conflict recalculation`` (count: int) (completes: bool) =
    let root = Path.Combine(Path.GetTempPath(), "morph-binding-limit-" + Guid.NewGuid().ToString("N"))
    let observerDir, copyDir = Path.Combine(root, "observer"), Path.Combine(root, "copy")
    Directory.CreateDirectory(observerDir) |> ignore
    Directory.CreateDirectory(copyDir) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(observerDir), initial, observer, "observer", serviceKey, "service")
        let genesis = signer.Head() |> Option.get
        let binding = Binding(signer)
        let publisher dir name (bytes: byte array) = File.WriteAllBytes(Path.Combine(dir, name), bytes); MeasurementHost.FormalAttempt.Durable
        let copy = MeasurementHost.FileAnchorCopy.Store(copyDir, genesis, publisher)
        let genCopy = copy :> IGenerationCopy
        let service = DecisionService(GenerationService(binding :> IGenerationLog, genCopy), genCopy, copy :> IDecisionCopy, binding :> IDecisionLog, initial, serviceKey, "service")
        Assert.True(service.Start(1L))
        let state value = Convert.ToBase64String(encodeAnchorState value)
        let mutable previous = initial
        for i in 1..count do
            let next = { previous with Sequence = int64 i; Hash = String.replicate 64 (string i) }
            let head = signer.Head() |> Option.get
            let record: Record = { HostId = "host"; InstallId = "install"; OperationId = "winner" + string i; KeyId = "service"; Expected = state previous; Requested = state next; Decision = "applied"; Sequence = head.Sequence + 1L; PreviousHash = head.Hash; ServiceGeneration = 1L }
            Assert.True((signer.Append(record, sign serviceKey (encode record))).IsSome)
            previous <- next
        let request = { OperationId = "loser"; Expected = initial; Next = { initial with Sequence = 1L; Hash = String.replicate 64 "b" } }
        let result = service.Compare(request)
        if completes then Assert.Equal(Some MeasurementHost.AnchorContract.NotApplied, result)
        else
            Assert.True(result.IsNone)
            Assert.True((service.Compare({ request with OperationId = "again" })).IsNone)
    finally Directory.Delete(root, true)

// GH-164 AC-9: loss of the response to this operation is not a competing request.
[<Fact>]
let ``service does not retry its own unconfirmed decision`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-binding-lost-" + Guid.NewGuid().ToString("N"))
    let observerDir, copyDir = Path.Combine(root, "observer"), Path.Combine(root, "copy")
    Directory.CreateDirectory(observerDir) |> ignore
    Directory.CreateDirectory(copyDir) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(observerDir), initial, observer, "observer", serviceKey, "service")
        let genesis = signer.Head() |> Option.get
        let binding = Binding(signer)
        let actual = binding :> IDecisionLog
        let mutable sent = 0
        let lost = { new IDecisionLog with
            member _.Append(record, signature) = sent <- sent + 1; actual.Append(record, signature) |> ignore; None
            member _.Read(sequence) = actual.Read(sequence)
          interface IGenerationDecisionLog with
            member _.IsCurrentGeneration(generation) = (binding :> IGenerationDecisionLog).IsCurrentGeneration(generation)
            member _.HeadForGeneration(generation) = (binding :> IGenerationDecisionLog).HeadForGeneration(generation)
            member _.ReadForGeneration(sequence, generation) = (binding :> IGenerationDecisionLog).ReadForGeneration(sequence, generation)
          interface IDecisionPresenceLog with
            member _.DecisionAt(sequence, generation) = (binding :> IDecisionPresenceLog).DecisionAt(sequence, generation) }
        let publisher dir name (bytes: byte array) = File.WriteAllBytes(Path.Combine(dir, name), bytes); MeasurementHost.FormalAttempt.Durable
        let copy = MeasurementHost.FileAnchorCopy.Store(copyDir, genesis, publisher)
        let genCopy = copy :> IGenerationCopy
        let service = DecisionService(GenerationService(binding :> IGenerationLog, genCopy), genCopy, copy :> IDecisionCopy, lost, initial, serviceKey, "service")
        Assert.True(service.Start(1L))
        let request = { OperationId = "op"; Expected = initial; Next = { initial with Sequence = 1L; Hash = String.replicate 64 "b" } }
        Assert.True((service.Compare(request)).IsNone)
        Assert.True((service.Compare({ request with OperationId = "later" })).IsNone)
        Assert.Equal(1, sent)
        Assert.Equal(3L, (signer.Head() |> Option.get).Sequence)
        Assert.Equal(2L, (genCopy.ReadHead() |> Option.get).Sequence)
    finally Directory.Delete(root, true)

// GH-164 AC-9: an independently retained checkpoint must detect rollback of both copies.
[<Fact>]
let ``service fences when log and local copy roll back behind checkpoint`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-binding-rollback-" + Guid.NewGuid().ToString("N"))
    let observerDir, copyDir = Path.Combine(root, "observer"), Path.Combine(root, "copy")
    Directory.CreateDirectory(observerDir) |> ignore
    Directory.CreateDirectory(copyDir) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(observerDir), initial, observer, "observer", serviceKey, "service")
        let genesis = signer.Head() |> Option.get
        let mutable stored = signer.Checkpoint().Value
        let checkpoints = { new ICheckpointStore with
            member _.Read() = Some stored
            member _.Advance(expected, current) = if expected <> stored then false else stored <- current; true }
        let binding = CheckpointBinding(signer, checkpoints, observer, "observer")
        let publisher dir name (bytes: byte array) = File.WriteAllBytes(Path.Combine(dir, name), bytes); MeasurementHost.FormalAttempt.Durable
        let copy = MeasurementHost.FileAnchorCopy.Store(copyDir, genesis, publisher)
        let genCopy = copy :> IGenerationCopy
        let service = DecisionService(GenerationService(binding :> IGenerationLog, genCopy), genCopy, copy :> IDecisionCopy, binding :> IDecisionLog, initial, serviceKey, "service")
        Assert.True(service.Start(1L))
        let next = { initial with Sequence = 1L; Hash = String.replicate 64 "b" }
        Assert.Equal(Some MeasurementHost.AnchorContract.Applied, service.Compare({ OperationId = "op"; Expected = initial; Next = next }))
        Assert.Equal(3L, stored.Record.Sequence)
        for sequence in 1..3 do
            Directory.Delete(Path.Combine(observerDir, sprintf "%020d" sequence), true)
            File.Delete(Path.Combine(copyDir, sprintf "%020d.record" sequence))
        let restoredSigner = Signer(DirectoryLog(observerDir), initial, observer, "observer", serviceKey, "service")
        let restoredBinding = CheckpointBinding(restoredSigner, checkpoints, observer, "observer")
        let restored = MeasurementHost.FileAnchorCopy.Store(copyDir, genesis, publisher)
        let restoredGeneration = restored :> IGenerationCopy
        let restarted = DecisionService(GenerationService(restoredBinding :> IGenerationLog, restoredGeneration), restoredGeneration, restored :> IDecisionCopy, restoredBinding :> IDecisionLog, initial, serviceKey, "service")
        Assert.False(restarted.Start(1L))
        Assert.False(restoredSigner.RegisterServiceKey())
    finally Directory.Delete(root, true)

// GH-164 AC-9: a same-sequence different signed hash is not a valid checkpoint ancestor.
[<Fact>]
let ``checkpoint guard fences same sequence different hash`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-checkpoint-fork-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service")
        let head = signer.Head() |> Option.get
        let forged: Checkpoint = { Sequence = head.Sequence; Hash = String.replicate 64 "b"; KeyId = "observer" }
        let saved = { Record = forged; Signature = sign observer (encodeCheckpoint forged) }
        let checkpoints = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(_, _) = false }
        let guard = CheckpointBinding(signer, checkpoints, observer, "observer") :> IGenerationLog
        Assert.True((guard.Request(head, 1L)).IsNone)
        Assert.False(signer.RegisterServiceKey())
        Assert.True((signer.StartGeneration(signer.Head().Value, 2L)).IsNone)
    finally Directory.Delete(root, true)

// Remaining list item 17: the containment the checkpoint binding and the trust chain use answers from the log itself: every
// logged head is contained, and a forked hash, a head past the log and a missing head are not.
[<Fact>]
let ``signer contains exactly the heads of its log`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-signer-heads-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service")
        let genesis = signer.Head() |> Option.get
        signer.StartGeneration(genesis, 1L) |> Option.get |> ignore
        let head = signer.Head() |> Option.get
        Assert.True(head.Sequence > genesis.Sequence)
        for logged in [ genesis; head ] do Assert.True(signer.ContainsHead(logged), sprintf "head %d was not contained" logged.Sequence)
        let others: LogHead list = [ { head with Hash = String.replicate 64 "b" }; { head with Sequence = head.Sequence + 1L } ]
        for other in others do Assert.False(signer.ContainsHead(other), sprintf "head %d %s was contained" other.Sequence other.Hash)
        Assert.False(signer.ContainsHead(Unchecked.defaultof<LogHead>))
        Assert.Equal(Some (head, true), signer.HeadContaining [ genesis; head ])
        Assert.Equal(Some (head, false), signer.HeadContaining [ genesis; others.Head ])
    finally Directory.Delete(root, true)

// GH-164 unit 12 carry-forward: a saved checkpoint that forks below the head is not an ancestor, even when the store would advance.
[<Fact>]
let ``checkpoint guard refuses a forked saved checkpoint with an advancing store`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-checkpoint-fork-cas-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service")
        Assert.True((signer.StartGeneration(signer.Head().Value, 1L)).IsSome)
        Assert.True(signer.RegisterServiceKey())
        let forged: Checkpoint = { Sequence = 1L; Hash = String.replicate 64 "b"; KeyId = "observer" }
        let mutable saved = { Record = forged; Signature = sign observer (encodeCheckpoint forged) }
        let store = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(expected, current) = if expected <> saved then false else saved <- current; true }
        let guard = CheckpointBinding(signer, store, observer, "observer") :> IGenerationLog
        Assert.True((guard.Request(signer.Head().Value, 2L)).IsNone)
        // The guard fenced instead of writing the generation, and kept the verified head it could confirm.
        Assert.Equal(3L, signer.Head().Value.Sequence)
        Assert.True((signer.ReadGeneration 3L).IsNone)
        Assert.False(signer.RegisterServiceKey())
    finally Directory.Delete(root, true)

// GH-164 AC-9: verified checkpoints advance after each confirmed generation, registration and decision.
[<Fact>]
let ``checkpoint guard advances verified heads and refuses its default`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-checkpoint-valid-" + Guid.NewGuid().ToString("N"))
    let observerDir, copyDir = Path.Combine(root, "observer"), Path.Combine(root, "copy")
    Directory.CreateDirectory(observerDir) |> ignore
    Directory.CreateDirectory(copyDir) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(observerDir), initial, observer, "observer", serviceKey, "service")
        let genesis = signer.Head().Value
        let refusing = CheckpointBinding(signer, RefusingCheckpointStore(), observer, "observer") :> IGenerationLog
        Assert.True((refusing.Request(genesis, 1L)).IsNone)
        let mutable saved = signer.Checkpoint().Value
        let store = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(expected, current) = if expected <> saved then false else saved <- current; true }
        let binding = CheckpointBinding(signer, store, observer, "observer")
        let publisher dir name (bytes: byte array) = File.WriteAllBytes(Path.Combine(dir, name), bytes); MeasurementHost.FormalAttempt.Durable
        let copy = MeasurementHost.FileAnchorCopy.Store(copyDir, genesis, publisher)
        let generations = copy :> IGenerationCopy
        let service = DecisionService(GenerationService(binding :> IGenerationLog, generations), generations, copy :> IDecisionCopy, binding :> IDecisionLog, initial, serviceKey, "service")
        Assert.True(service.Start(1L))
        Assert.Equal(2L, saved.Record.Sequence)
        let next = { initial with Sequence = 1L; Hash = String.replicate 64 "b" }
        Assert.Equal(Some MeasurementHost.AnchorContract.Applied, service.Compare({ OperationId = "op"; Expected = initial; Next = next }))
        Assert.Equal(3L, saved.Record.Sequence)
        Assert.Equal(signer.Head().Value.Hash, saved.Record.Hash)
    finally Directory.Delete(root, true)

// GH-164 AC-9: invalid checkpoint signatures refuse writes without treating untrusted data as rollback evidence.
[<Fact>]
let ``checkpoint guard refuses altered checkpoint signatures`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-checkpoint-invalid-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service")
        let saved = signer.Checkpoint().Value
        let damaged = Array.copy saved.Signature
        damaged[0] <- damaged[0] ^^^ 1uy
        let invalid = { saved with Signature = damaged }
        let store = { new ICheckpointStore with
            member _.Read() = Some invalid
            member _.Advance(_, _) = false }
        let guard = CheckpointBinding(signer, store, observer, "observer") :> IGenerationLog
        let head = signer.Head().Value
        Assert.True((guard.Request(head, 1L)).IsNone)
        Assert.Equal(Some head, signer.Head())
        Assert.True((guard.Request(head, 1L)).IsNone)
    finally Directory.Delete(root, true)

// GH-164 AC-9: two concurrently invoked services cannot both apply the same prior state.
[<Fact>]
let ``concurrent service decisions have one applied history`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-two-services-" + Guid.NewGuid().ToString("N"))
    let observerDir, copyDir = Path.Combine(root, "observer"), Path.Combine(root, "copy")
    Directory.CreateDirectory(observerDir) |> ignore
    Directory.CreateDirectory(copyDir) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use key1 = ECDsa.Create(serviceKey.ExportParameters(true))
        use key2 = ECDsa.Create(serviceKey.ExportParameters(true))
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(observerDir), initial, observer, "observer", serviceKey, "service")
        let genesis = signer.Head().Value
        let binding = Binding(signer)
        let publisher dir name (bytes: byte array) = File.WriteAllBytes(Path.Combine(dir, name), bytes); MeasurementHost.FormalAttempt.Durable
        let copy = MeasurementHost.FileAnchorCopy.Store(copyDir, genesis, publisher)
        let generations = copy :> IGenerationCopy
        let make key = DecisionService(GenerationService(binding :> IGenerationLog, generations), generations, copy :> IDecisionCopy, binding :> IDecisionLog, initial, key, "service")
        let first, second = make key1, make key2
        Assert.True(first.Start(1L))
        Assert.True(second.Start(2L))
        use ready = new Threading.Barrier(2)
        let invoke (service: DecisionService) operation value =
            Threading.Tasks.Task.Run(fun () ->
                ready.SignalAndWait() |> ignore
                service.Compare({ OperationId = operation; Expected = initial; Next = { initial with Sequence = 1L; Hash = String.replicate 64 value } }))
        let one = invoke first "one" "b"
        let two = invoke second "two" "c"
        Threading.Tasks.Task.WaitAll([| one :> Threading.Tasks.Task; two :> Threading.Tasks.Task |])
        Assert.Equal(None, one.Result)
        Assert.Equal(Some MeasurementHost.AnchorContract.Applied, two.Result)
        let head = signer.Head().Value
        let history = [ for sequence in 1L..head.Sequence do match signer.ReadDecision(sequence) with | Some entry -> yield entry | None -> () ]
        Assert.Single(history) |> ignore
        Assert.Equal("two", history.Head.Record.OperationId)
        Assert.Equal("applied", history.Head.Record.Decision)
    finally Directory.Delete(root, true)

// GH-164 AC-9: a stale signed head from an injected reader fences the live observer.
[<Fact>]
let ``checkpoint guard fences stale signed head`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-checkpoint-stale-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service")
        let stale = signer.Checkpoint().Value
        Assert.True((signer.StartGeneration(signer.Head().Value, 1L)).IsSome)
        let latest = signer.Checkpoint().Value
        let checkpoints = { new ICheckpointStore with
            member _.Read() = Some latest
            member _.Advance(_, _) = false }
        let guard = CheckpointBinding(signer, checkpoints, observer, "observer", observe = (fun () -> Some stale)) :> IGenerationLog
        Assert.True((guard.Request(signer.Head().Value, 2L)).IsNone)
        Assert.False(signer.RegisterServiceKey())
        Assert.Equal(2L, signer.Head().Value.Sequence)
        Assert.True((signer.StartGeneration(signer.Head().Value, 3L)).IsNone)
    finally Directory.Delete(root, true)

// GH-164 AC-9: a signed observed head absent from the verified log must fence before writing.
[<Fact>]
let ``checkpoint guard fences signed head outside observer history`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-checkpoint-future-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service")
        let mutable saved = signer.Checkpoint().Value
        let future: Checkpoint = { Sequence = 1L; Hash = String.replicate 64 "b"; KeyId = "observer" }
        let observed = { Record = future; Signature = sign observer (encodeCheckpoint future) }
        let store = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(expected, current) = if expected <> saved then false else saved <- current; true }
        let guard = CheckpointBinding(signer, store, observer, "observer", observe = (fun () -> Some observed)) :> IGenerationLog
        Assert.True((guard.Request(signer.Head().Value, 1L)).IsNone)
        Assert.Equal(1L, signer.Head().Value.Sequence)
        Assert.False(signer.RegisterServiceKey())
        Assert.Equal(1L, saved.Record.Sequence)
    finally Directory.Delete(root, true)

// GH-164 AC-9: a stored and observed old checkpoint cannot conceal a newer log head.
[<Fact>]
let ``checkpoint guard refuses matching stale saved and observed heads`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-checkpoint-same-stale-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service")
        let genesis = signer.Checkpoint().Value
        Assert.True((signer.StartGeneration(signer.Head().Value, 1L)).IsSome)
        let mutable saved = genesis
        let store = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(expected, current) = if expected <> saved then false else saved <- current; true }
        let guard = CheckpointBinding(signer, store, observer, "observer", observe = (fun () -> Some genesis)) :> IGenerationLog
        Assert.True((guard.Request(signer.Head().Value, 2L)).IsNone)
        Assert.Equal(2L, signer.Head().Value.Sequence)
        Assert.False(signer.RegisterServiceKey())
        Assert.Equal(2L, saved.Record.Sequence)
    finally Directory.Delete(root, true)

// GH-164 AC-9: a successful generation cannot acknowledge a checkpoint older than the write.
[<Fact>]
let ``checkpoint guard refuses stale observation after generation write`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-checkpoint-post-stale-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service")
        let genesis = signer.Checkpoint().Value
        let mutable saved = genesis
        let store = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(expected, current) = if expected <> saved then false else saved <- current; true }
        let guard = CheckpointBinding(signer, store, observer, "observer", observe = (fun () -> Some genesis)) :> IGenerationLog
        Assert.True((guard.Request(signer.Head().Value, 1L)).IsNone)
        Assert.Equal(2L, saved.Record.Sequence)
        Assert.True((signer.StartGeneration(signer.Head().Value, 1L)).IsNone)
        Assert.False(signer.RegisterServiceKey())
    finally Directory.Delete(root, true)

// GH-164 AC-9: a rejected stale response must not erase an already confirmed generation checkpoint.
[<Fact>]
let ``stale response cannot permit generation reuse after both stores roll back`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-checkpoint-reuse-" + Guid.NewGuid().ToString("N"))
    let observerDir, copyDir = Path.Combine(root, "observer"), Path.Combine(root, "copy")
    Directory.CreateDirectory(observerDir) |> ignore
    Directory.CreateDirectory(copyDir) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(observerDir), initial, observer, "observer", serviceKey, "service")
        let genesis = signer.Checkpoint().Value
        let mutable saved = genesis
        let store = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(expected, current) = if expected <> saved then false else saved <- current; true }
        let guard = CheckpointBinding(signer, store, observer, "observer", observe = (fun () -> Some genesis)) :> IGenerationLog
        Assert.True((guard.Request(signer.Head().Value, 1L)).IsNone)
        Assert.Equal(2L, saved.Record.Sequence)
        // The service copy is still at genesis; restore the observer log to the same point.
        for path in Directory.GetDirectories(observerDir) do Directory.Delete(path, true)
        let restoredSigner = Signer(DirectoryLog(observerDir), initial, observer, "observer", serviceKey, "service")
        let restored = CheckpointBinding(restoredSigner, store, observer, "observer") :> IGenerationLog
        Assert.True((restored.Request(restoredSigner.Head().Value, 1L)).IsNone)
        Assert.False(restoredSigner.RegisterServiceKey())
        Assert.Equal(2L, saved.Record.Sequence)
    finally Directory.Delete(root, true)

// GH-164 AC-9: a missing, invalid or failing post-write observation must preserve the confirmed generation.
[<Theory>]
[<InlineData("missing")>]
[<InlineData("invalid")>]
[<InlineData("exception")>]
let ``failed post-write observation cannot permit generation reuse`` (mode: string) =
    let root = Path.Combine(Path.GetTempPath(), "morph-checkpoint-observation-" + Guid.NewGuid().ToString("N"))
    let observerDir, copyDir = Path.Combine(root, "observer"), Path.Combine(root, "copy")
    Directory.CreateDirectory(observerDir) |> ignore
    Directory.CreateDirectory(copyDir) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(observerDir), initial, observer, "observer", serviceKey, "service")
        let genesis = signer.Checkpoint().Value
        let genesisHead = signer.Head().Value
        let mutable saved = genesis
        let store = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(expected, current) = if expected <> saved then false else saved <- current; true }
        let damaged = Array.copy genesis.Signature
        damaged[0] <- damaged[0] ^^^ 1uy
        let invalid = { genesis with Signature = damaged }
        let mutable observations = 0
        let observe () =
            observations <- observations + 1
            if observations = 1 then Some genesis
            elif mode = "missing" then None
            elif mode = "invalid" then Some invalid
            else failwith "injected observation failure"
        let publisher dir name (bytes: byte array) = File.WriteAllBytes(Path.Combine(dir, name), bytes); MeasurementHost.FormalAttempt.Durable
        let local = MeasurementHost.FileAnchorCopy.Store(copyDir, genesisHead, publisher) :> IGenerationCopy
        let guard = CheckpointBinding(signer, store, observer, "observer", observe = observe) :> IGenerationLog
        Assert.True((guard.Request(genesisHead, 1L)).IsNone)
        Assert.Equal(2L, saved.Record.Sequence)
        Assert.Equal(Some genesisHead, local.ReadHead())
        for path in Directory.GetDirectories(observerDir) do Directory.Delete(path, true)
        let restoredSigner = Signer(DirectoryLog(observerDir), initial, observer, "observer", serviceKey, "service")
        let restoredCopy = MeasurementHost.FileAnchorCopy.Store(copyDir, genesisHead, publisher) :> IGenerationCopy
        Assert.Equal(Some genesisHead, restoredCopy.ReadHead())
        let restored = CheckpointBinding(restoredSigner, store, observer, "observer") :> IGenerationLog
        Assert.True((restored.Request(genesisHead, 1L)).IsNone)
        Assert.False(restoredSigner.RegisterServiceKey())
        Assert.Equal(2L, saved.Record.Sequence)
    finally Directory.Delete(root, true)

// GH-164 AC-9: a write can persist even when its confirmation fails.
[<Fact>]
let ``failed write confirmation cannot permit generation reuse`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-write-unconfirmed-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let mutable fail = true
        let afterCreate () = if fail then fail <- false; failwith "injected read-back failure"
        let signer = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service", afterCreate = afterCreate)
        let genesis = signer.Head().Value
        let mutable saved = signer.Checkpoint().Value
        let checkpoints = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(expected, current) = if expected <> saved then false else saved <- current; true }
        let guard = CheckpointBinding(signer, checkpoints, observer, "observer") :> IGenerationLog
        Assert.True((guard.Request(genesis, 1L)).IsNone)
        Assert.Equal(2L, saved.Record.Sequence)
        for path in Directory.GetDirectories(root) do Directory.Delete(path, true)
        let restoredSigner = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service")
        let restored = CheckpointBinding(restoredSigner, checkpoints, observer, "observer") :> IGenerationLog
        Assert.True((restored.Request(genesis, 1L)).IsNone)
    finally Directory.Delete(root, true)

// GH-164 AC-9: preserve the confirmed write even if checkpointing the fence fails.
[<Fact>]
let ``confirmed write remains protected when fence checkpoint fails`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-fence-checkpoint-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let mutable fail = true
        let afterCreate () = if fail then fail <- false; failwith "injected read-back failure"
        let signer = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service", afterCreate = afterCreate)
        let genesis = signer.Head().Value
        let mutable saved = signer.Checkpoint().Value
        let checkpoints = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(expected, current) = if expected <> saved || current.Record.Sequence > 1L then false else saved <- current; true }
        let guard = CheckpointBinding(signer, checkpoints, observer, "observer") :> IGenerationLog
        Assert.True((guard.Request(genesis, 1L)).IsNone)
        Assert.Equal(1L, saved.Record.Sequence)
        Assert.Equal(2L, signer.Head().Value.Sequence)
    finally Directory.Delete(root, true)

// GH-164 AC-9: a replay returns the recorded decision without appending or changing the local copy.
[<Fact>]
let ``replayed decision is read only and rejects altered payload`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-replay-query-" + Guid.NewGuid().ToString("N"))
    let observerDir, copyDir = Path.Combine(root, "observer"), Path.Combine(root, "copy")
    Directory.CreateDirectory(observerDir) |> ignore
    Directory.CreateDirectory(copyDir) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(observerDir), initial, observer, "observer", serviceKey, "service")
        let genesis = signer.Head().Value
        let binding = Binding(signer)
        let publisher dir name (bytes: byte array) = File.WriteAllBytes(Path.Combine(dir, name), bytes); MeasurementHost.FormalAttempt.Durable
        let copy = MeasurementHost.FileAnchorCopy.Store(copyDir, genesis, publisher)
        let generations = copy :> IGenerationCopy
        let mutable readBlocked = false
        let mutable writeBlocked = false
        let decisions =
            { new IDecisionLog with
                member _.Append(record, signature) = if writeBlocked then None else (binding :> IDecisionLog).Append(record, signature)
                member _.Read(sequence) = if readBlocked then None else (binding :> IDecisionLog).Read(sequence)
              interface IGenerationDecisionLog with
                member _.IsCurrentGeneration(generation) = (binding :> IGenerationDecisionLog).IsCurrentGeneration(generation)
                member _.HeadForGeneration(generation) = (binding :> IGenerationDecisionLog).HeadForGeneration(generation)
                member _.ReadForGeneration(sequence, generation) = if readBlocked then None else (binding :> IGenerationDecisionLog).ReadForGeneration(sequence, generation)
              interface IDecisionPresenceLog with
                member _.DecisionAt(sequence, generation) = if readBlocked then DecisionUnavailable else (binding :> IDecisionPresenceLog).DecisionAt(sequence, generation) }
        let make () = DecisionService(GenerationService(binding :> IGenerationLog, generations), generations, copy :> IDecisionCopy, decisions, initial, serviceKey, "service")
        let service = make ()
        let request = { OperationId = "operation"; Expected = initial; Next = { initial with Sequence = 1L; Hash = String.replicate 64 "b" } }
        Assert.Equal(ReplayUnavailable, service.Lookup(request))
        Assert.True(service.Start(1L))
        Assert.Equal(ReplayUnavailable, service.Lookup(request))
        Assert.Equal(Some MeasurementHost.AnchorContract.Applied, service.Compare(request))
        let rejected = { request with OperationId = "rejected" }
        Assert.Equal(Some MeasurementHost.AnchorContract.NotApplied, service.Compare(rejected))
        Assert.Equal(ReplayDecision MeasurementHost.AnchorContract.NotApplied, service.Lookup(rejected))
        let head = signer.Head().Value
        let local = (copy :> IDecisionCopy).ReadDecisions()
        Assert.Equal(ReplayDecision MeasurementHost.AnchorContract.Applied, service.Lookup(request))
        readBlocked <- true
        Assert.Equal(ReplayUnavailable, service.Lookup(request))
        readBlocked <- false
        Assert.Equal(ReplayConflict, service.Lookup({ request with Next = { request.Next with Hash = String.replicate 64 "c" } }))
        Assert.Equal(ReplayConflict, service.Lookup({ request with Expected = { initial with Hash = String.replicate 64 "c" } }))
        Assert.Equal(ReplayUnavailable, service.Lookup({ request with OperationId = "absent" }))
        Assert.Equal(Some head, signer.Head())
        Assert.Equal(local, (copy :> IDecisionCopy).ReadDecisions())
        let restarted = make ()
        Assert.True(restarted.Start(2L))
        Assert.False(service.MatchesService(1L, "service", serviceKey))
        Assert.True(restarted.MatchesService(2L, "service", serviceKey))
        Assert.Equal(ReplayUnavailable, service.Lookup(request))
        Assert.Equal(ReplayDecision MeasurementHost.AnchorContract.Applied, restarted.Lookup(request))
        Assert.Equal(ReplayConflict, restarted.Lookup({ request with Next = { request.Next with Hash = String.replicate 64 "c" } }))
        writeBlocked <- true
        let another = { request with OperationId = "unconfirmed"; Expected = request.Next; Next = { request.Next with Sequence = 2L; Hash = String.replicate 64 "d" } }
        Assert.Equal(None, restarted.Compare(another))
        Assert.Equal(ReplayUnavailable, restarted.Lookup(request))
        writeBlocked <- false
    finally Directory.Delete(root, true)

// GH-164 AC-9: signed revocations enter the observer log and survive checkpointed rollback checks.
[<Fact>]
let ``checkpointed log rejects revoked certificate and key`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-revocation-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use approver = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use wrongKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service", revocationKey = approver, revocationKeyId = "approver", revocableKeys = set ["cert"; "key"; "unrelated"])
        let mutable saved = signer.Checkpoint().Value
        let checkpoints = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(expected, current) = if expected <> saved then false else saved <- current; true }
        let guard = CheckpointBinding(signer, checkpoints, observer, "observer")
        let defaultSigner = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service")
        let defaultGuard = CheckpointBinding(defaultSigner, checkpoints, observer, "observer")
        Assert.False(defaultGuard.RevocationClear(["cert"; "key"]))
        let sharedSigner = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service", revocationKey = serviceKey, revocationKeyId = "approver", revocableKeys = set ["cert"; "key"])
        Assert.False(CheckpointBinding(sharedSigner, checkpoints, observer, "observer").RevocationClear(["cert"]))
        let sharedId = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service", revocationKey = approver, revocationKeyId = "service", revocableKeys = set ["cert"])
        Assert.False(CheckpointBinding(sharedId, checkpoints, observer, "observer").RevocationClear(["cert"]))
        Assert.False(guard.RevocationClear([]))
        Assert.False(guard.RevocationClear(["unknown"]))
        Assert.True(guard.RevocationClear(["cert"; "key"]))
        let before = signer.Head().Value
        let revoked: KeyRevocation = { RevokedKeyId = "cert"; Reason = "compromise"; Sequence = before.Sequence + 1L; PreviousHash = before.Hash; KeyId = "approver" }
        let bytes = encodeKeyRevocation revoked
        let approval = sign approver bytes
        let wrongApproval = sign wrongKey bytes
        Assert.False(signer.Revoke(revoked, wrongApproval))
        let unknown = { revoked with RevokedKeyId = "unknown" }
        Assert.False(signer.Revoke(unknown, sign approver (encodeKeyRevocation unknown)))
        let wrongSequence = { revoked with Sequence = revoked.Sequence + 1L }
        Assert.False(signer.Revoke(wrongSequence, sign approver (encodeKeyRevocation wrongSequence)))
        let wrongPrevious = { revoked with PreviousHash = String.replicate 64 "b" }
        Assert.False(signer.Revoke(wrongPrevious, sign approver (encodeKeyRevocation wrongPrevious)))
        Assert.True(guard.Revoke(revoked, approval))
        let wire = match DirectoryLog(root).Read(1L) with | Found bytes -> bytes | _ -> failwith "missing revocation"
        let body = System.Text.Encoding.UTF8.GetString(wire[..wire.Length-65])
        let changed = body.Replace(Convert.ToBase64String(approval), Convert.ToBase64String(wrongApproval))
        Assert.NotEqual(body, changed)
        let changedBytes = System.Text.Encoding.UTF8.GetBytes(changed)
        let forgedDir = Path.Combine(root, "forged")
        Directory.CreateDirectory(forgedDir) |> ignore
        Assert.True(DirectoryLog(forgedDir).TryCreate(1L, Array.append changedBytes (sign observer changedBytes)))
        let forged = Signer(DirectoryLog(forgedDir), initial, observer, "observer", serviceKey, "service", revocationKey = approver, revocationKeyId = "approver", revocableKeys = set ["cert"; "key"; "unrelated"])
        Assert.True(forged.Head().IsNone)
        Assert.False(guard.RevocationClear(["cert"; "key"]))
        Assert.Equal(signer.Head().Value.Sequence, saved.Record.Sequence)
        Assert.True(guard.RevocationClear(["unrelated"]))
        let duplicateHead = signer.Head().Value
        let duplicate = { revoked with Sequence = duplicateHead.Sequence + 1L; PreviousHash = duplicateHead.Hash }
        Assert.False(signer.Revoke(duplicate, sign approver (encodeKeyRevocation duplicate)))
        let keyHead = signer.Head().Value
        let revokedKey = { revoked with RevokedKeyId = "key"; Sequence = keyHead.Sequence + 1L; PreviousHash = keyHead.Hash }
        Assert.True(signer.Revoke(revokedKey, sign approver (encodeKeyRevocation revokedKey)))
        Assert.False(guard.RevocationClear(["key"]))
        Assert.Equal(signer.Head().Value.Sequence, saved.Record.Sequence)
        for path in Directory.GetDirectories(root) do Directory.Delete(path, true)
        let restoredSigner = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service", revocationKey = approver, revocationKeyId = "approver", revocableKeys = set ["cert"; "key"; "unrelated"])
        let restored = CheckpointBinding(restoredSigner, checkpoints, observer, "observer")
        Assert.False(restored.RevocationClear(["cert"; "key"]))
    finally Directory.Delete(root, true)
// GH-164 AC-9: a written revocation with an unconfirmed response remains protected against rollback.
[<Fact>]
let ``unconfirmed revocation preserves checkpoint and fences`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-revocation-unconfirmed-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use approver = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let mutable fail = true
        let afterCreate () = if fail then fail <- false; failwith "injected read-back failure"
        let signer = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service", afterCreate = afterCreate, revocationKey = approver, revocationKeyId = "approver", revocableKeys = set ["cert"])
        let mutable saved = signer.Checkpoint().Value
        let checkpoints = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(expected, current) = if expected <> saved then false else saved <- current; true }
        let guard = CheckpointBinding(signer, checkpoints, observer, "observer")
        let head = signer.Head().Value
        let revoked: KeyRevocation = { RevokedKeyId = "cert"; Reason = "compromise"; Sequence = head.Sequence + 1L; PreviousHash = head.Hash; KeyId = "approver" }
        Assert.False(guard.Revoke(revoked, sign approver (encodeKeyRevocation revoked)))
        Assert.Equal(2L, saved.Record.Sequence)
        Assert.False(guard.RevocationClear(["cert"]))
        for path in Directory.GetDirectories(root) do Directory.Delete(path, true)
        let restoredSigner = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service", revocationKey = approver, revocationKeyId = "approver", revocableKeys = set ["cert"])
        Assert.False(CheckpointBinding(restoredSigner, checkpoints, observer, "observer").RevocationClear(["cert"]))
    finally Directory.Delete(root, true)

// GH-164 AC-9: a concurrent revocation must advance the checkpoint before a connection is refused.
[<Fact>]
let ``concurrent revocation advances checkpoint before refusing`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-revocation-race-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use approver = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service", revocationKey = approver, revocationKeyId = "approver", revocableKeys = set ["cert"])
        let mutable saved = signer.Checkpoint().Value
        let mutable inject = true
        let checkpoints = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(expected, current) =
                if expected <> saved then false else
                saved <- current
                if inject then
                    inject <- false
                    let head = signer.Head().Value
                    let revoked: KeyRevocation = { RevokedKeyId = "cert"; Reason = "compromise"; Sequence = head.Sequence + 1L; PreviousHash = head.Hash; KeyId = "approver" }
                    if not (signer.Revoke(revoked, sign approver (encodeKeyRevocation revoked))) then failwith "revocation failed"
                true }
        let guard = CheckpointBinding(signer, checkpoints, observer, "observer")
        Assert.False(guard.RevocationClear(["cert"]))
        Assert.Equal(1L, saved.Record.Sequence)
        Assert.Equal(signer.Head().Value.Hash, saved.Record.Hash)
    finally Directory.Delete(root, true)
// GH-164 AC-9: an unknown key must not discard a newly observed revocation head.
[<Fact>]
let ``unknown revocation key preserves observed head`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-revocation-unknown-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use approver = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service", revocationKey = approver, revocationKeyId = "approver", revocableKeys = set ["cert"])
        let mutable saved = signer.Checkpoint().Value
        let checkpoints = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(expected, current) = if expected <> saved then false else saved <- current; true }
        let head = signer.Head().Value
        let revoked: KeyRevocation = { RevokedKeyId = "cert"; Reason = "compromise"; Sequence = head.Sequence + 1L; PreviousHash = head.Hash; KeyId = "approver" }
        Assert.True(signer.Revoke(revoked, sign approver (encodeKeyRevocation revoked)))
        let guard = CheckpointBinding(signer, checkpoints, observer, "observer")
        Assert.False(guard.RevocationClear(["unknown"]))
        Assert.Equal(signer.Head().Value.Hash, saved.Record.Hash)
    finally Directory.Delete(root, true)

// GH-164 AC-9: a missing log entry must not discard a newer observed head.
[<Fact>]
let ``missing observer entry preserves observed head`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-observer-missing-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use approver = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service", revocationKey = approver, revocationKeyId = "approver", revocableKeys = set ["cert"])
        let mutable saved = signer.Checkpoint().Value
        let checkpoints = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(expected, current) = if expected <> saved then false else saved <- current; true }
        let head = signer.Head().Value
        let revoked: KeyRevocation = { RevokedKeyId = "cert"; Reason = "compromise"; Sequence = head.Sequence + 1L; PreviousHash = head.Hash; KeyId = "approver" }
        Assert.True(signer.Revoke(revoked, sign approver (encodeKeyRevocation revoked)))
        let guard = CheckpointBinding(signer, checkpoints, observer, "observer") :> IGenerationLog
        Assert.True(guard.Read(999L).IsNone)
        Assert.Equal(signer.Head().Value.Hash, saved.Record.Hash)
    finally Directory.Delete(root, true)

// GH-164 AC-9: a changed head during a lookup is preserved and fenced.
[<Fact>]
let ``observer entry lookup fences concurrent head change`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-observer-read-race-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use approver = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service", revocationKey = approver, revocationKeyId = "approver", revocableKeys = set ["cert"])
        let mutable saved = signer.Checkpoint().Value
        let mutable inject = true
        let checkpoints = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(expected, current) =
                if expected <> saved then false else
                saved <- current
                if inject then
                    inject <- false
                    let head = signer.Head().Value
                    let revoked: KeyRevocation = { RevokedKeyId = "cert"; Reason = "compromise"; Sequence = head.Sequence + 1L; PreviousHash = head.Hash; KeyId = "approver" }
                    if not (signer.Revoke(revoked, sign approver (encodeKeyRevocation revoked))) then failwith "revocation failed"
                true }
        let guard = CheckpointBinding(signer, checkpoints, observer, "observer") :> IGenerationLog
        Assert.True(guard.Read(999L).IsNone)
        Assert.Equal(signer.Head().Value.Hash, saved.Record.Hash)
        Assert.True(guard.Request(signer.Head().Value, 1L).IsNone)
    finally Directory.Delete(root, true)

// GH-164 AC-9: the TLS peer check uses the verified observer revocation checkpoint.
[<Theory>]
[<InlineData(false, "server")>]
[<InlineData(true, "server")>]
[<InlineData(true, "client")>]
let ``TLS refuses a peer revoked in the observer log`` (revoked: bool) (target: string) : System.Threading.Tasks.Task = task {
    let root = Path.Combine(Path.GetTempPath(), "morph-tls-revocation-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    let listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0)
    try
        use caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let caRequest = System.Security.Cryptography.X509Certificates.CertificateRequest("CN=test root", caKey, HashAlgorithmName.SHA256)
        caRequest.CertificateExtensions.Add(System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension(true, false, 0, true))
        caRequest.CertificateExtensions.Add(System.Security.Cryptography.X509Certificates.X509KeyUsageExtension(System.Security.Cryptography.X509Certificates.X509KeyUsageFlags.KeyCertSign, true))
        use ca = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1))
        use serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use clientKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let issue (key: ECDsa) (name: string) (usage: string) =
            let request = System.Security.Cryptography.X509Certificates.CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256)
            request.CertificateExtensions.Add(System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension(false, false, 0, true))
            let usages = OidCollection()
            usages.Add(Oid(usage)) |> ignore
            request.CertificateExtensions.Add(System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension(usages, true))
            let names = System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder()
            names.AddDnsName(name)
            request.CertificateExtensions.Add(names.Build())
            use publicCert = request.Create(ca, DateTimeOffset.UtcNow.AddMinutes(-10), DateTimeOffset.UtcNow.AddMinutes(10), RandomNumberGenerator.GetBytes(16))
            use keyed = System.Security.Cryptography.X509Certificates.ECDsaCertificateExtensions.CopyWithPrivateKey(publicCert, key)
            System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(keyed.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pfx), null, System.Security.Cryptography.X509Certificates.X509KeyStorageFlags.UserKeySet)
        use serverCert = issue serverKey "localhost" "1.3.6.1.5.5.7.3.1"
        use clientCert = issue clientKey "client" "1.3.6.1.5.5.7.3.2"
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use approver = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service", revocationKey = approver, revocationKeyId = "approver", revocableKeys = set ["server-cert"; "server-key"; "client-cert"; "client-key"])
        let mutable saved = signer.Checkpoint().Value
        let checkpoints = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(expected, current) = if expected <> saved then false else saved <- current; true }
        let guard = CheckpointBinding(signer, checkpoints, observer, "observer")
        if revoked then
            let head = signer.Head().Value
            let record: KeyRevocation = { RevokedKeyId = (if target = "client" then "client-cert" else "server-cert"); Reason = "compromise"; Sequence = head.Sequence + 1L; PreviousHash = head.Hash; KeyId = "approver" }
            Assert.True(guard.Revoke(record, sign approver (encodeKeyRevocation record)))
        let digest (bytes: byte array) = SHA256.HashData(bytes) |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()
        let serverPolicy: MeasurementHost.AnchorAuthentication.PeerPolicy = { Root = ca; KeyHash = digest (serverKey.ExportSubjectPublicKeyInfo()); Eku = "1.3.6.1.5.5.7.3.1"; RevocationClear = fun _ -> guard.RevocationClear(["server-cert"; "server-key"]) }
        let clientPolicy: MeasurementHost.AnchorAuthentication.PeerPolicy = { Root = ca; KeyHash = digest (clientKey.ExportSubjectPublicKeyInfo()); Eku = "1.3.6.1.5.5.7.3.2"; RevocationClear = fun _ -> guard.RevocationClear(["client-cert"; "client-key"]) }
        use cancel = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(10.))
        listener.Start()
        let port = (listener.LocalEndpoint :?> System.Net.IPEndPoint).Port
        use client = new System.Net.Sockets.TcpClient()
        let accept = listener.AcceptTcpClientAsync()
        do! client.ConnectAsync(System.Net.IPAddress.Loopback, port)
        use! server = accept
        let serverTask = MeasurementHost.AnchorAuthentication.authenticateServer (server.GetStream()) serverCert clientPolicy cancel.Token
        let clientTask = MeasurementHost.AnchorAuthentication.authenticateClient (client.GetStream()) "localhost" clientCert serverPolicy cancel.Token
        let! actualClient = clientTask
        let! actualServer = serverTask
        try
            if revoked && target = "client" then Assert.True(actualServer.IsNone)
            elif revoked then Assert.True(actualClient.IsNone)
            else Assert.True(actualClient.IsSome && actualServer.IsSome)
        finally
            actualClient |> Option.iter (fun stream -> stream.Dispose())
            actualServer |> Option.iter (fun stream -> stream.Dispose())
    finally
        listener.Stop()
        Directory.Delete(root, true)
}

// GH-164 AC-9: the signer confirms the exact service-signed decision and log head.
[<Fact>]
let ``observer append receipt binds exact signed decision`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-append-receipt-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use otherObserver = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service")
        Assert.True((signer.StartGeneration(signer.Head().Value, 7L)).IsSome)
        Assert.True(signer.RegisterServiceKey())
        let head = signer.Head().Value
        let requested = { initial with Sequence = 1L; Hash = String.replicate 64 "b" }
        let state value = Convert.ToBase64String(encodeAnchorState value)
        let record: Record = { HostId = "host"; InstallId = "install"; OperationId = "operation"; KeyId = "service"; Expected = state initial; Requested = state requested; Decision = "applied"; Sequence = head.Sequence + 1L; PreviousHash = head.Hash; ServiceGeneration = 7L }
        let signature = sign serviceKey (encode record)
        let invalidSignature = sign otherObserver (encode record)
        Assert.True(signer.AppendWithReceipt(record, invalidSignature).IsNone)
        let oldGeneration = { record with ServiceGeneration = 6L }
        Assert.True(signer.AppendWithReceipt(oldGeneration, sign serviceKey (encode oldGeneration)).IsNone)
        Assert.Equal(Some head, signer.Head())
        let mutable saved = signer.Checkpoint().Value
        let checkpoints = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(expected, current) = if expected <> saved then false else saved <- current; true }
        let guard = CheckpointBinding(signer, checkpoints, observer, "observer")
        let receipt = guard.AppendWithReceipt(record, signature)
        Assert.True(receipt.IsSome)
        let receipt = receipt.Value
        Assert.Equal(receipt.Head.Hash, saved.Record.Hash)
        let signReceipt (receipt: AppendReceipt) =
            let body = canonical "observer-append-receipt" [ "operationId", Text receipt.OperationId; "recordHash", Text receipt.RecordHash; "generation", Number receipt.Generation; "sequence", Number receipt.Head.Sequence; "headHash", Text receipt.Head.Hash; "observerKeyId", Text receipt.ObserverKeyId ]
            { receipt with Signature = sign observer body }
        let zeroRecord = { record with Sequence = 0L }
        let zeroHash = Array.append (signingInput (encode zeroRecord)) signature |> SHA256.HashData |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()
        let zeroReceipt = signReceipt { receipt with Head = { receipt.Head with Sequence = 0L }; RecordHash = zeroHash }
        Assert.False(verifyAppendReceipt observer "observer" zeroRecord signature zeroReceipt)
        Assert.False(verifyAppendReceipt observer "observer" record signature (signReceipt { receipt with OperationId = "other" }))
        Assert.False(verifyAppendReceipt observer "observer" record signature (signReceipt { receipt with Generation = 8L }))
        Assert.False(verifyAppendReceipt observer "observer" record signature (signReceipt { receipt with RecordHash = String.replicate 64 "0" }))
        Assert.False(verifyAppendReceipt observer "observer" record signature (signReceipt { receipt with Head = { receipt.Head with Sequence = receipt.Head.Sequence + 1L } }))
        Assert.True(verifyAppendReceipt observer "observer" record signature receipt)
        Assert.False(verifyAppendReceipt otherObserver "observer" record signature receipt)
        Assert.False(verifyAppendReceipt observer "other" record signature receipt)
        Assert.False(verifyAppendReceipt observer "observer" { record with OperationId = "other" } signature receipt)
        Assert.False(verifyAppendReceipt observer "observer" { record with ServiceGeneration = 8L } signature receipt)
        let altered = Array.copy signature
        altered[0] <- altered[0] ^^^ 1uy
        Assert.False(verifyAppendReceipt observer "observer" record altered receipt)
        Assert.False(verifyAppendReceipt observer "observer" record signature { receipt with Head = { receipt.Head with Hash = String.replicate 64 "b" } })
    finally Directory.Delete(root, true)

// GH-164 AC-9: a generation change during a read must not leave the checkpoint behind.
[<Fact>]
let ``generation change during verification preserves latest head`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-generation-race-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service")
        Assert.True(signer.StartGeneration(signer.Head().Value, 1L).IsSome)
        Assert.True(signer.RegisterServiceKey())
        let mutable saved = signer.Checkpoint().Value
        let mutable inject = true
        let checkpoints = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(expected, current) =
                if expected <> saved then false else
                saved <- current
                if inject then
                    inject <- false
                    if signer.StartGeneration(signer.Head().Value, 2L).IsNone || not (signer.RegisterServiceKey()) then failwith "generation failed"
                true }
        let guard = CheckpointBinding(signer, checkpoints, observer, "observer") :> IGenerationDecisionLog
        Assert.False(guard.IsCurrentGeneration(1L))
        Assert.Equal(signer.Head().Value.Sequence, saved.Record.Sequence)
        Assert.Equal(signer.Head().Value.Hash, saved.Record.Hash)
        for path in Directory.GetDirectories(root) do Directory.Delete(path, true)
        let restoredSigner = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service")
        let restored = CheckpointBinding(restoredSigner, checkpoints, observer, "observer") :> IGenerationLog
        Assert.True(restored.Request(restoredSigner.Head().Value, 1L).IsNone)
    finally Directory.Delete(root, true)
// GH-164 AC-9: repeated head changes fence and preserve the last observed head.
[<Fact>]
let ``generation verification fences after repeated head changes`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-generation-retries-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service")
        Assert.True(signer.StartGeneration(signer.Head().Value, 1L).IsSome)
        Assert.True(signer.RegisterServiceKey())
        let mutable saved = signer.Checkpoint().Value
        let mutable injected = 0
        let checkpoints = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(expected, current) =
                if expected <> saved then false else
                saved <- current
                if injected < 3 then
                    injected <- injected + 1
                    if not (signer.Seal("race-" + string injected)) then failwith "seal failed"
                true }
        let guard = CheckpointBinding(signer, checkpoints, observer, "observer") :> IGenerationDecisionLog
        Assert.False(guard.IsCurrentGeneration(1L))
        Assert.Equal(3, injected)
        Assert.Equal(signer.Head().Value.Hash, saved.Record.Hash)
        Assert.True(signer.StartGeneration(signer.Head().Value, 2L).IsNone)
    finally Directory.Delete(root, true)

// GH-164 AC-9: a replaced local decision that keeps the final head is not accepted as current history.
[<Theory>]
[<InlineData("intact")>]
[<InlineData("forged-generation")>]
[<InlineData("forged-lookup-failed")>]
let ``restart binds the local history to the observer decisions`` (mode: string) =
    let root = Path.Combine(Path.GetTempPath(), "morph-binding-forged-" + Guid.NewGuid().ToString("N"))
    let observerDir, copyDir = Path.Combine(root, "observer"), Path.Combine(root, "copy")
    Directory.CreateDirectory(observerDir) |> ignore
    Directory.CreateDirectory(copyDir) |> ignore
    try
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let next = { initial with Sequence = 1L; Hash = String.replicate 64 "b" }
        let signer = Signer(DirectoryLog(observerDir), initial, observer, "observer", serviceKey, "service")
        let genesis = signer.Head() |> Option.get
        let binding = Binding(signer)
        let publisher dir name (bytes: byte array) = File.WriteAllBytes(Path.Combine(dir, name), bytes); MeasurementHost.FormalAttempt.Durable
        let copy = MeasurementHost.FileAnchorCopy.Store(copyDir, genesis, publisher)
        let generations = copy :> IGenerationCopy
        let service = DecisionService(GenerationService(binding :> IGenerationLog, generations), generations, copy :> IDecisionCopy, binding :> IDecisionLog, initial, serviceKey, "service")
        Assert.True(service.Start(7L))
        Assert.Equal(Some MeasurementHost.AnchorContract.Applied, service.Compare({ OperationId = "op"; Expected = initial; Next = next }))
        let _, decisions = (copy :> IDecisionCopy).ReadDecisions() |> Option.get
        let applied = List.exactlyOne decisions
        if mode <> "intact" then
            // The forged file uses the copy's unkeyed checksum and keeps the decision head.
            use output = new MemoryStream()
            use writer = new BinaryWriter(output, Text.UTF8Encoding(false, true), true)
            let writeHead (head: LogHead) = writer.Write(head.Sequence); writer.Write(head.Hash)
            writer.Write(1uy)
            writeHead applied.Previous
            writeHead applied.Previous
            writeHead applied.Head
            writer.Write(7L)
            writer.Write(0uy)
            writer.Flush()
            let body = output.ToArray()
            File.WriteAllBytes(Path.Combine(copyDir, sprintf "%020d.record" applied.Head.Sequence), Array.append body (SHA256.HashData body))
            Assert.Equal(Some applied.Head, (MeasurementHost.FileAnchorCopy.Store(copyDir, genesis, publisher) :> IGenerationCopy).ReadHead())
        let reopened = MeasurementHost.FileAnchorCopy.Store(copyDir, genesis, publisher)
        let reopenedGeneration = reopened :> IGenerationCopy
        // A failed lookup returns None like an absent decision; it must not count as evidence of absence.
        let failing =
            { new IDecisionLog with
                member _.Append(record, signature) = (binding :> IDecisionLog).Append(record, signature)
                member _.Read(sequence) = if sequence = applied.Head.Sequence then None else (binding :> IDecisionLog).Read(sequence)
              interface IGenerationDecisionLog with
                member _.IsCurrentGeneration(generation) = (binding :> IGenerationDecisionLog).IsCurrentGeneration(generation)
                member _.HeadForGeneration(generation) = (binding :> IGenerationDecisionLog).HeadForGeneration(generation)
                member _.ReadForGeneration(sequence, generation) = if sequence = applied.Head.Sequence then None else (binding :> IGenerationDecisionLog).ReadForGeneration(sequence, generation)
              interface IDecisionPresenceLog with
                member _.DecisionAt(sequence, generation) = if sequence = applied.Head.Sequence then DecisionUnavailable else (binding :> IDecisionPresenceLog).DecisionAt(sequence, generation) }
        let restartLog = if mode = "forged-lookup-failed" then failing else binding :> IDecisionLog
        let restarted = DecisionService(GenerationService(binding :> IGenerationLog, reopenedGeneration), reopenedGeneration, reopened :> IDecisionCopy, restartLog, initial, serviceKey, "service")
        let started = restarted.Start(8L)
        if mode = "intact" then
            Assert.True(started)
            Assert.Equal(Some next, restarted.Read())
        else
            Assert.False(started)
            Assert.Equal(None, restarted.Read())
            Assert.Equal(MeasurementHost.AnchorService.ReplayUnavailable, restarted.Lookup({ OperationId = "op"; Expected = initial; Next = next }))
    finally Directory.Delete(root, true)

// Shared unit 11 setup: a registered signer generation, a separate prepared chain and P-256 test keys.
type private CompletionFixture(root: string) =
    let observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let service = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let runner = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let approver = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let recovery = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
    let logDir = Path.Combine(root, "log")
    let trustDir = Path.Combine(root, "trust")
    do Directory.CreateDirectory(trustDir) |> ignore
    let checkpoints = MemoryChainCheckpoints()
    let mutable now = 1_800_000_000_000L
    let preparedDir = Path.Combine(root, "prepared")
    do Directory.CreateDirectory(logDir) |> ignore
    let resolutionDir = Path.Combine(root, "resolutions")
    do Directory.CreateDirectory(preparedDir) |> ignore
    do Directory.CreateDirectory(resolutionDir) |> ignore
    let mutable state = initial
    member _.Observer = observer
    member _.Service = service
    member _.Runner = runner
    member _.Approver = approver
    member _.Initial = initial
    member _.PreparedDir = preparedDir
    member _.ResolutionDir = resolutionDir
    member _.Checkpoints = checkpoints
    member _.Recovery = recovery
    member _.LogDir = logDir
    member _.Now = now
    member _.Wait(milliseconds: int64) = now <- now + milliseconds
    member _.NewPrepared() = PreparedLog(DirectoryLog(preparedDir), "host", "install", observer, "observer", runner, "runner")
    member this.NewTrust(?store: IChainCheckpointStore, ?hostId: string, ?directory: string) =
        TrustChain(DirectoryLog(defaultArg directory trustDir), defaultArg hostId "host", "install", observer, "observer", "root", recovery, (fun () -> now, now), defaultArg store (checkpoints :> IChainCheckpointStore))
    // With the approver, the signer has the trust chain and a chain checkpoint store, and the recovery root registers the approver key once.
    member this.NewSigner(?withApprover: bool, ?resolutions: string, ?store: IChainCheckpointStore, ?beforeResolution: unit -> unit) =
        let resolutions = DirectoryLog(defaultArg resolutions resolutionDir)
        if defaultArg withApprover false then
            let store = defaultArg store (checkpoints :> IChainCheckpointStore)
            let signer = Signer(DirectoryLog(logDir), initial, observer, "observer", service, "service", prepared = this.NewPrepared(), trust = this.NewTrust(store), chainCheckpoints = store, resolutions = resolutions, beforeResolution = defaultArg beforeResolution ignore)
            match signer.TrustLedger() with
            | Some ledger when not (ledger.Keys.ContainsKey "approver") ->
                let record: KeyRegistration = { RegisteredKeyId = "approver"; Role = "approver"; PublicKey = publicKeyHex approver; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = "root" }
                Assert.True(signer.RegisterKey(record, sign recovery (encodeKeyRegistration record)))
            | _ -> ()
            signer
        else Signer(DirectoryLog(logDir), initial, observer, "observer", service, "service", prepared = this.NewPrepared(), resolutions = resolutions)
    // Receives one approval evidence document, waits when the action needs it and approves it with the given approver key.
    member _.ApproveEvidence(signer: Signer, e: ApprovalEvidence, ?key: ECDsa, ?keyId: string) =
        match signer.ReceivePlan(encodeApprovalEvidence e) with
        | None -> false
        | Some receipt ->
            if e.Action = "restore-plan" || e.Action = "fence-release" then now <- now + RequiredGap
            let ledger = signer.TrustLedger() |> Option.get
            let approval: PlanApproval = { Action = receipt.Action; RecoveryId = receipt.RecoveryId; PlanHash = receipt.PlanHash; ReceiptSequence = receipt.Sequence; ReceiptHash = ledger.Heads[receipt.Sequence]; KeyId = defaultArg keyId "approver" }
            signer.ApprovePlan(approval, sign (defaultArg key approver) (encodePlanApproval approval))
    // A restore plan for the exact resolution bytes, received, waited 24 hours plus 2d and approved with the approver key.
    member this.ApproveResolution(signer: Signer, record: ProcessResolution, ?key: ECDsa, ?keyId: string, ?expires: int64, ?recoveryId: string, ?fence: string) =
        let e = { Action = "restore-plan"; RecoveryId = defaultArg recoveryId ("recovery-" + Guid.NewGuid().ToString("N")); FenceId = defaultArg fence "fence-1"; FenceGeneration = 1L; Cites = 0L
                  SubjectHash = resolutionHash record; OperationIds = record.ResolvedOperationIds; DetailHashes = []; ExpiresAt = defaultArg expires (now + 10L * WaitMilliseconds) }
        this.ApproveEvidence(signer, e, defaultArg key approver, defaultArg keyId "approver")
    member _.ApprovalSequence(signer: Signer, action: string, recoveryId: string) =
        (signer.TrustLedger() |> Option.get).Approvals |> Map.toSeq |> Seq.find (fun (_, a) -> a.Approval.Action = action && a.Approval.RecoveryId = recoveryId) |> fst
    member _.State with get () = state and set value = state <- value
    member _.Encode(value: AnchorState) = Convert.ToBase64String(encodeAnchorState value)
    member this.Prepare(prepared: PreparedLog, operation: string, ?runnerProcess: string, ?requested: AnchorState) =
        let next = defaultArg requested { state with Sequence = state.Sequence + 1L; Hash = String.replicate 64 "b" }
        let record: PreparedRequest = { HostId = "host"; InstallId = "install"; OperationId = operation; RequestHash = casRequestHash "host" "install" operation (this.Encode state) (this.Encode next); RunnerProcess = defaultArg runnerProcess "process-1"; KeyId = "runner" }
        record, sign runner (encodePreparedRequest record)
    member this.TryDecide(signer: Signer, operation: string, generation: int64) =
        let head = signer.Head() |> Option.get
        let next = { state with Sequence = state.Sequence + 1L; Hash = String.replicate 64 "b" }
        let record: Record = { HostId = "host"; InstallId = "install"; OperationId = operation; KeyId = "service"; Expected = this.Encode state; Requested = this.Encode next; Decision = "applied"; Sequence = head.Sequence + 1L; PreviousHash = head.Hash; ServiceGeneration = generation }
        match signer.Append(record, sign service (encode record)) with
        | Some logged ->
            state <- next
            signer.ReadDecision(logged.Sequence)
        | None -> None
    member this.Decide(signer: Signer, operation: string, generation: int64) = this.TryDecide(signer, operation, generation) |> Option.get
    // The service-signed submission of an executor receipt; the observer refuses receipts without it.
    member _.Submit(signer: Signer, (bytes: byte array, signature: byte array), ?key: ECDsa) =
        let receipt = (decodeCasReceipt bytes).Value
        let submission = encodeReceiptSubmission "host" receipt.OperationId (receiptEnvelopeHash bytes signature) receipt.ServiceGeneration "service"
        signer.AppendReceipt(bytes, signature, sign (defaultArg key service) submission)
    member _.Receipt(entry: DecisionEntry, ?runnerProcess: string) =
        let receipt: CasReceipt = { HostId = "host"; OperationId = entry.Record.OperationId; Decision = entry.Record.Decision; DecisionSequence = entry.Head.Sequence; DecisionHash = entry.Head.Hash; ServiceGeneration = entry.Record.ServiceGeneration; RunnerProcess = defaultArg runnerProcess "process-1"; KeyId = "runner" }
        let bytes = encodeCasReceipt receipt
        bytes, sign runner bytes
    member _.Completion(signer: Signer, proof: StorageProof, ?proofHash: string) =
        let head = signer.Head() |> Option.get
        let record: Completion = { HostId = "host"; OperationId = proof.OperationId; ProofHash = defaultArg proofHash (storageProofHash proof); Sequence = head.Sequence + 1L; PreviousHash = head.Hash; ServiceGeneration = proof.ServiceGeneration; KeyId = "service" }
        record, sign service (encodeCompletion record)
    member _.Resolution(signer: Signer, prepared: PreparedLog, ids: string list, ?runnerProcess: string) =
        let log = signer.Head() |> Option.get
        let preparedHead = prepared.Head() |> Option.get
        let chain = signer.ResolutionHead() |> Option.get
        let record: ProcessResolution = { HostId = "host"; RunnerProcess = defaultArg runnerProcess "process-1"; ResolvedOperationIds = ids; PreparedSequence = preparedHead.Sequence; PreparedHash = preparedHead.Hash; LogSequence = log.Sequence; LogHash = log.Hash; Sequence = chain.Sequence + 1L; PreviousHash = chain.Hash; KeyId = "approver" }
        record, sign approver (encodeProcessResolution record)
    interface IDisposable with
        member _.Dispose() = observer.Dispose(); service.Dispose(); runner.Dispose(); approver.Dispose(); recovery.Dispose()

let private withCompletion (action: CompletionFixture -> unit) =
    let root = Path.Combine(Path.GetTempPath(), "morph-completion-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        use fixture = new CompletionFixture(root)
        action fixture
    finally Directory.Delete(root, true)

let private started (fixture: CompletionFixture) (signer: Signer) generation =
    Assert.True((signer.StartGeneration(signer.Head() |> Option.get, generation)).IsSome)
    Assert.True(signer.RegisterServiceKey())

// Remaining list item 4: the service submits a receipt to the real observer signer over mutual TLS on loopback, receives
// the entry with a storage proof the observer key signed, and reads the same entry back; a second submission is refused.
[<Fact>]
let ``observer signer serves receipt submissions over mutual TLS`` () = withCompletion (fun fixture ->
    let signer = fixture.NewSigner()
    let prepared = fixture.NewPrepared()
    started fixture signer 1L
    let record, signature = fixture.Prepare(prepared, "op-1")
    prepared.Prepare(record, signature) |> ignore
    let decision = fixture.Decide(signer, "op-1", 1L)
    let bytes, runnerSignature = fixture.Receipt decision
    let submission = sign fixture.Service (encodeReceiptSubmission "host" "op-1" (receiptEnvelopeHash bytes runnerSignature) 1L "service")
    let issue (root: System.Security.Cryptography.X509Certificates.X509Certificate2) (key: ECDsa) (name: string) (usage: string) =
        let request = System.Security.Cryptography.X509Certificates.CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256)
        request.CertificateExtensions.Add(System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension(false, false, 0, true))
        let uses = OidCollection()
        uses.Add(Oid(usage)) |> ignore
        request.CertificateExtensions.Add(System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension(uses, true))
        let names = System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder()
        names.AddDnsName(name)
        request.CertificateExtensions.Add(names.Build())
        use cert = request.Create(root, DateTimeOffset.UtcNow.AddMinutes(-10), DateTimeOffset.UtcNow.AddMinutes(10), RandomNumberGenerator.GetBytes(16))
        use keyed = System.Security.Cryptography.X509Certificates.ECDsaCertificateExtensions.CopyWithPrivateKey(cert, key)
        System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(keyed.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pfx), null, System.Security.Cryptography.X509Certificates.X509KeyStorageFlags.UserKeySet)
    use caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let caRequest = System.Security.Cryptography.X509Certificates.CertificateRequest("CN=test root", caKey, HashAlgorithmName.SHA256)
    caRequest.CertificateExtensions.Add(System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension(true, false, 0, true))
    caRequest.CertificateExtensions.Add(System.Security.Cryptography.X509Certificates.X509KeyUsageExtension(System.Security.Cryptography.X509Certificates.X509KeyUsageFlags.KeyCertSign, true))
    use ca = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1))
    use serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    use clientKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    use serverCert = issue ca serverKey "localhost" "1.3.6.1.5.5.7.3.1"
    use clientCert = issue ca clientKey "client" "1.3.6.1.5.5.7.3.2"
    let digest (value: byte array) = SHA256.HashData(value) |> Convert.ToHexString |> fun text -> text.ToLowerInvariant()
    let serverPolicy: MeasurementHost.AnchorAuthentication.PeerPolicy = { Root = ca; KeyHash = digest (serverKey.ExportSubjectPublicKeyInfo()); Eku = "1.3.6.1.5.5.7.3.1"; RevocationClear = fun _ -> true }
    let clientPolicy: MeasurementHost.AnchorAuthentication.PeerPolicy = { Root = ca; KeyHash = digest (clientKey.ExportSubjectPublicKeyInfo()); Eku = "1.3.6.1.5.5.7.3.2"; RevocationClear = fun _ -> true }
    let completions = Binding(signer) :> ICompletionLog
    // The first storage proof of this host follows no earlier proof.
    let before = signer.Head() |> Option.get
    let submitOnce () =
        let listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0)
        try
            listener.Start()
            let port = (listener.LocalEndpoint :?> System.Net.IPEndPoint).Port
            use cancel = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15.))
            let serving = task {
                use! accepted = listener.AcceptTcpClientAsync(cancel.Token)
                return! MeasurementHost.SignerTransport.serveReceiptOnce accepted serverCert clientPolicy completions cancel.Token
            }
            let result =
                MeasurementHost.SignerTransport.submitReceipt System.Net.IPAddress.Loopback port "localhost" clientCert serverPolicy fixture.Observer "observer"
                    before noPreviousProof bytes runnerSignature submission cancel.Token
            result.Result, serving.Result
        finally listener.Stop()
    let entry, served = submitOnce ()
    Assert.True(served)
    Assert.True(entry.IsSome)
    let entry = entry.Value
    Assert.Equal(before, entry.Previous)
    Assert.Equal(before.Sequence + 1L, entry.Head.Sequence)
    Assert.Equal(receiptEnvelopeHash bytes runnerSignature, entry.Proof.ReceiptHash)
    Assert.True(verifyStorageProofForKey "observer" fixture.Observer (encodeStorageProof entry.Proof) entry.ProofSignature)
    Assert.Equal(Some entry, signer.ReadReceipt(entry.Head.Sequence))
    let again, servedAgain = submitOnce ()
    Assert.Equal(None, again)
    Assert.False(servedAgain)
    Assert.Equal(Some entry.Head, signer.Head()))

// GH-164 AC-9: the prepared chain is durable, executor-signed and refuses a different request hash for the same operation.
[<Fact>]
let ``prepared chain records one request hash per operation`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    let record, signature = fixture.Prepare(prepared, "op-1")
    let head = prepared.Prepare(record, signature)
    Assert.True(head.IsSome)
    Assert.Equal(head, prepared.Prepare(record, signature))
    let changed, changedSignature = fixture.Prepare(prepared, "op-1", requested = { fixture.Initial with Sequence = 1L; Hash = String.replicate 64 "c" })
    Assert.Equal(None, prepared.Prepare(changed, changedSignature))
    Assert.Equal(None, prepared.Prepare({ record with OperationId = "op-2" }, signature))
    let other, otherSignature = fixture.Prepare(prepared, "op-3")
    Assert.Equal(None, prepared.Prepare({ other with HostId = "other" }, sign fixture.Runner (encodePreparedRequest { other with HostId = "other" })))
    Assert.Equal(None, prepared.Prepare(other, sign fixture.Service (encodePreparedRequest other)))
    Assert.True((prepared.Prepare(other, otherSignature)).IsSome)
    let restarted = fixture.NewPrepared()
    Assert.Equal(Some record, restarted.Find("op-1"))
    Assert.Equal(Some [ "op-1"; "op-3" ], restarted.ForProcess("process-1"))
    Assert.Equal(Some ([]: string list), restarted.ForProcess("process-2"))
    Assert.Equal(None, PreparedLog(DirectoryLog(fixture.PreparedDir), "host", "install", fixture.Observer, "observer", fixture.Runner, "observer").Find("op-1"))
    let entry = Directory.GetDirectories(fixture.PreparedDir) |> Array.sort |> Array.head
    let path = Path.Combine(entry, "entry")
    let bytes = File.ReadAllBytes path
    bytes[10] <- bytes[10] ^^^ 1uy
    File.WriteAllBytes(path, bytes)
    Assert.Equal(None, fixture.NewPrepared().Find("op-1")))

// GH-164 AC-9: a storage proof requires the prepared record, the confirmed decision and an unbroken previous proof hash.
[<Fact>]
let ``observer issues storage proofs only for prepared confirmed decisions`` () = withCompletion (fun fixture ->
    let signer = fixture.NewSigner()
    let prepared = fixture.NewPrepared()
    started fixture signer 1L
    // With a prepared chain, a decision needs its prepared record and the same request hash.
    Assert.Equal(None, fixture.TryDecide(signer, "unprepared", 1L))
    let record, signature = fixture.Prepare(prepared, "op-1")
    prepared.Prepare(record, signature) |> ignore
    let decision = fixture.Decide(signer, "op-1", 1L)
    let bytes, runnerSignature = fixture.Receipt decision
    Assert.Equal(None, fixture.Submit(signer, fixture.Receipt(decision, runnerProcess = "process-2")))
    Assert.Equal(None, fixture.Submit(signer, (bytes, sign fixture.Service bytes)))
    let wrongHash = encodeCasReceipt { (decodeCasReceipt bytes).Value with DecisionHash = String.replicate 64 "f" }
    Assert.Equal(None, fixture.Submit(signer, (wrongHash, sign fixture.Runner wrongHash)))
    // The executor cannot obtain a proof without the service signature on the submission.
    Assert.Equal(None, signer.AppendReceipt(bytes, runnerSignature, sign fixture.Runner (encodeReceiptSubmission "host" "op-1" (receiptEnvelopeHash bytes runnerSignature) 1L "service")))
    Assert.Equal(None, fixture.Submit(signer, (bytes, runnerSignature), fixture.Runner))
    let before = signer.Head() |> Option.get
    let entry = fixture.Submit(signer, (bytes, runnerSignature)) |> Option.get
    let proof = entry.Proof
    Assert.Equal(before, entry.Previous)
    Assert.Equal(before.Sequence + 1L, entry.Head.Sequence)
    Assert.True(verifyStorageProofForKey "observer" fixture.Observer (encodeStorageProof proof) entry.ProofSignature)
    Assert.Equal(receiptEnvelopeHash bytes runnerSignature, proof.ReceiptHash)
    Assert.Equal(decision.Head.Sequence, proof.DecisionSequence)
    Assert.Equal(before.Hash, proof.PreviousHash)
    Assert.Equal(noPreviousProof, proof.PreviousProofHash)
    Assert.Equal(Some entry, signer.ReadReceipt(entry.Head.Sequence))
    Assert.Equal(None, fixture.Submit(signer, (bytes, runnerSignature)))
    let mismatched, mismatchedSignature = fixture.Prepare(prepared, "op-2", requested = { fixture.State with Sequence = fixture.State.Sequence + 5L; Hash = String.replicate 64 "c" })
    prepared.Prepare(mismatched, mismatchedSignature) |> ignore
    Assert.Equal(None, fixture.TryDecide(signer, "op-2", 1L))
    let wrong, wrongSignature = fixture.Completion(signer, proof, String.replicate 64 "e")
    Assert.Equal(None, signer.AppendCompletion(wrong, wrongSignature))
    let completion, completionSignature = fixture.Completion(signer, proof)
    Assert.Equal(None, signer.AppendCompletion(completion, sign fixture.Runner (encodeCompletion completion)))
    let completed = signer.AppendCompletion(completion, completionSignature) |> Option.get
    Assert.Equal(completion, completed.Completion)
    Assert.Equal(Some completed, signer.ReadCompletion(completed.Head.Sequence))
    let again, againSignature = fixture.Completion(signer, proof)
    Assert.Equal(None, signer.AppendCompletion(again, againSignature))
    let third, thirdSignature = fixture.Prepare(prepared, "op-3")
    prepared.Prepare(third, thirdSignature) |> ignore
    let thirdDecision = fixture.Decide(signer, "op-3", 1L)
    let next = fixture.Submit(signer, fixture.Receipt thirdDecision) |> Option.get
    Assert.Equal(storageProofHash proof, next.Proof.PreviousProofHash)
    let restarted = fixture.NewSigner()
    Assert.Equal(signer.Head(), restarted.Head())
    Assert.Equal(Some next, restarted.ReadReceipt(next.Head.Sequence))
    started fixture restarted 2L
    let stale, staleSignature = fixture.Completion(restarted, next.Proof)
    Assert.Equal(None, restarted.AppendCompletion(stale, staleSignature)))

// GH-164 AC-9: a fenced log accepts neither receipts nor completions.
[<Fact>]
let ``observer refuses receipts and completions after a fence`` () = withCompletion (fun fixture ->
    let signer = fixture.NewSigner()
    let prepared = fixture.NewPrepared()
    started fixture signer 1L
    let decide operation =
        let record, signature = fixture.Prepare(prepared, operation)
        prepared.Prepare(record, signature) |> ignore
        fixture.Decide(signer, operation, 1L)
    let first = decide "op-1"
    let second = decide "op-2"
    let stored = fixture.Submit(signer, fixture.Receipt first) |> Option.get
    let completion, completionSignature = fixture.Completion(signer, stored.Proof)
    Assert.True(signer.Fence())
    Assert.Equal(None, fixture.Submit(signer, fixture.Receipt second))
    let fenced, fencedSignature = fixture.Completion(signer, stored.Proof)
    Assert.Equal(None, signer.AppendCompletion(fenced, fencedSignature))
    Assert.NotEqual(completion.Sequence, fenced.Sequence)
    ignore completionSignature)

// GH-164 AC-9: the prepared chain refuses a second entry for the same operation even when the entry is observer-signed.
[<Fact>]
let ``prepared chain rejects a stored duplicate operation`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    let record, signature = fixture.Prepare(prepared, "op-1")
    let head = prepared.Prepare(record, signature) |> Option.get
    let body = canonical "prepared-entry" [ "observerKeyId", Text "observer"; "sequence", Number (head.Sequence + 1L); "previousHash", Text head.Hash
                                            "record", Text (Convert.ToBase64String(encodePreparedRequest record)); "runnerSignature", Text (Convert.ToBase64String signature) ]
    Assert.True(DirectoryLog(fixture.PreparedDir).TryCreate(head.Sequence + 1L, Array.append body (sign fixture.Observer body)))
    Assert.Equal(None, fixture.NewPrepared().Find("op-1")))

// GH-164 AC-9: one resolution record must name every unresolved operation of one executor process, each decided or sealed.
[<Fact>]
let ``observer resolution names every unresolved operation of the process`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    for operation in [ "op-1"; "op-2" ] do
        let record, signature = fixture.Prepare(prepared, operation)
        Assert.True((prepared.Prepare(record, signature)).IsSome)
    let signer = fixture.NewSigner(true)
    started fixture signer 1L
    Assert.Equal(Some [ "op-1"; "op-2" ], signer.Unresolved("process-1"))
    // An operation that is neither decided nor sealed cannot be resolved.
    // Each refused record below has its own waited plan approval, so the refusal comes from the record check itself.
    let undecided, undecidedSignature = fixture.Resolution(signer, prepared, [ "op-1"; "op-2" ])
    Assert.True(fixture.ApproveResolution(signer, undecided))
    Assert.False(signer.Resolve(undecided, undecidedSignature))
    let decided = fixture.Decide(signer, "op-1", 1L)
    Assert.True(signer.Seal("op-2"))
    // Heads where every operation of process-1 is settled, before a later prepare and decision of another process.
    let settledLog = signer.Head() |> Option.get
    let settledPrepared = prepared.Head() |> Option.get
    let other, otherSignature = fixture.Prepare(prepared, "op-9", runnerProcess = "process-2")
    Assert.True((prepared.Prepare(other, otherSignature)).IsSome)
    fixture.Decide(signer, "op-9", 1L) |> ignore
    for ids in [ [ "op-1" ]; [ "op-1"; "op-2"; "op-3" ]; [ "op-1"; "op-9" ] ] do
        let partial, partialSignature = fixture.Resolution(signer, prepared, ids)
        Assert.True(fixture.ApproveResolution(signer, partial))
        Assert.False(signer.Resolve(partial, partialSignature))
    let record, signature = fixture.Resolution(signer, prepared, [ "op-1"; "op-2" ])
    Assert.False(signer.Resolve(record, sign fixture.Service (encodeProcessResolution record)))
    let skipped = { record with Sequence = record.Sequence + 1L }
    Assert.True(fixture.ApproveResolution(signer, skipped))
    Assert.False(signer.Resolve(skipped, sign fixture.Approver (encodeProcessResolution skipped)))
    // A resolution must cite the current heads even when an earlier prefix would also settle every operation.
    let staleLog = { record with LogSequence = settledLog.Sequence; LogHash = settledLog.Hash }
    Assert.True(fixture.ApproveResolution(signer, staleLog))
    Assert.False(signer.Resolve(staleLog, sign fixture.Approver (encodeProcessResolution staleLog)))
    let stalePrepared = { record with PreparedSequence = settledPrepared.Sequence; PreparedHash = settledPrepared.Hash }
    Assert.True(fixture.ApproveResolution(signer, stalePrepared))
    Assert.False(signer.Resolve(stalePrepared, sign fixture.Approver (encodeProcessResolution stalePrepared)))
    // Without the trust chain the signer refuses the resolution; with it, a resolution needs the waited plan approval.
    Assert.False(fixture.NewSigner().Resolve(record, signature))
    Assert.False(signer.Resolve(record, signature))
    Assert.True(fixture.ApproveResolution(signer, record))
    let logHead = signer.Head()
    Assert.True(signer.Resolve(record, signature))
    // The resolution chain is separate, so the decision log head does not move.
    Assert.Equal(logHead, signer.Head())
    Assert.Equal(Some ([]: string list), signer.Unresolved("process-1"))
    Assert.Equal(Some [ "op-9" ], signer.Unresolved("process-2"))
    let again, againSignature = fixture.Resolution(signer, prepared, [ "op-1"; "op-2" ])
    Assert.False(signer.Resolve(again, againSignature))
    // A resolved operation gets no receipt and no later decision.
    Assert.Equal(None, fixture.Submit(signer, fixture.Receipt decided))
    Assert.Equal(None, fixture.TryDecide(signer, "op-2", 1L))
    let restarted = fixture.NewSigner(true)
    Assert.Equal(signer.Head(), restarted.Head())
    Assert.Equal(signer.ResolutionHead(), restarted.ResolutionHead())
    Assert.Equal(Some ([]: string list), restarted.Unresolved("process-1")))

// GH-164 AC-9: after a resolution the observer refuses receipts and completions for the resolved operations,
// and a receipt written behind the resolution chain makes that chain unreadable.
[<Fact>]
let ``observer refuses receipts and completions for resolved operations`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    let signer = fixture.NewSigner(true)
    started fixture signer 1L
    let decide operation =
        let record, signature = fixture.Prepare(prepared, operation)
        prepared.Prepare(record, signature) |> ignore
        fixture.Decide(signer, operation, 1L)
    let first = decide "op-1"
    let second = decide "op-2"
    let stored = fixture.Submit(signer, fixture.Receipt first) |> Option.get
    let record, signature = fixture.Resolution(signer, prepared, [ "op-1"; "op-2" ])
    Assert.True(fixture.ApproveResolution(signer, record))
    Assert.True(signer.Resolve(record, signature))
    let completion, completionSignature = fixture.Completion(signer, stored.Proof)
    Assert.Equal(None, signer.AppendCompletion(completion, completionSignature))
    Assert.Equal(None, fixture.Submit(signer, fixture.Receipt second))
    let chain = signer.ResolutionHead()
    // A signer pointed at an empty resolution directory finds the chain shorter than its retained checkpoint and refuses the receipt.
    let elsewhere = Path.Combine(fixture.ResolutionDir, "..", "elsewhere") |> Path.GetFullPath
    Directory.CreateDirectory(elsewhere) |> ignore
    Assert.Equal(None, fixture.Submit(fixture.NewSigner(true, elsewhere), fixture.Receipt second))
    // Only a signer whose checkpoint store has also lost the resolution accepts it, the residual case of section 3.
    let forgotten = MemoryChainCheckpoints()
    forgotten.Replace("trust", fixture.Checkpoints.Saved.TryFind "trust")
    Assert.True((fixture.Submit(fixture.NewSigner(true, elsewhere, forgotten), fixture.Receipt second)).IsSome)
    let restarted = fixture.NewSigner(true)
    Assert.True(restarted.Head().IsSome)
    Assert.True(chain.IsSome)
    Assert.Equal(None, restarted.ResolutionHead()))

// GH-164 AC-9: replay refuses an observer-signed resolution entry whose cited heads are not in the logs.
[<Fact>]
let ``resolution chain rejects an entry citing heads outside the logs`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    let signer = fixture.NewSigner(true)
    started fixture signer 1L
    let request, requestSignature = fixture.Prepare(prepared, "op-1")
    prepared.Prepare(request, requestSignature) |> ignore
    fixture.Decide(signer, "op-1", 1L) |> ignore
    let record, _ = fixture.Resolution(signer, prepared, [ "op-1" ])
    let changes = [ record; { record with LogHash = String.replicate 64 "d" }; { record with PreparedHash = String.replicate 64 "d" } ]
    let path = Path.Combine(fixture.ResolutionDir, "..", "crafted") |> Path.GetFullPath
    let mutable trustHead = (signer.TrustLedger() |> Option.get).Head
    let mutable observedAt = (signer.TrustLedger() |> Option.get).LastObservedAt
    let write (changed: ProcessResolution) =
        if Directory.Exists path then Directory.Delete(path, true)
        Directory.CreateDirectory(path) |> ignore
        let bytes = encodeProcessResolution changed
        let body = canonical "resolution-entry" [ "observerKeyId", Text "observer"; "sequence", Number 1L; "previousHash", Text changed.PreviousHash
                                                  "trustSequence", Number trustHead.Sequence; "trustHash", Text trustHead.Hash; "observedAt", Number observedAt
                                                  "serverAt", Number observedAt; "record", Text (Convert.ToBase64String bytes); "approvalSignature", Text (Convert.ToBase64String(sign fixture.Approver bytes)) ]
        let wire = Array.append body (sign fixture.Observer body)
        Assert.True(DirectoryLog(path).TryCreate(1L, wire))
        let store = MemoryChainCheckpoints()
        store.Replace("trust", fixture.Checkpoints.Saved.TryFind "trust")
        store.Replace("resolution", Some (signChainCheckpoint fixture.Observer "observer" "resolution" { Sequence = 1L; Hash = SHA256.HashData wire |> Convert.ToHexString |> fun v -> v.ToLowerInvariant() }))
        fixture.NewSigner(true, path, store).ResolutionHead()
    // Replay refuses an entry with no approved plan at its trust head.
    Assert.Equal(None, write record)
    // Every variant has its own approved plan, so only the cited heads differ.
    for changed in changes do Assert.True(fixture.ApproveResolution(signer, changed))
    trustHead <- (signer.TrustLedger() |> Option.get).Head
    observedAt <- (signer.TrustLedger() |> Option.get).LastObservedAt
    Assert.True((write record).IsSome)
    // An entry stamped before its plan approval does not read.
    let stamped = observedAt
    observedAt <- 0L
    Assert.Equal(None, write record)
    observedAt <- stamped
    Assert.Equal(None, write { record with LogHash = String.replicate 64 "d" })
    Assert.Equal(None, write { record with PreparedHash = String.replicate 64 "d" }))

// GH-164 AC-9: preparing again under a resolved executor process keeps every chain readable.
[<Fact>]
let ``prepare after resolution keeps the logs readable`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    let signer = fixture.NewSigner(true)
    started fixture signer 1L
    let record, signature = fixture.Prepare(prepared, "op-1")
    prepared.Prepare(record, signature) |> ignore
    fixture.Decide(signer, "op-1", 1L) |> ignore
    let resolution, resolutionSignature = fixture.Resolution(signer, prepared, [ "op-1" ])
    Assert.True(fixture.ApproveResolution(signer, resolution))
    Assert.True(signer.Resolve(resolution, resolutionSignature))
    let next, nextSignature = fixture.Prepare(prepared, "op-2")
    Assert.True((prepared.Prepare(next, nextSignature)).IsSome)
    Assert.True(signer.Head().IsSome)
    Assert.True(signer.ResolutionHead().IsSome)
    let restarted = fixture.NewSigner(true)
    Assert.Equal(signer.Head(), restarted.Head())
    Assert.Equal(signer.ResolutionHead(), restarted.ResolutionHead())
    Assert.Equal(Some [ "op-2" ], restarted.Unresolved("process-1")))

// GH-164 unit 12: a batch restore record needs a waited restore plan approval for its exact bytes and an approver key
// that the trust chain holds valid at the position the resolution is checked.
[<Fact>]
let ``resolution needs a waited plan approval and a trusted approver key`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    let signer = fixture.NewSigner(true)
    started fixture signer 1L
    let request, requestSignature = fixture.Prepare(prepared, "op-1")
    prepared.Prepare(request, requestSignature) |> ignore
    fixture.Decide(signer, "op-1", 1L) |> ignore
    let record, signature = fixture.Resolution(signer, prepared, [ "op-1" ])
    // A plan approved before the wait is refused, so the resolution stays refused.
    let evidence = encodeApprovalEvidence { Action = "restore-plan"; RecoveryId = "early"; FenceId = "fence-1"; FenceGeneration = 1L; Cites = 0L; SubjectHash = resolutionHash record
                                            OperationIds = [ "op-1" ]; DetailHashes = []; ExpiresAt = 1_900_000_000_000L }
    let receipt = signer.ReceivePlan(evidence) |> Option.get
    fixture.Wait(RequiredGap - 1L)
    let ledger = signer.TrustLedger() |> Option.get
    let early: PlanApproval = { Action = "restore-plan"; RecoveryId = "early"; PlanHash = receipt.PlanHash; ReceiptSequence = receipt.Sequence; ReceiptHash = ledger.Heads[receipt.Sequence]; KeyId = "approver" }
    Assert.False(signer.ApprovePlan(early, sign fixture.Approver (encodePlanApproval early)))
    Assert.False(signer.Resolve(record, signature))
    // A plan for other bytes does not cover this record, and a key other than the registered approver key cannot approve.
    let other = { record with ResolvedOperationIds = [ "op-1"; "op-x" ] }
    Assert.True(fixture.ApproveResolution(signer, other))
    Assert.False(signer.Resolve(record, signature))
    Assert.False(fixture.ApproveResolution(signer, record, fixture.Runner))
    Assert.False(signer.Resolve(record, signature))
    // A plan for another record with the same operation ids, and a plan for this record that names other operation ids,
    // do not cover this record either.
    Assert.True(fixture.ApproveResolution(signer, { record with Sequence = record.Sequence + 5L }))
    Assert.False(signer.Resolve(record, signature))
    let otherIds = { Action = "restore-plan"; RecoveryId = "recovery-other-ids"; FenceId = "fence-1"; FenceGeneration = 1L; Cites = 0L; SubjectHash = resolutionHash record
                     OperationIds = [ "op-9" ]; DetailHashes = []; ExpiresAt = fixture.Now + 10L * WaitMilliseconds }
    Assert.True(fixture.ApproveEvidence(signer, otherIds))
    Assert.False(signer.Resolve(record, signature))
    Assert.True(fixture.ApproveResolution(signer, record))
    // The approval cites the decision log head current at approval time.
    let approved = (signer.TrustLedger() |> Option.get).Approvals |> Map.toSeq |> Seq.map snd |> Seq.find (fun a -> a.Evidence.SubjectHash = resolutionHash record)
    Assert.Equal(signer.Head(), Some approved.Log)
    // A resolution signed by a key that is not a registered approver is refused even with the approved plan.
    Assert.False(signer.Resolve(record, sign fixture.Service (encodeProcessResolution record)))
    // After the recovery root revokes the approver, its resolution is refused at the new trust position.
    let before = signer.TrustLedger() |> Option.get
    let revocation: KeyRevocation = { RevokedKeyId = "approver"; Reason = "rotation"; Sequence = before.Head.Sequence + 1L; PreviousHash = before.Head.Hash; KeyId = "root" }
    Assert.True(signer.RevokeKey(revocation, sign fixture.Recovery (encodeTrustRevocation revocation 0L), 0L))
    Assert.False(signer.Resolve(record, signature))
    Assert.Equal(Some [ "op-1" ], signer.Unresolved("process-1")))

// GH-164 unit 12: a plan approval signed after the last verified point by a key later revoked as compromised is not a basis for a resolution.
[<Fact>]
let ``resolution refuses a plan approved by a later compromised approver`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    let signer = fixture.NewSigner(true)
    started fixture signer 1L
    let request, requestSignature = fixture.Prepare(prepared, "op-1")
    prepared.Prepare(request, requestSignature) |> ignore
    fixture.Decide(signer, "op-1", 1L) |> ignore
    let verified = (signer.TrustLedger() |> Option.get).Head.Sequence
    let original, _ = fixture.Resolution(signer, prepared, [ "op-1" ])
    let record = { original with KeyId = "approver-2" }
    Assert.True(fixture.ApproveResolution(signer, record))
    let ledger = signer.TrustLedger() |> Option.get
    let revocation: KeyRevocation = { RevokedKeyId = "approver"; Reason = "compromise"; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = "root" }
    Assert.True(signer.RevokeKey(revocation, sign fixture.Recovery (encodeTrustRevocation revocation verified), verified))
    let after = signer.TrustLedger() |> Option.get
    use approver2 = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let registration: KeyRegistration = { RegisteredKeyId = "approver-2"; Role = "approver"; PublicKey = publicKeyHex approver2; Sequence = after.Head.Sequence + 1L; PreviousHash = after.Head.Hash; KeyId = "root" }
    Assert.True(signer.RegisterKey(registration, sign fixture.Recovery (encodeKeyRegistration registration)))
    let resolutionSignature = sign approver2 (encodeProcessResolution record)
    Assert.False(signer.Resolve(record, resolutionSignature))
    // A trusted plan for the same record that names other operation ids, or that has expired, does not let the suspect
    // matching plan through: the match, the expiry and the suspect range are judged on one plan.
    let mismatched = { Action = "restore-plan"; RecoveryId = "recovery-mismatched"; FenceId = "fence-1"; FenceGeneration = 1L; Cites = 0L; SubjectHash = resolutionHash record
                       OperationIds = [ "op-9" ]; DetailHashes = []; ExpiresAt = fixture.Now + 10L * WaitMilliseconds }
    Assert.True(fixture.ApproveEvidence(signer, mismatched, approver2, "approver-2"))
    Assert.False(signer.Resolve(record, resolutionSignature))
    Assert.True(fixture.ApproveResolution(signer, record, approver2, "approver-2", expires = fixture.Now + RequiredGap + 1000L))
    fixture.Wait(1000L)
    Assert.False(signer.Resolve(record, resolutionSignature))
    Assert.Equal(Some [ "op-1" ], signer.Unresolved("process-1"))
    // A matching, unexpired plan from the trusted approver resolves it.
    Assert.True(fixture.ApproveResolution(signer, record, approver2, "approver-2"))
    Assert.True(signer.Resolve(record, resolutionSignature)))

// GH-164 unit 12: a resolution that the trust chain judged at an earlier position stays readable after the key is revoked.
[<Fact>]
let ``resolution judged before a revocation stays readable`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    let signer = fixture.NewSigner(true)
    started fixture signer 1L
    let request, requestSignature = fixture.Prepare(prepared, "op-1")
    prepared.Prepare(request, requestSignature) |> ignore
    fixture.Decide(signer, "op-1", 1L) |> ignore
    let record, signature = fixture.Resolution(signer, prepared, [ "op-1" ])
    Assert.True(fixture.ApproveResolution(signer, record))
    Assert.True(signer.Resolve(record, signature))
    let before = signer.TrustLedger() |> Option.get
    let revocation: KeyRevocation = { RevokedKeyId = "approver"; Reason = "rotation"; Sequence = before.Head.Sequence + 1L; PreviousHash = before.Head.Hash; KeyId = "root" }
    Assert.True(signer.RevokeKey(revocation, sign fixture.Recovery (encodeTrustRevocation revocation 0L), 0L))
    let restarted = fixture.NewSigner(true)
    Assert.Equal(signer.ResolutionHead(), restarted.ResolutionHead())
    Assert.Equal(Some ([]: string list), restarted.Unresolved("process-1")))

// GH-164 unit 12 delta review: a resolution written on a plan whose approver is later revoked as compromised stays readable;
// the suspect range refuses new resolutions only, and the revocation fence holds new decisions.
[<Fact>]
let ``resolution written before a compromise of its plan approver stays readable`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    let signer = fixture.NewSigner(true)
    started fixture signer 1L
    let request, requestSignature = fixture.Prepare(prepared, "op-1")
    prepared.Prepare(request, requestSignature) |> ignore
    fixture.Decide(signer, "op-1", 1L) |> ignore
    let record, signature = fixture.Resolution(signer, prepared, [ "op-1" ])
    Assert.True(fixture.ApproveResolution(signer, record))
    Assert.True(signer.Resolve(record, signature))
    let before = signer.TrustLedger() |> Option.get
    let revocation: KeyRevocation = { RevokedKeyId = "approver"; Reason = "compromise"; Sequence = before.Head.Sequence + 1L; PreviousHash = before.Head.Hash; KeyId = "root" }
    Assert.True(signer.RevokeKey(revocation, sign fixture.Recovery (encodeTrustRevocation revocation 0L), 0L))
    let restarted = fixture.NewSigner(true)
    Assert.Equal(signer.ResolutionHead(), restarted.ResolutionHead())
    Assert.Equal(Some ([]: string list), restarted.Unresolved("process-1")))

// GH-164 unit 12 carry-forward: truncating the resolution chain below its retained checkpoint fails closed.
[<Fact>]
let ``resolution chain truncation below its checkpoint is refused`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    let signer = fixture.NewSigner(true)
    started fixture signer 1L
    let decide operation =
        let record, signature = fixture.Prepare(prepared, operation)
        prepared.Prepare(record, signature) |> ignore
        fixture.Decide(signer, operation, 1L)
    let first = decide "op-1"
    let record, signature = fixture.Resolution(signer, prepared, [ "op-1" ])
    Assert.True(fixture.ApproveResolution(signer, record))
    Assert.True(signer.Resolve(record, signature))
    let entry = Directory.GetDirectories(fixture.ResolutionDir) |> Array.exactlyOne
    let rec remove remaining =
        try Directory.Delete(entry, true)
        with :? IOException | :? UnauthorizedAccessException when remaining > 0 -> Threading.Thread.Sleep(50); remove (remaining - 1)
    remove 100
    // The resolution is not silently undone: receipts, completions and the unresolved list are refused instead.
    Assert.Equal(None, fixture.Submit(signer, fixture.Receipt first))
    Assert.Equal(None, signer.Unresolved("process-1"))
    Assert.Equal(None, signer.ResolutionHead()))

// GH-164 unit 12 carry-forward: two signer instances over the same directories serialize the resolution check and write.
[<Fact>]
let ``resolution check and write exclude another signer instance`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    let other = fixture.NewSigner(true)
    started fixture other 1L
    let decide operation =
        let record, signature = fixture.Prepare(prepared, operation)
        prepared.Prepare(record, signature) |> ignore
        fixture.Decide(other, operation, 1L)
    let decided = decide "op-1"
    let mutable racing: Threading.Tasks.Task<ReceiptEntry option> = null
    let mutable finishedEarly = true
    let signer = fixture.NewSigner(true, beforeResolution = (fun () ->
        racing <- Threading.Tasks.Task.Run(fun () -> fixture.Submit(other, fixture.Receipt decided))
        finishedEarly <- racing.Wait(300)))
    let record, signature = fixture.Resolution(signer, prepared, [ "op-1" ])
    Assert.True(fixture.ApproveResolution(signer, record))
    Assert.True(signer.Resolve(record, signature))
    // The other instance waited for the writer lock and then saw the resolution, so the chain stays readable.
    Assert.False(finishedEarly)
    Assert.Equal(None, racing.Result)
    Assert.Equal(Some ([]: string list), other.Unresolved("process-1"))
    Assert.True(other.ResolutionHead().IsSome))

// GH-164 unit 12: before unit 12 the default signer refuses all four approver actions and every resolution.
[<Fact>]
let ``signer without a trust chain refuses every approval`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    let signer = fixture.NewSigner()
    started fixture signer 1L
    let request, requestSignature = fixture.Prepare(prepared, "op-1")
    prepared.Prepare(request, requestSignature) |> ignore
    fixture.Decide(signer, "op-1", 1L) |> ignore
    let record, signature = fixture.Resolution(signer, prepared, [ "op-1" ])
    for action in [ "restore-plan"; "restore-completion"; "fence-release"; "guard-removal" ] do
        let plan = action = "restore-plan"
        let evidence = encodeApprovalEvidence { Action = action; RecoveryId = "recovery-1"; FenceId = "fence-1"; FenceGeneration = 1L; Cites = (if plan then 0L else 1L); SubjectHash = resolutionHash record
                                                OperationIds = (if plan || action = "restore-completion" then [ "op-1" ] else []); DetailHashes = []; ExpiresAt = (if plan then 1_900_000_000_000L else 0L) }
        Assert.Equal(None, signer.ReceivePlan(evidence))
        let approval: PlanApproval = { Action = action; RecoveryId = "recovery-1"; PlanHash = evidenceHash evidence; ReceiptSequence = 1L; ReceiptHash = String.replicate 64 "a"; KeyId = "approver" }
        Assert.False(signer.ApprovePlan(approval, sign fixture.Approver (encodePlanApproval approval)))
    let registration: KeyRegistration = { RegisteredKeyId = "approver"; Role = "approver"; PublicKey = publicKeyHex fixture.Approver; Sequence = 1L; PreviousHash = String.replicate 64 "a"; KeyId = "root" }
    Assert.False(signer.RegisterKey(registration, sign fixture.Recovery (encodeKeyRegistration registration)))
    Assert.Equal(None, signer.TrustLedger())
    Assert.False(signer.Resolve(record, signature)))

// GH-164 unit 12 review: a recovery root revoked for compromise or loss fences every host for good, so no resolution is accepted
// and an existing resolution chain no longer reads.
[<Fact>]
let ``recovery root loss refuses resolutions and fences the resolution chain`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    let signer = fixture.NewSigner(true)
    started fixture signer 1L
    let prepare (operation: string) (runnerProcess: string) =
        let request, requestSignature = fixture.Prepare(prepared, operation, runnerProcess)
        prepared.Prepare(request, requestSignature) |> ignore
    prepare "op-1" "process-1"
    fixture.Decide(signer, "op-1", 1L) |> ignore
    prepare "op-2" "process-2"
    fixture.Decide(signer, "op-2", 1L) |> ignore
    let first, firstSignature = fixture.Resolution(signer, prepared, [ "op-1" ])
    Assert.True(fixture.ApproveResolution(signer, first))
    Assert.True(signer.Resolve(first, firstSignature))
    let second, secondSignature = fixture.Resolution(signer, prepared, [ "op-2" ], "process-2")
    Assert.True(fixture.ApproveResolution(signer, second))
    let ledger = signer.TrustLedger() |> Option.get
    let revocation: KeyRevocation = { RevokedKeyId = "root"; Reason = "compromise"; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = "root" }
    Assert.True(signer.RevokeKey(revocation, sign fixture.Recovery (encodeTrustRevocation revocation 0L), 0L))
    Assert.True((signer.TrustLedger() |> Option.get).Permanent)
    Assert.False(signer.Resolve(second, secondSignature))
    Assert.Equal(None, signer.ResolutionHead())
    Assert.Equal(None, signer.Unresolved("process-2"))
    prepare "op-3" "process-3"
    Assert.Equal(None, fixture.TryDecide(signer, "op-3", 1L)))

// GH-164 unit 12 review: a loss revocation fences every host; new decisions wait for the fence release, while a resolution
// approved by the newly registered approver resolves the outstanding work.
[<Fact>]
let ``an open revocation fence refuses new decisions until its release`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    let signer = fixture.NewSigner(true)
    started fixture signer 1L
    let request, requestSignature = fixture.Prepare(prepared, "op-1")
    prepared.Prepare(request, requestSignature) |> ignore
    fixture.Decide(signer, "op-1", 1L) |> ignore
    let before = signer.TrustLedger() |> Option.get
    let revocation: KeyRevocation = { RevokedKeyId = "approver"; Reason = "loss"; Sequence = before.Head.Sequence + 1L; PreviousHash = before.Head.Hash; KeyId = "root" }
    Assert.True(signer.RevokeKey(revocation, sign fixture.Recovery (encodeTrustRevocation revocation 0L), 0L))
    let fence = revocationFence revocation.Sequence
    let other, otherSignature = fixture.Prepare(prepared, "op-2", "process-2")
    prepared.Prepare(other, otherSignature) |> ignore
    Assert.Equal(None, fixture.TryDecide(signer, "op-2", 1L))
    use approver2 = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let ledger = signer.TrustLedger() |> Option.get
    let registration: KeyRegistration = { RegisteredKeyId = "approver-2"; Role = "approver"; PublicKey = publicKeyHex approver2; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = "root" }
    Assert.True(signer.RegisterKey(registration, sign fixture.Recovery (encodeKeyRegistration registration)))
    let original, _ = fixture.Resolution(signer, prepared, [ "op-1" ])
    let record = { original with KeyId = "approver-2" }
    Assert.True(fixture.ApproveResolution(signer, record, approver2, "approver-2", recoveryId = "recovery-1", fence = fence))
    Assert.True(signer.Resolve(record, sign approver2 (encodeProcessResolution record)))
    Assert.Equal(None, fixture.TryDecide(signer, "op-2", 1L))
    let plan = fixture.ApprovalSequence(signer, "restore-plan", "recovery-1")
    let completion = { Action = "restore-completion"; RecoveryId = "recovery-1"; FenceId = fence; FenceGeneration = 1L; Cites = plan; SubjectHash = resolutionHash record
                       OperationIds = [ "op-1" ]; DetailHashes = []; ExpiresAt = 0L }
    Assert.True(fixture.ApproveEvidence(signer, completion, approver2, "approver-2"))
    let release = { completion with Action = "fence-release"; Cites = fixture.ApprovalSequence(signer, "restore-completion", "recovery-1"); OperationIds = [] }
    Assert.True(fixture.ApproveEvidence(signer, release, approver2, "approver-2"))
    Assert.True((fixture.TryDecide(signer, "op-2", 1L)).IsSome))

// GH-164 unit 12 delta review: a revocation fence opened when no work is outstanding is released through a review
// operation: the operator prepares it, seals it, resolves it under a plan naming the fence, confirms the completion
// and approves the release. Without that restore cycle the fence stays open and new decisions stay refused.
[<Fact>]
let ``a revocation fence with no outstanding work is released through a sealed review operation`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    let signer = fixture.NewSigner(true)
    started fixture signer 1L
    let before = signer.TrustLedger() |> Option.get
    let revocation: KeyRevocation = { RevokedKeyId = "approver"; Reason = "loss"; Sequence = before.Head.Sequence + 1L; PreviousHash = before.Head.Hash; KeyId = "root" }
    Assert.True(signer.RevokeKey(revocation, sign fixture.Recovery (encodeTrustRevocation revocation 0L), 0L))
    let fence = revocationFence revocation.Sequence
    use approver2 = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let ledger = signer.TrustLedger() |> Option.get
    let registration: KeyRegistration = { RegisteredKeyId = "approver-2"; Role = "approver"; PublicKey = publicKeyHex approver2; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = "root" }
    Assert.True(signer.RegisterKey(registration, sign fixture.Recovery (encodeKeyRegistration registration)))
    let review, reviewSignature = fixture.Prepare(prepared, "review-1", "review")
    Assert.True((prepared.Prepare(review, reviewSignature)).IsSome)
    Assert.Equal(None, fixture.TryDecide(signer, "review-1", 1L))
    Assert.True(signer.Seal("review-1"))
    let original, _ = fixture.Resolution(signer, prepared, [ "review-1" ], "review")
    let record = { original with KeyId = "approver-2" }
    Assert.True(fixture.ApproveResolution(signer, record, approver2, "approver-2", recoveryId = "recovery-review", fence = fence))
    Assert.True(signer.Resolve(record, sign approver2 (encodeProcessResolution record)))
    let completion = { Action = "restore-completion"; RecoveryId = "recovery-review"; FenceId = fence; FenceGeneration = 1L; Cites = fixture.ApprovalSequence(signer, "restore-plan", "recovery-review")
                       SubjectHash = resolutionHash record; OperationIds = [ "review-1" ]; DetailHashes = []; ExpiresAt = 0L }
    Assert.True(fixture.ApproveEvidence(signer, completion, approver2, "approver-2"))
    Assert.False(admits (signer.TrustLedger() |> Option.get))
    let release = { completion with Action = "fence-release"; Cites = fixture.ApprovalSequence(signer, "restore-completion", "recovery-review"); OperationIds = [] }
    Assert.True(fixture.ApproveEvidence(signer, release, approver2, "approver-2"))
    Assert.True(admits (signer.TrustLedger() |> Option.get))
    let request, requestSignature = fixture.Prepare(prepared, "op-1")
    prepared.Prepare(request, requestSignature) |> ignore
    Assert.True((fixture.TryDecide(signer, "op-1", 1L)).IsSome))

// GH-164 unit 12 review, section 5: a measurement host key is rotated only with no unresolved work and no restore fence.
// A compromise revocation is never held back.
[<Fact>]
let ``host key rotation needs resolved work and no fence`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    let signer = fixture.NewSigner(true)
    started fixture signer 1L
    use host1 = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    use host2 = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    use host3 = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let register (keyId: string) (key: ECDsa) =
        let ledger = signer.TrustLedger() |> Option.get
        let record: KeyRegistration = { RegisteredKeyId = keyId; Role = "host"; PublicKey = publicKeyHex key; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = "approver" }
        signer.RegisterKey(record, sign fixture.Approver (encodeKeyRegistration record))
    let revoke (keyId: string) (reason: string) =
        let ledger = signer.TrustLedger() |> Option.get
        let record: KeyRevocation = { RevokedKeyId = keyId; Reason = reason; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = "approver" }
        signer.RevokeKey(record, sign fixture.Approver (encodeTrustRevocation record 0L), 0L)
    Assert.True(register "host-1" host1)
    let request, requestSignature = fixture.Prepare(prepared, "op-1")
    prepared.Prepare(request, requestSignature) |> ignore
    Assert.False(register "host-2" host2)
    Assert.False(revoke "host-1" "rotation")
    fixture.Decide(signer, "op-1", 1L) |> ignore
    let record, signature = fixture.Resolution(signer, prepared, [ "op-1" ])
    Assert.True(fixture.ApproveResolution(signer, record))
    Assert.True(signer.Resolve(record, signature))
    Assert.True(register "host-2" host2)
    Assert.True(revoke "host-1" "rotation")
    // A loss revocation of another key opens a revocation fence; the host key waits for its release.
    use other = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let ledger = signer.TrustLedger() |> Option.get
    let service: KeyRegistration = { RegisteredKeyId = "service-2"; Role = "service"; PublicKey = publicKeyHex other; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = "approver" }
    Assert.True(signer.RegisterKey(service, sign fixture.Approver (encodeKeyRegistration service)))
    Assert.True(revoke "service-2" "loss")
    Assert.False(register "host-3" host3)
    Assert.False(revoke "host-2" "rotation")
    Assert.True(revoke "host-2" "compromise"))

// GH-164 unit 12 review, section 5: a fenced decision log is a restore fence, so no host key rotation is accepted.
[<Fact>]
let ``host key rotation waits while the decision log is fenced`` () = withCompletion (fun fixture ->
    let signer = fixture.NewSigner(true)
    started fixture signer 1L
    use host1 = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let ledger = signer.TrustLedger() |> Option.get
    let record: KeyRegistration = { RegisteredKeyId = "host-1"; Role = "host"; PublicKey = publicKeyHex host1; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = "approver" }
    Assert.True(signer.Fence())
    Assert.False(signer.RegisterKey(record, sign fixture.Approver (encodeKeyRegistration record))))

// GH-164 unit 12 review, section 6: an approver key must differ from the service, executor and observer keys even when the
// trust chain registered it, so a resolution signed with the executor key is refused.
[<Fact>]
let ``approver key must differ from the service runner and observer keys`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    let signer = fixture.NewSigner(true)
    started fixture signer 1L
    let request, requestSignature = fixture.Prepare(prepared, "op-1")
    prepared.Prepare(request, requestSignature) |> ignore
    fixture.Decide(signer, "op-1", 1L) |> ignore
    let registration (keyId: string) (key: ECDsa) =
        let ledger = signer.TrustLedger() |> Option.get
        let record: KeyRegistration = { RegisteredKeyId = keyId; Role = "approver"; PublicKey = publicKeyHex key; Sequence = ledger.Head.Sequence + 1L; PreviousHash = ledger.Head.Hash; KeyId = "root" }
        record, sign fixture.Recovery (encodeKeyRegistration record)
    for key in [ fixture.Runner; fixture.Service ] do
        Assert.False(signer.RegisterKey(registration "approver-2" key))
    // The trust chain alone does not know the executor key, so the signer checks again where the key is used.
    let record, signature = registration "approver-2" fixture.Runner
    Assert.True(fixture.NewTrust().Register(signer.ContainsHead, record, signature))
    let original, originalSignature = fixture.Resolution(signer, prepared, [ "op-1" ])
    // A plan approved with the executor key through the trust chain is no basis for a resolution signed by the approver.
    let e = { Action = "restore-plan"; RecoveryId = "recovery-runner"; FenceId = "fence-1"; FenceGeneration = 1L; Cites = 0L
              SubjectHash = resolutionHash original; OperationIds = original.ResolvedOperationIds; DetailHashes = []; ExpiresAt = fixture.Now + 10L * WaitMilliseconds }
    let receipt = signer.ReceivePlan(encodeApprovalEvidence e) |> Option.get
    fixture.Wait(RequiredGap)
    let ledger = signer.TrustLedger() |> Option.get
    let approval: PlanApproval = { Action = receipt.Action; RecoveryId = receipt.RecoveryId; PlanHash = receipt.PlanHash; ReceiptSequence = receipt.Sequence; ReceiptHash = ledger.Heads[receipt.Sequence]; KeyId = "approver-2" }
    Assert.True(fixture.NewTrust().Approve(signer.ContainsHead, approval, sign fixture.Runner (encodePlanApproval approval), signer.Head() |> Option.get))
    Assert.False(signer.Resolve(original, originalSignature))
    let byRunner = { original with KeyId = "approver-2" }
    Assert.False(fixture.ApproveResolution(signer, byRunner, fixture.Runner, "approver-2"))
    Assert.True(fixture.ApproveResolution(signer, byRunner))
    Assert.False(signer.Resolve(byRunner, sign fixture.Runner (encodeProcessResolution byRunner)))
    Assert.Equal(Some [ "op-1" ], signer.Unresolved("process-1")))

// GH-164 unit 12 review: a completion confirmation names a resolution entry that the resolution chain actually holds.
[<Fact>]
let ``completion confirmation needs the written resolution entry`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    let signer = fixture.NewSigner(true)
    started fixture signer 1L
    let request, requestSignature = fixture.Prepare(prepared, "op-1")
    prepared.Prepare(request, requestSignature) |> ignore
    fixture.Decide(signer, "op-1", 1L) |> ignore
    let record, signature = fixture.Resolution(signer, prepared, [ "op-1" ])
    let unwritten = { record with ResolvedOperationIds = [ "op-1"; "op-x" ] }
    Assert.True(fixture.ApproveResolution(signer, unwritten, recoveryId = "recovery-unwritten"))
    Assert.True(fixture.ApproveResolution(signer, record, recoveryId = "recovery-1"))
    Assert.True(signer.Resolve(record, signature))
    let completion (recoveryId: string) (subject: ProcessResolution) =
        encodeApprovalEvidence { Action = "restore-completion"; RecoveryId = recoveryId; FenceId = "fence-1"; FenceGeneration = 1L; Cites = fixture.ApprovalSequence(signer, "restore-plan", recoveryId)
                                 SubjectHash = resolutionHash subject; OperationIds = subject.ResolvedOperationIds; DetailHashes = []; ExpiresAt = 0L }
    Assert.Equal(None, signer.ReceivePlan(completion "recovery-unwritten" unwritten))
    Assert.True((signer.ReceivePlan(completion "recovery-1" record)).IsSome))

// GH-164 unit 12 review, section 6: the plan expiry is checked again when the resolution is applied and on replay.
[<Fact>]
let ``resolution is refused after its plan expires`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    let signer = fixture.NewSigner(true)
    started fixture signer 1L
    let request, requestSignature = fixture.Prepare(prepared, "op-1")
    prepared.Prepare(request, requestSignature) |> ignore
    fixture.Decide(signer, "op-1", 1L) |> ignore
    let record, signature = fixture.Resolution(signer, prepared, [ "op-1" ])
    Assert.True(fixture.ApproveResolution(signer, record, expires = fixture.Now + RequiredGap + 1000L))
    fixture.Wait(1000L)
    Assert.False(signer.Resolve(record, signature))
    Assert.True(fixture.ApproveResolution(signer, record))
    Assert.True(signer.Resolve(record, signature))
    Assert.Equal(Some ([]: string list), fixture.NewSigner(true).Unresolved("process-1")))

// GH-164 unit 12 review: the signer refuses a trust chain or checkpoint store that does not match its own host and observer.
[<Fact>]
let ``signer refuses a trust chain configured for another host or store`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    let build (trust: TrustChain) (store: IChainCheckpointStore) =
        Signer(DirectoryLog(fixture.LogDir), fixture.Initial, fixture.Observer, "observer", fixture.Service, "service", prepared = prepared, trust = trust, chainCheckpoints = store, resolutions = DirectoryLog(fixture.ResolutionDir))
    let registration (signer: Signer) =
        let ledger = signer.TrustLedger()
        let head = match ledger with Some ledger -> ledger.Head | None -> { Sequence = 0L; Hash = String.replicate 64 "a" }
        let record: KeyRegistration = { RegisteredKeyId = "approver"; Role = "approver"; PublicKey = publicKeyHex fixture.Approver; Sequence = head.Sequence + 1L; PreviousHash = head.Hash; KeyId = "root" }
        signer.RegisterKey(record, sign fixture.Recovery (encodeKeyRegistration record))
    let directory (name: string) = let path = Path.Combine(fixture.ResolutionDir, "..", name) |> Path.GetFullPath in Directory.CreateDirectory(path) |> ignore; path
    let store = MemoryChainCheckpoints()
    let otherHost = build (fixture.NewTrust(store, "other-host", directory "trust-other")) store
    Assert.Equal(None, otherHost.TrustLedger())
    Assert.False(registration otherHost)
    let otherStore = build (fixture.NewTrust(store, directory = directory "trust-store")) (MemoryChainCheckpoints())
    Assert.Equal(None, otherStore.TrustLedger())
    Assert.False(registration otherStore)
    let otherObserver = build (TrustChain(DirectoryLog(directory "trust-observer"), "host", "install", fixture.Observer, "observer-x", "root", fixture.Recovery, (fun () -> fixture.Now, fixture.Now), store)) store
    Assert.Equal(None, otherObserver.TrustLedger())
    Assert.False(registration otherObserver)
    let otherInstall = build (TrustChain(DirectoryLog(directory "trust-install"), "host", "other-install", fixture.Observer, "observer", "root", fixture.Recovery, (fun () -> fixture.Now, fixture.Now), store)) store
    Assert.Equal(None, otherInstall.TrustLedger())
    Assert.False(registration otherInstall)
    use otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let otherObserverKey = build (TrustChain(DirectoryLog(directory "trust-observer-key"), "host", "install", otherKey, "observer", "root", fixture.Recovery, (fun () -> fixture.Now, fixture.Now), store)) store
    Assert.Equal(None, otherObserverKey.TrustLedger())
    Assert.False(registration otherObserverKey)
    let matching = build (fixture.NewTrust(store, directory = directory "trust-match")) store
    Assert.True(registration matching))

// GH-164 AC-9: removing the prepared entry of a decided operation makes the decision log unreadable.
[<Fact>]
let ``prepared chain truncation under a decision is detected`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    let signer = fixture.NewSigner(true)
    started fixture signer 1L
    for operation in [ "op-1"; "op-2"; "op-3" ] do
        let record, signature = fixture.Prepare(prepared, operation)
        prepared.Prepare(record, signature) |> ignore
        if operation <> "op-3" then fixture.Decide(signer, operation, 1L) |> ignore
    let entries = Directory.GetDirectories(fixture.PreparedDir) |> Array.sort
    // The undecided tail can be removed unnoticed, but that operation can then no longer be decided.
    Directory.Delete(entries[2], true)
    Assert.True(fixture.NewSigner(true).Head().IsSome)
    Assert.Equal(Some [ "op-1"; "op-2" ], fixture.NewSigner(true).Unresolved("process-1"))
    Assert.Equal(None, fixture.TryDecide(fixture.NewSigner(true), "op-3", 1L))
    Directory.Delete(entries[1], true)
    Assert.Equal(None, fixture.NewSigner(true).Head()))

// A completion log wrapper that can lose responses or alter proofs after the signer has written.
type private CompletionLogMode = Pass | LoseReceipt | LoseCompletion | AlterProof | AlterSubmission

// A log that answers consistently with a submission signature other than the one the service sent.
let private alterSubmission (entry: ReceiptEntry) =
    let changed = Array.copy entry.ServiceSignature
    changed[0] <- changed[0] ^^^ 1uy
    { entry with ServiceSignature = changed }

let private completionLog (binding: Binding) (mode: unit -> CompletionLogMode) =
    let decisions = binding :> IDecisionLog
    let generations = binding :> IGenerationDecisionLog
    let presence = binding :> IDecisionPresenceLog
    let completions = binding :> ICompletionLog
    { new IDecisionLog with
        member _.Append(record, signature) = decisions.Append(record, signature)
        member _.Read(sequence) = decisions.Read(sequence)
      interface IGenerationDecisionLog with
        member _.IsCurrentGeneration(generation) = generations.IsCurrentGeneration(generation)
        member _.HeadForGeneration(generation) = generations.HeadForGeneration(generation)
        member _.ReadForGeneration(sequence, generation) = generations.ReadForGeneration(sequence, generation)
      interface IDecisionPresenceLog with
        member _.DecisionAt(sequence, generation) = presence.DecisionAt(sequence, generation)
      interface ICompletionLog with
        member _.AppendReceipt(bytes, signature, submission) =
            let result = completions.AppendReceipt(bytes, signature, submission)
            match mode () with
            | LoseReceipt -> None
            | AlterProof -> result |> Option.map (fun entry -> { entry with Proof = { entry.Proof with PreviousProofHash = String.replicate 64 "f" } })
            | AlterSubmission -> result |> Option.map alterSubmission
            | _ -> result
        member _.ReadReceipt(sequence) =
            let result = completions.ReadReceipt(sequence)
            if mode () = AlterSubmission then result |> Option.map alterSubmission else result
        member _.AppendCompletion(record, signature) =
            let result = completions.AppendCompletion(record, signature)
            if mode () = LoseCompletion then None else result
        member _.ReadCompletion(sequence) = completions.ReadCompletion(sequence) }

type private ServiceHarness = { Fixture: CompletionFixture; Signer: Signer; Prepared: PreparedLog; Service: DecisionService; Copy: MeasurementHost.FileAnchorCopy.Store; Restart: int64 -> DecisionService; RestartWith: (IDecisionCopy -> IDecisionCopy) -> int64 -> bool }

let private withService (mode: unit -> CompletionLogMode) (save: unit -> bool) (action: ServiceHarness -> unit) = withCompletion (fun fixture ->
    let signer = fixture.NewSigner(true)
    let genesis = signer.Head() |> Option.get
    let binding = Binding(signer)
    let log = completionLog binding mode
    let copyDir = Path.Combine(fixture.PreparedDir, "..", "copy") |> Path.GetFullPath
    let receiptDir = Path.Combine(fixture.PreparedDir, "..", "receipts") |> Path.GetFullPath
    Directory.CreateDirectory(copyDir) |> ignore
    Directory.CreateDirectory(receiptDir) |> ignore
    let publisher dir name (bytes: byte array) = File.WriteAllBytes(Path.Combine(dir, name), bytes); MeasurementHost.FormalAttempt.Durable
    let receipts = MeasurementHost.FileAnchorCopy.ReceiptStore(receiptDir, (fun dir name bytes -> if save () then publisher dir name bytes else MeasurementHost.FormalAttempt.Failed))
    let build (wrap: IDecisionCopy -> IDecisionCopy) generation =
        let copy = MeasurementHost.FileAnchorCopy.Store(copyDir, genesis, publisher)
        let generations = copy :> IGenerationCopy
        let service = DecisionService(GenerationService(binding :> IGenerationLog, generations), generations, wrap (copy :> IDecisionCopy), log, fixture.Initial, fixture.Service, "service", receipts = receipts, observerKey = fixture.Observer, observerKeyId = "observer")
        copy, service, service.Start(generation)
    let create generation =
        let copy, service, started = build id generation
        Assert.True(started)
        copy, service
    let copy, service = create 1L
    action { Fixture = fixture; Signer = signer; Prepared = fixture.NewPrepared(); Service = service; Copy = copy; Restart = (fun generation -> snd (create generation))
             RestartWith = (fun wrap generation -> let _, _, started = build wrap generation in started) })

let private decideThroughService (h: ServiceHarness) operation =
    let record, signature = h.Fixture.Prepare(h.Prepared, operation)
    Assert.True((h.Prepared.Prepare(record, signature)).IsSome)
    let expected = h.Fixture.State
    let next = { expected with Sequence = expected.Sequence + 1L; Hash = String.replicate 64 "b" }
    Assert.Equal(Some MeasurementHost.AnchorContract.Applied, h.Service.Compare({ OperationId = operation; Expected = expected; Next = next }))
    h.Fixture.State <- next
    let _, decisions = (h.Copy :> IDecisionCopy).ReadDecisions() |> Option.get
    decisions |> List.find (fun entry -> entry.Record.OperationId = operation)

let private completionsIn (signer: Signer) =
    let head = signer.Head() |> Option.get
    [ for sequence in 1L .. head.Sequence do match signer.ReadCompletion(sequence) with Some entry -> yield entry.Completion.OperationId | None -> () ]

// GH-164 AC-9: completion follows a durable local receipt, a verified storage proof and a confirmed completion entry.
[<Fact>]
let ``service completes after local receipt storage proof and confirmed completion`` () =
    withService (fun () -> Pass) (fun () -> true) (fun h ->
        let decision = decideThroughService h "op-1"
        let completed = h.Service.Complete(h.Fixture.Receipt decision) |> Option.get
        Assert.Equal("op-1", completed.Completion.OperationId)
        Assert.Equal([ "op-1" ], completionsIn h.Signer)
        Assert.Equal(h.Signer.Head(), (h.Copy :> IGenerationCopy).ReadHead())
        Assert.Equal(None, h.Service.Complete(h.Fixture.Receipt decision))
        let restarted = h.Restart 2L
        let next = { h.Fixture.State with Sequence = h.Fixture.State.Sequence + 1L; Hash = String.replicate 64 "b" }
        let record, signature = h.Fixture.Prepare(h.Prepared, "op-2")
        Assert.True((h.Prepared.Prepare(record, signature)).IsSome)
        Assert.Equal(Some MeasurementHost.AnchorContract.Applied, restarted.Compare({ OperationId = "op-2"; Expected = h.Fixture.State; Next = next }))
        let second = h.Signer.ReadDecision((h.Signer.Head() |> Option.get).Sequence) |> Option.get
        Assert.True((restarted.Complete(h.Fixture.Receipt second)).IsSome)
        let proofs = [ for sequence in 1L .. (h.Signer.Head() |> Option.get).Sequence do match h.Signer.ReadReceipt(sequence) with Some entry -> yield entry.Proof | None -> () ]
        Assert.Equal(2, proofs.Length)
        Assert.Equal(storageProofHash proofs[0], proofs[1].PreviousProofHash)
        Assert.Equal(2L, proofs[1].ServiceGeneration))

// GH-164 AC-9: a failed local receipt save leaves the operation pending without an observer entry.
[<Fact>]
let ``service local receipt failure leaves the operation pending`` () =
    let mutable saving = false
    withService (fun () -> Pass) (fun () -> saving) (fun h ->
        let decision = decideThroughService h "op-1"
        let head = h.Signer.Head()
        Assert.Equal(None, h.Service.Complete(h.Fixture.Receipt decision))
        Assert.Equal(head, h.Signer.Head())
        Assert.Empty(completionsIn h.Signer)
        saving <- true
        Assert.True((h.Service.Complete(h.Fixture.Receipt decision)).IsSome))

// GH-164 AC-9: lost observer responses and invalid proofs never complete, and the service stops issuing results.
[<Theory>]
[<InlineData("lose-receipt")>]
[<InlineData("lose-completion")>]
[<InlineData("alter-proof")>]
[<InlineData("alter-submission")>]
let ``service observer failure does not complete`` (failure: string) =
    let mode = match failure with "lose-receipt" -> LoseReceipt | "lose-completion" -> LoseCompletion | "alter-submission" -> AlterSubmission | _ -> AlterProof
    let mutable current = Pass
    withService (fun () -> current) (fun () -> true) (fun h ->
        let decision = decideThroughService h "op-1"
        current <- mode
        Assert.Equal(None, h.Service.Complete(h.Fixture.Receipt decision))
        if mode <> LoseCompletion then Assert.Empty(completionsIn h.Signer)
        current <- Pass
        Assert.Equal(None, h.Service.Complete(h.Fixture.Receipt decision))
        let record, signature = h.Fixture.Prepare(h.Prepared, "op-2")
        h.Prepared.Prepare(record, signature) |> ignore
        Assert.Equal(None, h.Service.Compare({ OperationId = "op-2"; Expected = h.Fixture.State; Next = { h.Fixture.State with Sequence = h.Fixture.State.Sequence + 1L } })))

// GH-164 AC-9: a receipt that does not name the service's own confirmed decision is refused before any write.
[<Fact>]
let ``service refuses receipts not bound to its decision`` () =
    withService (fun () -> Pass) (fun () -> true) (fun h ->
        let decision = decideThroughService h "op-1"
        let head = h.Signer.Head()
        let bytes, _ = h.Fixture.Receipt decision
        let receipt = (decodeCasReceipt bytes).Value
        for changed in [ { receipt with DecisionHash = String.replicate 64 "f" }; { receipt with DecisionSequence = receipt.DecisionSequence + 1L }; { receipt with Decision = "not-applied" }; { receipt with ServiceGeneration = 2L }; { receipt with OperationId = "other" } ] do
            let changedBytes = encodeCasReceipt changed
            Assert.Equal(None, h.Service.Complete(changedBytes, sign h.Fixture.Runner changedBytes))
        Assert.Equal(head, h.Signer.Head())
        Assert.True((h.Service.Complete(h.Fixture.Receipt decision)).IsSome))

// GH-164 AC-9: a process resolution lives outside the decision log, so the running service keeps deciding and restarts.
[<Fact>]
let ``service keeps running across a process resolution`` () =
    withService (fun () -> Pass) (fun () -> true) (fun h ->
        let decision = decideThroughService h "op-1"
        let head = h.Signer.Head()
        let record, signature = h.Fixture.Resolution(h.Signer, h.Prepared, [ "op-1" ])
        Assert.True(h.Fixture.ApproveResolution(h.Signer, record))
        Assert.True(h.Signer.Resolve(record, signature))
        Assert.Equal(head, h.Signer.Head())
        decideThroughService h "op-2" |> ignore
        // The observer refuses a receipt for the resolved operation; the refusal leaves the log head where the service left it.
        let decided = h.Signer.Head()
        Assert.Equal(None, h.Service.Complete(h.Fixture.Receipt decision))
        Assert.Equal(decided, h.Signer.Head())
        let restarted = h.Restart 2L
        Assert.True(restarted.Read().IsSome))

// GH-164 AC-9: restart compares every receipt and completion entry of the local copy with the observer's entries.
[<Fact>]
let ``service restart refuses a copy whose completion entries differ from the log`` () =
    withService (fun () -> Pass) (fun () -> true) (fun h ->
        let decision = decideThroughService h "op-1"
        Assert.True((h.Service.Complete(h.Fixture.Receipt decision)).IsSome)
        let altered (alterReceipt: bool) (inner: IDecisionCopy) =
            let completions = inner :?> ICompletionCopy
            let flip (bytes: byte array) = let copy = Array.copy bytes in copy[0] <- copy[0] ^^^ 1uy; copy
            { new IDecisionCopy with
                member _.ReadDecisions() = inner.ReadDecisions()
                member _.AppendDecision(entry) = inner.AppendDecision(entry)
              interface ICompletionCopy with
                member _.ReadCompletions() =
                    completions.ReadCompletions() |> Option.map (fun (head, stored, done') ->
                        if alterReceipt then head, stored |> List.map (fun entry -> { entry with ProofSignature = flip entry.ProofSignature }), done'
                        else head, stored, done' |> List.map (fun entry -> { entry with CompletionSignature = flip entry.CompletionSignature }))
                member _.AppendReceipt(entry) = completions.AppendReceipt(entry)
                member _.AppendCompletion(entry) = completions.AppendCompletion(entry) }
        Assert.False(h.RestartWith (altered true) 2L)
        Assert.False(h.RestartWith (altered false) 3L)
        Assert.True(h.RestartWith id 4L))

// GH-164 AC-9: without the completion log, receipt store and observer key the service refuses completion.
[<Fact>]
let ``service completion refuses by default`` () = withCompletion (fun fixture ->
    let signer = fixture.NewSigner()
    let genesis = signer.Head() |> Option.get
    let binding = Binding(signer)
    let copyDir = Path.Combine(fixture.PreparedDir, "..", "copy") |> Path.GetFullPath
    Directory.CreateDirectory(copyDir) |> ignore
    let publisher dir name (bytes: byte array) = File.WriteAllBytes(Path.Combine(dir, name), bytes); MeasurementHost.FormalAttempt.Durable
    let copy = MeasurementHost.FileAnchorCopy.Store(copyDir, genesis, publisher)
    let generations = copy :> IGenerationCopy
    let service = DecisionService(GenerationService(binding :> IGenerationLog, generations), generations, copy :> IDecisionCopy, binding :> IDecisionLog, fixture.Initial, fixture.Service, "service")
    Assert.True(service.Start(1L))
    let prepared = fixture.NewPrepared()
    let record, signature = fixture.Prepare(prepared, "op-1")
    prepared.Prepare(record, signature) |> ignore
    let next = { fixture.Initial with Sequence = 1L; Hash = String.replicate 64 "b" }
    Assert.Equal(Some MeasurementHost.AnchorContract.Applied, service.Compare({ OperationId = "op-1"; Expected = fixture.Initial; Next = next }))
    let decision = signer.ReadDecision((signer.Head() |> Option.get).Sequence) |> Option.get
    Assert.Equal(None, service.Complete(fixture.Receipt decision))
    Assert.Empty(completionsIn signer))
