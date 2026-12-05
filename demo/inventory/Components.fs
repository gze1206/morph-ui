module InventoryComponents

open Morph.Core
open Morph.Core.UI
open Morph.Core.Builders
open InventoryTheme

type SortKey = Name | Quantity | Rarity

let sortKeyValue key =
    match key with
    | SortKey.Name -> "name"
    | SortKey.Quantity -> "quantity"
    | SortKey.Rarity -> "rarity"

let sortBar sortOptions contentWidth =
    let buttons =
        sortOptions
        |> List.mapi (fun index (text, key) ->
            button sortButtonWidth sortButtonHeight text ("sort:" + sortKeyValue key)
            |> named ("sort-" + string index)
            |> background sortBackground
            |> color textColor)

    Morph.Core.UI.panel 0. 0. (wrap contentWidth spacing spacing buttons) |> sizing Hug Hug |> named "sort-options"

let itemSlot slotSize iconSize iconInset i =
    let outerSize = slotSize + 2. * frameOutset
    let neutral = Morph.Core.UI.panel outerSize outerSize [] |> named "empty-frame" |> background emptyFrameColor |> position (-frameOutset) (-frameOutset)
    let tile = Morph.Core.UI.panel slotSize slotSize [] |> named "tile" |> background slotColor
    let icon = Morph.Core.UI.panel iconSize iconSize [] |> named "icon" |> bindImage ("slotIcon" + string i) |> position iconInset iconInset
    let frame = Morph.Core.UI.panel outerSize outerSize [] |> named "frame" |> slice (16., 16., 16., 16.) |> bindImage ("slotFrame" + string i) |> position (-frameOutset) (-frameOutset)
    { button slotSize slotSize "" ("inventory.select." + string i) with children = [neutral; tile; icon; frame] }
    |> named ("slot-" + string i) |> background transparentColor

let itemGrid slotSize columns count =
    let iconSize = if slotSize >= 80. then 64. elif slotSize >= 40. then 32. else 16.
    let iconInset = (slotSize - iconSize) / 2.
    let slots = [ for i in 0 .. count - 1 -> itemSlot slotSize iconSize iconInset i ]
    let slotGrid = grid columns slotSize slotSize spacing spacing slots
    let contentWidth = max minimumContentWidth slotGrid.layout.width
    let centeredGrid =
        Morph.Core.UI.panel contentWidth slotGrid.layout.height [
            slotGrid |> named "slots" |> position ((contentWidth - slotGrid.layout.width) / 2.) 0.
        ] |> named "grid-container"
    contentWidth, centeredGrid

let viewportGrid slotSize columns count =
    let iconSize = if slotSize >= 80. then 64. elif slotSize >= 40. then 32. else 16.
    let iconInset = (slotSize - iconSize) / 2.
    let slots = [ for i in 0 .. count - 1 -> itemSlot slotSize iconSize iconInset i ]
    grid columns slotSize slotSize spacing spacing slots |> named "slots"

let viewportDetail innerWidth =
    rowPanel spacing [
        label (max 0. (min detailWidth (innerWidth - useWidth - spacing))) detailHeight "아이템을 선택한다" |> named "detail" |> bindText "{detail}"
        Morph.Core.UI.panel 0. 0. [] |> sizing (Fill 1.) (Fixed 1.)
        button useWidth detailHeight "사용" "inventory.use" |> named "use"
    ] |> sizing (Fill 1.) Hug |> named "details"

let detailPanel contentWidth =
    Morph.Core.UI.panel contentWidth detailHeight [
        label detailWidth detailHeight "아이템을 선택한다" |> named "detail" |> bindText "{detail}"
        button useWidth detailHeight "사용" "inventory.use" |> named "use" |> position (contentWidth - useWidth) 0.
    ] |> named "details"


type Viewport = { Width: float; Height: float; InnerWidth: float; TitleWidth: float; DetailWidth: float; Grid: Morph.Core.Node }

let viewport slotSize columns count width height buttonCount =
    if slotSize < 24. then invalidArg "slotSize" "24 이상이어야 한다"
    let innerWidth = max slotSize (width - 32. - 2. * framePadding)
    let actualColumns = max 1 (min columns (int ((innerWidth - 2. * frameOutset + spacing) / (slotSize + spacing))))
    let buttonsPerRow = max 1 (int ((innerWidth + spacing) / (sortButtonWidth + spacing)))
    let buttonRows = (buttonCount + buttonsPerRow - 1) / buttonsPerRow
    let buttonsHeight = float buttonRows * sortButtonHeight + float (max 0 (buttonRows - 1)) * spacing
    let gridHeight = max 0. (height - 32. - frameTop - frameBottom - 32. - buttonsHeight - 25. - 30. - 4. * 18.)
    let grid = columnPanel 0. [viewportGrid slotSize actualColumns count] |> inset frameOutset |> maxHeight gridHeight |> clip |> named "grid-viewport"
    { Width = width; Height = height; InnerWidth = innerWidth; TitleWidth = min 250. innerWidth; DetailWidth = max 0. (min 200. (innerWidth - 90. - spacing)); Grid = grid }

let framedPopup context children =
    columnPanel 18. children |> inset framePadding |> align CrossCenter |> image frameImage |> slice (frameSide, frameTop, frameSide, frameBottom) |> minWidth (min (context.Width - 32.) (minimumContentWidth + 2. * framePadding)) |> maxWidth (context.Width - 32.) |> maxHeight (context.Height - 32.) |> named "popup"

let viewportDocument context popup =
    let root = columnPanel 0. [popup] |> sizing (Fixed context.Width) (Fixed context.Height) |> justify Center |> align CrossCenter
    document "inventory" context.Width context.Height root
