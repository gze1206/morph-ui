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

// GH-164 AC-9: all opened directory handles remain held until the observation is disposed.
[<Fact>]
let ``valid chain holds every component`` () =
    let result, released = run None id ["child"]
    Assert.True(result.IsSome)
    Assert.Empty(released)
    result.Value.Dispose()
    Assert.True(released.ToArray() = [| @"C:\trusted\child"; root |])

// GH-164 AC-9: failures and mismatches release every opened component.
[<Fact>]
let ``failed observation closes handles`` () =
    for failure in ["open:"; "id:"; "path:"] do
        for path in [root; @"C:\trusted\child"] do
            let result, _ = run (Some (failure + path)) id ["child"]
            Assert.True(result.IsNone)
    let result, released = run None (fun p -> if p = root then p else p + "-other") ["child"]
    Assert.True(result.IsNone)
    Assert.True(released.ToArray() = [| @"C:\trusted\child"; root |])

// GH-164 AC-9: traversal, aliases and non-component input cannot escape the trusted root.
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
