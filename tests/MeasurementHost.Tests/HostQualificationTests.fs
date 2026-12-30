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

// The host settings hash the records and observations of these tests carry, unless a test reads a settings file.
let private settingsHash = hashOf "settings"

let private passedAll =
    hostFlagEvidence |> List.collect snd |> List.sortWith (fun a b -> String.CompareOrdinal(a, b))
    |> List.map (fun name -> { Name = name; Passed = true; Hash = hashOf name; Run = "0f8fad5b-d9cb-469f-a165-70867728950e" })

let private record (evidence: HostEvidenceItem list) : HostEvidence =
    { ScopeVersion = HostScopeVersion; HostId = "host"; InstallId = "install"; OsBuild = "26300.1"; FileSystem = "NTFS"; Volume = "volume-1"
      Device = "device-1"; Runtime = ".NET 11.0.0"; ManagementPath = "path-1"; Acl = hashOf "acl"; ServiceVersion = "service-1"; ObserverVersion = "observer-1"
      HostSettings = settingsHash; SourceCommit = String.replicate 40 "a"; Build = hashOf "build"; Evidence = evidence; Verified = hostFlags evidence; KeyId = "approver" }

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
    /// Writes the next trust chain entry for `approval` as the observer would, after `change` rewrites the entry text.
    member _.WriteApproval(approval: HostQualificationApproval, signature: byte array, change: string -> string) =
        let current = ledger ()
        let body = trustEntryBody "observer" current.Head now now None (Qualified (approval, signature))
        let entry = Text.Encoding.UTF8.GetBytes(change (Text.Encoding.UTF8.GetString body))
        DirectoryLog(root).TryCreate(current.Head.Sequence + 1L, Array.append entry (sign observer entry))
    member _.TryLedger() = chain.Read(contains)
    /// The record bytes of every trust chain entry, as the off-site observer log keeps them.
    member _.EntryRecords() =
        let store = DirectoryLog(root)
        [ let mutable sequence = 1L
          let mutable reading = true
          while reading do
              match store.Read sequence with
              | Found wire ->
                  use doc = System.Text.Json.JsonDocument.Parse(ReadOnlyMemory<byte>(wire[..wire.Length - 65]))
                  yield doc.RootElement.GetProperty("event").GetString(), Convert.FromBase64String(doc.RootElement.GetProperty("record").GetString())
                  sequence <- sequence + 1L
              | _ -> reading <- false ]
    member _.Ledger() = ledger ()
    member _.Sign(r: HostEvidence) = sign approver (encodeHostEvidence r)
    /// The approver's signature over the trust chain approval of a record.
    member _.SignApproval(r: HostEvidence) = sign approver (encodeHostQualificationApproval (hostQualificationApproval r))
    /// Records the approval of a record's hash; `signature` is over the approval bytes.
    member _.Qualify(r: HostEvidence, signature: byte array) = chain.Qualify(contains, hostQualificationApproval r, signature)
    member this.Qualify(r: HostEvidence) = this.Qualify(r, this.SignApproval r)
    member _.QualifyApproval(a: HostQualificationApproval, signature: byte array) = chain.Qualify(contains, a, signature)
    /// Registers a second approver key with the recovery root and returns it.
    member _.AddApprover(keyId: string) =
        let key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        if not (register recovery "root" keyId "approver" key) then failwith "approver registration refused"
        key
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
        // A lock granted by mistake is released first so the assertion, not the cleanup, reports the failure.
        let mutable granted: IDisposable = null
        let error = Record.Exception(fun () -> granted <- acquireFormal source path)
        if not (isNull granted) then granted.Dispose()
        Assert.IsType<NotSupportedException>(error) |> ignore
        // A refusal never leaves the OS lock held.
        let free = try (observedAcquire path).Dispose(); true with :? IOException -> false
        Assert.True(free, "a refusal left the OS lock held")
    finally try File.Delete(path) with _ -> ()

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
        // The trust chain sees only the hash; the local record itself is refused.
        Assert.True(chain.Qualify claimed, name)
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
        // Item 192 decision 1: a record of the scope version before the host settings hash, or of a later one, is refused.
        { full with ScopeVersion = "gh164-host-scope-v1" }; { full with ScopeVersion = "gh164-host-scope-v3" }
        // The host settings hash is 64 lowercase hexadecimal digits.
        { full with HostSettings = "" }; { full with HostSettings = "ab" }; { full with HostSettings = String.replicate 64 "A" }
        { full with HostSettings = String.replicate 63 "a" }; { full with HostSettings = String.replicate 64 "g" }
        // Sorts after every known name, so only the known-name check refuses it.
        { full with Evidence = passedAll @ [ { Name = "zz-unknown"; Passed = true; Hash = hashOf "other"; Run = (List.head passedAll).Run } ] }

        { full with Evidence = passedAll @ [ List.last passedAll ] }
        { full with Evidence = List.rev passedAll }
        { full with Evidence = passedAll |> List.mapi (fun i item -> if i = 0 then { item with Hash = "ab" } else item) }
        { full with OsBuild = "" }; { full with FileSystem = " " }; { full with Volume = "" }; { full with Device = "" }
        { full with Runtime = "" }; { full with ManagementPath = "" }; { full with Acl = "" }; { full with ServiceVersion = "" }
        { full with ObserverVersion = "" }; { full with HostId = "" }; { full with InstallId = "" }; { full with KeyId = "" }
        // The record binds the source commit, the build and the test run of each item; a malformed one is refused.
        { full with SourceCommit = "" }; { full with SourceCommit = String.replicate 39 "a" }; { full with SourceCommit = String.replicate 40 "A" }
        { full with SourceCommit = String.replicate 64 "a" }; { full with Build = "" }; { full with Build = "ab" }; { full with Build = String.replicate 64 "A" }
        { full with Evidence = passedAll |> List.mapi (fun i item -> if i = 0 then { item with Run = "" } else item) }
        { full with Evidence = passedAll |> List.mapi (fun i item -> if i = 0 then { item with Run = "run-1" } else item) }
        { full with Evidence = passedAll |> List.mapi (fun i item -> if i = 0 then { item with Run = item.Run.ToUpperInvariant() } else item) }
        { full with Evidence = passedAll |> List.mapi (fun i item -> if i = 0 then { item with Run = "{" + item.Run + "}" } else item) } ]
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
        { observed with Acl = hashOf "other" }; { observed with ServiceVersion = "service-2" }; { observed with ObserverVersion = "observer-2" }
        // Item 192 decision 1: a host that read other host settings bytes is not the host the record was signed for.
        { observed with HostSettings = hashOf "other" }
        // A record made with another build of the measurement host does not qualify this one.
        { observed with Build = hashOf "other" } ]
    for variant in variants do refused (sourceFor chain full variant)
    refused (Source(chain, encodeHostEvidence full, chain.Sign full, fun () -> None))

