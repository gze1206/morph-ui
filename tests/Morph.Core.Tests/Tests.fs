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
    let n = child 30. 10. |> bindText "골드 {gold} G" |> bindImage "iconPath" |> bindWidth "hpRatio" |> bindVisible "open"
    let doc = document "hud" 100. 100. (panel 100. 100. [n])
    use parsed = JsonDocument.Parse(json doc)
    let binding = parsed.RootElement.GetProperty("root").GetProperty("children").[0].GetProperty("bind")
    Assert.Equal("골드 {gold} G", binding.GetProperty("text").GetString())
    Assert.Equal("iconPath", binding.GetProperty("image").GetString())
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
    let rec flatten (node: JsonElement) = seq {
        yield node
        for child in node.GetProperty("children").EnumerateArray() do yield! flatten child
    }
    let find name = flatten (doc.RootElement.GetProperty("root")) |> Seq.find (fun n -> n.GetProperty("id").GetString().EndsWith("/n" + name))
    Assert.Equal("골드 {gold} G", (find "gold").GetProperty("bind").GetProperty("text").GetString())
    let fill = find "health-fill"
    Assert.Equal("hpRatio", fill.GetProperty("bind").GetProperty("width").GetString())
    Assert.Equal("../games/assets/ui/health-fill.png", fill.GetProperty("style").GetProperty("image").GetString())
    Assert.Equal(4, fill.GetProperty("style").GetProperty("imageSlice").GetArrayLength())
    let button = find "inventory"
    Assert.Equal("toggleInventory", button.GetProperty("events").GetProperty("click").GetString())
    Assert.Equal("inventoryButtonVisible", button.GetProperty("bind").GetProperty("visible").GetString())

[<Fact>]
let ``grid combinations stay within hug containers without overlap`` () =
    for columns in 1..12 do
        for count in 0..200 do
            let cells = [ for _ in 1..count -> panel 32. 32. [] ]
            let gridNode = grid columns 32. 32. 4. 4. cells
            let root = columnPanel 5. [gridNode] |> inset 8.
            let doc = document "test" 10000. 10000. root
            let container = doc.root
            let g = container.children[0]
            Assert.True(g.layout.x + g.layout.width <= container.layout.width)
            Assert.True(g.layout.y + g.layout.height <= container.layout.height)
            Assert.True(container.layout.width <= doc.viewport.width && container.layout.height <= doc.viewport.height)
            for i in 0..count-1 do
                let a = g.children[i].layout
                Assert.True(a.x >= 0. && a.y >= 0. && a.x + a.width <= g.layout.width && a.y + a.height <= g.layout.height)
                for j in i+1..count-1 do
                    let b = g.children[j].layout
                    Assert.True(a.x + a.width <= b.x || b.x + b.width <= a.x || a.y + a.height <= b.y || b.y + b.height <= a.y)

[<Fact>]
let ``fill weights and percent resolve from available parent size`` () =
    let root = rowPanel 10. [panel 20. 10. []; panel 0. 10. [] |> sizing (Morph.Core.Fill 1.) (Morph.Core.Fixed 10.); panel 0. 10. [] |> sizing (Morph.Core.Fill 2.) (Morph.Core.Fixed 10.)] |> sizing (Morph.Core.Fixed 200.) Morph.Core.Hug
    let doc = document "sizes" 200. 100. root
    Assert.Equal(160. / 3., doc.root.children[1].layout.width, 8)
    Assert.Equal(320. / 3., doc.root.children[2].layout.width, 8)
    let percent = panel 0. 0. [panel 0. 0. [] |> sizing (Morph.Core.Percent 0.5) (Morph.Core.Percent 0.25)] |> sizing (Morph.Core.Fixed 200.) (Morph.Core.Fixed 100.)
    let resolved = document "percent" 200. 100. percent
    Assert.Equal(100., resolved.root.children[0].layout.width)
    Assert.Equal(25., resolved.root.children[0].layout.height)

[<Fact>]
let ``inventory icons remain centered inside slots for supported sizes`` () =
    for columns in [3; 6; 10; 12] do
        for size in [48.; 80.; 96.] do
            let doc = Inventory.inventoryWithSize size columns 24
            let rec flatten n = seq { yield n; for child in n.children do yield! flatten child }
            let grid = flatten doc.root |> Seq.find (fun n -> n.kind = "grid")
            Assert.Equal(columns, grid.grid.columns)
            for slot in grid.children do
                let icon = slot.children |> List.find (fun n -> n.id.EndsWith("/nicon"))
                let frame = slot.children |> List.find (fun n -> n.id.EndsWith("/nframe"))
                Assert.Equal(size + 2. * InventoryTheme.frameOutset, frame.layout.width)
                Assert.Equal(size + 2. * InventoryTheme.frameOutset, frame.layout.height)
                Assert.Equal(-InventoryTheme.frameOutset, frame.layout.x)
                Assert.Equal(-InventoryTheme.frameOutset, frame.layout.y)
                Assert.True(InventoryTheme.spacing >= 2. * InventoryTheme.frameOutset)
                Assert.True(icon.layout.x >= 0. && icon.layout.y >= 0.)
                Assert.True(icon.layout.x + icon.layout.width <= size && icon.layout.y + icon.layout.height <= size)
                Assert.Equal(size / 2., icon.layout.x + icon.layout.width / 2.)
                Assert.Equal(size / 2., icon.layout.y + icon.layout.height / 2.)
                Assert.Contains(icon.layout.width, [|16.; 32.; 64.|])

