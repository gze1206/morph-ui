module Hud

open System
open System.IO
open Morph.Core.UI

let create () =
    let asset name = "../games/assets/ui/" + name + ".png"
    let picture name w h = panel w h [] |> image (asset name)
    let root =
        panel 1920. 1080. [
            picture "hero-portrait" 125. (125. * 170. / 180.) |> named "portrait" |> position 20. (20. + (125. - 125. * 170. / 180.) / 2.)
            panel 520. 180. [
                picture "health-bar" 500. 160. |> named "health-frame" |> slice (70., 75., 70., 75.)
                picture "health-fill" 345. 28. |> named "health-fill" |> slice (10., 9., 10., 9.) |> bindWidth "hpRatio" |> position 78. 62.
                label 210. 32. "HP" |> named "hp" |> color "#FFFFFF" |> fontSize 30. |> bindText "HP {hp} / 100" |> position 140. 16.
            ] |> named "health" |> position 140. 12.
            panel 430. 125. [
                picture "gold" 60. (60. * 220. / 250.) |> named "gold-icon" |> position 16. (10. + (60. - 60. * 220. / 250.) / 2.)
                label 300. 45. "골드" |> named "gold" |> color "#FFE59A" |> fontSize 34. |> bindText "골드 {gold} G" |> position 86. 10.
                label 300. 40. "스테이지" |> named "stage" |> color "#FFFFFF" |> fontSize 30. |> bindText "스테이지 {stage}" |> position 86. 60.
            ] |> named "resources" |> background "#172321E8" |> position 1460. 24.
            button 300. 150. "인벤토리 [I]" "toggleInventory" |> named "inventory" |> image (asset "button") |> slice (75., 65., 75., 65.) |> color "#FFFFFF" |> fontSize 30. |> bindVisible "inventoryButtonVisible" |> position 1580. 890.
            picture "corner" 52. 52. |> named "corner" |> position 1860. 1020.
        ] |> sizing Morph.Core.Hug Morph.Core.Hug
    document "hud" 1920. 1080. root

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
