namespace FSharpConsumer

open Morph.Core.Backend

module Consumer =
    let observe (backend: IBackend) (document: Morph.Core.Document) =
        let mutable instance = Unchecked.defaultof<IBackendInstance>
        let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
        if not (backend.TryCreate(document, [| BackendCapabilities.Render |], &instance, &diagnostic)) then failwith diagnostic.Code
        use instance = instance
        instance.SetState("score", "11")
        if instance.TryReplace(Unchecked.defaultof<Morph.Core.Document>, &diagnostic) then failwith "Invalid document was accepted."
        if diagnostic.Code <> "invalid-document" then failwith "Diagnostic was lost."
        instance.GetState("score")

    // GH-46 AC-16: consume optional diagnostics from an independently implemented backend.
    let observeDiagnostics (backend: IBackend) (document: Morph.Core.Document) =
        match backend with
        | :? IBackendWithDiagnostics as diagnosticBackend ->
            let mutable seen = Unchecked.defaultof<BackendDiagnostic>
            let sink = { new IBackendDiagnosticSink with member _.Emit(value) = seen <- value }
            let mutable instance = Unchecked.defaultof<IBackendInstance>
            let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
            if not (diagnosticBackend.TryCreateWithDiagnostics(document, [||], sink, &instance, &diagnostic)) then failwith diagnostic.Code
            use instance = instance
            if instance.TryReplace(Unchecked.defaultof<Morph.Core.Document>, &diagnostic) then failwith "Invalid replacement was accepted."
            if isNull (box seen) || seen.Code <> diagnostic.Code then failwith "Sink did not observe failure."
            seen.Code
        | _ -> failwith "Diagnostic capability is unavailable."