[<Fact>]
let ``inventory grid is centered inside ornament padding`` () =
    for columns in [3; 6; 10; 12] do
        let doc = Inventory.inventory columns 100
        let rec flatten n = seq { yield n; for child in n.children do yield! flatten child }
        let grid = flatten doc.root |> Seq.find (fun n -> n.kind = "grid")
        let wrapper = flatten doc.root |> Seq.find (fun n -> n.id.EndsWith("/ngrid-container"))
        Assert.Equal(wrapper.layout.width / 2., grid.layout.x + grid.layout.width / 2.)
        Assert.True(doc.root.spec.padding >= InventoryTheme.frameSide)
        Assert.True(wrapper.layout.width >= 342.)

[<Fact>]
let ``demo inventory of 24 items fits the 1280x720 viewport`` () =
    for columns in [3; 6; 10] do
        let doc = Inventory.inventory columns 24
        Assert.True(doc.root.layout.width <= 1280.)
        Assert.True(doc.root.layout.height <= 688.)

[<Fact>]
let ``inventory detail action is right aligned`` () =
    for columns in [3; 6; 10; 12] do
        let doc = Inventory.inventory columns 24
        let rec flatten n = seq { yield n; for child in n.children do yield! flatten child }
        let details = flatten doc.root |> Seq.find (fun n -> n.id.EndsWith("/ndetails"))
        let action = details.children |> List.find (fun n -> n.id.EndsWith("/nuse"))
        Assert.Equal(details.layout.width, action.layout.x + action.layout.width)
        Assert.True(isNull doc.root.style.background)
module W = Morph.Core.Widgets

[<Fact>]
let ``declarative inventory matches existing UIL`` () =
    let slotSize, cols, count, spacing = 80., 6, 8, 6.
    let buttons =
        Inventory.sortOptions |> List.mapi (fun i text ->
            let key = if text = "이름순" then "name" else "quantity"
            W.Button text [ W.width 110.; W.height 32.; W.onClick ("sort:" + key); W.id ("sort-" + string i); W.background "#42516A"; W.color "#FFFFFF" ])
    let slots =
        [ for i in 0 .. count - 1 do
            yield W.Button "" [ W.width slotSize; W.height slotSize; W.onClick ("inventory.select." + string i); W.id ("slot-" + string i); W.background "#00000000";
                          W.children [ W.Panel [W.width 86.; W.height 86.; W.id "empty-frame"; W.background "#465463"; W.x -3.; W.y -3.] []
                                       W.Panel [W.width slotSize; W.height slotSize; W.id "tile"; W.background InventoryTheme.slotColor] []
                                       W.Panel [W.width 64.; W.height 64.; W.id "icon"; W.bindImage ("slotIcon" + string i); W.x 8.; W.y 8.] []
                                       W.Panel [W.width 86.; W.height 86.; W.id "frame"; W.slice (16.,16.,16.,16.); W.bindImage ("slotFrame" + string i); W.x -3.; W.y -3.] [] ] ] ]
    let grid = W.Grid [W.columns cols; W.cellWidth slotSize; W.cellHeight slotSize; W.gap spacing; W.id "slots"] slots
    let contentWidth = max 342. grid.layout.width
    let root = W.Column [W.gap 8.; W.padding InventoryTheme.framePadding; W.image "../games/assets/ui/panel-frame-small.png"; W.slice (InventoryTheme.frameSide, InventoryTheme.frameTop, InventoryTheme.frameSide, InventoryTheme.frameBottom)] [
        W.Panel [W.width 1.; W.height (InventoryTheme.frameTop - InventoryTheme.framePadding + 5.); W.id "frame-header-space"] []
        W.Text "인벤토리" [W.width 250.; W.height 32.; W.id "title"; W.color "#FFE5A0"; W.fontSize 24.]
        W.Wrap [W.width contentWidth; W.gap spacing; W.sizing Morph.Core.Hug Morph.Core.Hug; W.id "sort-options"] buttons
        W.Text "" [W.width 250.; W.height 25.; W.id "sort-direction"; W.bindText "{sortLabel}"]
        W.Panel [W.width contentWidth; W.height 30.; W.id "details"] [W.Text "아이템을 선택한다" [W.width 240.; W.height 30.; W.id "detail"; W.bindText "{detail}"]; W.Button "사용" [W.width 90.; W.height 30.; W.onClick "inventory.use"; W.id "use"; W.x (contentWidth - 90.)]]
        W.Panel [W.width contentWidth; W.height grid.layout.height; W.id "grid-container"] [{ grid with layout = { grid.layout with x = (contentWidth - grid.layout.width) / 2. } }]
        W.Panel [W.width 1.; W.height (max 0. (InventoryTheme.frameBottom - InventoryTheme.framePadding + 5.)); W.id "frame-footer-space"] [] ]
    let measured = document "inventory" 10000. 10000. root
    let actual = { measured with viewport = { width = measured.root.layout.width; height = measured.root.layout.height } }
    Assert.Equal(json (Inventory.inventoryWithSize slotSize cols count), json actual)

