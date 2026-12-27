module MeasurementHost.FixedInputChecks

open System
open System.Diagnostics
open System.IO
open System.Security.Cryptography
open FormalEvidence
open MeasurementHost.FormalRun

// This detects changes at the time of the recheck; it does not prevent replacement during collection.
// The caller must independently establish the complete input list and protect it throughout the run.
let private hashText (s: string) =
    not (isNull s) && s.Length = 64 && (s |> Seq.forall (fun c -> c >= '0' && c <= '9' || c >= 'a' && c <= 'f'))

let private noLinks (path: string) =
    let full = Path.GetFullPath path
    let root = Path.GetPathRoot full
    let mutable current = root
    for part in full.Substring(root.Length).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) do
        if part <> "" then
            current <- Path.Combine(current, part)
            if (File.GetAttributes(current) &&& FileAttributes.ReparsePoint) <> enum<FileAttributes> 0 then
                raise (IOException "Linked path")
    if (File.GetAttributes(full) &&& FileAttributes.Directory) <> enum<FileAttributes> 0 then
        raise (IOException "Expected file")
    full

let private checkFiles (entries: (string * string) array) =
    entries |> Array.forall (fun (path, expected) ->
        try
            let full = noLinks path
            use stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read)
            let actual = SHA256.HashData stream |> Convert.ToHexString |> fun s -> s.ToLowerInvariant()
            actual = expected
        with _ -> false)

let private git root (args: string list) =
    use child = new System.Diagnostics.Process()
    child.StartInfo.FileName <- "git"
    child.StartInfo.WorkingDirectory <- root
    child.StartInfo.UseShellExecute <- false
    child.StartInfo.RedirectStandardOutput <- true
    child.StartInfo.RedirectStandardError <- true
    for name in child.StartInfo.Environment.Keys |> Seq.toArray do
        if name.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase) then child.StartInfo.Environment.Remove name |> ignore
    for arg in args do child.StartInfo.ArgumentList.Add arg
    if not (child.Start()) then failwith "Git did not start"
    let output = child.StandardOutput.ReadToEndAsync()
    let errors = child.StandardError.ReadToEndAsync()
    if not (child.WaitForExit 10000) then
        try child.Kill(true) with _ -> ()
        failwith "Git timed out"
    let text = output.GetAwaiter().GetResult()
    errors.GetAwaiter().GetResult() |> ignore
    if child.ExitCode <> 0 then failwith "Git failed"
    text

let private sourceClean root commit =
    try
        let head = (git root ["rev-parse"; "--verify"; "HEAD"]).Trim()
        let flags = git root ["ls-files"; "-v"; "-z"]
        let hidden = flags.Split('\000', StringSplitOptions.RemoveEmptyEntries) |> Array.exists (fun s -> s[0] = 'S' || Char.IsLower s[0])
        let status = git root ["status"; "--porcelain=v1"; "-z"; "--untracked-files=all"; "--ignore-submodules=none"]
        head = commit && not hidden && status.Length = 0
    with _ -> false

let private hex (bytes: byte array) = Convert.ToHexString(bytes).ToLowerInvariant()
let private isLink (path: string) = (File.GetAttributes(path) &&& FileAttributes.ReparsePoint) <> enum<FileAttributes> 0

