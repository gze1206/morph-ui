module MeasurementHost.OperatorAbortTests

open System
open System.Text
open Xunit
open MeasurementHost.AnchorProtocol
open MeasurementHost.AnchorTests
open FormalRunner
open MeasurementHost.OperatorAbort

let private digest (bytes: byte array) = Security.Cryptography.SHA256.HashData(bytes) |> Convert.ToHexString |> fun x -> x.ToLowerInvariant()
let abortEvidence = Encoding.UTF8.GetBytes("operator-abort-evidence")
let private unsigned = {
    Schema = schema; Reason = reason; PlanId = String.replicate 64 "a"; RunId = "formal-run"; HostId = "host"; InstallId = "install"
    OperatorId = "fixture-operator"; ApproverId = "fixture-approver"; ApprovalReference = "approval-1"; EvidenceSha256 = digest abortEvidence
    RequestedUtc = recoveryNow; ApprovalExpiryUtc = recoveryNow.AddMinutes 5.; Signature = "" }
let abortRecord = sign unsigned
let private bytesOf record = match serialize record with Ok bytes -> bytes | Error e -> failwithf "serialize failed: %A" e
let private text record = Encoding.UTF8.GetString(bytesOf record)
let private utf8 (s: string) = Encoding.UTF8.GetBytes(s)
let private assertBytes (expected: byte array, actual: byte array) = Assert.True((expected = actual))
let internal fixtureWith (trust: unit -> MeasurementHost.KeyTrust.Ledger option) =
    let anchor = TestDouble.Restore({ TestDouble(0).Snapshot() with Baselines = Some recoveryBaseline }, trust = trust)
    let recovery = MeasurementHost.Recovery.Fixture(anchor, [genesis; active], evidence)
    anchor, recovery, Fixture(anchor, recovery)
let internal fixture () = fixtureWith (fun () -> None)

// GH-164 AC-9: the operator abort record is a separately versioned v2 schema with exact canonical bytes.
[<Fact>]
let ``operator abort record round-trips the v2 schema bytes`` () =
    let bytes = bytesOf abortRecord
    use document = Text.Json.JsonDocument.Parse(bytes.AsMemory())
    let names = document.RootElement.EnumerateObject() |> Seq.map _.Name |> Seq.toList
    Assert.Equal<string list>(["schema"; "reason"; "planId"; "runId"; "hostId"; "installId"; "operatorId"; "approverId"; "approvalReference"; "evidenceSha256"; "requestedUtc"; "approvalExpiryUtc"; "signature"], names)
    Assert.Equal("gh164-formal-stop-v2", document.RootElement.GetProperty("schema").GetString())
    Assert.Equal("operator-abort", document.RootElement.GetProperty("reason").GetString())
    Assert.Equal(10uy, bytes[bytes.Length - 1])
    Assert.Equal(Ok abortRecord, read bytes abortEvidence)
    Assert.Equal(Ok abortRecord, parse bytes)
    Assert.Equal(Error InvalidInput, serialize unsigned)
    Assert.Equal(Error InvalidInput, serialize { abortRecord with RequestedUtc = recoveryNow.AddTicks 1L })

