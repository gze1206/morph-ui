// 생성 파일, 편집 금지. 재생성: node tools/assets/generate.cjs
module GameAssets

open Morph.Core.Assets

module Ui =
    let button: ImageAsset = { Path = "ui/button.png"; Width = 474; Height = 180; Slice = Some (75, 65, 75, 65) }
    let corner: ImageAsset = { Path = "ui/corner.png"; Width = 374; Height = 324; Slice = None }
    let gold: ImageAsset = { Path = "ui/gold.png"; Width = 250; Height = 220; Slice = Some (0, 0, 0, 0) }
    let healthBar: ImageAsset = { Path = "ui/health-bar.png"; Width = 474; Height = 200; Slice = Some (70, 75, 70, 75) }
    let healthFill: ImageAsset = { Path = "ui/health-fill.png"; Width = 128; Height = 20; Slice = Some (10, 9, 10, 9) }
    let heroPortrait: ImageAsset = { Path = "ui/hero-portrait.png"; Width = 180; Height = 170; Slice = None }
    let inventory: ImageAsset = { Path = "ui/inventory.png"; Width = 510; Height = 750; Slice = Some (85, 120, 85, 110) }
    let panelFrameSmall: ImageAsset = { Path = "ui/panel-frame-small.png"; Width = 255; Height = 375; Slice = Some (43, 60, 43, 55) }

    module Rarity =
        let common: ImageAsset = { Path = "ui/rarity/common.png"; Width = 96; Height = 96; Slice = Some (32, 32, 32, 32) }
        let epic: ImageAsset = { Path = "ui/rarity/epic.png"; Width = 96; Height = 96; Slice = Some (32, 32, 32, 32) }
        let legendary: ImageAsset = { Path = "ui/rarity/legendary.png"; Width = 96; Height = 96; Slice = Some (32, 32, 32, 32) }
        let rare: ImageAsset = { Path = "ui/rarity/rare.png"; Width = 96; Height = 96; Slice = Some (32, 32, 32, 32) }
        let smallCommon: ImageAsset = { Path = "ui/rarity/small-common.png"; Width = 48; Height = 48; Slice = Some (16, 16, 16, 16) }
        let smallEpic: ImageAsset = { Path = "ui/rarity/small-epic.png"; Width = 48; Height = 48; Slice = Some (16, 16, 16, 16) }
        let smallLegendary: ImageAsset = { Path = "ui/rarity/small-legendary.png"; Width = 48; Height = 48; Slice = Some (16, 16, 16, 16) }
        let smallRare: ImageAsset = { Path = "ui/rarity/small-rare.png"; Width = 48; Height = 48; Slice = Some (16, 16, 16, 16) }
        let smallUncommon: ImageAsset = { Path = "ui/rarity/small-uncommon.png"; Width = 48; Height = 48; Slice = Some (16, 16, 16, 16) }
        let uncommon: ImageAsset = { Path = "ui/rarity/uncommon.png"; Width = 96; Height = 96; Slice = Some (32, 32, 32, 32) }

