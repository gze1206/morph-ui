module MeasurementHost.FormalCommand

open System
open System.IO
open System.Security.Cryptography
open FormalRunner
open MeasurementHost.AnchorRecord
open MeasurementHost.AnchorService
open MeasurementHost.CleanupBarrier
open MeasurementHost.CollectionAdapter
open MeasurementHost.FormalAttempt
open MeasurementHost.FormalRun
open MeasurementHost.ProtectedAnchorBoundary

// Unit 17 (contract wiring plan row 17): the formal run command. It joins the run directory stores (unit 1), the file
// barrier ledger (2), the file root registry (3), the isolation boundary (4) and the after checks (5) to FormalRun.attempt,
// under the formal lock and management directory guard (15, 16) held for the whole run. The registry and the barrier are
// anchored in the one real anchor value that binds both heads (unit 14, `hostChainHeadsHash`); every chain advance is one
// CAS through the protected anchor boundary (16) over the real anchor client (6~13). The command runs only with
// GH164_FORMAL_RUN=1 on a host that is not CI. The defaults refuse: no qualification, anchor, contents protection,
// isolation or abort source is configured. The `formal-run` and `formal-resume` commands (item 192, decision 5) call it
// over those defaults; it is not wired into a runner, and `fsharpSeries` stays empty.

/// The explicit opt-in. Any other value, or a CI host, refuses before anything is read.
[<Literal>]
let EnableVariable = "GH164_FORMAL_RUN"

// Variables that mark a CI host. Any non-empty value refuses.
let private ciVariables = [ "CI"; "GITHUB_ACTIONS"; "TF_BUILD" ]

/// True only for GH164_FORMAL_RUN=1 with every CI variable unset or empty.
let enabled (lookup: string -> string) =
    try
        not (isNull (box lookup)) && lookup EnableVariable = "1" && ciVariables |> List.forall (fun name -> String.IsNullOrEmpty(lookup name))
    with _ -> false

type ChainHead = { Sequence: int64; Hash: string }

// The number of record files of a chain directory when they are numbered 0..n-1 without gaps. Other entries (generation
// and operation markers) are left to the stores, which verify the whole chain against the head this command reports.
let private recordCount (directory: string) =
    let names = Directory.GetFiles(directory, "*.record") |> Array.map Path.GetFileName |> Array.sortWith (fun a b -> String.CompareOrdinal(a, b))
    if names.Length = 0 || names |> Array.mapi (fun i name -> name = sprintf "%020d.record" i) |> Array.exists not then None
    else Some names.Length

let private recordPath (directory: string) (sequence: int64) = Path.Combine(directory, sprintf "%020d.record" sequence)

/// The last record of the cleanup barrier chain in a directory; the anchor must bind it.
let internal barrierHead (directory: string) : ChainHead option =
    try
        match recordCount directory with
        | Some count ->
            let record = MeasurementHost.FileBarrierLedger.decode (File.ReadAllBytes(recordPath directory (int64 count - 1L)))
            if record.Sequence = int64 count - 1L then Some { Sequence = record.Sequence; Hash = recordHash record } else None
        | None -> None
    with _ -> None

/// The last record of the root registry chain: the genesis record hash, then the SHA-256 of each stored record's bytes.
let internal registryHead (directory: string) (hostId: string) (installId: string) : ChainHead option =
    try
        match recordCount directory with
        | Some 1 -> Some { Sequence = 0L; Hash = recordHash { Sequence = 0L; PreviousHash = ""; Event = Genesis(Registry, hostId, installId) } }
        | Some count ->
            let bytes = File.ReadAllBytes(recordPath directory (int64 count - 1L))
            Some { Sequence = int64 count - 1L; Hash = Convert.ToHexString(SHA256.HashData bytes).ToLowerInvariant() }
        | None -> None
    with _ -> None