// GH-164 unit 15: an unsigned record, a record signed by another key and a record the trust chain did not record are refused.
[<Fact>]
let ``host qualification refuses unsigned and unrecorded records`` () =
    use chain = new Chain()
    use other = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let bytes = encodeHostEvidence full
    Assert.False(chain.Qualify(full, [||]))
    Assert.False(chain.Qualify(full, sign other (encodeHostQualificationApproval (hostQualificationApproval full))))
    Assert.False(chain.Qualify(full, chain.Sign full))
    // Not recorded yet.
    refused (sourceFor chain full (observationOf full))
    Assert.True(chain.Qualify full)
    for signature in [ [||]; sign other bytes; Array.zeroCreate 64 ] do
        refused (Source(chain, bytes, signature, fun () -> Some (observationOf full)))
    // A record of another host or install is not recorded.
    Assert.False(chain.Qualify { full with HostId = "other" })
    Assert.False(chain.Qualify { full with InstallId = "other" })
    // The approval must name the key that signed it.
    Assert.False(chain.Qualify({ full with KeyId = "other" }, chain.SignApproval { full with KeyId = "other" }))
    // An approval of another scope version or a malformed hash is refused.
    for approval in [ { hostQualificationApproval full with ScopeVersion = "gh164-host-scope-v1" }; { hostQualificationApproval full with EvidenceHash = "ab" } ] do
        Assert.False(chain.QualifyApproval(approval, sign chain.Approver (encodeHostQualificationApproval approval)))
    // A refused approval writes nothing; the chain still reads and records a valid approval.
    Assert.True(chain.Qualify full)

// GH-164 unit 15: the approval of a record's hash must come from the key that signed the local record.
[<Fact>]
let ``host qualification refuses an approval by another approver key`` () =
    use chain = new Chain()
    use second = chain.AddApprover "second"
    let approval = { hostQualificationApproval full with KeyId = "second" }
    Assert.True(chain.QualifyApproval(approval, sign second (encodeHostQualificationApproval approval)))
    refused (sourceFor chain full (observationOf full))
    Assert.True(chain.Qualify full)
    acquires (sourceFor chain full (observationOf full))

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

// A source whose second read of each part comes from `second`; the first read is the qualifying one.
type private Rechecked(chain: Chain, r: HostEvidence, second: string) =
    let mutable calls = Map.empty<string, int>
    let call (part: string) =
        let count = (calls.TryFind part |> Option.defaultValue 0) + 1
        calls <- calls.Add(part, count)
        count = 2 && part = second
    member _.Calls(part: string) = calls.TryFind part |> Option.defaultValue 0
    interface IQualificationSource with
        member _.Record() = if call "record" then raise (InvalidOperationException("record read failed")) else encodeHostEvidence r, chain.Sign r
        member _.Trust() =
            if call "trust" then raise (InvalidOperationException("trust read failed"))
            elif second = "revoke" && (calls.TryFind "trust" = Some 2) then
                if not (chain.Revoke("approver", "rotation")) then failwith "revocation refused"
                Some (chain.Ledger())
            else Some (chain.Ledger())
        member _.Observe() = if call "observe" then raise (InvalidOperationException("observation failed")) else Some (observationOf r)

// GH-164 unit 15: a revocation of the approver key between the two checks, and an exception while reading the record, the
// trust chain or the observation during the check made with the lock held, refuse and release the lock (fail closed).
[<Fact>]
let ``host qualification fails closed when the check made with the lock held fails`` () =
    for second in [ "revoke"; "record"; "trust"; "observe" ] do
        use chain = new Chain()
        Assert.True(chain.Qualify full)
        let source = Rechecked(chain, full, second)
        refused source
        Assert.Equal(2, source.Calls(if second = "revoke" then "trust" else second))
    // A revocation after the lock was taken refuses the next acquisition.
    use chain = new Chain()
    Assert.True(chain.Qualify full)
    let path = lockFile ()
    try
        let held = acquireFormal (sourceFor chain full (observationOf full)) path
        Assert.True(chain.Revoke("approver", "compromise"))
        held.Dispose()
    finally File.Delete(path)
    refused (sourceFor chain full (observationOf full))

// GH-164 unit 15: without a configured source the formal lock refuses and creates nothing.
[<Fact>]
let ``formal lock refuses without host evidence`` () =
    let path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))
    Assert.Throws<NotSupportedException>(fun () -> acquireFormal (RefusingQualificationSource()) path |> ignore) |> ignore
    Assert.Throws<NotSupportedException>(fun () -> acquireFormal Unchecked.defaultof<IQualificationSource> path |> ignore) |> ignore
    Assert.False(File.Exists(path))

let private junction (link: string) (target: string) =
    use mklink = Diagnostics.Process.Start(Diagnostics.ProcessStartInfo("cmd.exe", [| "/c"; "mklink"; "/J"; link; target |], UseShellExecute = false, RedirectStandardOutput = true))
    mklink.StandardOutput.ReadToEnd() |> ignore
    mklink.WaitForExit()
    Assert.True(Directory.Exists link, "junction was not created")

