module MeasurementHost.HostQualificationTests

open System
open System.IO
open System.Security.Cryptography
open Xunit
open MeasurementHost.AnchorRecord
open MeasurementHost.AnchorService
open MeasurementHost.ObserverDirectory
open MeasurementHost.KeyTrust
open MeasurementHost.HostQualification
open MeasurementHost.FormalLock

// Unit 15 tests: a trust chain in a temporary directory with P-256 test keys generated per run, an in-memory checkpoint
// store and an injected clock. No real key, account or deployed service is used.
type private Checkpoints() =
    let mutable saved: Map<string, SignedChainCheckpoint> = Map.empty
    interface IChainCheckpointStore with
        member _.Read(chain) = match saved.TryFind chain with Some value -> CheckpointSaved value | None -> CheckpointAbsent
        member _.Advance(chain, expected, next) =
            if saved.TryFind chain <> expected then false else saved <- saved.Add(chain, next); true

let private hashOf (text: string) = SHA256.HashData(Text.Encoding.UTF8.GetBytes text) |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()

let private passedAll =
    hostFlagEvidence |> List.collect snd |> List.sortWith (fun a b -> String.CompareOrdinal(a, b))
    |> List.map (fun name -> { Name = name; Passed = true; Hash = hashOf name })

let private record (evidence: HostEvidenceItem list) : HostEvidence =
    { ScopeVersion = HostScopeVersion; HostId = "host"; InstallId = "install"; OsBuild = "26300.1"; FileSystem = "NTFS"; Volume = "volume-1"
      Device = "device-1"; Runtime = ".NET 11.0.0"; ManagementPath = "path-1"; Acl = hashOf "acl"; ServiceVersion = "service-1"; ObserverVersion = "observer-1"
      Evidence = evidence; Verified = hostFlags evidence; KeyId = "approver" }

let private full = { record passedAll with Verified = allFlags }

type private Chain() =
    let root = Path.Combine(Path.GetTempPath(), "morph-host-qualification-" + Guid.NewGuid().ToString("N"))
    do Directory.CreateDirectory(root) |> ignore
    let recovery = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let approver = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let service = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let mutable now = 1_800_000_000_000L
    let log: LogHead = { Sequence = 3L; Hash = String.replicate 64 "c" }
    let contains (head: LogHead) = head = log
    let chain = TrustChain(DirectoryLog(root), "host", "install", observer, "observer", "root", recovery, (fun () -> now, now), Checkpoints())
    let ledger () = chain.Read(contains) |> Option.get
    let register (key: ECDsa) (keyId: string) (registered: string) (role: string) (publicKey: ECDsa) =
        let current = ledger ()
        let r: KeyRegistration = { RegisteredKeyId = registered; Role = role; PublicKey = publicKeyHex publicKey; Sequence = current.Head.Sequence + 1L; PreviousHash = current.Head.Hash; KeyId = keyId }
        chain.Register(contains, r, sign key (encodeKeyRegistration r))
    do if not (register recovery "root" "approver" "approver" approver) then failwith "approver registration refused"
    member _.Approver = approver
    member _.Ledger() = ledger ()
    member _.Sign(r: HostEvidence) = sign approver (encodeHostEvidence r)
    member _.Qualify(r: HostEvidence, signature: byte array) = chain.Qualify(contains, r, signature)
    member this.Qualify(r: HostEvidence) = this.Qualify(r, this.Sign r)
    member _.RegisterService() = register approver "approver" "service" "service" service
    member _.Revoke(keyId: string, reason: string) =
        let current = ledger ()
        let r: KeyRevocation = { RevokedKeyId = keyId; Reason = reason; Sequence = current.Head.Sequence + 1L; PreviousHash = current.Head.Hash; KeyId = "root" }
        let through = current.Head.Sequence
        chain.Revoke(contains, r, sign recovery (encodeTrustRevocation r through), through)
    interface IDisposable with
        member _.Dispose() =
            for key in [ recovery; observer; approver; service ] do key.Dispose()
            try Directory.Delete(root, true) with _ -> ()

type private Source(chain: Chain, bytes: byte array, signature: byte array, observe: unit -> HostObservation option) =
    interface IQualificationSource with
        member _.Record() = bytes, signature
        member _.Trust() = Some (chain.Ledger())
        member _.Observe() = observe ()

let private sourceFor (chain: Chain) (r: HostEvidence) (observed: HostObservation) =
    Source(chain, encodeHostEvidence r, chain.Sign r, fun () -> Some observed) :> IQualificationSource

