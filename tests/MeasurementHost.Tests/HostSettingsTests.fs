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
    "  \"hostKeyThumbprint\": \"0123456789ABCDEF0123456789ABCDEF01234567\",\n  \"observerVersion\": \"observer_3+a\"\n}\n"

let private expected =
    { ManagementDirectory = @"D:\gh164\management"; HostEvidence = @"C:\ProgramData\morph-ui\gh164\host-evidence.json"
      ServiceVersion = "service-1.2"; ObserverVersion = "observer_3+a"; HostKeyThumbprint = "0123456789ABCDEF0123456789ABCDEF01234567" }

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

// Decision 1: the reader accepts the six keys in any order and with any JSON whitespace, and the hash is the SHA-256 of
// the exact bytes.
[<Fact>]
let ``host settings parse accepts the six keys`` () =
    Assert.Equal(Some expected, parseText valid)
    let compact = "{\"observerVersion\":\"observer_3+a\",\"serviceVersion\":\"service-1.2\",\"hostKeyThumbprint\":\"0123456789ABCDEF0123456789ABCDEF01234567\",\"hostEvidence\":\"C:\\\\ProgramData\\\\morph-ui\\\\gh164\\\\host-evidence.json\",\"managementDirectory\":\"D:\\\\gh164\\\\management\",\"schema\":\"gh164-host-settings-v1\"}"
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
    for key in [ "managementDirectory"; "hostEvidence" ] do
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
