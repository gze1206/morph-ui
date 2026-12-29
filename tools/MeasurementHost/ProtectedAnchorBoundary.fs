module MeasurementHost.ProtectedAnchorBoundary

open System
open MeasurementHost.AnchorContract
open MeasurementHost.FormalLock

// These dependencies are test observations, not authenticated host or service evidence.
type internal Dependencies = {
    Verify: unit -> bool
    AcquireGuard: unit -> IDisposable
    AcquireLock: unit -> IDisposable
    OpenStore: unit -> IFixtureAnchorStore
    Receipt: Request -> Receipt
    Evidence: Receipt -> Evidence
}

// A failure poisons this process-local boundary. No retry or restart recovery is implied.
type internal Boundary(dependencies: Dependencies) =
    let gate = obj ()
    let mutable blocked = false
    let mutable active = false

    member _.Execute(request: Request) : Decision option = lock gate (fun () ->
        if blocked then None
        elif active then
            blocked <- true
            None
        else
            active <- true
            let mutable guard: IDisposable = null
            let mutable held: IDisposable = null
            let mutable result = None
            let mutable releaseFailed = false
            try
                let require condition = if blocked || not condition then raise (InvalidOperationException("fixture boundary refused"))
                let verify () = require (dependencies.Verify())
                require (not (isNull (box dependencies)) && not (isNull (box request)))
                require (not (String.IsNullOrWhiteSpace request.Id || String.IsNullOrWhiteSpace request.Hash))
                verify ()
                guard <- dependencies.AcquireGuard()
                require (not (isNull guard))
                held <- dependencies.AcquireLock()
                require (not (isNull held))
                verify ()
                let store = dependencies.OpenStore()
                require (not (isNull (box store)))
                verify ()
                require (store.Prepare request)
                verify ()
                let decision = store.Decide request
                require decision.IsSome
                verify ()
                require (store.DeliverDecision request)
                verify ()
                require (store.SendReceipt request)
                verify ()
                let receipt = dependencies.Receipt request
                require (not (isNull (box receipt)))
                verify ()
                require (store.Acknowledge(request, receipt, true))
                verify ()
                let evidence = dependencies.Evidence receipt
                require (not (isNull (box evidence)))
                verify ()
                require (store.Complete(request, evidence, true))
                verify ()
                require (store.ConfirmFinalResponse request)
                verify ()
                result <- decision
            with _ -> ()
            if not (isNull held) then
                try held.Dispose() with _ -> releaseFailed <- true
            if not (isNull guard) then
                try guard.Dispose() with _ -> releaseFailed <- true
            active <- false
            if blocked || releaseFailed || result.IsNone then
                blocked <- true
                None
            else result)

let internal refusing () =
    Boundary({ Verify = fun () -> false
               AcquireGuard = fun () -> raise (NotSupportedException())
               AcquireLock = fun () -> raise (NotSupportedException())
               OpenStore = fun () -> RefusingAnchorStore() :> IFixtureAnchorStore
               Receipt = fun _ -> raise (NotSupportedException())
               Evidence = fun _ -> raise (NotSupportedException()) })

// Unit 16: the real composition of the boundary (contract wiring plan row 16). The guard is a held handle of the management
// directory, the lock is the unit 15 formal lock on its normal lock file, the anchor client is a real `IAnchorStore`, the
// receipt is the runner-signed CAS receipt and the storage proof is the observer-signed proof the completion cites.
// Not connected to the formal runner; tests use test keys and local directory logs.
open System.IO
open System.Runtime.InteropServices
open System.Security.Cryptography
open Microsoft.Win32.SafeHandles
open MeasurementHost.AnchorRecord
open MeasurementHost.AnchorService
open MeasurementHost.ObserverSigner

[<DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)>]
extern SafeFileHandle private createFile(string name, uint32 access, uint32 share, nativeint security, uint32 creation, uint32 flags, nativeint templateHandle)

let private ListDirectory = 0x1u
let private ReadAttributes = 0x80u
let private ShareReadWrite = 3u
let private ShareAll = 7u
let private OpenExisting = 3u
// Backup semantics and the reparse point itself, never its target.
let private DirectoryFlags = 0x02200000u