let private withDirectory (action: string -> unit) =
    let directory = Path.Combine(Path.GetTempPath(), "morph-host-observe-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(directory) |> ignore
    try action directory finally Directory.Delete(directory, true)

// GH-164 unit 15: the Windows observation reads every host field from the current host and the management directory.
[<Fact>]
let ``windows host observation reads every host field`` () =
    if OperatingSystem.IsWindows() then
        withDirectory (fun directory ->
            let observed = observeWindows directory "service-1" "observer-1" settingsHash
            Assert.True(observed.IsSome)
            let o = observed.Value
            for value in [ o.OsBuild; o.FileSystem; o.Volume; o.Device; o.Runtime; o.ManagementPath; o.Acl ] do Assert.False(String.IsNullOrWhiteSpace value)
            Assert.Equal("service-1", o.ServiceVersion)
            Assert.Equal("observer-1", o.ObserverVersion)
            Assert.Equal(settingsHash, o.HostSettings)
            Assert.Equal(observed, observeWindows directory "service-1" "observer-1" settingsHash)
            Assert.Matches("^[0-9]+\\.[0-9]+$", o.OsBuild)
            Assert.True(isGuardIdentity o.ManagementPath)
            Assert.Matches("^[0-9a-f]{64}$", o.Device)
            Assert.Matches("^[0-9a-f]{64}$", o.Acl)
            // The build is the SHA-256 of the measurement host assembly that observes.
            let assembly = typeof<HostObservation>.Assembly.Location
            let expectedBuild = SHA256.HashData(File.ReadAllBytes assembly) |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()
            Assert.Equal(expectedBuild, o.Build)
            // Another directory on the same volume differs only in its identity and, possibly, its ACL.
            withDirectory (fun other ->
                let second = (observeWindows other "service-1" "observer-1" settingsHash).Value
                Assert.NotEqual<string>(o.ManagementPath, second.ManagementPath)
                Assert.Equal({ o with ManagementPath = second.ManagementPath; Acl = second.Acl }, second))
            for service, observer in [ "", "observer-1"; "service-1", " "; null, "observer-1" ] do
                Assert.Equal(None, observeWindows directory service observer settingsHash)
            // Item 192 decision 1: the settings hash is the SHA-256 of the settings bytes in lowercase hexadecimal.
            for settings in [ null; ""; "ab"; String.replicate 64 "A"; String.replicate 63 "a"; String.replicate 64 "g" ] do
                Assert.Equal(None, observeWindows directory "service-1" "observer-1" settings)
            Assert.Equal(None, observeWindows (Path.Combine(directory, "missing")) "service-1" "observer-1" settingsHash)
            File.WriteAllText(Path.Combine(directory, "file"), "")
            Assert.Equal(None, observeWindows (Path.Combine(directory, "file")) "service-1" "observer-1" settingsHash)
            // Remaining list item 14: a management directory reached through a junction in its parent path is not observed.
            let inner = Path.Combine(directory, "parent", "management")
            Directory.CreateDirectory(inner) |> ignore
            Assert.True((observeWindows inner "service-1" "observer-1" settingsHash).IsSome)
            let link = Path.Combine(directory, "link")
            junction link (Path.Combine(directory, "parent"))
            Assert.Equal(None, observeWindows (Path.Combine(link, "management")) "service-1" "observer-1" settingsHash)
            Directory.Delete(link))
    else Assert.Equal(None, observeWindows (Path.GetTempPath()) "service-1" "observer-1" settingsHash)

let private recordJson (r: HostEvidence) =
    let items = r.Evidence |> List.map (fun i -> sprintf "{\"name\":\"%s\",\"passed\":%s,\"hash\":\"%s\",\"run\":\"%s\"}" i.Name (if i.Passed then "true" else "false") i.Hash i.Run) |> String.concat ","
    sprintf "{\"scopeVersion\":\"%s\",\"hostId\":\"%s\",\"installId\":\"%s\",\"osBuild\":\"%s\",\"fileSystem\":\"%s\",\"volume\":\"%s\",\"device\":\"%s\",\"runtime\":\"%s\",\"managementPath\":\"%s\",\"acl\":\"%s\",\"serviceVersion\":\"%s\",\"observerVersion\":\"%s\",\"hostSettings\":\"%s\",\"sourceCommit\":\"%s\",\"build\":\"%s\",\"evidence\":[%s],\"keyId\":\"%s\"}"
        r.ScopeVersion r.HostId r.InstallId r.OsBuild r.FileSystem r.Volume r.Device r.Runtime r.ManagementPath r.Acl r.ServiceVersion r.ObserverVersion r.HostSettings r.SourceCommit r.Build items r.KeyId

let private runCommand (name: string) (args: string array) =
    let output = new StringWriter()
    let previous = Console.Out
    Console.SetOut(output)
    try MeasurementHost.HostQualificationTool.command name args, output.ToString()
    finally Console.SetOut(previous)

// A TRX file as `dotnet test --logger trx` writes it: the test run id and the result counters.
let private trxText (run: string) (passed: int) (failed: int) =
    sprintf "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<TestRun id=\"%s\" name=\"evidence\" xmlns=\"http://microsoft.com/schemas/VisualStudio/TeamTest/2010\"><ResultSummary outcome=\"%s\"><Counters total=\"%d\" executed=\"%d\" passed=\"%d\" failed=\"%d\" error=\"0\" timeout=\"0\" aborted=\"0\" inconclusive=\"0\" notExecuted=\"0\" /></ResultSummary></TestRun>"
        run (if failed = 0 then "Completed" else "Failed") (passed + failed) (passed + failed) passed failed

let private fileHash (path: string) = File.ReadAllBytes path |> SHA256.HashData |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()

// Writes one TRX file per evidence item into `directory` and returns the items with the hash and run id of their file.
let private withTrx (directory: string) (items: HostEvidenceItem list) =
    items |> List.map (fun item ->
        let run = Guid.NewGuid().ToString("D")
        let path = Path.Combine(directory, item.Name + ".trx")
        File.WriteAllText(path, trxText run (if item.Passed then 2 else 1) (if item.Passed then 0 else 1))
        { item with Hash = fileHash path; Run = run })

// GH-164 unit 15: the signing tool fills the verified flags from the evidence, signs only a test key id and only with its flag.
// Remaining list item 13: it also signs only when every item names a TRX file beside the record by its SHA-256 and test run id.
[<Fact>]
let ``host evidence signing tool signs only test keys and fills the flags`` () =
    use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    withDirectory (fun results ->
        let testRecord = { full with KeyId = "test-approver"; Evidence = withTrx results passedAll }
        let sign (r: HostEvidence) = MeasurementHost.HostQualificationTool.signRecord key "test-approver" (recordJson r) results
        match sign testRecord with
        | Some (bytes, signature, approval, approvalSignature) ->
            Assert.Equal(Some testRecord, decodeHostEvidence bytes)
            Assert.True(verifyHostEvidenceForKey "test-approver" key bytes signature)
            Assert.Equal(Some (hostQualificationApproval testRecord), decodeHostQualificationApproval approval)
            Assert.True(verifySignature key approval approvalSignature)
        | None -> failwith "signing refused"
        let partial = { testRecord with Evidence = testRecord.Evidence |> List.filter (fun i -> i.Name <> "collector-workloads") }
        match sign partial with
        | Some (bytes, _, _, _) -> Assert.Equal<string list>(allFlags |> List.filter ((<>) "collector"), (decodeHostEvidence bytes).Value.Verified)
        | None -> failwith "signing refused"
        Assert.True((MeasurementHost.HostQualificationTool.signRecord key "approver" (recordJson { testRecord with KeyId = "approver" }) results).IsNone)
        Assert.True((MeasurementHost.HostQualificationTool.signRecord key "test-other" (recordJson testRecord) results).IsNone)
        Assert.True((sign { testRecord with ScopeVersion = "gh164-host-scope-v1" }).IsNone)
        Assert.True((sign { testRecord with HostSettings = "ab" }).IsNone)
        Assert.True((MeasurementHost.HostQualificationTool.signRecord key "test-approver" "{}" results).IsNone)
        use rsa = ECDsa.Create(ECCurve.NamedCurves.nistP384)
        Assert.True((MeasurementHost.HostQualificationTool.signRecord rsa "test-approver" (recordJson testRecord) results).IsNone)
        Assert.True((MeasurementHost.HostQualificationTool.signRecord key "test-approver" (recordJson testRecord) (Path.Combine(results, "missing"))).IsNone)
        Assert.True((MeasurementHost.HostQualificationTool.signRecord key "test-approver" (recordJson testRecord) null).IsNone))

// Remaining list item 13: an item whose hash or test run id does not name a TRX file beside the record, or a passed item
// whose TRX file shows a failure or no passed test, is refused; so is a TRX file the reader does not accept.
[<Fact>]
let ``host evidence signing tool checks every item against its TRX file`` () =
    use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    withDirectory (fun results ->
        let items = withTrx results passedAll
        let testRecord = { full with KeyId = "test-approver"; Evidence = items }
        let sign (r: HostEvidence) = MeasurementHost.HostQualificationTool.signRecord key "test-approver" (recordJson r) results
        Assert.True((sign testRecord).IsSome)
        let replace (name: string) (change: HostEvidenceItem -> HostEvidenceItem) =
            { testRecord with Evidence = items |> List.map (fun i -> if i.Name = name then change i else i) }
        // A TRX file of another run that is not beside the record.
        withDirectory (fun other ->
            let foreign = (withTrx other [ { Name = "unit-1-pass"; Passed = true; Hash = ""; Run = "" } ]).Head
            Assert.True((sign (replace "unit-1-pass" (fun _ -> foreign))).IsNone))
        // The hash of a file beside the record with the run id of another file.
        let lockRun = (items |> List.find (fun i -> i.Name = "lock-race-reacquire")).Run
        Assert.True((sign (replace "unit-1-pass" (fun i -> { i with Run = lockRun }))).IsNone)
        Assert.True((sign (replace "unit-1-pass" (fun i -> { i with Run = Guid.NewGuid().ToString("D") }))).IsNone)
        Assert.True((sign (replace "unit-1-pass" (fun i -> { i with Hash = hashOf "other" }))).IsNone)
        // A passed item whose TRX file has a failed test or no passed test. Each case restores the file afterwards.
        let rewritten (name: string) (text: string) (check: HostEvidence -> unit) =
            let path = Path.Combine(results, name + ".trx")
            let original = File.ReadAllBytes path
            try
                File.WriteAllText(path, text)
                check (replace name (fun i -> { i with Hash = fileHash path }))
            finally File.WriteAllBytes(path, original)
            Assert.True((sign testRecord).IsSome)
        let runOf (name: string) = (items |> List.find (fun i -> i.Name = name)).Run
        let refusedBy (r: HostEvidence) = Assert.True((sign r).IsNone)
        rewritten "unit-3-pass" (trxText (runOf "unit-3-pass") 2 1) refusedBy
        rewritten "unit-4-pass" (trxText (runOf "unit-4-pass") 0 0) refusedBy
        for counter in [ "error"; "timeout"; "aborted" ] do
            rewritten "unit-4-pass" ((trxText (runOf "unit-4-pass") 1 0).Replace(counter + "=\"0\"", counter + "=\"1\"")) refusedBy
        // Review of #309: an experiment item must run every test of its TRX file, as the qualification command requires;
        // a unit pass record may leave the opt-in experiments not executed.
        let counted (run: string) (total: int) (passed: int) (notExecuted: int) (inconclusive: int) =
            (trxText run passed 0).Replace(sprintf "total=\"%d\" executed=\"%d\"" passed passed, sprintf "total=\"%d\" executed=\"%d\"" total (total - notExecuted))
                .Replace("notExecuted=\"0\"", sprintf "notExecuted=\"%d\"" notExecuted).Replace("inconclusive=\"0\"", sprintf "inconclusive=\"%d\"" inconclusive)
        rewritten "lock-race-reacquire" (counted (runOf "lock-race-reacquire") 5 1 4 0) refusedBy
        rewritten "lock-race-reacquire" (counted (runOf "lock-race-reacquire") 2 1 0 1) refusedBy
        rewritten "lock-race-reacquire" (counted (runOf "lock-race-reacquire") 2 2 1 0) refusedBy
        rewritten "unit-1-pass" (counted (runOf "unit-1-pass") 3 1 2 0) (fun r -> Assert.True((sign r).IsSome))
        // The same failed file reported as failed is signed; the flag it supports stays false.
        rewritten "unit-5-pass" (trxText (runOf "unit-5-pass") 1 1) (fun r ->
            match sign { r with Evidence = r.Evidence |> List.map (fun i -> if i.Name = "unit-5-pass" then { i with Passed = false } else i) } with
            | Some (bytes, _, _, _) -> Assert.DoesNotContain("collector", (decodeHostEvidence bytes).Value.Verified)
            | None -> failwith "signing refused")
        // A run id in another form, a document type definition, another root element or namespace, a missing counter and
        // malformed XML are refused, also for a file no item names.
        let unit7 = runOf "unit-7-pass"
        let good = trxText unit7 1 0
        for text in [ good.Replace(unit7, unit7.ToUpperInvariant()); good.Replace("<TestRun ", "<!DOCTYPE TestRun [<!ENTITY a \"a\">]><TestRun ")
                      good.Replace("TestRun", "Other"); good.Replace("TeamTest/2010", "TeamTest/2011"); good.Replace(" failed=\"0\"", ""); good.Replace("passed=\"1\"", "passed=\"-1\""); "<TestRun" ] do
            rewritten "unit-7-pass" text refusedBy
        // The reader alone: a run id in another form, and a root outside the TRX namespace over children inside it.
        let read (text: string) = MeasurementHost.HostQualificationTool.readTrx (Text.Encoding.UTF8.GetBytes text)
        Assert.Equal(Some unit7, read good |> Option.map (fun t -> t.Run))
        Assert.Equal(None, read (good.Replace(unit7, unit7.ToUpperInvariant())))
        Assert.Equal(None, read (good.Replace("xmlns=\"http://microsoft.com/schemas/VisualStudio/TeamTest/2010\"", "xmlns=\"urn:other\"")
                                     .Replace("<ResultSummary ", "<ResultSummary xmlns=\"http://microsoft.com/schemas/VisualStudio/TeamTest/2010\" ")))
        let stray = Path.Combine(results, "stray.trx")
        File.WriteAllText(stray, "<TestRun")
        refusedBy testRecord
        File.Delete(stray)
        Assert.True((sign testRecord).IsSome)
        // The same files reached through a directory junction are refused. Creating a junction needs no privilege.
        if OperatingSystem.IsWindows() then
            withDirectory (fun parent ->
                let link = Path.Combine(parent, "link")
                junction link results
                Assert.True((MeasurementHost.HostQualificationTool.signRecord key "test-approver" (recordJson testRecord) link).IsNone)
                Directory.Delete(link)))

// GH-164 unit 15: the signing command signs only with its flag. Remaining list item 13: it checks the record against the
// TRX files in the record's directory.
[<Fact>]
let ``host evidence signing command checks the TRX files beside the record`` () =
    use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    withDirectory (fun root ->
        let keyPath = Path.Combine(root, "key.pem")
        File.WriteAllText(keyPath, key.ExportPkcs8PrivateKeyPem())
        let results = Path.Combine(root, "results")
        Directory.CreateDirectory(results) |> ignore
        let testRecord = { full with KeyId = "test-approver"; Evidence = withTrx results passedAll }
        let recordPath = Path.Combine(results, "host-evidence.json")
        File.WriteAllText(recordPath, recordJson testRecord)
        let previousFlag = Environment.GetEnvironmentVariable("GH164_HOST_EVIDENCE_TEST_SIGNING")
        try
            Environment.SetEnvironmentVariable("GH164_HOST_EVIDENCE_TEST_SIGNING", null)
            Assert.Equal(1, fst (runCommand "host-evidence-sign" [| keyPath; "test-approver"; recordPath |]))
            Environment.SetEnvironmentVariable("GH164_HOST_EVIDENCE_TEST_SIGNING", "1")
            let code, output = runCommand "host-evidence-sign" [| keyPath; "test-approver"; recordPath |]
            Assert.Equal(0, code)
            use doc = System.Text.Json.JsonDocument.Parse(output)
            let bytes = doc.RootElement.GetProperty("record").GetString() |> Convert.FromBase64String
            Assert.True(verifyHostEvidenceForKey "test-approver" key bytes (doc.RootElement.GetProperty("signature").GetString() |> Convert.FromBase64String))
            let approval = doc.RootElement.GetProperty("approval").GetString() |> Convert.FromBase64String
            Assert.Equal(Some (hostQualificationApproval testRecord), decodeHostQualificationApproval approval)
            Assert.True(verifySignature key approval (doc.RootElement.GetProperty("approvalSignature").GetString() |> Convert.FromBase64String))
            Assert.Equal(1, fst (runCommand "host-evidence-sign" [| keyPath; "other"; recordPath |]))
            Assert.Equal(1, fst (runCommand "host-evidence-sign" [| keyPath; "test-approver" |]))
            // The record moved away from its TRX files is refused.
            let moved = Path.Combine(root, "host-evidence.json")
            File.Copy(recordPath, moved)
            Assert.Equal(1, fst (runCommand "host-evidence-sign" [| keyPath; "test-approver"; moved |]))
            File.Delete(Path.Combine(results, "unit-1-pass.trx"))
            Assert.Equal(1, fst (runCommand "host-evidence-sign" [| keyPath; "test-approver"; recordPath |]))
        finally Environment.SetEnvironmentVariable("GH164_HOST_EVIDENCE_TEST_SIGNING", previousFlag))

// Item 192 decision 1: a settings directory with its own protected DACL: SYSTEM, Administrators and the current user,
// inherited by its files. A temporary directory may inherit write grants for other accounts.
let private protectFolder (folder: string) =
    let user = Security.Principal.WindowsIdentity.GetCurrent().User
    let protectedFolder = Security.AccessControl.DirectorySecurity()
    protectedFolder.SetAccessRuleProtection(true, false)
    for sid in [ Security.Principal.SecurityIdentifier("S-1-5-18"); Security.Principal.SecurityIdentifier("S-1-5-32-544"); user ] do
        protectedFolder.AddAccessRule(Security.AccessControl.FileSystemAccessRule(sid, Security.AccessControl.FileSystemRights.FullControl, Security.AccessControl.InheritanceFlags.ContainerInherit ||| Security.AccessControl.InheritanceFlags.ObjectInherit, Security.AccessControl.PropagationFlags.None, Security.AccessControl.AccessControlType.Allow))
    DirectoryInfo(folder).SetAccessControl(protectedFolder)

// Administrators, SYSTEM and the current user, who owns the files a test creates.
let private trustedUser () =
    MeasurementHost.WindowsAclVerification.administratorSids |> Set.add (Security.Principal.WindowsIdentity.GetCurrent().User.Value)

[<System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "GetShortPathNameW", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)>]
extern uint32 private getShortPath(string path, Text.StringBuilder shortPath, uint32 length)

