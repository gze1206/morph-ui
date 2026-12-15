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

let rawLimit = 16 * 1024 * 1024

let private validHash (value: string) =
    not (isNull value) && value.Length = 64 && (value |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))

let private jsText (v: JsonElement) = decodeString (v.GetRawText())

let private jsWhitespace c =
    let n = int c
    (n >= 9 && n <= 13) || n = 0x20 || n = 0xa0 || n = 0x1680 ||
    (n >= 0x2000 && n <= 0x200a) || n = 0x2028 || n = 0x2029 ||
    n = 0x202f || n = 0x205f || n = 0x3000 || n = 0xfeff

let private nonempty (v: JsonElement) =
    v.ValueKind = JsonValueKind.String && (jsText v |> Seq.exists (jsWhitespace >> not))

let private field (item: JsonElement) (name: string) =
    let mutable value = Unchecked.defaultof<JsonElement>
    if item.ValueKind = JsonValueKind.Object && item.TryGetProperty(name, &value) then value
    else invalidArg name "Missing field"

let private safeInteger (v: JsonElement) =
    if v.ValueKind <> JsonValueKind.Number then false
    else
        let n = v.GetDouble()
        Double.IsFinite n && n >= 0. && n <= 9007199254740991. && Math.Floor(n) = n

let private validateHeader (header: JsonElement) =
    if header.ValueKind <> JsonValueKind.Object || header.EnumerateObject() |> Seq.exists (fun p -> p.Name <> "planId" && p.Name <> "runId") then invalidArg "header" "Invalid raw header"
    let plan = field header "planId"
    let run = field header "runId"
    if plan.ValueKind <> JsonValueKind.String || not (validHash (plan.GetString())) || not (nonempty run) then invalidArg "header" "Invalid raw header"

let private validateSample (sample: JsonElement) =
    let allowed = Set.ofList ["engine"; "workload"; "stage"; "group"; "block"; "position"; "order"; "cache"; "metric"; "unit"; "status"; "value"; "reason"]
    if sample.ValueKind <> JsonValueKind.Object || sample.EnumerateObject() |> Seq.exists (fun p -> not (allowed.Contains p.Name)) then invalidArg "sample" "Invalid sample fields"
    for name in ["engine"; "workload"; "stage"; "group"; "metric"; "unit"] do
        if not (nonempty (field sample name)) then invalidArg name "Invalid sample field"
    let block, position, order = field sample "block", field sample "position", field sample "order"
    if not (safeInteger block && safeInteger position) || order.ValueKind <> JsonValueKind.Array then invalidArg "order" "Invalid sample order"
    let names = order.EnumerateArray() |> Seq.toArray
    let positionNumber = position.GetDouble()
    if names.Length < 2 || names.Length > 3 || positionNumber >= float names.Length || names |> Array.exists (nonempty >> not) then invalidArg "order" "Invalid sample order"
    let names = names |> Array.map jsText
    if (names |> Array.distinct |> Array.length) <> names.Length || names[int positionNumber] <> jsText (field sample "group") then invalidArg "order" "Invalid sample order"
    let cache = field sample "cache"
    if cache.ValueKind <> JsonValueKind.String || not (Set.contains (cache.GetString()) (set ["cold"; "warm"])) then invalidArg "cache" "Invalid sample cache"
    let status = field sample "status"
    if status.ValueKind <> JsonValueKind.String || not (Set.contains (status.GetString()) (set ["ok"; "failed"; "missing"; "excluded"; "not-applicable"])) then invalidArg "status" "Invalid sample status"
    let value = field sample "value"
    let finite = value.ValueKind = JsonValueKind.Number && Double.IsFinite(value.GetDouble())
    let mutable reason = Unchecked.defaultof<JsonElement>
    let hasReason = sample.TryGetProperty("reason", &reason)
    if status.GetString() = "ok" then
        if not finite || hasReason then invalidArg "sample" "Invalid sample value or reason"
    elif not hasReason || not (nonempty reason) || not (value.ValueKind = JsonValueKind.Null || (status.GetString() = "excluded" && finite)) then invalidArg "sample" "Invalid sample value or reason"

