module Inventory

open Morph.Core
open Morph.Core.UI
open Morph.Core.Builders
open InventoryComponents
open InventoryTheme

// 한 줄에 표시할 아이템 칸 수를 바꾼다.
let columns = 10
// 정렬 버튼의 이름과 순서를 바꾼다. "등급별 정리"를 추가할 수 있다.
let sortOptions = ["이름순"; "수량순"]

let inventoryWithSize slotSize columns count =
    if slotSize < 24. then invalidArg "slotSize" "24 이상이어야 한다"
    let contentWidth, centeredGrid = itemGrid slotSize columns count
    let root =
        columnPanel rowSpacing [
            Morph.Core.UI.panel 1. (frameTop - framePadding + frameInset) [] |> named "frame-header-space"
            label titleWidth titleHeight "인벤토리" |> named "title" |> color titleColor |> fontSize titleFontSize
            sortBar sortOptions contentWidth
            label 250. 25. "" |> named "sort-direction" |> bindText "{sortLabel}"
            detailPanel contentWidth
            centeredGrid
            Morph.Core.UI.panel 1. (max 0. (frameBottom - framePadding + frameInset)) [] |> named "frame-footer-space"
        ] |> inset framePadding |> image frameImage |> slice (frameSide, frameTop, frameSide, frameBottom)
    let measured = document "inventory" 10000. 10000. root
    { measured with viewport = { width = measured.root.layout.width; height = measured.root.layout.height } }

let inventory columns count = inventoryWithSize slotSize columns count

