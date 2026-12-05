module Morph.Core.Tests

open System
open System.Text.Json
open Xunit
open Morph.Core.UI

let child w h = label w h "text"

[<Fact>]
let ``row column and padding calculate coordinates`` () =
    let items = [child 10. 5.; child 20. 7.]
    Assert.Equal(13., (row 3. items).[1].layout.x)
    Assert.Equal(8., (column 3. items).[1].layout.y)
    let padded = padding 4. (row 3. items)
    Assert.Equal(17., padded[1].layout.x)
    Assert.Equal(4., padded[1].layout.y)

[<Fact>]
let ``wrap and grid calculate coordinates`` () =
    let items = [child 10. 5.; child 10. 7.; child 10. 5.]
    let wrapped = wrap 22. 2. 3. items
    Assert.Equal(12., wrapped[1].layout.x)
    Assert.Equal(10., wrapped[2].layout.y)
    let g = grid 2 10. 7. 2. 3. items
    Assert.Equal(12., g.children[1].layout.x)
    Assert.Equal(10., g.children[2].layout.y)
    Assert.Equal(17., g.layout.height)

[<Fact>]
let ``names remain stable and output is deterministic`` () =
    let namedChild = child 10. 5. |> named "target"
    let build xs = document "demo" 100. 100. (panel 100. 100. xs)
    let a = build [namedChild]
    let b = build [child 1. 1.; namedChild]
    Assert.Equal(a.root.children[0].id, b.root.children[1].id)
    Assert.Equal(json a, json (build [namedChild]))
    Assert.Throws<ArgumentException>(fun () -> build [namedChild; namedChild] |> ignore) |> ignore

[<Fact>]
let ``json uses UIL fields`` () =
    let doc = document "demo" 100. 80. (panel 100. 80. [button 20. 10. "Go" "go"])
    use parsed = JsonDocument.Parse(json doc)
    let root = parsed.RootElement
    Assert.Equal(1, root.GetProperty("version").GetInt32())
    Assert.Equal("demo", root.GetProperty("name").GetString())
    let b = root.GetProperty("root").GetProperty("children")[0]
    Assert.Equal("button", b.GetProperty("kind").GetString())
    Assert.Equal("Go", b.GetProperty("text").GetString())
    Assert.Equal("go", b.GetProperty("events").GetProperty("click").GetString())
    Assert.Equal(20., b.GetProperty("layout").GetProperty("width").GetDouble())

[<Fact>]
let ``invalid inputs are rejected`` () =
    Assert.Throws<ArgumentException>(fun () -> grid 0 1. 1. 0. 0. [] |> ignore) |> ignore
    Assert.Throws<ArgumentException>(fun () -> document "x" 1. 1. (child 1. 1.) |> ignore) |> ignore
    Assert.Throws<ArgumentException>(fun () -> child 1. 1. |> named "" |> ignore) |> ignore

[<Fact>]
let ``bindings serialize only specified fields`` () =
    let n = child 30. 10. |> bindText "골드 {gold} G" |> bindWidth "hpRatio" |> bindVisible "open"
    let doc = document "hud" 100. 100. (panel 100. 100. [n])
    use parsed = JsonDocument.Parse(json doc)
    let binding = parsed.RootElement.GetProperty("root").GetProperty("children").[0].GetProperty("bind")
    Assert.Equal("골드 {gold} G", binding.GetProperty("text").GetString())
    Assert.Equal("hpRatio", binding.GetProperty("width").GetString())
    Assert.Equal("open", binding.GetProperty("visible").GetString())

[<Fact>]
let ``builder supports bindings`` () =
    let result = Morph.Core.Builders.ui {
        yield Morph.Core.Builders.panel {
            size 20. 30.
            bindWidth "ratio"
            bindVisible "open"
            bindText "{value}"
            child (label 10. 10. "text")
        }
    }
    Assert.Equal("ratio", result.bind.width)
    Assert.Single(result.children) |> ignore

[<Fact>]
let ``image fields and slice serialize`` () =
    let node = Morph.Core.UI.icon 10. 10. "sword" |> image "ui/sword.png" |> slice (1., 2., 3., 4.) |> tint "#FFFFFF"
    use parsed = JsonDocument.Parse(json (document "image" 20. 20. (panel 20. 20. [node])))
    let style = parsed.RootElement.GetProperty("root").GetProperty("children").[0].GetProperty("style")
    Assert.Equal("ui/sword.png", style.GetProperty("image").GetString())
    Assert.Equal<float[]>([|1.; 2.; 3.; 4.|], style.GetProperty("imageSlice").EnumerateArray() |> Seq.map (fun x -> x.GetDouble()) |> Seq.toArray)
    Assert.Equal("#FFFFFF", style.GetProperty("imageTint").GetString())
    Assert.Throws<ArgumentException>(fun () -> node |> slice (-1., 0., 0., 0.) |> ignore) |> ignore

[<Fact>]
let ``builder supports image styling`` () =
    let result = Morph.Core.Builders.panel {
        image "ui/panel.png"
        slice (1., 2., 3., 4.)
        tint "#FFFFFF"
    }
    Assert.Equal("ui/panel.png", result.style.image)
    Assert.Equal<float[]>([|1.; 2.; 3.; 4.|], result.style.imageSlice)

[<Fact>]
let ``hud serializes bindings images and click`` () =
    use doc = JsonDocument.Parse(Morph.Core.UI.json (Hud.create ()))
    let children = doc.RootElement.GetProperty("root").GetProperty("children")
    let find name = children.EnumerateArray() |> Seq.find (fun n -> n.GetProperty("id").GetString().EndsWith("/n" + name))
    Assert.Equal("골드 {gold} G", (find "gold").GetProperty("bind").GetProperty("text").GetString())
    let fill = (find "health").GetProperty("children")[0]
    Assert.Equal("hpRatio", fill.GetProperty("bind").GetProperty("width").GetString())
    Assert.Equal("../games/assets/ui/health-bar.png", fill.GetProperty("style").GetProperty("image").GetString())
    Assert.Equal(4, fill.GetProperty("style").GetProperty("imageSlice").GetArrayLength())
    Assert.Equal("#E64545", fill.GetProperty("style").GetProperty("imageTint").GetString())
    let button = find "inventory"
    Assert.Equal("toggleInventory", button.GetProperty("events").GetProperty("click").GetString())
    Assert.Equal("inventoryButtonVisible", button.GetProperty("bind").GetProperty("visible").GetString())
