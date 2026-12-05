open System
open System.IO
open Morph.Core
open Morph.Core.UI
open Morph.Core.Builders

let columns = 10
let slotSize = 64.
let spacing = 6.
let sortOptions = ["이름순"; "수량순"]
let backgroundColor = "#171B26"
let slotColor = "#30394A"
let grades = [| "일반", "#CDD4DF"; "희귀", "#4AAEFF"; "영웅", "#C57CFF" |]
let itemNames = [| "철검"; "체력 물약"; "방패"; "마법 반지" |]

let inventory count =
    let buttons =
        sortOptions
        |> List.mapi (fun index text ->
            button 110. 32. text ("inventory.sort." + text.Replace(" ", "-"))
            |> named ("sort-" + string index)
            |> background "#42516A"
            |> color "#FFFFFF")
        |> wrap 694. spacing spacing
    let buttonsHeight = buttons |> List.fold (fun h node -> max h (node.layout.y + node.layout.height)) 0.
    let slots =
        [ for i in 0 .. count - 1 do
            let grade, gradeColor = grades[i % grades.Length]
            yield
                panel {
                    size slotSize slotSize
                    background slotColor
                    child (Morph.Core.UI.panel slotSize 5. [] |> Morph.Core.UI.background gradeColor)
                    child (label slotSize 20. itemNames[i % itemNames.Length] |> color gradeColor |> position 4. 10.)
                    child (label slotSize 18. grade |> color gradeColor |> position 4. 36.)
                }
                |> named ("slot-" + string i) ]
    let slotGrid = grid columns slotSize slotSize spacing spacing slots
    let gridY = 20. + buttonsHeight + 18.
    let height = max 140. (gridY + slotGrid.layout.height + 20.)
    let root =
        ui {
            yield panel {
                size 734. height
                background backgroundColor
                child (
                    panel {
                        size 694. buttonsHeight
                        children buttons
                    }
                    |> named "sort-options"
                    |> position 20. 20.
                )
                child (slotGrid |> named "slots" |> position 20. gridY)
            }
        }
    document "inventory" 734. height root

[<EntryPoint>]
let main args =
    if args.Length <> 2 then
        eprintfn "사용법: inventory <슬롯수> <출력경로>"
        1
    else
        try
            let count = Int32.Parse args[0]
            if count < 0 then invalidArg "슬롯수" "0 이상이어야 한다"
            let output = json (inventory count)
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
