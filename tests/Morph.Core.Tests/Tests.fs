module Morph.Core.Tests

open System
open System.Text.Json
open System.IO
open Xunit
open Morph.Core.UI

let child w h = label w h "text"

[<Fact>]
let ``GH-26 AC-1 semantic IR preserves layout intent and declarations before resolution`` () =
    let action =
        button 20. 10. "Open" "open"
        |> named "a/b"
        |> position 7. -2.
        |> sizing (Morph.Core.Percent 0.25) (Morph.Core.Fixed 10.)
        |> minWidth 15.
        |> margin (1., 2., 3., 4.)
        |> image "ui/open.png"
        |> slice (1., 2., 3., 4.)
        |> bindText "Open {count}"
        |> bindVisible "available"
        |> bindWidth "ratio"
        |> bindImage "icon"
    let slot = grid 2 10. 20. 3. 4. [icon 10. 20. "gold"]
    let group = rowPanel 5. [action; slot] |> inset 3. |> clip
    let ir = Morph.Core.SemanticIr.normalize "IR / demo" 100. 80. (panel 100. 80. [group])
    let row = ir.Root.Children[0]
    let button = row.Children[0]
    let grid = row.Children[1]
    Assert.Equal("IR / demo", ir.Name)
    Assert.Equal((100., 80.), (ir.Viewport.width, ir.Viewport.height))
    Assert.Equal("IR%20%2F%20demo/i0", ir.Root.Id)
    Assert.Equal("IR%20%2F%20demo/i0/i0", row.Id)
    Assert.Equal(None, row.AuthoredName)
    Assert.Equal(group.spec, row.LayoutSpec)
    Assert.True(row.Style.clip)
    Assert.Equal<string>([|row.Id + "/na%2Fb"; row.Id + "/i1"|], row.Children |> List.map (fun node -> node.Id) |> List.toArray)
    Assert.Equal(Some "a/b", button.AuthoredName)
    Assert.Equal(action.spec, button.LayoutSpec)
    Assert.Equal((7., -2.), (button.OffsetX, button.OffsetY))
    Assert.Equal("button", button.Kind)
    Assert.Equal("Open", button.Text)
    Assert.Equal(action.style, button.Style)
    Assert.Equal(action.events, button.Events)
    Assert.Equal(action.bind, button.Bind)
    Assert.Equal(slot.grid, grid.Grid)
    Assert.Equal("gold", grid.Children[0].Icon)

[<Fact>]
let ``GH-26 AC-1 semantic IR checks logical identity within each parent`` () =
    let namedChild = child 10. 5. |> named "same"
    let group children = panel 20. 20. children
    let valid = group [group [namedChild]; group [namedChild]]
    let ir = Morph.Core.SemanticIr.normalize "path" 100. 80. valid
    Assert.Equal("path/i0/i0/nsame", ir.Root.Children[0].Children[0].Id)
    Assert.Equal("path/i0/i1/nsame", ir.Root.Children[1].Children[0].Id)
    let error =
        Assert.Throws<ArgumentException>(fun () ->
            Morph.Core.SemanticIr.normalize "path" 100. 80. (group [namedChild; namedChild]) |> ignore)
    Assert.Equal("root", error.ParamName)
    Assert.Contains("duplicate node name: path/i0/nsame", error.Message)

[<Fact>]
let ``GH-26 AC-2 baseline lowering resolves authored constraints and emits UIL v1`` () =
    let fixedChild = child 12. 10. |> named "fixed"
    let fillChild = button 0. 8. "Open" "open" |> sizing (Morph.Core.Fill 1.) (Morph.Core.Fixed 8.)
    let row =
        rowPanel 4. [fixedChild; fillChild]
        |> sizing (Morph.Core.Percent 0.5) Morph.Core.Hug
        |> inset 3.
        |> position 10. 6.
    let root = panel 120. 80. [row]
    let ir = Morph.Core.SemanticIr.normalize "lower" 120. 80. root
    let result = Morph.Core.SemanticIr.lowerToUilV1 ir
    let resolved = result.root.children[0]
    let fill = resolved.children[1]
    Assert.Equal(1, result.version)
    Assert.Equal("lower/i0/i0", resolved.id)
    Assert.Equal((10., 6., 60., 16.), (resolved.layout.x, resolved.layout.y, resolved.layout.width, resolved.layout.height))
    Assert.Equal("lower/i0/i0/nfixed", resolved.children[0].id)
    Assert.Equal("lower/i0/i0/i1", fill.id)
    Assert.Equal((19., 3., 38., 8.), (fill.layout.x, fill.layout.y, fill.layout.width, fill.layout.height))
    Assert.Equal("open", fill.events.click)
    Assert.Equal(json result, json (document "lower" 120. 80. root))

[<Fact>]
let ``GH-1 AC-1 wire output retains resolved positions and logical child order`` () =
    let ordered =
        rowPanel 3. [ child 10. 5. |> named "a/b"; child 20. 7. ]
        |> position -2. 8.
    let actual = document "wire contract" 100. 80. (panel 100. 80. [ ordered ]) |> json
    let path = Path.Combine(__SOURCE_DIRECTORY__, "..", "fixtures", "uil-v1", "wire.json")
    Assert.True(File.Exists path, "Missing the UIL v1 wire baseline (wire.json)")
    let expected = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText path)
    Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(expected, System.Text.Json.Nodes.JsonNode.Parse actual), actual)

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
        let wrapper = flatten doc.root |> Seq.find (fun n -> n.id.EndsWith("/ngrid-viewport"))
        let popup = doc.root.children[0]
        Assert.Equal(popup.layout.width / 2., wrapper.layout.x + grid.layout.x + grid.layout.width / 2.)
        Assert.True(popup.spec.padding >= InventoryTheme.frameSide)
        Assert.True(wrapper.layout.x >= InventoryTheme.frameSide)