/// The root registry and the cleanup barrier anchored in one anchor value. Each chain store sees its own head; a prepared
/// advance is confirmed by one CAS from the current value to the value binding the new pair of heads, through the boundary
/// over the run's session. The first prepared operation of a store's process generation stays recorded as its owner, as
/// the stores require of a real anchor. Any refusal or a value the anchor does not hold blocks both chains; a refusal
/// also blocks the management directory for the life of the process, as a failed boundary request does.
type HostChains internal (boundary: FormalBoundary, anchor: MeasurementHost.FormalLock.IAnchorStore, hostId: string, installId: string,
                          initial: AnchorState, registry: ChainHead, barrier: ChainHead) =
    let gate = obj ()
    let mutable state = initial
    let mutable registryHead = registry
    let mutable barrierHead = barrier
    let mutable registryOwner: Guid option = None
    let mutable barrierOwner: Guid option = None
    let mutable pending: Guid option = None
    let mutable blocked = false
    let registryGenesis = recordHash { Sequence = 0L; PreviousHash = ""; Event = Genesis(Registry, hostId, installId) }
    let barrierGenesis = recordHash { Sequence = 0L; PreviousHash = ""; Event = Genesis(Barrier, hostId, installId) }
    let bound () =
        not blocked && (try anchor.Read() = Some state with _ -> false) &&
        bindsHostChainHeads state hostId installId registryHead.Sequence registryHead.Hash barrierHead.Sequence barrierHead.Hash
    let barrierView () : Anchor = { InitialSequence = 0L; InitialHash = barrierGenesis; Sequence = barrierHead.Sequence; Hash = barrierHead.Hash; Pending = false }
    let registryView () : MeasurementHost.FileRootRegistry.Head =
        { Host = hostId; Install = installId; InitialHash = registryGenesis; Sequence = registryHead.Sequence; Hash = registryHead.Hash; Pending = false }
    let refuse () =
        blocked <- true
        boundary.Fail()
        false
    let advance (id: Guid) (registryNext: ChainHead) (barrierNext: ChainHead) =
        let next =
            { state with
                Sequence = 1L + registryNext.Sequence + barrierNext.Sequence
                Hash = hostChainHeadsHash hostId installId registryNext.Sequence registryNext.Hash barrierNext.Sequence barrierNext.Hash }
        let request: CasRequest = { OperationId = id.ToString("N"); Expected = state; Next = next }
        if (try boundary.Execute request with _ -> None) = Some MeasurementHost.AnchorContract.Applied then
            state <- next
            registryHead <- registryNext
            barrierHead <- barrierNext
            pending <- None
            true
        else refuse ()
    // An operation is prepared only from the current head, one at a time, by the store generation that owns the chain.
    let prepare (owner: Guid option) (generation: Guid) (id: Guid) (matches: bool) =
        if bound () && pending.IsNone && (owner.IsNone || owner = Some generation) && matches then
            pending <- Some id
            true
        else refuse ()
    /// The anchor still holds the value binding both current heads.
    member _.Bound() = lock gate bound
    member _.Barrier : MeasurementHost.FileBarrierLedger.IBarrierAnchor =
        { new MeasurementHost.FileBarrierLedger.IBarrierAnchor with
            member _.Read() = lock gate (fun () ->
                if bound () then Some { Head = barrierView (); Owner = barrierOwner; HasOperations = barrierOwner.IsSome } else None)
            member _.Prepare(operation) = lock gate (fun () ->
                let record = operation.Record
                let matches =
                    operation.Expected = barrierView () && not (isNull (box record)) &&
                    record.Sequence = barrierHead.Sequence + 1L && record.PreviousHash = barrierHead.Hash
                if prepare barrierOwner operation.Generation operation.Id matches then
                    barrierOwner <- Some operation.Generation
                    true
                else false)
            member _.Confirm(operation) = lock gate (fun () ->
                if bound () && pending = Some operation.Id && barrierOwner = Some operation.Generation && operation.Expected = barrierView () &&
                   operation.Record.Sequence = barrierHead.Sequence + 1L && operation.Record.PreviousHash = barrierHead.Hash then
                    advance operation.Id registryHead { Sequence = operation.Record.Sequence; Hash = recordHash operation.Record }
                else refuse ()) }
    member _.Registry : MeasurementHost.FileRootRegistry.IRegistryAnchor =
        { new MeasurementHost.FileRootRegistry.IRegistryAnchor with
            member _.Read() = lock gate (fun () ->
                if bound () then Some { Head = registryView (); Owner = registryOwner; HasOperations = registryOwner.IsSome } else None)
            member _.Prepare(operation) = lock gate (fun () ->
                let next = operation.Next
                let matches =
                    operation.Expected = registryView () && not (isNull (box next)) &&
                    next = { registryView () with Sequence = registryHead.Sequence + 1L; Hash = next.Hash } && not (isNull next.Hash) && next.Hash.Length = 64
                if prepare registryOwner operation.Generation operation.Id matches then
                    registryOwner <- Some operation.Generation
                    true
                else false)
            member _.Confirm(operation) = lock gate (fun () ->
                if bound () && pending = Some operation.Id && registryOwner = Some operation.Generation && operation.Expected = registryView () &&
                   operation.Next = { registryView () with Sequence = registryHead.Sequence + 1L; Hash = operation.Next.Hash } then
                    advance operation.Id { Sequence = operation.Next.Sequence; Hash = operation.Next.Hash } barrierHead
                else refuse ()) }

/// The series decision inputs of FormalRunner.decide: target valid attempts, maximum attempts and the session limit.
type Series = { Target: int; Maximum: int; Limit: int }

