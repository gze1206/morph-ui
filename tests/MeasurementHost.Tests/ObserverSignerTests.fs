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
    let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
    let logDir = Path.Combine(root, "log")
    let preparedDir = Path.Combine(root, "prepared")
    do Directory.CreateDirectory(logDir) |> ignore
    do Directory.CreateDirectory(preparedDir) |> ignore
    let mutable state = initial
    member _.Observer = observer
    member _.Service = service
    member _.Runner = runner
    member _.Approver = approver
    member _.Initial = initial
    member _.PreparedDir = preparedDir
    member _.NewPrepared() = PreparedLog(DirectoryLog(preparedDir), "host", "install", observer, "observer", runner, "runner")
    member this.NewSigner(?withApprover: bool) =
        if defaultArg withApprover false then Signer(DirectoryLog(logDir), initial, observer, "observer", service, "service", prepared = this.NewPrepared(), restoreKey = approver, restoreKeyId = "approver")
        else Signer(DirectoryLog(logDir), initial, observer, "observer", service, "service", prepared = this.NewPrepared())
    member _.State with get () = state and set value = state <- value
    member _.Encode(value: AnchorState) = Convert.ToBase64String(encodeAnchorState value)
    member this.Prepare(prepared: PreparedLog, operation: string, ?runnerProcess: string, ?requested: AnchorState) =
        let next = defaultArg requested { state with Sequence = state.Sequence + 1L; Hash = String.replicate 64 "b" }
        let record: PreparedRequest = { HostId = "host"; InstallId = "install"; OperationId = operation; RequestHash = casRequestHash "host" "install" operation (this.Encode state) (this.Encode next); RunnerProcess = defaultArg runnerProcess "process-1"; KeyId = "runner" }
        record, sign runner (encodePreparedRequest record)
    member this.Decide(signer: Signer, operation: string, generation: int64) =
        let head = signer.Head() |> Option.get
        let next = { state with Sequence = state.Sequence + 1L; Hash = String.replicate 64 "b" }
        let record: Record = { HostId = "host"; InstallId = "install"; OperationId = operation; KeyId = "service"; Expected = this.Encode state; Requested = this.Encode next; Decision = "applied"; Sequence = head.Sequence + 1L; PreviousHash = head.Hash; ServiceGeneration = generation }
        let logged = signer.Append(record, sign service (encode record)) |> Option.get
        state <- next
        signer.ReadDecision(logged.Sequence) |> Option.get
    member _.Receipt(entry: DecisionEntry, ?runnerProcess: string) =
        let receipt: CasReceipt = { HostId = "host"; OperationId = entry.Record.OperationId; Decision = entry.Record.Decision; DecisionSequence = entry.Head.Sequence; DecisionHash = entry.Head.Hash; ServiceGeneration = entry.Record.ServiceGeneration; RunnerProcess = defaultArg runnerProcess "process-1"; KeyId = "runner" }
        let bytes = encodeCasReceipt receipt
        bytes, sign runner bytes
    member _.Completion(signer: Signer, proof: StorageProof, ?proofHash: string) =
        let head = signer.Head() |> Option.get
        let record: Completion = { HostId = "host"; OperationId = proof.OperationId; ProofHash = defaultArg proofHash (storageProofHash proof); Sequence = head.Sequence + 1L; PreviousHash = head.Hash; ServiceGeneration = proof.ServiceGeneration; KeyId = "service" }
        record, sign service (encodeCompletion record)
    member _.Resolution(signer: Signer, ids: string list, ?runnerProcess: string) =
        let head = signer.Head() |> Option.get
        let record: ProcessResolution = { HostId = "host"; RunnerProcess = defaultArg runnerProcess "process-1"; ResolvedOperationIds = ids; PreparedSequence = 0L; PreparedHash = ""; LogSequence = 0L; LogHash = ""; Sequence = head.Sequence + 1L; PreviousHash = head.Hash; KeyId = "approver" }
        record, sign approver (encodeProcessResolution record)
    interface IDisposable with
        member _.Dispose() = observer.Dispose(); service.Dispose(); runner.Dispose(); approver.Dispose()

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
    let unprepared = fixture.Decide(signer, "unprepared", 1L)
    Assert.Equal(None, signer.AppendReceipt(fixture.Receipt unprepared))
    let record, signature = fixture.Prepare(prepared, "op-1")
    prepared.Prepare(record, signature) |> ignore
    let decision = fixture.Decide(signer, "op-1", 1L)
    let bytes, runnerSignature = fixture.Receipt decision
    Assert.Equal(None, signer.AppendReceipt(fixture.Receipt(decision, runnerProcess = "process-2")))
    Assert.Equal(None, signer.AppendReceipt(bytes, sign fixture.Service bytes))
    let wrongHash = encodeCasReceipt { (decodeCasReceipt bytes).Value with DecisionHash = String.replicate 64 "f" }
    Assert.Equal(None, signer.AppendReceipt(wrongHash, sign fixture.Runner wrongHash))
    let before = signer.Head() |> Option.get
    let entry = signer.AppendReceipt(bytes, runnerSignature) |> Option.get
    let proof = entry.Proof
    Assert.Equal(before, entry.Previous)
    Assert.Equal(before.Sequence + 1L, entry.Head.Sequence)
    Assert.True(verifyStorageProofForKey "observer" fixture.Observer (encodeStorageProof proof) entry.ProofSignature)
    Assert.Equal(receiptEnvelopeHash bytes runnerSignature, proof.ReceiptHash)
    Assert.Equal(decision.Head.Sequence, proof.DecisionSequence)
    Assert.Equal(before.Hash, proof.PreviousHash)
    Assert.Equal(noPreviousProof, proof.PreviousProofHash)
    Assert.Equal(Some entry, signer.ReadReceipt(entry.Head.Sequence))
    Assert.Equal(None, signer.AppendReceipt(bytes, runnerSignature))
    let mismatched, mismatchedSignature = fixture.Prepare(prepared, "op-2", requested = { fixture.State with Sequence = fixture.State.Sequence + 5L; Hash = String.replicate 64 "c" })
    prepared.Prepare(mismatched, mismatchedSignature) |> ignore
    let mismatchedDecision = fixture.Decide(signer, "op-2", 1L)
    Assert.Equal(None, signer.AppendReceipt(fixture.Receipt mismatchedDecision))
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
    let next = signer.AppendReceipt(fixture.Receipt thirdDecision) |> Option.get
    Assert.Equal(storageProofHash proof, next.Proof.PreviousProofHash)
    let restarted = fixture.NewSigner()
    Assert.Equal(signer.Head(), restarted.Head())
    Assert.Equal(Some next, restarted.ReadReceipt(next.Head.Sequence))
    started fixture restarted 2L
    let stale, staleSignature = fixture.Completion(restarted, next.Proof)
    Assert.Equal(None, restarted.AppendCompletion(stale, staleSignature)))