let private lockFile () = Path.GetTempFileName()

let private refused (source: IQualificationSource) =
    let path = lockFile ()
    try
        Assert.Throws<NotSupportedException>(fun () -> acquireFormal source path |> ignore) |> ignore
        // A refusal never leaves the OS lock held.
        use again = observedAcquire path
        ()
    finally File.Delete(path)

let private acquires (source: IQualificationSource) =
    let path = lockFile ()
    try
        let held = acquireFormal source path
        Assert.Throws<IOException>(fun () -> observedAcquire path |> ignore) |> ignore
        held.Dispose()
        use again = observedAcquire path
        ()
    finally File.Delete(path)

// GH-164 unit 15: a recorded record with all required evidence opens the real OS lock and holds it until disposed.
[<Fact>]
let ``host qualification opens the formal lock for a recorded complete record`` () =
    use chain = new Chain()
    Assert.Equal<string list>(allFlags, hostFlags passedAll)
    Assert.Equal(Some full, decodeHostEvidence (encodeHostEvidence full))
    Assert.True(chain.Qualify full)
    acquires (sourceFor chain full (observationOf full))

// GH-164 unit 15: every required evidence, including every prerequisite unit pass record, removed or failed makes its flag
// false; the record then claims fewer flags and the formal lock refuses it.
[<Fact>]
let ``host qualification refuses each missing or failed required evidence`` () =
    use chain = new Chain()
    for flag, required in hostFlagEvidence do
        for name in required do
            for evidence in [ passedAll |> List.filter (fun i -> i.Name <> name)
                              passedAll |> List.map (fun i -> if i.Name = name then { i with Passed = false } else i) ] do
                let flags = hostFlags evidence
                Assert.DoesNotContain(flag, flags)
                Assert.Equal(allFlags.Length - 1, flags.Length)
                let r = record evidence
                Assert.True(chain.Qualify r, name)
                refused (sourceFor chain r (observationOf r))

// GH-164 unit 15: a flag claimed without its evidence, including a missing prerequisite unit pass record, is refused.
[<Fact>]
let ``host qualification refuses a claimed flag without its evidence`` () =
    use chain = new Chain()
    let units = [ "unit-1-pass"; "unit-3-pass"; "unit-4-pass"; "unit-5-pass"; "unit-7-pass"; "unit-8-pass"; "unit-9-pass"; "unit-10-pass"; "unit-11-pass" ]
    for name in (hostFlagEvidence |> List.collect snd) do
        let claimed = { full with Evidence = passedAll |> List.filter (fun i -> i.Name <> name) }
        Assert.Equal(None, decodeHostEvidence (encodeHostEvidence claimed))
        Assert.False(chain.Qualify claimed, name)
        refused (sourceFor chain claimed (observationOf claimed))
    for unit in units do Assert.Contains(unit, hostFlagEvidence |> List.collect snd)
    // A claimed flag list that is not in flag order, repeats a flag or names an unknown flag is refused too.
    for verified in [ List.rev allFlags; allFlags @ [ "lock" ]; allFlags @ [ "other" ] ] do
        Assert.Equal(None, decodeHostEvidence (encodeHostEvidence { full with Verified = verified }))

// GH-164 unit 15: a record of another scope version, with an unknown, repeated or unordered evidence name, a malformed
// hash or a missing host field is refused.
[<Fact>]
let ``host evidence decoding refuses malformed records`` () =
    let variants = [
        { full with ScopeVersion = "gh164-host-scope-v2" }
        { full with Evidence = passedAll @ [ { Name = "other"; Passed = true; Hash = hashOf "other" } ] }
        { full with Evidence = passedAll @ [ List.last passedAll ] }
        { full with Evidence = List.rev passedAll }
        { full with Evidence = passedAll |> List.mapi (fun i item -> if i = 0 then { item with Hash = "ab" } else item) }
        { full with OsBuild = "" }; { full with FileSystem = " " }; { full with Volume = "" }; { full with Device = "" }
        { full with Runtime = "" }; { full with ManagementPath = "" }; { full with Acl = "" }; { full with ServiceVersion = "" }
        { full with ObserverVersion = "" }; { full with HostId = "" }; { full with InstallId = "" }; { full with KeyId = "" } ]
    for variant in variants do Assert.Equal(None, decodeHostEvidence (encodeHostEvidence variant))
    // A malformed hash refuses the record even on a failed item, and never counts as passed evidence.
    let badFailed = passedAll |> List.mapi (fun i item -> if i = 0 then { item with Passed = false; Hash = "ab" } else item)
    Assert.Equal(None, decodeHostEvidence (encodeHostEvidence (record badFailed)))
    let badPassed = passedAll |> List.mapi (fun i item -> if i = 0 then { item with Hash = "ab" } else item)
    Assert.Equal(allFlags.Length - 1, (hostFlags badPassed).Length)

