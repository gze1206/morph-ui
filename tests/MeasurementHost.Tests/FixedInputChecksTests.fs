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
    finally
        if Directory.Exists root then
            for file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories) do File.SetAttributes(file, FileAttributes.Normal)
            Directory.Delete(root, true)
        if File.Exists external then File.Delete external