// GH-164 AC-9: one resolution record must name every unresolved operation of one executor process.
[<Fact>]
let ``observer resolution names every unresolved operation of the process`` () = withCompletion (fun fixture ->
    let prepared = fixture.NewPrepared()
    for operation in [ "op-1"; "op-2" ] do
        let record, signature = fixture.Prepare(prepared, operation)
        Assert.True((prepared.Prepare(record, signature)).IsSome)
    let other, otherSignature = fixture.Prepare(prepared, "op-9", runnerProcess = "process-2")
    Assert.True((prepared.Prepare(other, otherSignature)).IsSome)
    let refusing = fixture.NewSigner()
    let record, signature = fixture.Resolution(refusing, [ "op-1"; "op-2" ])
    Assert.False(refusing.Resolve(record, signature))
    let signer = fixture.NewSigner(true)
    Assert.Equal(Some [ "op-1"; "op-2" ], signer.Unresolved("process-1"))
    for ids in [ [ "op-1" ]; [ "op-1"; "op-2"; "op-3" ]; [ "op-1"; "op-9" ] ] do
        let partial, partialSignature = fixture.Resolution(signer, ids)
        Assert.False(signer.Resolve(partial, partialSignature))
    let record, signature = fixture.Resolution(signer, [ "op-1"; "op-2" ])
    Assert.False(signer.Resolve(record, sign fixture.Service (encodeProcessResolution record)))
    Assert.False(signer.Resolve({ record with Sequence = record.Sequence + 1L }, sign fixture.Approver (encodeProcessResolution { record with Sequence = record.Sequence + 1L })))
    Assert.True(signer.Resolve(record, signature))
    Assert.Equal(Some ([]: string list), signer.Unresolved("process-1"))
    Assert.Equal(Some [ "op-9" ], signer.Unresolved("process-2"))
    let again, againSignature = fixture.Resolution(signer, [ "op-1"; "op-2" ])
    Assert.False(signer.Resolve(again, againSignature))
    let restarted = fixture.NewSigner(true)
    Assert.Equal(signer.Head(), restarted.Head())
    Assert.Equal(Some ([]: string list), restarted.Unresolved("process-1")))

