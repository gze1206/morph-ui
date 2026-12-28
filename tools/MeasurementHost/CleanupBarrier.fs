namespace MeasurementHost

module CleanupBarrier =

    open System
    open System.IO
    open System.Security.Cryptography
    open System.Text

    // These records are structural fixtures. They do not authenticate cleanup or enable execution.
    type Active = { Token: string; PlanId: string; RunId: string; Series: string; Attempt: int; Group: string; Isolation: string }
    type Resolution = NotStarted | IsolationEnded
    type ChainKind = Barrier | Registry
    type Event = Genesis of kind: ChainKind * hostId: string * installId: string | Active of Active | Resolved of token: string * evidence: Resolution
    type Record = { Sequence: int64; PreviousHash: string; Event: Event }
    type Anchor = { InitialSequence: int64; InitialHash: string; Sequence: int64; Hash: string; Pending: bool }
    type Inspection = Incomplete of Set<string> | StructurallyResolved

    let private fieldValid (value: string) =
        not (String.IsNullOrWhiteSpace(value)) && value = value.Trim() && value.Length <= 256
        && (try UTF8Encoding(false, true).GetByteCount(value) |> ignore; true with :? EncoderFallbackException -> false)

    let private hashValid (value: string) =
        not (isNull value) && value.Length = 64 && value |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))

    let private eventValid = function
        | Genesis(_, host, install) -> fieldValid host && fieldValid install
        | Active a -> not (obj.ReferenceEquals(a, null)) && fieldValid a.Token && fieldValid a.PlanId && fieldValid a.RunId && fieldValid a.Series && a.Attempt >= 0 && fieldValid a.Group && fieldValid a.Isolation
        | Resolved(token, _) -> fieldValid token

    // BinaryWriter prefixes every string with its UTF-8 byte length; event tags and sequence are explicit.
    let recordHash (record: Record) =
        use buffer = new MemoryStream()
        use writer = new BinaryWriter(buffer, Encoding.UTF8, true)
        writer.Write(record.Sequence)
        writer.Write(record.PreviousHash)
        match record.Event with
        | Genesis(kind, host, install) -> writer.Write(0uy); writer.Write(if kind = Barrier then 0uy else 1uy); writer.Write(host); writer.Write(install)
        | Active a ->
            writer.Write(1uy); writer.Write(a.Token); writer.Write(a.PlanId); writer.Write(a.RunId)
            writer.Write(a.Series); writer.Write(a.Attempt); writer.Write(a.Group); writer.Write(a.Isolation)
        | Resolved(token, evidence) ->
            writer.Write(2uy); writer.Write(token); writer.Write(if evidence = NotStarted then 0uy else 1uy)
        writer.Flush()
        SHA256.HashData(buffer.ToArray()) |> Convert.ToHexString |> fun hash -> hash.ToLowerInvariant()

    // The caller must supply an authenticated, monotonic anchor; the real anchor is unavailable.
    // Success only describes record structure and must never authorize a child or operator recovery.
    let inspect (anchor: Anchor option) (records: Record list) =
        try
            match anchor, records with
            | Some a, first :: _ when not (obj.ReferenceEquals(a, null)) && not a.Pending && a.InitialSequence = 0L && hashValid a.InitialHash && a.Sequence >= 0L && hashValid a.Hash ->
                let mutable previous = ""
                let mutable active = Set.empty
                let mutable seen = Set.empty
                let mutable valid = true
                for index, record in records |> List.indexed do
                    if obj.ReferenceEquals(record, null) then valid <- false
                    elif record.Sequence <> int64 index || record.PreviousHash <> previous || not (eventValid record.Event) then valid <- false
                    else
                        match index, record.Event with
                        | 0, Genesis(Barrier, _, _) when recordHash record = a.InitialHash -> ()
                        | 0, _ | _, Genesis _ -> valid <- false
                        | _, Active item when not (seen.Contains item.Token) ->
                            active <- active.Add item.Token
                            seen <- seen.Add item.Token
                        | _, Resolved(token, _) when active.Contains token -> active <- active.Remove token
                        | _ -> valid <- false
                        previous <- recordHash record
                if not valid || a.Sequence <> (List.last records).Sequence || a.Hash <> previous then None
                elif active.IsEmpty then Some StructurallyResolved
                else Some (Incomplete active)
            | _ -> None
        with
        | :? ArgumentException | :? NullReferenceException -> None