/// What one formal run needs. `Dependencies` are the unit 16 components; `RunRoot` is the run's empty output directory;
/// `Protection` must exclude other writers of the run root while `Register` runs (the default refuses registration); the
/// lease ends with the registration, and the run root's contents are not protected while the children run;
/// `Lookup` is the environment, read for the opt-in and for the children's allowed variables; `Authenticate` authenticates
/// the public registration of the plan (item 192, decision 4) and is called once by every new run and every resume: its
/// result is the only registration run.json records, and None or an exception refuses. `Clock` gives the run's start in UTC.
type Config = {
    Lookup: string -> string
    Dependencies: FormalDependencies
    RunRoot: string
    Protection: string -> IDisposable option
    Boundary: IIsolationBoundary
    Operator: IOperatorStops
    After: IAfterChecks
    Target: MeasurementHost.FormalPublication.Target
    Metrics: string list
    Home: string
    User: string
    Series: Series
    Request: AttemptRequest
    Authenticate: unit -> MeasurementHost.FormalRunRecord.Registration option
    Clock: unit -> DateTime }

type Outcome =
    /// GH164_FORMAL_RUN is not 1, or the host is CI. Nothing was read.
    | Disabled
    /// Refused before any child started: `input` (also a registration `Authenticate` refuses, throws for or returns after
    /// the start, decision 4), `qualification` (the host record, its trust chain or the observation does
    /// not qualify, or the lock or guard is unavailable), `chains`, `anchor`, `barrier`, `aborted` (the operator abort source
    /// reports an abort for the run or cannot rule one out, before the run root is registered), `registry` or `run` (the root
    /// was registered but the in-run re-judgement failed, the start read again could not be recorded, or run.json was not
    /// published durably; the management directory is blocked for the life of the process). `resume` also refuses with
    /// `registry` (the root is not registered for the plan, run and path, or no contents protection) and `resume` (the run
    /// root cannot be read back, its run.json does not hold exactly the registration the resume authenticated, does not hold
    /// exactly the attempts the anchored barrier chain recorded as launched, recover
    /// refuses it, or the run ended, the operator abort source reports an abort or cannot rule one out, or its series
    /// decision starts nothing).
    | Refused of string
    /// The attempts that ran, in order. The last one ends the run when it is not `Recorded`, or the series decision ended.
    /// Both stores closed their process generation (remaining list item 11).
    | Ran of AttemptResult list
    /// The in-run re-judgement failed: the host stopped qualifying, the guard or the observed management path changed,
    /// the anchor no longer holds the value binding both heads, or a failed CAS blocked the management directory. It is
    /// made before each attempt, before each group's active record, in every chain CAS and before each publication; no
    /// child started and nothing was published after it. An exception inside an attempt also ends the run here and blocks
    /// the management directory for the life of the process.
    | QualificationLost of AttemptResult list
    /// Remaining list item 11: the attempts ran, but a store could not close its process generation, or the last attempt
    /// ended as `ResultUnpublished` so neither generation is closed (remaining list item 10); a later process refuses the
    /// chains until an approved offline recovery. The management directory is blocked for this process.
    | Unclosed of AttemptResult list

let private valid (s: string) = not (String.IsNullOrWhiteSpace s) && s = s.Trim() && s.Length <= 256

