module MeasurementHost.FileRootRegistry

open System
open System.Collections.Concurrent
open System.IO
open System.Security.Cryptography
open System.Runtime.InteropServices
open System.Text
open System.Text.Json
open Microsoft.Win32.SafeHandles
open MeasurementHost.RootObservation
open MeasurementHost.FormalAttempt

type Root = { Plan: string; Run: string; Path: string; Identity: string; Ancestors: string list; CreatedUtcTicks: int64 }
type Stored = { Sequence: int64; PreviousHash: string; Root: Root }
type Head = { Host: string; Install: string; InitialHash: string; Sequence: int64; Hash: string; Pending: bool }
type AnchorView = { Head: Head; Owner: Guid option; HasOperations: bool }
type Operation = { Generation: Guid; Id: Guid; Expected: Head; Next: Head }
// An implementation must retain operation generations and bind confirmation to the exact prepared transition.
// Confirmation requires the protected anchor protocol's final completion evidence; the service is not implemented here.
type IRegistryAnchor =
    abstract Read: unit -> AnchorView option
    abstract Prepare: Operation -> bool
    abstract Confirm: Operation -> bool

type RefusingAnchor() =
    interface IRegistryAnchor with
        member _.Read() = None
        member _.Prepare(_) = false
        member _.Confirm(_) = false

type internal Observation = { Identity: string; Ancestors: string list; Lease: IDisposable }

let private pathTextValid (path: string) =
    not (String.IsNullOrWhiteSpace path) &&
    not (path.Split([| '/'; '\\' |]) |> Array.exists (fun part -> part = ".." || (part <> "." && (part.EndsWith(".") || part.EndsWith(" ")))))

[<DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)>]
extern SafeFileHandle private openDirectory(string path, uint32 access, uint32 share, nativeint security, uint32 creation, uint32 flags, nativeint templateHandle)
[<DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)>]
extern uint32 private finalPath(SafeFileHandle handle, StringBuilder path, uint32 length, uint32 flags)
[<DllImport("kernel32.dll", EntryPoint = "GetLongPathNameW", CharSet = CharSet.Unicode, SetLastError = true)>]
extern uint32 private longPath(string path, StringBuilder result, uint32 length)

let private longSpellingMatches (path: string) =
    let buffer = StringBuilder(32768)
    let length = longPath(path, buffer, uint32 buffer.Capacity)
    length > 0u && length < uint32 buffer.Capacity && String.Equals(buffer.ToString().TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)

