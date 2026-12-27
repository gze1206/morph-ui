module MeasurementHost.WindowsPathObservationTests

open System
open System.IO
open Xunit
open MeasurementHost.RootObservation
open MeasurementHost.WindowsPathObservation

let private root = @"C:\trusted"
let private rootId = { Volume = 1UL; IdLow = 2UL; IdHigh = 0UL }
let private childId = { Volume = 1UL; IdLow = 3UL; IdHigh = 0UL }

type private Handle(path: string, released: ResizeArray<string>) =
    member _.Path = path
    interface IDisposable with member _.Dispose() = released.Add(path)

let private run failAt mutate parts =
    let released = ResizeArray<string>()
    let ops = { new IOps with
                    member _.ValidRoot path = path = root
                    member _.Combine(parent, part) = parent.TrimEnd('\\') + "\\" + part
                    member _.Open(path) =
                        if failAt = Some ("open:" + path) then raise (IOException())
                        new Handle(path, released) :> IDisposable
                    member _.Identity(h) =
                        let p = (h :?> Handle).Path
                        if failAt = Some ("id:" + p) then None
                        elif p = root then Some rootId else Some childId
                    member _.FinalPath(h) =
                        let p = (h :?> Handle).Path
                        if failAt = Some ("path:" + p) then None else Some (mutate p) }
    let result = check ops root rootId parts
    result, released

// GH-164: all opened directory handles remain held until the observation is disposed.
[<Fact>]
let ``valid chain holds every component`` () =
    let result, released = run None id ["child"]
    Assert.True(result.IsSome)
    Assert.Empty(released)
    result.Value.Dispose()
    Assert.True(released.ToArray() = [| @"C:\trusted\child"; root |])

// GH-164: failures and mismatches release every opened component.
[<Fact>]
let ``failed observation closes handles`` () =
    for failure in ["open:"; "id:"; "path:"] do
        for path in [root; @"C:\trusted\child"] do
            let result, released = run (Some (failure + path)) id ["child"]
            Assert.True(result.IsNone)
            let expected =
                if path = root then
                    if failure = "open:" then [||] else [| root |]
                elif failure = "open:" then [| root |]
                else [| @"C:\trusted\child"; root |]
            Assert.True(released.ToArray() = expected)
    let result, released = run None (fun p -> if p = root then p else p + "-other") ["child"]
    Assert.True(result.IsNone)
    Assert.True(released.ToArray() = [| @"C:\trusted\child"; root |])

// GH-164: traversal, aliases and non-component input cannot escape the trusted root.
[<Theory>]
[<InlineData("..")>]
[<InlineData(".")>]
[<InlineData("a\\b")>]
[<InlineData("a/b")>]
[<InlineData("name.")>]
[<InlineData("name ")>]
[<InlineData("a:b")>]
[<InlineData("")>]
let ``invalid components are rejected`` part =
    let result, released = run None id [part]
    Assert.True(result.IsNone)
    Assert.Empty(released)

[<Fact>]
let ``invalid root and path operation failures are rejected before opening`` () =
    for mode in [0; 1; 2] do
        let mutable opened = false
        let ops = { new IOps with
                        member _.ValidRoot _ =
                            if mode = 1 then raise (IOException("root validation"))
                            mode <> 0
                        member _.Combine(_, _) = raise (IOException("path combination"))
                        member _.Open _ = opened <- true; null
                        member _.Identity _ = None
                        member _.FinalPath _ = None }
        Assert.True((check ops root rootId ["child"]).IsNone)
        Assert.False(opened)

open System.Runtime.InteropServices
open Microsoft.Win32.SafeHandles

[<DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)>]
extern SafeFileHandle private CreateFileW(string path, uint32 access, uint32 share, nativeint security, uint32 creation, uint32 flags, nativeint templateHandle)

// GH-164: use real handles for each component and reject a junction before its child is opened.
[<MeasurementHost.PlatformExperiments.WindowsFact>]
let ``windows observes real directories and rejects a junction`` () =
    if OperatingSystem.IsWindows() then
        let root = Path.Combine(Path.GetTempPath(), "morph-path-" + Guid.NewGuid().ToString("N"))
        let child = Path.Combine(root, "child")
        let link = Path.Combine(root, "junction")
        Directory.CreateDirectory(child) |> ignore
        try
            use handle = CreateFileW(root, 0u, 7u, 0n, 3u, 0x02200000u, 0n)
            let identity = MeasurementHost.RootObservation.observe handle
            Assert.True(identity.IsSome)
            handle.Dispose()
            Assert.True((observe (root + @"\.") identity.Value []).IsNone)
            use lease = (observe root identity.Value ["child"]).Value
            Directory.Move(child, child + "-moved")
            Assert.True((observe root identity.Value ["child"]).IsNone)
            Directory.Move(child + "-moved", child)
            lease.Dispose()
            let start = System.Diagnostics.ProcessStartInfo("cmd.exe")
            start.UseShellExecute <- false
            start.CreateNoWindow <- true
            start.ArgumentList.Add("/c")
            start.ArgumentList.Add("mklink")
            start.ArgumentList.Add("/J")
            start.ArgumentList.Add(link)
            start.ArgumentList.Add(child)
            use proc = System.Diagnostics.Process.Start(start)
            proc.WaitForExit()
            Assert.Equal(0, proc.ExitCode)
            Assert.True((observe root identity.Value ["junction"]).IsNone)
            Assert.True((observe root identity.Value ["junction"; "missing"]).IsNone)
            Directory.Delete(link)
            Assert.True((observe root { identity.Value with IdLow = identity.Value.IdLow ^^^ 1UL } ["child"]).IsNone)
        finally Directory.Delete(root, true)