// The attempts of a registered run, from the attempts its run root already holds: while the series decision allows a start,
// each attempt runs under the in-run re-judgement, and a run that ends normally closes both store generations. The run
// directory files are published with `publish`.
let private runAttempts (publish: string -> string -> byte array -> Publication) (config: Config) (session: FormalSession) (chains: HostChains) (barrierStore: MeasurementHost.FileBarrierLedger.Store)
                        (roots: MeasurementHost.FileRootRegistry.Store) (initial: (int * Attempt) list) : Outcome =
    let request = config.Request
    let ledger = barrierStore :> IBarrierLedger
    // The in-run re-judgement: the session (qualification, guard, observed management path) and the anchor binding.
    let mutable lost = false
    let check () =
        let ok = (try session.Check() with _ -> false) && (try chains.Bound() with _ -> false)
        if not ok then lost <- true
        ok
    let store = MeasurementHost.FileAttemptStore.Store(config.RunRoot, request.RunId, publish)
    let results =
        { new IResultStore with
            member _.PublishSamples(cache, number, bytes) = if check () then (store :> IResultStore).PublishSamples(cache, number, bytes) else Failed
            member _.PublishEvidence(cache, number, bytes) = if check () then (store :> IResultStore).PublishEvidence(cache, number, bytes) else Failed }
    let stops =
        { new IStopStore with
            member _.Recorded runId = not (check ()) || (store :> IStopStore).Recorded runId
            member _.PublishStop bytes = if check () then (store :> IStopStore).PublishStop bytes else Failed }
    // A lost qualification halts the attempt before the next group's active record is written, as an abort does; the
    // outcome reports it as a lost qualification, not as an operator abort. The abort source is read first, so the
    // check is the last read before the record. The record's CAS is the last re-judgement before the launch: the
    // boundary checks again after every step, and the ledger reads the anchor binding again before it reports Durable.
    let operator =
        { new IOperatorStops with
            member _.Aborted runId = config.Operator.Aborted runId || not (check ()) }
    let publisher = { Results = results; After = config.After; Target = config.Target; Metrics = config.Metrics; Home = config.Home; User = config.User }
    // A boundary failure inside a chain advance blocks the directory, which the session check sees here. A run that
    // ends normally closes the process generation of both stores (remaining list item 11), so a later process can use
    // the chains; a generation that does not close stays open and fences later processes, and blocks this process. A run
    // whose last attempt did not publish its results ends without closing: the samples or evidence may have reached the run
    // root although the publication was not durable, and a later resume would count such an attempt as complete.
    let ended (results: AttemptResult list) =
        if lost || not (check ()) then QualificationLost(List.rev results)
        else
        let unpublished = match results with ResultUnpublished _ :: _ -> true | _ -> false
        if not unpublished && (try roots.Close() with _ -> false) && (try barrierStore.Close() with _ -> false) then Ran(List.rev results)
        else
            session.Fail()
            Unclosed(List.rev results)
    // The attempts so far, for the outcome of an exception.
    let mutable sofar: AttemptResult list = []
    let rec loop (attempts: (int * Attempt) list) (results: AttemptResult list) =
        if not (check ()) then ended results else
        match recover request.PlanId request.RunId request.Cache attempts None false false false false with
        | Error _ -> ended results
        | Ok recovered ->
            // The limit counts the attempts this call starts (item 192, decision 5).
            match mayStart config.Series.Target config.Series.Maximum (max 0 (config.Series.Limit - results.Length)) recovered with
            | None -> ended results
            | Some permit ->
                let next = { request with Attempt = recovered.NextAttempt }
                let result = attempt ledger (store :> IAttemptStore) stops operator config.Boundary config.Lookup publisher permit next
                sofar <- result :: results
                match result with
                | Recorded(_, evidence) ->
                    loop (attempts @ [ recovered.NextAttempt, { Marker = true; Samples = true; Evidence = Some evidence } ]) (result :: results)
                | _ -> ended (result :: results)
    // Fail closed: an exception blocks the management directory, so no later run of this process starts on it.
    try loop initial []
    with _ ->
        session.Fail()
        QualificationLost(List.rev sofar)

// The input checks execute and resume share: the dependencies, the host-specific privacy inputs, a fully qualified run root,
// a request the attempt and the run directory store accept, a public identity, and a series decision that would start an
// attempt of a new run.
let private inputValid (config: Config) =
    let d = config.Dependencies
    let request = config.Request
    not (isNull (box d) || isNull (box d.Runner) || isNull (box d.Peers) || isNull (box d.Anchor) || isNull (box d.Qualification) || isNull (box request) ||
         isNull (box config.Boundary) || isNull (box config.Operator) || isNull (box config.After) || isNull (box config.Protection) ||
         not (valid d.Runner.HostId && valid d.Runner.InstallId) || not (valid config.Home && valid config.User) || String.IsNullOrWhiteSpace config.RunRoot || not (Path.IsPathFullyQualified config.RunRoot) ||
         request.Attempt <> 0 ||
         // A request the attempt or the run directory store would refuse is refused before the run root is registered.
         not (try (requestOrder config.Lookup request).IsSome && MeasurementHost.FileAttemptStore.validRun request.RunId with _ -> false) ||
         // The attempt's identity privacy check and the series decision for a new run are also judged before registration.
         not (try MeasurementHost.FormalPublication.identityPublic config.Home config.User ([ request.PlanId; request.RunId; request.Cache ] @ request.Groups @ config.Metrics) with _ -> false) ||
         not (try decide config.Series.Target config.Series.Maximum config.Series.Limit [] None = Ok StartNext with _ -> false))