module Items =
    let armor: ImageAsset = { Path = "items/armor.png"; Width = 64; Height = 64; Slice = None }
    let axe: ImageAsset = { Path = "items/axe.png"; Width = 64; Height = 64; Slice = None }
    let belt: ImageAsset = { Path = "items/belt.png"; Width = 64; Height = 64; Slice = None }
    let bomb: ImageAsset = { Path = "items/bomb.png"; Width = 64; Height = 64; Slice = None }
    let book: ImageAsset = { Path = "items/book.png"; Width = 64; Height = 64; Slice = None }
    let boots: ImageAsset = { Path = "items/boots.png"; Width = 64; Height = 64; Slice = None }
    let bow: ImageAsset = { Path = "items/bow.png"; Width = 64; Height = 64; Slice = None }
    let bracelet: ImageAsset = { Path = "items/bracelet.png"; Width = 64; Height = 64; Slice = None }
    let bread: ImageAsset = { Path = "items/bread.png"; Width = 64; Height = 64; Slice = None }
    let cheese: ImageAsset = { Path = "items/cheese.png"; Width = 64; Height = 64; Slice = None }
    let cloak: ImageAsset = { Path = "items/cloak.png"; Width = 64; Height = 64; Slice = None }
    let contactSheet: ImageAsset = { Path = "items/contact-sheet.png"; Width = 800; Height = 600; Slice = None }
    let crossbow: ImageAsset = { Path = "items/crossbow.png"; Width = 64; Height = 64; Slice = None }
    let crystal: ImageAsset = { Path = "items/crystal.png"; Width = 64; Height = 64; Slice = None }
    let dagger: ImageAsset = { Path = "items/dagger.png"; Width = 64; Height = 64; Slice = None }
    let feather: ImageAsset = { Path = "items/feather.png"; Width = 64; Height = 64; Slice = None }
    let fish: ImageAsset = { Path = "items/fish.png"; Width = 64; Height = 64; Slice = None }
    let gem: ImageAsset = { Path = "items/gem.png"; Width = 64; Height = 64; Slice = None }
    let gloves: ImageAsset = { Path = "items/gloves.png"; Width = 64; Height = 64; Slice = None }
    let hammer: ImageAsset = { Path = "items/hammer.png"; Width = 64; Height = 64; Slice = None }
    let healthlarge: ImageAsset = { Path = "items/healthlarge.png"; Width = 64; Height = 64; Slice = None }
    let healthmedium: ImageAsset = { Path = "items/healthmedium.png"; Width = 64; Height = 64; Slice = None }
    let healthsmall: ImageAsset = { Path = "items/healthsmall.png"; Width = 64; Height = 64; Slice = None }
    let helmet: ImageAsset = { Path = "items/helmet.png"; Width = 64; Height = 64; Slice = None }
    let herb: ImageAsset = { Path = "items/herb.png"; Width = 64; Height = 64; Slice = None }
    let ingot: ImageAsset = { Path = "items/ingot.png"; Width = 64; Height = 64; Slice = None }
    let key: ImageAsset = { Path = "items/key.png"; Width = 64; Height = 64; Slice = None }
    let leather: ImageAsset = { Path = "items/leather.png"; Width = 64; Height = 64; Slice = None }
    let mana: ImageAsset = { Path = "items/mana.png"; Width = 64; Height = 64; Slice = None }
    let mushroom: ImageAsset = { Path = "items/mushroom.png"; Width = 64; Height = 64; Slice = None }
    let necklace: ImageAsset = { Path = "items/necklace.png"; Width = 64; Height = 64; Slice = None }
    let ore: ImageAsset = { Path = "items/ore.png"; Width = 64; Height = 64; Slice = None }
    let potion: ImageAsset = { Path = "items/potion.png"; Width = 64; Height = 64; Slice = None }
    let ring: ImageAsset = { Path = "items/ring.png"; Width = 64; Height = 64; Slice = None }
    let rune: ImageAsset = { Path = "items/rune.png"; Width = 64; Height = 64; Slice = None }
    let scroll: ImageAsset = { Path = "items/scroll.png"; Width = 64; Height = 64; Slice = None }
    let shield: ImageAsset = { Path = "items/shield.png"; Width = 64; Height = 64; Slice = None }
    let spear: ImageAsset = { Path = "items/spear.png"; Width = 64; Height = 64; Slice = None }
    let staff: ImageAsset = { Path = "items/staff.png"; Width = 64; Height = 64; Slice = None }
    let sword: ImageAsset = { Path = "items/sword.png"; Width = 64; Height = 64; Slice = None }
    let wand: ImageAsset = { Path = "items/wand.png"; Width = 64; Height = 64; Slice = None }
    let all = [ sword; shield; potion; scroll; ring; helmet; armor; key; dagger; axe; bow; staff; spear; gloves; boots; cloak; healthsmall; healthmedium; healthlarge; mana; bread; ore; leather; gem; rune; necklace; hammer; wand; crossbow; book; herb; mushroom; fish; cheese; crystal; ingot; feather; belt; bracelet; bomb ]

module Fonts =
    let galmuri = "fonts/Galmuri11-Bold.ttf"