[<Fact>]
let ``image assets apply path and slice and fit aspect ratio`` () =
    let asset: Morph.Core.Assets.ImageAsset = { Path = "ui/frame.png"; Width = 200; Height = 100; Slice = Some (10, 20, 30, 40) }
    let node = panel 50. 50. [] |> useImage asset
    Assert.Equal("ui/frame.png", node.style.image)
    Assert.Equal<float>([|10.; 20.; 30.; 40.|], node.style.imageSlice)
    Assert.Equal((50., 25.), aspectFit (50., 50., asset))

[<Fact>]
let ``widget image asset applies its path and slice`` () =
    let asset: Morph.Core.Assets.ImageAsset = { Path = "ui/frame.png"; Width = 200; Height = 100; Slice = Some (1, 2, 3, 4) }
    let node = Morph.Core.Widgets.Panel [Morph.Core.Widgets.imageOf asset] []
    Assert.Equal("ui/frame.png", node.style.image)
    Assert.Equal<float>([|1.; 2.; 3.; 4.|], node.style.imageSlice)
[<Theory>]
[<InlineData(24, 6, "24-6.json")>]
[<InlineData(100, 10, "100-10.json")>]
let ``inventory UIL matches rewrite main baseline`` count columns filename =
    let fixture = System.IO.Path.Combine(__SOURCE_DIRECTORY__, "..", "fixtures", "inventory", filename)
    let expected = System.IO.File.ReadAllText(fixture)
    Assert.Equal(expected, json (Inventory.inventory columns count))


[<Fact>]
let ``hud matches previous JSON except resized inventory button`` () =
    let expected = System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "hud-before.json")))
    let actual = System.Text.Json.Nodes.JsonNode.Parse(Morph.Core.UI.json (Hud.create ()))
    let button = ((expected["root"]["children"]).AsArray()) |> Seq.find (fun n -> (n["id"]).GetValue<string>().EndsWith("/ninventory"))
    button["layout"]["height"] <- System.Text.Json.Nodes.JsonValue.Create(166.)
    button["layout"]["width"] <- System.Text.Json.Nodes.JsonValue.Create(360.)
    button["layout"]["x"] <- System.Text.Json.Nodes.JsonValue.Create(1520.)
    Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(expected, actual), sprintf "Expected: %s\nActual: %s" (expected.ToJsonString()) (actual.ToJsonString()))

[<Fact>]
let ``prefixed image omits empty slices`` () =
    let asset: Morph.Core.Assets.ImageAsset = { Path = "ui/test.png"; Width = 20; Height = 20; Slice = Some (0, 0, 0, 0) }
    let node = Morph.Core.Widgets.Panel [Morph.Core.Widgets.imageOfAt "../games/assets/" asset] []
    Assert.Equal("../games/assets/ui/test.png", node.style.image)
    Assert.Null(node.style.imageSlice)

[<Fact>]
let ``text alignment serializes only when configured`` () =
    let node = button 100. 30. "OK" "ok" |> textAlign "right" |> verticalAlign "bottom"
    use doc = JsonDocument.Parse(json (document "text" 100. 30. (panel 100. 30. [node])))
    let style = (doc.RootElement.GetProperty("root").GetProperty("children")[0]).GetProperty("style")
    Assert.Equal("right", style.GetProperty("textAlign").GetString())
    Assert.Equal("bottom", style.GetProperty("verticalAlign").GetString())
    Assert.Throws<ArgumentException>(fun () -> textAlign "bad" node |> ignore) |> ignore

[<Fact>]
let ``widget text alignment is optional and validates values`` () =
    let node = Morph.Core.Widgets.Button "OK" [Morph.Core.Widgets.textAlign "center"; Morph.Core.Widgets.verticalAlign "middle"]
    Assert.Equal("center", node.style.textAlign)
    Assert.Equal("middle", node.style.verticalAlign)
    let plain = button 20. 20. "" "click"
    Assert.Null(plain.style.textAlign)
    Assert.Null(plain.style.verticalAlign)
    Assert.Throws<ArgumentException>(fun () -> verticalAlign "bad" plain |> ignore) |> ignore