// The part execute and resume share after the input checks: opens the session, checks that the anchor binds the local
// registry and barrier heads, inspects the barrier, and gives the session, the chains, the barrier store and the root
// registry to `action` when the barrier is structurally resolved.
let private withChains (config: Config) (action: FormalSession -> HostChains -> MeasurementHost.FileBarrierLedger.Store -> MeasurementHost.FileRootRegistry.Store -> Outcome) : Outcome =
    let d = config.Dependencies
    match FormalSession.Open(d.Directory, d.Qualification) with
    | None -> Refused "qualification"
    | Some session ->
    use _ = session
    let hostId, installId = d.Runner.HostId, d.Runner.InstallId
    let registryDirectory = Path.Combine(d.Directory, MeasurementHost.AutoInitialization.RegistryDirectory)
    let barrierDirectory = Path.Combine(d.Directory, MeasurementHost.AutoInitialization.BarrierDirectory)
    match (try d.Anchor.Read() with _ -> None), registryHead registryDirectory hostId installId, barrierHead barrierDirectory with
    | Some state, Some registry, Some barrier ->
        if not (bindsHostChainHeads state hostId installId registry.Sequence registry.Hash barrier.Sequence barrier.Hash) then Refused "anchor" else
        let chains = HostChains(FormalBoundary(d, Some session), d.Anchor, hostId, installId, state, registry, barrier)
        let barrierStore = MeasurementHost.FileBarrierLedger.Store(barrierDirectory, chains.Barrier, MeasurementHost.FilePublication.Publish)
        let ledger = barrierStore :> IBarrierLedger
        match (try ledger.Inspect() with _ -> None) with
        | Some StructurallyResolved ->
            let roots = MeasurementHost.FileRootRegistry.createWithProtection config.RunRoot registryDirectory chains.Registry config.Protection
            action session chains barrierStore roots
        | _ -> Refused "barrier"
    | _ -> Refused "chains"

/// Runs a new formal run: refuses unless enabled, then opens the session, checks that the anchor binds the local registry
/// and barrier heads, inspects the barrier, registers the run root and runs attempts while the series decision is StartNext.
/// Only a run whose root is not yet registered is started; `resume` continues a registered one.
let internal executeWith (publish: string -> string -> byte array -> Publication) (config: Config) : Outcome =
    if isNull (box config) || not (enabled config.Lookup) then Disabled else
    let request = config.Request
    if not (inputValid config) then Refused "input" else
    // Decision 4: the registration is authenticated once for the new run, before anything is registered.
    match (try config.Authenticate() with _ -> None) with
    | None -> Refused "input"
    | Some registration ->
    // The run.json bytes for a start read from the clock now, truncated to milliseconds; None when run.json cannot hold them.
    let recordNow () =
        try
            let now = config.Clock()
            MeasurementHost.FormalRunRecord.bytes
                { MeasurementHost.FormalRunRecord.RunRecord.PlanId = request.PlanId; RunId = request.RunId; Registration = registration
                  StartedUtc = DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerMillisecond, now.Kind) }
        with _ -> None
    // The registration and a start read from the clock before registration must fit run.json, so a comment at or after
    // the host clock is refused here and not after the run root is registered.
    if (recordNow ()).IsNone then Refused "input"
    else
    withChains config (fun session chains barrierStore roots ->
        // Remaining list item 7: an abort for the run, or a source that cannot rule one out, refuses before the root is
        // registered, so an aborted run leaves no registration, anchor advance or run root files.
        if (try config.Operator.Aborted request.RunId with _ -> true) then Refused "aborted" else
        if not (session.Check()) then Refused "qualification"
        elif not (try roots.Register(request.PlanId, request.RunId, config.RunRoot) with _ -> false) then Refused "registry"
        else
        let check () = (try session.Check() with _ -> false) && (try chains.Bound() with _ -> false)
        // run.json is published once, after the registration and before anything else in the run root. The start is read
        // from the clock again, so a clock that moved back since the check before registration still refuses here.
        let published =
            match recordNow () with
            | Some bytes -> check () && (try publish config.RunRoot MeasurementHost.FormalRunRecord.FileName bytes = Durable with _ -> false)
            | None -> false
        if not published then
            session.Fail()
            Refused "run"
        else
        let created =
            try
                for cache in [ "cold"; "warm" ] do Directory.CreateDirectory(Path.Combine(config.RunRoot, cache)) |> ignore
                true
            with _ -> false
        if not created then Refused "registry"
        else runAttempts publish config session chains barrierStore roots [])

/// No qualification, anchor, keys, contents protection, isolation or abort source: the command refuses.
let refusingDependencies () : FormalDependencies =
    { Directory = ""; Qualification = MeasurementHost.FormalLock.RefusingQualificationSource(); Anchor = MeasurementHost.FormalLock.RefusingAnchorStore()
      Prepare = (fun _ -> false); Completion = RefusingCompletionPath(); Runner = Unchecked.defaultof<RunnerKeys>; Peers = Unchecked.defaultof<PeerKeys> }

