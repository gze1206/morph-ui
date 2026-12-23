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

