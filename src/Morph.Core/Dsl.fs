namespace Morph.Core

module UI =
    let private zeroEdges = { top = 0.; right = 0.; bottom = 0.; left = 0. }
    let private emptyStyle = { clip = false; background = null; color = null; fontSize = System.Nullable(); image = null; imageSlice = null; imageTint = null; textAlign = null; verticalAlign = null }
    let private make kind width height children =
        { spec = { width = Fixed width; height = Fixed height; padding = 0.; paddingEdges = None; margin = zeroEdges; justify = Start; align = CrossStart; minWidth = 0.; maxWidth = System.Double.PositiveInfinity; minHeight = 0.; maxHeight = System.Double.PositiveInfinity; flow = Absolute }
          id = ""
          kind = kind
          layout = { x = 0.; y = 0.; width = width; height = height }
          style = emptyStyle
          text = null
          icon = null
          events = Unchecked.defaultof<_>
          grid = Unchecked.defaultof<_>
          bind = Unchecked.defaultof<_>
          children = children }

    let panel w h children = make "panel" w h children
    let label w h text = { make "label" w h [] with text = text }
    let button w h text event = { make "button" w h [] with text = text; events = { click = event } }
    let icon w h name = { make "icon" w h [] with icon = name }
    let named name node =
        if System.String.IsNullOrWhiteSpace name then invalidArg "name" "name must not be empty"
        { node with id = name }
    let background value node = { node with style = { node.style with background = value } }
    let color value node = { node with style = { node.style with color = value } }
    let fontSize value node = { node with style = { node.style with fontSize = System.Nullable value } }
    let textAlign value node =
        if not (List.contains value ["left"; "center"; "right"]) then invalidArg "value" "Invalid text alignment"
        { node with style = { node.style with textAlign = value } }
    let verticalAlign value node =
        if not (List.contains value ["top"; "middle"; "bottom"]) then invalidArg "value" "Invalid vertical alignment"
        { node with style = { node.style with verticalAlign = value } }
    let image value node = { node with style = { node.style with image = value } }
    let slice (left, top, right, bottom) node =
        if [left; top; right; bottom] |> List.exists (fun x -> x < 0. || not (System.Double.IsFinite x)) then
            invalidArg "slice" "slice boundaries must be finite and nonnegative"
        { node with style = { node.style with imageSlice = [| left; top; right; bottom |] } }
    let useImage (asset: Assets.ImageAsset) node =
        let node = image asset.Path node
        match asset.Slice with
        | Some (0, 0, 0, 0) -> { node with style = { node.style with imageSlice = null } }
        | Some (l, t, r, b) -> slice (float l, float t, float r, float b) node
        | None -> { node with style = { node.style with imageSlice = null } }
    let aspectFit (maxWidth, maxHeight, asset: Assets.ImageAsset) =
        if asset.Width <= 0 || asset.Height <= 0 then invalidArg "asset" "image dimensions must be positive"
        if maxWidth < 0. || maxHeight < 0. || not (System.Double.IsFinite maxWidth && System.Double.IsFinite maxHeight) then invalidArg "maxWidth" "bounds must be finite and nonnegative"
        let scale = min (maxWidth / float asset.Width) (maxHeight / float asset.Height)
        float asset.Width * scale, float asset.Height * scale
    let tint value node = { node with style = { node.style with imageTint = value } }
    let private binding node =
        if isNull (box node.bind) then { text = null; width = null; visible = null; image = null }
        else node.bind
    let bindText value node = { node with bind = { binding node with text = value } }
    let bindImage value node = { node with bind = { binding node with image = value } }
    let bindWidth value node = { node with bind = { binding node with width = value } }
    let bindVisible value node = { node with bind = { binding node with visible = value } }
    let size width height node = { node with layout = { node.layout with width = width; height = height }; spec = { node.spec with width = Fixed width; height = Fixed height } }
    let sizing width height node = { node with spec = { node.spec with width = width; height = height } }
    let inset amount node = { node with spec = { node.spec with padding = amount; paddingEdges = None } }
    let padding4 (top, right, bottom, left) node = { node with spec = { node.spec with paddingEdges = Some { top = top; right = right; bottom = bottom; left = left } } }
    let margin (top, right, bottom, left) node = { node with spec = { node.spec with margin = { top = top; right = right; bottom = bottom; left = left } } }
    let minWidth value node = { node with spec = { node.spec with minWidth = value } }
    let maxWidth value node = { node with spec = { node.spec with maxWidth = value } }
    let minHeight value node = { node with spec = { node.spec with minHeight = value } }
    let maxHeight value node = { node with spec = { node.spec with maxHeight = value } }
    let clip node = { node with style = { node.style with clip = true } }
    let justify value node = { node with spec = { node.spec with justify = value } }
    let align value node = { node with spec = { node.spec with align = value } }
    let gap value node =
        let flow = match node.spec.flow with Row _ -> Row value | Column _ -> Column value | Absolute -> Absolute
        { node with spec = { node.spec with flow = flow } }
    let rowPanel gap children = { panel 0. 0. children with spec = { width = Hug; height = Hug; padding = 0.; paddingEdges = None; margin = zeroEdges; justify = Start; align = CrossStart; minWidth = 0.; maxWidth = System.Double.PositiveInfinity; minHeight = 0.; maxHeight = System.Double.PositiveInfinity; flow = Row gap } }
    let columnPanel gap children = { panel 0. 0. children with spec = { width = Hug; height = Hug; padding = 0.; paddingEdges = None; margin = zeroEdges; justify = Start; align = CrossStart; minWidth = 0.; maxWidth = System.Double.PositiveInfinity; minHeight = 0.; maxHeight = System.Double.PositiveInfinity; flow = Column gap } }
    let position = LayoutCombinators.position
    let row = LayoutCombinators.row
    let column = LayoutCombinators.column
    let padding = LayoutCombinators.padding
    let wrap = LayoutCombinators.wrap

    let grid columns cellWidth cellHeight gapX gapY children =
        if columns <= 0 then invalidArg "columns" "columns must be positive"
        let rows = (List.length children + columns - 1) / columns
        let placed =
            children |> List.mapi (fun i n ->
                position (float (i % columns) * (cellWidth + gapX)) (float (i / columns) * (cellHeight + gapY)) n)
        { make "grid" (float columns * cellWidth + float (columns - 1) * gapX) (float rows * cellHeight + float (max 0 (rows - 1)) * gapY) placed with
            grid = { columns = columns; cellWidth = cellWidth; cellHeight = cellHeight; gapX = gapX; gapY = gapY } }

    let document name width height root =
        if root.kind <> "panel" then invalidArg "root" "root must be a panel"
        let seen = System.Collections.Generic.HashSet<string>()
        let rec assign parent index node =
            let part = if node.id = "" then "i" + string index else "n" + System.Uri.EscapeDataString node.id
            let path = parent + "/" + part
            if not (seen.Add path) then invalidArg "root" ("duplicate node name: " + path)
            { node with id = path; children = node.children |> List.mapi (assign path) }
        { version = 1; name = name; viewport = { width = width; height = height }
          root = assign (System.Uri.EscapeDataString name) 0 (LayoutCombinators.resolve width height root) }

    let json document = Json.serialize document