// The 8.3 short form of an existing path; the path itself when the volume makes no short names.
let private shortPath (path: string) =
    let buffer = Text.StringBuilder(32768)
    let length = getShortPath(path, buffer, uint32 buffer.Capacity)
    if length = 0u || length >= uint32 buffer.Capacity then path else buffer.ToString()

// A host settings file text with the given management directory, record file and service version, and `overrides` in
// place of the default values of other keys.
let private settingsTextWith (overrides: (string * string) list) (management: string) (evidence: string) (service: string) =
    let values =
        [ "schema", MeasurementHost.HostSettings.Schema; "managementDirectory", management; "hostEvidence", evidence
          "serviceVersion", service; "observerVersion", "observer-1"; "hostKeyThumbprint", String.replicate 40 "A"
          "serviceAddress", "192.168.10.20"; "servicePort", "8443"; "serviceServerName", "anchor.home.arpa"
          "serviceCaSha256", String.replicate 64 "a"; "serviceKeySha256", String.replicate 64 "b"
          "observerReadUrl", "https://observer.example/gh164/log/"; "observerReadCaSha256", String.replicate 64 "c"
          "sourceRoot", @"C:\gh164-tests\source"; "outputRoot", @"C:\gh164-tests\runs"; "nodePath", @"C:\gh164-tests\node\node.exe"
          "collectorPath", @"C:\gh164-tests\source\collector.mjs"; "browserPath", @"C:\gh164-tests\browser\browser.exe"
          "browserDllPath", @"C:\gh164-tests\host\MeasurementBrowser.dll"; "playwrightPath", @"C:\gh164-tests\playwright\index.mjs" ]
        |> List.map (fun (key, value) -> key, (match List.tryFind (fun (k, _) -> k = key) overrides with Some (_, v) -> v | None -> value))
    System.Text.Json.JsonSerializer.Serialize(dict values)

