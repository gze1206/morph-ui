module MeasurementHost.PlatformExperiments

open System
open System.IO
open Xunit

// GH-164 AC-9: no-replace publication preserves an existing destination.
[<Fact>]
let ``no replace preserves both files on conflict`` () =
    let root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    try
        let source = Path.Combine(root, "source")
        let destination = Path.Combine(root, "destination")
        File.WriteAllText(source, "source")
        File.WriteAllText(destination, "destination")
        Assert.True(false, "platform no-replace experiment is not implemented")
        Assert.Equal("source", File.ReadAllText(source))
        Assert.Equal("destination", File.ReadAllText(destination))
    finally
        Directory.Delete(root, true)