let defaultConfig (runRoot: string) (request: AttemptRequest) : Config =
    { Lookup = Environment.GetEnvironmentVariable
      Dependencies = refusingDependencies ()
      RunRoot = runRoot; Protection = (fun _ -> None); Boundary = defaultBoundary (); Operator = defaultOperatorStops (); After = defaultAfter ()
      Target = { Engine = "threejs"; Workload = request.Collection.Workload; Stage = "display"; Warmup = request.Collection.Warmup; Fixed = None }
      Metrics = []; Home = ""; User = ""; Series = { Target = 1; Maximum = 1; Limit = 0 }; Request = request
      Authenticate = (fun () -> None); Clock = (fun () -> DateTime.UtcNow) }

/// Runs a new formal run with run.json published without replacement.
let execute (config: Config) : Outcome = executeWith MeasurementHost.FilePublication.Publish config

// Remaining list item 10: reads a file of at most `limit` bytes; a larger file, a directory or a reparse point is refused.
// It reads at most one byte past the bound from one open stream, so a file that grows after it was opened is also refused
// without reading more.
let internal readBounded (limit: int) (path: string) =
    if (File.GetAttributes(path) &&& (FileAttributes.Directory ||| FileAttributes.ReparsePoint)) <> enum 0 then failwith "unreadable file"
    use stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
    let buffer = Array.zeroCreate<byte> (limit + 1)
    let mutable total = 0
    let mutable reading = true
    while reading && total < buffer.Length do
        let count = stream.Read(buffer, total, buffer.Length - total)
        if count = 0 then reading <- false else total <- total + count
    if total > limit then failwith "unreadable file"
    Array.sub buffer 0 total

// The attempt number of a run directory file name `<n>.start.json`, `.samples.json` or `.evidence.json`, written without
// leading zeros as the attempt store writes it, and the suffix.
let private attemptFile (name: string) =
    [ ".start.json"; ".samples.json"; ".evidence.json" ]
    |> List.tryPick (fun suffix ->
        if not (name.EndsWith(suffix, StringComparison.Ordinal)) then None else
        let number = name.Substring(0, name.Length - suffix.Length)
        match Int32.TryParse(number, Globalization.NumberStyles.None, Globalization.CultureInfo.InvariantCulture) with
        | true, value when value >= 0 && value <= 9999 && string value = number -> Some(value, suffix)
        | _ -> None)