// GH-164 AC-9: unknown versions, missing approval references, bad evidence hashes and extra fields are refused.
[<Fact>]
let ``operator abort parser refuses unknown version, missing approval, bad hash and extra fields`` () =
    let canonical = text abortRecord
    let hash = digest abortEvidence
    let variants = [
        "unknown version", canonical.Replace("gh164-formal-stop-v2", "gh164-formal-stop-v3")
        "old version", canonical.Replace("gh164-formal-stop-v2", "gh164-formal-stop-v1")
        "attempt schema", canonical.Replace("gh164-formal-stop-v2", "gh164-formal-attempt-evidence-v1")
        "legacy reason", canonical.Replace("\"operator-abort\"", "\"cleanup-unconfirmed\"")
        "missing approval", canonical.Replace("\"approvalReference\":\"approval-1\",", "")
        "empty approval", canonical.Replace("\"approval-1\"", "\"\"")
        "null approval", canonical.Replace("\"approval-1\"", "null")
        "upper hash", canonical.Replace(hash, hash.ToUpperInvariant())
        "short hash", canonical.Replace(hash, hash.Substring(1))
        "extra field", canonical.Replace("\"signature\"", "\"extra\":\"x\",\"signature\"")
        "duplicate field", canonical.Replace("\"signature\"", "\"reason\":\"operator-abort\",\"signature\"")
        "whitespace", canonical.Replace(",\"reason\"", ", \"reason\"")
        "no newline", canonical.TrimEnd('\n')
        "offset time", canonical.Replace(".000Z\",\"approvalExpiryUtc\"", ".000+00:00\",\"approvalExpiryUtc\"")
        "run without prefix", canonical.Replace("\"runId\":\"formal-run\"", "\"runId\":\"run\"")
        "run with backslash", canonical.Replace("\"runId\":\"formal-run\"", "\"runId\":\"formal-a\\\\b\"")
        "run with slash", canonical.Replace("\"runId\":\"formal-run\"", "\"runId\":\"formal-a/b\"")
        "expiry before request", canonical.Replace("\"approvalExpiryUtc\":\"2026-12-19T00:05:00.000Z\"", "\"approvalExpiryUtc\":\"2026-12-18T23:59:00.000Z\"")
        "expiry at request", canonical.Replace("\"approvalExpiryUtc\":\"2026-12-19T00:05:00.000Z\"", "\"approvalExpiryUtc\":\"2026-12-19T00:00:00.000Z\"") ]
    for name, value in variants do
        Assert.NotEqual<string>(canonical, value)
        Assert.Equal((name, true), (name, Result.isError (read (utf8 value) abortEvidence)))
    let bom = Array.append [| 0xefuy; 0xbbuy; 0xbfuy |] (bytesOf abortRecord)
    Assert.Equal(Error InvalidInput, read bom abortEvidence)
    Assert.Equal(Error InvalidInput, read (bytesOf abortRecord) (utf8 "other-evidence"))
    Assert.Equal(Error InvalidInput, read null abortEvidence)
    Assert.Equal(Error InvalidInput, read (bytesOf abortRecord) null)
    Assert.Equal(Error InvalidInput, serialize { abortRecord with RunId = "run" })
    Assert.Equal(Error InvalidInput, serialize { abortRecord with ApprovalExpiryUtc = abortRecord.RequestedUtc })

// GH-164 AC-9: input above the 64 KiB record limit is refused before it is decoded.
[<Fact>]
let ``operator abort parser refuses oversized input before decoding it`` () =
    let oversized = Array.create (32 * 1024 * 1024) (byte 'a')
    oversized[oversized.Length - 1] <- 10uy
    Assert.Equal(Error InvalidInput, parse oversized)
    let before = GC.GetAllocatedBytesForCurrentThread()
    let result = parse oversized
    let allocated = GC.GetAllocatedBytesForCurrentThread() - before
    Assert.Equal(Error InvalidInput, result)
    Assert.InRange(allocated, 0L, 1024L * 1024L)

let private v1Plan: FormalEvidence.Plan = { PlanId = String.replicate 64 "a"; RunId = "formal-run"; Cache = "cold"; Attempt = 0; Groups = ["a"; "b"; "c"]; Metrics = ["m"]; Fixed = false }
let private v1Samples =
    let items = ["a"; "b"; "c"] |> List.map (fun g -> sprintf "{\"group\":\"%s\",\"metric\":\"m\",\"status\":\"missing\",\"value\":null}" g) |> String.concat ","
    utf8 (sprintf "{\"schema\":\"gh164-formal-samples-v1\",\"planId\":\"%s\",\"runId\":\"formal-run\",\"cache\":\"cold\",\"attempt\":0,\"samples\":[%s]}\n" v1Plan.PlanId items)
let private v1Evidence stop =
    let processes = ["a"; "b"; "c"] |> List.map (fun g -> sprintf "{\"group\":\"%s\",\"status\":\"not-run\",\"treeCleanup\":\"unverified\",\"collector\":null}" g) |> String.concat ","
    utf8 (sprintf "{\"schema\":\"gh164-formal-attempt-evidence-v1\",\"planId\":\"%s\",\"runId\":\"formal-run\",\"cache\":\"cold\",\"attempt\":0,\"endedUtc\":\"2026-12-19T00:00:00.000Z\",\"samplesSha256\":\"%s\",\"valid\":false,\"stop\":\"%s\",\"isolationMethod\":\"windows-job\",\"isolationAfter\":\"unchanged\",\"processes\":[%s],\"fixedAfter\":null}\n" v1Plan.PlanId (digest v1Samples) stop processes)