// The identity of a plain directory (no reparse point) at a path, opened for attributes only so the share mode of a held
// guard does not conflict.
let private directoryIdentity (directory: string) =
    use handle = createFile(directory, ReadAttributes, ShareAll, 0n, OpenExisting, DirectoryFlags, 0n)
    if handle.IsInvalid then None else MeasurementHost.RootObservation.observe handle

/// The management directory held open for the length of one boundary operation. The handle has list access and shares
/// read and write but not delete, so the directory cannot be renamed or deleted while it is held. Windows only.
type ManagementGuard private (directory: string, handle: SafeFileHandle, volume: uint64, idHigh: uint64, idLow: uint64) =
    let gate = obj ()
    let mutable closed = false
    let same (identity: MeasurementHost.RootObservation.RootIdentity option) =
        identity |> Option.exists (fun i -> i.Volume = volume && i.IdHigh = idHigh && i.IdLow = idLow)
    member _.Directory = directory
    /// The file identity of the held directory in the form a host evidence record names as its management path.
    member _.IdentityText = guardIdentityText volume idHigh idLow
    /// The handle is open, it and the fixed path name the same plain directory, and no `bootstrap.guard` is present:
    /// a normal run refuses while a bootstrap or restore is pending (platform proposal, bootstrap exclusion).
    member _.Matches() = lock gate (fun () ->
        try
            let pending = Path.Combine(directory, BootstrapGuard.FileName)
            not closed && not handle.IsClosed && same (MeasurementHost.RootObservation.observe handle) && same (directoryIdentity directory) &&
            not (File.Exists pending) && not (Directory.Exists pending)
        with _ -> false)
    /// Opens an existing, fully qualified management directory; None on any failure or another platform.
    static member Open(directory: string) : ManagementGuard option =
        if not (OperatingSystem.IsWindows()) || String.IsNullOrWhiteSpace directory || not (Path.IsPathFullyQualified directory) then None else
        let mutable handle: SafeFileHandle = null
        try
            handle <- createFile(directory, ListDirectory ||| ReadAttributes, ShareReadWrite, 0n, OpenExisting, DirectoryFlags, 0n)
            if handle.IsInvalid then handle.Dispose(); None
            else
                match MeasurementHost.RootObservation.observe handle with
                | Some identity ->
                    let guard = new ManagementGuard(directory, handle, identity.Volume, identity.IdHigh, identity.IdLow)
                    if guard.Matches() then Some guard else (guard :> IDisposable).Dispose(); None
                | None -> handle.Dispose(); None
        with _ ->
            // The handle shares no delete; an exception must not leave it to the finalizer.
            if not (isNull handle) then handle.Dispose()
            None
    interface IDisposable with
        member _.Dispose() = lock gate (fun () -> if not closed then closed <- true; handle.Dispose())

/// What the boundary reads from the observer and sends to the service after a decision.
type ICompletionPath =
    /// The observer-confirmed decision entry of an operation.
    abstract Decision: string -> DecisionEntry option
    /// Sends a runner-signed receipt; the service returns its confirmed completion entry.
    abstract Complete: byte array * byte array -> CompletionEntry option
    /// The observer receipt entry at a sequence; it carries the storage proof.
    abstract Receipt: int64 -> ReceiptEntry option

type RefusingCompletionPath() =
    interface ICompletionPath with
        member _.Decision(_) = None
        member _.Complete(_, _) = None
        member _.Receipt(_) = None

/// The in-process path over the anchor service and the observer signer. No network path exists yet for the receipt
/// submission or for the observer reads; a deployment needs one.
type LocalCompletionPath(service: DecisionService, signer: Signer) =
    interface ICompletionPath with
        member _.Decision(operationId) =
            if isNull (box service) || isNull (box signer) then None else
            // Decisions, receipts and completions share the log sequence; the latest decision of the operation is searched.
            match signer.Head() with
            | Some head ->
                seq { head.Sequence .. -1L .. 1L }
                |> Seq.tryPick (fun sequence -> signer.ReadDecision(sequence) |> Option.filter (fun entry -> entry.Record.OperationId = operationId))
            | None -> None
        member _.Complete(bytes, signature) = if isNull (box service) then None else service.Complete(bytes, signature)
        member _.Receipt(sequence) = if isNull (box signer) then None else signer.ReadReceipt(sequence)

