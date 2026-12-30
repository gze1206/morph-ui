module MeasurementHost.HostSettingsTests

open System
open System.IO
open System.Text
open Xunit
open MeasurementHost.HostSettings

// Item 192, remaining list item 9, decision 1: the host settings file reader. These tests decode bytes only; reading the
// file as an administrator-owned setting is tested with the qualification source in HostQualificationTests.

let private valid =
    "{\n  \"schema\": \"gh164-host-settings-v1\",\n  \"managementDirectory\": \"D:\\\\gh164\\\\management\",\n" +
    "  \"hostEvidence\": \"C:\\\\ProgramData\\\\morph-ui\\\\gh164\\\\host-evidence.json\",\n  \"serviceVersion\": \"service-1.2\",\n" +
    "  \"hostKeyThumbprint\": \"0123456789ABCDEF0123456789ABCDEF01234567\",\n  \"serviceAddress\": \"192.168.10.20\",\n" +
    "  \"servicePort\": \"8443\",\n  \"serviceServerName\": \"anchor.home.arpa\",\n" +
    "  \"serviceCaSha256\": \"" + String.replicate 8 "0123abcd" + "\",\n  \"serviceKeySha256\": \"" + String.replicate 8 "4567ef89" + "\",\n" +
    "  \"observerReadUrl\": \"https://observer.example/gh164/log/\",\n  \"observerReadCaSha256\": \"" + String.replicate 8 "fedc9876" + "\",\n" +
    "  \"sourceRoot\": \"D:\\\\gh164\\\\source\",\n  \"outputRoot\": \"E:\\\\gh164\\\\runs\",\n" +
    "  \"nodePath\": \"C:\\\\Program Files\\\\nodejs\\\\node.exe\",\n" +
    "  \"collectorPath\": \"D:\\\\gh164\\\\source\\\\runtimes\\\\threejs\\\\gh51-browser-runner.mjs\",\n" +
    "  \"browserPath\": \"C:\\\\gh164\\\\browser\\\\chrome-headless-shell.exe\",\n" +
    "  \"browserDllPath\": \"C:\\\\gh164\\\\host\\\\MeasurementBrowser.dll\",\n" +
    "  \"playwrightPath\": \"C:\\\\gh164\\\\playwright\\\\index.mjs\",\n" +
    "  \"observerVersion\": \"observer_3+a\"\n}\n"

let private expected =
    { ManagementDirectory = @"D:\gh164\management"; HostEvidence = @"C:\ProgramData\morph-ui\gh164\host-evidence.json"
      ServiceVersion = "service-1.2"; ObserverVersion = "observer_3+a"; HostKeyThumbprint = "0123456789ABCDEF0123456789ABCDEF01234567"
      Service = { Address = "192.168.10.20"; Port = 8443; ServerName = "anchor.home.arpa"; CaSha256 = String.replicate 8 "0123abcd"; KeySha256 = String.replicate 8 "4567ef89" }
      Observer = { ReadUrl = "https://observer.example/gh164/log/"; ReadCaSha256 = String.replicate 8 "fedc9876" }
      Local =
          { SourceRoot = @"D:\gh164\source"; OutputRoot = @"E:\gh164\runs"; Node = @"C:\Program Files\nodejs\node.exe"
            Collector = @"D:\gh164\source\runtimes\threejs\gh51-browser-runner.mjs"; Browser = @"C:\gh164\browser\chrome-headless-shell.exe"
            BrowserDll = @"C:\gh164\host\MeasurementBrowser.dll"; Playwright = @"C:\gh164\playwright\index.mjs" } }

let private keyNames =
    [ "schema"; "managementDirectory"; "hostEvidence"; "serviceVersion"; "observerVersion"; "hostKeyThumbprint"; "serviceAddress"; "servicePort"
      "serviceServerName"; "serviceCaSha256"; "serviceKeySha256"; "observerReadUrl"; "observerReadCaSha256"
      "sourceRoot"; "outputRoot"; "nodePath"; "collectorPath"; "browserPath"; "browserDllPath"; "playwrightPath" ]