let internal observeWindows (path: string) : Observation option =
    let handles = ResizeArray<SafeFileHandle>()
    let dispose () = for handle in Seq.rev handles do handle.Dispose()
    try
        let full = Path.GetFullPath(path)
        if not (pathTextValid path) || not (OperatingSystem.IsWindows()) || full.Length < 3 || not (Char.IsAsciiLetter full[0]) || full[1] <> ':' || full[2] <> '\\' then None
        else
            let parts = full.Substring(3).Split('\\', StringSplitOptions.RemoveEmptyEntries)
            if parts |> Array.exists (fun p -> p = "." || p = ".." || p.EndsWith(".") || p.EndsWith(" ") || p.Contains(':')) then None
            else
                let paths = Array.scan (fun parent part -> Path.Combine(parent, part)) (full.Substring(0, 3)) parts
                let ids = ResizeArray<string>()
                for current in paths do
                    let handle = openDirectory(current, 0x80000000u, 1u, 0n, 3u, 0x02200000u, 0n)
                    if handle.IsInvalid then handle.Dispose(); failwith "directory open failed"
                    handles.Add(handle)
                    let identity = RootObservation.observe handle |> Option.defaultWith (fun () -> failwith "identity unavailable")
                    if not (longSpellingMatches current) then failwith "short path alias"
                    let buffer = StringBuilder(32768)
                    let length = finalPath(handle, buffer, uint32 buffer.Capacity, 0u)
                    if length = 0u || length >= uint32 buffer.Capacity then failwith "final path unavailable"
                    let actual = buffer.ToString()
                    if not (actual.StartsWith(@"\\?\", StringComparison.Ordinal)) || not (String.Equals(actual.Substring(4).TrimEnd('\\'), current.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) then failwith "path alias"
                    ids.Add(sprintf "%016x:%016x:%016x" identity.Volume identity.IdHigh identity.IdLow)
                if (ids |> Set.ofSeq |> Set.count) <> ids.Count then failwith "duplicate identity"
                Some { Identity = ids[ids.Count - 1]; Ancestors = ids |> Seq.take (ids.Count - 1) |> Seq.toList; Lease = { new IDisposable with member _.Dispose() = dispose() } }
    with _ -> dispose(); None

type Store internal (directory: string, anchor: IRegistryAnchor, observe: string -> Observation option, publish: string -> string -> byte array -> Publication, ?repositoryRoot: string, ?protectContents: string -> IDisposable option, ?generation: Guid) =
    static let processGeneration = Guid.NewGuid()
    static let failedDirectories = ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase)
    let gate = obj()
    let protectContents = defaultArg protectContents (fun _ -> None)
    // A test stands in for a later process with another generation; production uses the process generation.
    let generation = defaultArg generation processGeneration
    let generationName = ".registry-generation-" + generation.ToString("N")
    let closedName = generationName + ".closed"
    let mutable blocked = false
    let mutable marked = false
    let directoryKey = Path.GetFullPath(directory)
    let block () = blocked <- true; failedDirectories.TryAdd(directoryKey, 0uy) |> ignore
    let name sequence = sprintf "%020d.record" sequence
    let resolvePath (path: string) =
        let absolute =
            if Path.IsPathFullyQualified(path) then path
            else
                match repositoryRoot with
                | Some root when Path.IsPathFullyQualified(root) && not (Path.IsPathRooted(path)) -> Path.Combine(Path.GetFullPath(root), path)
                | _ -> invalidArg "path" "a relative path requires an absolute repository root"
        if OperatingSystem.IsWindows() && (absolute.Length < 3 || not (Char.IsAsciiLetter absolute[0]) || absolute[1] <> ':' || (absolute[2] <> '\\' && absolute[2] <> '/') || not (longSpellingMatches (absolute.Replace('/', '\\')))) then invalidArg "path" "ambiguous Windows path"
        if Path.IsPathFullyQualified(path) then Path.GetFullPath(path)
        else Path.GetFullPath(path, repositoryRoot.Value)
    let hash (bytes: byte array) = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()
    let textValid (value: string) =
        not (String.IsNullOrWhiteSpace value) && value = value.Trim() && value.Length <= 256 &&
        (try UTF8Encoding(false, true).GetByteCount(value) |> ignore; true with :? EncoderFallbackException -> false)
    let rootValid (root: Root) =
        not (isNull (box root)) && textValid root.Plan && textValid root.Run && textValid root.Identity &&
        not (String.IsNullOrWhiteSpace root.Path) && Path.IsPathFullyQualified(root.Path) &&
        String.Equals(root.Path, Path.GetFullPath(root.Path), StringComparison.OrdinalIgnoreCase) &&
        not (isNull (box root.Ancestors)) && List.forall textValid root.Ancestors &&
        (Set.ofList root.Ancestors |> Set.count) = root.Ancestors.Length && not (List.contains root.Identity root.Ancestors) && root.CreatedUtcTicks > 0L
    let overlaps (a: Root) (b: Root) =
        (a.Plan = b.Plan && a.Run = b.Run) || a.Identity = b.Identity ||
        List.contains a.Identity b.Ancestors || List.contains b.Identity a.Ancestors ||
        String.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase) ||
        a.Path.StartsWith(b.Path.TrimEnd(Path.DirectorySeparatorChar) + string Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
        b.Path.StartsWith(a.Path.TrimEnd(Path.DirectorySeparatorChar) + string Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
    let read activeOperation =
        let leases = ResizeArray<IDisposable>()
        let dispose () = for lease in Seq.rev leases do lease.Dispose()
        try
            match anchor.Read() with
            | Some view when not blocked && not (failedDirectories.ContainsKey directoryKey) && view.HasOperations = view.Owner.IsSome && (not view.HasOperations || view.Owner = Some generation) && not view.Head.Pending && view.Head.Sequence >= 0L ->
                let head = view.Head
                let genesis: MeasurementHost.CleanupBarrier.Record = { Sequence = 0L; PreviousHash = ""; Event = MeasurementHost.CleanupBarrier.Genesis(MeasurementHost.CleanupBarrier.Registry, head.Host, head.Install) }
                if not (textValid head.Host && textValid head.Install) || MeasurementHost.CleanupBarrier.recordHash genesis <> head.InitialHash then failwith "invalid initial anchor"
                let mutable previous = head.InitialHash
                let roots = ResizeArray<Root>()
                let allEntries = Directory.GetFileSystemEntries(directory)
                for path in allEntries do
                    if File.GetAttributes(path) &&& (FileAttributes.Directory ||| FileAttributes.ReparsePoint) <> enum 0 then failwith "invalid entry"
                let activeMarkers = allEntries |> Array.filter (fun path -> activeOperation = Some (Path.GetFileName path))
                if activeMarkers.Length <> (if activeOperation.IsSome then 1 else 0) then failwith "operation marker missing"
                if activeMarkers.Length = 1 && (FileInfo(activeMarkers[0]).Length <> 1L || File.ReadAllBytes(activeMarkers[0]) <> [| 1uy |]) then failwith "invalid operation marker"
                let entries = allEntries |> Array.filter (fun path -> activeOperation <> Some (Path.GetFileName path))
                let genesisBytes = MeasurementHost.FileBarrierLedger.bytes genesis
                let genesisPath = Path.Combine(directory, name 0L)
                if FileInfo(genesisPath).Length <> int64 genesisBytes.Length || File.ReadAllBytes(genesisPath) <> genesisBytes then failwith "invalid initial record"
                let markers = entries |> Array.filter (fun path -> Path.GetFileName(path) = generationName)
                if markers.Length <> (if view.HasOperations then 1 else 0) then failwith "generation mismatch"
                if markers.Length = 1 && (FileInfo(markers[0]).Length <> 1L || File.ReadAllBytes(markers[0]) <> [| 1uy |]) then failwith "invalid marker"
                // Remaining list item 11: markers of earlier generations, each with the closing file of a closed generation.
                // A closed generation of this process is not used again: its marker is present while a new anchor view holds no
                // operation for it (the generation check above), and its closing file is not an earlier generation's.
                let isMarker (fileName: string) = fileName <> generationName && MeasurementHost.FileBarrierLedger.generationMarker ".registry-generation-" fileName
                let earlier = entries |> Array.filter (fun path -> isMarker (Path.GetFileName path))
                let closings =
                    entries |> Array.filter (fun path ->
                        let fileName = Path.GetFileName path
                        fileName.EndsWith(".closed", StringComparison.Ordinal) && isMarker (fileName.Substring(0, fileName.Length - ".closed".Length)))
                for closing in closings do
                    if not (File.Exists(closing.Substring(0, closing.Length - ".closed".Length))) then failwith "closing file without marker"
                for marker in earlier do
                    if FileInfo(marker).Length <> 1L || File.ReadAllBytes(marker) <> [| 1uy |] then failwith "invalid marker"
                    if not (File.Exists(marker + ".closed")) then failwith "open generation"
                let closingTexts = closings |> Array.map (fun path ->
                    let fileName = Path.GetFileName path
                    fileName.Substring(".registry-generation-".Length, fileName.Length - ".registry-generation-".Length - ".closed".Length), MeasurementHost.FileBarrierLedger.readSmall path)
                if int64 (entries.Length - markers.Length - earlier.Length - closings.Length) <> head.Sequence + 1L then failwith "unexpected files"
                let heads = ResizeArray<int64 * string>([ 0L, head.InitialHash ])
                for sequence in 1L .. head.Sequence do
                    let recordPath = Path.Combine(directory, name sequence)
                    if FileInfo(recordPath).Length > 16384L then failwith "record too large"
                    let bytes = File.ReadAllBytes(recordPath)
                    let record = JsonSerializer.Deserialize<Stored>(bytes)
                    if record.Sequence <> sequence || record.PreviousHash <> previous || JsonSerializer.SerializeToUtf8Bytes(record) <> bytes || not (rootValid record.Root) || (roots |> Seq.exists (overlaps record.Root)) then failwith "invalid record"
                    previous <- hash bytes
                    heads.Add((sequence, previous))
                    roots.Add(record.Root)
                // Each earlier generation closed at a head that is in the chain.
                for closingGeneration, text in closingTexts do
                    if not (heads |> Seq.exists (fun (sequence, value) -> MeasurementHost.FileBarrierLedger.closingBytes "registry" closingGeneration sequence value = text)) then failwith "damaged closing file"
                let identitiesMatch = roots |> Seq.forall (fun root ->
                    match observe root.Path with
                    | Some observation -> leases.Add observation.Lease; observation.Identity = root.Identity && observation.Ancestors = root.Ancestors
                    | None -> false)
                if head.Hash = previous && identitiesMatch then Some (List.ofSeq roots, { new IDisposable with member _.Dispose() = dispose() }, head)
                else dispose(); None
            | _ -> dispose(); None
        with _ -> dispose(); None
    member _.Read() : Root list option = lock gate (fun () ->
        match read None with
        | Some (roots, lease, _) -> use held = lease in Some roots
        | None -> None)
    member _.WithRoot(plan: string, run: string, path: string, action: unit -> bool) = lock gate (fun () ->
        try
            let validPath = pathTextValid path
            if not validPath || isNull (box action) then false
            else
                let full = resolvePath path
                match read None with
                | Some (roots, lease, _) ->
                    use held = lease
                    if roots |> List.exists (fun root -> root.Plan = plan && root.Run = run && String.Equals(root.Path, full, StringComparison.OrdinalIgnoreCase)) then action()
                    else false
                | None -> false
        with _ -> block(); false)
    member _.Register(plan: string, run: string, path: string) = lock gate (fun () ->
        try
            let validPath = pathTextValid path
            match read None with
            | Some (roots, lease, _) ->
                use held = lease
                let full = resolvePath path
                match anchor.Read(), (if validPath then observe full else None) with
                | Some view, Some observation ->
                    let head = view.Head
                    use heldRoot = observation.Lease
                    match protectContents full with
                    | None -> false
                    | Some protection when not (isNull protection) ->
                        use heldContents = protection
                        let root = { Plan = plan; Run = run; Path = full; Identity = observation.Identity; Ancestors = observation.Ancestors; CreatedUtcTicks = DateTime.UtcNow.Ticks }
                        let record = { Sequence = head.Sequence + 1L; PreviousHash = head.Hash; Root = root }
                        let bytes = JsonSerializer.SerializeToUtf8Bytes(record)
                        let next = { head with Sequence = head.Sequence + 1L; Hash = hash bytes; Pending = false }
                        let operation = { Generation = generation; Id = Guid.NewGuid(); Expected = head; Next = next }
                        if not (rootValid root) || bytes.Length > 16384 || head.Sequence = Int64.MaxValue || (roots |> List.exists (overlaps root)) || not (Directory.EnumerateFileSystemEntries(full) |> Seq.isEmpty) then false
                        else
                            let operationName = ".registry-operation-" + operation.Id.ToString("N")
                            if not view.HasOperations && (marked <- true; publish directory generationName [| 1uy |] <> Durable) then block(); false
                            elif publish directory operationName [| 1uy |] <> Durable then block(); false
                            elif not (anchor.Prepare(operation)) then block(); false
                            elif publish directory (name next.Sequence) bytes <> Durable then block(); false
                            elif not (anchor.Confirm(operation)) then block(); false
                            else
                                match read (Some operationName) with
                                | Some (_, verified, _) ->
                                    use heldVerified = verified
                                    File.Delete(Path.Combine(directory, operationName))
                                    true
                                | None -> block(); false
                    | Some _ -> false
                | _ -> false
            | _ -> false
        with _ -> block(); false)
    /// Remaining list item 11: closes this process generation at the end of a run. It closes only when the store is not
    /// blocked (every write that was not durable and confirmed blocks it) and a fresh read finds the chain and the anchor
    /// head in agreement: it then publishes, without replacing anything, the closing file `<marker>.closed` naming that
    /// head, and true means the file is durable. A store that wrote no marker closes without writing. Either way the store
    /// reads and writes nothing afterwards, and the process generation is not used again; a generation that is not closed
    /// fences every later process until an approved offline recovery. Closing is per store object: a run uses one.
    member _.Close() : bool = lock gate (fun () ->
        try
            if blocked || failedDirectories.ContainsKey directoryKey then false
            elif not marked then
                blocked <- true
                true
            else
                match read None with
                | Some (_, lease, head) ->
                    use held = lease
                    let closed = publish directory closedName (MeasurementHost.FileBarrierLedger.closingBytes "registry" (generation.ToString("N")) head.Sequence head.Hash) = Durable
                    blocked <- true
                    if closed then true else block(); false
                | _ -> block(); false
        with _ -> block(); false)

// A contents protection provider must exclude all other writers until its lease is disposed.
// No verified provider is implemented; the default factory refuses registration.
// Callers must hold the host-wide lock and protect the registry directory and its parents.
let internal create repositoryRoot directory anchor = Store(directory, anchor, observeWindows, MeasurementHost.FilePublication.Publish, repositoryRoot = repositoryRoot)
let internal refusing repositoryRoot directory = create repositoryRoot directory (RefusingAnchor())

// Injection point for a future verified protection provider and test doubles.
let internal createWithProtection repositoryRoot directory anchor protection = Store(directory, anchor, observeWindows, MeasurementHost.FilePublication.Publish, repositoryRoot = repositoryRoot, protectContents = protection)
