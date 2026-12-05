open System
open System.IO
open Morph.Core
open Morph.Core.UI
open Morph.Core.Builders

let slotSize = 64.
let spacing = 6.
let sortOptions = ["이름순"; "수량순"]
let backgroundColor = "#171B26"
let slotColor = "#30394A"
let grades = [| "일반", "#CDD4DF"; "희귀", "#4AAEFF"; "영웅", "#C57CFF" |]
let itemNames = [| "철검"; "체력 물약"; "방패"; "마법 반지" |]

let inventory columns count =
    let buttons =
        sortOptions
        |> List.mapi (fun index text ->
            button 110. 32. text ("inventory.sort." + text.Replace(" ", "-"))
            |> named ("sort-" + string index)
            |> background "#42516A"
            |> color "#FFFFFF")

    let slots =
        [ for i in 0 .. count - 1 do
            let grade, gradeColor = grades[i % grades.Length]
            yield
                panel {
                    size slotSize slotSize
                    background slotColor
                    child (Morph.Core.UI.panel slotSize 5. [] |> Morph.Core.UI.background gradeColor)
                    child (label (slotSize - 8.) 20. itemNames[i % itemNames.Length] |> color gradeColor |> position 4. 10.)
                    child (label (slotSize - 8.) 18. grade |> color gradeColor |> position 4. 36.)
                }
                |> named ("slot-" + string i) ]
    let slotGrid = grid columns slotSize slotSize spacing spacing slots
    let root =
        columnPanel 18. [
            rowPanel spacing buttons |> named "sort-options"
            slotGrid |> named "slots"
        ] |> inset 20. |> background backgroundColor
    let measured = document "inventory" 10000. 10000. root
    { measured with viewport = { width = measured.root.layout.width; height = measured.root.layout.height } }

[<EntryPoint>]
let main args =
    if args.Length <> 2 && args.Length <> 3 then
        eprintfn "사용법: inventory <슬롯수> <출력경로> [열수]"
        1
    else
        try
            let count = Int32.Parse args[0]
            if count < 0 then invalidArg "슬롯수" "0 이상이어야 한다"
            let columns = if args.Length = 3 then Int32.Parse args[2] else 10
            if columns < 1 then invalidArg "열수" "1 이상이어야 한다"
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
