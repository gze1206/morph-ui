namespace Morph.Core.Backend

open System

// Internal service experiments; public contracts are settled after engine prototypes.
[<Struct>]
type internal TextPolicy = { FontId: string; Scale: float; WrapWidth: float }
[<Struct>]
type internal TextSize = { Width: float; Height: float }
type internal FontStatus = FontPending | FontReady | FontFailed of string
[<Struct>]
type internal ServiceDiagnostic = { Code: string; Severity: string; NodeId: string; Field: string; Cause: string }

type internal ITextHost =
    abstract FontStatus: string -> FontStatus
    abstract Measure: TextPolicy * string -> TextSize
    abstract Draw: TextPolicy * string * TextSize -> unit

type internal TextSession(host: ITextHost, policy: TextPolicy, ?fallbackFontId: string) =
    do
        if obj.ReferenceEquals(host, null) then nullArg "host"
        if String.IsNullOrEmpty(policy.FontId) then invalidArg "policy" "A font ID is required."
        if not (Double.IsFinite(policy.Scale)) || policy.Scale <= 0. then invalidArg "policy" "Scale must be finite and positive."
        if not (Double.IsFinite(policy.WrapWidth)) || policy.WrapWidth < 0. then invalidArg "policy" "Wrap width must be finite and nonnegative."
    let status selected =
        match host.FontStatus(selected.FontId) with
        | FontReady -> Ok selected
        | FontPending -> Error { Code = "font-pending"; Severity = "warning"; NodeId = null; Field = "font"; Cause = selected.FontId }
        | FontFailed cause -> Error { Code = "font-failed"; Severity = "error"; NodeId = null; Field = "font"; Cause = cause }
    let readiness () =
        match status policy, fallbackFontId with
        | Error error, Some fallback when error.Code = "font-failed" && not (String.IsNullOrEmpty(fallback)) ->
            status { policy with FontId = fallback }
        | result, _ -> result
    member _.Measure(text: string) =
        if isNull text then nullArg "text"
        match readiness () with
        | Error error -> Error error
        | Ok selected -> Ok (host.Measure(selected, text))
    member _.Draw(text: string) =
        if isNull text then nullArg "text"
        match readiness () with
        | Error error -> Error error
        | Ok selected ->
            let size = host.Measure(selected, text)
            host.Draw(selected, text, size)
            Ok ()