module MeasurementHost.Program

open System
open System.Globalization
open System.Security.Cryptography
open System.Text
open System.Text.Json

let quote (s: string) =
    let b = StringBuilder("\"")
    let mutable i = 0
    while i < s.Length do
        let c = s[i]
        if Char.IsHighSurrogate c && i + 1 < s.Length && Char.IsLowSurrogate s[i + 1] then
            b.Append(c).Append(s[i + 1]) |> ignore
            i <- i + 2
        else
            match c with
            | '"' -> b.Append("\\\"") |> ignore
            | '\\' -> b.Append("\\\\") |> ignore
            | '\b' -> b.Append("\\b") |> ignore
            | '\f' -> b.Append("\\f") |> ignore
            | '\n' -> b.Append("\\n") |> ignore
            | '\r' -> b.Append("\\r") |> ignore
            | '\t' -> b.Append("\\t") |> ignore
            | x when int x < 32 || Char.IsSurrogate x -> b.AppendFormat("\\u{0:x4}", int x) |> ignore
            | x -> b.Append(x) |> ignore
            i <- i + 1
    b.Append('"').ToString()

let number (x: double) =
    if not (Double.IsFinite x) then "null"
    elif x = 0. then "0"
    else
        let raw = x.ToString("R", CultureInfo.InvariantCulture).ToLowerInvariant()
        let parts = raw.Split('e')
        if parts.Length = 1 then raw
        else
            let exponent = Int32.Parse(parts[1], CultureInfo.InvariantCulture)
            let mantissa = parts[0]
            if exponent >= -6 && exponent < 21 then
                let negative = mantissa.StartsWith("-")
                let unsigned = if negative then mantissa.Substring(1) else mantissa
                let digits = unsigned.Replace(".", "")
                let point = exponent + 1
                let text =
                    if point <= 0 then "0." + String('0', -point) + digits
                    elif point >= digits.Length then digits + String('0', point - digits.Length)
                    else digits.Insert(point, ".")
                (if negative then "-" else "") + text
            else
                mantissa + "e" + (if exponent >= 0 then "+" else "-") + string (abs exponent)

let indexKey (s: string) =
    match UInt32.TryParse s with
    | true, n when n <> UInt32.MaxValue && string n = s -> Some n
    | _ -> None

let rec stringify (v: JsonElement) =
    match v.ValueKind with
    | JsonValueKind.Null -> "null"
    | JsonValueKind.True -> "true"
    | JsonValueKind.False -> "false"
    | JsonValueKind.String -> quote (v.GetString())
    | JsonValueKind.Number -> number (v.GetDouble())
    | JsonValueKind.Array -> v.EnumerateArray() |> Seq.map stringify |> String.concat "," |> fun s -> "[" + s + "]"
    | JsonValueKind.Object ->
        let props = v.EnumerateObject() |> Seq.toArray
        let indexed = props |> Array.choose (fun p -> indexKey p.Name |> Option.map (fun n -> n, p)) |> Array.sortBy fst |> Array.map snd
        let others = props |> Array.filter (fun p -> indexKey p.Name |> Option.isNone)
        Array.append indexed others |> Array.map (fun p -> quote p.Name + ":" + stringify p.Value) |> String.concat "," |> fun s -> "{" + s + "}"
    | _ -> invalidArg "v" "Unsupported JSON value"

[<EntryPoint>]
let main args =
    match args with
    | [| "sha256" |] ->
        use input = Console.OpenStandardInput()
        let digest = SHA256.HashData input
        Console.WriteLine(Convert.ToHexString(digest).ToLowerInvariant())
        0
    | [| "stringify" |] ->
        use input = Console.OpenStandardInput()
        use doc = JsonDocument.Parse input
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(stringify doc.RootElement)
        0
    | [| "fixture-hash" |] ->
        use input = Console.OpenStandardInput()
        use doc = JsonDocument.Parse input
        let props = doc.RootElement.EnumerateObject() |> Seq.toArray
        if props.Length = 1 then Console.WriteLine(props[0].Value.GetString())
        else
            let bytes = Encoding.UTF8.GetBytes(stringify doc.RootElement)
            Console.WriteLine(Convert.ToHexString(SHA256.HashData bytes).ToLowerInvariant())
        0
    | [| "percentiles" |] ->
        use input = Console.OpenStandardInput()
        use doc = JsonDocument.Parse input
        let values = doc.RootElement.EnumerateArray() |> Seq.map (fun v -> v.GetDouble()) |> Seq.sort |> Seq.toArray
        let at p =
            if values.Length = 0 then "null"
            else number values[int (Math.Ceiling(p * float values.Length)) - 1]
        printf "{\"n\":%d,\"p50\":%s,\"p95\":%s}" values.Length (at 0.5) (at 0.95)
        0
    | _ ->
        eprintfn "Usage: MeasurementHost sha256|stringify|fixture-hash|percentiles"
        1