let private settingsText (management: string) (evidence: string) (service: string) = settingsTextWith [] management evidence service

let private runCommandWith (trusted: Set<string>) (name: string) (args: string array) =
    let output = new StringWriter()
    let previous = Console.Out
    Console.SetOut(output)
    try MeasurementHost.HostQualificationTool.commandWith trusted name args, output.ToString()
    finally Console.SetOut(previous)

// GH-164 unit 15: the observe command prints the observation. Item 192 decision 1: it reads the management directory and
// the versions from the host settings file, read as an administrator-owned setting, and prints the hash of its bytes.
[<Fact>]
let ``host observe command prints the observation of the host settings`` () =
    if OperatingSystem.IsWindows() then
        let trusted = trustedUser ()
        withDirectory (fun directory ->
            withDirectory (fun folder ->
                protectFolder folder
                let settings = Path.Combine(folder, MeasurementHost.HostSettings.FileName)
                let evidence = Path.Combine(folder, "host-evidence.json")
                File.WriteAllText(settings, settingsText directory evidence "service-1")
                let hash = MeasurementHost.HostSettings.hash (File.ReadAllBytes settings)
                let code, output = runCommandWith trusted "host-observe" [| settings |]
                Assert.Equal(0, code)
                use doc = System.Text.Json.JsonDocument.Parse(output)
                let field (name: string) = doc.RootElement.GetProperty(name).GetString()
                let expected = (observeWindows directory "service-1" "observer-1" hash).Value
                Assert.Equal(expected, { OsBuild = field "osBuild"; FileSystem = field "fileSystem"; Volume = field "volume"; Device = field "device"; Runtime = field "runtime"
                                         ManagementPath = field "managementPath"; Acl = field "acl"; ServiceVersion = field "serviceVersion"; ObserverVersion = field "observerVersion"
                                         HostSettings = field "hostSettings"; Build = field "build" })
                Assert.Equal(hash, field "hostSettings")
                // The public command trusts only Administrators and SYSTEM and refuses the same file.
                Assert.Equal(1, fst (runCommand "host-observe" [| settings |]))
                Assert.Equal(1, fst (runCommandWith trusted "host-observe" [| Path.Combine(folder, "missing.json") |]))
                Assert.Equal(1, fst (runCommandWith trusted "host-observe" [| settings; "service-1" |]))
                // Settings naming a missing management directory, malformed settings and settings inside the management
                // directory they name are refused.
                File.WriteAllText(settings, settingsText (Path.Combine(directory, "missing")) evidence "service-1")
                Assert.Equal(1, fst (runCommandWith trusted "host-observe" [| settings |]))
                File.WriteAllText(settings, "{}")
                Assert.Equal(1, fst (runCommandWith trusted "host-observe" [| settings |]))
                File.WriteAllText(settings, settingsText folder (Path.Combine(directory, "host-evidence.json")) "service-1")
                Assert.Equal(1, fst (runCommandWith trusted "host-observe" [| settings |]))
                // Review of #318: the management directory is found by file identity, so its 8.3 short name does not
                // hide that the settings file or the record file is inside it. A record file whose directory is missing
                // is refused too. The short-name cases need a volume that makes short names, as this test host does.
                // In the first two cases only the management directory is written short, so the path text check passes,
                // the directories above each file are held, and only the identity comparison refuses.
                let shortFolder = shortPath folder
                let shortDirectory = shortPath directory
                if shortFolder <> folder && shortDirectory <> directory then
                    File.WriteAllText(settings, settingsText shortFolder (Path.Combine(directory, "host-evidence.json")) "service-1")
                    Assert.Equal(1, fst (runCommandWith trusted "host-observe" [| settings |]))
                    File.WriteAllText(settings, settingsText shortDirectory (Path.Combine(directory, "host-evidence.json")) "service-1")
                    Assert.Equal(1, fst (runCommandWith trusted "host-observe" [| settings |]))
                    // A record path written with a short name is refused even outside the management directory: the
                    // directories above it are held only under their full names.
                    File.WriteAllText(settings, settingsText directory (Path.Combine(shortFolder, "host-evidence.json")) "service-1")
                    Assert.Equal(1, fst (runCommandWith trusted "host-observe" [| settings |]))
                File.WriteAllText(settings, settingsText directory (Path.Combine(folder, "missing", "host-evidence.json")) "service-1")
                Assert.Equal(1, fst (runCommandWith trusted "host-observe" [| settings |]))
                // The same management directory with the settings file outside it is observed.
                File.WriteAllText(settings, settingsText directory evidence "service-1")
                Assert.Equal(0, fst (runCommandWith trusted "host-observe" [| settings |]))))
    // Without an argument the command reads the fixed location, where this test host has no administrator-owned file. The
    // public command is used here because the current user's SID can be read only on Windows.
    if not (File.Exists(MeasurementHost.HostSettings.defaultPath ())) then
        Assert.Equal(1, fst (runCommand "host-observe" [||]))