// GH-164 AC-9: the v1 stop vocabulary and its reader stay unchanged; operator-abort is not silently accepted there.
[<Fact>]
let ``operator abort leaves the v1 attempt evidence reader unchanged`` () =
    let names = Reflection.FSharpType.GetUnionCases(typeof<FormalRunner.StopReason>) |> Array.map _.Name
    Assert.Equal<string array>([| "CleanupUnconfirmed"; "FixedInputChanged"; "PrivateEvidence" |], names)
    match FormalEvidence.validate v1Plan v1Samples (v1Evidence "cleanup-unconfirmed") with
    | Ok result -> Assert.Equal(Some FormalRunner.CleanupUnconfirmed, result.Stop)
    | Error e -> failwithf "v1 reader rejected unchanged evidence: %A" e
    Assert.Equal(Error FormalRunner.EvidenceConflict, FormalEvidence.validate v1Plan v1Samples (v1Evidence "operator-abort"))
    Assert.True(Result.isError (parse (v1Evidence "cleanup-unconfirmed")))

// GH-164 AC-9: only the privileged fixture operator with a separate signed, unexpired approval may abort.
[<Fact>]
let ``operator abort requires the privileged operator context`` () =
    let anchor, recovery, service = fixture ()
    let before = anchor.Snapshot()
    let selfApproved = sign { unsigned with ApproverId = "fixture-operator" }
    let otherHost = sign { unsigned with HostId = "other-host" }
    let unprivileged = sign { unsigned with OperatorId = "runner" }
    let otherApprover = sign { unsigned with ApproverId = "someone-else" }
    let attempts = [
        "runner", abortRecord, abortEvidence, recoveryNow
        "runner", unprivileged, abortEvidence, recoveryNow
        "fixture-approver", abortRecord, abortEvidence, recoveryNow
        "fixture-operator", selfApproved, abortEvidence, recoveryNow
        "fixture-operator", otherApprover, abortEvidence, recoveryNow
        "fixture-operator", { abortRecord with Signature = String.replicate 64 "0" }, abortEvidence, recoveryNow
        "fixture-operator", abortRecord, abortEvidence, abortRecord.ApprovalExpiryUtc
        "fixture-operator", abortRecord, abortEvidence, recoveryNow.AddSeconds -1.
        "fixture-operator", otherHost, abortEvidence, recoveryNow
        "fixture-operator", abortRecord, utf8 "replaced-evidence", recoveryNow ]
    for operatorId, record, evidenceBytes, now in attempts do
        Assert.Equal((operatorId, record.ApprovalReference, false), (operatorId, record.ApprovalReference, service.Abort(operatorId, record, evidenceBytes, false, now, "none")))
    let state = service.Snapshot()
    Assert.True(state.Published.IsEmpty)
    Assert.True(state.Stopped.IsEmpty)
    Assert.Equal(before, anchor.Snapshot())
    Assert.True(service.Abort("fixture-operator", abortRecord, abortEvidence, false, recoveryNow, "none"))
    assertBytes(bytesOf abortRecord, service.Snapshot().Published["formal-run"])
    Assert.False(recovery.CanRun())

// GH-164 AC-9: abort publication is append-only and never replaces an existing record.
[<Fact>]
let ``operator abort publishes once without replacing the record`` () =
    let _, _, service = fixture ()
    Assert.True(service.Abort("fixture-operator", abortRecord, abortEvidence, false, recoveryNow, "none"))
    let second = sign { unsigned with ApprovalReference = "approval-2" }
    Assert.False(service.Abort("fixture-operator", second, abortEvidence, false, recoveryNow, "none"))
    Assert.False(service.Abort("fixture-operator", abortRecord, abortEvidence, false, recoveryNow, "none"))
    let state = service.Snapshot()
    assertBytes(bytesOf abortRecord, state.Published["formal-run"])
    state.Published["formal-run"][0] <- 0uy
    assertBytes(bytesOf abortRecord, service.Snapshot().Published["formal-run"])
    let other = sign { unsigned with RunId = "formal-other" }
    Assert.True(service.Abort("fixture-operator", other, abortEvidence, false, recoveryNow, "none"))
    Assert.Equal(2, service.Snapshot().Published.Count)
    assertBytes(bytesOf abortRecord, service.Snapshot().Published["formal-run"])