[<Fact>]
let ``demo inventory of 24 items fits the 1280x720 viewport`` () =
    for columns in [3; 6; 10] do
        let doc = Inventory.inventory columns 24
        Assert.True(doc.root.layout.width <= 1280.)
        Assert.True(doc.root.children[0].layout.height <= 688.)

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
        Inventory.sortOptions |> List.mapi (fun i (text, sortKey) ->
            let key = InventoryComponents.sortKeyValue sortKey
            W.Button text [ W.width 110.; W.height 32.; W.onClick ("sort:" + key); W.id ("sort-" + string i); W.background "#42516A"; W.color "#FFFFFF" ])
    let slots =
        [ for i in 0 .. count - 1 do
            let outerSize = slotSize + 2. * InventoryTheme.frameOutset
            yield W.Button "" [ W.width slotSize; W.height slotSize; W.onClick ("inventory.select." + string i); W.id ("slot-" + string i); W.background "#00000000";
                          W.children [ W.Panel [W.width outerSize; W.height outerSize; W.id "empty-frame"; W.background "#465463"; W.x (-InventoryTheme.frameOutset); W.y (-InventoryTheme.frameOutset)] []
                                       W.Panel [W.width slotSize; W.height slotSize; W.id "tile"; W.background InventoryTheme.slotColor] []
                                       W.Panel [W.width 64.; W.height 64.; W.id "icon"; W.bindImage ("slotIcon" + string i); W.x 8.; W.y 8.] []
                                       W.Panel [W.width outerSize; W.height outerSize; W.id "frame"; W.slice (16.,16.,16.,16.); W.bindImage ("slotFrame" + string i); W.x (-InventoryTheme.frameOutset); W.y (-InventoryTheme.frameOutset)] [] ] ] ]
    let grid = W.Grid [W.columns cols; W.cellWidth slotSize; W.cellHeight slotSize; W.gap spacing; W.id "slots"] slots
    let innerWidth = 1920. - 32. - 2. * InventoryTheme.framePadding
    let gridHeight = 1080. - 32. - InventoryTheme.frameTop - InventoryTheme.frameBottom - 32. - 32. - 25. - 30. - 4. * 18.
    let gridViewport = W.Column [W.gap 0.; W.padding InventoryTheme.frameOutset; W.id "grid-viewport"] [grid] |> maxHeight gridHeight |> clip
    let details = W.Row [W.gap spacing; W.id "details"] [
        W.Text "아이템을 선택한다" [W.width 200.; W.height 30.; W.id "detail"; W.bindText "{detail}"]
        W.Button "사용" [W.width 90.; W.height 30.; W.onClick "inventory.use"; W.id "use"; W.background "#42516A"; W.textAlign "center"] ]
    let popup = W.Column [W.gap 18.; W.padding InventoryTheme.framePadding; W.image "../games/assets/ui/panel-frame-small.png"; W.slice (InventoryTheme.frameSide, InventoryTheme.frameTop, InventoryTheme.frameSide, InventoryTheme.frameBottom); W.id "popup"] [
        W.Text "인벤토리" [W.width 250.; W.height 32.; W.id "title"; W.color "#FFE5A0"; W.fontSize 24.; W.textAlign "center"]
        W.Wrap [W.width innerWidth; W.gap spacing; W.sizing Morph.Core.Hug Morph.Core.Hug; W.id "sort-options"] buttons
        W.Text "" [W.width 250.; W.height 25.; W.id "sort-direction"; W.bindText "{sortLabel}"; W.textAlign "center"]
        details; gridViewport ] |> align Morph.Core.CrossCenter |> minWidth (342. + 2. * InventoryTheme.framePadding) |> maxWidth 1888. |> maxHeight 1048.
    let root = W.Column [W.sizing (Morph.Core.Fixed 1920.) (Morph.Core.Fixed 1080.)] [popup] |> justify Morph.Core.Center |> align Morph.Core.CrossCenter
    let actual = document "inventory" 1920. 1080. root
    Assert.Equal(json (Inventory.inventoryWithSize slotSize cols count), json actual)

[<Fact>]
let ``image assets apply path and slice and fit aspect ratio`` () =
    let asset: Morph.Core.Assets.ImageAsset = { Path = "ui/frame.png"; Width = 200; Height = 100; Slice = Some (10, 20, 30, 40) }
    let node = panel 50. 50. [] |> useImage asset
    Assert.Equal("ui/frame.png", node.style.image)
    Assert.True([|10.; 20.; 30.; 40.|] = node.style.imageSlice)
    Assert.Equal((50., 25.), aspectFit (50., 50., asset))

[<Fact>]
let ``widget image asset applies its path and slice`` () =
    let asset: Morph.Core.Assets.ImageAsset = { Path = "ui/frame.png"; Width = 200; Height = 100; Slice = Some (1, 2, 3, 4) }
    let node = Morph.Core.Widgets.Panel [Morph.Core.Widgets.imageOf asset] []
    Assert.Equal("ui/frame.png", node.style.image)
    Assert.True([|1.; 2.; 3.; 4.|] = node.style.imageSlice)
[<Theory>]
[<InlineData(24, 6, "24-6.json")>]
[<InlineData(100, 10, "100-10.json")>]
let ``GH-26 AC-2 inventory UIL matches viewport snapshot`` count columns filename =
    let fixture = System.IO.Path.Combine(__SOURCE_DIRECTORY__, "..", "fixtures", "inventory", filename)
    let expected = System.IO.File.ReadAllBytes(fixture)
    let actual = json (Inventory.inventory columns count) |> System.Text.Encoding.UTF8.GetBytes
    Assert.Equal<byte>(expected, actual)

[<Fact>]
let ``GH-1 AC-3 GH-26 AC-2 demo outputs match the shared consumer inputs`` () =
    let fixtures = Path.Combine(__SOURCE_DIRECTORY__, "..", "fixtures")
    use manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixtures, "uil-v1", "cases.json")))
    for id, output in ["inventory", Inventory.inventory 6 24; "hud", Hud.create ()] do
        let entry = manifest.RootElement.EnumerateArray() |> Seq.find (fun e -> e.GetProperty("id").GetString() = id)
        let path = Path.Combine(fixtures, entry.GetProperty("path").GetString())
        let expected = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText path)
        let actual = System.Text.Json.Nodes.JsonNode.Parse(json output)
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(expected, actual), $"{id}: UIL output differs from the shared input")


[<Fact>]
let ``hud preserves layout and centers inventory text inside its frame`` () =
    let expected = System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "hud-before.json")))
    let actual = System.Text.Json.Nodes.JsonNode.Parse(Morph.Core.UI.json (Hud.create ()))
    let findButton (doc: System.Text.Json.Nodes.JsonNode) = ((doc["root"]["children"]).AsArray()) |> Seq.find (fun n -> (n["id"]).GetValue<string>().EndsWith("/ninventory"))
    let button = findButton actual
    Assert.Equal(360., (button["layout"]["width"]).GetValue<float>())
    Assert.Equal(200., (button["layout"]["height"]).GetValue<float>())
    Assert.Equal("toggleInventory", (button["events"]["click"]).GetValue<string>())
    let label = button["children"][0]
    Assert.Equal("인벤토리 [I]", (label["text"]).GetValue<string>())
    Assert.Equal("center", (label["style"]["textAlign"]).GetValue<string>())
    Assert.Equal("middle", (label["style"]["verticalAlign"]).GetValue<string>())
    (findButton expected).ReplaceWith(button.DeepClone())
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

