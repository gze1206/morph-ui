module Hud

open System
open System.IO
open Morph.Core
open Morph.Core.Widgets

let create () =
    let artwork asset = imageOfAt "../games/assets/" asset
    let picture asset w h props = Panel ([width w; height h; artwork asset] @ props) []
    let fitted asset bound props =
        let w, h = UI.aspectFit (bound, bound, asset)
        picture asset w h props
    let centeredAt left top bound node =
        Positioned (left + (bound - node.layout.width) / 2.) (top + (bound - node.layout.height) / 2.) node
    let root =
        Panel [width 1920.; height 1080.; sizing Hug Hug] [
            fitted GameAssets.Ui.heroPortrait 125. [id "portrait"] |> centeredAt 20. 20. 125.
            Panel [width 520.; height 180.; id "health"] [
                picture GameAssets.Ui.healthBar 500. 160. [id "health-frame"]
                picture GameAssets.Ui.healthFill 345. 28. [id "health-fill"; bindWidth "hpRatio"] |> Positioned 78. 62.
                Text "HP" [width 210.; height 32.; id "hp"; color "#FFFFFF"; fontSize 30.; bindText "HP {hp} / 100"] |> Positioned 140. 16.
            ] |> Positioned 140. 12.
            Panel [width 430.; height 125.; id "resources"; background "#172321E8"] [
                fitted GameAssets.Ui.gold 60. [id "gold-icon"] |> centeredAt 16. 10. 60.
                Text "골드" [width 300.; height 45.; id "gold"; color "#FFE59A"; fontSize 34.; bindText "골드 {gold} G"] |> Positioned 86. 10.
                Text "스테이지" [width 300.; height 40.; id "stage"; color "#FFFFFF"; fontSize 30.; bindText "스테이지 {stage}"] |> Positioned 86. 60.
            ] |> AlignTopRight 1920. 30. 24.
            { Button "" [width 360.; height 200.; onClick "toggleInventory"; id "inventory"; artwork GameAssets.Ui.button; bindVisible "inventoryButtonVisible"] with
                children = [Text "인벤토리 [I]" [width 360.; height 40.; color "#FFFFFF"; fontSize 30.; textAlign "center"; verticalAlign "middle"] |> Positioned 0. 100.] }
            |> AlignBottomRight 1920. 1080. 40. 24.
            picture GameAssets.Ui.corner 52. 52. [id "corner"] |> AlignBottomRight 1920. 1080. 8. 8.
        ]
    UI.document "hud" 1920. 1080. root

let json = UI.json

[<EntryPoint>]
let main args =
    if args.Length <> 1 then
        eprintfn "사용법: hud <출력경로>"
        1
    else
        try
            let path = Path.GetFullPath args[0]
            Directory.CreateDirectory(Path.GetDirectoryName path) |> ignore
            let temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp"
            try
                File.WriteAllText(temp, json (create ()))
                File.Move(temp, path, true)
            finally
                if File.Exists temp then File.Delete temp
            0
        with e ->
            eprintfn "%s" e.Message
            1