/// Remaining list item 12: the hash that pins a directory tree (the Playwright package, the browser install directory).
/// The manifest is the line `gh164-fixed-tree-v1`, then one line per directory (`- - <path>`) and file
/// (`<sha256> <size> <path>`) under the root, in ordinal order of the path relative to the root with `/` separators, each
/// line ending in LF; the hash is the SHA-256 of its UTF-8 bytes (strict: a name UTF-8 cannot encode, such as a lone
/// surrogate, gives no hash instead of colliding with another name). Hidden and system files are hashed like any other;
/// only the default data stream of a file is hashed (a named stream is not). So a changed, missing, extra, renamed or moved entry, an
/// empty directory included, changes the hash. None when the path is not absolute, is not a directory, the tree is empty,
/// a name holds a line break, a file cannot be opened with read sharing only (another process holds it open for writing), or
/// the root, an ancestor or any entry under it is a reparse point (link or junction). Like the
/// file recheck this detects a change when it runs; it does not prevent a replacement in between.
let treeManifest (directory: string) : string option =
    try
        if String.IsNullOrWhiteSpace directory || not (Path.IsPathFullyQualified directory) then None else
        let full = Path.TrimEndingDirectorySeparator(Path.GetFullPath directory)
        let root = Path.GetPathRoot full
        let mutable current = root
        for part in full.Substring(root.Length).Split([| Path.DirectorySeparatorChar; Path.AltDirectorySeparatorChar |], StringSplitOptions.RemoveEmptyEntries) do
            current <- Path.Combine(current, part)
            if isLink current then raise (IOException "Linked path")
        if (File.GetAttributes(full) &&& FileAttributes.Directory) = enum<FileAttributes> 0 then raise (IOException "Expected directory")
        let lines = Collections.Generic.List<string * string>()
        let rec walk (directory: string) (prefix: string) =
            for entry in DirectoryInfo(directory).EnumerateFileSystemInfos() do
                if entry.Name.Contains('\n') || entry.Name.Contains('\r') then raise (IOException "Line break in a name")
                let relative = if prefix = "" then entry.Name else prefix + "/" + entry.Name
                if (entry.Attributes &&& FileAttributes.ReparsePoint) <> enum<FileAttributes> 0 then raise (IOException "Linked entry")
                elif (entry.Attributes &&& FileAttributes.Directory) <> enum<FileAttributes> 0 then
                    lines.Add(relative, "- - " + relative)
                    walk entry.FullName relative
                else
                    use stream = new FileStream(entry.FullName, FileMode.Open, FileAccess.Read, FileShare.Read)
                    let digest = SHA256.HashData stream
                    lines.Add(relative, sprintf "%s %d %s" (hex digest) stream.Length relative)
        walk full ""
        if lines.Count = 0 then None else
        let text = Text.StringBuilder("gh164-fixed-tree-v1\n")
        for _, line in lines |> Seq.sortWith (fun (a, _) (b, _) -> String.CompareOrdinal(a, b)) do text.Append(line).Append('\n') |> ignore
        Some (hex (SHA256.HashData(Text.UTF8Encoding(false, true).GetBytes(text.ToString()))))
    with _ -> None

