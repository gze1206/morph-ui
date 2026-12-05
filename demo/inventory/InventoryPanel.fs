module Inventory

open Morph.Core
open Morph.Core.UI
open Morph.Core.Builders
open InventoryComponents
open InventoryTheme

// 한 줄에 표시할 아이템 칸 수를 바꾼다.
let columns = 10
// 정렬 버튼의 이름과 순서를 바꾼다. "등급순"를 추가할 수 있다.
let sortOptions = ["이름순", SortKey.Name; "수량순", SortKey.Quantity]

let inventoryViewportWithButtons slotSize columns count viewportWidth viewportHeight (options: (string * SortKey) list) =
    if slotSize < 24. then invalidArg "slotSize" "24 이상이어야 한다"
    let innerWidth = max slotSize (viewportWidth - 32. - 2. * framePadding)
    let actualColumns = max 1 (min columns (int ((innerWidth - 2. * frameOutset + spacing) / (slotSize + spacing))))
    let slotGrid = viewportGrid slotSize actualColumns count
    let buttonsPerRow = max 1 (int ((innerWidth + spacing) / (sortButtonWidth + spacing)))
    let buttonRows = (options.Length + buttonsPerRow - 1) / buttonsPerRow
    let buttonsHeight = float buttonRows * sortButtonHeight + float (max 0 (buttonRows - 1)) * spacing
    let gridHeight = max 0. (viewportHeight - 32. - frameTop - frameBottom - 32. - buttonsHeight - 25. - 30. - 4. * 18.)
    let gridViewport = columnPanel 0. [slotGrid] |> inset frameOutset |> maxHeight gridHeight |> clip |> named "grid-viewport"
    let popup =
        columnPanel 18. [
            label (min 250. innerWidth) 32. "인벤토리" |> named "title" |> color titleColor |> fontSize 24.
            sortBar options innerWidth
            label (min 250. innerWidth) 25. "" |> named "sort-direction" |> bindText "{sortLabel}"
            viewportDetail innerWidth
            gridViewport
        ] |> inset framePadding |> align CrossCenter |> image frameImage |> slice (frameSide, frameTop, frameSide, frameBottom) |> minWidth (min (viewportWidth - 32.) (minimumContentWidth + 2. * framePadding)) |> maxWidth (viewportWidth - 32.) |> maxHeight (viewportHeight - 32.) |> named "popup"
    let root = columnPanel 0. [popup] |> sizing (Fixed viewportWidth) (Fixed viewportHeight) |> justify Center |> align CrossCenter
    document "inventory" viewportWidth viewportHeight root

let inventoryViewport slotSize columns count viewportWidth viewportHeight = inventoryViewportWithButtons slotSize columns count viewportWidth viewportHeight sortOptions
let inventoryWithSize slotSize columns count = inventoryViewport slotSize columns count 1920. 1080.

let inventory columns count = inventoryViewport slotSize columns count 1280. 720.

