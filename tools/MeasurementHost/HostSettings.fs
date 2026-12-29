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

/// Decision 3: where the host reaches the anchor service, and what it pins there. The address is a private IP literal
/// (no DNS name), the server name is only checked in the TLS server certificate, and the client accepts only the private
/// certificate authority with this certificate SHA-256 and a service certificate with this public key SHA-256.
type ServiceEndpoint = { Address: string; Port: int; ServerName: string; CaSha256: string; KeySha256: string }

/// Decision 3: where the host reads the observer log, and the SHA-256 of the certificate authority certificate the read TLS
/// is pinned to. The object store provider is not chosen yet, so the URL is only required to be present.
type ObserverEndpoint = { ReadUrl: string; ReadCaSha256: string }

/// What the host settings file holds: the management directory, the signed host evidence record file, the deployed
/// service and observer versions the host observation reports, (decision 2) the thumbprint of the host key certificate
/// in the computer certificate store and (decision 3) the service and observer endpoints.
type Settings = {
    ManagementDirectory: string; HostEvidence: string; ServiceVersion: string; ObserverVersion: string; HostKeyThumbprint: string
    Service: ServiceEndpoint; Observer: ObserverEndpoint }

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

let private keys = [ "schema"; "managementDirectory"; "hostEvidence"; "serviceVersion"; "observerVersion"; "hostKeyThumbprint" ]
let private version = Regex(@"\A[A-Za-z0-9][A-Za-z0-9._+-]{0,127}\z", RegexOptions.CultureInvariant)
let private strict = UTF8Encoding(false, true)

// A local drive path in full form: a drive letter, `:\` and one or more names separated by single backslashes. No name is
// empty, ends with a dot or a space (so none is `.` or `..`), or holds a control character or one of `<>:"/\|?*`. Device, share and
// extended-length prefixes, forward slashes and a final separator do not match. Review of #318: a reserved device name
// (`CON`, `PRN`, `AUX`, `NUL`, `COM0`-`COM9`, `LPT0`-`LPT9` and their superscript-digit forms, `CONIN$`, `CONOUT$`), in
// any case and also before spaces and an extension, is not a name either.
let private name = Regex(@"\A(?!(?i:CON|PRN|AUX|NUL|COM[0-9\u00B9\u00B2\u00B3]|LPT[0-9\u00B9\u00B2\u00B3]|CONIN\$|CONOUT\$) *(?:\.|\z))[^\x00-\x1f<>:""/\\|?*]*[^\x00-\x1f<>:""/\\|?*. ]\z", RegexOptions.CultureInvariant)

/// Whether `value` is a local drive path in full form (see above), shorter than 260 characters.
let localPath (value: string) =
    not (isNull value) && value.Length > 3 && value.Length < 260 && Char.IsAsciiLetter value[0] && value[1] = ':' && value[2] = '\\' &&
    value.Substring(3).Split('\\') |> Array.forall name.IsMatch

/// Whether `path` is `directory` or inside it, ignoring case as Windows paths do.
let inside (directory: string) (path: string) =
    String.Equals(path, directory, StringComparison.OrdinalIgnoreCase) ||
    path.StartsWith(directory.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)

/// The settings of exact file bytes: BOM-free strict UTF-8 of at most `MaxBytes` bytes holding one JSON object with exactly
/// the keys `schema`, `managementDirectory`, `hostEvidence`, `serviceVersion`, `observerVersion` and `hostKeyThumbprint` in
/// any order and whitespace, each once and each a string. The schema is `gh164-host-settings-v1`; both paths are local drive
/// paths in full form and the record file is not inside the management directory; each version is 1 to 128 characters of
/// letters, digits and `._+-`, starting with a letter or digit; the thumbprint is 40 uppercase hexadecimal digits. None
/// refuses.
let parse (bytes: byte array) : Settings option =
    try
        if isNull bytes || bytes.Length > MaxBytes then None
        // A byte order mark is refused here; the JSON reader would also refuse the U+FEFF it decodes to.
        elif bytes.Length >= 3 && bytes[0] = 0xEFuy && bytes[1] = 0xBBuy && bytes[2] = 0xBFuy then None else
        use document = JsonDocument.Parse(strict.GetString bytes)
        // Enumerating anything but an object throws, and so does reading a number, an array or an object as a string; a
        // JSON null reads as null, which no check below accepts.
        let properties = document.RootElement.EnumerateObject() |> List.ofSeq
        // As many properties as names, and reading each name below throws when it is missing: no duplicate, missing or
        // unknown key.
        if properties.Length <> keys.Length then None else
        let text (key: string) = (properties |> List.find (fun p -> p.Name = key)).Value.GetString()
        let settings =
            { ManagementDirectory = text "managementDirectory"; HostEvidence = text "hostEvidence"
              ServiceVersion = text "serviceVersion"; ObserverVersion = text "observerVersion"; HostKeyThumbprint = text "hostKeyThumbprint"
              Service = { Address = ""; Port = 0; ServerName = ""; CaSha256 = ""; KeySha256 = "" }; Observer = { ReadUrl = ""; ReadCaSha256 = "" } }
        if text "schema" <> Schema then None
        elif not (localPath settings.ManagementDirectory && localPath settings.HostEvidence) then None
        elif inside settings.ManagementDirectory settings.HostEvidence then None
        elif not (version.IsMatch settings.ServiceVersion && version.IsMatch settings.ObserverVersion) then None
        elif not (MeasurementHost.HostKey.thumbprint settings.HostKeyThumbprint) then None
        else Some settings
    with _ -> None