// A completion log wrapper that can lose responses or alter proofs after the signer has written.
type private CompletionLogMode = Pass | LoseReceipt | LoseCompletion | AlterProof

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
        member _.AppendReceipt(bytes, signature) =
            let result = completions.AppendReceipt(bytes, signature)
            match mode () with
            | LoseReceipt -> None
            | AlterProof -> result |> Option.map (fun entry -> { entry with Proof = { entry.Proof with PreviousProofHash = String.replicate 64 "f" } })
            | _ -> result
        member _.ReadReceipt(sequence) = completions.ReadReceipt(sequence)
        member _.AppendCompletion(record, signature) =
            let result = completions.AppendCompletion(record, signature)
            if mode () = LoseCompletion then None else result
        member _.ReadCompletion(sequence) = completions.ReadCompletion(sequence) }

type private ServiceHarness = { Fixture: CompletionFixture; Signer: Signer; Prepared: PreparedLog; Service: DecisionService; Copy: MeasurementHost.FileAnchorCopy.Store; Restart: int64 -> DecisionService }

let private withService (mode: unit -> CompletionLogMode) (save: unit -> bool) (action: ServiceHarness -> unit) = withCompletion (fun fixture ->
    let signer = fixture.NewSigner()
    let genesis = signer.Head() |> Option.get
    let binding = Binding(signer)
    let log = completionLog binding mode
    let copyDir = Path.Combine(fixture.PreparedDir, "..", "copy") |> Path.GetFullPath
    let receiptDir = Path.Combine(fixture.PreparedDir, "..", "receipts") |> Path.GetFullPath
    Directory.CreateDirectory(copyDir) |> ignore
    Directory.CreateDirectory(receiptDir) |> ignore
    let publisher dir name (bytes: byte array) = File.WriteAllBytes(Path.Combine(dir, name), bytes); MeasurementHost.FormalAttempt.Durable
    let receipts = MeasurementHost.FileAnchorCopy.ReceiptStore(receiptDir, (fun dir name bytes -> if save () then publisher dir name bytes else MeasurementHost.FormalAttempt.Failed))
    let create generation =
        let copy = MeasurementHost.FileAnchorCopy.Store(copyDir, genesis, publisher)
        let generations = copy :> IGenerationCopy
        let service = DecisionService(GenerationService(binding :> IGenerationLog, generations), generations, copy :> IDecisionCopy, log, fixture.Initial, fixture.Service, "service", receipts = receipts, observerKey = fixture.Observer, observerKeyId = "observer")
        Assert.True(service.Start(generation))
        copy, service
    let copy, service = create 1L
    action { Fixture = fixture; Signer = signer; Prepared = fixture.NewPrepared(); Service = service; Copy = copy; Restart = (fun generation -> snd (create generation)) })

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
let ``service observer failure does not complete`` (failure: string) =
    let mode = match failure with "lose-receipt" -> LoseReceipt | "lose-completion" -> LoseCompletion | _ -> AlterProof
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
