module Hud

open System
open System.IO
open Morph.Core.UI

let create () =
    let asset name = "../games/assets/ui/" + name + ".png"
    let picture name w h = panel w h [] |> image (asset name)
    let root =
        panel 1920. 1080. [
            picture "hero-portrait" 96. 96. |> named "portrait" |> position 24. 24.
            panel 360. 36. [
                picture "health-bar" 344. 20. |> named "health-fill" |> slice (8., 8., 8., 8.) |> tint "#E64545" |> bindWidth "hpRatio" |> position 8. 8.
            ] |> named "health" |> image (asset "health-bar-frame") |> slice (8., 8., 8., 8.) |> position 132. 46.
            picture "gold" 32. 32. |> named "gold-icon" |> position 1570. 24.
            label 260. 36. "골드 0 G" |> named "gold" |> color "#FFD56A" |> fontSize 24. |> bindText "골드 {gold} G" |> position 1610. 24.
            label 300. 36. "스테이지 1" |> named "stage" |> color "#FFFFFF" |> fontSize 24. |> bindText "스테이지 {stage}" |> position 1610. 66.
            button 120. 100. "인벤토리" "toggleInventory" |> named "inventory" |> image (asset "button") |> slice (12., 12., 12., 12.) |> color "#FFFFFF" |> bindVisible "inventoryButtonVisible" |> position 1776. 956.
            picture "corner" 32. 32. |> named "corner" |> position 1880. 1040.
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