/// The identity of this runner process and the key it signs its prepared records and receipts with.
type RunnerKeys = { HostId: string; InstallId: string; RunnerKey: ECDsa; RunnerKeyId: string; RunnerProcess: string }

/// The service and observer public keys the boundary checks, read from trust chain key registrations. It holds no
/// private key: the private keys of the service and observer stay with them (and with test fixtures).
type PeerKeys =
    private { Service: string; ServicePoint: string; Observer: string; ObserverPoint: string }
    member this.ServiceKeyId = this.Service
    /// The uncompressed SEC1 P-256 point of the service key in lowercase hex, as its registration carries it.
    member this.ServicePublicKey = this.ServicePoint
    member this.ObserverKeyId = this.Observer
    /// The uncompressed SEC1 P-256 point of the observer key in lowercase hex: the observer key the trust chain was replayed
    /// with, which the caller gives when it builds the chain. The genesis does not carry it.
    member this.ObserverPublicKey = this.ObserverPoint

/// The peer keys of a trust chain ledger: the service key registered with role "service" and not revoked through the
/// ledger head, and the observer key the ledger was replayed with. The observer key is trusted from the chain's construction,
/// not from an entry; the replay checks every entry signature with it. Pass only a ledger that `TrustChain.Read` returned.
let peerKeysOf (ledger: MeasurementHost.KeyTrust.Ledger) (serviceKeyId: string) : PeerKeys option =
    let point (hex: string) = match MeasurementHost.KeyTrust.importPoint hex with Some key -> key.Dispose(); true | None -> false
    let present (s: string) = not (String.IsNullOrWhiteSpace s) && s = s.Trim() && s.Length <= 256
    try
        if isNull (box ledger) || isNull (box ledger.Head) || not (present serviceKeyId) || not (present ledger.ObserverKeyId) then None else
        match ledger.Keys.TryFind serviceKeyId with
        | Some key when MeasurementHost.KeyTrust.keyValidThrough ledger serviceKeyId "service" ledger.Head.Sequence &&
                        serviceKeyId <> ledger.ObserverKeyId && key.PublicKey <> ledger.ObserverKey && point key.PublicKey && point ledger.ObserverKey ->
            Some { Service = serviceKeyId; ServicePoint = key.PublicKey; Observer = ledger.ObserverKeyId; ObserverPoint = ledger.ObserverKey }
        | _ -> None
    with _ -> None

// A check with the public-only key of a peer point; the key is disposed after the check.
let private withPoint (hex: string) (check: ECDsa -> bool) =
    match MeasurementHost.KeyTrust.importPoint hex with
    | Some key -> (try check key finally key.Dispose())
    | None -> false

/// The real dependencies. `Prepare` writes the runner-signed prepared record of a CAS request.
type FormalDependencies = {
    Directory: string; Qualification: IQualificationSource; Anchor: IAnchorStore
    Prepare: CasRequest -> bool; Completion: ICompletionPath; Runner: RunnerKeys; Peers: PeerKeys }

let private stateText (state: AnchorState) = Convert.ToBase64String(encodeAnchorState state)

/// The runner-signed prepared record of a request, written to the observer's prepared chain.
let preparedBy (prepared: PreparedLog) (keys: RunnerKeys) (request: CasRequest) : bool =
    try
        if isNull (box prepared) || isNull (box keys) || isNull keys.RunnerKey || isNull (box request) then false else
        let record: PreparedRequest =
            { HostId = keys.HostId; InstallId = keys.InstallId; OperationId = request.OperationId
              RequestHash = casRequestHash keys.HostId keys.InstallId request.OperationId (stateText request.Expected) (stateText request.Next)
              RunnerProcess = keys.RunnerProcess; KeyId = keys.RunnerKeyId }
        (prepared.Prepare(record, sign keys.RunnerKey (encodePreparedRequest record))).IsSome
    with _ -> false

