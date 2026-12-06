module Morph.Core.Backend.Tests

open System
open Xunit
open Morph.Core.Backend

type internal TextHost() =
    let mutable status = FontPending
    let statuses = Collections.Generic.Dictionary<string, FontStatus>()
    let measurements = Collections.Generic.List<TextPolicy * string>()
    let draws = Collections.Generic.List<TextPolicy * string * TextSize>()
    member _.Status with get () = status and set value = status <- value
    member _.SetFontStatus(id, value) = statuses[id] <- value
    member _.Measurements = measurements
    member _.Draws = draws
    interface ITextHost with
        member _.FontStatus(fontId) =
            match statuses.TryGetValue(fontId) with
            | true, value -> value
            | false, _ -> status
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

[<Fact>]
let ``GH-46 AC-5 explicit fallback retains policy for measurement and drawing`` () =
    let host = TextHost()
    host.SetFontStatus("primary", FontFailed "missing")
    host.SetFontStatus("fallback", FontPending)
    let policy = { FontId = "primary"; Scale = 1.5; WrapWidth = 80. }
    let session = TextSession(host, policy, fallbackFontId = "fallback")
    match session.Draw("hello") with
    | Error diagnostic -> Assert.Equal("font-pending", diagnostic.Code); Assert.Equal("fallback", diagnostic.Cause)
    | Ok () -> failwith "Pending fallback must not draw."
    host.SetFontStatus("fallback", FontReady)
    session.Draw("hello") |> Result.defaultWith (fun error -> failwith error.Code)
    let measuredPolicy, _ = host.Measurements[0]
    let drawnPolicy, _, _ = host.Draws[0]
    Assert.Equal("fallback", measuredPolicy.FontId)
    Assert.Equal(1.5, measuredPolicy.Scale)
    Assert.Equal(80., measuredPolicy.WrapWidth)
    Assert.Equal(measuredPolicy, drawnPolicy)
