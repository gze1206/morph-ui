module MeasurementBrowser.Program

open System
open System.IO
open System.Security.Cryptography
open System.Text.Json
open Microsoft.Playwright

let private hashFile path =
    use input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
    Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant()

let private observe (path: string) = task {
    if not (Path.IsPathFullyQualified(path)) || not (File.Exists(path)) then invalidArg "browser" "Expected an absolute file path"
    let attributes = File.GetAttributes(path)
    if (attributes &&& (FileAttributes.Directory ||| FileAttributes.ReparsePoint)) <> enum<FileAttributes>(0) then invalidArg "browser" "Expected a regular file"
    let before = hashFile path
    use! playwright = Playwright.CreateAsync()
    let options = BrowserTypeLaunchOptions(ExecutablePath = path, Headless = Nullable(true), Timeout = Nullable(30000.0f))
    let! browser = playwright.Chromium.LaunchAsync(options)
    let version =
        try browser.Version
        finally browser.CloseAsync().GetAwaiter().GetResult()
    if String.IsNullOrWhiteSpace(version) || before <> hashFile path then invalidArg "browser" "Observation changed"
    return JsonSerializer.Serialize({| version = version; sha256 = before; playwright = "1.56.0" |}) + "\n"
}

[<EntryPoint>]
let main args =
    try
        match args with
        | [| "observe-browser"; path |] ->
            let output = observe path |> fun work -> work.GetAwaiter().GetResult()
            Console.Write(output)
            0
        | _ -> invalidArg "args" "Invalid operation"
    with _ ->
        Console.Error.Write("invalid-input\n")
        1
