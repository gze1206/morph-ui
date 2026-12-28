module MeasurementHost.FixedInputChecksTests

open System
open System.Diagnostics
open System.IO
open System.Security.Cryptography
open Xunit
open MeasurementHost.FormalRun

let private git root args =
    let p = new Process()
    p.StartInfo.FileName <- "git"
    p.StartInfo.WorkingDirectory <- root
    p.StartInfo.UseShellExecute <- false
    p.StartInfo.RedirectStandardOutput <- true
    p.StartInfo.RedirectStandardError <- true
    for a in args do p.StartInfo.ArgumentList.Add a
    if not (p.Start()) then failwith "git failed to start"
    let output = p.StandardOutput.ReadToEnd()
    let error = p.StandardError.ReadToEnd()
    p.WaitForExit()
    if p.ExitCode <> 0 then failwith error
    output.Trim()

let private digest path = File.ReadAllBytes path |> SHA256.HashData |> Convert.ToHexString |> fun x -> x.ToLowerInvariant()

// GH-164 AC-9: recheck the clean source and each pinned input after collection.
[<Fact>]
let ``fixed inputs recheck detects changes and keeps isolation unverified`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-fixed-" + Guid.NewGuid().ToString("N"))
    let external = root + ".external"
    Directory.CreateDirectory root |> ignore
    try
        File.WriteAllText(Path.Combine(root, "input.txt"), "original")
        File.WriteAllText(external, "external")
        git root ["init"; "-q"] |> ignore
        git root ["-c"; "user.name=test"; "-c"; "user.email=test@example.invalid"; "add"; "input.txt"] |> ignore
        git root ["-c"; "user.name=test"; "-c"; "user.email=test@example.invalid"; "commit"; "-qm"; "fixture"] |> ignore
        let commit = git root ["rev-parse"; "HEAD"]
        let t = typeof<IAfterChecks>.Assembly.GetType("MeasurementHost.FixedInputChecks+FixedInputChecks")
        Assert.NotNull(t)
        let instance = Activator.CreateInstance(t, [| box root; box commit; box [|("input.txt", digest (Path.Combine(root,"input.txt")))|]; box [|(external, digest external)|] |]) :?> IAfterChecks
        Assert.Equal("unverified", instance.IsolationAfter())
        let original = instance.FixedAfter().Value
        Assert.Equal("clean", original.Source)
        Assert.Equal("unchanged", original.Inputs)
        Assert.Equal("unchanged", original.External)
        File.WriteAllText(Path.Combine(root, "input.txt"), "changed")
        File.WriteAllText(external, "changed")
        let changed = instance.FixedAfter().Value
        Assert.Equal("dirty", changed.Source)
        Assert.Equal("changed", changed.Inputs)
        Assert.Equal("changed", changed.External)
        git root ["checkout"; "--"; "input.txt"] |> ignore
        File.Delete external
        let missing = instance.FixedAfter().Value
        Assert.Equal("clean", missing.Source)
        Assert.Equal("unchanged", missing.Inputs)
        Assert.Equal("changed", missing.External)
        git root ["update-index"; "--assume-unchanged"; "input.txt"] |> ignore
        Assert.Equal("dirty", instance.FixedAfter().Value.Source)
        git root ["update-index"; "--no-assume-unchanged"; "input.txt"] |> ignore
        git root ["update-index"; "--skip-worktree"; "input.txt"] |> ignore
        Assert.Equal("dirty", instance.FixedAfter().Value.Source)
        git root ["update-index"; "--no-skip-worktree"; "input.txt"] |> ignore
        File.WriteAllText(Path.Combine(root, "untracked"), "untracked")
        Assert.Equal("dirty", instance.FixedAfter().Value.Source)
        File.Delete(Path.Combine(root, "untracked"))
        let wrong = MeasurementHost.FixedInputChecks.FixedInputChecks(root, String('0', 40), [|("input.txt", digest (Path.Combine(root,"input.txt")))|], [|(external, String('a', 64))|]) :> IAfterChecks
        Assert.Equal("dirty", wrong.FixedAfter().Value.Source)
        File.Delete(Path.Combine(root, "input.txt"))
        Assert.Equal("changed", instance.FixedAfter().Value.Inputs)
    finally
        if Directory.Exists root then
            for file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories) do File.SetAttributes(file, FileAttributes.Normal)
            Directory.Delete(root, true)
        if File.Exists external then File.Delete external

// GH-164 AC-9: malformed, missing, duplicate and escaping pin lists never become checks.
[<Fact>]
let ``fixed pins reject malformed and duplicate paths`` () =
    let root = Path.GetTempPath()
    let hash = String('a', 64)
    let commit = String('b', 40)
    let external = [|(Path.Combine(root, "morph-external"), hash)|]
    let create root commit inputs external =
        MeasurementHost.FixedInputChecks.FixedInputChecks(root, commit, inputs, external) |> ignore
    let reject root commit inputs external = Assert.ThrowsAny<ArgumentException>(fun () -> create root commit inputs external) |> ignore
    reject "relative" commit [|("input", hash)|] external
    reject root "bad" [|("input", hash)|] external
    reject root commit [||] external
    reject root commit [|("input", hash)|] [||]
    for name in [""; "../escape"; "/absolute"; "a/./b"; "a//b"; "a\\b"; "a:b"; "a\000b"] do
        reject root commit [|(name, hash)|] external
    reject root commit [|("input", "invalid")|] external
    reject root commit [|("input", String('a', 63))|] external
    reject root commit [|("input", String('g', 64))|] external
    reject root commit [|("input", String('A', 64))|] external
    reject root commit [|("input", hash); ("input", hash)|] external
    if OperatingSystem.IsWindows() then reject root commit [|("input", hash); ("INPUT", hash)|] external
    reject root commit [|("input", hash)|] [|("relative", hash)|]
    reject root commit [|("input", hash)|] [|(Path.Combine(root, "morph-external"), "invalid")|]
    reject root commit [|("input", hash)|] [|(Path.Combine(root, "input"), hash)|]

// GH-164 AC-9: a link in a pinned path cannot be accepted by the recheck.
[<Fact>]
let ``fixed input paths reject directory links`` () =
    let root = Path.Combine(Path.GetTempPath(), "morph-link-" + Guid.NewGuid().ToString("N"))
    let real = Path.Combine(root, "real")
    let link = Path.Combine(root, "link")
    Directory.CreateDirectory real |> ignore
    try
        let file = Path.Combine(real, "file")
        File.WriteAllText(file, "data")
        if OperatingSystem.IsWindows() then
            use p = new Process()
            p.StartInfo.FileName <- Path.Combine(Environment.SystemDirectory, "cmd.exe")
            p.StartInfo.UseShellExecute <- false
            p.StartInfo.RedirectStandardOutput <- true
            p.StartInfo.ArgumentList.Add "/c"
            p.StartInfo.ArgumentList.Add "mklink"
            p.StartInfo.ArgumentList.Add "/J"
            p.StartInfo.ArgumentList.Add link
            p.StartInfo.ArgumentList.Add real
            Assert.True(p.Start())
            p.StandardOutput.ReadToEnd() |> ignore
            p.WaitForExit()
            Assert.Equal(0, p.ExitCode)
        else Directory.CreateSymbolicLink(link, real) |> ignore
        let check = MeasurementHost.FixedInputChecks.FixedInputChecks(root, String('a', 40), [|("link/file", digest file)|], [|(file, digest file)|]) :> IAfterChecks
        Assert.Equal("changed", check.FixedAfter().Value.Inputs)
    finally
        if Directory.Exists link then Directory.Delete(link)
        if Directory.Exists root then Directory.Delete(root, true)

// A directory link at `link` to `target`: a junction on Windows (no privilege needed), a symbolic link elsewhere.
let private directoryLink (link: string) (target: string) =
    if OperatingSystem.IsWindows() then
        use p = new Process()
        p.StartInfo.FileName <- Path.Combine(Environment.SystemDirectory, "cmd.exe")
        p.StartInfo.UseShellExecute <- false
        p.StartInfo.RedirectStandardOutput <- true
        for arg in [ "/c"; "mklink"; "/J"; link; target ] do p.StartInfo.ArgumentList.Add arg
        Assert.True(p.Start())
        p.StandardOutput.ReadToEnd() |> ignore
        p.WaitForExit()
        Assert.Equal(0, p.ExitCode)
    else Directory.CreateSymbolicLink(link, target) |> ignore

// The manifest the tree hash covers, written out independently: a format line, then one line per directory and file under
// the root in ordinal order of the relative path with `/` separators.
let private expectedManifest (lines: string list) =
    let text = "gh164-fixed-tree-v1\n" + (lines |> List.sortWith (fun a b -> String.CompareOrdinal(a.Substring(a.LastIndexOf(' ') + 1), b.Substring(b.LastIndexOf(' ') + 1))) |> List.map (fun line -> line + "\n") |> String.concat "")
    Text.Encoding.UTF8.GetBytes text |> SHA256.HashData |> Convert.ToHexString |> fun x -> x.ToLowerInvariant()

let private withTree (action: string -> unit) =
    let root = Path.Combine(Path.GetTempPath(), "morph-tree-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(Path.Combine(root, "tree", "lib")) |> ignore
    try
        File.WriteAllText(Path.Combine(root, "tree", "index.mjs"), "index")
        File.WriteAllText(Path.Combine(root, "tree", "lib", "a.js"), "a")
        // Ordinal order puts `lib-z.js` between `lib` and `lib/a.js`; a depth-first walk does not.
        File.WriteAllText(Path.Combine(root, "tree", "lib-z.js"), "z")
        action root
    finally
        for link in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories) |> Seq.filter (fun d -> (File.GetAttributes d &&& FileAttributes.ReparsePoint) <> enum 0) |> Seq.toList do
            Directory.Delete link
        // Git writes its objects read-only.
        for file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories) do File.SetAttributes(file, FileAttributes.Normal)
        Directory.Delete(root, true)

// Remaining list item 12: a directory tree is pinned by one hash over every directory and file under it (relative path,
// size and SHA-256). Any changed, missing, extra or renamed entry changes the hash, and a link anywhere in or above the
// tree, an empty tree or a path that is not absolute gives no hash.
[<Fact>]
let ``tree manifest covers every entry of a directory tree`` () = withTree (fun root ->
    let tree = Path.Combine(root, "tree")
    let manifest () = MeasurementHost.FixedInputChecks.treeManifest tree
    let line path (text: string) = sprintf "%s %d %s" (digest (Path.Combine(tree, path))) (Text.Encoding.UTF8.GetByteCount text) path
    let expected = expectedManifest [ line "index.mjs" "index"; "- - lib"; line "lib/a.js" "a"; line "lib-z.js" "z" ]
    Assert.Equal(Some expected, manifest ())
    Assert.Equal(Some expected, manifest ())
    let changes: (string * (unit -> unit) * (unit -> unit)) list =
        [ "changed", (fun () -> File.WriteAllText(Path.Combine(tree, "lib", "a.js"), "b")), (fun () -> File.WriteAllText(Path.Combine(tree, "lib", "a.js"), "a"))
          "extra file", (fun () -> File.WriteAllText(Path.Combine(tree, "lib", "b.js"), "b")), (fun () -> File.Delete(Path.Combine(tree, "lib", "b.js")))
          "extra directory", (fun () -> Directory.CreateDirectory(Path.Combine(tree, "empty")) |> ignore), (fun () -> Directory.Delete(Path.Combine(tree, "empty")))
          "missing", (fun () -> File.Move(Path.Combine(tree, "lib", "a.js"), Path.Combine(root, "a.js"))), (fun () -> File.Move(Path.Combine(root, "a.js"), Path.Combine(tree, "lib", "a.js")))
          "renamed", (fun () -> File.Move(Path.Combine(tree, "lib", "a.js"), Path.Combine(tree, "lib", "c.js"))), (fun () -> File.Move(Path.Combine(tree, "lib", "c.js"), Path.Combine(tree, "lib", "a.js")))
          "moved", (fun () -> File.Move(Path.Combine(tree, "lib", "a.js"), Path.Combine(tree, "a.js"))), (fun () -> File.Move(Path.Combine(tree, "a.js"), Path.Combine(tree, "lib", "a.js"))) ]
    for name, change, restore in changes do
        change ()
        let changed = manifest ()
        restore ()
        Assert.True(changed.IsSome && changed <> Some expected, sprintf "%s: the manifest did not change (%A)" name changed)
        Assert.Equal(Some expected, manifest ())
    // A link inside the tree, a tree that is a link and a tree under a linked ancestor give no hash.
    let outside = Path.Combine(root, "outside")
    Directory.CreateDirectory outside |> ignore
    directoryLink (Path.Combine(tree, "linked")) outside
    Assert.True((manifest ()).IsNone, "a link inside the tree was accepted")
    Directory.Delete(Path.Combine(tree, "linked"))
    directoryLink (Path.Combine(root, "tree-link")) tree
    Assert.True((MeasurementHost.FixedInputChecks.treeManifest (Path.Combine(root, "tree-link"))).IsNone, "a linked tree was accepted")
    Assert.True((MeasurementHost.FixedInputChecks.treeManifest (Path.Combine(root, "tree-link", "lib"))).IsNone, "a tree under a linked ancestor was accepted")
    Assert.True((MeasurementHost.FixedInputChecks.treeManifest outside).IsNone, "an empty tree was accepted")
    Assert.True((MeasurementHost.FixedInputChecks.treeManifest (Path.Combine(root, "absent"))).IsNone, "a missing tree was accepted")
    Assert.True((MeasurementHost.FixedInputChecks.treeManifest "tree").IsNone, "a relative tree was accepted")
    Assert.True((MeasurementHost.FixedInputChecks.treeManifest (Path.Combine(tree, "index.mjs"))).IsNone, "a file was accepted as a tree")
    Assert.Equal(Some expected, manifest ()))

// Remaining list item 12: pinned trees are part of the external recheck; malformed, duplicate and nested trees never
// become checks.
[<Fact>]
let ``fixed input trees report changed trees and reject malformed pins`` () = withTree (fun root ->
    let tree = Path.Combine(root, "tree")
    let repository = Path.Combine(root, "repository")
    Directory.CreateDirectory repository |> ignore
    File.WriteAllText(Path.Combine(repository, "input.txt"), "input")
    git repository ["init"; "-q"] |> ignore
    git repository ["-c"; "user.name=test"; "-c"; "user.email=test@example.invalid"; "add"; "input.txt"] |> ignore
    git repository ["-c"; "user.name=test"; "-c"; "user.email=test@example.invalid"; "commit"; "-qm"; "fixture"] |> ignore
    let commit = git repository ["rev-parse"; "HEAD"]
    let external = Path.Combine(root, "node.exe")
    File.WriteAllText(external, "node")
    let inputs = [| "input.txt", digest (Path.Combine(repository, "input.txt")) |]
    let pinned = MeasurementHost.FixedInputChecks.treeManifest tree |> Option.get
    let check = MeasurementHost.FixedInputChecks.FixedInputChecks(repository, commit, inputs, [| external, digest external |], [| tree, pinned |]) :> IAfterChecks
    Assert.Equal("unchanged", check.FixedAfter().Value.External)
    File.WriteAllText(Path.Combine(tree, "lib", "extra.js"), "extra")
    Assert.Equal("changed", check.FixedAfter().Value.External)
    File.Delete(Path.Combine(tree, "lib", "extra.js"))
    Assert.Equal("unchanged", check.FixedAfter().Value.External)
    File.WriteAllText(Path.Combine(tree, "index.mjs"), "other")
    Assert.Equal("changed", check.FixedAfter().Value.External)
    File.WriteAllText(Path.Combine(tree, "index.mjs"), "index")
    Assert.Equal("unchanged", check.FixedAfter().Value.External)
    Assert.Equal("unchanged", check.FixedAfter().Value.Inputs)
    let wrong = MeasurementHost.FixedInputChecks.FixedInputChecks(repository, commit, inputs, [| external, digest external |], [| tree, String('a', 64) |]) :> IAfterChecks
    Assert.Equal("changed", wrong.FixedAfter().Value.External)
    let reject (trees: (string * string) array) =
        Assert.ThrowsAny<ArgumentException>(fun () -> MeasurementHost.FixedInputChecks.FixedInputChecks(repository, commit, inputs, [| external, digest external |], trees) |> ignore) |> ignore
    reject [| "tree", pinned |]
    reject [| tree, "invalid" |]
    reject [| tree, String('A', 64) |]
    reject [| tree, pinned; tree, pinned |]
    reject [| tree, pinned; Path.Combine(tree, "lib"), pinned |]
    reject [| Path.Combine(tree, "lib"), pinned; tree, pinned |]
    if OperatingSystem.IsWindows() then reject [| tree, pinned; tree.ToUpperInvariant(), pinned |]
    reject (null: (string * string) array))

// Remaining list item 12 (#311 review): the manifest names every entry exactly. A name that UTF-8 cannot encode (a lone
// surrogate, which NTFS allows) gives no hash instead of colliding with another name; hidden and system files are hashed;
// a file another process holds open for writing gives no hash.
[<Fact>]
let ``tree manifest refuses ambiguous names and covers hidden files`` () = withTree (fun root ->
    let tree = Path.Combine(root, "tree")
    let manifest () = MeasurementHost.FixedInputChecks.treeManifest tree
    let expected = manifest ()
    Assert.True(expected.IsSome, "the tree has no manifest")
    if OperatingSystem.IsWindows() then
        let lone = Path.Combine(tree, "x" + string (char 0xD800))
        File.WriteAllText(lone, "x")
        Assert.True((manifest ()).IsNone, "a name with a lone surrogate was accepted")
        File.Delete lone
        Assert.Equal(expected, manifest ())
    let hidden = Path.Combine(tree, "lib", "hidden.js")
    File.WriteAllText(hidden, "hidden")
    File.SetAttributes(hidden, FileAttributes.Hidden ||| FileAttributes.System)
    let withHidden = manifest ()
    Assert.True(withHidden.IsSome && withHidden <> expected, sprintf "a hidden system file did not change the manifest (%A)" withHidden)
    File.SetAttributes(hidden, FileAttributes.Normal)
    File.Delete hidden
    Assert.Equal(expected, manifest ())
    if OperatingSystem.IsWindows() then
        let held = new FileStream(Path.Combine(tree, "lib", "a.js"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)
        try Assert.True((manifest ()).IsNone, "a file held open for writing was accepted")
        finally held.Dispose()
        Assert.Equal(expected, manifest ()))

// Remaining list item 12: the trace comparison. A path the collector's Node process read is covered when it is a pinned
// file, inside a pinned tree, a directory above a pinned path, a pinned absent path or, for metadata and removal only,
// Playwright's own temporary profile; every other path, and any named stream, is reported.
[<Fact>]
let ``input trace reports every path outside the fixed lists`` () =
    let root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "morph-trace-root"))
    let temporary = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "morph-trace-temp"))
    let at (parts: string list) = Path.Combine(Array.ofList parts)
    let repo name = at [ root; "repository"; name ]
    let tree = at [ root; "playwright" ]
    let files = [ repo "collector.mjs"; repo "input.json"; at [ root; "node.exe" ] ]
    let absent = [ repo "missing.png" ]
    let uncovered observed = MeasurementHost.FixedInputChecks.InputTrace.uncovered files [ tree ] absent temporary observed
    let read path = "fs.readFileSync", path
    let covered =
        [ read (repo "collector.mjs"); "cjs", repo "input.json"; read (at [ root; "node.exe" ]); "fs.statSync", tree; "esm", at [ tree; "lib"; "server.js" ]
          "fs.statSync", at [ root; "repository" ]; "fs.lstat", root; "fs.lstat", Path.GetPathRoot root; "fs.existsSync", repo "missing.png"
          "fs.lstat", at [ temporary; "playwright_chromiumdev_profile-abc"; "Default"; "LOG" ]; "fs.readdir", at [ temporary; "playwright-artifacts-xyz" ]
          "fsp.lstat", at [ temporary; "playwright-artifacts-xyz"; "a" ]; "fs.readdirSync", at [ temporary; "playwright-artifacts-xyz" ]
          read (repo "collector.mjs" + string Path.DirectorySeparatorChar) ]
    Assert.Equal<string list>([], uncovered covered)
    let outside =
        [ read (repo "other.js"); read (at [ root; "playwright-other"; "index.js" ]); read (at [ root; "repository"; "input.json.bak" ]); read (at [ tree + "x"; "a.js" ])
          read (at [ temporary; "other"; "file" ]); "fs.lstat", at [ temporary; "x-playwright_chromiumdev_profile-abc" ]; "fs.lstat", temporary
          read (at [ root; "repository"; "sub"; "input.json" ]); read "relative.js"; read ""; read null
          // A named stream of a pinned file or of a file in a tree is not what the pins hash.
          read (repo "collector.mjs:evil"); "cjs", at [ tree; "lib"; "server.js:evil" ]; "fs.statSync", at [ root; "repository:x" ]
          // Content reads and module loads under Playwright's temporary directories are not Playwright's removal.
          read (at [ temporary; "playwright-artifacts-xyz"; "payload.js" ]); "cjs", at [ temporary; "playwright-artifacts-xyz"; "payload.js" ]
          "esm", at [ temporary; "playwright_chromiumdev_profile-abc"; "payload.mjs" ]; "fs.openSync", at [ temporary; "playwright-artifacts-xyz"; "a" ]
          "fs.statSync", at [ temporary; "playwright-artifacts-xyz"; "a" ] ]
    for kind, path in outside do
        Assert.True((uncovered [ kind, path ] = [ path ]), sprintf "%s %A was covered" kind path)
    if OperatingSystem.IsWindows() then
        Assert.Equal<string list>([], uncovered [ read (repo "COLLECTOR.mjs"); read (at [ tree; "LIB"; "x.js" ]) ])
    // Trace lines: "kind<TAB>value" between a start and an end line with the run's nonce. file: URLs are decoded, node:
    // and data: URLs of module loads and the argv/exec lines are not inputs, relative values resolve against the working
    // directory, and a line without a kind is malformed.
    let working = at [ root; "repository" ]
    let nonce = "0123456789abcdef"
    let paths lines = MeasurementHost.FixedInputChecks.InputTrace.paths working nonce lines
    let framed lines = [ "start\t" + nonce ] @ lines @ [ "end\t" + nonce ]
    let url = Uri(repo "a b.js").AbsoluteUri
    let lines = [ "cjs\t" + repo "collector.mjs"; "esm\t" + url; "esm\tnode:fs"; "esm\tdata:text/javascript,1"; "cjs\tnode:path"; "argv\tnode.exe x"; "exec\tnode.exe"; "fs.readFileSync\tinput.json" ]
    Assert.Equal(Some [ "cjs", repo "collector.mjs"; "esm", repo "a b.js"; "fs.readFileSync", repo "input.json" ], paths (framed lines))
    Assert.Equal(Some [], paths (framed []))
    for bad in [ "no-kind"; "\tvalue"; "cjs\t"; "esm\thttp://example.invalid/a.js"; "fs.readFileSync\tnode:x"; "fs.readFileSync\tdata:x"; "fs.readFileSync\tC:x"
                 "start\t" + nonce; "end\t" + nonce ] do
        Assert.True((paths (framed [ bad ])).IsNone, sprintf "%A was read" bad)
    // An empty, unstarted, truncated or foreign trace is not evidence.
    let body = [ "cjs\t" + repo "collector.mjs" ]
    for name, trace in [ "empty", []; "no start", body @ [ "end\t" + nonce ]; "no end", [ "start\t" + nonce ] @ body; "start only", [ "start\t" + nonce ]
                         "other nonce", [ "start\tother" ] @ body @ [ "end\tother" ]; "end before the last line", [ "start\t" + nonce; "end\t" + nonce ] @ body
                         "two starts", [ "start\t" + nonce ] @ framed body ] do
        Assert.True((paths trace).IsNone, sprintf "the %s trace was read" name)
    for empty in [ ""; null ] do
        Assert.True((MeasurementHost.FixedInputChecks.InputTrace.paths working empty [ "start\t"; "end\t" ]).IsNone, sprintf "the nonce %A was read" empty)

// Remaining list item 12, opt-in experiment: every file the collector's Node process reads in the four workloads, three
// groups and warmup 0 and 1 is a pinned repository input, the pinned absent path, inside the pinned Playwright package or
// browser install directory, node.exe itself or Playwright's temporary profile. It runs only with GH164_INPUT_TRACE=1 and
// GH164_NODE, GH164_BROWSER and GH164_PLAYWRIGHT (the Node executable, the browser executable and Playwright Core's
// index.mjs), never on a CI host. The trace comes from a preload written to a new temporary directory; it records CommonJS
// loads, ESM load URLs and the paths given to the `fs` functions it wraps between start and end lines with a nonce per run,
// and every run must also show its runner, its fixtures and reads in the Playwright tree. Reads of the browser process, of
// `git` child processes, of Node's internal resolver and native code and of unwrapped `fs` functions are not observed.
// Raw collector output is not printed.
[<AttributeUsage(AttributeTargets.Method)>]
type InputTraceFactAttribute() as this =
    inherit FactAttribute()
    do
        if Environment.GetEnvironmentVariable "GH164_INPUT_TRACE" <> "1" then this.Skip <- "the input trace runs only when GH164_INPUT_TRACE=1"
        elif [ "CI"; "GITHUB_ACTIONS"; "TF_BUILD" ] |> List.exists (fun name -> not (String.IsNullOrEmpty(Environment.GetEnvironmentVariable name))) then
            this.Skip <- "the input trace does not run on a CI host"
        elif [ "GH164_NODE"; "GH164_BROWSER"; "GH164_PLAYWRIGHT" ] |> List.exists (fun name -> String.IsNullOrEmpty(Environment.GetEnvironmentVariable name)) then
            this.Skip <- "the input trace needs GH164_NODE, GH164_BROWSER and GH164_PLAYWRIGHT"

let private tracePreload = """'use strict';
// A failed write must not shorten the trace silently: the start line is written before anything else, a later write failure
// sets a non-zero exit code and suppresses the end line. Node also runs this preload in its module hooks thread and in worker
// threads; there it only wraps `fs`. A write failure outside the main thread, and in the ESM hook, terminates the whole
// process at once, because an error thrown there can be caught by its caller and the main thread would still write the end
// line.
const fs = require('node:fs');
const main = require('node:worker_threads').isMainThread;
const path = require('node:path');
const Module = require('node:module');
const out = process.env.GH164_TRACE_OUT;
const nonce = process.env.GH164_TRACE_NONCE;
if (!out || !nonce) throw new Error('GH164_TRACE_OUT and GH164_TRACE_NONCE are required');
const append = fs.appendFileSync;
// Captured at load, so a traced program that replaces `process.kill` cannot keep a failed thread alive.
const kill = process.kill.bind(process);
const pid = process.pid;
if (main) append(out, 'start\t' + nonce + '\n');
let failed = false;
const seen = new Set();
const record = (kind, value) => {
  try {
    if (value === undefined || value === null || typeof value === 'number') return;
    let text = typeof value === 'string' ? value : (value instanceof URL ? value.href : (Buffer.isBuffer(value) ? value.toString() : String(value)));
    // Resolve at call time, so a later change of the working directory does not move the recorded path.
    if (kind !== 'argv' && kind !== 'exec' && !text.startsWith('file:')) text = path.resolve(text);
    const line = kind + '\t' + text;
    if (seen.has(line)) return;
    seen.add(line);
    append(out, line + '\n');
  } catch (error) {
    failed = true;
    process.exitCode = 97;
    if (!main) kill(pid, 'SIGKILL');
  }
};
if (main) process.on('exit', () => {
  if (failed) { process.exitCode = 97; return; }
  try { append(out, 'end\t' + nonce + '\n'); } catch { process.exitCode = 97; }
});
const load = Module.prototype.load;
Module.prototype.load = function (filename) { record('cjs', filename); return load.apply(this, arguments); };
for (const name of ['openSync', 'readFileSync', 'existsSync', 'statSync', 'lstatSync', 'accessSync', 'readdirSync', 'realpathSync', 'createReadStream', 'readFile', 'open', 'stat', 'lstat', 'access', 'readdir', 'realpath', 'opendirSync', 'opendir',
                    'copyFileSync', 'copyFile', 'cpSync', 'cp', 'readlinkSync', 'readlink', 'watch', 'watchFile', 'statfsSync', 'statfs']) {
  const original = fs[name];
  if (typeof original !== 'function') continue;
  fs[name] = function (p) { record('fs.' + name, p); return original.apply(this, arguments); };
}
for (const name of ['readFile', 'open', 'stat', 'lstat', 'access', 'readdir', 'realpath', 'opendir', 'copyFile', 'cp', 'readlink', 'statfs', 'watch']) {
  const original = fs.promises[name];
  if (typeof original !== 'function') continue;
  fs.promises[name] = function (p) { record('fsp.' + name, p); return original.apply(this, arguments); };
}
Module.syncBuiltinESMExports();
if (main) Module.register('data:text/javascript,' + encodeURIComponent(`
import { appendFileSync } from 'node:fs';
const out = ${JSON.stringify(out)};
const kill = process.kill.bind(process);
const pid = process.pid;
export async function load(url, context, next) {
  try { appendFileSync(out, 'esm\\t' + url + '\\n'); } catch { kill(pid, 'SIGKILL'); }
  return next(url, context);
}
`));
if (main) {
  record('argv', process.argv.join(' '));
  record('exec', process.execPath);
}
"""

// The fixed input list of the runner proposal ("수집기의 고정 입력 목록"): the collector, the common artifacts, each
// workload's fixtures and the replay; `inventory-100` also asks for an icon that does not exist.
let private commonInputs =
    [ "runtimes/threejs/gh51-browser-runner.mjs"; "runtimes/threejs/gh51-runner-support.mjs"; "runtimes/threejs/gh51-wrapper-group.js"
      "runtimes/threejs/gh51-wrapper-compare.js"; "runtimes/threejs/gh51-wrapper-logical.js"; "runtimes/threejs/builder.js"
      "runtimes/threejs/uil-loader.js"; "runtimes/threejs/binding-analysis.js"; "runtimes/threejs/bindings.js"; "runtimes/threejs/benchmark-manual.js"
      "runtimes/threejs/vendor/three.module.min.js"; "runtimes/threejs/gh51-hud-group.js"; "runtimes/threejs/gh51-hud-compare.js"
      "runtimes/threejs/gh51-group-checks.js"; "runtimes/threejs/benchmark-manual-hud.js"; "runtimes/threejs/gh51-inventory-group.js"
      "runtimes/threejs/benchmark-manual-inventory.js"; "tools/phase2-benchmark.mjs"; "tests/fixtures/phase2/replay.json" ]
let private workloadInputs =
    [ "wrappers", [ "tests/fixtures/phase2/wrappers.json" ], []
      "hud", [ "tests/fixtures/uil-v1/hud.json"; "games/assets/ui/hero-portrait.png"; "games/assets/ui/health-bar.png"; "games/assets/ui/health-fill.png"
               "games/assets/ui/gold.png"; "games/assets/ui/button.png"; "games/assets/ui/corner.png" ], []
      "inventory-24", [ "tests/fixtures/inventory/24-6.json"; "games/assets/ui/panel-frame-small.png"; "games/assets/items/sword.png" ], []
      "inventory-100", [ "tests/fixtures/inventory/100-10.json"; "games/assets/ui/panel-frame-small.png" ], [ "runtimes/uil-fixture-missing.png" ] ]

// The trace kinds that read file content or load a module, for the positive control and the count of files read.
let private contentKinds =
    set [ "cjs"; "esm"; "fs.readFileSync"; "fs.readFile"; "fsp.readFile"; "fs.openSync"; "fs.open"; "fsp.open"; "fs.createReadStream"
          "fs.copyFileSync"; "fs.copyFile"; "fsp.copyFile"; "fs.cpSync"; "fs.cp"; "fsp.cp" ]

// Fail-closed probes for the preload: each makes the trace read-only, then makes a traced call from the main thread, a worker
// thread or a dynamic import and catches the error. None of them may leave a complete trace.
let private failureProbes =
    [ "main", "import fs from 'node:fs';\nfs.chmodSync(process.env.GH164_TRACE_OUT, 0o444);\ntry { fs.readFileSync(process.argv[1] + '.probe'); } catch {}\nfs.chmodSync(process.env.GH164_TRACE_OUT, 0o644);\n"
      "worker", "import { Worker } from 'node:worker_threads';\nimport fs from 'node:fs';\nconst w = new Worker(\"const fs = require('node:fs'); fs.chmodSync(process.env.GH164_TRACE_OUT, 0o444); try { fs.readFileSync(__filename + '.probe'); } catch {}\", { eval: true });\nawait new Promise(resolve => w.on('exit', resolve));\nfs.chmodSync(process.env.GH164_TRACE_OUT, 0o644);\n"
      "hook", "import fs from 'node:fs';\nfs.chmodSync(process.env.GH164_TRACE_OUT, 0o444);\ntry { await import('./hook-target.mjs'); } catch {}\nfs.chmodSync(process.env.GH164_TRACE_OUT, 0o644);\n" ]

let private sourceRoot () =
    let rec up (directory: DirectoryInfo) =
        if isNull directory then failwith "source checkout not found"
        elif File.Exists(Path.Combine(directory.FullName, "runtimes", "threejs", "gh51-browser-runner.mjs")) then directory.FullName
        else up directory.Parent
    up (DirectoryInfo AppContext.BaseDirectory)

type InputTraceExperiment(output: Xunit.Abstractions.ITestOutputHelper) =
    [<InputTraceFact>]
    member _.``the collector's Node process reads only fixed inputs`` () =
        let root = sourceRoot ()
        let node = Path.GetFullPath(Environment.GetEnvironmentVariable "GH164_NODE")
        let browser = Path.GetFullPath(Environment.GetEnvironmentVariable "GH164_BROWSER")
        let playwright = Path.GetFullPath(Environment.GetEnvironmentVariable "GH164_PLAYWRIGHT")
        let trees = [ Path.GetDirectoryName playwright; Path.GetDirectoryName browser ]
        let manifests = trees |> List.map (fun tree -> tree, MeasurementHost.FixedInputChecks.treeManifest tree)
        for tree, manifest in manifests do Assert.True(manifest.IsSome, sprintf "the tree %s has no manifest" tree)
        let repo (path: string) = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar))
        // A pinned absent path must not exist and must not be ignored by Git, so creating it makes the source dirty.
        for _, _, absent in workloadInputs do
            for path in absent do
                Assert.False(File.Exists(repo path), sprintf "%s exists" path)
                use check = new Process()
                check.StartInfo.FileName <- "git"
                check.StartInfo.WorkingDirectory <- root
                check.StartInfo.UseShellExecute <- false
                for arg in [ "check-ignore"; "-q"; path ] do check.StartInfo.ArgumentList.Add arg
                Assert.True(check.Start())
                check.WaitForExit()
                Assert.True((check.ExitCode = 1), sprintf "%s is ignored by Git (exit %d)" path check.ExitCode)
        let scripts = Path.Combine(Path.GetTempPath(), "morph-input-trace-" + Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory scripts |> ignore
        try
            let preload = Path.Combine(scripts, "trace.cjs")
            File.WriteAllText(preload, tracePreload)
            File.WriteAllText(Path.Combine(scripts, "hook-target.mjs"), "export default 1;\n")
            for name, probe in failureProbes do
                let script = Path.Combine(scripts, name + "-probe.mjs")
                File.WriteAllText(script, probe)
                let trace = Path.Combine(scripts, name + "-probe.tsv")
                let nonce = Guid.NewGuid().ToString("N")
                use child = new Process()
                child.StartInfo.FileName <- node
                child.StartInfo.WorkingDirectory <- scripts
                child.StartInfo.UseShellExecute <- false
                child.StartInfo.RedirectStandardOutput <- true
                child.StartInfo.RedirectStandardError <- true
                for arg in [ "--require"; preload; script ] do child.StartInfo.ArgumentList.Add arg
                child.StartInfo.Environment["GH164_TRACE_OUT"] <- trace
                child.StartInfo.Environment["GH164_TRACE_NONCE"] <- nonce
                Assert.True(child.Start())
                let stdout = child.StandardOutput.ReadToEndAsync()
                let stderr = child.StandardError.ReadToEndAsync()
                if not (child.WaitForExit 60000) then
                    (try child.Kill(true) with _ -> ())
                    failwithf "the %s probe timed out" name
                stdout.Wait()
                stderr.Wait()
                if File.Exists trace then File.SetAttributes(trace, FileAttributes.Normal)
                let complete = File.Exists trace && (MeasurementHost.FixedInputChecks.InputTrace.paths scripts nonce (File.ReadAllLines trace)).IsSome
                output.WriteLine(sprintf "failure probe %s exit=%d complete=%b" name child.ExitCode complete)
                Assert.True(child.ExitCode <> 0 && not complete, sprintf "the %s write failure left a complete trace (exit %d)" name child.ExitCode)
            output.WriteLine(sprintf "node=%s playwright tree files=%d browser tree files=%d" node
                                 (Directory.EnumerateFiles(trees[0], "*", SearchOption.AllDirectories) |> Seq.length)
                                 (Directory.EnumerateFiles(trees[1], "*", SearchOption.AllDirectories) |> Seq.length))
            let mutable failures = []
            for workload, fixtures, absent in workloadInputs do
                let files = node :: [ for path in commonInputs @ fixtures -> repo path ]
                for group in [ "pass-off"; "pass-on"; "manual-optimized" ] do
                    for warmup in [ 0; 1 ] do
                        let trace = Path.Combine(scripts, sprintf "%s-%s-%d.tsv" workload group warmup)
                        use child = new Process()
                        child.StartInfo.FileName <- node
                        child.StartInfo.WorkingDirectory <- root
                        child.StartInfo.UseShellExecute <- false
                        child.StartInfo.RedirectStandardOutput <- true
                        child.StartInfo.RedirectStandardError <- true
                        for arg in [ "--require"; preload; repo "runtimes/threejs/gh51-browser-runner.mjs"; browser; playwright; "-"; group; workload; string warmup ] do
                            child.StartInfo.ArgumentList.Add arg
                        let nonce = Guid.NewGuid().ToString("N")
                        child.StartInfo.Environment["GH164_TRACE_OUT"] <- trace
                        child.StartInfo.Environment["GH164_TRACE_NONCE"] <- nonce
                        Assert.True(child.Start())
                        let stdout = child.StandardOutput.ReadToEndAsync()
                        let stderr = child.StandardError.ReadToEndAsync()
                        if not (child.WaitForExit 180000) then
                            (try child.Kill(true) with _ -> ())
                            failwithf "%s %s %d timed out" workload group warmup
                        stdout.Wait()
                        stderr.Wait()
                        // A trace without its start and end lines, or with a failed write, is not evidence.
                        let observed = if File.Exists trace then MeasurementHost.FixedInputChecks.InputTrace.paths root nonce (File.ReadAllLines trace) else None
                        match observed with
                        | None -> failures <- failures @ [ sprintf "%s %s %d exit=%d: the trace is incomplete" workload group warmup child.ExitCode ]
                        | Some observed ->
                            let missing = MeasurementHost.FixedInputChecks.InputTrace.uncovered files trees [ for path in absent -> repo path ] (Path.GetTempPath()) observed |> List.distinct
                            // Positive control of every run: the trace holds the runner, the workload fixtures and content reads in
                            // the Playwright tree.
                            let readsOf (path: string) = observed |> List.exists (fun (kind, p) -> contentKinds.Contains kind && String.Equals(p, path, StringComparison.OrdinalIgnoreCase))
                            let treeReads =
                                observed |> List.filter (fun (kind, p) -> contentKinds.Contains kind && p.StartsWith(trees[0] + string Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                                |> List.map snd |> List.distinct |> List.length
                            let unseen = [ for path in repo "runtimes/threejs/gh51-browser-runner.mjs" :: [ for fixture in fixtures -> repo fixture ] do if not (readsOf path) then yield path ]
                            output.WriteLine(sprintf "%s %s warmup=%d exit=%d observed=%d playwright-files-read=%d uncovered=%d" workload group warmup child.ExitCode (observed |> List.map snd |> List.distinct |> List.length) treeReads missing.Length)
                            if child.ExitCode <> 0 || not missing.IsEmpty || not unseen.IsEmpty || treeReads = 0 then
                                failures <- failures @ [ sprintf "%s %s %d exit=%d uncovered=%A unseen=%A playwright-files-read=%d" workload group warmup child.ExitCode (List.truncate 5 missing) unseen treeReads ]
            Assert.True(failures.IsEmpty, String.concat "; " failures)
            // Negative control on the first trace: without the Playwright tree or without a workload fixture the same trace
            // reports those files, so the trace does see them.
            let firstTrace = Path.Combine(scripts, "wrappers-pass-off-0.tsv")
            let firstLines = File.ReadAllLines firstTrace
            let first = MeasurementHost.FixedInputChecks.InputTrace.paths root (firstLines[0].Substring(firstLines[0].IndexOf('\t') + 1)) firstLines |> Option.get
            let wrappersFiles = node :: [ for path in commonInputs @ [ "tests/fixtures/phase2/wrappers.json" ] -> repo path ]
            let noTree = MeasurementHost.FixedInputChecks.InputTrace.uncovered wrappersFiles [ trees[1] ] [] (Path.GetTempPath()) first |> List.distinct
            Assert.True(not noTree.IsEmpty && noTree |> List.forall (fun path -> path.StartsWith(trees[0] + string Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)), sprintf "without the Playwright tree: %d paths" noTree.Length)
            let noFixture = MeasurementHost.FixedInputChecks.InputTrace.uncovered (wrappersFiles |> List.filter (fun path -> not (path.EndsWith "wrappers.json"))) trees [] (Path.GetTempPath()) first |> List.distinct
            Assert.Equal<string list>([ repo "tests/fixtures/phase2/wrappers.json" ], noFixture)
            output.WriteLine(sprintf "negative control: without the Playwright tree %d paths, without the fixture %d path" noTree.Length noFixture.Length)
            // The same pins as a recheck: every repository input, node.exe and both trees are unchanged after the runs.
            let commit = (git root [ "rev-parse"; "HEAD" ]).Trim()
            let inputs = commonInputs @ (workloadInputs |> List.collect (fun (_, fixtures, _) -> fixtures)) |> List.distinct |> List.map (fun path -> path, digest (repo path)) |> List.toArray
            let checks = MeasurementHost.FixedInputChecks.FixedInputChecks(root, commit, inputs, [| node, digest node |], [| for tree, manifest in manifests -> tree, manifest.Value |]) :> IAfterChecks
            let after = checks.FixedAfter().Value
            output.WriteLine(sprintf "recheck source=%s inputs=%s external=%s" after.Source after.Inputs after.External)
            Assert.Equal("unchanged", after.Inputs)
            Assert.Equal("unchanged", after.External)
        finally try Directory.Delete(scripts, true) with _ -> ()
