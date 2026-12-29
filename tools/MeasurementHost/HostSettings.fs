module MeasurementHost.HostSettings

// Item 192, remaining list item 9, decision 1: the host settings file. It is an administrator-owned local setting at a fixed
// path outside the management directory, because the runner account writes the registry and the barrier there and must
// not change its trust settings. The formal lock reads it under the rules of remaining list item 14
// (`FormalLock.readHostSettings`), and the approver-signed host evidence record carries the SHA-256 of its bytes, so a
// changed setting does not qualify the host until the approver signs a new record. This module only reads the bytes.
open System
open System.IO
open System.Security.Cryptography
open System.Text
open System.Text.Json
open System.Text.RegularExpressions

/// What the host settings file holds: the management directory, the signed host evidence record file and the deployed
/// service and observer versions the host observation reports.
type Settings = { ManagementDirectory: string; HostEvidence: string; ServiceVersion: string; ObserverVersion: string }

[<Literal>]
let Schema = "gh164-host-settings-v1"

[<Literal>]
let FileName = "host-settings.json"

/// The largest host settings file in bytes; a larger file is refused before it is decoded.
[<Literal>]
let MaxBytes = 65536

/// The fixed location: `%ProgramData%\morph-ui\gh164\host-settings.json`.
let defaultPath () =
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "morph-ui", "gh164", FileName)

/// The SHA-256 of the exact file bytes, in lowercase hexadecimal; the host evidence record carries this value.
let hash (bytes: byte array) = (SHA256.HashData bytes |> Convert.ToHexString).ToLowerInvariant()

let private keys = set [ "schema"; "managementDirectory"; "hostEvidence"; "serviceVersion"; "observerVersion" ]
let private version = Regex(@"\A[A-Za-z0-9][A-Za-z0-9._+-]{0,127}\z", RegexOptions.CultureInvariant)
let private strict = UTF8Encoding(false, true)

// A local drive path in full form: a drive letter, `:\` and one or more names separated by single backslashes. No name is
// empty, ends with a dot or a space (so none is `.` or `..`), or holds a control character or one of `<>:"/\|?*`. Device, share and
// extended-length prefixes, forward slashes and a final separator do not match.
let private name = Regex(@"\A[^\x00-\x1f<>:""/\\|?*]*[^\x00-\x1f<>:""/\\|?*. ]\z", RegexOptions.CultureInvariant)

/// Whether `value` is a local drive path in full form (see above), shorter than 260 characters.
let localPath (value: string) =
    not (isNull value) && value.Length > 3 && value.Length < 260 && Char.IsAsciiLetter value[0] && value[1] = ':' && value[2] = '\\' &&
    value.Substring(3).Split('\\') |> Array.forall name.IsMatch

/// Whether `path` is `directory` or inside it, ignoring case as Windows paths do.
let inside (directory: string) (path: string) =
    String.Equals(path, directory, StringComparison.OrdinalIgnoreCase) ||
    path.StartsWith(directory.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)

/// The settings of exact file bytes: BOM-free strict UTF-8 of at most `MaxBytes` bytes holding one JSON object with exactly
/// the keys `schema`, `managementDirectory`, `hostEvidence`, `serviceVersion` and `observerVersion` in any order and
/// whitespace, each once and each a string. The schema is `gh164-host-settings-v1`; both paths are local drive paths in full
/// form and the record file is not inside the management directory; each version is 1 to 128 characters of letters,
/// digits and `._+-`, starting with a letter or digit. None refuses.
let parse (bytes: byte array) : Settings option =
    // Not implemented yet.
    if true then None else
    try
        if isNull bytes || bytes.Length > MaxBytes then None else
        use document = JsonDocument.Parse(strict.GetString bytes)
        let root = document.RootElement
        if root.ValueKind <> JsonValueKind.Object then None else
        let properties = root.EnumerateObject() |> List.ofSeq
        // As many properties as known names and every name known: no duplicate, missing or unknown key.
        if properties.Length <> keys.Count || set (properties |> List.map (fun p -> p.Name)) <> keys then None
        elif properties |> List.exists (fun p -> p.Value.ValueKind <> JsonValueKind.String) then None else
        let text (key: string) = (properties |> List.find (fun p -> p.Name = key)).Value.GetString()
        let settings =
            { ManagementDirectory = text "managementDirectory"; HostEvidence = text "hostEvidence"
              ServiceVersion = text "serviceVersion"; ObserverVersion = text "observerVersion" }
        if text "schema" <> Schema then None
        elif not (localPath settings.ManagementDirectory && localPath settings.HostEvidence) then None
        elif inside settings.ManagementDirectory settings.HostEvidence then None
        elif not (version.IsMatch settings.ServiceVersion && version.IsMatch settings.ObserverVersion) then None
        else Some settings
    with _ -> None