/// Remaining list item 10: what a registered run root holds for the resumed series, read back. The run root may hold only
/// run.json, the `cold` and `warm` directories and an optional run.stopped.json. run.json must be the canonical record of
/// the request's plan and run with `registration`, the registration the resume authenticated. The resumed series'
/// directory may hold only start markers, samples and evidence; the other series' directory must be empty. A start marker must be the canonical marker of its
/// attempt. An attempt's evidence counts only with its samples, and only when it passes the evidence contract for the
/// attempt and the public check; recover refuses an attempt without it, unless it is the last attempt of an ended run and
/// holds only its marker. The stop record, when present, must be a canonical v1 or v3 record; any such record ends the
/// run, so its plan and run are not compared. None refuses.
let internal readRun (config: Config) (registration: MeasurementHost.FormalRunRecord.Registration) : ((int * Attempt) list * StopReason list) option =
    try
        let request = config.Request
        let root = config.RunRoot
        let entries = Directory.GetFileSystemEntries(root) |> Array.map Path.GetFileName |> Array.sort
        let stopName = "run.stopped.json"
        let allowed = [| "cold"; MeasurementHost.FormalRunRecord.FileName; "warm" |]
        if entries <> allowed && entries <> Array.sort (Array.append allowed [| stopName |]) then None else
        let caches = [ "cold"; "warm" ] |> List.map (fun cache -> cache, Path.Combine(root, cache))
        if caches |> List.exists (fun (_, path) -> (File.GetAttributes(path) &&& (FileAttributes.Directory ||| FileAttributes.ReparsePoint)) <> FileAttributes.Directory) then None else
        let record = MeasurementHost.FormalRunRecord.parse (readBounded MeasurementHost.FormalRunRecord.MaxBytes (Path.Combine(root, MeasurementHost.FormalRunRecord.FileName)))
        match record with
        | Some r when r.PlanId = request.PlanId && r.RunId = request.RunId && r.Registration = registration ->
            let automatic =
                if Array.contains stopName entries then
                    match MeasurementHost.FormalPublication.parseStopRecord (readBounded (64 * 1024) (Path.Combine(root, stopName))) with
                    | Ok stop -> Some stop.Reasons
                    | _ -> None
                else Some []
            let other = caches |> List.find (fun (cache, _) -> cache <> request.Cache) |> snd
            let directory = Path.Combine(root, request.Cache)
            let names = Directory.GetFileSystemEntries(directory) |> Array.map Path.GetFileName
            let files = names |> Array.map (fun name -> name, attemptFile name)
            if automatic.IsNone || not (Directory.GetFileSystemEntries(other) |> Array.isEmpty) || files |> Array.exists (fun (_, parsed) -> parsed.IsNone) then None else
            let present = files |> Array.choose snd |> Set.ofArray
            let read number suffix = readBounded (1024 * 1024) (Path.Combine(directory, string number + suffix))
            let publicBytes bytes = (try FormalEvidence.inspectPublic config.Home config.User bytes with _ -> FormalEvidence.Hold) = FormalEvidence.Public
            let attempts =
                present |> Set.map fst |> Set.toList |> List.map (fun number ->
                    let has suffix = present.Contains((number, suffix))
                    // The marker must be the bytes the attempt writes for this request and attempt at its recorded start.
                    let marker =
                        has ".start.json" &&
                        (let bytes = read number ".start.json"
                         use document = Text.Json.JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
                         let started =
                             DateTimeOffset.ParseExact(document.RootElement.GetProperty("startedUtc").GetString(), "yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
                                                       Globalization.CultureInfo.InvariantCulture, Globalization.DateTimeStyles.AssumeUniversal ||| Globalization.DateTimeStyles.AdjustToUniversal)
                         markerBytes { request with Attempt = number } started = bytes)
                    if not marker then failwith "invalid marker"
                    // Evidence that fails the contract or the public check, or samples alone, give an attempt recover
                    // refuses. Evidence without samples is not read, so the attempt counts as its marker alone: an unfinished
                    // attempt, which recover allows only as the last attempt of an ended run, and an ended run is refused.
                    let samples = has ".samples.json"
                    let evidence =
                        if not (samples && has ".evidence.json") then None else
                        let sampleBytes, evidenceBytes = read number ".samples.json", read number ".evidence.json"
                        let plan: FormalEvidence.Plan =
                            { PlanId = request.PlanId; RunId = request.RunId; Cache = request.Cache; Attempt = number; Groups = request.Groups
                              Metrics = config.Metrics; Fixed = config.Target.Fixed.IsSome }
                        match FormalEvidence.validate plan sampleBytes evidenceBytes with
                        | Ok value when publicBytes sampleBytes && publicBytes evidenceBytes -> Some value
                        | _ -> None
                    number, { Marker = true; Samples = samples; Evidence = evidence })
            Some(attempts, automatic.Value)
        | _ -> None
    with _ -> None

/// Remaining list item 10: resumes a registered run. It makes the input, session, anchor and barrier checks of execute,
/// then requires the run root in the registry for the same plan, run and path with a matching identity, and reads the run
/// root back while the registry holds the identity and the contents protection is held (`readRun`). The run root must hold
/// exactly the attempt numbers the anchored barrier chain recorded as launched. The attempts, the stop record and the
/// operator abort source go to recover. A run root with other attempt numbers, a run that recover refuses, that is
/// complete, stopped or aborted, or whose series decision starts nothing, is refused before any child as `resume`. Otherwise attempts continue from the
/// next attempt number as in execute; nothing is registered and run.json is not written. An attempt that crashed leaves
/// an unresolved barrier record and is refused at `barrier`.
let internal resumeWith (publish: string -> string -> byte array -> Publication) (config: Config) : Outcome =
    if isNull (box config) || not (enabled config.Lookup) then Disabled else
    if not (inputValid config) then Refused "input" else
    // Decision 4: a resume authenticates the registration again; run.json must hold exactly the authenticated registration.
    match (try config.Authenticate() with _ -> None) with
    | None -> Refused "input"
    | Some registration ->
    let request = config.Request
    withChains config (fun session chains barrierStore roots ->
        // An abort source that cannot rule out an abort counts as an abort.
        let aborted = try config.Operator.Aborted request.RunId with _ -> true
        let mutable read = None
        let registered =
            try
                roots.WithRoot(request.PlanId, request.RunId, config.RunRoot, fun () ->
                    match config.Protection config.RunRoot with
                    | Some protection when not (isNull protection) ->
                        use _ = protection
                        read <- readRun config registration
                        true
                    | _ -> false)
            with _ -> false
        if not (session.Check()) then Refused "qualification"
        elif not registered then Refused "registry"
        else
        // The run root must hold exactly the attempts the anchored barrier chain recorded as launched: an attempt whose files
        // were removed, or files of an attempt that never launched, refuse, so no attempt number runs twice. The chain was
        // verified against the anchor when the barrier was inspected.
        let anchored = try barrierStore.ActiveAttempts(request.PlanId, request.RunId, request.Cache) with _ -> None
        match read with
        | Some(attempts, automatic) when anchored = Some(attempts |> List.map fst |> Set.ofList) ->
            match recoverReasons request.PlanId request.RunId request.Cache attempts automatic aborted false false false with
            | Ok recovered when (mayStart config.Series.Target config.Series.Maximum config.Series.Limit recovered).IsSome ->
                runAttempts publish config session chains barrierStore roots attempts
            | _ -> Refused "resume"
        | _ -> Refused "resume")

