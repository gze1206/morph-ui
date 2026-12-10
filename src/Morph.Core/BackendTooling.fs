namespace Morph.Core.Backend

open System
open Morph.Core

[<Struct>]
type internal ToolEnvironment = { Target: string; Required: BackendCapability array }
[<Struct>]
type internal Artifact = { Path: string; Bytes: byte array }

type internal IArtifactEmitter =
    abstract Emit: Document * ToolEnvironment -> Result<Artifact array, ServiceDiagnostic>

module internal Tooling =
    let private error code field cause : Result<Artifact array, ServiceDiagnostic> =
        Error { Code = code; Severity = "error"; NodeId = null; Field = field; Cause = cause }
    let private validPath (path: string) =
        not (String.IsNullOrEmpty(path)) && not (path.StartsWith("/", StringComparison.Ordinal))
        && not (path.Contains('\\')) && not (path.Contains(':')) && not (path.Contains('\u0000'))
        && (path.Split('/') |> Array.forall (fun part -> part <> "" && part <> "." && part <> ".."))
    let private capabilityFailure (required: BackendCapability array) =
        let mutable failure = None
        let mutable i = 0
        while i < required.Length && failure.IsNone do
            let capability = required[i]
            if not (BackendCapabilities.IsValidName capability.Name) then
                failure <- Some ("invalid-capability-name", "Invalid capability name.")
            elif capability.Version <= 0 then
                failure <- Some ("invalid-capability-version", capability.Name + "@" + string capability.Version)
            elif capability.Name <> BackendCapabilities.ToolEmit.Name then
                failure <- Some ("unsupported-capability", capability.Name)
            elif capability.Version <> BackendCapabilities.ToolEmit.Version then
                failure <- Some ("unsupported-capability-version", capability.Name + "@" + string capability.Version)
            i <- i + 1
        failure
    let emit (emitter: IArtifactEmitter) (document: Document) (environment: ToolEnvironment) =
        if obj.ReferenceEquals(emitter, null) then error "invalid-emitter" "emitter" "Emitter is null."
        elif obj.ReferenceEquals(document, null) then error "invalid-document" "document" "Document is null."
        elif document.version <> 1 then error "unsupported-version" "version" (document.version.ToString(Globalization.CultureInfo.InvariantCulture))
        elif not (Validation.valid document) then error "invalid-document" "document" "Document does not satisfy UIL v1."
        elif String.IsNullOrEmpty(environment.Target) then error "invalid-target" "target" "Target is required."
        elif isNull environment.Required then error "invalid-capabilities" "capability" "Required capabilities are null."
        else
            match capabilityFailure environment.Required with
            | Some (code, cause) -> error code "capability" cause
            | None ->
              try
                match emitter.Emit(Snapshot.document document, environment) with
                | Error diagnostic -> Error diagnostic
                | Ok artifacts when isNull artifacts -> error "invalid-artifacts" "artifacts" "Artifact list is null."
                | Ok artifacts ->
                    let names = Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    let mutable failure = None
                    let mutable i = 0
                    while i < artifacts.Length && failure.IsNone do
                        let artifact = artifacts[i]
                        if not (validPath artifact.Path) then failure <- Some ("invalid-artifact-path", "path", artifact.Path)
                        elif isNull artifact.Bytes then failure <- Some ("invalid-artifact", "bytes", artifact.Path)
                        elif not (names.Add(artifact.Path)) then failure <- Some ("artifact-collision", "path", artifact.Path)
                        i <- i + 1
                    let mutable j = 0
                    while j < artifacts.Length && failure.IsNone do
                        let path = artifacts[j].Path
                        let mutable slash = path.IndexOf('/')
                        while slash >= 0 && failure.IsNone do
                            if names.Contains(path.Substring(0, slash)) then failure <- Some ("artifact-collision", "path", path)
                            slash <- path.IndexOf('/', slash + 1)
                        j <- j + 1
                    match failure with
                    | Some (code, field, cause) -> error code field cause
                    | None ->
                        let copy = Array.map (fun artifact -> { artifact with Bytes = Array.copy artifact.Bytes }) artifacts
                        Array.sortInPlaceWith (fun a b -> StringComparer.Ordinal.Compare(a.Path, b.Path)) copy
                        Ok copy
              with errorValue -> error "emitter-failed" "emitter" errorValue.Message

type internal MemoryArtifactEmitter() =
    interface IArtifactEmitter with
        member _.Emit(document, environment) =
            if environment.Target <> "memory" then
                Error { Code = "unsupported-target"; Severity = "error"; NodeId = null; Field = "target"; Cause = environment.Target }
            else
                let bytes = Text.Encoding.UTF8.GetBytes(Json.serialize document)
                Ok [| { Path = "document.uil.json"; Bytes = bytes } |]
