module MeasurementHost.WindowsPathObservation

open System
open System.IO
open System.Text
open System.Runtime.InteropServices
open Microsoft.Win32.SafeHandles
open MeasurementHost.RootObservation

type internal IOps =
    abstract ValidRoot: string -> bool
    abstract Combine: string * string -> string
    abstract Open: string -> IDisposable
    abstract Identity: IDisposable -> RootIdentity option
    abstract FinalPath: IDisposable -> string option

let private closeAll (handles: ResizeArray<IDisposable>) =
    for i in handles.Count - 1 .. -1 .. 0 do
        try handles[i].Dispose() with _ -> ()
    handles.Clear()

let private goodId id = id.Volume <> 0UL && (id.IdLow <> 0UL || id.IdHigh <> 0UL)
let private validComponent (s: string) =
    not (String.IsNullOrEmpty s) && s <> "." && s <> ".." &&
    not (s.EndsWith(" ") || s.EndsWith(".")) &&
    s |> Seq.forall (fun c -> c >= ' ' && not ("\\/:*?\"<>|".Contains(c)))

// Internal observation only: the caller supplies and protects the trusted root.
// The returned lease retains the observed handles; this is not a path replacement barrier.
let internal check (ops: IOps) (root: string) (rootId: RootIdentity) (parts: string list) : IDisposable option =
    let handles = ResizeArray<IDisposable>()
    try
        if isNull (box ops) || not (ops.ValidRoot root) || not (goodId rootId) || isNull (box parts) || not (List.forall validComponent parts) then None
        else
            let mutable path = root.TrimEnd('\\')
            if path.Length = 2 then path <- path + "\\"
            let observed = ResizeArray<RootIdentity * string>()
            let mutable previous = Set.empty
            let mutable ok = true
            let paths = List.scan (fun p part -> ops.Combine(p, part)) path parts
            for (index, p) in List.indexed paths do
                if ok then
                    let h = ops.Open p
                    if isNull h then ok <- false
                    else
                        handles.Add h
                        match ops.Identity h, ops.FinalPath h with
                        | Some identity, Some finalPath when goodId identity && identity.Volume = rootId.Volume &&
                                                            (index <> 0 || identity = rootId) &&
                                                            not (Set.contains identity previous) &&
                                                            String.Equals(finalPath.TrimEnd('\\'), p.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ->
                            previous <- Set.add identity previous
                            observed.Add(identity, p)
                        | _ -> ok <- false
            for i in 0 .. observed.Count - 1 do
                if ok then
                    let identity, p = observed[i]
                    match ops.Identity handles[i], ops.FinalPath handles[i] with
                    | Some actual, Some finalPath when actual = identity && String.Equals(finalPath.TrimEnd('\\'), p.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) -> ()
                    | _ -> ok <- false
            if not ok then closeAll handles; None
            else
                Some { new IDisposable with member _.Dispose() = closeAll handles }
    with _ -> closeAll handles; None

[<DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)>]
extern SafeFileHandle private createFile(string path, uint32 access, uint32 share, nativeint security, uint32 creation, uint32 flags, nativeint templateHandle)
[<DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)>]
extern uint32 private getFinalPath(SafeFileHandle handle, StringBuilder path, uint32 length, uint32 flags)

let private finalPath (handle: SafeFileHandle) =
    let buffer = StringBuilder(32768)
    let length = getFinalPath(handle, buffer, uint32 buffer.Capacity, 0u)
    if length = 0u || length >= uint32 buffer.Capacity then None
    else
        let path = buffer.ToString()
        if path.StartsWith(@"\\?\", StringComparison.Ordinal) && path.Length >= 7 && Char.IsAsciiLetter(path[4]) && path[5] = ':' && path[6] = '\\' then
            Some (path.Substring(4))
        else None

// Diagnostic only; ACL, ancestors above root, host policy and formal execution remain unverified.
let internal observe root rootId parts =
    if not (OperatingSystem.IsWindows()) then None
    else
        let ops = { new IOps with
                        member _.ValidRoot root =
                            not (String.IsNullOrWhiteSpace root) && root.Length >= 3 &&
                            Char.IsAsciiLetter(root[0]) && root[1] = ':' && root[2] = '\\' &&
                            String.Equals(Path.GetFullPath(root).TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                        member _.Combine(parent, part) = Path.Combine(parent, part)
                        member _.Open path =
                            let h = createFile(path, 0x80u, 3u, 0n, 3u, 0x02200000u, 0n)
                            if h.IsInvalid then h.Dispose(); raise (IOException("directory open failed"))
                            h :> IDisposable
                        member _.Identity h = RootObservation.observe (h :?> SafeFileHandle)
                        member _.FinalPath h = finalPath (h :?> SafeFileHandle) }
        check ops root rootId parts