[<Fact>]
let ``hug includes per side padding and margins`` () =
    let a = panel 10. 5. [] |> margin (1., 2., 3., 4.)
    let b = panel 20. 7. [] |> margin (2., 3., 4., 5.)
    let root = rowPanel 6. [a; b] |> padding4 (7., 8., 9., 10.)
    let n = (document "box" 500. 500. root).root
    Assert.Equal(68., n.layout.width)
    Assert.Equal(29., n.layout.height)
    Assert.Equal(14., n.children[0].layout.x)
    Assert.Equal(8., n.children[0].layout.y)
    Assert.Equal(37., n.children[1].layout.x)

[<Fact>]
let ``row distributes and aligns children`` () =
    let root = rowPanel 10. [panel 20. 10. []; panel 20. 20. []] |> sizing (Morph.Core.Fixed 100.) (Morph.Core.Fixed 50.) |> justify Morph.Core.SpaceBetween |> align Morph.Core.CrossCenter
    let n = (document "align" 100. 50. root).root
    Assert.Equal(80., n.children[1].layout.x)
    Assert.Equal(20., n.children[0].layout.y)

[<Fact>]
let ``constraints clamp hug and fill and serialize clip`` () =
    let root = rowPanel 0. [panel 0. 10. [] |> sizing (Morph.Core.Fill 1.) (Morph.Core.Fixed 10.) |> maxWidth 40.] |> sizing (Morph.Core.Fixed 100.) Morph.Core.Hug |> minHeight 20. |> clip
    let d = document "limits" 100. 100. root
    Assert.Equal(40., d.root.children[0].layout.width)
    Assert.Equal(20., d.root.layout.height)
    use j = JsonDocument.Parse(json d)
    Assert.True(j.RootElement.GetProperty("root").GetProperty("style").GetProperty("clip").GetBoolean())

[<Fact>]
let ``sliced panel reserves frame for its content`` () =
    let n = columnPanel 0. [panel 10. 20. []] |> inset 2. |> slice (5., 6., 7., 8.) |> document "frame" 100. 100.
    Assert.Equal(22., n.root.layout.width)
    Assert.Equal(34., n.root.layout.height)
    Assert.Equal(5., n.root.children[0].layout.x)
    Assert.Equal(6., n.root.children[0].layout.y)

[<Fact>]
let ``inventory remains in viewport across columns items and buttons`` () =
    for width, height in [1280., 720.; 1920., 1080.; 390., 844.] do
        for columns in 1..12 do
            for count in 0..200 do
                for buttonCount in 2..8 do
                    let labels = [ for i in 1..buttonCount -> (String.replicate i "정렬", InventoryComponents.SortKey.Name) ]
                    let d = Inventory.inventoryViewportWithButtons 80. columns count width height labels
                    let popup = d.root.children[0]
                    let within w h (n: Morph.Core.Node) = n.layout.x >= 0. && n.layout.y >= 0. && n.layout.x + n.layout.width <= w + 0.001 && n.layout.y + n.layout.height <= h + 0.001
                    Assert.True(within width height popup, sprintf "viewport %g %g columns %d count %d buttons %d" width height columns count buttonCount)
                    for child in popup.children do
                        Assert.True(within popup.layout.width popup.layout.height child, sprintf "popup child %s viewport %g %g columns %d count %d buttons %d" child.id width height columns count buttonCount)

[<Fact>]
let ``ui builder exposes layout operations`` () =
    let n = Morph.Core.Builders.ui {
        padding4 (1., 2., 3., 4.)
        margin (0., 1., 0., 1.)
        gap 5.
        justify Morph.Core.Center
        align Morph.Core.CrossEnd
        minWidth 30.
        maxHeight 50.
        clip
    }
    let d = document "builder" 100. 100. n
    Assert.Equal(30., d.root.layout.width)
    Assert.True(d.root.style.clip)

[<Fact>]
let ``hug measures korean text and wrapped height`` () =
    let n = label 0. 0. "가나다A" |> fontSize 10. |> sizing Morph.Core.Hug Morph.Core.Hug |> maxWidth 20.
    let d = document "text" 100. 100. (columnPanel 0. [n])
    let l = d.root.children[0]
    Assert.Equal(20., l.layout.width)
    Assert.Equal(24., l.layout.height)

[<Fact>]
let ``stretch respects constraints and arranges grandchildren`` () =
    let child = columnPanel 0. [panel 0. 10. [] |> sizing (Morph.Core.Fill 1.) (Morph.Core.Fixed 10.)] |> maxWidth 80.
    let root = columnPanel 0. [child] |> sizing (Morph.Core.Fixed 100.) Morph.Core.Hug |> align Morph.Core.Stretch
    let n = (document "stretch" 100. 100. root).root.children[0]
    Assert.Equal(80., n.layout.width)
    Assert.Equal(80., n.children[0].layout.width)

[<Fact>]
let ``negative margins reduce stack spacing and hug size`` () =
    let root = rowPanel 5. [panel 10. 10. [] |> margin (0., -2., 0., 0.); panel 10. 10. [] |> margin (0., 0., 0., -2.)]
    let n = (document "negative" 100. 100. root).root
    Assert.Equal(21., n.layout.width)
    Assert.Equal(11., n.children[1].layout.x)

[<Fact>]
let ``inventory clip retains expanded frames when grid fits`` () =
    let doc = Inventory.inventoryViewport 48. 6 24 1280. 720.
    let rec flatten n = seq { yield n; for c in n.children do yield! flatten c }
    let viewport = flatten doc.root |> Seq.find (fun n -> n.id.EndsWith("/ngrid-viewport"))
    let grid = viewport.children[0]
    Assert.True(viewport.style.clip)
    for slot in grid.children do
        let frame = slot.children |> List.find (fun n -> n.id.EndsWith("/nframe"))
        let x = grid.layout.x + slot.layout.x + frame.layout.x
        let y = grid.layout.y + slot.layout.y + frame.layout.y
        Assert.True(x >= 0. && y >= 0. && x + frame.layout.width <= viewport.layout.width && y + frame.layout.height <= viewport.layout.height)

[<Fact>]
let ``GH-28 AC-1 semantic binding analysis reports key id and property`` () =
    let node = label 10. 5. "" |> named "label" |> bindText "{a} {b} {a}" |> bindWidth "a" |> bindVisible "" |> bindImage "art"
    let ir = Morph.Core.SemanticIr.normalize "binding" 100. 80. (panel 100. 80. [node])
    let moduleType = typeof<Morph.Core.SemanticIr.SemanticDocument>.Assembly.GetType("Morph.Core.SemanticIr")
    let methodInfo = moduleType.GetMethod("analyzeBindings", System.Reflection.BindingFlags.Static ||| System.Reflection.BindingFlags.Public ||| System.Reflection.BindingFlags.NonPublic)
    Assert.NotNull(methodInfo)
    let result = methodInfo.Invoke(null, [|box ir|]) :?> (string * string * string) list
    Assert.Equal<(string * string * string)>([|("a", "binding/i0/nlabel", "text"); ("b", "binding/i0/nlabel", "text"); ("a", "binding/i0/nlabel", "width"); ("", "binding/i0/nlabel", "visible"); ("art", "binding/i0/nlabel", "image")|], result |> List.toArray)

