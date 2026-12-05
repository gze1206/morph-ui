module Hud

open System
open System.IO
open Morph.Core
open Morph.Core.Widgets

let create () =
    let asset name = "../games/assets/ui/" + name + ".png"
    let picture name w h props = Panel ([width w; height h; image (asset name)] @ props) []
    let root =
        Panel [width 1920.; height 1080.; sizing Hug Hug] [
            picture "hero-portrait" 125. (125. * 170. / 180.) [id "portrait"; x 20.; y (20. + (125. - 125. * 170. / 180.) / 2.)]
            Panel [width 520.; height 180.; id "health"; x 140.; y 12.] [
                picture "health-bar" 500. 160. [id "health-frame"; slice (70., 75., 70., 75.)]
                picture "health-fill" 345. 28. [id "health-fill"; slice (10., 9., 10., 9.); bindWidth "hpRatio"; x 78.; y 62.]
                Text "HP" [width 210.; height 32.; id "hp"; color "#FFFFFF"; fontSize 30.; bindText "HP {hp} / 100"; x 140.; y 16.]
            ]
            Panel [width 430.; height 125.; id "resources"; background "#172321E8"; x 1460.; y 24.] [
                picture "gold" 60. (60. * 220. / 250.) [id "gold-icon"; x 16.; y (10. + (60. - 60. * 220. / 250.) / 2.)]
                Text "골드" [width 300.; height 45.; id "gold"; color "#FFE59A"; fontSize 34.; bindText "골드 {gold} G"; x 86.; y 10.]
                Text "스테이지" [width 300.; height 40.; id "stage"; color "#FFFFFF"; fontSize 30.; bindText "스테이지 {stage}"; x 86.; y 60.]
            ]
            Button "인벤토리 [I]" [width 300.; height 150.; onClick "toggleInventory"; id "inventory"; image (asset "button"); slice (75., 65., 75., 65.); color "#FFFFFF"; fontSize 30.; bindVisible "inventoryButtonVisible"; x 1580.; y 890.]
            picture "corner" 52. 52. [id "corner"; x 1860.; y 1020.]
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
