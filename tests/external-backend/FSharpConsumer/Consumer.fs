namespace FSharpConsumer

open Morph.Core.Backend

module Consumer =
    let observe (backend: IBackend) =
        let mutable instance = Unchecked.defaultof<IBackendInstance>
        let mutable diagnostic = Unchecked.defaultof<BackendDiagnostic>
        backend.TryCreate(Unchecked.defaultof<Morph.Core.Document>, [||], &instance, &diagnostic) |> ignore
        diagnostic.Code