// Unit 5a: the local path keys of a formal run.
let private pathKeys = [ "sourceRoot"; "outputRoot"; "nodePath"; "collectorPath"; "browserPath"; "browserDllPath"; "playwrightPath" ]

let private bytesOf (text: string) = Encoding.UTF8.GetBytes text
let private parseText (text: string) = parse (bytesOf text)

// A settings text with one value replaced by `value`, written as a JSON string.
let private withValue (key: string) (value: string) =
    let json = Text.Json.JsonSerializer.Serialize(value)
    let start = valid.IndexOf("\"" + key + "\": ")
    let finish = valid.IndexOf("\n", start)
    valid.Substring(0, start) + "\"" + key + "\": " + json + (if valid[finish - 1] = ',' then "," else "") + valid.Substring(finish)

// Decision 1: the fixed location under %ProgramData%.
[<Fact>]
let ``host settings live at the fixed program data path`` () =
    Assert.Equal("host-settings.json", FileName)
    Assert.Equal("gh164-host-settings-v1", Schema)
    Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "morph-ui", "gh164", "host-settings.json"), defaultPath ())
    if OperatingSystem.IsWindows() then
        Assert.Equal(Path.Combine(Environment.GetEnvironmentVariable("ProgramData"), "morph-ui", "gh164", "host-settings.json"), defaultPath ())

// Decision 1: the reader accepts the twenty keys in any order and with any JSON whitespace, and the hash is the SHA-256
// of the exact bytes.
[<Fact>]
let ``host settings parse accepts the twenty keys`` () =
    Assert.Equal(Some expected, parseText valid)
    // The same members in reverse order without whitespace.
    let compact =
        use document = Text.Json.JsonDocument.Parse(valid)
        let members = document.RootElement.EnumerateObject() |> Seq.map (fun p -> Text.Json.JsonSerializer.Serialize(p.Name) + ":" + p.Value.GetRawText()) |> List.ofSeq
        Assert.Equal(keyNames.Length, members.Length)
        "{" + String.Join(",", List.rev members) + "}"
    Assert.Equal(Some expected, parseText compact)
    // An escaped character in a value decodes to the same settings.
    Assert.Equal(Some expected, parseText (valid.Replace("service-1.2", "servic\\u0065-1.2")))
    Assert.Equal(Some { expected with ServiceVersion = "a" }, parseText (withValue "serviceVersion" "a"))
    Assert.Equal(Some { expected with ServiceVersion = String.replicate 128 "a" }, parseText (withValue "serviceVersion" (String.replicate 128 "a")))
    let bytes = bytesOf valid
    Assert.Equal((Security.Cryptography.SHA256.HashData bytes |> Convert.ToHexString).ToLowerInvariant(), hash bytes)
    Assert.Matches("^[0-9a-f]{64}$", hash bytes)
    Assert.NotEqual<string>(hash bytes, hash (bytesOf compact))

