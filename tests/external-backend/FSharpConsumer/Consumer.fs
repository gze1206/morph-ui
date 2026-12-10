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
