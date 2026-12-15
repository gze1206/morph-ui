module MeasurementHost.Program

open System
open System.Security.Cryptography

[<EntryPoint>]
let main args =
    match args with
    | [| "sha256" |] ->
        use input = Console.OpenStandardInput()
        let digest = SHA256.HashData input
        Console.WriteLine(Convert.ToHexString(digest).ToLowerInvariant())
        0
    | _ ->
        eprintfn "Usage: MeasurementHost sha256"
        1
