module MeasurementHost.Program

open System
open System.Globalization
open System.IO
open System.Diagnostics
open System.Reflection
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

let decodeString (raw: string) =
    let b = StringBuilder()
    let mutable i = 1
    while i < raw.Length - 1 do
        if raw[i] <> '\\' then
            b.Append(raw[i]) |> ignore
            i <- i + 1
        else
            let c = raw[i + 1]
            match c with
            | '"' | '\\' | '/' -> b.Append(c) |> ignore; i <- i + 2
            | 'b' -> b.Append('\b') |> ignore; i <- i + 2
            | 'f' -> b.Append('\f') |> ignore; i <- i + 2
            | 'n' -> b.Append('\n') |> ignore; i <- i + 2
            | 'r' -> b.Append('\r') |> ignore; i <- i + 2
            | 't' -> b.Append('\t') |> ignore; i <- i + 2
            | 'u' ->
                b.Append(char (Int32.Parse(raw.Substring(i + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture))) |> ignore
                i <- i + 6
            | _ -> invalidArg "raw" "Invalid escape"
    b.ToString()

let objectNames (raw: string) =
    let names = ResizeArray<string>()
    let mutable depth = 0
    let mutable i = 0
    while i < raw.Length do
        match raw[i] with
        | '{' | '[' -> depth <- depth + 1; i <- i + 1
        | '}' | ']' -> depth <- depth - 1; i <- i + 1
        | '"' ->
            let start = i
            i <- i + 1
            let mutable finished = false
            while not finished do
                if raw[i] = '\\' then i <- i + 2
                elif raw[i] = '"' then i <- i + 1; finished <- true
                else i <- i + 1
            let mutable next = i
            while next < raw.Length && Char.IsWhiteSpace(raw[next]) do next <- next + 1
            if depth = 1 && next < raw.Length && raw[next] = ':' then
                names.Add(decodeString (raw.Substring(start, i - start)))
        | _ -> i <- i + 1
    names.ToArray()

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

exception DepthLimit

let rec private stringifyAt depth (v: JsonElement) =
    if depth > 256 then raise DepthLimit
    match v.ValueKind with
    | JsonValueKind.Null -> "null"
    | JsonValueKind.True -> "true"
    | JsonValueKind.False -> "false"
    | JsonValueKind.String -> quote (decodeString (v.GetRawText()))
    | JsonValueKind.Number -> number (v.GetDouble())
    | JsonValueKind.Array -> v.EnumerateArray() |> Seq.map (stringifyAt (depth + 1)) |> String.concat "," |> fun s -> "[" + s + "]"
    | JsonValueKind.Object ->
        let names = objectNames (v.GetRawText())
        let values = v.EnumerateObject() |> Seq.map (fun p -> p.Value) |> Seq.toArray
        let all = Array.zip names values
        let last = System.Collections.Generic.Dictionary<string, JsonElement>()
        for (name, value) in all do last[name] <- value
        let props = all |> Array.distinctBy fst |> Array.map (fun (name, _) -> name, last[name])
        let indexed = props |> Array.choose (fun p -> indexKey (fst p) |> Option.map (fun n -> n, p)) |> Array.sortBy fst |> Array.map snd
        let others = props |> Array.filter (fun p -> indexKey (fst p) |> Option.isNone)
        Array.append indexed others |> Array.map (fun (name, value) -> quote name + ":" + stringifyAt (depth + 1) value) |> String.concat "," |> fun s -> "{" + s + "}"
    | _ -> invalidArg "v" "Unsupported JSON value"

let stringify value = stringifyAt 0 value

let readJsonInput () =
    use input = Console.OpenStandardInput()
    use buffer = new MemoryStream()
    input.CopyTo(buffer)
    let text = Encoding.UTF8.GetString(buffer.ToArray())
    if text.Length > 0 && text[0] = '\uFEFF' then raise (JsonException("BOM"))
    JsonDocument.Parse(text, JsonDocumentOptions(MaxDepth = 8192))

let checkDepth (root: JsonElement) =
    let stack = System.Collections.Generic.Stack<JsonElement * int>()
    stack.Push(root, 0)
    while stack.Count > 0 do
        let value, depth = stack.Pop()
        if depth > 256 then raise DepthLimit
        match value.ValueKind with
        | JsonValueKind.Array ->
            for child in value.EnumerateArray() do stack.Push(child, depth + 1)
        | JsonValueKind.Object ->
            for child in value.EnumerateObject() do stack.Push(child.Value, depth + 1)
        | _ -> ()

let resolveNode () =
    let name = if OperatingSystem.IsWindows() then "node.exe" else "node"
    let current = Path.GetFullPath(Environment.CurrentDirectory).TrimEnd(Path.DirectorySeparatorChar)
    let dirs = Environment.GetEnvironmentVariable("PATH").Split(Path.PathSeparator)
    dirs |> Array.tryPick (fun dir ->
        if String.IsNullOrWhiteSpace dir || not (Path.IsPathFullyQualified dir) then None
        else
            let resolved = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar)
            let same = String.Equals(resolved, current, if OperatingSystem.IsWindows() then StringComparison.OrdinalIgnoreCase else StringComparison.Ordinal)
            let candidate = Path.Combine(resolved, name)
            if not same && File.Exists(candidate) then Some candidate else None)
    |> Option.defaultWith (fun () -> failwith "Node executable not found in PATH")

