module InventoryComponents

open Morph.Core
open Morph.Core.UI
open Morph.Core.Builders
open InventoryTheme

// 버튼 이름에 대응하는 이벤트 키다. 등급별 정리는 rarity로 전달한다.
let sortKey text =
    match text with
    | "이름순" -> "name"
    | "수량순" -> "quantity"
    | "등급별 정리" -> "rarity"
    | _ -> text

let sortBar sortOptions contentWidth =
    let buttons =
        sortOptions
        |> List.mapi (fun index text ->
            button sortButtonWidth sortButtonHeight text ("sort:" + sortKey text)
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