// GH-164 AC-9: concurrent aborts of one run serialize; exactly one publishes and the record is never replaced.
[<Fact>]
let ``operator abort publication lock admits exactly one concurrent record`` () =
    let _, _, service = fixture ()
    let first = sign { unsigned with ApprovalReference = "approval-a" }
    let second = sign { unsigned with ApprovalReference = "approval-b" }
    use paused = new Threading.ManualResetEventSlim(false)
    use release = new Threading.ManualResetEventSlim(false)
    let calls = ref 0
    service.BeforePublish <- fun () ->
        if Threading.Interlocked.Increment(&calls.contents) = 1 then
            paused.Set()
            release.Wait(TimeSpan.FromSeconds 10.) |> ignore
    let abort record = Threading.Tasks.Task.Run(Func<bool>(fun () -> service.Abort("fixture-operator", record, abortEvidence, false, recoveryNow, "none")))
    let a = abort first
    Assert.True(paused.Wait(TimeSpan.FromSeconds 10.))
    let b = abort second
    let secondFinishedWhilePaused = b.Wait(TimeSpan.FromMilliseconds 300.)
    release.Set()
    Assert.True(Threading.Tasks.Task.WaitAll([| a :> Threading.Tasks.Task; b :> Threading.Tasks.Task |], TimeSpan.FromSeconds 10.))
    Assert.False(secondFinishedWhilePaused)
    Assert.Equal((true, false), (a.Result, b.Result))
    assertBytes(bytesOf first, service.Snapshot().Published["formal-run"])

// GH-164 AC-9: failed or uncertain abort publication still stops the run, including after restart.
[<Fact>]
let ``operator abort publication failure still stops the run`` () =
    let anchor, recovery, service = fixture ()
    Assert.False(service.Abort("fixture-operator", abortRecord, abortEvidence, false, recoveryNow, "before-publish"))
    Assert.True(service.Snapshot().Published.IsEmpty)
    Assert.Equal<Set<string>>(set ["formal-run"], service.Snapshot().Stopped)
    Assert.False(service.CanStartChild "formal-run")
    Assert.False(service.Abort("fixture-operator", abortRecord, abortEvidence, false, recoveryNow, "unknown-fault"))
    Assert.True(service.Abort("fixture-operator", abortRecord, abortEvidence, false, recoveryNow, "none"))
    let lost = sign { unsigned with RunId = "formal-lost" }
    Assert.False(service.Abort("fixture-operator", lost, abortEvidence, false, recoveryNow, "publish-lost"))
    assertBytes(bytesOf lost, service.Snapshot().Published["formal-lost"])
    Assert.False(service.Abort("fixture-operator", lost, abortEvidence, false, recoveryNow, "none"))
    let restored = Fixture.Restore(anchor, recovery, service.Snapshot())
    Assert.Equal<Set<string>>(set ["formal-run"; "formal-lost"], restored.Snapshot().Stopped)
    Assert.False(restored.CanStartChild "formal-lost")

// GH-164 AC-9: abort and observed child exit (PID absence) never resolve the cleanup barrier or the anchor.
[<Fact>]
let ``operator abort never releases the cleanup barrier even after child exit`` () =
    let anchor, recovery, service = fixture ()
    let anchorBefore = anchor.Snapshot()
    let recoveryBefore = recovery.Snapshot()
    Assert.True(service.Abort("fixture-operator", abortRecord, abortEvidence, true, recoveryNow, "none"))
    Assert.Equal(anchorBefore, anchor.Snapshot())
    let after = recovery.Snapshot()
    Assert.Equal<MeasurementHost.CleanupBarrier.Record list>([genesis; active], after.Barrier)
    Assert.Equal<MeasurementHost.CleanupBarrier.Record list>(recoveryBefore.Barrier, after.Barrier)
    Assert.True(after.RestoreRequired)
    Assert.True(after.Records.IsEmpty)
    Assert.False(service.CanStartChild "formal-run")
    Assert.False(service.CanStartChild "formal-other")
    Assert.False(recovery.CanRun())
    Assert.False(anchor.Prepare(request "after-abort"))