// The qualification of the host, and once the guard is held, that the qualified management path is the held directory.
let private qualifiedAt (source: IQualificationSource) (guard: ManagementGuard option) =
    try
        let bytes, signature = source.Record()
        match source.Trust(), source.Observe() with
        | Some ledger, Some observed ->
            HostQualification.qualified ledger bytes signature observed &&
            (match guard with
             | Some held -> held.Matches() && observed.ManagementPath = held.IdentityText
             | None -> true)
        | _ -> false
    with _ -> false

// The observer-confirmed decision is the service-signed applied decision of exactly this request.
let private decisionOf (keys: RunnerKeys) (peers: PeerKeys) (request: CasRequest) (entry: DecisionEntry) =
    let r = entry.Record
    not (isNull (box r)) && r.OperationId = request.OperationId && r.HostId = keys.HostId && r.InstallId = keys.InstallId &&
    r.KeyId = peers.ServiceKeyId && r.Decision = "applied" && r.Expected = stateText request.Expected && r.Requested = stateText request.Next &&
    entry.Head.Sequence = r.Sequence && entry.Previous.Hash = r.PreviousHash &&
    withPoint peers.ServicePublicKey (fun key -> verifyForKey peers.ServiceKeyId key (encode r) entry.Signature)

// The confirmed completion is the service-signed completion of this operation in the same service generation.
let private completionOf (keys: RunnerKeys) (peers: PeerKeys) (decision: DecisionEntry) (entry: CompletionEntry) =
    let c = entry.Completion
    not (isNull (box c)) && c.OperationId = decision.Record.OperationId && c.HostId = keys.HostId && c.KeyId = peers.ServiceKeyId &&
    c.ServiceGeneration = decision.Record.ServiceGeneration && entry.Head.Sequence = c.Sequence && entry.Previous.Hash = c.PreviousHash &&
    withPoint peers.ServicePublicKey (fun key -> verifyCompletionForKey peers.ServiceKeyId key (encodeCompletion c) entry.CompletionSignature)

// The storage proof the completion cites: the observer stored exactly this receipt for this decision and signed the proof.
let private proofOf (keys: RunnerKeys) (peers: PeerKeys) (decision: DecisionEntry) (bytes: byte array) (signature: byte array) (completion: CompletionEntry) (stored: ReceiptEntry) =
    let p = stored.Proof
    stored.Head = completion.Previous && stored.Receipt = bytes && stored.ReceiptSignature = signature && not (isNull (box p)) &&
    p.HostId = keys.HostId && p.OperationId = decision.Record.OperationId && p.ReceiptHash = receiptEnvelopeHash bytes signature &&
    p.Sequence = stored.Head.Sequence && p.PreviousHash = stored.Previous.Hash && p.DecisionSequence = decision.Head.Sequence &&
    p.ServiceGeneration = decision.Record.ServiceGeneration && p.KeyId = peers.ObserverKeyId && storageProofHash p = completion.Completion.ProofHash &&
    withPoint peers.ObserverPublicKey (fun key -> verifyStorageProofForKey peers.ObserverKeyId key (encodeStorageProof p) stored.ProofSignature)

// Unit 16 (contract row 16): management directories whose boundary failed in this process. A failure blocks every
// boundary of that directory for the life of the process, not only the failed instance. A directory is recorded under its
// normalized path, its resolved final path (remaining list item 18) and, when it can be read, its file identity (volume
// serial and file id). A spelling that runs always has the resolved key, so a spelling that opens the same directory (the
// `\\?\` prefix, a local administrative share, a parent junction) maps to a recorded key. The set is per process.
let private failedDirectories = Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase)
let private directoryKey (directory: string) =
    try
        if String.IsNullOrWhiteSpace directory || not (Path.IsPathFullyQualified directory) then directory
        else Path.TrimEndingDirectorySeparator(Path.GetFullPath directory)
    with _ -> directory
