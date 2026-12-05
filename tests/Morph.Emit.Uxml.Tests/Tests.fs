module Tests

open System
open System.IO
open System.Xml.Linq
open Xunit

let fixture name = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", name)).Replace("\r\n", "\n")

[<Theory>]
[<InlineData("1")>]
[<InlineData("2")>]
[<InlineData("3")>]
[<InlineData("inventory")>]
let ``all output files match the golden files`` name =
    let input = fixture (name + ".json")
    let uxml, uss, events, bindings = Program.emit input
    Assert.Equal(fixture (name + ".uxml"), uxml)
    Assert.Equal(fixture (name + ".uss"), uss)
    Assert.Equal(fixture (name + ".events.json"), events)
    Assert.Equal(fixture (name + ".bindings.json"), bindings)
    Assert.Equal((uxml, uss, events, bindings), Program.emit input)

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
