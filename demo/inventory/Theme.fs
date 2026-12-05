module InventoryTheme

let slotSize = 44.
let frameOutset = 3.
let spacing = frameOutset * 2.
let frameSide = 43.
let frameTop = 60.
let frameBottom = 55.
let framePadding = frameSide + 5.
let minimumContentWidth = 342.
let sortButtonWidth, sortButtonHeight = 110., 32.
let detailWidth, detailHeight, useWidth = 240., 30., 90.
let titleWidth, titleHeight, titleFontSize = 250., 32., 24.
let rowSpacing = 8.
let frameInset = 5.
let slotColor = "#202934"
let grades = [| "일반", "#CDD4DF"; "희귀", "#4AAEFF"; "영웅", "#C57CFF" |]
let itemNames = [| "철검"; "체력 물약"; "방패"; "마법 반지" |]

let sortBackground = "#42516A"
let textColor = "#FFFFFF"
let titleColor = "#FFE5A0"
let emptyFrameColor = "#465463"
let transparentColor = "#00000000"
let frameImage = "../games/assets/ui/panel-frame-small.png"
