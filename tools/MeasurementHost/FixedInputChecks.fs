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

/// Remaining list item 12: the manifest hash of a directory tree (stub).
let treeManifest (directory: string) : string option = None

/// Remaining list item 12: the comparison of a trace of the collector's Node process with the fixed lists (stub).
module InputTrace =
    let paths (workingDirectory: string) (lines: string seq) : string list option = None
    let uncovered (files: string seq) (trees: string seq) (absent: string seq) (temporary: string) (observed: string seq) : string list = List.ofSeq observed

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
                   External = if checkFiles externalPaths then "unchanged" else "changed" }