/// Remaining list item 12: the comparison of a trace of the collector's Node process with the fixed lists. The trace is one
/// line per observation, `<kind><TAB><value>`, between a `start<TAB><nonce>` and an `end<TAB><nonce>` line, written by a
/// preload that records CommonJS loads, ESM load URLs and the paths given to the `fs` functions it wraps (the opt-in
/// experiment in `FixedInputChecksTests.fs`). Only what the preload observes is in the trace: reads of the browser process,
/// of child processes such as `git`, of Node's internal resolver and of `fs` functions it does not wrap are not.
module InputTrace =
    let private comparison = if OperatingSystem.IsWindows() then StringComparison.OrdinalIgnoreCase else StringComparison.Ordinal
    let private normal (path: string) =
        try
            if String.IsNullOrWhiteSpace path || not (Path.IsPathFullyQualified path) then None
            else Some (Path.TrimEndingDirectorySeparator(Path.GetFullPath path))
        with _ -> None
    // Whether `child` is strictly below `parent`.
    // The calls Playwright makes in its temporary directories when it removes them.
    let private removalKinds = set [ "fs.lstat"; "fs.lstatSync"; "fsp.lstat"; "fs.readdir"; "fs.readdirSync"; "fsp.readdir" ]
    let private under (parent: string) (child: string) =
        child.Length > parent.Length && child.StartsWith(parent, comparison) &&
        (Path.EndsInDirectorySeparator parent || child[parent.Length] = Path.DirectorySeparatorChar || child[parent.Length] = Path.AltDirectorySeparatorChar)
    /// The observations of a trace, as (kind, path): `file:` URLs decoded to local paths, relative values resolved against
    /// the working directory; `argv` and `exec` lines and the `node:` and `data:` URLs of module loads (`cjs`, `esm`) are
    /// not inputs. None unless the first line is `start<TAB><nonce>` and the last is `end<TAB><nonce>` with the given
    /// non-empty nonce and no other start or end line, so an empty, truncated or stale trace is not evidence (the frame does not
    /// resist forgery: the measured process sees the nonce and the trace path in its environment); None too
    /// when a line has no kind or no value or names another URL scheme or a drive-relative path.
    let paths (workingDirectory: string) (nonce: string) (lines: string seq) : (string * string) list option =
        try
            let lines = Seq.toArray lines
            if String.IsNullOrEmpty nonce || lines.Length < 2 || lines[0] <> "start\t" + nonce || lines[lines.Length - 1] <> "end\t" + nonce then None else
            let read (line: string) =
                let tab = if isNull line then -1 else line.IndexOf('\t')
                if tab <= 0 || tab = line.Length - 1 then failwith "malformed trace line"
                let kind, value = line.Substring(0, tab), line.Substring(tab + 1)
                if kind = "start" || kind = "end" then failwith "second frame line"
                elif kind = "argv" || kind = "exec" then None
                elif (kind = "cjs" || kind = "esm") && (value.StartsWith("node:", StringComparison.Ordinal) || value.StartsWith("data:", StringComparison.Ordinal)) then None
                elif value.StartsWith("file:", StringComparison.OrdinalIgnoreCase) then Some (kind, Path.GetFullPath(Uri(value).LocalPath))
                elif Path.IsPathFullyQualified value then Some (kind, Path.GetFullPath value)
                elif Text.RegularExpressions.Regex.IsMatch(value, "^[A-Za-z][A-Za-z0-9+.-]*:") then failwith "other URL scheme"
                else Some (kind, Path.GetFullPath(Path.Combine(workingDirectory, value)))
            Some [ for line in lines[1 .. lines.Length - 2] do match read line with Some observation -> yield observation | None -> () ]
        with _ -> None
    /// The observed paths the fixed lists do not cover, in order. A path is covered when it is a pinned file or a pinned
    /// absent path (a file the collector asks for that must not exist; inside the checkout the clean-source check pins
    /// its absence), a pinned tree or a path inside one, a directory above a pinned file or tree (metadata of the
    /// directories on the way), or, for the metadata and listing calls of Playwright's removal (`lstat`, `readdir`) only, a
    /// path inside Playwright's own temporary browser profile or artifacts directory (a `playwright_chromiumdev_profile-`
    /// or `playwright-artifacts-` directory directly under `temporary`). Content reads and module loads there are reported,
    /// because anyone can create such a directory. Any other path, any path that is not absolute and any named stream
    /// (a `:` after the volume root, which the pins do not hash) is reported. An empty list of observations shows nothing.
    let uncovered (files: string seq) (trees: string seq) (absent: string seq) (temporary: string) (observed: (string * string) seq) : string list =
        let pinned = Seq.append files absent |> Seq.choose normal |> Seq.toList
        let roots = trees |> Seq.choose normal |> Seq.toList
        let temporary = normal temporary
        let covered (kind: string) (path: string) =
            match normal path with
            | None -> false
            | Some p when p.IndexOf(':', Path.GetPathRoot(p).Length) >= 0 -> false
            | Some p ->
                pinned |> List.exists (fun file -> String.Equals(file, p, comparison)) ||
                roots |> List.exists (fun root -> String.Equals(root, p, comparison) || under root p) ||
                (pinned @ roots) |> List.exists (fun declared -> under p declared) ||
                (match temporary with
                 | Some t when removalKinds.Contains kind && under t p ->
                     let first = p.Substring(t.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0]
                     first.StartsWith("playwright_chromiumdev_profile-", StringComparison.Ordinal) || first.StartsWith("playwright-artifacts-", StringComparison.Ordinal)
                 | _ -> false)
        [ for kind, path in observed do if not (covered kind path) then yield path ]

