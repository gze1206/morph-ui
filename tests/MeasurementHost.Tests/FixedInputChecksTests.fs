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
    let expected = expectedManifest [ line "index.mjs" "index"; "- - lib"; line "lib/a.js" "a" ]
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

// Remaining list item 12: the trace comparison. A path the collector's Node process read is covered when it is a pinned
// file, inside a pinned tree, a directory above a pinned path, a pinned absent path or Playwright's own temporary profile;
// every other path is reported.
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
    let covered =
        [ repo "collector.mjs"; repo "input.json"; at [ root; "node.exe" ]; tree; at [ tree; "lib"; "server.js" ]; at [ root; "repository" ]; root
          Path.GetPathRoot root; repo "missing.png"; at [ temporary; "playwright_chromiumdev_profile-abc"; "Default"; "LOG" ]
          at [ temporary; "playwright-artifacts-xyz" ]; repo "collector.mjs" + string Path.DirectorySeparatorChar ]
    Assert.Equal<string list>([], uncovered covered)
    let outside =
        [ repo "other.js"; at [ root; "playwright-other"; "index.js" ]; at [ root; "repository"; "input.json.bak" ]; at [ tree + "x"; "a.js" ]
          at [ temporary; "other"; "file" ]; at [ temporary; "x-playwright_chromiumdev_profile-abc" ]; temporary; at [ root; "repository"; "sub"; "input.json" ]
          "relative.js"; ""; null ]
    for path in outside do
        Assert.True((uncovered [ path ] = [ path ]), sprintf "%A was covered" path)
    if OperatingSystem.IsWindows() then
        Assert.Equal<string list>([], uncovered [ (repo "COLLECTOR.mjs"); (at [ tree; "LIB"; "x.js" ]) ])
    // Trace lines: "kind<TAB>value". file: URLs are decoded, node: and data: URLs and the argv/exec lines are not inputs,
    // relative values resolve against the working directory and a line without a kind is malformed.
    let working = at [ root; "repository" ]
    let url = Uri(repo "a b.js").AbsoluteUri
    let lines = [ "cjs\t" + repo "collector.mjs"; "esm\t" + url; "esm\tnode:fs"; "esm\tdata:text/javascript,1"; "argv\tnode.exe x"; "exec\tnode.exe"; "fs.readFileSync\tinput.json" ]
    Assert.Equal(Some [ repo "collector.mjs"; repo "a b.js"; repo "input.json" ], MeasurementHost.FixedInputChecks.InputTrace.paths working lines)
    for bad in [ "no-kind"; "\tvalue"; "cjs\t"; "esm\thttp://example.invalid/a.js" ] do
        Assert.True((MeasurementHost.FixedInputChecks.InputTrace.paths working [ bad ]).IsNone, sprintf "%A was read" bad)
