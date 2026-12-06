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

type internal TextSession(host: ITextHost, policy: TextPolicy) =
    do
        if obj.ReferenceEquals(host, null) then nullArg "host"
        if String.IsNullOrEmpty(policy.FontId) then invalidArg "policy" "A font ID is required."
        if not (Double.IsFinite(policy.Scale)) || policy.Scale <= 0. then invalidArg "policy" "Scale must be finite and positive."
        if not (Double.IsFinite(policy.WrapWidth)) || policy.WrapWidth < 0. then invalidArg "policy" "Wrap width must be finite and nonnegative."
    let readiness () =
        match host.FontStatus(policy.FontId) with
        | FontReady -> Ok ()
        | FontPending -> Error { Code = "font-pending"; Severity = "warning"; NodeId = null; Field = "font"; Cause = policy.FontId }
        | FontFailed cause -> Error { Code = "font-failed"; Severity = "error"; NodeId = null; Field = "font"; Cause = cause }
    member _.Measure(text: string) =
        if isNull text then nullArg "text"
        match readiness () with
        | Error error -> Error error
        | Ok () -> Ok (host.Measure(policy, text))
    member _.Draw(text: string) =
        if isNull text then nullArg "text"
        match readiness () with
        | Error error -> Error error
        | Ok () ->
            let size = host.Measure(policy, text)
            host.Draw(policy, text, size)
            Ok ()
