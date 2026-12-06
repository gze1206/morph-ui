module Tests

open System
open System.IO
open System.Text.Json
open System.Globalization
open System.ComponentModel
open System.Runtime.InteropServices
open System.Xml.Linq
open Xunit

let fixturePath name = Path.Combine(AppContext.BaseDirectory, "fixtures", name)
let fixture name = File.ReadAllText(fixturePath name)

[<Theory>]
[<InlineData("behavior")>]
[<InlineData("hud")>]
[<InlineData("wire")>]
[<InlineData("3")>]
let ``GH-7 AC-3 and GH-20 AC-3 optional diagnostics preserve the original outputs`` name =
    let input =
        if name = "3" then fixturePath "3.json"
        else Path.Combine(__SOURCE_DIRECTORY__, "..", "fixtures", "uil-v1", name + ".json")
    let directory = Directory.CreateTempSubdirectory()
    try
        let outputs =
            [| ".uxml"; ".uss"; ".events.json"; ".bindings.json" |]
            |> Array.map (fun suffix -> Path.Combine(directory.FullName, "document" + suffix))
        let diagnostics = Path.Combine(directory.FullName, "document.diagnostics.json")
        let args = Array.append [| input |] outputs
        Assert.Equal(0, Program.main args)
        let original = outputs |> Array.map File.ReadAllBytes
        Assert.False(File.Exists diagnostics)
        Assert.Equal(0, Program.main (Array.append args [| diagnostics |]))
        File.Copy(input, diagnostics, overwrite = true)
        Assert.Equal(0, Program.main (Array.append args [| diagnostics |]))
        Array.iter2 (fun path (bytes: byte array) -> Assert.Equal<byte>(bytes, File.ReadAllBytes path)) outputs original
        use json = JsonDocument.Parse(File.ReadAllText diagnostics)
        let observed =
            [ for entry in json.RootElement.EnumerateArray() do
                Assert.False(String.IsNullOrWhiteSpace(entry.GetProperty("reason").GetString()))
                yield entry.GetProperty("id").GetString(), entry.GetProperty("field").GetString() ]
        let expected =
            match name with
            | "behavior" -> ["example", "style.clip"; "example/frame", "bind.image"; "example/panel-click", "events.click"]
            | "hud" -> ["hud/i0/ninventory/i0", "style.textAlign"; "hud/i0/ninventory/i0", "style.verticalAlign"]
            | "3" -> ["c", "icon"]
            | _ -> []
        Assert.Equal<(string * string) list>(expected, observed)
    finally
        directory.Delete(true)

[<DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)>]
extern bool private createWindowsHardLink(string linkPath, string targetPath, nativeint reserved)

[<DllImport("libc", EntryPoint = "link", SetLastError = true)>]
extern int private createUnixHardLink(string targetPath, string linkPath)

let private createHardLink linkPath targetPath =
    let succeeded =
        if OperatingSystem.IsWindows() then createWindowsHardLink(linkPath, targetPath, 0n)
        else createUnixHardLink(targetPath, linkPath) = 0
    if not succeeded then raise (Win32Exception(Marshal.GetLastPInvokeError()))

let private withDiagnosticAlias targetIndex symbolic verify =
    let directory = Directory.CreateTempSubdirectory()
    try
        let paths =
            [| "input.json"; "document.uxml"; "document.uss"; "document.events.json"; "document.bindings.json" |]
            |> Array.map (fun name -> Path.Combine(directory.FullName, name))
        File.Copy(fixturePath "3.json", paths[0])
        for path in paths[1..] do File.WriteAllText(path, "original output")
        let before = paths |> Array.map File.ReadAllBytes
        let alias = Path.Combine(directory.FullName, "document.diagnostics.json")
        if symbolic then File.CreateSymbolicLink(alias, paths[targetIndex]) |> ignore
        else createHardLink alias paths[targetIndex]
        let exitCode = Program.main (Array.append paths [| alias |])
        verify exitCode paths before
    finally
        directory.Delete(true)

[<Theory>]
[<InlineData(0)>]
[<InlineData(1)>]
[<InlineData(2)>]
[<InlineData(3)>]
[<InlineData(4)>]
let ``GH-20 AC-1 rejects diagnostic aliases of the input and every existing output`` targetIndex =
    let verify exitCode _ _ = Assert.Equal(1, exitCode)
    withDiagnosticAlias targetIndex false verify
    if not (OperatingSystem.IsWindows()) then withDiagnosticAlias targetIndex true verify

