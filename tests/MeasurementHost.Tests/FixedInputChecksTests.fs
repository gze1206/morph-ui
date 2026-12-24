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