// Decision 1: BOM-free strict UTF-8 within the byte limit, one object, no duplicate, missing or unknown key, string values only.
[<Fact>]
let ``host settings parse refuses malformed files`` () =
    let refusedText (text: string) = Assert.Equal(None, parseText text)
    Assert.Equal(None, parse null)
    Assert.Equal(None, parse [||])
    Assert.Equal(None, parse (Array.append [| 0xEFuy; 0xBBuy; 0xBFuy |] (bytesOf valid)))
    // An invalid UTF-8 byte inside a value is refused, not replaced. A path name would accept the replacement character.
    let invalid = bytesOf (withValue "managementDirectory" @"D:\gh164\management-X")
    invalid[Array.IndexOf(invalid, byte 'X')] <- 0xFFuy
    Assert.Equal(None, parse invalid)
    // The byte limit: padding with whitespace to exactly MaxBytes is read, one byte more is refused.
    let padded (length: int) = bytesOf (valid + String.replicate (length - (bytesOf valid).Length) " ")
    Assert.Equal(Some expected, parse (padded MaxBytes))
    Assert.Equal(None, parse (padded (MaxBytes + 1)))
    refusedText "[]"
    refusedText "\"settings\""
    refusedText (valid + "{}")
    refusedText (valid.Replace("{\n", "{\n  // comment\n"))
    refusedText (valid.Replace("\"observer_3+a\"\n", "\"observer_3+a\",\n"))
    // A duplicate key, also with the same value, a missing key and an unknown key.
    refusedText (valid.Replace("{\n", "{\n  \"serviceVersion\": \"service-1.2\",\n"))
    refusedText (valid.Replace("{\n", "{\n  \"serviceVersion\": \"service-9\",\n"))
    refusedText (valid.Replace("  \"serviceVersion\": \"service-1.2\",\n", ""))
    refusedText (valid.Replace("{\n", "{\n  \"other\": \"value\",\n"))
    refusedText (valid.Replace("\"serviceVersion\"", "\"ServiceVersion\""))
    // A value that is not a string.
    refusedText (valid.Replace("\"service-1.2\"", "12"))
    refusedText (valid.Replace("\"service-1.2\"", "null"))
    refusedText (valid.Replace("\"service-1.2\"", "[\"service-1.2\"]"))
    refusedText (valid.Replace("\"service-1.2\"", "{\"value\":\"service-1.2\"}"))
    // Another schema.
    refusedText (withValue "schema" "gh164-host-settings-v2")
    refusedText (withValue "schema" "gh164-host-settings-v0")