let private identityKey (identity: string) = "identity:" + identity
// Remaining list item 18: a key of the path that does not need the directory itself. The `\\?\UNC\` and `\\.\UNC\`
// prefixes become `\\`, a local administrative share (`\\localhost\C$`, `\\127.0.0.1\C$`, `\\<this computer>\C$`) becomes
// its drive, and the deepest existing ancestor is replaced by the final path it opens to (junctions, short names, case and
// a `\\?\` or `\\.\` drive prefix resolved), with the missing components appended. None when no ancestor can be opened
// or its final path is not a drive path (another share name such as `\\[::1]\C$`, a mapped network drive, a drive that
// does not exist); a boundary or session under such a spelling is refused before any dependency is called (`resolved`),
// so every spelling that runs has this key and, within this process, a failure under one blocks the others that open
// the same place. Other processes and restarts are not covered here (see the failed-directory set above).
let private resolvedKey (directory: string) =
    try
        if not (OperatingSystem.IsWindows()) || String.IsNullOrWhiteSpace directory || not (Path.IsPathFullyQualified directory) then None else
        let mutable path = directory.Replace('/', '\\')
        if path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) || path.StartsWith(@"\\.\UNC\", StringComparison.OrdinalIgnoreCase) then path <- @"\\" + path.Substring 8
        if path.StartsWith(@"\\", StringComparison.Ordinal) then
            let parts = path.Substring(2).Split('\\')
            let local = [ "localhost"; "127.0.0.1"; Environment.MachineName ]
            if parts.Length >= 2 && local |> List.exists (fun name -> String.Equals(parts[0], name, StringComparison.OrdinalIgnoreCase)) &&
               parts[1].Length = 2 && Char.IsAsciiLetter parts[1].[0] && parts[1].[1] = '$' then
                path <- string parts[1].[0] + @":\" + String.Join(@"\", parts |> Array.skip 2)
        let full = Path.TrimEndingDirectorySeparator(Path.GetFullPath path)
        let mutable existing = full
        let mutable missing: string list = []
        while not (isNull existing) && not (Directory.Exists existing) do
            missing <- Path.GetFileName existing :: missing
            existing <- Path.GetDirectoryName existing
        if isNull existing then None else
        // Backup semantics, following reparse points, attributes only.
        use handle = createFile(existing, ReadAttributes, ShareAll, 0n, OpenExisting, 0x02000000u, 0n)
        if handle.IsInvalid then None else
        MeasurementHost.WindowsPathObservation.finalPath handle
        |> Option.map (fun resolved -> "resolved:" + Path.TrimEndingDirectorySeparator(List.fold (fun p part -> Path.Combine(p, part)) resolved missing))
    with _ -> None
// The file identity of the plain directory a path opens now; None when it cannot be read (then only the path key applies).
let private pathIdentityKey (directory: string) =
    try
        if not (OperatingSystem.IsWindows()) || String.IsNullOrWhiteSpace directory || not (Path.IsPathFullyQualified directory) then None
        else directoryIdentity directory |> Option.map (fun i -> identityKey (guardIdentityText i.Volume i.IdHigh i.IdLow))
    with _ -> None
// The keys of a path before a guard is held: the normalized path, the resolved path and the identity it opens now.
let private pathKeys (directory: string) =
    directoryKey directory :: Option.toList (resolvedKey directory) @ Option.toList (pathIdentityKey directory)
// Whether the keys hold a resolved key; a spelling without one is refused (review of #310).
let private resolved (keys: string list) = keys |> List.exists (fun key -> not (isNull key) && key.StartsWith("resolved:", StringComparison.Ordinal))
let private directoryFailed (keys: string list) = lock failedDirectories (fun () -> keys |> List.exists (fun key -> not (isNull key) && failedDirectories.Contains key))
let private failDirectory (keys: string list) = lock failedDirectories (fun () -> for key in keys do if not (isNull key) then failedDirectories.Add key |> ignore)

/// Unit 17: the management directory guard and the formal lock held for a whole formal run, from the registry lookup to
/// the last publication. Boundaries built over the session borrow both and do not release them.
/// The session is checked again with `Check`: open, its directory not blocked in this process, the host qualified, the
/// guard matching and the observed management path the held directory. A failed boundary over the session blocks the
/// directory, so the session's checks fail from then on. Opening reads and writes nothing but the lock and the guard.
[<Sealed>]
type FormalSession private (directory: string, qualification: IQualificationSource, guard: ManagementGuard, held: IDisposable, keys: string list) =
    let gate = obj ()
    let mutable closed = false
    member _.Directory = directory
    member internal _.Qualification = qualification
    member internal _.Guard = guard
    member internal _.Lock = held
    member _.Check() = lock gate (fun () -> not closed && not (directoryFailed keys) && qualifiedAt qualification (Some guard))
    /// Blocks the session's directory for the life of the process, as a failed boundary does.
    member internal _.Fail() = failDirectory keys
    static member Open(directory: string, qualification: IQualificationSource) : FormalSession option =
        if not (OperatingSystem.IsWindows()) || isNull (box qualification) || String.IsNullOrWhiteSpace directory || not (Path.IsPathFullyQualified directory) then None else
        let start = pathKeys directory
        if directoryFailed start || not (resolved start) || not (qualifiedAt qualification None) then None else
        match ManagementGuard.Open directory with
        | None -> None
        | Some guard ->
            let keys = start @ [ identityKey guard.IdentityText ]
            let mutable lockHeld: IDisposable = null
            try
                if directoryFailed keys || not (qualifiedAt qualification (Some guard)) then failwith "not qualified"
                lockHeld <- acquireFormal qualification (Path.Combine(directory, AutoInitialization.LockName))
                if isNull lockHeld || not (qualifiedAt qualification (Some guard)) then failwith "not qualified"
                Some(new FormalSession(directory, qualification, guard, lockHeld, keys))
            with _ ->
                if not (isNull lockHeld) then (try lockHeld.Dispose() with _ -> ())
                (guard :> IDisposable).Dispose()
                None
    /// Releases the lock, then the guard.
    interface IDisposable with
        member _.Dispose() = lock gate (fun () ->
            if not closed then
                closed <- true
                try held.Dispose() finally (guard :> IDisposable).Dispose())

/// One process-local boundary over the real components. Under the held management directory and the formal lock it reads
/// the anchor, writes the prepared record, sends the CAS, signs the receipt for the confirmed decision, submits it and
/// checks the completion and its storage proof, and reads the anchor again; the host qualification and the guard are checked
/// again after every step. Any refusal, exception or reentry blocks this boundary and every boundary of the same management
/// directory for the life of the process, and a decision
/// that may have been written stays pending for offline resolution. Only `Applied` is a success: under the lock the anchor
/// read equalled the expected value, so a `NotApplied` decision means another writer and also blocks.
type FormalBoundary(dependencies: FormalDependencies, session: FormalSession option) =
    let gate = obj ()
    let mutable blocked = false
    let mutable active = false
    let valid (s: string) = not (String.IsNullOrWhiteSpace s) && s = s.Trim() && s.Length <= 256
    let key = if isNull (box dependencies) then null else directoryKey dependencies.Directory
    new(dependencies: FormalDependencies) = FormalBoundary(dependencies, None)
    /// Blocks this boundary and its management directory for the life of the process, as a failed request does (unit 17:
    /// a refusal of the anchored chains the boundary advances).
    member internal _.Fail() = lock gate (fun () ->
        blocked <- true
        match session with
        | Some s -> s.Fail()
        | None -> failDirectory (if isNull (box dependencies) then [ key ] else pathKeys dependencies.Directory))
    member _.Execute(request: CasRequest) : Decision option = lock gate (fun () ->
        // The path key, the resolved path, the identity the path opens now and, once held, the identity of the guard.
        let mutable blockKeys = if isNull (box dependencies) then [ key ] else pathKeys dependencies.Directory
        if blocked || directoryFailed blockKeys then
            blocked <- true
            None
        elif active then
            blocked <- true
            failDirectory blockKeys
            None
        else
            active <- true
            let mutable guard: ManagementGuard option = None
            let mutable held: IDisposable = null
            let mutable result = None
            let mutable releaseFailed = false
            let mutable borrowed = false
            try
                let require condition = if blocked || directoryFailed blockKeys || not condition then raise (InvalidOperationException("formal boundary refused"))
                let d = dependencies
                require (not (isNull (box d)) && not (isNull (box request)))
                let keys = d.Runner
                let peers = d.Peers
                require (not (isNull (box keys)) && not (isNull (box peers)) && not (isNull (box d.Qualification)) && not (isNull (box d.Anchor)) &&
                         not (isNull (box d.Prepare)) && not (isNull (box d.Completion)))
                require (not (isNull keys.RunnerKey) && valid keys.HostId && valid keys.InstallId && valid keys.RunnerKeyId && valid keys.RunnerProcess &&
                         valid peers.ServiceKeyId && valid peers.ObserverKeyId)
                require (valid request.OperationId && not (isNull (box request.Expected)) && not (isNull (box request.Next)) &&
                         request.Expected.HostId = keys.HostId && request.Expected.InstallId = keys.InstallId &&
                         request.Next.HostId = keys.HostId && request.Next.InstallId = keys.InstallId)
                require (not (String.IsNullOrWhiteSpace d.Directory) && Path.IsPathFullyQualified d.Directory)
                require (resolved blockKeys)
                let verify () = require (qualifiedAt d.Qualification guard)
                verify ()
                match session with
                | Some s ->
                    // Unit 17: the run's session holds the guard and the lock; the boundary borrows them for this request.
                    require (not (isNull (box s)) && obj.ReferenceEquals(s.Qualification, d.Qualification) && directoryKey s.Directory = key && s.Check())
                    borrowed <- true
                    guard <- Some s.Guard
                | None -> guard <- ManagementGuard.Open d.Directory
                guard |> Option.iter (fun held -> blockKeys <- blockKeys @ [ identityKey held.IdentityText ])
                require guard.IsSome
                verify ()
                held <- if borrowed then session.Value.Lock else acquireFormal d.Qualification (Path.Combine(d.Directory, AutoInitialization.LockName))
                require (not (isNull held))
                verify ()
                require (d.Anchor.Read() = Some request.Expected)
                verify ()
                require (d.Prepare request)
                verify ()
                require (d.Anchor.Decide request = Some Applied)
                verify ()
                let decision = d.Completion.Decision request.OperationId
                require (decision |> Option.exists (fun entry -> not (isNull (box entry)) && decisionOf keys peers request entry))
                let decision = decision.Value
                verify ()
                let receipt: CasReceipt =
                    { HostId = keys.HostId; OperationId = request.OperationId; Decision = "applied"; DecisionSequence = decision.Head.Sequence
                      DecisionHash = decision.Head.Hash; ServiceGeneration = decision.Record.ServiceGeneration; RunnerProcess = keys.RunnerProcess; KeyId = keys.RunnerKeyId }
                let bytes = encodeCasReceipt receipt
                let signature = sign keys.RunnerKey bytes
                let completion = d.Completion.Complete(Array.copy bytes, Array.copy signature)
                require (completion |> Option.exists (fun entry -> not (isNull (box entry)) && completionOf keys peers decision entry))
                let completion = completion.Value
                verify ()
                let stored = d.Completion.Receipt completion.Previous.Sequence
                require (stored |> Option.exists (fun entry -> not (isNull (box entry)) && proofOf keys peers decision bytes signature completion entry))
                verify ()
                require (d.Anchor.Read() = Some request.Next)
                verify ()
                result <- Some Applied
            with _ -> ()
            // A borrowed guard and lock stay with the session. A failure still blocks the directory, which the session's
            // checks see.
            if borrowed then
                held <- null
                guard <- None
            if not (isNull held) then
                try held.Dispose() with _ -> releaseFailed <- true
            guard |> Option.iter (fun g -> try (g :> IDisposable).Dispose() with _ -> releaseFailed <- true)
            active <- false
            if blocked || releaseFailed || result.IsNone then
                blocked <- true
                failDirectory blockKeys
                None
            else result)

/// No qualification, anchor, prepared chain, completion path or keys are configured for formal execution.
let refusingFormal () =
    FormalBoundary({ Directory = ""; Qualification = RefusingQualificationSource(); Anchor = RefusingAnchorStore(); Prepare = (fun _ -> false)
                     Completion = RefusingCompletionPath(); Runner = Unchecked.defaultof<RunnerKeys>; Peers = Unchecked.defaultof<PeerKeys> })
