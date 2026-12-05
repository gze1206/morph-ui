module InventoryPanel

open Morph.Core.UI
open InventoryComponents
open InventoryTheme

// 한 줄에 표시할 아이템 칸 수를 바꾼다.
let columns = 10
// 정렬 버튼의 이름과 순서를 바꾼다. "등급순"을 추가할 수 있다.
let sortOptions = ["이름순", SortKey.Name; "수량순", SortKey.Quantity]

let panel context options =
    framedPopup context [
        label context.TitleWidth 32. "인벤토리" |> named "title" |> color titleColor |> fontSize 24. |> textAlign "center"
        sortBar options context.InnerWidth
        label context.TitleWidth 25. "" |> named "sort-direction" |> bindText "{sortLabel}" |> textAlign "center"
        rowPanel spacing [
            label context.DetailWidth 30. "아이템을 선택한다" |> named "detail" |> bindText "{detail}"
            button 90. 30. "사용" "inventory.use" |> named "use" |> background sortBackground |> textAlign "center"
        ] |> named "details"
        context.Grid
    ]