[<Theory>]
[<InlineData(0)>]
[<InlineData(1)>]
[<InlineData(2)>]
[<InlineData(3)>]
[<InlineData(4)>]
let ``GH-20 AC-2 leaves the input and every existing output untouched on collision`` targetIndex =
    let verify _ paths before =
        Array.iter2 (fun path (bytes: byte array) -> Assert.Equal<byte>(bytes, File.ReadAllBytes path)) paths before
    withDiagnosticAlias targetIndex false verify
    if not (OperatingSystem.IsWindows()) then withDiagnosticAlias targetIndex true verify

[<Fact>]
let ``GH-7 AC-3 rejects a diagnostic destination that resolves to an existing argument`` () =
    let directory = Directory.CreateTempSubdirectory()
    try
        let paths =
            [| "input.json"; "document.uxml"; "document.uss"; "document.events.json"; "document.bindings.json" |]
            |> Array.map (fun name -> Path.Combine(directory.FullName, name))
        File.Copy(fixturePath "3.json", paths[0])
        for path in paths[1..] do File.WriteAllText(path, "original output")
        let before = paths |> Array.map File.ReadAllBytes
        for path in paths do
            let alias = Path.Combine(directory.FullName, ".", Path.GetFileName path)
            Assert.Equal(1, Program.main (Array.append paths [| alias |]))
            Array.iter2 (fun name (bytes: byte array) -> Assert.Equal<byte>(bytes, File.ReadAllBytes name)) paths before
    finally
        directory.Delete(true)

[<Fact>]
let ``GH-1 AC-3 UXML reports shared fixture diagnostics`` () =
    let fixtures = Path.Combine(__SOURCE_DIRECTORY__, "..", "fixtures")
    use manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixtures, "uil-v1", "cases.json")))
    for entry in manifest.RootElement.EnumerateArray() do
        let id = entry.GetProperty("id").GetString()
        let input =
            match entry.TryGetProperty("path") with
            | true, path -> File.ReadAllText(Path.Combine(fixtures, path.GetString()))
            | _ -> entry.GetProperty("document").GetRawText()
        let expected = entry.GetProperty("diagnostics").GetProperty("uxml").GetString()
        let result = try Ok (Program.emit input) with error -> Error error.Message
        match result with
        | Error message -> Assert.True((expected = message), $"{id}: expected '{expected}', got '{message}'")
        | Ok (uxml, uss, events, bindings) ->
            Assert.True(isNull expected, $"{id}: expected '{expected}', but emission succeeded")
            use document = JsonDocument.Parse input
            let tree = (XDocument.Parse uxml).Root.Elements() |> Seq.exactlyOne
            let rec checkTree (node: JsonElement) (element: XElement) =
                Assert.Equal(node.GetProperty("id").GetString(), element.Attribute(XName.Get "name").Value)
                Seq.iter2 checkTree (node.GetProperty("children").EnumerateArray()) (element.Elements())
            checkTree (document.RootElement.GetProperty("root")) tree
            match entry.TryGetProperty("observations") with
            | false, _ -> ()
            | true, observed ->
                let boundary = observed.GetProperty("boundary")
                let target = tree.Descendants() |> Seq.find (fun node -> node.Attribute(XName.Get "name").Value = boundary.GetProperty("id").GetString())
                let geometry = boundary.GetProperty("local").EnumerateArray() |> Seq.map (fun n -> n.GetDouble().ToString("G17", CultureInfo.InvariantCulture))
                Seq.iter2 (fun side value -> Assert.Contains($"{side}: {value}px;", target.Attribute(XName.Get "style").Value)) ["left"; "top"; "width"; "height"] geometry
                let slice = observed.GetProperty("slice")
                let frame = tree.Descendants() |> Seq.find (fun node -> node.Attribute(XName.Get "name").Value = slice.GetProperty("id").GetString())
                let styleClass = frame.Attribute(XName.Get "class").Value
                let frameStyle = uss.Split("\n\n") |> Seq.find (fun rule -> rule.StartsWith($".{styleClass} {{\n", StringComparison.Ordinal))
                let margins = slice.GetProperty("margins").EnumerateArray() |> Seq.map (fun n -> n.GetInt32())
                Seq.iter2 (fun side margin -> Assert.Contains($"-unity-slice-{side}: {margin};", frameStyle)) ["left"; "top"; "right"; "bottom"] margins
                use eventJson = JsonDocument.Parse events
                let click = observed.GetProperty("click")
                Assert.Equal(click.GetProperty("event").GetString(), eventJson.RootElement.GetProperty(click.GetProperty("id").GetString()).GetString())
                for difference in observed.GetProperty("clickDifferences").EnumerateArray() do
                    let expectedClick = difference.GetProperty("uxml").GetString()
                    match eventJson.RootElement.TryGetProperty(difference.GetProperty("id").GetString()) with
                    | false, _ -> Assert.Null(expectedClick)
                    | true, value -> Assert.Equal(expectedClick, value.GetString())
                use bindingJson = JsonDocument.Parse bindings
                let binding = observed.GetProperty("bindings")
                let panel = bindingJson.RootElement.GetProperty(binding.GetProperty("panelId").GetString())
                let label = bindingJson.RootElement.GetProperty(binding.GetProperty("labelId").GetString())
                let declarations = binding.GetProperty("declarations")
                for field in ["width"; "visible"] do
                    Assert.Equal(declarations.GetProperty(field).GetString(), panel.GetProperty(field).GetString())
                Assert.Equal(declarations.GetProperty("text").GetString(), label.GetProperty("text").GetString())
                Assert.False(panel.TryGetProperty("image") |> fst)
                Assert.DoesNotContain("overflow", uss)

