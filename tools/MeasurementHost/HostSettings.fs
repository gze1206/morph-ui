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

/// Decision 5 (unit 5a): the local paths of a formal run, which the caller does not choose per call: the verified source
/// checkout, the output root (a run's root is `<OutputRoot>\<run id>`), and the Node executable, collector, browser
/// executable, browser DLL and JS Playwright entry the plan's provenance fields and the approval mapping check by hash.
type LocalPaths = { SourceRoot: string; OutputRoot: string; Node: string; Collector: string; Browser: string; BrowserDll: string; Playwright: string }

/// What the host settings file holds: the management directory, the signed host evidence record file, the deployed
/// service and observer versions the host observation reports, (decision 2) the thumbprint of the host key certificate
/// in the computer certificate store, (decision 3) the service and observer endpoints and (decision 5) the local paths of
/// a formal run.
type Settings = {
    ManagementDirectory: string; HostEvidence: string; ServiceVersion: string; ObserverVersion: string; HostKeyThumbprint: string
    Service: ServiceEndpoint; Observer: ObserverEndpoint; Local: LocalPaths }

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

let private keys =
    [ "schema"; "managementDirectory"; "hostEvidence"; "serviceVersion"; "observerVersion"; "hostKeyThumbprint"; "serviceAddress"; "servicePort"
      "serviceServerName"; "serviceCaSha256"; "serviceKeySha256"; "observerReadUrl"; "observerReadCaSha256"
      "sourceRoot"; "outputRoot"; "nodePath"; "collectorPath"; "browserPath"; "browserDllPath"; "playwrightPath" ]
let private version = Regex(@"\A[A-Za-z0-9][A-Za-z0-9._+-]{0,127}\z", RegexOptions.CultureInvariant)
let private strict = UTF8Encoding(false, true)

// A local drive path in full form: a drive letter, `:\` and one or more names separated by single backslashes. No name is
// empty, ends with a dot or a space (so none is `.` or `..`), or holds a control character or one of `<>:"/\|?*`. Device, share and
// extended-length prefixes, forward slashes and a final separator do not match. Review of #318: a reserved device name
// (`CON`, `PRN`, `AUX`, `NUL`, `COM0`-`COM9`, `LPT0`-`LPT9` and their superscript-digit forms, `CONIN$`, `CONOUT$`), in
// any case and also before spaces and an extension, is not a name either.
let private name = Regex(@"\A(?!(?i:CON|PRN|AUX|NUL|COM[0-9\u00B9\u00B2\u00B3]|LPT[0-9\u00B9\u00B2\u00B3]|CONIN\$|CONOUT\$) *(?:\.|\z))[^\x00-\x1f<>:""/\\|?*]*[^\x00-\x1f<>:""/\\|?*. ]\z", RegexOptions.CultureInvariant)

// Decision 3: a decimal port from 1 to 65535 without a sign, leading zero or space.
let private portText = Regex(@"\A[1-9][0-9]{0,4}\z", RegexOptions.CultureInvariant)
// A lowercase host name: labels of 1 to 63 letters, digits and inner hyphens separated by single dots.
let private hostName = Regex(@"\A[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?)*\z", RegexOptions.CultureInvariant)
let private sha256Text = Regex(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant)

/// The largest observer read URL in characters.
[<Literal>]
let MaxUrlLength = 2048

/// Decision 3: whether `value` is a private IP literal in canonical form. IPv4 addresses are in 10.0.0.0/8, 172.16.0.0/12
/// or 192.168.0.0/16 (RFC 1918) and IPv6 addresses in fc00::/7 (unique local, RFC 4193), with no scope. Canonical form is
/// the text `IPAddress.ToString` gives back, so short IPv4 forms, leading zeros, uppercase and uncompressed IPv6 are
/// refused; a scope name is dropped by `ToString`, and a numeric scope is refused by `ScopeId`. Loopback, link-local, shared (100.64.0.0/10), IPv4-mapped and public addresses are not private here.
let privateAddress (value: string) =
    let mutable parsed: Net.IPAddress = null
    not (isNull value) && Net.IPAddress.TryParse(value, &parsed) && parsed.ToString() = value &&
    (let bytes = parsed.GetAddressBytes()
     match parsed.AddressFamily with
     | Net.Sockets.AddressFamily.InterNetwork ->
         bytes[0] = 10uy || (bytes[0] = 172uy && (bytes[1] &&& 0xF0uy) = 16uy) || (bytes[0] = 192uy && bytes[1] = 168uy)
     | Net.Sockets.AddressFamily.InterNetworkV6 -> parsed.ScopeId = 0L && (bytes[0] &&& 0xFEuy) = 0xFCuy
     | _ -> false)

/// Decision 3: whether `value` is a TLS server name: a lowercase host name of at most 253 characters that is not an IP
/// literal and whose last label is not all digits.
let serverName (value: string) =
    let mutable parsed: Net.IPAddress = null
    not (isNull value) && value.Length <= 253 && hostName.IsMatch value && not (Net.IPAddress.TryParse(value, &parsed)) &&
    not (value.Substring(value.LastIndexOf '.' + 1) |> Seq.forall Char.IsAsciiDigit)

/// Decision 3: whether `value` can be the observer read URL. The provider is not chosen, so only presence is checked: not
/// blank, no surrounding spaces, no control character, at most `MaxUrlLength` characters.
let readUrl (value: string) =
    not (String.IsNullOrWhiteSpace value) && value = value.Trim() && value.Length <= MaxUrlLength && not (value |> Seq.exists Char.IsControl)