let firstDifference (left: byte array) (right: byte array) =
    let mutable i = 0
    while i < min left.Length right.Length && left[i] = right[i] do i <- i + 1
    i

let reportBytes file field (left: byte array) (right: byte array) =
    if left <> right then
        let offset = firstDifference left right
        let preview (bytes: byte array) =
            let count = min 24 (bytes.Length - min offset bytes.Length)
            Convert.ToHexString(bytes, min offset bytes.Length, count)
        eprintfn "%s: %s byte offset %d (reference length %d hex %s; candidate length %d hex %s)" file field offset left.Length (preview left) right.Length (preview right)

let invoke executable (arguments: string list) (input: byte array) =
    let start = ProcessStartInfo(executable)
    start.UseShellExecute <- false
    start.RedirectStandardInput <- true
    start.RedirectStandardOutput <- true
    start.RedirectStandardError <- true
    start.StandardInputEncoding <- UTF8Encoding(false)
    start.StandardOutputEncoding <- UTF8Encoding(false)
    start.StandardErrorEncoding <- UTF8Encoding(false)
    for arg in arguments do start.ArgumentList.Add arg
    use child = Process.Start start
    use stdout = new MemoryStream()
    use stderr = new MemoryStream()
    let output = child.StandardOutput.BaseStream.CopyToAsync(stdout)
    let error = child.StandardError.BaseStream.CopyToAsync(stderr)
    child.StandardInput.BaseStream.Write(input, 0, input.Length)
    child.StandardInput.Close()
    if not (child.WaitForExit 30000) then
        child.Kill(true)
        child.WaitForExit()
        failwith "Comparison process timed out"
    output.GetAwaiter().GetResult()
    error.GetAwaiter().GetResult()
    child.ExitCode, stdout.ToArray(), stderr.ToArray()

