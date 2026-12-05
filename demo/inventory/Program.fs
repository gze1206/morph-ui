module Inventory

open System
open System.IO
open Morph.Core
open Morph.Core.UI
open Morph.Core.Builders

// 한 줄에 표시할 아이템 칸 수를 바꾼다.
let columns = 10
let slotSize = 44.
let frameOutset = 3.
let spacing = frameOutset * 2.
let frameSide = 43.
let frameTop = 60.
let frameBottom = 55.
let framePadding = frameSide + 5.
// 정렬 버튼의 이름과 순서를 바꾼다. "등급별 정리"를 추가할 수 있다.
let sortOptions = ["이름순"; "수량순"]
// 버튼 이름에 대응하는 이벤트 키다. 등급별 정리는 rarity로 전달한다.
let sortKey text =
    match text with
    | "이름순" -> "name"
    | "수량순" -> "quantity"
    | "등급별 정리" -> "rarity"
    | _ -> text

let minimumContentWidth = 342.
let sortButtonWidth, sortButtonHeight = 110., 32.
let detailWidth, detailHeight, useWidth = 240., 30., 90.
let titleWidth, titleHeight, titleFontSize = 250., 32., 24.
let rowSpacing = 8.
let frameInset = 5.
let slotColor = "#202934"
let grades = [| "일반", "#CDD4DF"; "희귀", "#4AAEFF"; "영웅", "#C57CFF" |]
let itemNames = [| "철검"; "체력 물약"; "방패"; "마법 반지" |]

let sortBar contentWidth =
    let buttons =
        sortOptions
        |> List.mapi (fun index text ->
            button sortButtonWidth sortButtonHeight text ("sort:" + sortKey text)
            |> named ("sort-" + string index)
            |> background "#42516A"
            |> color "#FFFFFF")

    Morph.Core.UI.panel 0. 0. (wrap contentWidth spacing spacing buttons) |> sizing Hug Hug |> named "sort-options"

let itemSlot slotSize iconSize iconInset i =
    let outerSize = slotSize + 2. * frameOutset
    let neutral = Morph.Core.UI.panel outerSize outerSize [] |> named "empty-frame" |> background "#465463" |> position (-frameOutset) (-frameOutset)
    let tile = Morph.Core.UI.panel slotSize slotSize [] |> named "tile" |> background slotColor
    let icon = Morph.Core.UI.panel iconSize iconSize [] |> named "icon" |> bindImage ("slotIcon" + string i) |> position iconInset iconInset
    let frame = Morph.Core.UI.panel outerSize outerSize [] |> named "frame" |> slice (16., 16., 16., 16.) |> bindImage ("slotFrame" + string i) |> position (-frameOutset) (-frameOutset)
    { button slotSize slotSize "" ("inventory.select." + string i) with children = [neutral; tile; icon; frame] }
    |> named ("slot-" + string i) |> background "#00000000"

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

let detailPanel contentWidth =
    Morph.Core.UI.panel contentWidth detailHeight [
        label detailWidth detailHeight "아이템을 선택한다" |> named "detail" |> bindText "{detail}"
        button useWidth detailHeight "사용" "inventory.use" |> named "use" |> position (contentWidth - useWidth) 0.
    ] |> named "details"

let inventoryWithSize slotSize columns count =
    if slotSize < 24. then invalidArg "slotSize" "24 이상이어야 한다"
    let contentWidth, centeredGrid = itemGrid slotSize columns count
    let root =
        columnPanel rowSpacing [
            Morph.Core.UI.panel 1. (frameTop - framePadding + frameInset) [] |> named "frame-header-space"
            label titleWidth titleHeight "인벤토리" |> named "title" |> color "#FFE5A0" |> fontSize titleFontSize
            sortBar contentWidth
            label 250. 25. "" |> named "sort-direction" |> bindText "{sortLabel}"
            detailPanel contentWidth
            centeredGrid
            Morph.Core.UI.panel 1. (max 0. (frameBottom - framePadding + frameInset)) [] |> named "frame-footer-space"
        ] |> inset framePadding |> image "../games/assets/ui/panel-frame-small.png" |> slice (frameSide, frameTop, frameSide, frameBottom)
    let measured = document "inventory" 10000. 10000. root
    { measured with viewport = { width = measured.root.layout.width; height = measured.root.layout.height } }

let inventory columns count = inventoryWithSize slotSize columns count

[<EntryPoint>]
let main args =
    if args.Length < 2 || args.Length > 4 then
        eprintfn "사용법: inventory <슬롯수> <출력경로> [열수] [최대높이(예약)]"
        1
    else
        try
            let count = Int32.Parse args[0]
            if count < 0 then invalidArg "슬롯수" "0 이상이어야 한다"
            let columns = if args.Length >= 3 then Int32.Parse args[2] else columns
            if columns < 1 then invalidArg "열수" "1 이상이어야 한다"
            let _maxHeight = if args.Length = 4 then Some (Double.Parse args[3]) else None
            let output = json (inventory columns count)
            let path = Path.GetFullPath args[1]
            Directory.CreateDirectory(Path.GetDirectoryName path) |> ignore
            let temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp"
            try
                File.WriteAllText(temp, output)
                File.Move(temp, path, true)
            finally
                if File.Exists temp then File.Delete temp
            0
        with e ->
            eprintfn "%s" e.Message
            1