type FixedInputChecks(root: string, commit: string, inputs: (string * string) array, external: (string * string) array, trees: (string * string) array) =
    let checkedRoot = if String.IsNullOrWhiteSpace root || not (Path.IsPathFullyQualified root) then invalidArg "root" "Expected absolute root" else Path.GetFullPath root
    let isCommit = not (isNull commit) && commit.Length = 40 && (commit |> Seq.forall (fun c -> c >= '0' && c <= '9' || c >= 'a' && c <= 'f'))
    let inputPaths =
        if not isCommit || isNull inputs || inputs.Length = 0 || isNull external || external.Length = 0 then invalidArg "inputs" "Invalid fixed inputs"
        inputs |> Array.map (fun (path, hash) ->
            if String.IsNullOrEmpty path || path.Contains('\\') || path.Contains(':') || path.Contains('\000') ||
               (path.Split('/') |> Array.exists (fun part -> part = "" || part = "." || part = "..")) || not (hashText hash) then
                invalidArg "inputs" "Invalid input entry"
            Path.Combine(checkedRoot, path.Replace('/', Path.DirectorySeparatorChar)), hash)
    let externalPaths =
        external |> Array.map (fun (path, hash) ->
            if String.IsNullOrEmpty path || not (Path.IsPathFullyQualified path) || not (hashText hash) then invalidArg "external" "Invalid external entry"
            Path.GetFullPath path, hash)
    // Remaining list item 12: pinned directory trees, absolute and neither the same as nor inside another tree.
    let treePaths =
        if isNull trees then invalidArg "trees" "Invalid fixed trees"
        trees |> Array.map (fun (path, hash) ->
            if String.IsNullOrEmpty path || not (Path.IsPathFullyQualified path) || not (hashText hash) then invalidArg "trees" "Invalid tree entry"
            Path.TrimEndingDirectorySeparator(Path.GetFullPath path), hash)
    do
        let comparison = if OperatingSystem.IsWindows() then StringComparison.OrdinalIgnoreCase else StringComparison.Ordinal
        let inside (parent: string) (child: string) = child.StartsWith(parent.TrimEnd(Path.DirectorySeparatorChar) + string Path.DirectorySeparatorChar, comparison)
        for i in 0 .. treePaths.Length - 1 do
            for j in 0 .. treePaths.Length - 1 do
                let a, b = fst treePaths[i], fst treePaths[j]
                if i <> j && (String.Equals(a, b, comparison) || inside a b) then invalidArg "trees" "Duplicate or nested fixed tree"
    do
        let comparer = if OperatingSystem.IsWindows() then StringComparer.OrdinalIgnoreCase else StringComparer.Ordinal
        let unique = Collections.Generic.HashSet<string>(comparer)
        for path, _ in Array.append inputPaths externalPaths do
            if not (unique.Add path) then invalidArg "inputs" "Duplicate fixed path"
    new(root, commit, inputs, external) = FixedInputChecks(root, commit, inputs, external, [||])
    interface IAfterChecks with
        member _.IsolationAfter() = "unverified"
        member _.FixedAfter() =
            Some { Source = if sourceClean checkedRoot commit then "clean" else "dirty"
                   Inputs = if checkFiles inputPaths then "unchanged" else "changed"
                   External = if checkFiles externalPaths && (treePaths |> Array.forall (fun (path, hash) -> treeManifest path = Some hash)) then "unchanged" else "changed" }