// Review of #323: a control, format or line or paragraph separator code point, which a reader of the path may not see.
// Follow-up review: code points, not UTF-16 units, are classified, so a supplementary-plane format character (a tag
// character) is found too; the Hangul fillers and the blank Braille pattern, which show as nothing, are refused as well.
let private hidden (r: Text.Rune) =
    Text.Rune.IsControl r || List.contains r.Value [ 0x115F; 0x1160; 0x3164; 0xFFA0; 0x2800 ] ||
    (match Text.Rune.GetUnicodeCategory r with
     | Globalization.UnicodeCategory.Format | Globalization.UnicodeCategory.LineSeparator | Globalization.UnicodeCategory.ParagraphSeparator -> true
     | _ -> false)

/// One name of a local drive path (`localPath`): not empty, no control character, none of `<>:"/\|?*`, no final dot or
/// space (Windows drops them, so the name would mean another one) and no reserved device name. Review of #324: a formal run
/// ID is checked with it before it names a run root.
let localName (n: string) = not (isNull n) && name.IsMatch n && not (Char.IsWhiteSpace n[n.Length - 1])

/// Whether `value` is a local drive path in full form (see above), shorter than 260 characters. Review of #323: it holds no
/// control or format character, and no name ends with a white space character such as U+00A0.
let localPath (value: string) =
    not (isNull value) && value.Length > 3 && value.Length < 260 && Char.IsAsciiLetter value[0] && value[1] = ':' && value[2] = '\\' &&
    not (value.EnumerateRunes() |> Seq.exists hidden) &&
    value.Substring(3).Split('\\') |> Array.forall localName

/// Whether `path` is `directory` or inside it, ignoring case as Windows paths do.
let inside (directory: string) (path: string) =
    String.Equals(path, directory, StringComparison.OrdinalIgnoreCase) ||
    path.StartsWith(directory.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)

/// The settings of exact file bytes: BOM-free strict UTF-8 of at most `MaxBytes` bytes holding one JSON object with exactly
/// the twenty keys of `keys` in any order and whitespace, each once and each a string. The schema is `gh164-host-settings-v1`; every path is a local drive
/// path in full form and the record file is not inside the management directory; each version is 1 to 128 characters of
/// letters, digits and `._+-`, starting with a letter or digit; the thumbprint is 40 uppercase hexadecimal digits. Decision 3:
/// the service address is a private IP literal (`privateAddress`), the port a decimal string from 1 to 65535, the server
/// name a host name (`serverName`), each pinned hash 64 lowercase hexadecimal digits, and the observer read URL present
/// (`readUrl`). Decision 5: the output root, the source checkout and the management directory do not hold one another,
/// the record file is not inside the output root, and the Node executable, collector, browser, browser DLL and Playwright
/// entry are inside neither the output root nor the management directory, which the runner account writes. None refuses.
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
              Service = { Address = text "serviceAddress"; Port = 0; ServerName = text "serviceServerName"; CaSha256 = text "serviceCaSha256"; KeySha256 = text "serviceKeySha256" }
              Observer = { ReadUrl = text "observerReadUrl"; ReadCaSha256 = text "observerReadCaSha256" }
              Local =
                  { SourceRoot = text "sourceRoot"; OutputRoot = text "outputRoot"; Node = text "nodePath"; Collector = text "collectorPath"
                    Browser = text "browserPath"; BrowserDll = text "browserDllPath"; Playwright = text "playwrightPath" } }
        let local = settings.Local
        let executables = [ local.Node; local.Collector; local.Browser; local.BrowserDll; local.Playwright ]
        let apart a b = not (inside a b) && not (inside b a)
        let port = text "servicePort"
        if text "schema" <> Schema then None
        elif not (localPath settings.ManagementDirectory && localPath settings.HostEvidence) then None
        elif inside settings.ManagementDirectory settings.HostEvidence then None
        elif not (version.IsMatch settings.ServiceVersion && version.IsMatch settings.ObserverVersion) then None
        elif not (MeasurementHost.HostKey.thumbprint settings.HostKeyThumbprint) then None
        elif not (privateAddress settings.Service.Address) then None
        elif isNull port || not (portText.IsMatch port) || Int32.Parse(port, Globalization.CultureInfo.InvariantCulture) > 65535 then None
        elif not (serverName settings.Service.ServerName) then None
        elif not ([ settings.Service.CaSha256; settings.Service.KeySha256; settings.Observer.ReadCaSha256 ] |> List.forall (fun h -> not (isNull h) && sha256Text.IsMatch h)) then None
        elif not (readUrl settings.Observer.ReadUrl) then None
        elif not ([ local.SourceRoot; local.OutputRoot ] @ executables |> List.forall localPath) then None
        elif not (apart local.OutputRoot settings.ManagementDirectory && apart local.SourceRoot settings.ManagementDirectory && apart local.SourceRoot local.OutputRoot) then None
        elif not (apart local.OutputRoot settings.HostEvidence) then None
        // Review of #323: an executable is not a run directory or a directory above one either; the collector may be in
        // the source checkout, but not hold it.
        elif executables |> List.exists (fun path -> not (apart local.OutputRoot path) || not (apart settings.ManagementDirectory path) || inside path local.SourceRoot) then None
        else Some { settings with Service = { settings.Service with Port = Int32.Parse(port, Globalization.CultureInfo.InvariantCulture) } }
    with _ -> None
