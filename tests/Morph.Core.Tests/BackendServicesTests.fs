module Morph.Core.Backend.Tests

open System
open Xunit
open Morph.Core.Backend

type internal TextHost() =
    let mutable status = FontPending
    let measurements = Collections.Generic.List<TextPolicy * string>()
    let draws = Collections.Generic.List<TextPolicy * string * TextSize>()
    member _.Status with get () = status and set value = status <- value
    member _.Measurements = measurements
    member _.Draws = draws
    interface ITextHost with
        member _.FontStatus(_fontId) = status
        member _.Measure(policy, text) =
            measurements.Add(policy, text)
            { Width = float text.Length * policy.Scale; Height = policy.WrapWidth }
        member _.Draw(policy, text, size) = draws.Add(policy, text, size)

[<Fact>]
let ``GH-46 AC-5 text readiness and matching measure draw policy`` () =
    let host = TextHost()
    let policy = { FontId = "ui"; Scale = 2.; WrapWidth = 40. }
    let session = TextSession(host, policy)
    match session.Measure("hello") with
    | Error diagnostic -> Assert.Equal("font-pending", diagnostic.Code)
    | Ok _ -> failwith "Pending font must not measure."
    Assert.Empty(host.Measurements)
    match session.Draw("hello") with
    | Error diagnostic -> Assert.Equal("font-pending", diagnostic.Code)
    | Ok () -> failwith "Pending font must not draw."
    Assert.Empty(host.Draws)
    host.Status <- FontFailed "missing"
    match session.Draw("hello") with
    | Error diagnostic -> Assert.Equal("font-failed", diagnostic.Code); Assert.Equal("missing", diagnostic.Cause)
    | Ok () -> failwith "Failed font must not draw."
    host.Status <- FontReady
    let measured = session.Measure("hello") |> Result.defaultWith (fun error -> failwith error.Code)
    session.Draw("hello") |> Result.defaultWith (fun error -> failwith error.Code)
    Assert.Equal(2, host.Measurements.Count)
    Assert.Equal((policy, "hello"), host.Measurements[0])
    let drawnPolicy, drawnText, drawnSize = host.Draws[0]
    Assert.Equal(policy, drawnPolicy)
    Assert.Equal("hello", drawnText)
    Assert.Equal(measured, drawnSize)