// GH-164 AC-9: abort keeps the restore fence untouched and an aborted run stays stopped after verified recovery.
[<Fact>]
let ``operator abort keeps the restore fence and survives recovery`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, recovery, service = fixtureWith trust.Source
    Assert.True(recovery.Fence("recovery"))
    let fenced = anchor.Snapshot()
    Assert.True(service.Abort("fixture-operator", abortRecord, abortEvidence, true, recoveryNow, "none"))
    Assert.Equal(fenced, anchor.Snapshot())
    Assert.Equal(Some "recovery", anchor.Snapshot().RecoveryFence)
    Assert.False(service.CanStartChild "formal-other")
    trust.ApprovePlan approval |> ignore
    Assert.True(recovery.Recover("fixture-operator", approval, evidence, recoveryNow, "none"))
    Assert.False(service.CanStartChild "formal-other")
    Assert.True(recovery.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, trust.Approve(approval, releaseEvidence), "none"))
    Assert.False(service.CanStartChild "formal-run")
    Assert.True(service.CanStartChild "formal-other")
    let savedAnchor = anchor.Snapshot()
    let savedRecovery = recovery.Snapshot()
    let savedAbort = service.Snapshot()
    let reconnect (abortState: Snapshot) =
        let restoredAnchor = TestDouble.Restore(savedAnchor, trust = trust.Source)
        let restoredRecovery = MeasurementHost.Recovery.Fixture.Restore(restoredAnchor, savedRecovery, evidence)
        Fixture.Restore(restoredAnchor, restoredRecovery, abortState)
    let restored = reconnect savedAbort
    Assert.False(restored.CanStartChild "formal-run")
    Assert.True(restored.CanStartChild "formal-other")
    let stoppedOnly = reconnect { savedAbort with Published = Map.empty }
    Assert.False(stoppedOnly.CanStartChild "formal-run")
    let publishedOnly = reconnect { savedAbort with Stopped = Set.empty }
    Assert.False(publishedOnly.CanStartChild "formal-run")
    Assert.True(publishedOnly.CanStartChild "formal-other")
    let corrupted = reconnect { savedAbort with Published = savedAbort.Published.Add("formal-x", utf8 "{}\n") }
    Assert.False(corrupted.CanStartChild "formal-other")
    let misfiled = reconnect { Published = Map.ofList ["formal-other", bytesOf abortRecord]; Stopped = Set.empty }
    Assert.False(misfiled.CanStartChild "formal-third")

// GH-164 AC-9: abort after the barrier is resolved keeps the resolved chain and blocks only the aborted run.
// Another run is admitted because the barrier holds no active record; child start records are not modeled here.
[<Fact>]
let ``operator abort after barrier resolution keeps the chain and blocks only that run`` () =
    use trust = new MeasurementHost.GuardRemovalTrust.Trust()
    let anchor, recovery, service = fixtureWith trust.Source
    Assert.True(recovery.Fence("recovery"))
    trust.ApprovePlan approval |> ignore
    Assert.True(recovery.Recover("fixture-operator", approval, evidence, recoveryNow, "none"))
    Assert.True(recovery.Release("fixture-operator", approval, evidence, releaseEvidence, recoveryNow, trust.Approve(approval, releaseEvidence), "none"))
    Assert.True(service.CanStartChild "formal-run")
    let anchorBefore = anchor.Snapshot()
    let barrierBefore = recovery.Snapshot().Barrier
    Assert.Equal(3, barrierBefore.Length)
    Assert.True(service.Abort("fixture-operator", abortRecord, abortEvidence, true, recoveryNow, "none"))
    Assert.Equal(anchorBefore, anchor.Snapshot())
    Assert.Equal<MeasurementHost.CleanupBarrier.Record list>(barrierBefore, recovery.Snapshot().Barrier)
    Assert.False(service.CanStartChild "formal-run")
    Assert.True(service.CanStartChild "formal-other")
    Assert.False(service.Abort("fixture-operator", abortRecord, abortEvidence, true, recoveryNow, "none"))
    Assert.Equal<MeasurementHost.CleanupBarrier.Record list>(barrierBefore, recovery.Snapshot().Barrier)