// GH-164 unit 15: the file source opens the formal lock for a recorded record of the observed management directory only.
// Remaining list item 14, decision 12: the settings and record files and their directory must be owned and writable only by
// Administrators or SYSTEM, and no directory from the drive root to a file may be a reparse point. A file this test creates
// is owned by the current user (by Administrators for an elevated administrator) and the current user may write it, so the
// positive case trusts the current user through the internal constructor; the public constructor trusts only
// Administrators and SYSTEM and refuses the same files. Item 192 decision 1: the record file, the management directory and
// the versions come from the host settings file, and the record qualifies only the settings bytes it carries the hash of.
[<Fact>]
let ``file qualification source opens the lock for the observed directory`` () =
    if OperatingSystem.IsWindows() then
        use chain = new Chain()
        let trusted = trustedUser ()
        withDirectory (fun directory ->
            withDirectory (fun settings ->
                protectFolder settings
                let signed = Path.Combine(settings, "host-evidence.json")
                let settingsPath = Path.Combine(settings, MeasurementHost.HostSettings.FileName)
                let write (text: string) =
                    File.WriteAllText(settingsPath, text)
                    MeasurementHost.HostSettings.hash (File.ReadAllBytes settingsPath)
                let hash = write (settingsText directory signed "service-1")
                let o = (observeWindows directory "service-1" "observer-1" hash).Value
                let r = { full with OsBuild = o.OsBuild; FileSystem = o.FileSystem; Volume = o.Volume; Device = o.Device; Runtime = o.Runtime
                                    ManagementPath = o.ManagementPath; Acl = o.Acl; ServiceVersion = o.ServiceVersion; ObserverVersion = o.ObserverVersion
                                    HostSettings = o.HostSettings; Build = o.Build }
                Assert.True(chain.Qualify r)
                let content = sprintf "{\"record\":\"%s\",\"signature\":\"%s\"}" (Convert.ToBase64String(encodeHostEvidence r)) (Convert.ToBase64String(chain.Sign r))
                File.WriteAllText(signed, content)
                let trust () = Some (chain.Ledger())
                let sourceAt (path: string) = FileQualificationSource(path, trust, trusted) :> IQualificationSource
                let source = sourceAt settingsPath
                let restore () = Assert.Equal(hash, write (settingsText directory signed "service-1"))
                acquires source
                // Another service version, another management directory, or the same values in other bytes refuse the record.
                write (settingsText directory signed "service-2") |> ignore
                refused source
                withDirectory (fun other -> write (settingsText other signed "service-1") |> ignore; refused source)
                write (settingsText directory signed "service-1" + "\n") |> ignore
                refused source
                restore ()
                acquires source
                // Malformed settings, settings naming a missing record file and settings inside the management directory they
                // name are refused.
                write "{}" |> ignore
                refused source
                write (settingsText directory (Path.Combine(settings, "missing.json")) "service-1") |> ignore
                refused source
                restore ()
                // The public constructor trusts only Administrators and SYSTEM.
                refused (FileQualificationSource(settingsPath, trust) :> IQualificationSource)
                // A write right for another account on the record file, on the settings file or on their directory refuses.
                let everyone = Security.Principal.SecurityIdentifier(Security.Principal.WellKnownSidType.WorldSid, null)
                for path in [ signed; settingsPath ] do
                    let fileRule = Security.AccessControl.FileSystemAccessRule(everyone, Security.AccessControl.FileSystemRights.WriteData, Security.AccessControl.AccessControlType.Allow)
                    let info = FileInfo(path)
                    let fileSecurity = info.GetAccessControl()
                    fileSecurity.AddAccessRule(fileRule)
                    info.SetAccessControl(fileSecurity)
                    refused source
                    fileSecurity.RemoveAccessRuleSpecific(fileRule)
                    info.SetAccessControl(fileSecurity)
                    acquires source
                let folderRule = Security.AccessControl.FileSystemAccessRule(everyone, Security.AccessControl.FileSystemRights.CreateFiles, Security.AccessControl.InheritanceFlags.None, Security.AccessControl.PropagationFlags.None, Security.AccessControl.AccessControlType.Allow)
                let folder = DirectoryInfo(settings)
                let folderSecurity = folder.GetAccessControl()
                folderSecurity.AddAccessRule(folderRule)
                folder.SetAccessControl(folderSecurity)
                refused source
                folderSecurity.RemoveAccessRuleSpecific(folderRule)
                folder.SetAccessControl(folderSecurity)
                acquires source
                // The same files reached through a junction in their path are refused.
                withDirectory (fun parent ->
                    let link = Path.Combine(parent, "link")
                    junction link settings
                    refused (sourceAt (Path.Combine(link, MeasurementHost.HostSettings.FileName)))
                    write (settingsText directory (Path.Combine(link, "host-evidence.json")) "service-1") |> ignore
                    refused source
                    restore ()
                    Directory.Delete(link))
                acquires source
                // A relative path and a share path are refused.
                refused (sourceAt MeasurementHost.HostSettings.FileName)
                refused (sourceAt (@"\\localhost\" + settingsPath.Substring(0, 1) + "$" + settingsPath.Substring(2)))
                File.WriteAllText(signed, "{}")
                refused source
                File.Delete(signed)
                refused source
                File.WriteAllText(signed, content)
                acquires source
                File.Delete(settingsPath)
                refused source))

// GH-164 unit 15, decisions 9 and 12: the off-site trust chain keeps only the hash of the host evidence record and
// non-identifying fields; the record with its host fields stays in the local file.
[<Fact>]
let ``trust chain keeps only the host evidence hash`` () =
    use chain = new Chain()
    Assert.True(chain.Qualify full)
    let entries = chain.EntryRecords() |> List.filter (fun (kind, _) -> kind <> "key-registration")
    Assert.Equal(1, entries.Length)
    let _, bytes = entries.Head
    let text = Text.Encoding.UTF8.GetString bytes
    Assert.Equal(None, decodeHostEvidence bytes)
    Assert.Contains(hostEvidenceHash full, text)
    for value in [ full.OsBuild; full.FileSystem; full.Volume; full.Device; full.Runtime; full.ManagementPath; full.Acl ] do
        Assert.DoesNotContain(value, text)

// Remaining list item 13: a trust chain with a `host-evidence` entry of the unit 15 draft (the whole record and its
// signature in the off-site log) is refused as a whole on replay; it is never read past or taken as an approval.
[<Fact>]
let ``trust chain replay refuses an entry of the earlier host evidence format`` () =
    // The same entry in the current format, written the same way, is read.
    use current = new Chain()
    let approval = hostQualificationApproval full
    Assert.True(current.WriteApproval(approval, current.SignApproval full, id))
    Assert.True((current.TryLedger()).Value.Qualifications.ContainsKey(hostEvidenceHash full))
    use earlier = new Chain()
    let record = Convert.ToBase64String(encodeHostEvidence full)
    let approvalSignature = earlier.SignApproval full
    let older (text: string) =
        text.Replace("\"event\":\"host-qualification\"", "\"event\":\"host-evidence\"")
            .Replace(Convert.ToBase64String(encodeHostQualificationApproval approval), record)
            .Replace(Convert.ToBase64String approvalSignature, Convert.ToBase64String(earlier.Sign full))
    let changed = older (Text.Encoding.UTF8.GetString(trustEntryBody "observer" (earlier.Ledger()).Head 0L 0L None (Qualified (approval, approvalSignature))))
    Assert.Contains("\"event\":\"host-evidence\"", changed)
    Assert.Contains(record, changed)
    Assert.True(earlier.WriteApproval(approval, approvalSignature, older))
    Assert.Equal(None, earlier.TryLedger())

// Review of #309: only the constructor that trusts Administrators and SYSTEM is public; the one that adds trusted owners
// stays internal to the measurement host and its tests.
[<Fact>]
let ``file qualification source exposes only the administrator constructor`` () =
    let constructors = typeof<FileQualificationSource>.GetConstructors()
    Assert.Equal(1, constructors.Length)
    Assert.Equal<Type list>([ typeof<string>; typeof<unit -> Ledger option> ],
                            constructors[0].GetParameters() |> Array.map (fun p -> p.ParameterType) |> List.ofArray)

// Review of #323: the output root, which the runner account writes, may not hold the host settings file it is read from.
[<Fact>]
let ``host settings read refuses an output root that holds the settings file`` () =
    if OperatingSystem.IsWindows() then
        let trusted = trustedUser ()
        withDirectory (fun directory ->
            withDirectory (fun folder ->
                withDirectory (fun records ->
                    protectFolder folder
                    let settings = Path.Combine(folder, MeasurementHost.HostSettings.FileName)
                    let evidence = Path.Combine(records, "host-evidence.json")
                    let read output =
                        File.WriteAllText(settings, settingsTextWith [ "outputRoot", output ] directory evidence "service-1")
                        (MeasurementHost.FormalLock.readHostSettings trusted settings).IsSome
                    Assert.True(read (Path.Combine(folder, "runs")))
                    Assert.False(read folder)
                    Assert.False(read (folder.ToUpperInvariant()))
                    Assert.False(read (Path.GetDirectoryName folder)))))

// Review of #323: the local paths of a formal run are apart by file identity. The output root, the source checkout and the
// management directory are distinct directories, none holds another, the settings and record files are not in the output
// root, and no executable or library is in the output root or the management directory, so an 8.3 short name or another
// case does not hide an overlap the path text check misses. Every directory must exist.
[<Fact>]
let ``formal paths are apart by file identity`` () =
    if OperatingSystem.IsWindows() then
        withDirectory (fun root ->
            let directory name = Directory.CreateDirectory(Path.Combine(root, name)).FullName
            let management, output, source, tools, records = directory "management-directory", directory "output-directory", directory "source-directory", directory "tools-directory", directory "settings-directory"
            let settingsPath = Path.Combine(records, MeasurementHost.HostSettings.FileName)
            let overrides =
                [ "sourceRoot", source; "outputRoot", output; "nodePath", Path.Combine(tools, "node.exe"); "collectorPath", Path.Combine(source, "collector.mjs")
                  "browserPath", Path.Combine(tools, "browser.exe"); "browserDllPath", Path.Combine(tools, "MeasurementBrowser.dll"); "playwrightPath", Path.Combine(tools, "index.mjs") ]
            let settings = (MeasurementHost.HostSettings.parse (Text.Encoding.UTF8.GetBytes(settingsTextWith overrides management (Path.Combine(records, "host-evidence.json")) "service-1"))).Value
            let apart path (s: MeasurementHost.HostSettings.Settings) = MeasurementHost.FormalLock.formalPathsApart path s
            let local (change: MeasurementHost.HostSettings.LocalPaths -> MeasurementHost.HostSettings.LocalPaths) = { settings with Local = change settings.Local }
            Assert.True(apart settingsPath settings)
            // Names that differ only in case are the same directories.
            Assert.True(apart settingsPath { settings with ManagementDirectory = management.ToUpperInvariant() })
            let inManagement = directory @"management-directory\runs"
            let inOutput = directory @"output-directory\sub"
            let inSource = directory @"source-directory\sub"
            let cases =
                [ "output in management", settingsPath, local (fun l -> { l with OutputRoot = inManagement })
                  "management in output", settingsPath, { settings with ManagementDirectory = inOutput }
                  "output is source", settingsPath, local (fun l -> { l with OutputRoot = source; Collector = Path.Combine(tools, "collector.mjs") })
                  "output is management", settingsPath, local (fun l -> { l with OutputRoot = management })
                  "source is management", settingsPath, local (fun l -> { l with SourceRoot = management })
                  "output in source", settingsPath, local (fun l -> { l with OutputRoot = inSource })
                  "source in management", settingsPath, local (fun l -> { l with SourceRoot = inManagement })
                  "management in source", settingsPath, { settings with ManagementDirectory = inSource }
                  "source in output", settingsPath, local (fun l -> { l with SourceRoot = inOutput })
                  "settings in output", Path.Combine(output, MeasurementHost.HostSettings.FileName), settings
                  "record in output", settingsPath, { settings with HostEvidence = Path.Combine(output, "host-evidence.json") }
                  "node in output", settingsPath, local (fun l -> { l with Node = Path.Combine(inOutput, "node.exe") })
                  "browser in management", settingsPath, local (fun l -> { l with Browser = Path.Combine(management, "browser.exe") })
                  "missing output", settingsPath, local (fun l -> { l with OutputRoot = Path.Combine(root, "missing") })
                  "missing tools", settingsPath, local (fun l -> { l with Playwright = Path.Combine(root, "missing", "index.mjs") }) ]
            for name, path, s in cases do
                Assert.Equal((name, false), (name, apart path s))
            // 8.3 short names: the path text check misses the overlap, and the directories above a path are held only under
            // their full names, so a path written with a short name is refused. The cases need a volume that makes short
            // names, as this test host does.
            let shortManagement = shortPath management
            let shortOutput = shortPath output
            if shortManagement <> management && shortOutput <> output then
                let shortCases =
                    [ "output in short management", local (fun l -> { l with OutputRoot = Path.Combine(shortManagement, "runs") })
                      "node in short output", local (fun l -> { l with Node = Path.Combine(shortOutput, "node.exe") })
                      "dll in short management", local (fun l -> { l with BrowserDll = Path.Combine(shortManagement, "MeasurementBrowser.dll") })
                      "short output is source", local (fun l -> { l with SourceRoot = shortOutput }) ]
                for name, s in shortCases do
                    Assert.Equal((name, false), (name, apart settingsPath s))
            // Follow-up review of #323: a drive letter made with subst for a directory below the output root or the
            // management directory is refused, as is any path through such an alias: the directory a path names must be
            // named so after every alias is resolved. The cases need a free drive letter and the subst command. Each case
            // tries every free letter in turn, since another process can take a letter between the check and subst; a
            // case with no letter left is reported as skipped on the error stream (2nd review of #323), and an alias that
            // cannot be removed fails the case.
            let subst (args: string) =
                use p = Diagnostics.Process.Start(Diagnostics.ProcessStartInfo("subst.exe", args, UseShellExecute = false, CreateNoWindow = true))
                p.WaitForExit()
                p.ExitCode = 0
            let alias target (check: string -> MeasurementHost.HostSettings.Settings) name =
                let made =
                    List.rev [ 'M' .. 'Z' ]
                    |> List.map (fun letter -> string letter + ":")
                    |> List.tryFind (fun drive -> not (Directory.Exists(drive + @"\")) && subst (drive + " \"" + target + "\""))
                match made with
                | Some drive ->
                    let removed = ref false
                    try Assert.Equal((name, false), (name, apart settingsPath (check (drive + @"\"))))
                    finally
                        removed.Value <- subst (drive + " /D")
                        if not removed.Value then eprintfn "HostQualificationTests: subst alias %s for %s was not removed" drive name
                    Assert.True(removed.Value, name + ": subst /D failed")
                | None -> eprintfn "HostQualificationTests: SKIPPED alias case %s (no free drive letter or subst failed)" name
            let deep = directory @"output-directory\sub\deep"
            alias deep (fun root -> local (fun l -> { l with Node = root + "node.exe" })) "node through an alias below the output root"
            directory @"management-directory\sub\runs" |> ignore
            alias (Path.Combine(management, "sub")) (fun root -> local (fun l -> { l with OutputRoot = root + "runs" })) "output root through an alias below the management directory"
            alias tools (fun root -> local (fun l -> { l with Node = root + "node.exe" })) "node through an alias of an apart directory"
            // Off Windows or on any failure the check refuses.
            Assert.False(apart null settings))