let encodeRaw (header: JsonElement) (samples: JsonElement array) =
    validateHeader header
    if samples.Length = 0 then invalidArg "samples" "Invalid raw samples"
    let plan, run = field header "planId", field header "runId"
    let lines = ResizeArray<string>()
    lines.Add("{\"type\":\"header\",\"planId\":" + stringify plan + ",\"runId\":" + stringify run + "}")
    for sample in samples do
        validateSample sample
        let body = stringify sample
        lines.Add("{\"type\":\"sample\"," + body.Substring(1))
    let bytes = Encoding.UTF8.GetBytes(String.concat "\n" lines + "\n")
    if bytes.Length > rawLimit then invalidArg "samples" "Raw sample file exceeds size limit"
    bytes

let private withoutType (item: JsonElement) =
    let all = item.EnumerateObject() |> Seq.filter (fun p -> p.Name <> "type") |> Seq.map (fun p -> quote p.Name + ":" + p.Value.GetRawText())
    JsonDocument.Parse("{" + String.concat "," all + "}", JsonDocumentOptions(MaxDepth = 8192))

let readRaw path (expected: JsonElement) =
    let hash = field expected "sha256"
    let plan = field expected "planId"
    let run = field expected "runId"
    if hash.ValueKind <> JsonValueKind.String || not (validHash (hash.GetString())) || plan.ValueKind <> JsonValueKind.String || not (validHash (plan.GetString())) || not (nonempty run) then invalidArg "expected" "Invalid expected raw evidence"
    let info = FileInfo(path)
    if not info.Exists || (info.Attributes &&& FileAttributes.ReparsePoint) <> enum 0 then invalidArg "path" "Invalid raw file"
    if info.Length > int64 rawLimit then invalidArg "path" "Raw sample file exceeds size limit"
    let bytes = File.ReadAllBytes path
    if bytes.Length > rawLimit then invalidArg "path" "Raw sample file exceeds size limit"
    if Convert.ToHexString(SHA256.HashData bytes).ToLowerInvariant() <> hash.GetString() then invalidArg "hash" "Raw file hash mismatch"
    let text = UTF8Encoding(false, true).GetString bytes
    let text = if text.Length > 0 && text[0] = '\uFEFF' then text.Substring(1) else text
    if not (text.EndsWith("\n", StringComparison.Ordinal)) then invalidArg "raw" "Invalid raw JSONL"
    let lines = text.Substring(0, text.Length - 1).Split('\n')
    if lines.Length < 2 then invalidArg "raw" "Raw header mismatch"
    let docs = lines |> Array.map (fun line -> JsonDocument.Parse(line, JsonDocumentOptions(MaxDepth = 8192)))
    try
        let head = docs[0].RootElement
        if (field head "type").GetString() <> "header" || (field head "planId").GetString() <> plan.GetString() || jsText (field head "runId") <> jsText run then invalidArg "raw" "Raw header mismatch"
        use header = withoutType head
        let sampleDocs = docs[1..] |> Array.map (fun doc ->
            if (field doc.RootElement "type").GetString() <> "sample" then invalidArg "raw" "Invalid raw sample type"
            withoutType doc.RootElement)
        try
            let samples = sampleDocs |> Array.map (fun doc -> doc.RootElement)
            let canonical = encodeRaw header.RootElement samples
            if canonical <> bytes then invalidArg "raw" "Non-canonical raw JSONL"
            "{\"header\":" + stringify header.RootElement + ",\"samples\":[" + (samples |> Array.map stringify |> String.concat ",") + "]}"
        finally for doc in sampleDocs do doc.Dispose()
    finally for doc in docs do doc.Dispose()

let run args =
    match args with
    | [| "compare"; "--fixtures"; directory |] -> compareFixtures directory
    | [| "jsonl-write"; path |] ->
        use doc = readJsonInput()
        let header = field doc.RootElement "header"
        let samples = (field doc.RootElement "samples").EnumerateArray() |> Seq.toArray
        let bytes = encodeRaw header samples
        use output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)
        output.Write(bytes, 0, bytes.Length)
        0
    | [| "jsonl-read"; path |] ->
        use doc = readJsonInput()
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(readRaw path doc.RootElement)
        0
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