type NonWindowsFactAttribute() as this =
    inherit FactAttribute()
    do if OperatingSystem.IsWindows() then this.Skip <- "Non-Windows refusal requires a non-Windows platform"

[<NonWindowsFact>]
let ``non windows observation is refused`` () =
    Assert.True((observe root rootId ["child"]).IsNone)

// GH-164: root identity mismatch and malformed final-path observations fail closed.
[<Fact>]
let ``root and final path mismatches are rejected`` () =
    let badRoot = { rootId with IdLow = 99UL }
    let released = ResizeArray<string>()
    let ops = { new IOps with
                    member _.ValidRoot path = path = root
                    member _.Combine(parent, part) = parent.TrimEnd('\\') + "\\" + part
                    member _.Open path = new Handle(path, released) :> IDisposable
                    member _.Identity _ = Some rootId
                    member _.FinalPath _ = Some root }
    Assert.True((check ops root badRoot []).IsNone)
    Assert.True(released.ToArray() = [| root |])
    let result, _ = run None (fun _ -> null) ["child"]
    Assert.True(result.IsNone)
    let result, _ = run None id ["child"; "child"]
    Assert.True(result.IsNone)

// GH-164: a changed handle observation during the second pass is rejected and released.
[<Fact>]
let ``recheck rejects changed identity and final path`` () =
    for changePath in [false; true] do
        let released = ResizeArray<string>()
        let mutable identities = 0
        let mutable paths = 0
        let ops = { new IOps with
                        member _.ValidRoot path = path = root
                        member _.Combine(parent, part) = parent.TrimEnd('\\') + "\\" + part
                        member _.Open path = new Handle(path, released) :> IDisposable
                        member _.Identity _ =
                            identities <- identities + 1
                            if identities > 1 && not changePath then Some childId else Some rootId
                        member _.FinalPath _ =
                            paths <- paths + 1
                            if paths > 1 && changePath then Some (root + "-moved") else Some root }
        Assert.True((check ops root rootId []).IsNone)
        Assert.True(released.ToArray() = [| root |])

let private junction (link: string) (target: string) =
    use mklink = Diagnostics.Process.Start(Diagnostics.ProcessStartInfo("cmd.exe", [| "/c"; "mklink"; "/J"; link; target |], UseShellExecute = false, RedirectStandardOutput = true))
    mklink.StandardOutput.ReadToEnd() |> ignore
    mklink.WaitForExit()
    Assert.True(Directory.Exists link, "junction was not created")

// Remaining list item 14: every directory from the drive root to the parent of a path is opened without following reparse
// points and held without delete sharing, so none of them can be renamed while held; a junction on the way is refused.
[<Fact>]
let ``ancestors of a path are held and contain no reparse point`` () =
    if OperatingSystem.IsWindows() then
        let root = Path.Combine(Path.GetTempPath(), "morph-ancestors-" + Guid.NewGuid().ToString("N"))
        let inner = Path.Combine(root, "a", "b")
        Directory.CreateDirectory(inner) |> ignore
        let file = Path.Combine(inner, "setting.json")
        File.WriteAllText(file, "{}")
        try
            match holdAncestors file with
            | Some held ->
                Assert.False(held.Parent.IsInvalid)
                // The parent has no open child, so only its own handle's sharing refuses the rename.
                Assert.Null(Record.Exception(fun () -> File.Move(file, file + ".moved")))
                File.Move(file + ".moved", file)
                Assert.True(Record.Exception(fun () -> Directory.Move(inner, Path.Combine(root, "a", "c"))) <> null, "the held parent was renamed")
                Assert.True(Record.Exception(fun () -> Directory.Move(Path.Combine(root, "a"), Path.Combine(root, "c"))) <> null, "a held ancestor was renamed")
                (held :> IDisposable).Dispose()
                Directory.Move(inner, Path.Combine(root, "a", "c"))
                Directory.Move(Path.Combine(root, "a", "c"), inner)
                Directory.Move(Path.Combine(root, "a"), Path.Combine(root, "c"))
                Directory.Move(Path.Combine(root, "c"), Path.Combine(root, "a"))
            | None -> failwith "ancestors were not held"
            // The parent of a directory path is held the same way.
            match holdAncestors inner with
            | Some held -> (held :> IDisposable).Dispose()
            | None -> failwith "ancestors were not held"
            let link = Path.Combine(root, "link")
            junction link (Path.Combine(root, "a"))
            Assert.True((holdAncestors (Path.Combine(link, "b", "setting.json"))).IsNone)
            Assert.True((holdAncestors (Path.Combine(link, "b"))).IsNone)
            Directory.Delete(link)
            for path in [ null; ""; "relative\\setting.json"; @"\\localhost\C$\setting.json"; @"C:\"; Path.Combine(root, "missing", "setting.json") ] do
                Assert.True((holdAncestors path).IsNone, sprintf "%A was held" path)
        finally Directory.Delete(root, true)
    else Assert.True((holdAncestors "/tmp/setting.json").IsNone)