/// Resumes a registered run with the run directory files published without replacement.
let resume (config: Config) : Outcome = resumeWith MeasurementHost.FilePublication.Publish config

/// One series of a formal plan: its cache, warm-up count and decision inputs.
type PlanSeries = { Cache: string; Warmup: int; ValidTarget: int; MaxAttempts: int }

/// Remaining list item 9: what a validated formal plan file (gh164-fsharp-formal-v1) fixes for one of its registered runs.
/// `PlanId` is the SHA-256 of the plan bytes; the hashes are the plan's provenance fields for the collector, Node, the JS
/// Playwright entry point and the browser executable; `Inputs` is the plan's fixed input list of repository paths.
type PlanRun = {
    PlanId: string; RunId: string; Commit: string; BrowserVersion: string; Workload: string
    Groups: string list; Metrics: string list; TimeoutMs: int; Series: PlanSeries list; Inputs: (string * string) list
    CollectorSha256: string; NodeSha256: string; PlaywrightSha256: string; BrowserSha256: string }

/// The host side of a run: the source checkout the inputs are relative to, the absolute paths of the collector and its
/// runtimes, the run root, and the number of attempts this call may start.
type LocalRun = { Source: string; Node: string; Collector: string; Browser: string; Playwright: string; RunRoot: string; Limit: int }

/// The fixed input checks of a plan run: the plan's inputs, relative to the source checkout at the plan commit, and its
/// collector, Node, Playwright and browser hashes for the local files. The browser DLL is not among them; the approval
/// mapping checks it (item 192, decision 5). Throws for local paths or plan values the checks refuse.
let internal fixedInputChecks (plan: PlanRun) (local: LocalRun) : IAfterChecks =
    let external =
        [| local.Collector, plan.CollectorSha256; local.Node, plan.NodeSha256; local.Playwright, plan.PlaywrightSha256; local.Browser, plan.BrowserSha256 |]
    MeasurementHost.FixedInputChecks.FixedInputChecks(local.Source, plan.Commit, Array.ofList plan.Inputs, external, [||]) :> IAfterChecks

/// The configuration of one series of a plan run. The plan gives the request, the series decision inputs, the collector
/// target, the metric names and the fixed input checks (the plan's inputs, and its collector, Node, Playwright and browser
/// hashes for the local files); `authenticate` is the registration source (decision 4) whose result run.json records.
/// Everything else (the environment, the dependencies, the contents protection, the isolation boundary, the abort source, the isolation after
/// check, the privacy inputs and the clock) comes from `injected`. None for a cache the plan has no series for, or local
/// paths the fixed input checks refuse.
let planConfig (plan: PlanRun) (cache: string) (local: LocalRun) (authenticate: unit -> MeasurementHost.FormalRunRecord.Registration option) (injected: Config) : Config option =
    try
        if isNull (box plan) || isNull (box local) || isNull (box injected) || isNull (box injected.After) then None else
        match plan.Series |> List.filter (fun s -> s.Cache = cache) with
        | [ series ] ->
            let fixedChecks = fixedInputChecks plan local
            let isolation = injected.After
            let after =
                { new IAfterChecks with
                    member _.IsolationAfter() = isolation.IsolationAfter()
                    member _.FixedAfter() = fixedChecks.FixedAfter() }
            let collection: Request =
                { Node = local.Node; Collector = local.Collector; Browser = local.Browser; Playwright = local.Playwright
                  Workload = plan.Workload; Warmup = series.Warmup; WorkingDirectory = local.Source; TimeoutMs = plan.TimeoutMs }
            Some
                { injected with
                    RunRoot = local.RunRoot
                    After = after
                    Target = { Engine = "threejs"; Workload = plan.Workload; Stage = "display"; Warmup = series.Warmup; Fixed = Some { SourceCommit = plan.Commit; Browser = plan.BrowserVersion } }
                    Metrics = plan.Metrics
                    Series = { Target = series.ValidTarget; Maximum = series.MaxAttempts; Limit = local.Limit }
                    Request = { PlanId = plan.PlanId; RunId = plan.RunId; Cache = cache; Attempt = 0; Groups = plan.Groups; Collection = collection }
                    Authenticate = authenticate }
        | _ -> None
    with _ -> None