[<Theory>]
[<InlineData("1")>]
[<InlineData("2")>]
[<InlineData("3")>]
[<InlineData("inventory")>]
let ``all output files match the golden files`` name =
    let input = fixturePath (name + ".json")
    let files = [| ".uxml"; ".uss"; ".events.json"; ".bindings.json" |] |> Array.map (fun suffix -> name + suffix)
    let directory = Directory.CreateTempSubdirectory()
    try
        let outputs = files |> Array.map (fun file -> Path.Combine(directory.FullName, file))
        let args = Array.append [| input |] outputs
        Assert.Equal(0, Program.main args)
        let actual = outputs |> Array.map File.ReadAllBytes
        Array.iter2 (fun file bytes -> Assert.Equal<byte>(File.ReadAllBytes(fixturePath file), bytes)) files actual
        Assert.Equal(0, Program.main args)
        Array.iter2 (fun output (bytes: byte array) -> Assert.Equal<byte>(bytes, File.ReadAllBytes(output))) outputs actual
    finally
        directory.Delete(true)

[<Fact>]
let ``inventory uses native controls and shared styles`` () =
    let uxml, uss, events, _ = Program.emit (fixture "inventory.json")
    let xml = XDocument.Parse uxml
    let ui = XNamespace.Get "UnityEngine.UIElements"
    let buttons = xml.Descendants(ui + "Button") |> Seq.toArray
    let labels = xml.Descendants(ui + "Label") |> Seq.toArray
    Assert.NotEmpty buttons
    Assert.NotEmpty labels
    Assert.All(buttons, fun e -> Assert.NotNull(e.Attribute(XName.Get "text")))
    Assert.All(labels, fun e -> Assert.NotNull(e.Attribute(XName.Get "text")))
    Assert.DoesNotContain("data-event", uxml)
    Assert.Contains("inventory.sort", events)
    let classes = xml.Descendants() |> Seq.choose (fun e -> Option.ofObj (e.Attribute(XName.Get "class"))) |> Seq.map (fun a -> a.Value) |> Seq.countBy id |> Seq.toArray
    Assert.Contains(classes, fun (_, count) -> count > 1)
    Assert.Contains("background-color", uss)

[<Fact>]
let ``bindings retain all supported fields`` () =
    let _, _, _, bindings = Program.emit (fixture "1.json")
    use json = System.Text.Json.JsonDocument.Parse bindings
    let binding = json.RootElement.GetProperty("a")
    Assert.Equal("Gold {gold}", binding.GetProperty("text").GetString())
    Assert.Equal("hpRatio", binding.GetProperty("width").GetString())
    Assert.Equal("open", binding.GetProperty("visible").GetString())

[<Fact>]
let ``image preserves background and emits slice and tint`` () =
    let uxml, uss, _, _ = Program.emit (fixture "3.json")
    Assert.Contains("morph-icon", uxml)
    Assert.Contains("background-color: #12345678;", uss)
    Assert.Contains("background-image: url(\"ui/icon with space.png\");", uss)
    Assert.Contains("-unity-background-image-tint-color: #abcdef;", uss)
    for side, value in ["left", 1; "top", 2; "right", 3; "bottom", 4] do
        Assert.Contains(sprintf "-unity-slice-%s: %d;" side value, uss)

[<Fact>]
let ``invalid slice is rejected`` () =
    let input = (fixture "3.json").Replace("1,\n            2,\n            3,\n            4", "-1,\n            2,\n            3,\n            4")
    Assert.True(fixture "3.json" <> input)
    Assert.ThrowsAny<Exception>(fun () -> Program.emit input |> ignore) |> ignore