module Builders =
    type PanelBuilder() =
        member _.Yield(()) = UI.panel 0. 0. []
        member _.Zero() = UI.panel 0. 0. []
        [<CustomOperation("padding4")>]
        member _.Padding4(node, value) = UI.padding4 value node
        [<CustomOperation("margin")>]
        member _.Margin(node, value) = UI.margin value node
        [<CustomOperation("inset")>]
        member _.Inset(node, value) = UI.inset value node
        [<CustomOperation("sizing")>]
        member _.Sizing(node, width, height) = UI.sizing width height node
        [<CustomOperation("gap")>]
        member _.Gap(node, value) = UI.gap value node
        [<CustomOperation("justify")>]
        member _.Justify(node, value) = UI.justify value node
        [<CustomOperation("align")>]
        member _.Align(node, value) = UI.align value node
        [<CustomOperation("minWidth")>]
        member _.MinWidth(node, value) = UI.minWidth value node
        [<CustomOperation("maxWidth")>]
        member _.MaxWidth(node, value) = UI.maxWidth value node
        [<CustomOperation("minHeight")>]
        member _.MinHeight(node, value) = UI.minHeight value node
        [<CustomOperation("maxHeight")>]
        member _.MaxHeight(node, value) = UI.maxHeight value node
        [<CustomOperation("clip")>]
        member _.Clip(node) = UI.clip node
        [<CustomOperation("size")>]
        member _.Size(node, width, height) = UI.size width height node
        [<CustomOperation("child")>]
        member _.Child(node, child) = { node with children = node.children @ [child] }
        [<CustomOperation("children")>]
        member _.Children(node, children) = { node with children = node.children @ children }
        [<CustomOperation("background")>]
        member _.Background(node, value) = UI.background value node
        [<CustomOperation("image")>]
        member _.Image(node, value) = UI.image value node
        [<CustomOperation("slice")>]
        member _.Slice(node, value) = UI.slice value node
        [<CustomOperation("tint")>]
        member _.Tint(node, value) = UI.tint value node
        [<CustomOperation("textAlign")>]
        member _.TextAlign(node, value) = UI.textAlign value node
        [<CustomOperation("verticalAlign")>]
        member _.VerticalAlign(node, value) = UI.verticalAlign value node
        [<CustomOperation("bindText")>]
        member _.BindText(node, value) = UI.bindText value node
        [<CustomOperation("bindImage")>]
        member _.BindImage(node, value) = UI.bindImage value node
        [<CustomOperation("bindWidth")>]
        member _.BindWidth(node, value) = UI.bindWidth value node
        [<CustomOperation("bindVisible")>]
        member _.BindVisible(node, value) = UI.bindVisible value node
    type UiBuilder() =
        member _.Yield(node: Node) = node
        member _.Yield(()) = UI.panel 0. 0. []
        member _.Zero() = UI.panel 0. 0. []
        [<CustomOperation("padding4")>]
        member _.Padding4(node, value) = UI.padding4 value node
        [<CustomOperation("margin")>]
        member _.Margin(node, value) = UI.margin value node
        [<CustomOperation("inset")>]
        member _.Inset(node, value) = UI.inset value node
        [<CustomOperation("sizing")>]
        member _.Sizing(node, width, height) = UI.sizing width height node
        [<CustomOperation("gap")>]
        member _.Gap(node, value) = UI.gap value node
        [<CustomOperation("justify")>]
        member _.Justify(node, value) = UI.justify value node
        [<CustomOperation("align")>]
        member _.Align(node, value) = UI.align value node
        [<CustomOperation("minWidth")>]
        member _.MinWidth(node, value) = UI.minWidth value node
        [<CustomOperation("maxWidth")>]
        member _.MaxWidth(node, value) = UI.maxWidth value node
        [<CustomOperation("minHeight")>]
        member _.MinHeight(node, value) = UI.minHeight value node
        [<CustomOperation("maxHeight")>]
        member _.MaxHeight(node, value) = UI.maxHeight value node
        [<CustomOperation("clip")>]
        member _.Clip(node) = UI.clip node
    let panel = PanelBuilder()
    let ui = UiBuilder()
