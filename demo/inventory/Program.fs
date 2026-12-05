module InventoryProgram

open System
open System.IO
open Morph.Core
open Morph.Core.Builders
open Morph.Core.UI

open Inventory

[<EntryPoint>]
let main args =
    if args.Length < 2 || args.Length > 4 then
        eprintfn "사용법: inventory <슬롯수> <출력경로> [열수] [최대높이(예약)]"
        1
    else
        try
            let count = Int32.Parse args[0]
            if count < 0 then invalidArg "슬롯수" "0 이상이어야 한다"
            let columns = if args.Length >= 3 then Int32.Parse args[2] else columns
            if columns < 1 then invalidArg "열수" "1 이상이어야 한다"
            let _maxHeight = if args.Length = 4 then Some (Double.Parse args[3]) else None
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
