module MeasurementHost.FilePublicationTests

open System
open System.IO
open System.Reflection
open System.Text
open Xunit

// GH-164 AC-9: publishing never replaces existing bytes, including on a retry.
[<Fact>]
let ``file publisher preserves an existing destination`` () =
    let publisher = Assembly.Load("MeasurementHost").GetType("MeasurementHost.FilePublication")
    Assert.True(not (isNull publisher), "file publication adapter is missing")
    let methodInfo = publisher.GetMethod("Publish")
    Assert.True(not (isNull methodInfo), "file publication entry point is missing")
    let directory = Path.Combine(Path.GetTempPath(), "gh164-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(directory) |> ignore
    try
        let destination = Path.Combine(directory, "result")
        File.WriteAllText(destination, "original")
        let result = methodInfo.Invoke(null, [| box directory; box "result"; box (Encoding.UTF8.GetBytes("new")) |])
        Assert.True(string result <> "Durable")
        Assert.Equal("original", File.ReadAllText(destination))
    finally
        Directory.Delete(directory, true)


// GH-164 AC-9: a successful publication is complete; a retry cannot alter it.
[<Fact>]
let ``file publisher writes complete bytes and preserves them on retry`` () =
    let directory = Path.Combine(Path.GetTempPath(), "gh164-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(directory) |> ignore
    try
        let expected = Encoding.UTF8.GetBytes("complete payload")
        let first = MeasurementHost.FilePublication.Publish directory "result" expected
        // A platform that cannot flush the directory must not claim durability.
        Assert.True(first = MeasurementHost.FormalAttempt.Durable || first = MeasurementHost.FormalAttempt.Uncertain)
        Assert.Equal<byte>(expected, File.ReadAllBytes(Path.Combine(directory, "result")))
        let second = MeasurementHost.FilePublication.Publish directory "result" (Encoding.UTF8.GetBytes("different"))
        Assert.NotEqual<MeasurementHost.FormalAttempt.Publication>(MeasurementHost.FormalAttempt.Durable, second)
        Assert.Equal<byte>(expected, File.ReadAllBytes(Path.Combine(directory, "result")))
    finally Directory.Delete(directory, true)

// GH-164 AC-9: a caller cannot direct this adapter outside its supplied directory.
[<Fact>]
let ``file publisher rejects non leaf names before writing`` () =
    let directory = Path.Combine(Path.GetTempPath(), "gh164-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(directory) |> ignore
    try
        for name in [ ""; "."; ".."; "../outside"; "child/file"; "child\\file"; "C:outside" ] do
            Assert.Equal(MeasurementHost.FormalAttempt.Failed, MeasurementHost.FilePublication.Publish directory name [| 1uy |])
        Assert.Empty(Directory.GetFileSystemEntries(directory))
    finally Directory.Delete(directory, true)