let compareFixtures directory =
    let referencePath = Path.GetFullPath("tools/measurement-host-reference.mjs")
    if not (File.Exists referencePath) then failwith "Reference script not found; run from repository root"
    if not (Directory.Exists directory) then failwith "Fixture directory not found"
    let files = Directory.GetFiles(directory, "*.json") |> Array.sort
    if files.Length = 0 then failwith "No comparison fixtures"
    let node = resolveNode ()
    let executable = Environment.ProcessPath
    let selfArgs =
        if Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase) then
            [Assembly.GetExecutingAssembly().Location]
        else []
    let mutable failures = 0
    for file in files do
        try
            use fixture = JsonDocument.Parse(File.ReadAllBytes file)
            let operation = fixture.RootElement.GetProperty("operation").GetString()
            let mutable base64 = Unchecked.defaultof<JsonElement>
            let input =
                if fixture.RootElement.TryGetProperty("inputBase64", &base64) then Convert.FromBase64String(base64.GetString())
                else Encoding.UTF8.GetBytes(fixture.RootElement.GetProperty("input").GetString())
            let refExit, refOut, refErr = invoke node [referencePath; operation] input
            let actualExit, actualOut, actualErr = invoke executable (selfArgs @ [operation]) input
            if refExit <> actualExit || refOut <> actualOut || refErr <> actualErr then
                failures <- failures + 1
                if refExit <> actualExit then eprintfn "%s: exit reference %d candidate %d" file refExit actualExit
                reportBytes file "stdout" refOut actualOut
                reportBytes file "stderr" refErr actualErr
        with ex ->
            failures <- failures + 1
            eprintfn "%s: comparison failed: %s" file ex.Message
    if failures > 0 then 1
    else
        printfn "%d fixtures passed" files.Length
        0

let run args =
    match args with
    | [| "compare"; "--fixtures"; directory |] -> compareFixtures directory
    | [| "sha256" |] ->
        use input = Console.OpenStandardInput()
        let digest = SHA256.HashData input
        Console.Write(Convert.ToHexString(digest).ToLowerInvariant() + "\n")
        0
    | [| "stringify" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(stringify doc.RootElement)
        0
    | [| "fixture-hash" |] ->
        use doc = readJsonInput()
        let paths = doc.RootElement.GetProperty("paths").EnumerateArray() |> Seq.map (fun p -> p.GetString()) |> Seq.toArray
        let files = doc.RootElement.GetProperty("files")
        if files.ValueKind <> JsonValueKind.Object then invalidArg "files" "Expected an object"
        let digest (path: string) =
            if isNull path then invalidArg "path" "Expected a string"
            let value = files.GetProperty(path).GetString()
            if isNull value || value.Length <> 64 || not (System.Text.RegularExpressions.Regex.IsMatch(value, "^[0-9a-f]{64}$")) then
                invalidArg "files" "Expected lowercase SHA-256"
            value
        if paths.Length = 1 then Console.Write(digest paths[0] + "\n")
        else
            let pairs = paths |> Array.map (fun path -> quote path + ":" + quote (digest path))
            let map = "{" + String.concat "," pairs + "}"
            use mapDoc = JsonDocument.Parse(map)
            let bytes = Encoding.UTF8.GetBytes(stringify mapDoc.RootElement)
            Console.Write(Convert.ToHexString(SHA256.HashData bytes).ToLowerInvariant() + "\n")
        0
    | [| "percentiles" |] ->
        use doc = readJsonInput()
        let values = doc.RootElement.EnumerateArray() |> Seq.map (fun v -> v.GetDouble()) |> Seq.sort |> Seq.toArray
        let at p =
            if values.Length = 0 then "null"
            else number values[int (Math.Ceiling(p * float values.Length)) - 1]
        printf "{\"n\":%d,\"p50\":%s,\"p95\":%s}" values.Length (at 0.5) (at 0.95)
        0
    | _ ->
        Console.Error.Write("invalid-operation\n")
        1

[<EntryPoint>]
let main args =
    try run args with
    | DepthLimit -> Console.Error.Write("depth-limit\n"); 1
    | :? JsonException -> Console.Error.Write("invalid-json\n"); 1
    | :? ArgumentException | :? InvalidOperationException | :? Collections.Generic.KeyNotFoundException | :? FormatException ->
        Console.Error.Write("invalid-input\n"); 1
    | ex -> Console.Error.Write(ex.Message + "\n"); 1