// GH-164 unit 15: a record whose host fields differ from the current host in one field, such as the OS build or the
// volume, is refused.
[<Fact>]
let ``host qualification refuses a changed host field`` () =
    use chain = new Chain()
    Assert.True(chain.Qualify full)
    let observed = observationOf full
    let variants = [
        { observed with OsBuild = "26300.2" }; { observed with FileSystem = "ReFS" }; { observed with Volume = "volume-2" }
        { observed with Device = "device-2" }; { observed with Runtime = ".NET 11.0.1" }; { observed with ManagementPath = "path-2" }
        { observed with Acl = hashOf "other" }; { observed with ServiceVersion = "service-2" }; { observed with ObserverVersion = "observer-2" } ]
    for variant in variants do refused (sourceFor chain full variant)
    refused (Source(chain, encodeHostEvidence full, chain.Sign full, fun () -> None))

// GH-164 unit 15: an unsigned record, a record signed by another key and a record the trust chain did not record are refused.
[<Fact>]
let ``host qualification refuses unsigned and unrecorded records`` () =
    use chain = new Chain()
    use other = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let bytes = encodeHostEvidence full
    Assert.False(chain.Qualify(full, [||]))
    Assert.False(chain.Qualify(full, sign other bytes))
    // Not recorded yet.
    refused (sourceFor chain full (observationOf full))
    Assert.True(chain.Qualify full)
    for signature in [ [||]; sign other bytes; Array.zeroCreate 64 ] do
        refused (Source(chain, bytes, signature, fun () -> Some (observationOf full)))
    // A record of another host or install is not recorded.
    Assert.False(chain.Qualify { full with HostId = "other" })
    Assert.False(chain.Qualify { full with InstallId = "other" })
    // The record must name the key that signed it.
    Assert.False(chain.Qualify({ full with KeyId = "other" }, chain.Sign { full with KeyId = "other" }))

// GH-164 unit 15: a record signed by a revoked approver key is refused even though it was recorded before the revocation.
[<Fact>]
let ``host qualification refuses a revoked approver key`` () =
    use chain = new Chain()
    Assert.True(chain.Qualify full)
    acquires (sourceFor chain full (observationOf full))
    Assert.True(chain.Revoke("approver", "rotation"))
    refused (sourceFor chain full (observationOf full))
    Assert.False(chain.Qualify { full with Volume = "volume-2" })

// GH-164 unit 15: an open revocation fence refuses the formal lock.
[<Fact>]
let ``host qualification refuses while a revocation fence is open`` () =
    use chain = new Chain()
    Assert.True(chain.Qualify full)
    Assert.True(chain.RegisterService())
    Assert.True(chain.Revoke("service", "loss"))
    refused (sourceFor chain full (observationOf full))
    // The trust chain records no host evidence while the fence is open.
    Assert.False(chain.Qualify { full with Volume = "volume-2" })

// GH-164 unit 15: the host is judged again while the OS lock is held; a change releases the handle.
[<Fact>]
let ``host qualification is checked again while the lock is held`` () =
    use chain = new Chain()
    Assert.True(chain.Qualify full)
    let mutable calls = 0
    let observe () =
        calls <- calls + 1
        Some (if calls = 1 then observationOf full else { observationOf full with Volume = "changed" })
    refused (Source(chain, encodeHostEvidence full, chain.Sign full, observe))
    Assert.Equal(2, calls)

// GH-164 unit 15: without a configured source the formal lock refuses and creates nothing.
[<Fact>]
let ``formal lock refuses without host evidence`` () =
    let path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))
    Assert.Throws<NotSupportedException>(fun () -> acquireFormal (RefusingQualificationSource()) path |> ignore) |> ignore
    Assert.Throws<NotSupportedException>(fun () -> acquireFormal Unchecked.defaultof<IQualificationSource> path |> ignore) |> ignore
    Assert.False(File.Exists(path))