[<Fact>]
let ``GH-28 AC-2 compiled analysis matches Three.js subscription keys`` () =
    let bound = label 20. 10. "" |> named "label" |> bindText "{a} {b} {a}" |> bindWidth "a" |> bindVisible "" |> bindImage "art"
    let ir = Morph.Core.SemanticIr.normalize "compare" 100. 80. (panel 100. 80. [bound])
    let doc = Morph.Core.SemanticIr.lowerToUilV1 ir
    let analysis = Morph.Core.SemanticIr.analyzeBindings ir |> List.map (fun (key,id,field) -> [|key;id;field|])
    let input = System.Text.Json.JsonSerializer.Serialize {| document = doc; analysis = analysis |}
    let path = Path.GetTempFileName()
    try
        File.WriteAllText(path, input)
        let script = Path.GetFullPath(Path.Combine(__SOURCE_DIRECTORY__, "..", "binding-index-comparison.mjs"))
        let start = Diagnostics.ProcessStartInfo("node", UseShellExecute = false)
        start.ArgumentList.Add(script)
        start.ArgumentList.Add(path)
        use child = Diagnostics.Process.Start(start)
        child.WaitForExit()
        Assert.Equal(0, child.ExitCode)
    finally File.Delete(path)

[<Fact>]
let ``GH-46 AC-1 invalid replacement preserves active document and disposal ends updates`` () =
    let backendType = typeof<Morph.Core.Document>.Assembly.GetType("Morph.Core.Backend.MemoryBackend")
    Assert.NotNull(backendType)
    let backend = Activator.CreateInstance(backendType)
    let create = backendType.GetMethod("Create", System.Reflection.BindingFlags.Instance ||| System.Reflection.BindingFlags.Public ||| System.Reflection.BindingFlags.NonPublic)
    Assert.NotNull(create)
    let original = document "original" 100. 80. (panel 100. 80. [])
    let instance = create.Invoke(backend, [| box original |])
    let instanceType = instance.GetType()
    let invalid = { original with version = 999; name = "invalid" }
    let replace = instanceType.GetMethod("Replace", System.Reflection.BindingFlags.Instance ||| System.Reflection.BindingFlags.Public ||| System.Reflection.BindingFlags.NonPublic)
    Assert.False(unbox<bool> (replace.Invoke(instance, [| box invalid |])))
    let active = instanceType.GetProperty("Document", System.Reflection.BindingFlags.Instance ||| System.Reflection.BindingFlags.Public ||| System.Reflection.BindingFlags.NonPublic).GetValue(instance) :?> Morph.Core.Document
    Assert.Equal("original", active.name)
    (instance :?> IDisposable).Dispose()
    (instance :?> IDisposable).Dispose()
    let error = Assert.Throws<System.Reflection.TargetInvocationException>(fun () -> replace.Invoke(instance, [| box original |]) |> ignore)
    Assert.IsType<ObjectDisposedException>(error.InnerException) |> ignore

[<Fact>]
let ``GH-46 AC-2 instances isolate state and disposed instances reject reads`` () =
    let backendType = typeof<Morph.Core.Document>.Assembly.GetType("Morph.Core.Backend.MemoryBackend")
    let flags = System.Reflection.BindingFlags.Instance ||| System.Reflection.BindingFlags.Public ||| System.Reflection.BindingFlags.NonPublic
    let backend = Activator.CreateInstance(backendType)
    let doc = document "isolation" 100. 80. (panel 100. 80. [])
    let first = backendType.GetMethod("Create", flags).Invoke(backend, [| box doc |])
    let second = backendType.GetMethod("Create", flags).Invoke(backend, [| box doc |])
    let instanceType = first.GetType()
    let setState = instanceType.GetMethod("SetState", flags)
    let getState = instanceType.GetMethod("GetState", flags)
    Assert.NotNull(setState)
    Assert.NotNull(getState)
    setState.Invoke(first, [| box "score"; box "42" |]) |> ignore
    Assert.Equal("42", getState.Invoke(first, [| box "score" |]) :?> string)
    Assert.Null(getState.Invoke(second, [| box "score" |]))
    (first :?> IDisposable).Dispose()
    let error = Assert.Throws<System.Reflection.TargetInvocationException>(fun () -> getState.Invoke(first, [| box "score" |]) |> ignore)
    Assert.IsType<ObjectDisposedException>(error.InnerException) |> ignore
    (second :?> IDisposable).Dispose()

[<Fact>]
let ``GH-46 AC-1 replacement rejects invalid node dimensions without changing active document`` () =
    let flags = System.Reflection.BindingFlags.Instance ||| System.Reflection.BindingFlags.Public ||| System.Reflection.BindingFlags.NonPublic
    let backendType = typeof<Morph.Core.Document>.Assembly.GetType("Morph.Core.Backend.MemoryBackend")
    let backend = Activator.CreateInstance(backendType)
    let original = document "original" 100. 80. (panel 100. 80. [])
    let instance = backendType.GetMethod("Create", flags).Invoke(backend, [| box original |])
    let instanceType = instance.GetType()
    let badRoot = { original.root with layout = { original.root.layout with width = -1. } }
    let invalid = { original with root = badRoot; name = "invalid" }
    Assert.False(unbox<bool> (instanceType.GetMethod("Replace", flags).Invoke(instance, [| box invalid |])))
    let active = instanceType.GetProperty("Document", flags).GetValue(instance) :?> Morph.Core.Document
    Assert.Equal("original", active.name)
    (instance :?> IDisposable).Dispose()

[<Fact>]
let ``GH-46 AC-2 state keys are scoped to instance and replacement generation`` () =
    let doc = document "keys" 100. 80. (panel 100. 80. [])
    let backend = Morph.Core.Backend.MemoryBackend()
    use first = backend.Create(doc)
    use second = backend.Create(doc)
    let key = first.ResolveKey("score")
    first.SetValue(key, "42")
    Assert.Equal("42", first.GetValue(key))
    Assert.Throws<ArgumentException>(fun () -> second.GetValue(key) |> ignore) |> ignore
    let invalid = { doc with version = 999 }
    Assert.False(first.Replace(invalid))
    Assert.Equal("42", first.GetValue(key))
    Assert.True(first.Replace(doc))
    Assert.Throws<ArgumentException>(fun () -> first.GetValue(key) |> ignore) |> ignore
    Assert.Equal("42", first.GetValue(first.ResolveKey("score")))