module RootRegistryValidation =

    open System
    open System.IO
    open System.Text
    open System.Security.Cryptography
    open MeasurementHost.AnchorContract
    open CleanupBarrier

    type Root = { Plan: string; Run: string; Path: string; Volume: string; FileId: string; Ancestors: string list; Created: int64; Empty: bool; Verified: bool }
    type Record = { Sequence: int64; PreviousHash: string; Root: Root }
    let internal genesis = { Sequence = 0L; PreviousHash = ""; Event = Genesis(Registry, "host", "install") }
    let internal genesisHash = recordHash genesis
    let internal digest (r: Record) =
        use stream = new MemoryStream()
        use w = new BinaryWriter(stream, UTF8Encoding(false, true), true)
        w.Write(r.Sequence); w.Write(r.PreviousHash)
        w.Write(r.Root.Plan); w.Write(r.Root.Run); w.Write(r.Root.Path); w.Write(r.Root.Volume); w.Write(r.Root.FileId)
        w.Write(r.Root.Ancestors.Length)
        for id in r.Root.Ancestors do w.Write(id)
        w.Write(r.Root.Created); w.Write(r.Root.Empty); w.Write(r.Root.Verified); w.Flush()
        SHA256.HashData(stream.ToArray()) |> Convert.ToHexString |> fun x -> x.ToLowerInvariant()
    let internal textValid (s: string) =
        not (String.IsNullOrWhiteSpace s) && s = s.Trim() && s.Length <= 256 &&
        (try UTF8Encoding(false, true).GetByteCount s |> ignore; true with :? EncoderFallbackException -> false)
    let internal rootValid (r: Root) =
        not (obj.ReferenceEquals(r, null)) && [r.Plan; r.Run; r.Path; r.Volume; r.FileId] |> List.forall textValid &&
        r.Path.StartsWith("/", StringComparison.Ordinal) && not (r.Path.EndsWith("/", StringComparison.Ordinal)) &&
        not (r.Path.Contains("//")) && (r.Path.Split('/') |> Array.skip 1 |> Array.forall (fun x -> x <> "." && x <> "..")) &&
        not (obj.ReferenceEquals(r.Ancestors, null)) && (r.Ancestors |> List.forall textValid) &&
        (r.Ancestors |> Set.ofList |> Set.count) = r.Ancestors.Length && not (List.contains r.FileId r.Ancestors) && r.Created >= 0L && r.Empty && r.Verified
    let internal overlaps a b =
        (a.Plan = b.Plan && a.Run = b.Run) || a.Path = b.Path ||
        (a.Volume = b.Volume && (a.FileId = b.FileId || List.contains a.FileId b.Ancestors || List.contains b.FileId a.Ancestors)) ||
        a.Path.StartsWith(b.Path + "/", StringComparison.Ordinal) || b.Path.StartsWith(a.Path + "/", StringComparison.Ordinal)
    let internal validRecords (baseline: Baselines) (records: Record list) =
        let genesis = { Sequence = 0L; PreviousHash = ""; Event = Genesis(Registry, baseline.Host, baseline.Install) }
        let mutable previous = recordHash genesis
        let mutable seen = []
        let mutable valid = true
        for i, record in records |> List.indexed do
            if obj.ReferenceEquals(record, null) || record.Sequence <> int64 i + 1L || record.PreviousHash <> previous || not (rootValid record.Root) || List.exists (overlaps record.Root) seen then valid <- false
            else previous <- digest record; seen <- record.Root :: seen
        valid && baseline.RegistrySequence = int64 records.Length && baseline.RegistryHash = previous