// Decision 1: both paths are local drive paths in full form, and the record file is not in the management directory.
[<Fact>]
let ``host settings parse refuses paths that are not local full paths`` () =
    for key in [ "managementDirectory"; "hostEvidence" ] @ pathKeys do
        for path in [ ""; "C:"; @"C:\"; @"C:\gh164\"; "gh164"; @"\gh164"; @"C:gh164"; "C:/gh164"; @"C:\gh164/management"; @"C:\gh164\\management"
                      @"\\server\share\gh164"; @"\\?\C:\gh164"; @"\\.\C:\gh164"; @"C:\gh164\..\management"; @"C:\gh164\.\management"
                      @"C:\gh164\management."; @"C:\gh164\management "; @"C:\gh164\a:b"; @"C:\gh164\a*b"; @"C:\gh164\a?b"
                      @"C:\gh164\a<b"; @"C:\gh164\a>b"; @"C:\gh164\a|b"; "C:\\gh164\\a\"b"; "C:\\gh164\\a\tb"; "C:\\gh164\\a\u0001b"; @"1:\gh164"; @"CD\gh164"
                      @"C:\" + String.replicate 257 "a" ] do
            Assert.Equal((key, path, None), (key, path, parseText (withValue key path)))
    // Review of #318: a reserved device name, in any case, before spaces or an extension, is refused in any position.
    for device in [ "NUL"; "nul"; "CON"; "PRN"; "AUX"; "COM1"; "com9"; "COM0"; "LPT1"; "LPT9"; "COM\u00B9"; "LPT\u00B3"; "CONIN$"; "conout$"; "NUL.txt"; "con.tar.gz"; "AUX  .json" ] do
        for path in [ @"C:\" + device; @"C:\gh164\" + device; @"C:\" + device + @"\gh164" ] do
            Assert.Equal((path, None), (path, parseText (withValue "managementDirectory" path)))
    // Names that only start like a device name are names.
    for name in [ "CONSOLE"; "NULL"; "COM10"; "LPT"; "auxiliary"; "CONIN"; "nul-device"; "PRN_" ] do
        let path = @"C:\gh164\" + name
        Assert.Equal((path, true), (path, (parseText (withValue "managementDirectory" path)).IsSome))
    // The longest accepted path and names with dots, spaces and other characters inside.
    Assert.True((parseText (withValue "managementDirectory" (@"C:\" + String.replicate 256 "a"))).IsSome)
    Assert.True((parseText (withValue "managementDirectory" @"e:\gh 164\.management\v1.0\a~b")).IsSome)
    // The record file in the management directory, in a directory below it, or the directory itself, in any case.
    for evidence in [ @"D:\gh164\management\host-evidence.json"; @"d:\GH164\Management\host-evidence.json"; @"D:\gh164\management\sub\host-evidence.json"; @"D:\gh164\management" ] do
        Assert.Equal((evidence, None), (evidence, parseText (withValue "hostEvidence" evidence)))
    // A sibling whose name only starts like the management directory is outside it.
    Assert.True((parseText (withValue "hostEvidence" @"D:\gh164\management-settings\host-evidence.json")).IsSome)
    Assert.True(inside @"D:\gh164\management" @"D:\GH164\MANAGEMENT\x")
    Assert.False(inside @"D:\gh164\management" @"D:\gh164\managementx")

// Decision 2: the host key certificate is named by its thumbprint, 40 uppercase hexadecimal digits.
[<Fact>]
let ``host settings parse refuses malformed host key thumbprints`` () =
    Assert.Equal(Some { expected with HostKeyThumbprint = String.replicate 40 "F" }, parseText (withValue "hostKeyThumbprint" (String.replicate 40 "F")))
    for value in [ ""; "0123456789abcdef0123456789abcdef01234567"; String.replicate 39 "A"; String.replicate 41 "A"; String.replicate 39 "A" + "G"; " " + String.replicate 40 "A" ] do
        Assert.Equal((value, None), (value, parseText (withValue "hostKeyThumbprint" value)))
    Assert.Equal(None, parseText (valid.Replace("  \"hostKeyThumbprint\": \"0123456789ABCDEF0123456789ABCDEF01234567\",\n", "")))

// Decision 1: each version is 1 to 128 characters of letters, digits and `._+-`, starting with a letter or digit.
[<Fact>]
let ``host settings parse refuses malformed versions`` () =
    for key in [ "serviceVersion"; "observerVersion" ] do
        for version in [ ""; " "; "service 1"; " service"; "service "; "-service"; ".service"; "service/1"; "service\n"; "서비스"; String.replicate 129 "a" ] do
            Assert.Equal((key, version, None), (key, version, parseText (withValue key version)))

// Decision 3: every key is required; removing any one of them refuses the file.
[<Fact>]
let ``host settings parse refuses a file without any one key`` () =
    for key in keyNames do
        let start = valid.IndexOf("  \"" + key + "\": ")
        let finish = valid.IndexOf("\n", start)
        let removed = valid.Remove(start, finish - start + 1).Replace(",\n}", "\n}")
        Assert.Equal((key, None), (key, parseText removed))

// Decision 3: the service address is a private IP literal in canonical form: IPv4 in 10.0.0.0/8, 172.16.0.0/12 or
// 192.168.0.0/16, or IPv6 in fc00::/7, without a scope. A DNS name, a port, brackets and other ranges are refused.
[<Fact>]
let ``host settings parse accepts only private IP literals for the service`` () =
    for address in [ "10.0.0.1"; "10.255.255.255"; "172.16.0.1"; "172.31.255.254"; "192.168.0.1"; "192.168.255.255"; "fd00::1"; "fc00::"; "fdff:ffff:ffff:ffff:ffff:ffff:ffff:ffff" ] do
        Assert.Equal((address, Some address), (address, parseText (withValue "serviceAddress" address) |> Option.map (fun s -> s.Service.Address)))
    for address in [ ""; " 10.0.0.1"; "10.0.0.1 "; "9.255.255.255"; "11.0.0.1"; "172.15.255.255"; "172.32.0.1"; "192.167.255.255"; "192.169.0.1"
                     "8.8.8.8"; "127.0.0.1"; "169.254.1.1"; "100.64.0.1"; "0.0.0.0"; "255.255.255.255"; "10.1"; "10.0.1"; "010.0.0.1"; "10.0.0.01"; "0x0a.0.0.1"
                     "::1"; "::"; "fe80::1"; "fec0::1"; "2001:db8::1"; "fe00::1"; "FD00::1"; "fd00:0:0:0:0:0:0:1"; "fd00::1%1"; "fd00::1%eth0"
                     "::ffff:10.0.0.1"; "::ffff:192.168.0.1"; "[fd00::1]"; "10.0.0.1:8443"; "anchor.home.arpa"; "localhost" ] do
        Assert.Equal((address, None), (address, parseText (withValue "serviceAddress" address)))

// Decision 3: the port is a decimal string from 1 to 65535 without a sign, leading zero or space.
[<Fact>]
let ``host settings parse refuses malformed service ports`` () =
    for port, value in [ "1", 1; "443", 443; "65535", 65535 ] do
        Assert.Equal((port, Some value), (port, parseText (withValue "servicePort" port) |> Option.map (fun s -> s.Service.Port)))
    for port in [ ""; "0"; "00"; "65536"; "99999"; "100000"; "08443"; "+443"; "-1"; " 443"; "443 "; "4 43"; "443.0"; "0x1bb"; "\u0661\u0662" ] do
        Assert.Equal((port, None), (port, parseText (withValue "servicePort" port)))
    Assert.Equal(None, parseText (valid.Replace("\"8443\"", "8443")))

// Decision 3: the TLS server name is a lowercase host name of letters, digits and inner hyphens, labels of 1 to 63
// characters and at most 253 characters in all. It is not an IP literal and does not end in an all-digit label.
[<Fact>]
let ``host settings parse refuses malformed service server names`` () =
    let label = "a" + String.replicate 62 "b"
    let longest = String.Join(".", [ label; label; label; "c" + String.replicate 60 "d" ])
    Assert.Equal(253, longest.Length)
    for name in [ "anchor"; "anchor.home.arpa"; "a-b.c1"; "1anchor.home"; label; longest ] do
        Assert.Equal((name, Some name), (name, parseText (withValue "serviceServerName" name) |> Option.map (fun s -> s.Service.ServerName)))
    for name in [ ""; " anchor"; "anchor "; "Anchor.home.arpa"; "anchor.Home.arpa"; "anchor."; ".anchor"; "anchor..home"; "-anchor"; "anchor-"; "anchor.-home"; "an_chor"; "an chor"
                  "*.home.arpa"; "anchor/home"; "anchor:443"; "192.168.10.20"; "fd00::1"; "anchor.123"; "123"; "0x0a000001"; "0x0a.0.0.1"; label + "b"; longest + "e"; "ànchor" ] do
        Assert.Equal((name, None), (name, parseText (withValue "serviceServerName" name)))

// Decision 3: each pinned SHA-256 is 64 lowercase hexadecimal digits.
[<Fact>]
let ``host settings parse refuses malformed pinned hashes`` () =
    for key in [ "serviceCaSha256"; "serviceKeySha256"; "observerReadCaSha256" ] do
        Assert.True((parseText (withValue key (String.replicate 64 "f"))).IsSome)
        for value in [ ""; String.replicate 64 "F"; String.replicate 63 "a"; String.replicate 65 "a"; String.replicate 63 "a" + "g"; " " + String.replicate 63 "a"; String.replicate 63 "a" + "\n" ] do
            Assert.Equal((key, value, None), (key, value, parseText (withValue key value)))
    let pins = parseText valid |> Option.map (fun s -> s.Service.CaSha256, s.Service.KeySha256, s.Observer.ReadCaSha256)
    Assert.Equal(Some (String.replicate 8 "0123abcd", String.replicate 8 "4567ef89", String.replicate 8 "fedc9876"), pins)

// Decision 3: the observer object store is not chosen yet, so the read URL is only required to be present: not empty or
// blank, without surrounding spaces or control characters, and at most 2048 characters.
[<Fact>]
let ``host settings parse refuses an empty observer read url`` () =
    for url in [ "https://observer.example/gh164/log/"; "x"; String.replicate 2048 "u" ] do
        Assert.Equal((url.Length, Some url), (url.Length, parseText (withValue "observerReadUrl" url) |> Option.map (fun s -> s.Observer.ReadUrl)))
    for url in [ ""; " "; "\t"; " https://observer.example/"; "https://observer.example/ "; "https://observer.example/\n"; "https://observer\u0000.example/"; String.replicate 2049 "u" ] do
        Assert.Equal((url.Length, None), (url.Length, parseText (withValue "observerReadUrl" url)))

// Unit 5a (decision 5): the output root, the source checkout and the management directory do not hold one another, the
// record file is not under the output root, and no executable or library of the run is under the output root or the
// management directory, which the runner account writes.
[<Fact>]
let ``host settings parse refuses local paths that overlap the written directories`` () =
    let refused (key: string) (path: string) = Assert.Equal((key, path, None), (key, path, parseText (withValue key path)))
    for output in [ @"D:\gh164\management"; @"D:\gh164\management\runs"; @"D:\gh164"; @"d:\GH164\Management\runs"; @"D:\gh164\source"; @"D:\gh164\source\runs" ] do
        refused "outputRoot" output
    for source in [ @"D:\gh164\management"; @"D:\gh164\management\source"; @"D:\gh164"; @"E:\gh164\runs"; @"E:\gh164\runs\source"; @"E:\gh164" ] do
        refused "sourceRoot" source
    refused "hostEvidence" @"E:\gh164\runs\host-evidence.json"
    for key in [ "nodePath"; "collectorPath"; "browserPath"; "browserDllPath"; "playwrightPath" ] do
        for path in [ @"E:\gh164\runs\tool.exe"; @"e:\GH164\RUNS\sub\tool.exe"; @"D:\gh164\management\tool.exe"; @"E:\gh164\runs"; @"D:\gh164\management" ] do
            refused key path
    // Siblings whose names only start like the written directories are outside them.
    Assert.True((parseText (withValue "outputRoot" @"D:\gh164\management-runs")).IsSome)
    Assert.True((parseText (withValue "nodePath" @"E:\gh164\runs-tools\node.exe")).IsSome)
    Assert.True((parseText (withValue "sourceRoot" @"D:\gh164\management-source")).IsSome)

// Review of #323: an executable or library path is not the output root, the management directory or the source root, nor a
// directory above one of them, and the record file is not a directory above the output root.
[<Fact>]
let ``host settings parse refuses executable paths that hold the run directories`` () =
    let refused (key: string) (path: string) = Assert.Equal((key, path, None), (key, path, parseText (withValue key path)))
    for key in [ "nodePath"; "collectorPath"; "browserPath"; "browserDllPath"; "playwrightPath" ] do
        for path in [ @"E:\gh164"; @"D:\gh164"; @"D:\gh164\source"; @"d:\GH164\SOURCE" ] do
            refused key path
    refused "hostEvidence" @"E:\gh164"

// Review of #323: a path holds no control or format character (such as U+007F, U+0085, U+200B or U+202E), and no name ends
// with a white space character (such as U+00A0), so the approver reads the path that is used.
[<Fact>]
let ``host settings parse refuses paths with control or format characters`` () =
    for key in [ "managementDirectory"; "hostEvidence" ] @ pathKeys do
        for ch in [ '\u007F'; '\u0085'; '\u200B'; '\u202E'; '\uFEFF'; '\u2028' ] do
            let path = @"C:\gh164\a" + string ch + "b"
            Assert.Equal((key, int ch, None), (key, int ch, parseText (withValue key path)))
        for path in [ "C:\\gh164\\name\u00A0"; "C:\\gh164\\name\u3000\\sub" ] do
            Assert.Equal((key, path, None), (key, path, parseText (withValue key path)))
    // A no-break space inside a name is a name.
    Assert.True((parseText (withValue "managementDirectory" "C:\\gh164\\a\u00A0b")).IsSome)

// Follow-up review of #323: characters are classified by code point, so a supplementary-plane format character (a tag
// character) is refused too, and so are the Hangul fillers and the blank Braille pattern, which show as nothing.
[<Fact>]
let ``host settings parse refuses invisible code points in paths`` () =
    for text in [ Char.ConvertFromUtf32 0xE0041; Char.ConvertFromUtf32 0xE007F; "\u115F"; "\u1160"; "\u3164"; "\uFFA0"; "\u2800" ] do
        let path = @"C:\gh164\a" + text + "b"
        Assert.Equal((path, None), (path, parseText (withValue "managementDirectory" path)))
    // A supplementary-plane letter is a name.
    Assert.True((parseText (withValue "managementDirectory" (@"C:\gh164\a" + Char.ConvertFromUtf32 0x20000 + "b"))).IsSome)