[<Fact>]
let ``GH-46 AC-3 render batches retain order and are copied when retained`` () =
    let sink = Morph.Core.Backend.MemoryRenderSink()
    let commands = [| Morph.Core.Backend.DrawCommand(1, 2.); Morph.Core.Backend.DrawCommand(2, 3.) |]
    (sink :> Morph.Core.Backend.IRenderSink).Submit(System.ReadOnlySpan<_>(commands))
    commands[0] <- Morph.Core.Backend.DrawCommand(9, 0.)
    Assert.Equal<int>([| 1; 2 |], sink.Snapshot() |> Array.map (fun command -> command.NodeIndex))

[<Fact>]
let ``GH-46 AC-1 invalid label replacement leaves document and state unchanged`` () =
    let original = document "original" 100. 80. (panel 100. 80. [label 10. 10. "ok"])
    let instance = Morph.Core.Backend.MemoryBackend().Create(original)
    use lifetime = instance
    instance.SetState("score", "42")
    let label = { original.root.children.Head with text = null }
    let invalid = { original with name = "invalid"; root = { original.root with children = [label] } }
    Assert.False(instance.Replace(invalid))
    Assert.Equal("original", instance.Document.name)
    Assert.Equal("42", instance.GetState("score"))
    Assert.Throws<ArgumentException>(fun () -> Morph.Core.Backend.MemoryBackend().Create(invalid) |> ignore) |> ignore

[<Fact>]
let ``GH-46 AC-1 caller mutation cannot change an active document`` () =
    let input = document "stable" 100. 80. (panel 100. 80. [label 10. 10. "before"])
    use instance = Morph.Core.Backend.MemoryBackend().Create(input)
    typeof<Morph.Core.Document>.GetProperty("name").SetValue(input, "mutated")
    typeof<Morph.Core.Node>.GetProperty("text").SetValue(input.root.children.Head, "mutated")
    Assert.Equal("stable", instance.Document.name)
    Assert.Equal("before", instance.Document.root.children.Head.text)
    let exposed = instance.Document
    typeof<Morph.Core.Document>.GetProperty("name").SetValue(exposed, "mutated again")
    Assert.Equal("stable", instance.Document.name)

[<Fact>]
let ``GH-46 AC-1 invalid image slice does not replace the active document`` () =
    let doc = document "before" 100. 80. (panel 100. 80. [])
    use instance = Morph.Core.Backend.MemoryBackend().Create(doc)
    let style = { doc.root.style with image = "image.png"; imageSlice = [| 1.; -1.; 1.; 1. |] }
    let bad = { doc with name = "bad"; root = { doc.root with style = style } }
    Assert.False(instance.Replace(bad))
    Assert.Equal("before", instance.Document.name)

[<Fact>]
let ``GH-46 AC-1 creates instances for shared UIL fixtures`` () =
    let fixtures = [ "inventory/24-6.json"; "uil-v1/hud.json"; "phase2/wrappers.json" ]
    for path in fixtures do
        let fullPath = Path.Combine(__SOURCE_DIRECTORY__, "..", "fixtures", path)
        let input = JsonSerializer.Deserialize<Morph.Core.Document>(File.ReadAllText(fullPath))
        use instance = Morph.Core.Backend.MemoryBackend().Create(input)
        Assert.Equal(input.name, instance.Document.name)

[<Fact>]
let ``GH-46 AC-1 AC-2 lifetime guards reject other threads and disposed calls`` () =
    let doc = document "thread" 100. 80. (panel 100. 80. [])
    let instance = Morph.Core.Backend.MemoryBackend().Create(doc)
    let key = instance.ResolveKey("score")
    let mutable threadError: exn = null
    let otherThread = System.Threading.Thread(System.Threading.ThreadStart(fun () ->
        try instance.GetValue(key) |> ignore with error -> threadError <- error))
    otherThread.Start()
    otherThread.Join()
    Assert.IsType<InvalidOperationException>(threadError) |> ignore
    instance.SetValue(key, "1")
    (instance :> IDisposable).Dispose()
    (instance :> IDisposable).Dispose()
    Assert.Throws<ObjectDisposedException>(fun () -> instance.Document |> ignore) |> ignore
    Assert.Throws<ObjectDisposedException>(fun () -> instance.ResolveKey("x") |> ignore) |> ignore
    Assert.Throws<ObjectDisposedException>(fun () -> instance.SetValue(key, "x")) |> ignore
    Assert.Throws<ObjectDisposedException>(fun () -> instance.GetValue(key) |> ignore) |> ignore
    Assert.Throws<ObjectDisposedException>(fun () -> instance.Replace(doc) |> ignore) |> ignore

[<Fact>]
let ``GH-46 AC-3 wrappers fixture preserves bounds order clipping and visibility`` () =
    let path = Path.Combine(__SOURCE_DIRECTORY__, "..", "fixtures", "phase2", "wrappers.json")
    let doc = JsonSerializer.Deserialize<Morph.Core.Document>(File.ReadAllText(path))
    use instance = Morph.Core.Backend.MemoryBackend().Create(doc)
    let frame = instance.SnapshotFrame()
    Assert.Equal<string>([| "example"; "example/outer"; "example/outer/inner"; "example/outer/inner/lower"; "example/outer/inner/upper" |], frame |> Array.map (fun node -> node.Id))
    let upper = frame[4]
    Assert.Equal((13.25, 11., 24., 20.), (upper.X, upper.Y, upper.Width, upper.Height))
    Assert.Equal((3., 4., 30., 30.), (upper.ClipX, upper.ClipY, upper.ClipWidth, upper.ClipHeight))
    Assert.Equal("#0000ff80", upper.Background)
    Assert.True(upper.Visible)
    instance.SetState("open", "false")
    let hidden = instance.SnapshotFrame()
    Assert.All(hidden, fun node -> Assert.False(node.Visible))

[<Fact>]
let ``GH-46 AC-3 inventory fixture retains image and nine slice data`` () =
    let path = Path.Combine(__SOURCE_DIRECTORY__, "..", "fixtures", "inventory", "24-6.json")
    let doc = JsonSerializer.Deserialize<Morph.Core.Document>(File.ReadAllText(path))
    use instance = Morph.Core.Backend.MemoryBackend().Create(doc)
    let popup = instance.SnapshotFrame() |> Array.find (fun node -> node.Id = "inventory/i0/npopup")
    Assert.Equal((421., 107., 438., 506.), (popup.X, popup.Y, popup.Width, popup.Height))
    Assert.Equal("../games/assets/ui/panel-frame-small.png", popup.Image)
    Assert.True(popup.ImageSlice = [|43.; 60.; 43.; 55.|])
    popup.ImageSlice[0] <- 0.
    let again = instance.SnapshotFrame() |> Array.find (fun node -> node.Id = popup.Id)
    Assert.Equal(43., again.ImageSlice[0])