module RecoveryValidation =

    open System
    open System.Security.Cryptography
    open System.Text
    open System.Text.Json
    open CleanupBarrier

    type AnchorView = { Revision: int; Baselines: AnchorContract.Baselines option }
    type Attestation = {
        Issuer: string; HostId: string; InstallId: string; OperationId: string; FenceId: string; FenceGeneration: int64
        ServiceGeneration: int64; Anchor: AnchorView; ObserverHead: string; Issued: DateTimeOffset; Signature: string
    }
    type Evidence = {
        ProcessesStopped: bool; DescendantsEnded: bool; BootstrapHeld: bool; NormalLockPresent: bool; NormalLockHeld: bool
        AccessHeld: bool; Offline: bool; ClockTrusted: bool; NotRevoked: bool; SnapshotsSigned: bool
        LogsContinuous: bool; DecisionsSealed: bool; FileIdentityHeld: bool; NoConflict: bool
        EvidenceBytes: byte array list; EvidenceHashes: string list; LocalSnapshotBytes: byte array; LocalSnapshotHash: string
        ObserverHead: string; RegistryHead: string; ServiceGeneration: int64; FenceGeneration: int64
        ServiceSnapshot: Attestation option; ObserverSnapshot: Attestation option
    }

    type Record = {
        SchemaVersion: int; RecoveryId: string; HostId: string; InstallId: string; OperationId: string
        Scope: string; Reason: string; BeforeAnchor: AnchorView; AfterAnchor: AnchorView; RegistryHead: string
        BarrierHead: string; EvidenceHashes: string list; Decision: string; ApproverId: string
        ApprovalTime: DateTimeOffset; ApprovalExpiry: DateTimeOffset; FenceId: string
        FenceGeneration: int64; ServiceGeneration: int64; ObserverHead: string; LocalSnapshotHash: string
        ResolvedOperationIds: string list; PreviousRecoveryHash: string; Signature: string
    }
    type ReleaseEvidence = AnchorContract.ReleaseEvidence
    /// One release in the history: the evidence and the trust chain sequence and entry hash of its guard removal approval.
    type ReleaseProof = { RecoveryId: string; Evidence: ReleaseEvidence; Approval: int64; ApprovalHash: string }

    // Exact fixture bytes are deterministic camel-case JSON in declared field order, encoded as UTF-8.
    let internal jsonOptions = JsonSerializerOptions(PropertyNamingPolicy = JsonNamingPolicy.CamelCase)
    let internal recordBytes (record: Record) = JsonSerializer.SerializeToUtf8Bytes(record, jsonOptions)
    // Remaining list item 15: the plan is approved by the waited restore plan approval in the trust chain, whose subject is
    // the record hash, and the release by a guard removal approval there (unit 14). The record's `signature` field stays in
    // the proposed format and must be empty. The snapshot attestations remain fixture HMACs.
    let internal mac purpose (data: byte array) =
        use hmac = new HMACSHA256(Encoding.UTF8.GetBytes("recovery-fixture-" + purpose))
        hmac.ComputeHash(data) |> Convert.ToHexString |> fun x -> x.ToLowerInvariant()
    /// The release chain links the record, the release evidence and the trust entry hash of the guard removal approval.
    let internal releaseHash (previous: string) record (evidence: ReleaseEvidence) (approvalHash: string) =
        let payload = Array.append (recordBytes record) (JsonSerializer.SerializeToUtf8Bytes(evidence, jsonOptions))
        SHA256.HashData(Array.concat [Encoding.UTF8.GetBytes(previous); payload; Encoding.UTF8.GetBytes(approvalHash)]) |> Convert.ToHexString |> fun x -> x.ToLowerInvariant()
    let internal recordHash record = SHA256.HashData(recordBytes record) |> Convert.ToHexString |> fun x -> x.ToLowerInvariant()
    let internal attestationSignature issuer (value: Attestation) =
        mac ("snapshot-" + issuer) (JsonSerializer.SerializeToUtf8Bytes({ value with Signature = "" }, jsonOptions))
    let internal makeAttestation issuer (record: Record) =
        let value = { Issuer = issuer; HostId = record.HostId; InstallId = record.InstallId; OperationId = record.OperationId; FenceId = record.FenceId
                      FenceGeneration = record.FenceGeneration; ServiceGeneration = record.ServiceGeneration; Anchor = record.BeforeAnchor
                      ObserverHead = record.ObserverHead; Issued = record.ApprovalTime.AddSeconds(-1.); Signature = "" }
        { value with Signature = attestationSignature issuer value }
    let internal signSnapshots record evidence =
        { evidence with ServiceSnapshot = Some (makeAttestation "fixture-service" record); ObserverSnapshot = Some (makeAttestation "fixture-observer" record) }
    let internal validAttestation issuer (record: Record) now value =
        match value with
        | Some a when not (obj.ReferenceEquals(a, null)) ->
            a.Issuer = issuer && a.HostId = record.HostId && a.InstallId = record.InstallId && a.OperationId = record.OperationId && a.FenceId = record.FenceId &&
            a.FenceGeneration = record.FenceGeneration && a.ServiceGeneration = record.ServiceGeneration && a.Anchor = record.BeforeAnchor &&
            a.ObserverHead = record.ObserverHead && a.Issued <= record.ApprovalTime && a.Issued <= now &&
            a.Signature = attestationSignature issuer a
        | _ -> false
    let internal validHash (s: string) =
        not (isNull s) && s.Length = 64 && Seq.forall (fun c -> c >= '0' && c <= '9' || c >= 'a' && c <= 'f') s
    let internal validCode (s: string) =
        not (String.IsNullOrEmpty s) && s.Length <= 128 &&
        Seq.forall (fun c -> c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c = '-') s
    let internal digest (data: byte array) = SHA256.HashData(data) |> Convert.ToHexString |> fun x -> x.ToLowerInvariant()
    let internal copyEvidence (evidence: Evidence) =
        { evidence with EvidenceBytes = evidence.EvidenceBytes |> List.map Array.copy; LocalSnapshotBytes = Array.copy evidence.LocalSnapshotBytes }
    let internal validEvidenceShape (evidence: Evidence) =
        not (obj.ReferenceEquals(evidence, null)) && not (obj.ReferenceEquals(evidence.EvidenceHashes, null)) &&
        not (obj.ReferenceEquals(evidence.EvidenceBytes, null)) && not (obj.ReferenceEquals(evidence.LocalSnapshotBytes, null)) &&
        not (evidence.EvidenceBytes |> List.exists (fun bytes -> obj.ReferenceEquals(bytes, null)))
    let internal validHistory (state: AnchorContract.Snapshot) (records: Record list) =
        let mutable previous = ""
        let mutable seen = Set.empty
        let mutable resolved = Set.empty
        let mutable valid = true
        for record in records do
            if obj.ReferenceEquals(record, null) || obj.ReferenceEquals(record.ResolvedOperationIds, null) then valid <- false
            else
                let ids = Set.ofList record.ResolvedOperationIds
                if record.PreviousRecoveryHash <> previous || seen.Contains record.RecoveryId || record.Signature <> "" ||
                   ids.Count <> record.ResolvedOperationIds.Length || not (Set.intersect ids resolved).IsEmpty then valid <- false
                else previous <- recordHash record; seen <- seen.Add record.RecoveryId; resolved <- Set.union resolved ids
        valid && previous = state.RecoveryHead && seen = state.RecoveryIds && resolved = state.RecoveredOperations
    type Snapshot = { RestoreRequired: bool; Fence: string option; Registry: RootRegistryValidation.Record list; Barrier: CleanupBarrier.Record list; Records: Record list; Intent: Record option; ReleaseEvidence: ReleaseEvidence option; ReleaseApproval: int64 option; ReleaseProofs: ReleaseProof list; NormalLockCreated: bool; GuardRemoved: bool; GuardDeletionDurable: bool; Completed: bool; Stopped: bool; Phase: string; BackupCandidates: string list }


    /// `removal record evidence sequence` returns the trust entry hash of the guard removal approval at `sequence` for the
    /// record and release evidence, or None. The anchor supplies it from its injected trust chain.
    let internal verify (state: AnchorContract.Snapshot) (saved: Snapshot) (observation: Evidence) unresolved (removal: Record -> ReleaseEvidence -> int64 -> string option) =
        let chainValid =
            match state.Baselines, saved.Barrier with
            | Some b, first :: _ when not (obj.ReferenceEquals(first, null)) ->
                let a = { InitialSequence = 0L; InitialHash = CleanupBarrier.recordHash first; Sequence = b.BarrierSequence; Hash = b.BarrierHash; Pending = false }
                RootRegistryValidation.validRecords b saved.Registry && first.Event = Genesis(Barrier, b.Host, b.Install) && inspect (Some a) saved.Barrier = Some StructurallyResolved
            | _ -> false
        let releaseValid =
            match List.tryLast saved.Records, saved.ReleaseEvidence, saved.ReleaseApproval with
            | Some record, Some proof, Some approval when not (obj.ReferenceEquals(record, null) || obj.ReferenceEquals(proof, null)) ->
                let mutable previous = ""
                let mutable proofsValid = saved.Records.Length = saved.ReleaseProofs.Length
                if proofsValid then
                    for record, entry in List.zip saved.Records saved.ReleaseProofs do
                        if obj.ReferenceEquals(record, null) || obj.ReferenceEquals(entry, null) || obj.ReferenceEquals(entry.Evidence, null) || isNull entry.ApprovalHash then proofsValid <- false
                        else
                            let e = entry.Evidence
                            if entry.RecoveryId <> record.RecoveryId || removal record e entry.Approval <> Some entry.ApprovalHash ||
                               not (e.GuardIdentityValid && e.RemovalApproved && e.GuardRemoved && e.ParentFlushed && e.NormalLockHeld && e.AccessHeld && e.DescendantsEnded && e.CompletionReviewed) then proofsValid <- false
                            previous <- releaseHash previous record e entry.ApprovalHash
                saved.Completed && saved.GuardRemoved && saved.GuardDeletionDurable && saved.Intent = Some record &&
                proof.GuardIdentityValid && proof.RemovalApproved && proof.GuardRemoved && proof.ParentFlushed && proof.NormalLockHeld &&
                proof.AccessHeld && proof.DescendantsEnded && proof.CompletionReviewed &&
                proofsValid && state.RecoveryReleaseHash = previous &&
                (saved.ReleaseProofs |> List.tryLast |> Option.exists (fun last -> last.RecoveryId = record.RecoveryId && last.Evidence = proof && last.Approval = approval))
            | _ -> false
        let observerValid =
            match List.tryLast saved.Records with
            | Some record when not (obj.ReferenceEquals(record, null)) && validEvidenceShape observation ->
                let observed = observation
                observed.ClockTrusted && observed.NotRevoked && observed.SnapshotsSigned && observed.LogsContinuous && observed.NoConflict &&
                observed.ObserverHead = record.ObserverHead && observed.ServiceGeneration = record.ServiceGeneration &&
                observed.ServiceGeneration = state.ServiceGeneration && observed.FenceGeneration = record.FenceGeneration &&
                state.RecoveryFenceGeneration = record.FenceGeneration &&
                validAttestation "fixture-service" record record.ApprovalTime observed.ServiceSnapshot &&
                validAttestation "fixture-observer" record record.ApprovalTime observed.ObserverSnapshot
            | _ -> false
        let valid = not saved.RestoreRequired && not state.RestoreRequired && not saved.Stopped && state.RecoveryFence.IsNone && not unresolved && chainValid && validHistory state saved.Records && releaseValid && observerValid
        valid