[<Fact>]
let ``GH-46 AC-4 wrapper replay selects topmost clipped button and updates focus`` () =
    let path = Path.Combine(__SOURCE_DIRECTORY__, "..", "fixtures", "phase2", "wrappers.json")
    let doc = JsonSerializer.Deserialize<Morph.Core.Document>(File.ReadAllText(path))
    use instance = Morph.Core.Backend.MemoryBackend().Create(doc)
    let lower = instance.ClickAt(8., 13.) |> Option.get
    Assert.Equal(("example/outer/inner/lower", "lower.click"), (lower.Id, lower.Event))
    let upper = instance.ClickAt(16., 16.) |> Option.get
    Assert.Equal(("example/outer/inner/upper", "upper.click"), (upper.Id, upper.Event))
    Assert.Equal(upper.Id, instance.FocusedId)
    Assert.Equal(upper.Event, (instance.ActivateFocused() |> Option.get).Event)
    Assert.True(instance.ClickAt(34., 16.).IsNone)
    instance.SetState("open", "false")
    Assert.True(instance.ClickAt(16., 16.).IsNone)

[<Fact>]
let ``GH-46 AC-3 AC-4 hud replay tracks bound size visibility and clicks`` () =
    let path = Path.Combine(__SOURCE_DIRECTORY__, "..", "fixtures", "uil-v1", "hud.json")
    let doc = JsonSerializer.Deserialize<Morph.Core.Document>(File.ReadAllText(path))
    use instance = Morph.Core.Backend.MemoryBackend().Create(doc)
    instance.SetState("hpRatio", "0.25")
    instance.SetState("inventoryButtonVisible", "true")
    let frame = instance.SnapshotFrame()
    let health = frame |> Array.find (fun node -> node.Id = "hud/i0/nhealth/nhealth-fill")
    Assert.Equal(86.25, health.Width)
    let selected = instance.ClickAt(1700., 956.) |> Option.get
    Assert.Equal(("hud/i0/ninventory", "toggleInventory"), (selected.Id, selected.Event))
    instance.SetState("hpRatio", "2")
    instance.SetState("inventoryButtonVisible", "false")
    let health = instance.SnapshotFrame() |> Array.find (fun node -> node.Id = "hud/i0/nhealth/nhealth-fill")
    Assert.Equal(345., health.Width)
    Assert.True(instance.ClickAt(1700., 956.).IsNone)

[<Fact>]
let ``GH-46 AC-3 submitted commands retain shared fixture visual observations`` () =
    let path = Path.Combine(__SOURCE_DIRECTORY__, "..", "fixtures", "phase2", "wrappers.json")
    let doc = JsonSerializer.Deserialize<Morph.Core.Document>(File.ReadAllText(path))
    use instance = Morph.Core.Backend.MemoryBackend().Create(doc)
    let sink = Morph.Core.Backend.MemoryRenderSink()
    instance.SubmitFrame(sink :> Morph.Core.Backend.IRenderSink)
    let commands = sink.Snapshot()
    Assert.Equal(5, commands.Length)
    let upper = commands[4]
    Assert.Equal("example/outer/inner/upper", upper.Id)
    Assert.Equal((13.25, 11., 24., 20.), (upper.X, upper.Y, upper.Width, upper.Height))
    Assert.Equal((3., 4., 30., 30.), (upper.ClipX, upper.ClipY, upper.ClipWidth, upper.ClipHeight))
    Assert.Equal("#0000ff80", upper.Background)

[<Fact>]
let ``GH-46 AC-1 render callback cannot reenter and failure restores instance`` () =
    let doc = document "reentrant" 100. 80. (panel 100. 80. [])
    use instance = Morph.Core.Backend.MemoryBackend().Create(doc)
    let sink =
        { new Morph.Core.Backend.IRenderSink with
            member _.Submit(_batch) = instance.SetState("score", "nested") }
    Assert.Throws<InvalidOperationException>(fun () -> instance.SubmitFrame(sink)) |> ignore
    instance.SetState("score", "after")
    Assert.Equal("after", instance.GetState("score"))

[<Fact>]
let ``GH-46 AC-3 inventory image binding updates and falls back`` () =
    let path = Path.Combine(__SOURCE_DIRECTORY__, "..", "fixtures", "inventory", "24-6.json")
    let doc = JsonSerializer.Deserialize<Morph.Core.Document>(File.ReadAllText(path))
    use instance = Morph.Core.Backend.MemoryBackend().Create(doc)
    let image () =
        instance.SnapshotFrame()
        |> Array.find (fun node -> node.Id = "inventory/i0/npopup/ngrid-viewport/nslots/nslot-0/nicon")
        |> fun node -> node.Image
    instance.SetState("slotIcon0", "../games/assets/items/sword.png")
    Assert.Equal("../games/assets/items/sword.png", image ())
    instance.SetState("slotIcon0", "")
    Assert.Null(image ())

[<Fact>]
let ``GH-46 AC-4 replays shared nested wrapper pointer and focus sequence`` () =
    let fixtureRoot = Path.Combine(__SOURCE_DIRECTORY__, "..", "fixtures")
    let doc = JsonSerializer.Deserialize<Morph.Core.Document>(File.ReadAllText(Path.Combine(fixtureRoot, "phase2", "wrappers.json")))
    use replay = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixtureRoot, "phase2", "replay.json")))
    use instance = Morph.Core.Backend.MemoryBackend().Create(doc)
    let sequence = replay.RootElement.GetProperty("sequences").EnumerateArray() |> Seq.find (fun item -> item.GetProperty("id").GetString() = "nested-wrappers")
    for step in sequence.GetProperty("steps").EnumerateArray() do
        match step.GetProperty("action").GetString() with
        | "click" ->
            let point = step.GetProperty("point")
            let expected = step.GetProperty("expect").GetProperty("events")
            let actual = instance.ClickAt(point[0].GetDouble(), point[1].GetDouble())
            Assert.Equal(expected.GetArrayLength(), if actual.IsSome then 1 else 0)
            if actual.IsSome then
                Assert.Equal(expected[0].GetProperty("id").GetString(), actual.Value.Id)
                Assert.Equal(expected[0].GetProperty("event").GetString(), actual.Value.Event)
        | "focus" -> Assert.Equal(step.GetProperty("expect").GetProperty("godot").GetString(), instance.FocusedId)
        | "state" ->
            for property in step.GetProperty("patch").EnumerateObject() do
                instance.SetState(property.Name, property.Value.ToString())
        | action -> failwithf "Unexpected replay action: %s" action

[<Fact>]
let ``GH-46 AC-1 AC-2 AC-4 replacement replay preserves state and clip boundaries`` () =
    let path = Path.Combine(__SOURCE_DIRECTORY__, "..", "fixtures", "uil-v1", "replacement.json")
    use fixture = JsonDocument.Parse(File.ReadAllText(path))
    let read (name: string) = JsonSerializer.Deserialize<Morph.Core.Document>(fixture.RootElement.GetProperty(name).GetRawText())
    let before, after, invalid = read "before", read "after", read "invalid"
    use instance = Morph.Core.Backend.MemoryBackend().Create(before)
    Assert.Equal("old.open", (instance.ClickAt(30., 60.) |> Option.get).Event)
    instance.SetState("open", "false")
    instance.SetState("gold", "11")
    Assert.True(instance.Replace(after))
    Assert.Equal("11", instance.GetState("gold"))
    Assert.True(instance.ClickAt(103., 60.).IsNone)
    Assert.False(instance.Replace(invalid))
    Assert.Equal("Replacement after", instance.Document.name)
    instance.SetState("open", "true")
    Assert.Equal("new.open", (instance.ClickAt(103., 60.) |> Option.get).Event)
    Assert.True(instance.ClickAt(104., 60.).IsNone)

[<Fact>]
let ``GH-46 AC-4 keyboard activation or unsupported input is explicit`` () =
    let button = button 40. 30. "Open" "open" |> position 5. 5.
    let doc = document "keyboard" 100. 80. (panel 100. 80. [button])
    use instance = Morph.Core.Backend.MemoryBackend().Create(doc)
    instance.ClickAt(10., 10.) |> ignore
    match instance.KeyDown("Enter") with
    | Morph.Core.Backend.Handled(Some item) -> Assert.Equal("open", item.Event)
    | other -> failwithf "Expected activation, got %A" other
    match instance.KeyDown("Tab") with
    | Morph.Core.Backend.Unsupported diagnostic ->
        Assert.Equal("unsupported-key", diagnostic.Code)
        Assert.Equal("error", diagnostic.Severity)
        Assert.Equal("key", diagnostic.Field)
        Assert.Equal("Unsupported key.", diagnostic.Cause)
    | other -> failwithf "Expected diagnostic, got %A" other

[<Fact>]
let ``GH-46 AC-3 submitted HUD text and image tint retain declarations`` () =
    let path = Path.Combine(__SOURCE_DIRECTORY__, "..", "fixtures", "uil-v1", "hud.json")
    let doc = JsonSerializer.Deserialize<Morph.Core.Document>(File.ReadAllText(path))
    use instance = Morph.Core.Backend.MemoryBackend().Create(doc)
    instance.SetState("hp", "75")
    let sink = Morph.Core.Backend.MemoryRenderSink()
    instance.SubmitFrame(sink :> Morph.Core.Backend.IRenderSink)
    let caption = sink.Snapshot() |> Array.find (fun node -> node.Id = "hud/i0/nhealth/nhp")
    Assert.Equal("label", caption.Kind)
    Assert.Equal("HP 75 / 100", caption.Text)
    let tinted = panel 20. 20. [] |> image "image.png" |> tint "#ffffff80"
    use tintedInstance = Morph.Core.Backend.MemoryBackend().Create(document "tint" 20. 20. tinted)
    let tintedSink = Morph.Core.Backend.MemoryRenderSink()
    tintedInstance.SubmitFrame(tintedSink :> Morph.Core.Backend.IRenderSink)
    let tintedCommands = tintedSink.Snapshot()
    Assert.Equal("#ffffff80", tintedCommands[0].ImageTint)

[<Fact>]
let ``GH-46 AC-1 malformed styles are rejected without replacing document`` () =
    let doc = document "valid" 100. 80. (panel 100. 80. [])
    use instance = Morph.Core.Backend.MemoryBackend().Create(doc)
    let styles = [ { doc.root.style with background = "red" }; { doc.root.style with textAlign = "justify" }; { doc.root.style with fontSize = Nullable(-1.) } ]
    for style in styles do
        let invalid = { doc with name = "invalid"; root = { doc.root with style = style } }
        Assert.False(instance.Replace(invalid))
        Assert.Equal("valid", instance.Document.name)

[<Fact>]
let ``GH-46 AC-3 render commands retain icon and text styling`` () =
    let caption = label 40. 20. "Caption" |> color "#ff000080" |> fontSize 14. |> textAlign "center" |> verticalAlign "middle"
    let doc = document "style" 100. 80. (panel 100. 80. [icon 10. 10. "gold"; caption])
    use instance = Morph.Core.Backend.MemoryBackend().Create(doc)
    let sink = Morph.Core.Backend.MemoryRenderSink()
    instance.SubmitFrame(sink :> Morph.Core.Backend.IRenderSink)
    let commands = sink.Snapshot()
    Assert.Equal("gold", commands[1].Icon)
    Assert.Equal("#ff000080", commands[2].Color)
    Assert.Equal(Nullable 14., commands[2].FontSize)
    Assert.Equal("center", commands[2].TextAlign)
    Assert.Equal("middle", commands[2].VerticalAlign)

[<Fact>]
let ``GH-46 AC-1 AC-3 successive frames replace sink observations`` () =
    let doc = document "frames" 100. 80. (panel 100. 80. [button 20. 10. "Open" "open" |> bindVisible "open"])
    use instance = Morph.Core.Backend.MemoryBackend().Create(doc)
    let sink = Morph.Core.Backend.MemoryRenderSink()
    let renderer = sink :> Morph.Core.Backend.IRenderSink
    instance.SetState("open", "true")
    instance.SubmitFrame(renderer)
    let first = sink.Snapshot()
    Assert.True(first[1].Visible)
    instance.SetState("open", "false")
    instance.SubmitFrame(renderer)
    let latest = sink.Snapshot()
    Assert.Equal(2, latest.Length)
    Assert.False(latest[1].Visible)

[<Fact>]
let ``GH-46 AC-3 shared phase two fixtures match recorded absolute geometry and images`` () =
    let root = Path.Combine(__SOURCE_DIRECTORY__, "..", "fixtures")
    use cases = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "phase2", "cases.json")))
    for fixture in cases.RootElement.GetProperty("cases").EnumerateArray() do
        let mutable nodes = Unchecked.defaultof<JsonElement>
        if fixture.TryGetProperty("nodes", &nodes) then
            let path = Path.Combine(root, fixture.GetProperty("source").GetString())
            let doc = JsonSerializer.Deserialize<Morph.Core.Document>(File.ReadAllText(path))
            use instance = Morph.Core.Backend.MemoryBackend().Create(doc)
            let sink = Morph.Core.Backend.MemoryRenderSink()
            instance.SubmitFrame(sink :> Morph.Core.Backend.IRenderSink)
            let commands = sink.Snapshot()
            let mutable semantic = Array.empty<Morph.Core.Backend.BackendRenderCommand>
            let semanticSink = { new Morph.Core.Backend.IBackendRenderSink with member _.Submit(batch) = semantic <- batch.ToArray() }
            instance.SubmitFrame(semanticSink)
            Assert.Equal<string>(commands |> Array.map (fun item -> item.Id), semantic |> Array.map (fun item -> item.NodeId))
            for expected in nodes.EnumerateArray() do
                let id = expected.GetProperty("id").GetString()
                let actual = commands |> Array.find (fun command -> command.Id = id)
                let semanticCommand = semantic |> Array.find (fun command -> command.NodeId = id)
                let bounds = expected.GetProperty("absolute")
                Assert.Equal((bounds[0].GetDouble(), bounds[1].GetDouble(), bounds[2].GetDouble(), bounds[3].GetDouble()), (semanticCommand.Bounds.X, semanticCommand.Bounds.Y, semanticCommand.Bounds.Width, semanticCommand.Bounds.Height))
                Assert.Equal((bounds[0].GetDouble(), bounds[1].GetDouble(), bounds[2].GetDouble(), bounds[3].GetDouble()), (actual.X, actual.Y, actual.Width, actual.Height))
                let mutable style = Unchecked.defaultof<JsonElement>
                if expected.TryGetProperty("style", &style) then
                    let mutable image = Unchecked.defaultof<JsonElement>
                    if style.TryGetProperty("image", &image) then
                        Assert.Equal(image.GetString(), actual.Image)
                        Assert.Equal(image.GetString(), semanticCommand.Image.Source)
                    let mutable background = Unchecked.defaultof<JsonElement>
                    if style.TryGetProperty("background", &background) then
                        Assert.Equal(background.GetString(), actual.Background)
                        Assert.Equal(background.GetString(), semanticCommand.Background)
                    let mutable slice = Unchecked.defaultof<JsonElement>
                    if style.TryGetProperty("imageSlice", &slice) then
                        let values = slice.EnumerateArray() |> Seq.map (fun value -> value.GetDouble()) |> Seq.toArray
                        Assert.True((values = actual.ImageSlice))

[<Fact>]
let ``GH-46 AC-2 node handles are indexed and scoped to instance generation`` () =
    let doc = document "node-index" 100. 80. (panel 100. 80. [label 10. 10. "text" |> named "caption"])
    use first = Morph.Core.Backend.MemoryBackend().Create(doc)
    use second = Morph.Core.Backend.MemoryBackend().Create(doc)
    let nodeId = doc.root.children.Head.id
    let key = first.ResolveNode(nodeId)
    Assert.Equal(nodeId, first.GetNode(key).Id)
    Assert.Throws<ArgumentException>(fun () -> second.GetNode(key) |> ignore) |> ignore
    Assert.Throws<ArgumentException>(fun () -> first.ResolveNode("unknown") |> ignore) |> ignore
    Assert.False(first.Replace({ doc with version = 999 }))
    Assert.Equal(nodeId, first.GetNode(key).Id)
    Assert.True(first.Replace(doc))
    Assert.Throws<ArgumentException>(fun () -> first.GetNode(key) |> ignore) |> ignore
    Assert.Equal(nodeId, first.GetNode(first.ResolveNode(nodeId)).Id)

[<Fact>]
let ``GH-46 AC-4 shared inventory and HUD click replays match event order`` () =
    let root = Path.Combine(__SOURCE_DIRECTORY__, "..", "fixtures")
    use cases = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "phase2", "cases.json")))
    use replay = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "phase2", "replay.json")))
    let wanted = Set.ofList ["inventory-24-first-display"; "inventory-100-first-display"; "hud-updates"]
    for sequence in replay.RootElement.GetProperty("sequences").EnumerateArray() do
        if wanted.Contains(sequence.GetProperty("id").GetString()) then
            let caseId = sequence.GetProperty("initial").GetString()
            let fixture = cases.RootElement.GetProperty("cases").EnumerateArray() |> Seq.find (fun item -> item.GetProperty("id").GetString() = caseId)
            let path = Path.Combine(root, fixture.GetProperty("source").GetString())
            let doc = JsonSerializer.Deserialize<Morph.Core.Document>(File.ReadAllText(path))
            use instance = Morph.Core.Backend.MemoryBackend().Create(doc)
            for step in sequence.GetProperty("steps").EnumerateArray() do
                match step.GetProperty("action").GetString() with
                | "state" ->
                    for property in step.GetProperty("patch").EnumerateObject() do instance.SetState(property.Name, property.Value.ToString())
                | "click" ->
                    let point = step.GetProperty("point")
                    let expected = step.GetProperty("expect").GetProperty("events")
                    let actual = instance.ClickAt(point[0].GetDouble(), point[1].GetDouble())
                    Assert.Equal(expected.GetArrayLength(), if actual.IsSome then 1 else 0)
                    if actual.IsSome then
                        Assert.Equal(expected[0].GetProperty("id").GetString(), actual.Value.Id)
                        Assert.Equal(expected[0].GetProperty("event").GetString(), actual.Value.Event)
                | action -> failwithf "Unexpected replay action: %s" action

[<Fact>]
let ``GH-46 AC-1 nonempty whitespace UIL IDs remain valid`` () =
    let doc = document "ids" 100. 80. (panel 100. 80. [])
    let valid = { doc with root = { doc.root with id = " " } }
    use instance = Morph.Core.Backend.MemoryBackend().Create(valid)
    Assert.Equal(" ", instance.GetNode(instance.ResolveNode(" ")).Id)

[<Fact>]
let ``GH-46 AC-1 null document name is rejected on create and replacement`` () =
    let valid = document "before" 100. 80. (panel 100. 80. [])
    let invalid = { valid with name = null }
    let backend = Morph.Core.Backend.MemoryBackend()
    Assert.Throws<ArgumentException>(fun () -> backend.Create(invalid) |> ignore) |> ignore
    use instance = backend.Create(valid)
    instance.SetState("score", "42")
    Assert.False(instance.Replace(invalid))
    Assert.Equal("before", instance.Document.name)
    Assert.Equal("42", instance.GetState("score"))
