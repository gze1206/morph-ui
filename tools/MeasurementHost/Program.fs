module MeasurementHost.Program

// Native file metadata uses explicit platform ABI layouts.
#nowarn "9"

open System
open System.Globalization
open System.IO
open System.Diagnostics
open System.Reflection
open System.Runtime.InteropServices
open Microsoft.Win32.SafeHandles
open System.Security.Cryptography
open System.Text
open System.Text.Json

[<DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)>]
extern bool private MoveFileExW(string source, string destination, uint32 flags)
[<DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)>]
extern SafeFileHandle private CreateFileW(string name, uint32 access, uint32 share, nativeint security, uint32 disposition, uint32 flags, nativeint templateHandle)
[<DllImport("kernel32.dll", SetLastError = true)>]
extern bool private FlushFileBuffers(SafeFileHandle handle)
[<DllImport("libc", EntryPoint = "renameat2", SetLastError = true)>]
extern int private publishRenameAt2(int olddir, string source, int newdir, string destination, uint32 flags)
[<DllImport("libc", EntryPoint = "open", SetLastError = true)>]
extern int private publishOpen(string path, int flags)
[<DllImport("libc", EntryPoint = "fsync", SetLastError = true)>]
extern int private publishFsync(int fd)
[<DllImport("libc", EntryPoint = "close", SetLastError = true)>]
extern int private publishClose(int fd)

// Test-only primitive: no policy is authorized to invoke it for formal runs.
let private publishObservedUnsafe (root: string) (name: string) (bytes: byte array) (checkpoint: string -> unit) (inject: string -> unit) (native: string -> int option) =
    if String.IsNullOrEmpty(name) || name = "." || name = ".." || Path.GetFileName(name) <> name then invalidArg "name" "invalid name"
    if not (OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) then raise (NotSupportedException("platform unavailable"))
    let operation op action =
        try
            inject op
            action ()
        with
        | :? IOException | :? UnauthorizedAccessException | :? System.Security.SecurityException ->
            raise (IOException("publication failed"))
    let nativeResult name call =
        match native name with
        | Some -1 -> -1
        | Some _ -> invalidArg "native" "invalid injected result"
        | None -> call ()
    let tmp = Path.Combine(root, ".publish-" + Guid.NewGuid().ToString("N") + ".tmp")
    let dest = Path.Combine(root, name)
    checkpoint "before-create"
    use stream = operation "create" (fun () -> new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
    checkpoint "after-create"
    checkpoint "before-write"
    operation "write" (fun () -> stream.Write(bytes, 0, bytes.Length))
    checkpoint "after-write"
    checkpoint "before-file-flush"
    operation "file-flush" (fun () -> stream.Flush(true))
    checkpoint "after-file-flush"
    operation "file-close" stream.Dispose
    checkpoint "before-publish"
    operation "publish" (fun () ->
        let result = nativeResult "publish" (fun () ->
            if OperatingSystem.IsWindows() then
                if MoveFileExW(tmp, dest, 0u) then 0 else -1
            else publishRenameAt2(-100, tmp, -100, dest, 1u))
        if result <> 0 then raise (IOException()))
    checkpoint "after-publish"
    checkpoint "before-directory-flush"
    if OperatingSystem.IsWindows() then
        use h = operation "directory-open" (fun () ->
            let handle =
                match native "directory-open" with
                | Some -1 -> new SafeFileHandle(-1n, false)
                | Some _ -> invalidArg "native" "invalid injected result"
                | None -> CreateFileW(root, 0x40000000u, 7u, 0n, 3u, 0x02000000u, 0n)
            if handle.IsInvalid then
                handle.Dispose()
                raise (IOException())
            handle)
        operation "directory-flush" (fun () ->
            let result = nativeResult "directory-flush" (fun () -> if FlushFileBuffers(h) then 0 else -1)
            if result <> 0 then raise (IOException()))
    else
        let fd = operation "directory-open" (fun () ->
            let value = nativeResult "directory-open" (fun () -> publishOpen(root, 0x10000))
            if value < 0 then raise (IOException())
            value)
        try
            operation "directory-flush" (fun () ->
                let result = nativeResult "directory-flush" (fun () -> publishFsync(fd))
                if result <> 0 then raise (IOException()))
        finally publishClose(fd) |> ignore
    checkpoint "after-directory-flush"

let internal publishObservedWith root name bytes checkpoint inject =
    try publishObservedUnsafe root name bytes checkpoint inject (fun _ -> None)
    with
    | :? IOException | :? UnauthorizedAccessException | :? System.Security.SecurityException ->
        raise (IOException("publication failed"))

let internal publishObservedNative root name bytes checkpoint native =
    try publishObservedUnsafe root name bytes checkpoint ignore native
    with
    | :? IOException | :? UnauthorizedAccessException | :? System.Security.SecurityException ->
        raise (IOException("publication failed"))

let internal publishObserved root name bytes checkpoint =
    publishObservedWith root name bytes checkpoint ignore

type AtomicPublish private () =
    // No host/filesystem/ACL policy has yet been verified for formal execution.
    static member Publish(_root: string, _name: string, _bytes: byte array) : unit =
        raise (NotSupportedException("verified publication policy unavailable"))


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

exception DepthLimit
exception RawError of string

let private exceedsDepth depth kind =
    depth > 256 || (depth = 256 && (kind = JsonValueKind.Object || kind = JsonValueKind.Array))

// Scalars retain only the parsed document's token position; containers own their indexes.
[<Struct>]
type private JsonElement =
    val private raw: System.Text.Json.JsonElement
    val private node: JsonContainer
    new(raw, node) = { raw = raw; node = node }
    member x.ValueKind = x.raw.ValueKind
    member x.GetRawText() = x.raw.GetRawText()
    member x.GetString() = x.raw.GetString()
    member x.GetDouble() = x.raw.GetDouble()
    member x.GetInt32() = x.raw.GetInt32()
    member x.GetBoolean() = x.raw.GetBoolean()
    member x.GetArrayLength() =
        if x.ValueKind <> JsonValueKind.Array then invalidOp "Expected array"
        x.node.Children.Length
    member x.EnumerateArray() =
        if x.ValueKind <> JsonValueKind.Array then invalidOp "Expected array"
        x.node.Children :> seq<JsonElement>
    member x.EnumerateObject() =
        if x.ValueKind <> JsonValueKind.Object then invalidOp "Expected object"
        x.node.Entries |> Seq.map (fun (_, child) -> {| Value = child |})
    member x.Item with get (index: int) =
        if x.ValueKind <> JsonValueKind.Array then invalidOp "Expected array"
        x.node.Children[index]
    member x.Entries =
        if x.ValueKind <> JsonValueKind.Object then invalidOp "Expected object"
        x.node.Entries
    member x.Property(name: string) =
        if x.ValueKind <> JsonValueKind.Object then Unchecked.defaultof<JsonElement>
        else
            let mutable found = Unchecked.defaultof<JsonElement>
            if x.node.Index.TryGetValue(name, &found) then found else Unchecked.defaultof<JsonElement>

and private JsonContainer = {
    Children: JsonElement array
    Entries: (string * JsonElement) array
    Index: System.Collections.Generic.Dictionary<string, JsonElement>
}

let private readNames (bytes: byte array) =
    let names = ResizeArray<string>()
    let mutable reader = Utf8JsonReader(ReadOnlySpan<byte>(bytes), JsonReaderOptions(MaxDepth = 8192))
    while reader.Read() do
        if reader.TokenType = JsonTokenType.PropertyName then
            names.Add(decodeString ("\"" + Encoding.UTF8.GetString(reader.ValueSpan) + "\""))
    names

let rec private makeNode (names: ResizeArray<string>) (position: int ref) depth (raw: System.Text.Json.JsonElement) =
    if exceedsDepth depth raw.ValueKind then raise DepthLimit
    let node =
        match raw.ValueKind with
        | JsonValueKind.Array ->
            { Children = raw.EnumerateArray() |> Seq.map (makeNode names position (depth + 1)) |> Seq.toArray; Entries = [||]; Index = null }
        | JsonValueKind.Object ->
            let entries = ResizeArray<string * JsonElement>()
            for property in raw.EnumerateObject() do
                let name = names[position.Value]
                position.Value <- position.Value + 1
                entries.Add(name, makeNode names position (depth + 1) property.Value)
            let pairs = entries.ToArray()
            let lookup = System.Collections.Generic.Dictionary<string, JsonElement>(StringComparer.Ordinal)
            for name, value in pairs do lookup[name] <- value
            { Children = [||]; Entries = pairs; Index = lookup }
        | _ -> Unchecked.defaultof<JsonContainer>
    JsonElement(raw, node)

type private JsonDocument private (raw: System.Text.Json.JsonDocument, bytes: byte array) =
    let root = makeNode (readNames bytes) (ref 0) 0 raw.RootElement
    member _.RootElement = root
    member _.Dispose() = raw.Dispose()
    interface IDisposable with member _.Dispose() = raw.Dispose()
    static member Parse(text: string) = new JsonDocument(System.Text.Json.JsonDocument.Parse(text), Encoding.UTF8.GetBytes(text))
    static member Parse(text: string, options: JsonDocumentOptions) = new JsonDocument(System.Text.Json.JsonDocument.Parse(text, options), Encoding.UTF8.GetBytes(text))
    static member Parse(bytes: byte array, options: JsonDocumentOptions) = new JsonDocument(System.Text.Json.JsonDocument.Parse(ReadOnlyMemory<byte>(bytes), options), bytes)

let private objectEntries (value: JsonElement) = value.Entries

let private property (name: string) (value: JsonElement) =
    value.Property(name)

let private field (item: JsonElement) (name: string) =
    let value = property name item
    if value.ValueKind = JsonValueKind.Undefined then invalidArg name "Missing field"
    value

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


let rec private stringifyAt depth (v: JsonElement) =
    if exceedsDepth depth v.ValueKind then raise DepthLimit
    match v.ValueKind with
    | JsonValueKind.Null -> "null"
    | JsonValueKind.True -> "true"
    | JsonValueKind.False -> "false"
    | JsonValueKind.String -> quote (decodeString (v.GetRawText()))
    | JsonValueKind.Number -> number (v.GetDouble())
    | JsonValueKind.Array -> v.EnumerateArray() |> Seq.map (stringifyAt (depth + 1)) |> String.concat "," |> fun s -> "[" + s + "]"
    | JsonValueKind.Object ->
        let all = objectEntries v
        let last = System.Collections.Generic.Dictionary<string, JsonElement>()
        for (name, value) in all do last[name] <- value
        let props = all |> Array.distinctBy fst |> Array.map (fun (name, _) -> name, last[name])
        let indexed = props |> Array.choose (fun p -> indexKey (fst p) |> Option.map (fun n -> n, p)) |> Array.sortBy fst |> Array.map snd
        let others = props |> Array.filter (fun p -> indexKey (fst p) |> Option.isNone)
        Array.append indexed others |> Array.map (fun (name, value) -> quote name + ":" + stringifyAt (depth + 1) value) |> String.concat "," |> fun s -> "{" + s + "}"
    | _ -> invalidArg "v" "Unsupported JSON value"

let private stringifyTree value = stringifyAt 0 value

// Preserve the public API for callers using System.Text.Json directly.
let stringify (value: System.Text.Json.JsonElement) =
    use document = JsonDocument.Parse(value.GetRawText(), JsonDocumentOptions(MaxDepth = 8192))
    stringifyTree document.RootElement

// GH-164 AC-2: the registered warm CLI rules are compared without coercion.
let private warmRules (value: JsonElement) =
    let expected = """{"primary":"frame-ms","guards":[{"metric":"prepare-ms","statistic":"p50"},{"metric":"first-draw-ms","statistic":"p95"}],"validTarget":30,"floorMs":0.01,"gainShare":0.05,"guardShare":0.10,"warmupPolicy":60,"warmupShare":0.05,"trendShare":0.25,"trendFloorMs":0.01,"tailIterations":10,"sideCostCapMs":16.7,"maxAttemptsFloor":48,"attemptMargin":1.25}"""
    use doc = JsonDocument.Parse(expected)
    let rec equal (a: JsonElement) (b: JsonElement) =
        if a.ValueKind <> b.ValueKind then false
        else
            match a.ValueKind with
            | JsonValueKind.Object ->
                let names = objectEntries a |> Array.map fst |> Array.distinct
                let expectedNames = objectEntries b |> Array.map fst |> Array.distinct
                names.Length = expectedNames.Length &&
                    (names |> Array.forall (fun name ->
                        let v = property name b
                        v.ValueKind <> JsonValueKind.Undefined && equal (property name a) v))
            | JsonValueKind.Array ->
                let aa = a.EnumerateArray() |> Seq.toArray
                let bb = b.EnumerateArray() |> Seq.toArray
                aa.Length = bb.Length && Array.forall2 equal aa bb
            | JsonValueKind.Number -> BitConverter.DoubleToInt64Bits(a.GetDouble()) = BitConverter.DoubleToInt64Bits(b.GetDouble())
            | JsonValueKind.String -> decodeString (a.GetRawText()) = decodeString (b.GetRawText())
            | _ -> true
    if not (equal value doc.RootElement) then invalidArg "rules" "Rules differ"

// GH-164: validate the new plan shape without observing files or authenticating registration.
let private validateFsharpPilotPlan (root: JsonElement) =
    let fail () = invalidArg "plan" "Invalid pilot plan"
    // Canonical decimal coefficient and power of ten, without binary floating-point rounding.
    let decimalParts (value: JsonElement) =
        if value.ValueKind <> JsonValueKind.Number then None else
        let m = System.Text.RegularExpressions.Regex.Match(value.GetRawText(), "\\A(-?)([0-9]+)(?:\\.([0-9]+))?(?:[eE]([+-]?[0-9]+))?\\z")
        if not m.Success then None else
        let fraction = m.Groups[3].Value
        let digits = (m.Groups[2].Value + fraction).TrimStart('0')
        if digits.Length = 0 then Some ("0", 0L) else
        let mutable exponent = 0L
        let text = m.Groups[4].Value
        if text <> "" && (not (Int64.TryParse(text, &exponent)) || exponent > 10000000L || exponent < -10000000L) then None else
        let trimmed = digits.TrimEnd('0')
        let power = exponent - int64 fraction.Length + int64 (digits.Length - trimmed.Length)
        Some ((if m.Groups[1].Value = "-" then "-" else "") + trimmed, power)
    let rec unique (v: JsonElement) =
        match v.ValueKind with
        | JsonValueKind.Object ->
            let seen = Collections.Generic.HashSet<string>(StringComparer.Ordinal)
            for name, value in objectEntries v do
                if not (seen.Add(name)) then fail ()
                unique value
        | JsonValueKind.Array -> for x in v.EnumerateArray() do unique x
        | _ -> ()
    let shape names (v: JsonElement) =
        if v.ValueKind <> JsonValueKind.Object then fail ()
        let found = objectEntries v |> Seq.map fst |> Set.ofSeq
        if found <> Set.ofList names then fail ()
    let str (v: JsonElement) =
        if v.ValueKind <> JsonValueKind.String then fail ()
        let s = v.GetString()
        if String.IsNullOrEmpty s then fail ()
        s
    let get name v = field v name
    let exact name expected v = if str (get name v) <> expected then fail ()
    let pattern name regex v = if not (System.Text.RegularExpressions.Regex.IsMatch(str (get name v), regex)) then fail ()
    let hash v = pattern "sha256" "\\A[0-9a-f]{64}\\z" v
    let integral name low high v =
        let n = get name v
        match decimalParts n with
        | Some (digits, power) when power >= 0L && power <= 4L && digits.Length <= 5 ->
            let mutable coefficient = 0L
            if not (Int64.TryParse(digits, &coefficient)) then fail ()
            let x = coefficient * pown 10L (int power)
            if x < int64 low || x > int64 high then fail ()
        | _ -> fail ()
    let array name v =
        let a = get name v
        if a.ValueKind <> JsonValueKind.Array then fail ()
        a.EnumerateArray() |> Seq.toArray
    unique root
    let schema = str (get "schema" root)
    let baseFields = ["schema";"seriesId";"generator";"source";"browser";"collector";"playwright";"inputs";"groups";"metrics";"cache";"warmup";"attempts";"rules";"environment"]
    match schema with
    | "gh164-fsharp-pilot-v1" -> shape baseFields root
    | "gh164-fsharp-pilot-v2" ->
        shape (baseFields @ ["node";"jsPlaywright"]) root
        let node = get "node" root
        shape ["version";"platform";"sha256"] node
        pattern "version" @"\A[0-9]+\.[0-9]+\.[0-9]+\z" node
        if not (List.contains (str (get "platform" node)) ["win32-x64"; "linux-x64"]) then fail ()
        hash node
        let js = get "jsPlaywright" root
        shape ["version";"sha256"] js
        pattern "version" @"\A[0-9]+\.[0-9]+\.[0-9]+\z" js
        hash js
    | _ -> fail ()
    pattern "seriesId" "\\Afsharp-[A-Za-z0-9._-]{1,128}\\z" root
    let generator = get "generator" root
    shape ["sha256";"runtime"] generator; hash generator; pattern "runtime" @"\A[0-9]+(?:\.[0-9]+){1,3}(?:[-+][A-Za-z0-9.-]+)?\z" generator
    let source = get "source" root
    shape ["commit";"clean"] source; pattern "commit" "\\A[0-9a-f]{40}\\z" source
    if (get "clean" source).ValueKind <> JsonValueKind.True then fail ()
    let browser = get "browser" root
    shape ["revision";"platform";"sha256";"version"] browser
    exact "revision" "1194" browser
    if not (List.contains (str (get "platform" browser)) ["win32-x64"; "linux-x64"]) then fail ()
    if schema = "gh164-fsharp-pilot-v2" && str (get "platform" (get "node" root)) <> str (get "platform" browser) then fail ()
    hash browser
    pattern "version" @"\A[0-9]+(?:\.[0-9]+){0,3}\z" browser
    let collector = get "collector" root
    shape ["id";"sha256"] collector
    exact "id" "measurement-collector-v1" collector
    hash collector
    let playwright = get "playwright" root
    shape ["package";"version"] playwright; exact "package" "Microsoft.Playwright" playwright; exact "version" "1.56.0" playwright
    let inputs = array "inputs" root
    if inputs.Length < 1 || inputs.Length > 4096 then fail ()
    let paths = Collections.Generic.HashSet<string>(StringComparer.Ordinal)
    for item in inputs do
        shape ["path";"sha256"] item; hash item
        let path = str (get "path" item)
        if not (System.Text.RegularExpressions.Regex.IsMatch(path, "\\A[A-Za-z0-9._/-]+\\z")) || path.StartsWith("/") || (path.Split('/') |> Array.exists (fun part -> part = "" || part = "." || part = "..")) then fail ()
        if not (paths.Add(path)) then fail ()
    let groups = array "groups" root |> Array.map str
    if groups <> [|"pass-off";"pass-on";"manual-optimized"|] then fail ()
    let metrics = array "metrics" root
    let names = [|"prepare-ms";"first-draw-ms";"frame-ms"|]
    if metrics.Length <> names.Length then fail ()
    for i in 0 .. names.Length - 1 do
        shape ["name";"unit";"direction"] metrics[i]
        exact "name" names[i] metrics[i]; exact "unit" "ms" metrics[i]; exact "direction" "lower-is-better" metrics[i]
    exact "cache" "warm" root; integral "warmup" 60 1000 root; integral "attempts" 1 4096 root
    let rules = get "rules" root
    warmRules rules
    let expected = """{"primary":"frame-ms","guards":[{"metric":"prepare-ms","statistic":"p50"},{"metric":"first-draw-ms","statistic":"p95"}],"validTarget":30,"floorMs":0.01,"gainShare":0.05,"guardShare":0.1,"warmupPolicy":60,"warmupShare":0.05,"trendShare":0.25,"trendFloorMs":0.01,"tailIterations":10,"sideCostCapMs":16.7,"maxAttemptsFloor":48,"attemptMargin":1.25}"""
    use expectedRules = JsonDocument.Parse(expected)
    for name, value in objectEntries expectedRules.RootElement do
        if value.ValueKind = JsonValueKind.Number then
            match decimalParts (get name rules), decimalParts value with
            | Some actual, Some wanted when actual = wanted -> ()
            | _ -> fail ()
    let environment = get "environment" root
    shape ["os";"cpu"] environment
    pattern "os" @"\A[A-Za-z0-9 ._(),+@:-]{1,160}\z" environment
    pattern "cpu" @"\A[A-Za-z0-9 ._(),+@:-]{1,160}\z" environment

// Internal rendering only: public-path and source verification are separate.
let private prettyJson value =
    let source = stringifyTree value
    let output = StringBuilder()
    let mutable depth = 0
    let mutable inString = false
    let mutable escaped = false
    let indent () = output.Append('\n').Append(String(' ', depth * 2)) |> ignore
    for i in 0 .. source.Length - 1 do
        let c = source[i]
        if inString then
            output.Append(c) |> ignore
            if escaped then escaped <- false
            elif c = '\\' then escaped <- true
            elif c = '"' then inString <- false
        else
            match c with
            | '"' -> output.Append(c) |> ignore; inString <- true
            | '{' | '[' ->
                output.Append(c) |> ignore
                depth <- depth + 1
                if i + 1 < source.Length && source[i + 1] <> '}' && source[i + 1] <> ']' then indent ()
            | '}' | ']' ->
                depth <- depth - 1
                if i > 0 && source[i - 1] <> '{' && source[i - 1] <> '[' then indent ()
                output.Append(c) |> ignore
            | ',' -> output.Append(c) |> ignore; indent ()
            | ':' -> output.Append(": ") |> ignore
            | _ -> output.Append(c) |> ignore
    output.ToString()

let private readJsonInput () =
    use input = Console.OpenStandardInput()
    use buffer = new MemoryStream()
    let chunk = Array.zeroCreate<byte> 65536
    let mutable reading = true
    while reading do
        let n = input.Read(chunk, 0, chunk.Length)
        if n = 0 then reading <- false
        elif buffer.Length + int64 n > 8L * 1024L * 1024L then invalidArg "input" "Input exceeds 8 MiB"
        else buffer.Write(chunk, 0, n)
    let text = Encoding.UTF8.GetString(buffer.ToArray())
    if text.Length > 0 && text[0] = '\uFEFF' then raise (JsonException("BOM"))
    JsonDocument.Parse(text, JsonDocumentOptions(MaxDepth = 8192))

let private readPilotJson () =
    use input = Console.OpenStandardInput()
    use buffer = new MemoryStream()
    let chunk = Array.zeroCreate<byte> 65536
    let mutable n = input.Read(chunk, 0, chunk.Length)
    while n > 0 do
        if buffer.Length + int64 n > 8L * 1024L * 1024L then invalidArg "input" "Input exceeds 8 MiB"
        buffer.Write(chunk, 0, n)
        n <- input.Read(chunk, 0, chunk.Length)
    let text = UTF8Encoding(false, true).GetString(buffer.ToArray())
    if text.Length > 0 && text[0] = '\uFEFF' then invalidArg "input" "BOM"
    JsonDocument.Parse(text, JsonDocumentOptions(MaxDepth = 8192))

let private checkDepth (root: JsonElement) =
    let stack = System.Collections.Generic.Stack<JsonElement * int>()
    stack.Push(root, 0)
    while stack.Count > 0 do
        let value, depth = stack.Pop()
        if exceedsDepth depth value.ValueKind then raise DepthLimit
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

// GH-174: source verification uses the same Git state and path list as the JS summarizer.
let private warmSourceChecked root (input: JsonElement) (checkApproval: (string -> unit) option) legacy =
    let planCommit = field input "planCommit"
    if planCommit.ValueKind <> JsonValueKind.String then invalidArg "planCommit" "Invalid source commit"
    let commit = planCommit.GetString()
    if not (System.Text.RegularExpressions.Regex.IsMatch(commit, "\\A[a-f0-9]{40}\\z")) then invalidArg "planCommit" "Invalid source commit"
    let git (args: string list) =
        try
            let start = ProcessStartInfo("git")
            start.WorkingDirectory <- root
            start.UseShellExecute <- false
            start.RedirectStandardOutput <- true
            start.RedirectStandardError <- true
            for key in start.Environment.Keys |> Seq.toArray do
                if key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase) then start.Environment.Remove key |> ignore
            for arg in args do start.ArgumentList.Add arg
            use child = Process.Start start
            // execFileSync limits the combined output to 1 MiB. Read both streams
            // concurrently and stop the child as soon as their total exceeds it.
            let mutable totalBytes = 0L
            let mutable killStarted = 0
            let collect (source: Stream) = task {
                use buffer = new MemoryStream()
                let chunk = Array.zeroCreate<byte> 8192
                let mutable exceeded = false
                let mutable reading = true
                while reading do
                    let! count = source.ReadAsync(chunk.AsMemory())
                    if count = 0 then reading <- false
                    elif System.Threading.Interlocked.Add(&totalBytes, int64 count) > 1048576L then
                        exceeded <- true
                        if System.Threading.Interlocked.CompareExchange(&killStarted, 1, 0) = 0 then
                            try child.Kill(true) with :? InvalidOperationException -> ()
                        reading <- false
                    else buffer.Write(chunk, 0, count)
                return buffer.ToArray(), exceeded
            }
            let output = collect child.StandardOutput.BaseStream
            let error = collect child.StandardError.BaseStream
            child.WaitForExit()
            let bytes, outputExceeded = output.GetAwaiter().GetResult()
            let _, errorExceeded = error.GetAwaiter().GetResult()
            if outputExceeded || errorExceeded || child.ExitCode <> 0 then invalidArg "root" "Git failed"
            Encoding.UTF8.GetString bytes
        with
        | :? System.ComponentModel.Win32Exception | :? IOException -> invalidArg "root" "Git failed"
    let head = (git ["rev-parse"; "--verify"; "HEAD"]).Trim()
    match checkApproval with
    | None -> ()
    | Some check ->
        let approvalText =
            try git ["show"; head + ":tools/measurement-host-approvals.json"]
            with _ -> raise (RawError "unapproved-implementation")
        check approvalText
    let checkedHead = (git ["rev-parse"; "--verify"; "HEAD"]).Trim()
    if checkedHead <> head then invalidArg "root" "HEAD changed"
    let flags = git ["ls-files"; "-v"; "-z"]
    if flags.Split('\000', StringSplitOptions.RemoveEmptyEntries) |> Array.exists (fun item -> item[0] = 'S' || (item[0] >= 'a' && item[0] <= 'z')) then invalidArg "root" "Hidden index changes"
    if (git ["status"; "--porcelain=v1"; "-z"; "--untracked-files=all"; "--ignore-submodules=none"]).Length <> 0 then invalidArg "root" "Unclean worktree"
    git ["cat-file"; "-e"; commit + "^{commit}"] |> ignore
    let paths = if legacy then ["tools/gh51-warm-pilot.mjs"; "tools/summarize-gh51-warm-pilot.mjs"; "tools/gh51-summary.mjs"; "tools/phase2-benchmark.mjs"; "tools/gh51-public.mjs"] else ["tools/MeasurementHost"; "tools/MeasurementBrowser"]
    git (["diff"; "--quiet"; commit; head; "--"] @ paths) |> ignore
    "{\"commit\":" + quote head + ",\"planCommit\":" + quote commit + "}\n"

let private warmSource root input = warmSourceChecked root input None true

// GH-164 AC-6: read historical Git blobs without changing the execution approval path.
let private historicalSource root (input: JsonElement) =
    let git (args: string list) =
        let start = ProcessStartInfo("git")
        start.WorkingDirectory <- root
        start.UseShellExecute <- false
        start.RedirectStandardOutput <- true
        start.RedirectStandardError <- true
        for key in start.Environment.Keys |> Seq.toArray do
            if key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase) then start.Environment.Remove key |> ignore
        start.Environment["GIT_NO_REPLACE_OBJECTS"] <- "1"
        for arg in args do start.ArgumentList.Add arg
        use child = Process.Start start
        let read (stream: Stream) = task {
            use result = new MemoryStream()
            let buffer = Array.zeroCreate<byte> 8192
            let mutable running = true
            while running do
                let! n = stream.ReadAsync(buffer.AsMemory())
                if n = 0 then running <- false
                elif result.Length + int64 n > 1048576L then
                    try child.Kill(true) with _ -> ()
                    invalidArg "git" "Output limit"
                else result.Write(buffer, 0, n)
            return result.ToArray()
        }
        let stdout = read child.StandardOutput.BaseStream
        let stderr = read child.StandardError.BaseStream
        if not (child.WaitForExit 30000) then
            child.Kill(true)
            child.WaitForExit()
            invalidArg "git" "Timeout"
        let bytes = stdout.GetAwaiter().GetResult()
        stderr.GetAwaiter().GetResult() |> ignore
        if child.ExitCode <> 0 then invalidArg "git" "Git failed"
        bytes
    let digest bytes = Convert.ToHexString(SHA256.HashData(bytes: byte array)).ToLowerInvariant()
    let decode (value: JsonElement) =
        if value.ValueKind <> JsonValueKind.String then invalidArg "archive" "Expected base64"
        let encoded = value.GetString()
        let bytes = Convert.FromBase64String(encoded)
        if Convert.ToBase64String(bytes) <> encoded then invalidArg "archive" "Invalid base64"
        bytes
    let planBytes = decode (field input "planBase64")
    use plan = JsonDocument.Parse(planBytes, JsonDocumentOptions(MaxDepth = 256))
    let commitValue = field (field (field plan.RootElement "fixed") "source") "commit"
    if commitValue.ValueKind <> JsonValueKind.String then invalidArg "plan" "Missing source commit"
    let commit = commitValue.GetString()
    if not (System.Text.RegularExpressions.Regex.IsMatch(commit, "\\A[a-f0-9]{40}\\z")) then invalidArg "plan" "Invalid source commit"
    let head = Encoding.UTF8.GetString(git ["rev-parse"; "--verify"; "HEAD"]).Trim()
    use approvals = JsonDocument.Parse(git ["show"; head + ":tools/measurement-host-approvals.json"], JsonDocumentOptions(MaxDepth = 256))
    let rec unique (value: JsonElement) =
        match value.ValueKind with
        | JsonValueKind.Object ->
            let names = Collections.Generic.HashSet<string>(StringComparer.Ordinal)
            for name, child in objectEntries value do
                if not (names.Add name) then invalidArg "approval" "Duplicate key"
                unique child
        | JsonValueKind.Array -> for child in value.EnumerateArray() do unique child
        | _ -> ()
    unique approvals.RootElement
    let version = field approvals.RootElement "version"
    if version.ValueKind <> JsonValueKind.Number || version.GetDouble() <> 1.0 then invalidArg "approval" "Invalid version"
    let planId = digest planBytes
    let entries = field approvals.RootElement "entries"
    if entries.ValueKind <> JsonValueKind.Array then invalidArg "approval" "Invalid entries"
    let matches = entries.EnumerateArray() |> Seq.filter (fun entry ->
        let id = field entry "planId"
        id.ValueKind = JsonValueKind.String && id.GetString() = planId) |> Seq.toArray
    if matches.Length <> 1 || (field matches[0] "jsCommit").GetString() <> commit || (field matches[0] "fsharp").ValueKind <> JsonValueKind.Object then invalidArg "approval" "Unmatched plan"
    let paths = ["tools/gh51-warm-pilot.mjs"; "tools/summarize-gh51-warm-pilot.mjs"; "tools/gh51-summary.mjs"; "tools/phase2-benchmark.mjs"; "tools/gh51-public.mjs"]
    let archived = field input "archived"
    if archived.ValueKind <> JsonValueKind.Object then invalidArg "archive" "Invalid archive"
    let names = objectEntries archived |> Array.map fst
    if names.Length <> paths.Length || Set.ofArray names <> Set.ofList paths then invalidArg "archive" "Invalid archive paths"
    let files = paths |> List.map (fun path ->
        let expected = git ["show"; commit + ":" + path]
        let actual = decode (field archived path)
        if expected <> actual then invalidArg "archive" "Source mismatch"
        quote path + ":" + quote (digest actual))
    if Encoding.UTF8.GetString(git ["rev-parse"; "--verify"; "HEAD"]).Trim() <> head then invalidArg "git" "HEAD changed"
    "{\"planId\":" + quote planId + ",\"sourceCommit\":" + quote commit + ",\"files\":{" + String.concat "," files + "}}\n"

let private limitPilotEnvironment (info: ProcessStartInfo) =
    let allowed = ["ComSpec"; "HOMEDRIVE"; "HOMEPATH"; "LOGONSERVER"; "NUMBER_OF_PROCESSORS"; "OS"; "PATH"; "PATHEXT"; "SystemDrive"; "SystemRoot"; "TEMP"; "TMP"; "USERPROFILE"; "HOME"; "TMPDIR"; "LANG"; "DISPLAY"; "XAUTHORITY"]
    let values = allowed |> List.choose (fun key -> let value = Environment.GetEnvironmentVariable key in if isNull value then None else Some(key, value))
    info.Environment.Clear()
    for key, value in values do info.Environment[key] <- value

let private invokeWith cleanNodeEnvironment executable (arguments: string list) (input: byte array) =
    let start = ProcessStartInfo(executable)
    start.UseShellExecute <- false
    start.RedirectStandardInput <- true
    start.RedirectStandardOutput <- true
    start.RedirectStandardError <- true
    start.StandardInputEncoding <- UTF8Encoding(false)
    start.StandardOutputEncoding <- UTF8Encoding(false)
    start.StandardErrorEncoding <- UTF8Encoding(false)
    if cleanNodeEnvironment then limitPilotEnvironment start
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

let invoke executable arguments input = invokeWith false executable arguments input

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
            use fixture = JsonDocument.Parse(File.ReadAllBytes file, JsonDocumentOptions(MaxDepth = 256))
            let operation = (field fixture.RootElement "operation").GetString()
            let base64 = property "inputBase64" fixture.RootElement
            let input =
                if base64.ValueKind <> JsonValueKind.Undefined then Convert.FromBase64String(base64.GetString())
                else Encoding.UTF8.GetBytes((field fixture.RootElement "input").GetString())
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

[<Struct; StructLayout(LayoutKind.Explicit, Size = 256)>]
type LinuxStatx =
    [<FieldOffset(0)>] val mutable Mask: uint32
    [<FieldOffset(28)>] val mutable Mode: uint16

[<Struct; StructLayout(LayoutKind.Explicit, Size = 144)>]
type DarwinStat =
    [<FieldOffset(4)>] val mutable Mode: uint16

[<DllImport("libc", EntryPoint = "open", SetLastError = true)>]
extern int private openUnix(string path, int flags)
[<DllImport("libc", EntryPoint = "statx", SetLastError = true)>]
extern int private statx(int fd, string path, int flags, uint32 mask, LinuxStatx& info)
[<DllImport("libc", EntryPoint = "fstat$INODE64", SetLastError = true)>]
extern int private fstatMacX64(int fd, DarwinStat& info)
[<DllImport("libc", EntryPoint = "fstat", SetLastError = true)>]
extern int private fstatMacArm(int fd, DarwinStat& info)
[<DllImport("kernel32.dll", EntryPoint = "GetFileType", SetLastError = true)>]
extern uint32 private getWindowsFileType(SafeFileHandle handle)

let private failRaw code = raise (RawError code)

let private isLink (path: string) =
    not (isNull (FileInfo(path).LinkTarget))

let private openRegularFile (path: string) =
    if OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() then
        if isLink path then failRaw "invalid-raw-file"
        let flags = if OperatingSystem.IsLinux() then 0x800 ||| 0x80000 else 0x4 ||| 0x1000000
        let fd = openUnix(path, flags)
        if fd < 0 then failRaw "invalid-raw-file"
        let handle = new SafeFileHandle(nativeint fd, true)
        try
            let regular =
                if OperatingSystem.IsLinux() then
                    let mutable info = LinuxStatx()
                    statx(fd, "", 0x1000, 1u, &info) = 0 && info.Mask &&& 1u <> 0u && info.Mode &&& 0xf000us = 0x8000us
                else
                    let mutable info = DarwinStat()
                    let result = if RuntimeInformation.ProcessArchitecture = Architecture.Arm64 then fstatMacArm(fd, &info) else fstatMacX64(fd, &info)
                    result = 0 && info.Mode &&& 0xf000us = 0x8000us
            if not regular || isLink path then failRaw "invalid-raw-file"
            new FileStream(handle, FileAccess.Read, 65536, false)
        with
        | :? EntryPointNotFoundException | :? DllNotFoundException ->
            handle.Dispose()
            failRaw "unsupported-raw-platform"
        | _ -> handle.Dispose(); reraise()
    elif OperatingSystem.IsWindows() then
        if path.StartsWith(@"\\.\", StringComparison.OrdinalIgnoreCase) || path.StartsWith(@"\\?\GLOBALROOT", StringComparison.OrdinalIgnoreCase) then failRaw "invalid-raw-file"
        let info = FileInfo(path)
        if not info.Exists || (info.Attributes &&& (FileAttributes.ReparsePoint ||| FileAttributes.Device)) <> enum 0 then failRaw "invalid-raw-file"
        let stream =
            try new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite ||| FileShare.Delete)
            with :? IOException | :? UnauthorizedAccessException -> failRaw "raw-io-error"
        if getWindowsFileType(stream.SafeFileHandle) <> 1u then
            stream.Dispose()
            failRaw "invalid-raw-file"
        stream
    else failRaw "unsupported-raw-platform"

let private readBounded (path: string) limit =
    use input = openRegularFile path
    use buffer = new MemoryStream()
    let chunk = Array.zeroCreate<byte> 65536
    let mutable reading = true
    while reading do
        let n = input.Read(chunk, 0, min chunk.Length (limit + 1 - int buffer.Length))
        if n = 0 then reading <- false
        elif buffer.Length + int64 n > int64 limit then failRaw "raw-too-large"
        else buffer.Write(chunk, 0, n)
    buffer.ToArray()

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

let private safeInteger (v: JsonElement) =
    if v.ValueKind <> JsonValueKind.Number then false
    else
        let n = v.GetDouble()
        Double.IsFinite n && n >= 0. && n <= 9007199254740991. && Math.Floor(n) = n

let private validateHeader (header: JsonElement) =
    if header.ValueKind <> JsonValueKind.Object || objectEntries header |> Array.exists (fun (name,_) -> name <> "planId" && name <> "runId") then invalidArg "header" "Invalid raw header"
    let plan = field header "planId"
    let run = field header "runId"
    if plan.ValueKind <> JsonValueKind.String || not (validHash (plan.GetString())) || not (nonempty run) then invalidArg "header" "Invalid raw header"

let private validateSample (sample: JsonElement) =
    let allowed = Set.ofList ["engine"; "workload"; "stage"; "group"; "block"; "position"; "order"; "cache"; "metric"; "unit"; "status"; "value"; "reason"]
    if sample.ValueKind <> JsonValueKind.Object || objectEntries sample |> Array.exists (fun (name,_) -> not (allowed.Contains name)) then invalidArg "sample" "Invalid sample fields"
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
    let reason = property "reason" sample
    let hasReason = reason.ValueKind <> JsonValueKind.Undefined
    if status.GetString() = "ok" then
        if not finite || hasReason then invalidArg "sample" "Invalid sample value or reason"
    elif not hasReason || not (nonempty reason) || not (value.ValueKind = JsonValueKind.Null || (status.GetString() = "excluded" && finite)) then invalidArg "sample" "Invalid sample value or reason"

let private encodeRaw (header: JsonElement) (samples: JsonElement array) =
    try validateHeader header with :? ArgumentException -> failRaw "raw-invalid-header"
    if samples.Length = 0 then failRaw "raw-invalid-sample"
    let plan, run = field header "planId", field header "runId"
    let lines = ResizeArray<string>()
    lines.Add("{\"type\":\"header\",\"planId\":" + stringifyTree plan + ",\"runId\":" + stringifyTree run + "}")
    for sample in samples do
        try validateSample sample with :? ArgumentException | :? InvalidOperationException -> failRaw "raw-invalid-sample"
        let body = stringifyTree sample
        lines.Add("{\"type\":\"sample\"," + body.Substring(1))
    let bytes = Encoding.UTF8.GetBytes(String.concat "\n" lines + "\n")
    if bytes.Length > rawLimit then failRaw "raw-too-large"
    bytes

let private withoutType (item: JsonElement) =
    let all = objectEntries item |> Seq.filter (fun (name,_) -> name <> "type") |> Seq.map (fun (name,value) -> quote name + ":" + value.GetRawText())
    JsonDocument.Parse("{" + String.concat "," all + "}", JsonDocumentOptions(MaxDepth = 8192))

let private readRaw path (expected: JsonElement) =
    let hash = field expected "sha256"
    let plan = field expected "planId"
    let run = field expected "runId"
    if hash.ValueKind <> JsonValueKind.String || not (validHash (hash.GetString())) || plan.ValueKind <> JsonValueKind.String || not (validHash (plan.GetString())) || not (nonempty run) then invalidArg "expected" "Invalid expected raw evidence"
    let bytes = readBounded path rawLimit
    if Convert.ToHexString(SHA256.HashData bytes).ToLowerInvariant() <> hash.GetString() then failRaw "raw-hash-mismatch"
    let text =
        try UTF8Encoding(false, true).GetString bytes
        with :? DecoderFallbackException -> failRaw "raw-invalid-jsonl"
    let text = if text.Length > 0 && text[0] = '\uFEFF' then text.Substring(1) else text
    if not (text.EndsWith("\n", StringComparison.Ordinal)) then failRaw "raw-invalid-jsonl"
    let lines = text.Substring(0, text.Length - 1).Split('\n')
    if lines.Length < 2 then failRaw "raw-header-mismatch"
    let docs =
        try lines |> Array.map (fun line -> JsonDocument.Parse(line, JsonDocumentOptions(MaxDepth = 8192)))
        with :? JsonException -> failRaw "raw-invalid-jsonl"
    try
        let head = docs[0].RootElement
        if (field head "type").GetString() <> "header" || (field head "planId").GetString() <> plan.GetString() || jsText (field head "runId") <> jsText run then failRaw "raw-header-mismatch"
        use header = withoutType head
        let sampleDocs = docs[1..] |> Array.map (fun doc ->
            if (field doc.RootElement "type").GetString() <> "sample" then failRaw "raw-invalid-sample"
            withoutType doc.RootElement)
        try
            let samples = sampleDocs |> Array.map (fun doc -> doc.RootElement)
            let canonical = encodeRaw header.RootElement samples
            if canonical <> bytes then failRaw "raw-noncanonical"
            "{\"header\":" + stringifyTree header.RootElement + ",\"samples\":[" + (samples |> Array.map stringifyTree |> String.concat ",") + "]}"
        finally for doc in sampleDocs do doc.Dispose()
    finally for doc in docs do doc.Dispose()

// GH-164 AC-6: keep the original process-evidence exclusions and their order.
// GH-190: the collector's source and browser check; not a full attempt validator.
let private collectorFixed (input: JsonElement) =
    let fixedPlan, data = field input "fixed", field input "data"
    if fixedPlan.ValueKind <> JsonValueKind.Object || data.ValueKind <> JsonValueKind.Object then invalidArg "input" "Expected objects"
    let source = field fixedPlan "source"
    let environment = field fixedPlan "environment"
    let browser = field environment "browser"
    if source.ValueKind <> JsonValueKind.Object || browser.ValueKind <> JsonValueKind.Object then invalidArg "fixed" "Expected objects"
    let strictEqual (a: JsonElement) (b: JsonElement) =
        if a.ValueKind <> b.ValueKind then false
        else
            match a.ValueKind with
            | JsonValueKind.String -> jsText a = jsText b
            | JsonValueKind.Number -> a.GetDouble() = b.GetDouble()
            | JsonValueKind.True | JsonValueKind.False | JsonValueKind.Null | JsonValueKind.Undefined -> true
            | _ -> false
    let clean = property "sourceClean" data
    if not (strictEqual (property "sourceCommit" data) (property "commit" source)) || clean.ValueKind <> JsonValueKind.True then
        quote "collector source does not match the fixed clean commit"
    elif not (strictEqual (property "browser" data) (property "value" browser)) then
        quote "collector browser does not match the fixed environment"
    else "null"

// GH-190: recompute the local collector problems after output identity checks.
let private collectorReasons (input: JsonElement) =
    let data = field input "data"
    let expected = field input "warmup"
    let metrics = field input "metrics"
    if data.ValueKind <> JsonValueKind.Object || expected.ValueKind <> JsonValueKind.Number || metrics.ValueKind <> JsonValueKind.Array then invalidArg "input" "Invalid collector input"
    let values = field data "metrics"
    if values.ValueKind <> JsonValueKind.Object then invalidArg "metrics" "Expected object"
    let reasons = ResizeArray<string>()
    let warmup = property "warmup" data
    if warmup.ValueKind <> JsonValueKind.Number || warmup.GetDouble() <> expected.GetDouble() then reasons.Add("warm-up count does not match the series")
    let fixedResult = collectorFixed input
    if fixedResult <> "null" then reasons.Add(decodeString fixedResult)
    if (property "replayPass" data).ValueKind <> JsonValueKind.True then reasons.Add("replay did not pass")
    if (property "hasPixels" data).ValueKind <> JsonValueKind.True then reasons.Add("no pixels drawn")
    for metric in metrics.EnumerateArray() do
        if metric.ValueKind <> JsonValueKind.String then invalidArg "metrics" "Expected metric names"
        let name = jsText metric
        let value = property name values
        if value.ValueKind <> JsonValueKind.Number || not (Double.IsFinite(value.GetDouble())) || value.GetDouble() < 0. then reasons.Add("no valid " + name)
    "[" + (reasons |> Seq.map quote |> String.concat ",") + "]"

let private truthy (value: JsonElement) =
    match value.ValueKind with
    | JsonValueKind.Undefined | JsonValueKind.Null | JsonValueKind.False -> false
    | JsonValueKind.String -> (jsText value).Length > 0
    | JsonValueKind.Number -> value.GetDouble() <> 0.
    | _ -> true

let rec private jsString (value: JsonElement) =
    match value.ValueKind with
    | JsonValueKind.Undefined -> "undefined"
    | JsonValueKind.Null -> "null"
    | JsonValueKind.String -> jsText value
    | JsonValueKind.True -> "true"
    | JsonValueKind.False -> "false"
    | JsonValueKind.Number ->
        let n = value.GetDouble()
        if Double.IsPositiveInfinity n then "Infinity"
        elif Double.IsNegativeInfinity n then "-Infinity"
        else number n
    | JsonValueKind.Array ->
        value.EnumerateArray() |> Seq.map (fun item -> if item.ValueKind = JsonValueKind.Null then "" else jsString item) |> String.concat ","
    | JsonValueKind.Object ->
        if (property "toString" value).ValueKind <> JsonValueKind.Undefined then invalidArg "value" "Object cannot be converted to a primitive"
        "[object Object]"
    | _ -> "[object Object]"

// GH-190: the shared three-group source provenance predicate.
let private wrapperProvenance (input: JsonElement) =
    let records = field input "records"
    if records.ValueKind <> JsonValueKind.Array || records.GetArrayLength() <> 3 then invalidArg "records" "Expected three groups"
    let items = records.EnumerateArray() |> Seq.toArray
    let groupNames = [| "pass-off"; "pass-on"; "manual-optimized" |]
    let group item = let x = property "group" item in if x.ValueKind = JsonValueKind.String then jsText x else ""
    if items |> Array.exists (fun x -> x.ValueKind <> JsonValueKind.Object) then invalidArg "records" "Expected objects"
    if groupNames |> Array.exists (fun name -> (items |> Array.filter (fun x -> group x = name) |> Array.length) <> 1) then invalidArg "groups" "Expected three distinct groups"
    let baseline = items |> Array.find (fun x -> group x = "pass-off")
    let commit = property "sourceCommit" baseline
    let commitText = if commit.ValueKind = JsonValueKind.Null || commit.ValueKind = JsonValueKind.Undefined then "" else jsString commit
    let pattern n = "\\A[a-f0-9]{" + string n + "}\\z"
    let matches n (text: string) = System.Text.RegularExpressions.Regex.IsMatch(text, pattern n)
    let hashKeys = [| "artifactSha256"; "fixtureSha256"; "replaySha256" |]
    let baselineHash key = let v = property key baseline in v.ValueKind = JsonValueKind.String && matches 64 (jsText v)
    let equalString (a: JsonElement) (b: JsonElement) = a.ValueKind = JsonValueKind.String && b.ValueKind = JsonValueKind.String && jsText a = jsText b
    let valid = (matches 40 commitText || matches 64 commitText) && Array.forall baselineHash hashKeys &&
                (items |> Array.forall (fun item ->
                    let switch = property "flattenStaticWrappers" item
                    let switchMatches = match group item with "pass-off" -> switch.ValueKind = JsonValueKind.False | "pass-on" -> switch.ValueKind = JsonValueKind.True | _ -> switch.ValueKind = JsonValueKind.Null
                    (property "sourceClean" item).ValueKind = JsonValueKind.True && equalString (property "sourceCommit" item) commit && switchMatches &&
                    (hashKeys |> Array.forall (fun key -> equalString (property key item) (property key baseline)))))
    if valid then "true\n" else "false\n"

// GH-190: the shared three-group input cost check and summary.
let private wrapperInputCost (input: JsonElement) =
    let values = field input "records"
    if values.ValueKind <> JsonValueKind.Array || values.GetArrayLength() <> 3 then invalidArg "records" "Expected three groups"
    let records = values.EnumerateArray() |> Seq.toArray
    if records |> Array.exists (fun x -> x.ValueKind <> JsonValueKind.Object) then invalidArg "records" "Expected objects"
    let group item = let v = property "group" item in if v.ValueKind = JsonValueKind.String then jsText v else ""
    let groups = [| "pass-off"; "pass-on"; "manual-optimized" |]
    if groups |> Array.exists (fun name -> (records |> Array.filter (fun x -> group x = name) |> Array.length) <> 1) then invalidArg "groups" "Expected three distinct groups"
    let keys = [| "read-ms"; "parse-ms" |]
    let nested section key item = property key (property section item)
    let numeric (v: JsonElement) = if v.ValueKind = JsonValueKind.Number && Double.IsFinite(v.GetDouble()) then Some (v.GetDouble()) else None
    let checkRecord item =
        (keys |> Array.forall (fun key -> (nested "missing" key item).ValueKind = JsonValueKind.Undefined)) &&
        if group item = "manual-optimized" then
            keys |> Array.forall (fun key ->
                let reason = nested "notApplicable" key item
                (nested "metrics" key item).ValueKind = JsonValueKind.Undefined && reason.ValueKind = JsonValueKind.String && (jsText reason).Length > 0)
        else keys |> Array.forall (fun key -> match numeric (nested "metrics" key item) with Some value -> value >= 0. | None -> false)
    let summary item =
        let metric key = numeric (nested "metrics" key item)
        let read, parse, prepare = metric "read-ms", metric "parse-ms", metric "prepare-ms"
        let excluded = keys |> Array.filter (fun key -> (nested "notApplicable" key item).ValueKind = JsonValueKind.String)
        let value = function Some n -> number n | None -> "null"
        let add key v = if Array.contains key excluded then 0. else Option.defaultValue Double.NaN v
        let total = match prepare with Some n -> number (n + add "read-ms" read + add "parse-ms" parse) | None -> "null"
        quote (group item) + ":{\"read-ms\":" + value read + ",\"parse-ms\":" + value parse + ",\"prepare-with-input-ms\":" + total +
        (if excluded.Length = 0 then "" else ",\"notApplicable\":[" + (excluded |> Array.map quote |> String.concat ",") + "]") + "}"
    "{\"check\":" + (if records |> Array.forall checkRecord then "true" else "false") + ",\"inputCosts\":{" + (records |> Array.map summary |> String.concat ",") + "}}\n"

// GH-190: wrapper observations independently of the verdict and process-state checks.
let private wrapperObservations (input: JsonElement) =
    let values = field input "records"
    if values.ValueKind <> JsonValueKind.Array || values.GetArrayLength() <> 3 then invalidArg "records" "Expected three groups"
    let records = values.EnumerateArray() |> Seq.toArray
    if records |> Array.exists (fun x -> x.ValueKind <> JsonValueKind.Object) then invalidArg "records" "Expected objects"
    let group item = let v = property "group" item in if v.ValueKind = JsonValueKind.String then jsText v else ""
    let groups = [| "pass-off"; "pass-on"; "manual-optimized" |]
    if groups |> Array.exists (fun name -> (records |> Array.filter (fun x -> group x = name) |> Array.length) <> 1) then invalidArg "groups" "Expected three distinct groups"
    let baseline = records |> Array.find (fun x -> group x = "pass-off")
    let sameString (a: JsonElement) (b: JsonElement) = a.ValueKind = JsonValueKind.String && b.ValueKind = JsonValueKind.String && jsText a = jsText b
    let frame = property "frameSha256" baseline
    let frameText = jsString frame
    let frameCheck = System.Text.RegularExpressions.Regex.IsMatch(frameText, "\\A[a-f0-9]{64}\\z") && (records |> Array.forall (fun x -> (property "hasPixels" x).ValueKind = JsonValueKind.True && sameString (property "frameSha256" x) frame))
    let events = property "events" baseline
    let eventsCheck = events.ValueKind = JsonValueKind.Array && events.GetArrayLength() > 0 && (records |> Array.forall (fun x -> let v = property "events" x in v.ValueKind <> JsonValueKind.Undefined && stringifyTree v = stringifyTree events))
    let hiddenCheck = records |> Array.forall (fun x -> (property "visibleAfterHide" x).ValueKind = JsonValueKind.False)
    let replayCheck = records |> Array.forall (fun x -> (property "replayPass" x).ValueKind = JsonValueKind.True)
    let prepare = property "prepareStart" baseline
    let intervalsCheck = prepare.ValueKind = JsonValueKind.String && (records |> Array.forall (fun x -> sameString (property "prepareStart" x) prepare))
    let initial = property "initial" (property "logical" baseline)
    let hidden = property "hidden" (property "logical" baseline)
    let logicalCheck =
        initial.ValueKind = JsonValueKind.Array && initial.GetArrayLength() > 0 && hidden.ValueKind = JsonValueKind.Array && hidden.GetArrayLength() = initial.GetArrayLength() &&
        (hidden.EnumerateArray() |> Seq.forall (fun x -> if x.ValueKind = JsonValueKind.Null then invalidArg "logical" "Null hidden item" else (property "visible" x).ValueKind = JsonValueKind.False)) &&
        (records |> Array.forall (fun x ->
            let logical = property "logical" x
            let a, b = property "initial" logical, property "hidden" logical
            a.ValueKind <> JsonValueKind.Undefined && b.ValueKind <> JsonValueKind.Undefined && stringifyTree a = stringifyTree initial && stringifyTree b = stringifyTree hidden))
    let boolean x = if x then "true" else "false"
    "{\"frame\":" + boolean frameCheck + ",\"events\":" + boolean eventsCheck + ",\"hidden\":" + boolean hiddenCheck + ",\"replay\":" + boolean replayCheck + ",\"intervals\":" + boolean intervalsCheck + ",\"logical\":" + boolean logicalCheck + "}\n"

// GH-190: focus and asset applicability checks independently of the wrapper verdict.
let private wrapperApplicability (input: JsonElement) =
    let values = field input "records"
    if values.ValueKind <> JsonValueKind.Array || values.GetArrayLength() <> 3 then invalidArg "records" "Expected three groups"
    let records = values.EnumerateArray() |> Seq.toArray
    if records |> Array.exists (fun x -> x.ValueKind <> JsonValueKind.Object) then invalidArg "records" "Expected objects"
    let group item = let v = property "group" item in if v.ValueKind = JsonValueKind.String then jsText v else ""
    let groups = [| "pass-off"; "pass-on"; "manual-optimized" |]
    if groups |> Array.exists (fun name -> (records |> Array.filter (fun x -> group x = name) |> Array.length) <> 1) then invalidArg "groups" "Expected three distinct groups"
    let unverifiedHas (name: string) item =
        let value = property "unverified" item
        match value.ValueKind with
        | JsonValueKind.Null | JsonValueKind.Undefined -> false
        | JsonValueKind.String -> (jsText value).Contains(name, StringComparison.Ordinal)
        | JsonValueKind.Array -> value.EnumerateArray() |> Seq.exists (fun x -> x.ValueKind = JsonValueKind.String && jsText x = name)
        | _ -> invalidArg "unverified" "Expected an array or string"
    let checkedOrUnverified name recorded check =
        let count = records |> Array.filter recorded |> Array.length
        if count = records.Length then if check() then "true" else "false"
        elif count = 0 && (records |> Array.forall (unverifiedHas name)) then "null"
        else "false"
    let notApplicable key item = property key (property "notApplicable" item)
    let focus = checkedOrUnverified "focus" (fun item -> (notApplicable "focus" item).ValueKind = JsonValueKind.String) (fun () -> true)
    let hostPresent item = (property "hostFocus" item).ValueKind <> JsonValueKind.Undefined
    let hostCount = records |> Array.filter hostPresent |> Array.length
    let host =
        if hostCount = 0 then "null"
        elif hostCount <> records.Length then "false"
        elif records |> Array.forall (fun item ->
            let probe = property "hostFocus" item
            let forward, backward = property "forward" probe, property "backward" probe
            (property "canvasAttached" probe).ValueKind = JsonValueKind.True && forward.ValueKind = JsonValueKind.String && jsText forward = "gh51-after" && backward.ValueKind = JsonValueKind.String && jsText backward = "gh51-before") then "true"
        else "false"
    let hasAssets item = (property "assets" item).ValueKind <> JsonValueKind.Undefined || (notApplicable "asset-fallback" item).ValueKind = JsonValueKind.String
    let assets = checkedOrUnverified "asset-fallback" hasAssets (fun () -> records |> Array.forall (fun item ->
        let references = property "references" (property "assets" item)
        references.ValueKind = JsonValueKind.Array && references.GetArrayLength() = 0 && (notApplicable "asset-fallback" item).ValueKind = JsonValueKind.String))
    "{\"focus\":" + focus + ",\"hostFocus\":" + host + ",\"assets\":" + assets + "}\n"

// GH-190: the wrapper identity check, independent of overall verdict.
let private wrapperIdentity (input: JsonElement) =
    let values = field input "records"
    if values.ValueKind <> JsonValueKind.Array || values.GetArrayLength() <> 3 then invalidArg "records" "Expected three groups"
    let records = values.EnumerateArray() |> Seq.toArray
    if records |> Array.exists (fun x -> x.ValueKind <> JsonValueKind.Object) then invalidArg "records" "Expected objects"
    let group item = let v = property "group" item in if v.ValueKind = JsonValueKind.String then jsText v else ""
    let groups = [| "pass-off"; "pass-on"; "manual-optimized" |]
    if groups |> Array.exists (fun name -> (records |> Array.filter (fun x -> group x = name) |> Array.length) <> 1) then invalidArg "groups" "Expected three distinct groups"
    let wrappers item = property "wrappers" (property "logical" item)
    let present = records |> Array.filter (fun x -> (wrappers x).ValueKind <> JsonValueKind.Undefined) |> Array.length
    let items = [| "non-drawn-wrapper-identity"; "non-drawn-wrapper-sibling-order"; "non-drawn-wrapper-geometry-and-clip" |]
    let contains (name: string) item =
        let value = property "unverified" item
        match value.ValueKind with
        | JsonValueKind.Null | JsonValueKind.Undefined -> false
        | JsonValueKind.String -> (jsText value).Contains(name, StringComparison.Ordinal)
        | JsonValueKind.Array -> value.EnumerateArray() |> Seq.exists (fun x -> x.ValueKind = JsonValueKind.String && jsText x = name)
        | _ -> invalidArg "unverified" "Expected an array or string"
    if present = 0 then
        if records |> Array.forall (fun x -> items |> Array.forall (fun name -> contains name x)) then "null\n" else "false\n"
    elif present <> records.Length then "false\n"
    else
        let morph = records |> Array.filter (fun x -> group x <> "manual-optimized")
        let manual = records |> Array.find (fun x -> group x = "manual-optimized")
        let off, on = wrappers morph[0], wrappers morph[1]
        let initial, hidden = property "initial" off, property "hidden" off
        let visible kind (x: JsonElement) = if x.ValueKind = JsonValueKind.Null then invalidArg "wrappers" "Null wrapper" else (property "visible" x).ValueKind = kind
        let noDifference item =
            let differences = property "featureDifferences" item
            differences.ValueKind = JsonValueKind.Array && not (differences.EnumerateArray() |> Seq.exists (fun x ->
                let feature = property "feature" x
                (feature.ValueKind = JsonValueKind.String && jsText feature = "non-drawn-wrapper-lookup") || (x.ValueKind = JsonValueKind.String && jsText x = "non-drawn-wrapper-lookup")))
        let ok = initial.ValueKind = JsonValueKind.Array && initial.GetArrayLength() > 0 && hidden.ValueKind = JsonValueKind.Array && hidden.GetArrayLength() = initial.GetArrayLength() &&
                 (initial.EnumerateArray() |> Seq.exists (visible JsonValueKind.True)) && (hidden.EnumerateArray() |> Seq.forall (visible JsonValueKind.False)) &&
                 on.ValueKind <> JsonValueKind.Undefined && stringifyTree on = stringifyTree off && (wrappers manual).ValueKind = JsonValueKind.Null &&
                 let differences = property "featureDifferences" manual
                 differences.ValueKind <> JsonValueKind.Undefined && stringifyTree differences = "[{\"feature\":\"non-drawn-wrapper-lookup\",\"status\":\"unsupported\"}]" &&
                 (morph |> Array.forall noDifference)
        if ok then "true\n" else "false\n"

// GH-190: wrapper verdict for JSON records with string-valued unverified items.
let private wrapperVerdict (input: JsonElement) =
    let checks, records = field input "checks", field input "records"
    if checks.ValueKind <> JsonValueKind.Object || records.ValueKind <> JsonValueKind.Array then invalidArg "input" "Expected checks object and records array"
    let cleared = property "cleared" input
    let clearedItems = System.Collections.Generic.HashSet<string>(StringComparer.Ordinal)
    if cleared.ValueKind <> JsonValueKind.Undefined then
        if cleared.ValueKind <> JsonValueKind.Array then invalidArg "cleared" "Expected an array"
        for x in cleared.EnumerateArray() do
            if x.ValueKind <> JsonValueKind.String then invalidArg "cleared" "Expected strings"
            clearedItems.Add(jsText x) |> ignore
    let items = System.Collections.Generic.HashSet<string>(StringComparer.Ordinal)
    let add (x: JsonElement) =
        if x.ValueKind <> JsonValueKind.String then invalidArg "unverified" "Expected strings"
        let value = jsText x
        if not (clearedItems.Contains value) then items.Add(value) |> ignore
    for record in records.EnumerateArray() do
        if record.ValueKind <> JsonValueKind.Object then invalidArg "records" "Expected objects"
        let unverified = property "unverified" record
        match unverified.ValueKind with
        | JsonValueKind.Null | JsonValueKind.Undefined -> if not (clearedItems.Contains "unspecified") then items.Add("unspecified") |> ignore
        | JsonValueKind.Array -> for x in unverified.EnumerateArray() do add x
        | JsonValueKind.String -> add unverified
        | _ -> invalidArg "unverified" "Expected strings"
    let sorted = items |> Seq.toArray
    Array.Sort(sorted, StringComparer.Ordinal)
    let kinds = objectEntries checks |> Array.map (fun (name,_) -> (property name checks).ValueKind)
    let status = if kinds |> Array.exists (fun kind -> kind <> JsonValueKind.True && kind <> JsonValueKind.Null) then "fail" elif sorted.Length > 0 || Array.contains JsonValueKind.Null kinds then "defer" else "pass"
    "{\"unverified\":[" + (sorted |> Array.map quote |> String.concat ",") + "],\"status\":" + quote status + "}\n"

// GH-190: process state and cleanup classification before collector decoding.
// GH-190: null denotes a collector that did not produce valid decoded data.
let private formalFrameMismatch (input: JsonElement) =
    let values = field input "outputs"
    if values.ValueKind <> JsonValueKind.Array || values.GetArrayLength() <> 3 then invalidArg "outputs" "Expected three outputs"
    let items = values.EnumerateArray() |> Seq.toArray
    if items |> Array.exists (fun x -> x.ValueKind <> JsonValueKind.Object && x.ValueKind <> JsonValueKind.Null) then invalidArg "outputs" "Expected objects or null"
    if items |> Array.exists (fun x -> x.ValueKind = JsonValueKind.Null) then false
    else
        let frames = items |> Array.map (property "frameSha256")
        if frames |> Array.exists (fun x -> x.ValueKind <> JsonValueKind.String) then true
        else
            let hashes = frames |> Array.map jsText
            not (validHash hashes[0] && (hashes |> Array.forall ((=) hashes[0])))

// GH-190: compare post-attempt isolation and fixed files, then select stop precedence.
let private formalEnvironmentState (input: JsonElement) =
    let fixedPlan = property "fixed" input
    let fixedAfter = property "fixedAfter" input
    let isolationAfter = property "isolationAfter" input
    let cleanup = field input "cleanupUnconfirmed"
    if cleanup.ValueKind <> JsonValueKind.True && cleanup.ValueKind <> JsonValueKind.False then invalidArg "cleanupUnconfirmed" "Expected boolean"
    let isText expected (value: JsonElement) = value.ValueKind = JsonValueKind.String && jsText value = expected
    let reasons = ResizeArray<string>()
    if not (isText "unchanged" isolationAfter) then reasons.Add("isolation " + jsString isolationAfter)
    if truthy fixedPlan && not (truthy fixedAfter) then reasons.Add("fixed files not rechecked")
    let changed =
        truthy fixedAfter &&
        not (isText "clean" (property "source" fixedAfter) && isText "unchanged" (property "inputs" fixedAfter) && isText "unchanged" (property "external" fixedAfter))
    if changed then reasons.Add("fixed source, inputs or external files changed")
    let stop = if cleanup.ValueKind = JsonValueKind.True then Some "process cleanup not confirmed" elif changed then Some "fixed source, inputs or external files changed" else None
    "{\"invalidReasons\":[" + (reasons |> Seq.map quote |> String.concat ",") + "],\"stop\":" + (stop |> Option.map quote |> Option.defaultValue "null") + "}"

let private formalProcessState (input: JsonElement) =
    let record, isolation = field input "record", field input "isolation"
    if record.ValueKind <> JsonValueKind.Object || isolation.ValueKind <> JsonValueKind.Object then invalidArg "input" "Expected objects"
    let status, cleanup, methodValue = property "status" record, property "treeCleanup" record, property "method" isolation
    let isString (expected: string) (value: JsonElement) = value.ValueKind = JsonValueKind.String && jsText value = expected
    let unconfirmed =
        isString "not-run" status || isString "unverified" cleanup ||
        (if isString "windows-job" methodValue then not (isString "confirmed" cleanup || isString "not-started" cleanup)
         else isString "exit-failed" status)
    let reason, kind =
        if isString "not-run" status then
            let code = property "errorCode" record
            let value = if code.ValueKind = JsonValueKind.Undefined || code.ValueKind = JsonValueKind.Null then "unknown" else jsString code
            Some ("not run (" + value + ")"), "missing"
        elif not (isString "ok" status) then
            Some ("process " + jsString status + (if unconfirmed then ", cleanup not confirmed" else "")), "failed"
        elif unconfirmed then Some "process cleanup not confirmed", "failed"
        else None, "ok"
    "{\"cleanupUnconfirmed\":" + (if unconfirmed then "true" else "false") + ",\"reason\":" + (reason |> Option.map quote |> Option.defaultValue "null") + ",\"kind\":" + quote kind + "}"

let private blockProblems (evidence: JsonElement) =
    if evidence.ValueKind = JsonValueKind.Null then invalidArg "evidence" "Expected evidence"
    let problems = ResizeArray<string>()
    let prop name = property name evidence
    if (prop "processesComplete").ValueKind <> JsonValueKind.True then problems.Add("processesComplete is false")
    let isolation = prop "isolationAfter"
    if isolation.ValueKind <> JsonValueKind.String || jsText isolation <> "unchanged" then
        let text = if isolation.ValueKind = JsonValueKind.Null || isolation.ValueKind = JsonValueKind.Undefined then "not rechecked" else jsString isolation
        problems.Add("isolation " + text)
    let fixedSection = prop "fixed"
    let after = property "after" fixedSection
    if (property "applied" fixedSection).ValueKind <> JsonValueKind.True || not (truthy after) then problems.Add("fixed section not applied")
    else
        for name, expected, label in ["source", "clean", "source"; "inputs", "unchanged", "inputs"; "external", "unchanged", "external files"] do
            let value = property name after
            if value.ValueKind <> JsonValueKind.String || jsText value <> expected then problems.Add(label + " " + jsString value)
    if (property "authenticated" (prop "registration")).ValueKind <> JsonValueKind.True then problems.Add("registration not authenticated")
    "[" + (problems |> Seq.map quote |> String.concat ",") + "]\n"

// GH-164 AC-6: classify each planned warm-pilot block in the original order.
let private warmBlockStatus (input: JsonElement) =
    let plan = field input "plan"
    let blocks = field input "blocks"
    let rules = field plan "rules"
    let warmupValue = field plan "warmup"
    let attemptsValue = property "attempts" (field plan "summary")
    let positiveInt (value: JsonElement) =
        if value.ValueKind <> JsonValueKind.Number then invalidArg "plan" "Invalid count"
        let n = value.GetDouble()
        if not (Double.IsFinite n) || n < 1. || n > float Int32.MaxValue || Math.Truncate n <> n then invalidArg "plan" "Invalid count"
        int n
    let warmup = positiveInt warmupValue
    let attempts = positiveInt attemptsValue
    let policy = property "warmupPolicy" rules
    if policy.ValueKind <> JsonValueKind.Undefined && positiveInt policy > warmup then invalidArg "policy" "Invalid warmup policy"
    let name (value: JsonElement) =
        if value.ValueKind <> JsonValueKind.String then invalidArg "name" "Expected a string"
        jsText value
    let groups = (field plan "groups").EnumerateArray() |> Seq.map name |> Seq.toArray
    let judged = Array.append [| name (field rules "primary") |] ((field rules "guards").EnumerateArray() |> Seq.map (fun x -> name (field x "metric")) |> Seq.toArray)
    if blocks.ValueKind <> JsonValueKind.Array || blocks.GetArrayLength() = 0 then invalidArg "blocks" "No blocks"
    let byIndex = System.Collections.Generic.Dictionary<int, JsonElement>()
    for block in blocks.EnumerateArray() do
        let blockValue = field block "block"
        if blockValue.ValueKind <> JsonValueKind.Number then invalidArg "block" "Invalid block index"
        let rawIndex = blockValue.GetDouble()
        if not (Double.IsFinite rawIndex) || rawIndex < 0. || rawIndex >= float attempts || Math.Truncate rawIndex <> rawIndex then invalidArg "block" "Invalid block index"
        let index = int rawIndex
        if byIndex.ContainsKey index then invalidArg "block" "Invalid block index"
        if (field block "problems").ValueKind <> JsonValueKind.Array then invalidArg "problems" "Invalid problems"
        byIndex.Add(index, block)
    let statuses = ResizeArray<string>()
    for index in 0 .. attempts - 1 do
        let reasons = ResizeArray<string>()
        match byIndex.TryGetValue index with
        | false, _ -> reasons.Add(quote "no block record")
        | true, block ->
            for problem in (field block "problems").EnumerateArray() do reasons.Add(stringifyTree problem)
            for group in groups do
                let output = property group (property "outputs" block)
                if not (truthy output) then reasons.Add(quote (group + ": no output"))
                else
                    let count = property "warmup" output
                    if count.ValueKind <> JsonValueKind.Number || count.GetDouble() <> float warmup then
                        reasons.Add(quote (group + ": warm-up count " + jsString count + " does not match the plan"))
                    else
                        let trace = property "warmupTrace" output
                        if trace.ValueKind <> JsonValueKind.Array || trace.GetArrayLength() <> warmup then
                            reasons.Add(quote (group + ": warm-up trace does not match the plan"))
                        else
                            let mutable bad = None
                            let mutable i = 0
                            let mutable finished = false
                            while not finished && Option.isNone bad do
                                let mutable j = 0
                                while j < judged.Length && Option.isNone bad do
                                    let metric = judged[j]
                                    let row = if i < warmup then trace[i] else property "metrics" output
                                    let value = property metric row
                                    if value.ValueKind <> JsonValueKind.Number || not (Double.IsFinite(value.GetDouble())) || value.GetDouble() < 0. then bad <- Some (i, metric)
                                    j <- j + 1
                                if i = warmup then finished <- true else i <- i + 1
                            match bad with
                            | Some (i, metric) -> reasons.Add(quote (group + ": no valid " + metric + " at iteration " + string i))
                            | None -> ()
        statuses.Add("{\"block\":" + string index + ",\"usable\":" + (if reasons.Count = 0 then "true" else "false") + ",\"reasons\":[" + String.concat "," reasons + "]}")
    "[" + String.concat "," statuses + "]\n"

// GH-164 AC-6: reproduce the warm report's primary and guard comparison fields.
let private warmComparison (input: JsonElement) =
    let requiredString name value =
        let item = field value name
        if item.ValueKind <> JsonValueKind.String then invalidArg name "Expected string"
        jsText item
    let rules = field input "rules"
    let target = (field rules "validTarget").GetDouble()
    let floor = (field rules "floorMs").GetDouble()
    let gainShare = (field rules "gainShare").GetDouble()
    let guardShare = (field rules "guardShare").GetDouble()
    if not (Double.IsFinite target && Double.IsFinite floor && Double.IsFinite gainShare && Double.IsFinite guardShare) || target <= 0. || floor < 0. || gainShare < 0. || guardShare < 0. then invalidArg "rules" "Invalid rules"
    let values name item =
        (field item name).EnumerateArray() |> Seq.map (fun x ->
            if x.ValueKind <> JsonValueKind.Number then invalidArg name "Invalid value"
            let n = x.GetDouble()
            if not (Double.IsFinite n) || n < 0. then invalidArg name "Invalid value"
            n) |> Seq.toArray
    let paired item =
        let baseline = values "baseline" item
        let candidate = values "candidate" item
        if baseline.Length = 0 || baseline.Length <> candidate.Length then invalidArg "values" "Invalid pairs"
        baseline, candidate
    let percentile p (xs: double array) =
        if xs.Length = 0 then None
        else
            let sorted = Array.sort xs
            Some sorted[int (Math.Ceiling(p * float sorted.Length)) - 1]
    let median xs = percentile 0.5 xs |> Option.get
    let jsonOption = function Some n -> number n | None -> "null"
    let stats xs = "{\"n\":" + string (Array.length xs) + ",\"p50\":" + jsonOption (percentile 0.5 xs) + ",\"p95\":" + jsonOption (percentile 0.95 xs) + "}"
    let sd xs = let center = median xs in 1.4826 * median (xs |> Array.map (fun x -> abs (x - center)))
    let ceil3 x = Math.Ceiling(x * 1000. - 1e-9) / 1000.
    let noise xs = ceil3 (max floor (2. * 1.2533 * sd xs / sqrt target))
    let primary = field input "primary"
    let baseline, candidate = paired primary
    let gains = Array.map2 (-) baseline candidate
    let primaryNoise = noise gains
    let bp50 = median baseline
    let primaryText = "{\"metric\":" + quote (requiredString "primary" rules) + ",\"n\":" + string gains.Length + ",\"difference\":" + stats gains + ",\"robustSd\":" + number (sd gains) + ",\"noise\":" + number primaryNoise + ",\"minimumGain\":" + number (ceil3 (max primaryNoise (gainShare * bp50))) + ",\"maxRegression\":" + number primaryNoise + ",\"baselineP50\":" + number bp50 + "}"
    let guardRules = (field rules "guards").EnumerateArray() |> Seq.toArray
    let guardInputs = (field input "guards").EnumerateArray() |> Seq.toArray
    if guardRules.Length <> guardInputs.Length then invalidArg "guards" "Invalid guards"
    let guards = Array.map2 (fun rule item ->
        let b, c = paired item
        if b.Length <> baseline.Length then invalidArg "guards" "Invalid guard pairs"
        let regressions = Array.map2 (fun x y -> y - x) b c
        let n = noise regressions
        let p50 = median b
        let cap = ceil3 (max n (guardShare * p50))
        let sorted = Array.sort regressions
        let withoutTop = sorted[0 .. sorted.Length - 2]
        let sensitivity = match percentile 0.95 regressions, percentile 0.95 withoutTop with Some x, Some y -> Some (x - y) | _ -> None
        let statistic = requiredString "statistic" rule
        if statistic <> "p50" && statistic <> "p95" then invalidArg "statistic" "Invalid statistic"
        let recommended = if statistic = "p95" && (Option.isNone sensitivity || Option.get sensitivity > cap) then "p50" else statistic
        "{\"metric\":" + quote (requiredString "metric" rule) + ",\"statistic\":" + quote statistic + ",\"n\":" + string regressions.Length + ",\"regression\":" + stats regressions + ",\"robustSd\":" + number (sd regressions) + ",\"noise\":" + number n + ",\"maxRegression\":" + number cap + ",\"baselineP50\":" + number p50 + ",\"p95Sensitivity\":" + jsonOption sensitivity + ",\"recommendedStatistic\":" + quote recommended + "}") guardRules guardInputs
    "{\"baseline\":" + quote (requiredString "baseline" input) + ",\"candidate\":" + quote (requiredString "candidate" input) + ",\"primary\":" + primaryText + ",\"guards\":[" + String.concat "," guards + "]}\n"

// GH-164 AC-6: reproduce warm-pilot iteration summaries and settling decisions.
let private warmSettle (input: JsonElement) =
    let plan = field input "plan"
    let rules = field plan "rules"
    let boundedCount name (value: JsonElement) =
        if value.ValueKind <> JsonValueKind.Number then invalidArg name "Invalid count"
        let n = value.GetDouble()
        if not (Double.IsFinite n) || n < 1. || n > 4096. || Math.Truncate n <> n then invalidArg name "Invalid count"
        int n
    let warmup = boundedCount "warmup" (field plan "warmup")
    let _attempts = boundedCount "attempts" (field (field plan "summary") "attempts")
    let str (value: JsonElement) =
        if value.ValueKind <> JsonValueKind.String then invalidArg "name" "Expected string"
        jsText value
    let groups = (field plan "groups").EnumerateArray() |> Seq.map str |> Seq.toArray
    let judged = Array.append [| str (field rules "primary") |] ((field rules "guards").EnumerateArray() |> Seq.map (fun g -> str (field g "metric")) |> Seq.toArray)
    let finiteRule name =
        let n = (field rules name).GetDouble()
        if not (Double.IsFinite n) || n < 0. then invalidArg name "Invalid rule"
        n
    let floor = finiteRule "floorMs"
    let share = finiteRule "warmupShare"
    let trend = finiteRule "trendShare"
    let tailCountValue = finiteRule "tailIterations"
    if tailCountValue < 1. || tailCountValue > float Int32.MaxValue || Math.Truncate tailCountValue <> tailCountValue then invalidArg "tailIterations" "Invalid tail count"
    let trendFloorValue = property "trendFloorMs" rules
    let trendFloor = if trendFloorValue.ValueKind = JsonValueKind.Undefined || trendFloorValue.ValueKind = JsonValueKind.Null then 0. else finiteRule "trendFloorMs"
    let policyValue = property "warmupPolicy" rules
    let policy = if policyValue.ValueKind = JsonValueKind.Undefined then None else Some (int (policyValue.GetDouble()))
    use statuses = JsonDocument.Parse(warmBlockStatus input, JsonDocumentOptions(MaxDepth = 256))
    let usableIndices = statuses.RootElement.EnumerateArray() |> Seq.filter (fun status -> (field status "usable").GetBoolean()) |> Seq.map (fun status -> (field status "block").GetInt32()) |> Set.ofSeq
    let usable = (field input "blocks").EnumerateArray() |> Seq.filter (fun block -> Set.contains (int ((field block "block").GetDouble())) usableIndices) |> Seq.sortBy (fun block -> int ((field block "block").GetDouble())) |> Seq.toArray
    if usable.Length = 0 then "{\"iterations\":null,\"settle\":null,\"warmup\":null}\n"
    else
        let value block group metric iteration =
            let output = field (field block "outputs") group
            let row = if iteration < warmup then (field output "warmupTrace")[iteration] else field output "metrics"
            (field row metric).GetDouble()
        let median (xs: double array) =
            let sorted = Array.sort xs
            sorted[int (Math.Ceiling(0.5 * float sorted.Length)) - 1]
        let stats (xs: double array) =
            let sorted = Array.sort xs
            "{\"n\":" + string xs.Length + ",\"p50\":" + number sorted[int (Math.Ceiling(0.5 * float sorted.Length)) - 1] + ",\"p95\":" + number sorted[int (Math.Ceiling(0.95 * float sorted.Length)) - 1] + "}"
        let tailStart = max 1 (warmup + 1 - int tailCountValue)
        let tailLength = warmup + 1 - tailStart
        let half = tailStart + tailLength / 2
        let mutable converged = true
        let details = System.Collections.Generic.Dictionary<string * string, double * double * bool * double array>()
        let iterations = ResizeArray<string>()
        let tails = ResizeArray<string>()
        for group in groups do
            let groupIterations = ResizeArray<string>()
            let groupTails = ResizeArray<string>()
            for metric in judged do
                let samples i = usable |> Array.map (fun block -> value block group metric i)
                let iterationsByIndex = [| for i in 0 .. warmup -> samples i |]
                let p50s = iterationsByIndex |> Array.map median
                groupIterations.Add(quote metric + ":[" + (iterationsByIndex |> Array.map stats |> String.concat ",") + "]")
                let pooled first last = [| for block in usable do for i in first .. last - 1 do yield value block group metric i |] |> median
                let p50 = pooled tailStart (warmup + 1)
                let tolerance = max floor (share * abs p50)
                let drift = if tailLength < 2 then 0. else abs (pooled half (warmup + 1) - pooled tailStart half)
                let limit = max trendFloor (trend * tolerance)
                let steady = drift <= limit
                converged <- converged && steady
                details[(group,metric)] <- (p50,tolerance,steady,p50s)
                groupTails.Add(quote metric + ":{\"p50\":" + number p50 + ",\"tolerance\":" + number tolerance + ",\"drift\":" + number drift + ",\"limit\":" + number limit + ",\"steady\":" + (if steady then "true" else "false") + "}")
            iterations.Add(quote group + ":{" + String.concat "," groupIterations + "}")
            tails.Add(quote group + ":{" + String.concat "," groupTails + "}")
        let mutable first = None
        let mutable i = 1
        while i < tailStart && Option.isNone first do
            let settled = groups |> Array.forall (fun group -> judged |> Array.forall (fun metric ->
                let p50,tolerance,_,p50s = details[(group,metric)]
                p50s[i..] |> Array.forall (fun v -> abs(v - p50) <= tolerance)))
            if settled then first <- Some i
            i <- i + 1
        let candidate = match policy with Some p -> Some p | None when converged -> first | None -> None
        let intOption = function Some x -> string x | None -> "null"
        let json = "{\"iterations\":{" + String.concat "," iterations + "},\"settle\":{\"tailStart\":" + string tailStart + ",\"converged\":" + (if converged then "true" else "false") + ",\"tail\":{" + String.concat "," tails + "},\"firstSettled\":" + intOption first + ",\"gating\":" + (if Option.isNone policy then "true" else "false") + "},\"warmup\":" + intOption candidate + "}"
        use doc = JsonDocument.Parse(json, JsonDocumentOptions(MaxDepth = 256))
        stringifyTree doc.RootElement + "\n"

// GH-164 AC-6: assemble the warm-pilot report from the independently checked parts.
let private warmReport (input: JsonElement) =
    let plan = field input "plan"
    let rules = field plan "rules"
    let warmup = int ((field plan "warmup").GetDouble())
    let attempts = int ((field (field plan "summary") "attempts").GetDouble())
    let nonnegative name =
        let n = (field rules name).GetDouble()
        if not (Double.IsFinite n) || n < 0. then invalidArg name "Invalid rule"
        n
    let target = nonnegative "validTarget"
    if target <= 0. then invalidArg "validTarget" "Invalid target"
    let margin = nonnegative "attemptMargin"
    let floor = nonnegative "maxAttemptsFloor"
    let cap = nonnegative "sideCostCapMs"
    use statusDoc = JsonDocument.Parse(warmBlockStatus input, JsonDocumentOptions(MaxDepth = 256))
    use settleDoc = JsonDocument.Parse(warmSettle input, JsonDocumentOptions(MaxDepth = 256))
    let status = statusDoc.RootElement
    let settled = settleDoc.RootElement
    let usableIndices = status.EnumerateArray() |> Seq.filter (fun x -> (field x "usable").GetBoolean()) |> Seq.map (fun x -> (field x "block").GetInt32()) |> Set.ofSeq
    let usable = (field input "blocks").EnumerateArray() |> Seq.filter (fun b -> Set.contains (int ((field b "block").GetDouble())) usableIndices) |> Seq.sortBy (fun b -> (field b "block").GetDouble()) |> Seq.toArray
    let invalidRate = float (attempts - usable.Length) / float attempts
    let maxAttempts = if invalidRate >= 0.5 then "null" else number (max floor (Math.Ceiling(target * margin / (1. - invalidRate))))
    let candidate = field settled "warmup"
    let candidates = "{\"warmup\":" + stringifyTree candidate + ",\"validTarget\":" + number target + ",\"maxAttempts\":" + maxAttempts + "}"
    let head = "{\"warmup\":" + string warmup + ",\"attempts\":" + string attempts + ",\"usableBlocks\":" + string usable.Length + ",\"invalidRate\":" + number invalidRate + ",\"rules\":" + stringifyTree rules + ",\"blockStatus\":" + stringifyTree status
    if usable.Length = 0 then head + ",\"iterations\":null,\"settle\":null,\"series\":null,\"candidates\":" + candidates + "}\n"
    else
        let name (v: JsonElement) = if v.ValueKind <> JsonValueKind.String then invalidArg "name" "Expected string" else jsText v
        let groups = (field plan "groups").EnumerateArray() |> Seq.map name |> Seq.toArray
        let primary = name (field rules "primary")
        let guardRules = (field rules "guards").EnumerateArray() |> Seq.toArray
        let comparisons = (field (field plan "summary") "comparisons").EnumerateArray() |> Seq.toArray
        let value (block: JsonElement) group iteration metric =
            let output = field (field block "outputs") group
            let row = if iteration < warmup then (field output "warmupTrace")[iteration] else field output "metrics"
            property metric row
        let numbers group iteration metric = usable |> Array.map (fun block -> (value block group iteration metric).GetDouble())
        let nums xs = "[" + (xs |> Array.map number |> String.concat ",") + "]"
        let pair b c = "{\"baseline\":" + nums b + ",\"candidate\":" + nums c + "}"
        let percentile p (xs: double array) = if xs.Length = 0 then "null" else let sorted = Array.sort xs in number sorted[int (Math.Ceiling(p * float sorted.Length)) - 1]
        let seriesAt iteration =
            let comparisonText = comparisons |> Array.map (fun comparison ->
                let baseline = name (field comparison "baseline")
                let candidate = name (field comparison "candidate")
                let getPair metric = pair (numbers baseline iteration metric) (numbers candidate iteration metric)
                let guardPairs = guardRules |> Array.map (fun guard -> getPair (name (field guard "metric")))
                let args = "{\"baseline\":" + quote baseline + ",\"candidate\":" + quote candidate + ",\"rules\":" + stringifyTree rules + ",\"primary\":" + getPair primary + ",\"guards\":[" + String.concat "," guardPairs + "]}"
                use doc = JsonDocument.Parse(args, JsonDocumentOptions(MaxDepth = 256))
                (warmComparison doc.RootElement).TrimEnd())
            let side = groups |> Array.choose (fun group ->
                let reads = usable |> Array.map (fun block -> value block group iteration "read-ms")
                let finite (x: JsonElement) = x.ValueKind = JsonValueKind.Number && Double.IsFinite(x.GetDouble())
                if not (reads |> Array.exists finite) then None
                else
                    // JavaScript adds null and booleans numerically; strings and objects produce non-numeric results.
                    let numeric (x: JsonElement) =
                        match x.ValueKind with
                        | JsonValueKind.Number -> x.GetDouble()
                        | JsonValueKind.Null | JsonValueKind.False -> 0.
                        | JsonValueKind.True -> 1.
                        | _ -> Double.NaN
                    let sums = usable |> Array.mapi (fun i block ->
                        let parsed = value block group iteration "parse-ms"
                        numeric reads[i] + numeric parsed) |> Array.filter Double.IsFinite
                    let p50 = percentile 0.5 sums
                    let within = sums.Length > 0 && (Array.sort sums)[int (Math.Ceiling(0.5 * float sums.Length)) - 1] <= cap
                    Some (quote group + ":{\"n\":" + string sums.Length + ",\"p50\":" + p50 + ",\"p95\":" + percentile 0.95 sums + ",\"cap\":" + number cap + ",\"withinCap\":" + (if within then "true" else "false") + "}"))
            "{\"iteration\":" + string iteration + ",\"comparisons\":[" + String.concat "," comparisonText + "],\"sideCost\":{" + String.concat "," side + "}}"
        let settledSeries = if candidate.ValueKind = JsonValueKind.Null then "null" else seriesAt (candidate.GetInt32())
        let json = head + ",\"iterations\":" + stringifyTree (field settled "iterations") + ",\"settle\":" + stringifyTree (field settled "settle") + ",\"series\":{\"cold\":" + seriesAt 0 + ",\"warm\":" + seriesAt warmup + ",\"settled\":" + settledSeries + "},\"candidates\":" + candidates + "}"
        use doc = JsonDocument.Parse(json, JsonDocumentOptions(MaxDepth = 256))
        stringifyTree doc.RootElement + "\n"

// GH-164 AC-6: summarize a fixed run and preserve whole-block exclusions.
let private pairedSummary (input: JsonElement) =
    let header = field input "header"
    let config = field input "config"
    let samples = field input "samples"
    let textField name value =
        let x = field value name
        if x.ValueKind <> JsonValueKind.String then invalidArg name "Expected string"
        jsText x
    let planId = textField "planId" header
    let runId = field header "runId"
    if not (validHash planId && nonempty runId) then invalidArg "header" "Invalid header"
    let groupValues = field config "groups"
    if groupValues.ValueKind <> JsonValueKind.Array then invalidArg "groups" "Invalid groups"
    let groups =
        groupValues.EnumerateArray()
        |> Seq.map (fun x ->
            if not (nonempty x) then invalidArg "groups" "Invalid group"
            let value = jsText x
            if jsWhitespace (value[0]) || jsWhitespace (value[value.Length - 1]) then invalidArg "groups" "Invalid group"
            value)
        |> Seq.toArray
    if groups.Length < 2 || groups.Length > 3 || (groups |> Array.distinct).Length <> groups.Length then invalidArg "groups" "Invalid groups"
    let baseline = textField "baseline" config
    let candidate = textField "candidate" config
    let direction = textField "direction" config
    if not (Array.contains baseline groups && Array.contains candidate groups) || baseline = candidate || not (Set.contains direction (set ["lower-is-better";"higher-is-better"])) then invalidArg "config" "Invalid comparison"
    let attemptValue = field config "attempts"
    if not (safeInteger attemptValue) || attemptValue.GetDouble() < 1. || attemptValue.GetDouble() > 100000. then invalidArg "attempts" "Invalid attempts"
    let attempts = int (attemptValue.GetDouble())
    let scope = field config "scope"
    let fields = [|"engine";"workload";"stage";"cache";"metric";"unit"|]
    for key in fields do if not (nonempty (field scope key)) then invalidArg "scope" "Invalid scope"
    if samples.ValueKind <> JsonValueKind.Array then invalidArg "samples" "Invalid samples"
    let permutations = [| for i in 0 .. groups.Length - 1 do
                              let rest = groups |> Array.mapi (fun j value -> j,value) |> Array.choose (fun (j,value) -> if i = j then None else Some value)
                              yield Array.append [|groups[i]|] rest
                              if rest.Length = 2 then yield Array.append [|groups[i]|] (Array.rev rest) |]
    let allowed = Set.ofList ["engine";"workload";"stage";"cache";"metric";"unit";"group";"block";"position";"order";"status";"value";"reason";"type"]
    let rows = System.Collections.Generic.Dictionary<int * string, JsonElement>()
    for sample in samples.EnumerateArray() do
        if sample.ValueKind <> JsonValueKind.Object || (objectEntries sample |> Array.exists (fun (name,_) -> not (allowed.Contains name))) then invalidArg "sample" "Invalid fields"
        for key in fields do
            let v = field sample key
            if v.ValueKind <> JsonValueKind.String || jsText v <> jsText (field scope key) then invalidArg "sample" "Scope mismatch"
        let typ = property "type" sample
        if typ.ValueKind <> JsonValueKind.Undefined && (typ.ValueKind <> JsonValueKind.String || jsText typ <> "sample") then invalidArg "sample" "Invalid type"
        let blockValue = field sample "block"
        if not (safeInteger blockValue) || blockValue.GetDouble() >= float attempts then invalidArg "block" "Invalid block"
        let block = int (blockValue.GetDouble())
        let group = textField "group" sample
        if not (Array.contains group groups) then invalidArg "group" "Invalid group"
        let order = field sample "order"
        let expected = permutations[block % permutations.Length]
        if order.ValueKind <> JsonValueKind.Array then invalidArg "order" "Invalid order"
        let actual = order.EnumerateArray() |> Seq.map (fun x -> if x.ValueKind <> JsonValueKind.String then invalidArg "order" "Invalid order" else jsText x) |> Seq.toArray
        let position = field sample "position"
        if actual <> expected || not (safeInteger position) || position.GetDouble() <> float (Array.findIndex ((=) group) expected) then invalidArg "order" "Invalid order"
        let status = textField "status" sample
        let v = field sample "value"
        let finite = v.ValueKind = JsonValueKind.Number && Double.IsFinite(v.GetDouble())
        if not (Set.contains status (set ["ok";"failed";"missing";"excluded";"not-applicable"])) then invalidArg "status" "Invalid status"
        if status = "ok" then
            if not finite then invalidArg "value" "Invalid value"
        elif not (nonempty (property "reason" sample)) || not (v.ValueKind = JsonValueKind.Null || (status = "excluded" && finite)) then invalidArg "sample" "Invalid sample"
        if rows.ContainsKey((block,group)) then invalidArg "sample" "Duplicate sample"
        rows.Add((block,group),sample)
    let accepted = ResizeArray<int>()
    let excluded = ResizeArray<int>()
    let reasons = ResizeArray<string>()
    for block in 0 .. attempts - 1 do
        let mutable hasIssue = false
        for group in groups do
            let status,reason =
                match rows.TryGetValue((block,group)) with
                | false,_ -> Some "missing",Some "no sample recorded"
                | true,sample -> let value = textField "status" sample in if value = "ok" then None,None else Some value, Some (textField "reason" sample)
            match status,reason with
            | Some a,Some b ->
                hasIssue <- true
                reasons.Add("{\"block\":" + string block + ",\"group\":" + quote group + ",\"status\":" + quote a + ",\"reason\":" + quote b + "}")
            | _ -> ()
        if hasIssue then excluded.Add block else accepted.Add block
    let stats (values: double array) =
        let sorted = Array.sort values
        let at p = if sorted.Length = 0 then "null" else number sorted[int (Math.Ceiling(p * float sorted.Length)) - 1]
        "{\"n\":" + string sorted.Length + ",\"p50\":" + at 0.5 + ",\"p95\":" + at 0.95 + "}"
    let sampleValue block group = (field rows[(block,group)] "value").GetDouble()
    let groupsText = groups |> Array.map (fun group -> quote group + ":" + stats (accepted |> Seq.map (fun block -> sampleValue block group) |> Seq.toArray)) |> String.concat ","
    let differences = accepted |> Seq.map (fun block -> if direction = "lower-is-better" then sampleValue block baseline - sampleValue block candidate else sampleValue block candidate - sampleValue block baseline) |> Seq.toArray
    if differences |> Array.exists (Double.IsFinite >> not) then invalidArg "difference" "Invalid paired difference"
    let json = "{\"planId\":" + quote planId + ",\"runId\":" + stringifyTree runId + ",\"scope\":" + stringifyTree scope + ",\"baseline\":" + quote baseline + ",\"candidate\":" + quote candidate + ",\"direction\":" + quote direction + ",\"attempts\":" + string attempts + ",\"excludedBlocks\":[" + (excluded |> Seq.map string |> String.concat ",") + "],\"excludedCount\":" + string excluded.Count + ",\"exclusionReasons\":[" + String.concat "," reasons + "],\"missingnessBias\":" + quote (if excluded.Count > 0 then "possible" else "not-assessed") + ",\"groups\":{" + groupsText + "},\"difference\":" + stats differences + "}"
    use doc = JsonDocument.Parse(json, JsonDocumentOptions(MaxDepth = 256))
    stringifyTree doc.RootElement + "\n"

// GH-164 AC-6: formal series stop at the registered valid target or attempt limit.
let private formalProgress (input: JsonElement) =
    let plan = field input "plan"
    let target = field plan "validTarget"
    let maximum = field plan "maxAttempts"
    let validity = field input "validity"
    if not (safeInteger target && safeInteger maximum) || target.GetDouble() < 1. || maximum.GetDouble() < target.GetDouble() || validity.ValueKind <> JsonValueKind.Array then invalidArg "plan" "Invalid progress plan"
    let entries = validity.EnumerateArray() |> Seq.toArray
    if entries |> Array.exists (fun item -> item.ValueKind <> JsonValueKind.True && item.ValueKind <> JsonValueKind.False) then invalidArg "validity" "Invalid validity"
    let mutable valid = 0
    for i in 0 .. entries.Length - 1 do
        if float valid >= target.GetDouble() || float i >= maximum.GetDouble() then invalidArg "validity" "Samples after stop"
        if entries[i].ValueKind = JsonValueKind.True then valid <- valid + 1
    let status = if float valid >= target.GetDouble() then "complete" elif float entries.Length >= maximum.GetDouble() then "defer" else "continue"
    quote status + "\n"

// GH-164 AC-6: assemble the calculated fields for one prevalidated formal series.
let private formalSeries (input: JsonElement) =
    let header = field input "header"
    let plan = field input "plan"
    let series = field input "series"
    let validity = field input "validity"
    let samples = field input "samples"
    if samples.ValueKind <> JsonValueKind.Array then invalidArg "samples" "Expected samples"
    let textField name item =
        let v = field item name
        if v.ValueKind <> JsonValueKind.String then invalidArg name "Expected string"
        jsText v
    let cache = textField "cache" series
    let progressInput = "{\"plan\":" + stringifyTree series + ",\"validity\":" + stringifyTree validity + "}"
    use progressDoc = JsonDocument.Parse(progressInput, JsonDocumentOptions(MaxDepth = 256))
    let progress = formalProgress progressDoc.RootElement
    let entries = validity.EnumerateArray() |> Seq.toArray
    let status = if entries.Length = 0 then quote "not-started" else progress.TrimEnd()
    let valid = entries |> Array.filter (fun v -> v.ValueKind = JsonValueKind.True) |> Array.length
    let row = "{\"cache\":" + quote cache + ",\"status\":" + status + ",\"attempts\":" + string entries.Length + ",\"valid\":" + string valid + "}"
    let comparisons = ResizeArray<string>()
    if entries.Length > 0 then
        let target = field plan "target"
        if target.ValueKind <> JsonValueKind.Object then invalidArg "target" "Expected target"
        let targetFields = objectEntries target |> Seq.map (fun (name,value) -> quote name + ":" + stringifyTree value) |> String.concat ","
        let fields = if targetFields = "" then "" else targetFields + ","
        let items = samples.EnumerateArray() |> Seq.toArray
        if items |> Array.exists (fun sample -> sample.ValueKind <> JsonValueKind.Object) then invalidArg "samples" "Invalid sample"
        let summary (metric: JsonElement) direction baseline candidate =
            let metricName = textField "metric" metric
            let unit = textField "unit" metric
            let scope = "{" + fields + "\"cache\":" + quote cache + ",\"metric\":" + quote metricName + ",\"unit\":" + quote unit + "}"
            let selected = items |> Array.filter (fun sample -> let v = property "metric" sample in v.ValueKind = JsonValueKind.String && jsText v = metricName) |> Array.map stringifyTree |> String.concat ","
            let request = "{\"header\":" + stringifyTree header + ",\"config\":{\"groups\":" + stringifyTree (field plan "groups") + ",\"baseline\":" + quote baseline + ",\"candidate\":" + quote candidate + ",\"direction\":" + quote direction + ",\"attempts\":" + string entries.Length + ",\"scope\":" + scope + "},\"samples\":[" + selected + "]}"
            use doc = JsonDocument.Parse(request, JsonDocumentOptions(MaxDepth = 256))
            (pairedSummary doc.RootElement).TrimEnd()
        for comparison in (field plan "comparisons").EnumerateArray() do
            let baseline = textField "baseline" comparison
            let candidate = textField "candidate" comparison
            let primary = field comparison "primary"
            let primaryText = summary primary (textField "direction" primary) baseline candidate
            let guards = (field comparison "guardrails").EnumerateArray() |> Seq.map (fun guard ->
                let direction = textField "direction" guard
                let flipped = if direction = "lower-is-better" then "higher-is-better" else "lower-is-better"
                quote (textField "metric" guard) + ":" + summary guard flipped baseline candidate) |> String.concat ","
            comparisons.Add("{\"series\":" + quote cache + ",\"baseline\":" + quote baseline + ",\"candidate\":" + quote candidate + ",\"criteria\":" + stringifyTree comparison + ",\"primary\":" + primaryText + ",\"guards\":{" + guards + "}}")
    let json = "{\"series\":" + row + ",\"comparisons\":[" + String.concat "," comparisons + "]}"
    use doc = JsonDocument.Parse(json, JsonDocumentOptions(MaxDepth = 8192))
    stringifyTree doc.RootElement + "\n"

// GH-164 AC-6: assemble a report after verifiedFormalReport checks attempt evidence.
let private formalReport (input: JsonElement) =
    let header = field input "header"
    let plan = field input "plan"
    let context = field input "context"
    let seriesData = field input "seriesData"
    let planId = field header "planId"
    let runId = field header "runId"
    if planId.ValueKind <> JsonValueKind.String || not (validHash (planId.GetString())) || not (nonempty runId) then invalidArg "header" "Invalid header"
    let text name item = let v = field item name in if v.ValueKind <> JsonValueKind.String then invalidArg name "Expected string" else jsText v
    let target = field plan "target"
    let groups = (field plan "groups").EnumerateArray() |> Seq.map (fun x -> if x.ValueKind <> JsonValueKind.String then invalidArg "groups" "Invalid group" else jsText x) |> Seq.toArray
    let planned = (field plan "series").EnumerateArray() |> Seq.toArray
    if seriesData.ValueKind <> JsonValueKind.Array || seriesData.GetArrayLength() <> planned.Length then invalidArg "seriesData" "Invalid series"
    let data = seriesData.EnumerateArray() |> Seq.toArray
    let problems = field context "problems"
    let files = field context "files"
    let start = field context "start"
    let finish = field context "end"
    if problems.ValueKind <> JsonValueKind.Array || files.ValueKind <> JsonValueKind.Array || start.ValueKind <> JsonValueKind.Object || (finish.ValueKind <> JsonValueKind.String && finish.ValueKind <> JsonValueKind.Null) then invalidArg "context" "Invalid context"
    let sideValues = System.Collections.Generic.Dictionary<string * string, ResizeArray<double>>()
    let rows = ResizeArray<string>()
    let comparisons = ResizeArray<string>()
    for index in 0 .. planned.Length - 1 do
        let item = data[index]
        let series = field item "series"
        let cache = text "cache" series
        if cache <> text "cache" planned[index] then invalidArg "series" "Unexpected series"
        let validity = field item "validity"
        let evidence = field item "evidence"
        let samples = field item "samples"
        if validity.ValueKind <> JsonValueKind.Array || evidence.ValueKind <> JsonValueKind.Array || validity.GetArrayLength() <> evidence.GetArrayLength() then invalidArg "evidence" "Invalid evidence"
        if samples.ValueKind <> JsonValueKind.Array then invalidArg "samples" "Expected samples"
        let metrics = (field plan "metrics").EnumerateArray() |> Seq.map (text "name") |> Seq.toArray
        if groups.Length = 0 || metrics.Length = 0 then invalidArg "samples" "Empty schema"
        let perBlock = groups.Length * metrics.Length
        if samples.GetArrayLength() <> validity.GetArrayLength() * perBlock then invalidArg "samples" "Invalid sample count"
        let seen = System.Collections.Generic.HashSet<int * string * string>()
        for i in 0 .. samples.GetArrayLength() - 1 do
            let sample = samples[i]
            let block = i / perBlock
            let interrupted = property "interrupted" evidence[block]
            let withheld = property "withheld" evidence[block]
            let isInterrupted = interrupted.ValueKind = JsonValueKind.True
            let isWithheld = withheld.ValueKind = JsonValueKind.True
            let unordered = isInterrupted || isWithheld
            let positionValue = field sample "position"
            if not (safeInteger positionValue) || positionValue.GetDouble() >= float groups.Length then invalidArg "samples" "Invalid position"
            let position = int (positionValue.GetDouble())
            let order = field sample "order"
            let group, metric = text "group" sample, text "metric" sample
            if (field sample "block").GetDouble() <> float block ||
               order.ValueKind <> JsonValueKind.Array || order.GetArrayLength() <> groups.Length ||
               order[position].ValueKind <> JsonValueKind.String || group <> jsText order[position] ||
               not (Array.contains group groups) || not (Array.contains metric metrics) || not (seen.Add((block,group,metric))) then
                invalidArg "samples" "Unexpected sample order"
            if unordered then
                let records = field evidence[block] "processRecords"
                let status = text "status" sample
                if isInterrupted = isWithheld || validity[block].ValueKind <> JsonValueKind.False || records.ValueKind <> JsonValueKind.Array || records.GetArrayLength() <> 0 ||
                   status <> (if isInterrupted then "missing" else "failed") || (field sample "value").ValueKind <> JsonValueKind.Null then invalidArg "samples" "Invalid interrupted attempt"
            else
                if position <> (i % perBlock) / metrics.Length || metric <> metrics[i % metrics.Length] then invalidArg "samples" "Unexpected sample order"
                let status = text "status" sample
                if validity[block].ValueKind = JsonValueKind.True && status <> "ok" || validity[block].ValueKind = JsonValueKind.False && status = "ok" then invalidArg "samples" "Validity mismatch"
                let records = field evidence[block] "processRecords"
                if records.ValueKind <> JsonValueKind.Array || records.GetArrayLength() <> groups.Length || text "group" records[position] <> group then invalidArg "evidence" "Invalid process records"
        let request = "{\"header\":" + stringifyTree header + ",\"plan\":" + stringifyTree plan + ",\"series\":" + stringifyTree series + ",\"validity\":" + stringifyTree validity + ",\"samples\":" + stringifyTree samples + "}"
        use doc = JsonDocument.Parse(request, JsonDocumentOptions(MaxDepth = 8192))
        use calculated = JsonDocument.Parse(formalSeries doc.RootElement, JsonDocumentOptions(MaxDepth = 8192))
        rows.Add(stringifyTree (field calculated.RootElement "series"))
        for comparison in (field calculated.RootElement "comparisons").EnumerateArray() do comparisons.Add(stringifyTree comparison)
        for group in groups do sideValues[(cache,group)] <- ResizeArray<double>()
        for attempt in 0 .. validity.GetArrayLength() - 1 do
            if validity[attempt].ValueKind = JsonValueKind.True then
                let records = property "processRecords" evidence[attempt]
                for group in groups do
                    let mutable found = false
                    if records.ValueKind = JsonValueKind.Array then
                        for record in records.EnumerateArray() do
                            let g = property "group" record
                            if not found && g.ValueKind = JsonValueKind.String && jsText g = group then
                                found <- true
                                try
                                    let stdout = text "stdoutBase64" record
                                    let decoded = Convert.FromBase64String(stdout) |> Encoding.UTF8.GetString
                                    use output = JsonDocument.Parse(decoded, JsonDocumentOptions(MaxDepth = 256))
                                    let metrics = property "metrics" output.RootElement
                                    let read = property "read-ms" metrics
                                    let parse = property "parse-ms" metrics
                                    let valid (x: JsonElement) = x.ValueKind = JsonValueKind.Number && Double.IsFinite(x.GetDouble()) && x.GetDouble() >= 0.
                                    if valid read && valid parse then sideValues[(cache,group)].Add(read.GetDouble() + parse.GetDouble())
                                with :? FormatException | :? JsonException | :? ArgumentException ->
                                    invalidArg "stdoutBase64" "Unsupported process output"
    let targetFields = objectEntries target |> Seq.map (fun (name,value) -> quote name + ":" + stringifyTree value) |> String.concat ","
    let scopeFields = if targetFields = "" then "" else targetFields + ","
    let stats (values: double array) =
        let sorted = Array.sort values
        let at p = if sorted.Length = 0 then "null" else number sorted[int (Math.Ceiling(p * float sorted.Length)) - 1]
        "{\"n\":" + string sorted.Length + ",\"p50\":" + at 0.5 + ",\"p95\":" + at 0.95 + "}"
    let enriched = comparisons |> Seq.map (fun raw ->
        use doc = JsonDocument.Parse(raw, JsonDocumentOptions(MaxDepth = 8192))
        let row = doc.RootElement
        let cap = property "sideCost" (field row "criteria")
        let status = property "status" cap
        if cap.ValueKind = JsonValueKind.Undefined || cap.ValueKind = JsonValueKind.Null || (status.ValueKind = JsonValueKind.String && jsText status = "not-applicable") then raw
        else
            let cache = text "cache" cap
            let group = text "group" cap
            match sideValues.TryGetValue((cache,group)) with
            | false,_ -> invalidArg "sideCost" "Unknown side-cost series"
            | true,values ->
                let side = "{\"planId\":" + stringifyTree planId + ",\"runId\":" + stringifyTree runId + ",\"scope\":{" + scopeFields + "\"cache\":" + quote cache + "},\"group\":" + quote group + ",\"metric\":\"read-parse-ms\",\"unit\":\"ms\",\"stats\":" + stats (values.ToArray()) + "}"
                raw.Substring(0,raw.Length-1) + ",\"sideCost\":" + side + "}") |> String.concat ","
    let json = "{\"planId\":" + stringifyTree planId + ",\"runId\":" + stringifyTree runId + ",\"start\":" + stringifyTree start + ",\"end\":" + stringifyTree finish + ",\"usable\":" + (if problems.GetArrayLength() = 0 then "true" else "false") + ",\"problems\":" + stringifyTree problems + ",\"series\":[" + String.concat "," rows + "],\"files\":" + stringifyTree files + ",\"comparisons\":[" + enriched + "]}"
    use doc = JsonDocument.Parse(json, JsonDocumentOptions(MaxDepth = 8192))
    stringifyTree doc.RootElement + "\n"

// GH-164 AC-6: assemble the pilot summary from preverified raw files and evidence.
let private pilotReport (input: JsonElement) =
    let header = field input "header"
    let plan = field input "plan"
    let files = field input "files"
    let blocks = field input "blocks"
    let text name item = let v = field item name in if v.ValueKind <> JsonValueKind.String then invalidArg name "Expected string" else jsText v
    let planId = text "planId" header
    let runId = text "runId" header
    if not (validHash planId) || not (nonempty (field header "runId")) then invalidArg "header" "Invalid header"
    if files.ValueKind <> JsonValueKind.Array || blocks.ValueKind <> JsonValueKind.Array || files.GetArrayLength() = 0 || files.GetArrayLength() <> blocks.GetArrayLength() then invalidArg "files" "Invalid files"
    let fileArray = files.EnumerateArray() |> Seq.toArray
    let blockArray = blocks.EnumerateArray() |> Seq.toArray
    let summary = field plan "summary"
    let attempts = field summary "attempts"
    if not (safeInteger attempts) || attempts.GetDouble() < 1. || attempts.GetDouble() > 100000. then invalidArg "attempts" "Invalid attempts"
    let comparisons = field summary "comparisons"
    let metrics = field plan "metrics"
    if comparisons.ValueKind <> JsonValueKind.Array || comparisons.GetArrayLength() = 0 || metrics.ValueKind <> JsonValueKind.Array || metrics.GetArrayLength() = 0 then invalidArg "plan" "Invalid summary plan"
    let kind = text "kind" plan
    let target = field plan "target"
    let cache = text "cache" plan
    let allSamples = ResizeArray<string>()
    let blockResults = ResizeArray<int * int * string>()
    let fileResults = ResizeArray<string>()
    let seenFiles = System.Collections.Generic.HashSet<string>(StringComparer.Ordinal)
    let pathKey (path: string) =
        let resolved = Path.GetFullPath(path)
        if OperatingSystem.IsWindows() then resolved.ToLowerInvariant() else resolved
    use rawHeader = JsonDocument.Parse("{\"planId\":" + quote planId + ",\"runId\":" + quote runId + "}")
    let usedIndices = System.Collections.Generic.HashSet<int>()
    for index in 0 .. fileArray.Length - 1 do
        let file = fileArray[index]
        let path = text "path" file
        let hash = text "sha256" file
        let processes = field file "processes"
        let processPath = text "path" processes
        let processHash = text "sha256" processes
        if not (validHash hash && validHash processHash) || not (seenFiles.Add(pathKey path)) || not (seenFiles.Add(pathKey processPath)) || not (seenFiles.Add(hash)) then invalidArg "files" "Invalid or duplicate files"
        let block = blockArray[index]
        let evidence = field block "evidence"
        let rawSamples = field block "samples"
        let blockIndex = field evidence "blockIndex"
        if not (safeInteger blockIndex) || blockIndex.GetDouble() > float Int32.MaxValue then invalidArg "block" "Invalid block"
        let blockNumber = int (blockIndex.GetDouble())
        if not (usedIndices.Add blockNumber) then invalidArg "block" "Duplicate block"
        if text "planId" (field evidence "freeze") <> planId || text "planId" (field evidence "start") <> planId || text "runId" evidence <> runId then invalidArg "evidence" "Evidence mismatch"
        if rawSamples.ValueKind <> JsonValueKind.Array || rawSamples.GetArrayLength() = 0 then invalidArg "samples" "Invalid raw samples"
        use reasonsDoc = JsonDocument.Parse(blockProblems evidence, JsonDocumentOptions(MaxDepth = 256))
        let reasons = reasonsDoc.RootElement.EnumerateArray() |> Seq.map jsText |> Seq.toArray
        let reasonText = "block evidence: " + String.concat "; " reasons
        for sample in rawSamples.EnumerateArray() do
            validateSample sample
            let sampleBlock = field sample "block"
            if not (safeInteger sampleBlock) || sampleBlock.GetDouble() <> float blockNumber then invalidArg "sample" "Block mismatch"
            if reasons.Length = 0 then allSamples.Add(stringifyTree sample)
            else
                let value = property "value" sample
                let numeric = value.ValueKind = JsonValueKind.Number && Double.IsFinite(value.GetDouble())
                let sampleFields = objectEntries sample |> Seq.map (fun (name,value) -> quote name + ":" + stringifyTree value) |> String.concat ","
                let json = "{" + sampleFields + ",\"status\":\"excluded\",\"reason\":" + quote reasonText + ",\"value\":" + (if numeric then stringifyTree value else "null") + "}"
                use doc = JsonDocument.Parse(json, JsonDocumentOptions(MaxDepth = 8192))
                allSamples.Add(stringifyTree doc.RootElement)
        let canonical = encodeRaw rawHeader.RootElement (rawSamples.EnumerateArray() |> Seq.toArray)
        let actualHash = Convert.ToHexString(SHA256.HashData canonical).ToLowerInvariant()
        if actualHash <> hash then invalidArg "files" "Raw sample hash mismatch"
        let blockText = "{\"block\":" + string blockNumber + ",\"path\":" + quote path + ",\"usable\":" + (if reasons.Length = 0 then "true" else "false") + ",\"reasons\":" + stringifyTree reasonsDoc.RootElement + "}"
        blockResults.Add(blockNumber,index,blockText)
        fileResults.Add("{\"path\":" + quote path + ",\"sha256\":" + quote hash + ",\"processes\":{\"path\":" + quote processPath + ",\"sha256\":" + quote processHash + "}}")
    let summaries = ResizeArray<string>()
    let metricRows = metrics.EnumerateArray() |> Seq.toArray
    let comparisonRows = comparisons.EnumerateArray() |> Seq.toArray
    for metric in metricRows do
        let metricName, unit, direction = text "name" metric, text "unit" metric, text "direction" metric
        if direction <> "lower-is-better" && direction <> "higher-is-better" then invalidArg "direction" "Invalid direction"
        let selected = ResizeArray<string>()
        let descriptive = ResizeArray<string>()
        for sampleText in allSamples do
            use sampleDoc = JsonDocument.Parse(sampleText, JsonDocumentOptions(MaxDepth = 8192))
            let sample = sampleDoc.RootElement
            let name = property "metric" sample
            if name.ValueKind = JsonValueKind.String && jsText name = metricName then
                selected.Add(sampleText)
                let sampleStatus = property "status" sample
                let reason = property "reason" sample
                let value = property "value" sample
                if sampleStatus.ValueKind = JsonValueKind.String && jsText sampleStatus = "excluded" && reason.ValueKind = JsonValueKind.String && jsText reason = "pilot sample; not a registered formal measurement" && value.ValueKind = JsonValueKind.Number && Double.IsFinite(value.GetDouble()) then
                    let fields = objectEntries sample |> Seq.filter (fun (name,_) -> name <> "reason") |> Seq.map (fun (name,value) -> quote name + ":" + stringifyTree value) |> String.concat ","
                    use doc = JsonDocument.Parse("{" + fields + ",\"status\":\"ok\"}", JsonDocumentOptions(MaxDepth = 8192))
                    descriptive.Add(stringifyTree doc.RootElement)
                else descriptive.Add(sampleText)
        for comparison in comparisonRows do
            if (property "direction" comparison).ValueKind <> JsonValueKind.Undefined then invalidArg "comparison" "Direction belongs to metric"
            let baseline, candidate = text "baseline" comparison, text "candidate" comparison
            let scope = "{\"engine\":" + stringifyTree (field target "engine") + ",\"workload\":" + stringifyTree (field target "workload") + ",\"stage\":" + stringifyTree (field target "stage") + ",\"cache\":" + quote cache + ",\"metric\":" + quote metricName + ",\"unit\":" + quote unit + "}"
            let getSummary (rows: ResizeArray<string>) =
                let args = "{\"header\":" + stringifyTree header + ",\"config\":{\"groups\":" + stringifyTree (field plan "groups") + ",\"baseline\":" + quote baseline + ",\"candidate\":" + quote candidate + ",\"direction\":" + quote direction + ",\"attempts\":" + stringifyTree attempts + ",\"scope\":" + scope + "},\"samples\":[" + String.concat "," rows + "]}"
                use doc = JsonDocument.Parse(args, JsonDocumentOptions(MaxDepth = 8192))
                (pairedSummary doc.RootElement).TrimEnd()
            let formal = getSummary selected
            let pilot = if kind <> "pilot" then "null" else let result = getSummary descriptive in "{\"forJudgment\":false,\"reason\":\"pilot samples are excluded; descriptive statistics for planning only\"," + result.Substring(1)
            summaries.Add("{\"metric\":" + quote metricName + ",\"unit\":" + quote unit + ",\"direction\":" + quote direction + ",\"baseline\":" + quote baseline + ",\"candidate\":" + quote candidate + ",\"formal\":" + formal + ",\"pilotDescriptive\":" + pilot + "}")
    let sortedBlocks = blockResults |> Seq.sortBy (fun (block,index,_) -> block,index) |> Seq.map (fun (_,_,json) -> json) |> String.concat ","
    let json = "{\"planId\":" + quote planId + ",\"runId\":" + quote runId + ",\"kind\":" + quote kind + ",\"files\":[" + String.concat "," fileResults + "],\"blocks\":[" + sortedBlocks + "],\"summaries\":[" + String.concat "," summaries + "]}"
    use doc = JsonDocument.Parse(json, JsonDocumentOptions(MaxDepth = 8192))
    stringifyTree doc.RootElement + "\n"

// GH-164 AC-2: verify the offline plan freeze and return its JSON value.
let private offlinePlan (input: JsonElement) =
    let asText name item =
        let value = field item name
        if value.ValueKind <> JsonValueKind.String then invalidArg name "Expected string"
        jsText value
    let freeze = field input "freeze"
    let start = field input "start"
    let bytes = Convert.FromBase64String(asText "planBase64" input)
    let planId = Convert.ToHexString(SHA256.HashData bytes).ToLowerInvariant()
    if asText "planId" freeze <> planId || asText "planId" start <> planId then invalidArg "planId" "Plan hash mismatch"
    let commit = asText "commit" freeze
    let matches (pattern: string) (value: string) = System.Text.RegularExpressions.Regex.IsMatch(value, pattern, System.Text.RegularExpressions.RegexOptions.CultureInvariant)
    if not (matches "\\A[0-9a-f]{40}\\z" commit) then invalidArg "commit" "Invalid commit"
    let expectedPlan = "\\Ahttps://github\\.com/gze1206/morph-ui/blob/" + commit + "/docs/benchmarks/gh-51/[A-Za-z0-9._-]+\\.json\\z"
    if not (matches expectedPlan (asText "planUrl" freeze)) then invalidArg "planUrl" "Invalid plan URL"
    if not (matches "\\Ahttps://github\\.com/gze1206/morph-ui/pull/[1-9][0-9]*#issuecomment-[1-9][0-9]*\\z" (asText "recordUrl" freeze)) then invalidArg "recordUrl" "Invalid record URL"
    let utc name item =
        let value = asText name item
        let mutable parsed = DateTime.MinValue
        let formats = [| "yyyy-MM-dd'T'HH:mm:ss'Z'"; "yyyy-MM-dd'T'HH:mm:ss.fff'Z'" |]
        let styles = DateTimeStyles.AssumeUniversal ||| DateTimeStyles.AdjustToUniversal
        if not (DateTime.TryParseExact(value, formats, CultureInfo.InvariantCulture, styles, &parsed)) then invalidArg name "Invalid UTC timestamp"
        parsed
    if utc "timestamp" freeze >= utc "timestamp" start then invalidArg "timestamp" "Freeze must precede start"
    let content = Encoding.UTF8.GetString bytes
    if content.Length > 0 && content[0] = '\uFEFF' then raise (JsonException("BOM"))
    use doc = JsonDocument.Parse(content, JsonDocumentOptions(MaxDepth = 8192))
    checkDepth doc.RootElement
    stringifyTree doc.RootElement + "\n"

// GH-174: read the actual warm block and process evidence files.
// GH-174: fail closed for Unicode case folding outside the verified ASCII domain.
let private publicFindingCount (input: JsonElement) =
    let textValue = field input "text"
    let privacy = field input "privacy"
    if textValue.ValueKind <> JsonValueKind.String || privacy.ValueKind <> JsonValueKind.Object then invalidArg "input" "Expected text and privacy"
    let optionalText name =
        let value = property name privacy
        if value.ValueKind = JsonValueKind.Null || value.ValueKind = JsonValueKind.Undefined || (name = "home" && not (truthy value)) then ""
        elif value.ValueKind = JsonValueKind.String then jsText value
        else invalidArg name "Expected string"
    let requireAscii (value: string) =
        if value |> Seq.exists (fun c -> int c > 127) then invalidArg "privacy" "Unsupported Unicode"
    // U+0130 expands to two code units in JS lowercasing and can introduce
    // ASCII matches that invariant .NET lowercasing would miss.
    let requireSupported (value: string) =
        if value.Contains('\u0130') then invalidArg "text" "Unsupported Unicode case folding"
    let home, user = optionalText "home", optionalText "user"
    requireAscii home
    requireAscii user
    let homeFolded = home.Replace('/', '\\').ToLowerInvariant()
    let userFolded = user.ToLowerInvariant()
    let options = System.Text.RegularExpressions.RegexOptions.Multiline
    let regex pattern = System.Text.RegularExpressions.Regex(pattern, options)
    let whitespace = "\\u0009-\\u000d\\u0020\\u00a0\\u1680\\u2000-\\u200a\\u2028\\u2029\\u202f\\u205f\\u3000\\ufeff"
    let directory = regex ("(?:^|[^a-z0-9_])((?:[a-z]:)?\\\\(?:users|home)\\\\[^\\\\" + whitespace + "\"'`]+)")
    let segment = if userFolded.Length > 1 then Some (regex ("(?:^|(?<=[\\r\\n\\u2028\\u2029])|\\\\)" + System.Text.RegularExpressions.Regex.Escape(userFolded) + "(?:\\\\|(?=[\\r\\n\\u2028\\u2029]|$))")) else None
    let name = if userFolded.Length >= 4 then Some (regex ("(^|[^a-z0-9])" + System.Text.RegularExpressions.Regex.Escape(userFolded) + "([^a-z0-9]|$)")) else None
    let unicode = regex @"\\+u([0-9a-fA-F]{4})"
    let percent = regex @"(?:%[0-9a-fA-F]{2})+"
    let decodeUnicode value = unicode.Replace(value, System.Text.RegularExpressions.MatchEvaluator(fun m -> string (char (Int32.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)))) )
    let decodePercent value =
        percent.Replace(value, System.Text.RegularExpressions.MatchEvaluator(fun m ->
            try
                let bytes = [| for i in 0 .. 3 .. m.Value.Length - 3 -> Convert.ToByte(m.Value.Substring(i + 1, 2), 16) |]
                UTF8Encoding(false, true).GetString(bytes)
            with :? DecoderFallbackException -> m.Value))
    let mutable count = 0
    let scan value =
        let variants = [| value; decodeUnicode value; decodePercent value; decodePercent (decodeUnicode value); decodeUnicode (decodePercent value) |] |> Array.distinct
        for variant in variants do
            requireSupported variant
            let folded = variant.Replace("\\\\", "\\").Replace('/', '\\').ToLowerInvariant()
            if homeFolded.Length > 0 && folded.Contains(homeFolded, StringComparison.Ordinal) then count <- count + 1
            if segment |> Option.exists (fun r -> r.IsMatch folded) then count <- count + 1
            if name |> Option.exists (fun r -> r.IsMatch folded) then count <- count + 1
            count <- count + directory.Matches(folded).Count
    let text = jsText textValue
    requireSupported text
    scan text
    let jsonChars = "(?:[^\"\\\\]|\\\\[^\\r\\n\\u2028\\u2029])*"
    let literal = regex ("(?:\"(" + jsonChars + ")\"[" + whitespace + "]*:[" + whitespace + "]*)?\"(" + jsonChars + ")\"")
    let loose = regex @"(?<![A-Za-z0-9+/])[A-Za-z0-9+/]{16,}={0,2}(?![A-Za-z0-9+/=])"
    let clean = regex ("\\\\[rn]|[" + whitespace + "]")
    let isBase64 = regex @"\A[A-Za-z0-9+/]+={0,2}\z"
    let values = ResizeArray<string>()
    for m in literal.Matches text |> Seq.cast<System.Text.RegularExpressions.Match> do
        let value = clean.Replace(m.Groups[2].Value, "")
        if value.Length >= 16 && value.Length % 4 = 0 && isBase64.IsMatch value then values.Add value
    for m in loose.Matches text |> Seq.cast<System.Text.RegularExpressions.Match> do
        if m.Value.Length % 4 = 0 then values.Add m.Value
    let seen = Collections.Generic.HashSet<string>(StringComparer.Ordinal)
    for value in values do
        if seen.Add value then
            let bytes = Convert.FromBase64String value
            scan (Encoding.UTF8.GetString bytes)
            if bytes.Length % 2 = 0 then
                let chars = Array.init (bytes.Length / 2) (fun i -> char (int bytes[2*i] ||| (int bytes[2*i+1] <<< 8)))
                scan (String chars)
    count

let private publicCheck input =
    "{\"safe\":" + (if publicFindingCount input > 0 then "false" else "true") + "}\n"

let private publicCheckFiles (files: string array) =
    Console.OutputEncoding <- UTF8Encoding(false)
    if files.Length = 0 then invalidArg "files" "At least one file is required"
    let rec findRoot (directory: DirectoryInfo) =
        if isNull directory then invalidArg "files" "Repository root not found"
        elif File.Exists(Path.Combine(directory.FullName, "tools", "MeasurementHost", "MeasurementHost.fsproj")) then directory.FullName
        else findRoot directory.Parent
    let root = findRoot (DirectoryInfo(Directory.GetCurrentDirectory()))
    let home = Environment.GetEnvironmentVariable(if OperatingSystem.IsWindows() then "USERPROFILE" else "HOME")
    let home = if isNull home then Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) else home
    let user = Environment.UserName
    let makeInput content =
        JsonDocument.Parse("{\"text\":" + quote content + ",\"privacy\":{\"home\":" + quote home + ",\"user\":" + quote user + "}}", JsonDocumentOptions(MaxDepth = 8192))
    let paths = files |> Array.map (fun file ->
        let full = Path.GetFullPath file
        let relative = Path.GetRelativePath(root, full)
        if Path.IsPathRooted relative || relative = ".." || relative.StartsWith(".." + string Path.DirectorySeparatorChar, StringComparison.Ordinal) then invalidArg "file" "Outside repository"
        if relative |> Seq.exists (fun c -> Char.IsControl c || c = '\u2028' || c = '\u2029') then invalidArg "file" "Unsupported path"
        use pathInput = makeInput relative
        if publicFindingCount pathInput.RootElement > 0 then invalidArg "file" "Private path"
        full, relative)
    let mutable failed = false
    for full, relative in paths do
        let content = Encoding.UTF8.GetString(readBounded full rawLimit)
        use doc = makeInput content
        let count = publicFindingCount doc.RootElement
        if count > 0 then
            failed <- true
            Console.Write($"{relative}: {count} private path finding(s)\n")
    if failed then 1
    else
        Console.Write($"{files.Length} file(s) checked: no private paths\n")
        0


// GH-164: formal v1 is validated independently of registration and execution.
let private validateFsharpFormalPlan (root: JsonElement) =
    let fail () = invalidArg "plan" "Invalid formal plan"
    let get name value = field value name
    let shape required optional (v: JsonElement) =
        if v.ValueKind <> JsonValueKind.Object then fail ()
        let names = objectEntries v |> Array.map fst
        let found = Set.ofArray names
        if names.Length <> found.Count || not (Set.isSubset (Set.ofList required) found) || not (Set.isSubset found (Set.ofList (required @ optional))) then fail ()
    let str (v: JsonElement) =
        if v.ValueKind <> JsonValueKind.String then fail ()
        let s = v.GetString()
        if String.IsNullOrWhiteSpace s then fail ()
        s
    let text name v = str (get name v)
    let eq name expected v = if text name v <> expected then fail ()
    let one name choices v = if not (List.contains (text name v) choices) then fail ()
    let arr name v =
        let a = get name v
        if a.ValueKind <> JsonValueKind.Array then fail ()
        a.EnumerateArray() |> Seq.toArray
    let integer name (low: int) (high: int) v =
        let n = get name v
        let mutable x = System.Numerics.BigInteger.Zero
        if n.ValueKind <> JsonValueKind.Number || not (System.Text.RegularExpressions.Regex.IsMatch(n.GetRawText(), @"\A(?:0|[1-9][0-9]*)\z")) || not (System.Numerics.BigInteger.TryParse(n.GetRawText(), &x)) || x < bigint low || x > bigint high then fail ()
        int x
    let decimalParts (v: JsonElement) =
        if v.ValueKind <> JsonValueKind.Number then fail ()
        let m = System.Text.RegularExpressions.Regex.Match(v.GetRawText(), @"\A(-?)([0-9]+)(?:\.([0-9]+))?(?:[eE]([+-]?[0-9]+))?\z")
        if not m.Success then fail ()
        let d = (m.Groups[2].Value + m.Groups[3].Value).TrimStart('0')
        if d = "" then ("0", 0I) else
        if m.Groups[1].Value = "-" then fail ()
        let exp = if m.Groups[4].Value = "" then 0I else System.Numerics.BigInteger.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture)
        let trimmed = d.TrimEnd('0')
        trimmed, exp - bigint m.Groups[3].Length + bigint (d.Length - trimmed.Length)
    let nonnegative name v = decimalParts (get name v) |> ignore
    let rec unique (v: JsonElement) =
        match v.ValueKind with
        | JsonValueKind.Object ->
            let names = Collections.Generic.HashSet<string>(StringComparer.Ordinal)
            for name, child in objectEntries v do
                if not (names.Add name) then fail ()
                if System.Text.RegularExpressions.Regex.IsMatch(name, @"%[0-9a-fA-F]{2}") then fail ()
                unique child
        | JsonValueKind.Array -> for child in v.EnumerateArray() do unique child
        | JsonValueKind.String ->
            if System.Text.RegularExpressions.Regex.IsMatch(v.GetString(), @"%[0-9a-fA-F]{2}") then fail ()
        | _ -> ()
    unique root
    shape ["schema";"generator";"source";"browser";"collector";"playwright";"node";"jsPlaywright";"inputs";"environment";"formal"] [] root
    eq "schema" "gh164-fsharp-formal-v1" root
    // Reuse the v2 provenance validator without changing its contract.
    let raw name = (get name root).GetRawText()
    let common = ["generator";"source";"browser";"collector";"playwright";"node";"jsPlaywright";"inputs";"environment"] |> List.map (fun n -> quote n + ":" + raw n) |> String.concat ","
    let rules = """{"primary":"frame-ms","guards":[{"metric":"prepare-ms","statistic":"p50"},{"metric":"first-draw-ms","statistic":"p95"}],"validTarget":30,"floorMs":0.01,"gainShare":0.05,"guardShare":0.1,"warmupPolicy":60,"warmupShare":0.05,"trendShare":0.25,"trendFloorMs":0.01,"tailIterations":10,"sideCostCapMs":16.7,"maxAttemptsFloor":48,"attemptMargin":1.25}"""
    let pilot = "{\"schema\":\"gh164-fsharp-pilot-v2\",\"seriesId\":\"fsharp-formal\"," + common + ",\"groups\":[\"pass-off\",\"pass-on\",\"manual-optimized\"],\"metrics\":[{\"name\":\"prepare-ms\",\"unit\":\"ms\",\"direction\":\"lower-is-better\"},{\"name\":\"first-draw-ms\",\"unit\":\"ms\",\"direction\":\"lower-is-better\"},{\"name\":\"frame-ms\",\"unit\":\"ms\",\"direction\":\"lower-is-better\"}],\"cache\":\"warm\",\"warmup\":60,\"attempts\":1,\"rules\":" + rules + "}"
    use pilotDoc = JsonDocument.Parse(pilot, JsonDocumentOptions(MaxDepth = 8192))
    validateFsharpPilotPlan pilotDoc.RootElement
    let home = Environment.GetEnvironmentVariable(if OperatingSystem.IsWindows() then "USERPROFILE" else "HOME")
    use privacy = JsonDocument.Parse("{\"text\":" + quote (root.GetRawText()) + ",\"privacy\":{\"home\":" + quote (if isNull home then "" else home) + ",\"user\":" + quote Environment.UserName + "}}")
    use publicResult = JsonDocument.Parse(publicCheck privacy.RootElement)
    if (get "safe" publicResult.RootElement).ValueKind <> JsonValueKind.True then fail ()
    let f = get "formal" root
    shape ["target";"groups";"metrics";"timeoutMs";"series";"runs";"comparisons";"validity";"conformance";"rationale";"decision"] [] f
    let target = get "target" f
    shape ["engine";"workload";"stage"] [] target
    eq "engine" "threejs" target; eq "stage" "display" target
    one "workload" ["wrappers";"hud";"inventory-24";"inventory-100"] target
    let workload = text "workload" target
    let groups = arr "groups" f |> Array.map str
    if groups.Length <> 3 || Set.ofArray groups <> set ["pass-off";"pass-on";"manual-optimized"] then fail ()
    let metrics = Collections.Generic.Dictionary<string, string * string>(StringComparer.Ordinal)
    for m in arr "metrics" f do
        shape ["name";"unit";"direction"] [] m
        eq "unit" "ms" m; one "direction" ["lower-is-better";"higher-is-better"] m
        if not (metrics.TryAdd(text "name" m, (text "unit" m, text "direction" m))) then fail ()
    if metrics.Count = 0 then fail ()
    integer "timeoutMs" 1 120000 f |> ignore
    let caches = Collections.Generic.HashSet<string>(StringComparer.Ordinal)
    let series = arr "series" f
    if series.Length < 1 || series.Length > 2 then fail ()
    for s in series do
        shape ["cache";"warmup";"validTarget";"maxAttempts"] [] s
        one "cache" ["cold";"warm"] s
        let cache = text "cache" s
        if not (caches.Add cache) then fail ()
        let warmup = integer "warmup" 0 1000 s
        if (cache = "cold" && warmup <> 0) || (cache = "warm" && warmup = 0) then fail ()
        let target = integer "validTarget" 1 10000 s
        if integer "maxAttempts" 1 10000 s < target then fail ()
    let runs = get "runs" f
    shape ["count";"minIntervalMinutes";"ids"] [] runs
    let count = integer "count" 2 Int32.MaxValue runs
    nonnegative "minIntervalMinutes" runs
    let ids = arr "ids" runs |> Array.map str
    if ids.Length <> count || (Set.ofArray ids).Count <> ids.Length || (ids |> Array.exists (fun id -> not (System.Text.RegularExpressions.Regex.IsMatch(id, @"\Aformal-[A-Za-z0-9._-]+\z")))) then fail ()
    let evidence nonempty (items: JsonElement array) =
        if nonempty && items.Length = 0 then fail ()
        for item in items do
            shape ["ref";"sha256"] [] item
            let reference = text "ref" item
            if reference.Contains('\\') || reference.StartsWith('/') || System.Text.RegularExpressions.Regex.IsMatch(reference, @"(?i)(?:^|[\s:])(?:[a-z]:[/\\]|/home/|/users/|/tmp/)") then fail ()
            if not (System.Text.RegularExpressions.Regex.IsMatch(text "sha256" item, @"\A[0-9a-f]{64}\z")) then fail ()
    let comparisons = arr "comparisons" f
    if comparisons.Length = 0 then fail ()
    for c in comparisons do
        shape ["kind";"baseline";"candidate";"primary";"guardrails";"sideCost"] ["stage"] c
        one "kind" ["pass";"code";"contract"] c
        let kind = text "kind" c
        if kind = "contract" then text "stage" c |> ignore elif (property "stage" c).ValueKind <> JsonValueKind.Undefined then fail ()
        let baseline, candidate = text "baseline" c, text "candidate" c
        if baseline = candidate || not (Array.contains baseline groups) || not (Array.contains candidate groups) then fail ()
        let checkMetric primary (m: JsonElement) =
            let required = ["metric";"unit";"direction";"denominator";"thresholdUnit";"noise";"maxRegression"] @ (if primary then ["workload";"minimumGain"] else ["statistic"])
            shape required (if primary then ["statistic";"zeroDenominator"] else ["workload";"zeroDenominator"]) m
            let name = text "metric" m
            let mutable registered = Unchecked.defaultof<string * string>
            if not (metrics.TryGetValue(name, &registered)) || registered <> (text "unit" m, text "direction" m) then fail ()
            one "denominator" ["none";"baseline";"candidate"] m
            if text "denominator" m = "none" then
                if text "thresholdUnit" m <> text "unit" m || (property "zeroDenominator" m).ValueKind <> JsonValueKind.Undefined then fail ()
            else eq "thresholdUnit" "%" m; eq "zeroDenominator" "defer" m
            if primary || (property "workload" m).ValueKind <> JsonValueKind.Undefined then eq "workload" workload m
            if (property "statistic" m).ValueKind <> JsonValueKind.Undefined then one "statistic" ["p50";"p95"] m
            if primary && kind = "contract" then eq "statistic" "p50" m
            let noise = get "noise" m
            shape ["value";"unit";"method"] [] noise
            nonnegative "value" noise; eq "unit" (text "thresholdUnit" m) noise; text "method" noise |> ignore
            nonnegative "maxRegression" m
            if primary then nonnegative "minimumGain" m
            name
        let primary = checkMetric true (get "primary" c)
        let guards = arr "guardrails" c
        if guards.Length = 0 then fail ()
        let used = Collections.Generic.HashSet<string>(StringComparer.Ordinal)
        used.Add(primary) |> ignore
        for guard in guards do if not (used.Add(checkMetric false guard)) then fail ()
        let side = get "sideCost" c
        if candidate = "manual-optimized" then
            shape ["status";"reason"] [] side; eq "status" "not-applicable" side; text "reason" side |> ignore
        else
            shape ["metric";"unit";"group";"statistic";"cap";"method";"cache"] [] side
            eq "metric" "read-parse-ms" side; eq "unit" "ms" side; eq "group" candidate side; eq "statistic" "p50" side; eq "cache" "cold" side
            if not (caches.Contains "cold") || used.Contains "read-parse-ms" || decimalParts (get "cap" side) <> ("167", -1I) then fail ()
            text "method" side |> ignore
    eq "validity" "gh51-formal-v1" f
    let conformance = get "conformance" f
    shape ["status";"evidence"] [] conformance; one "status" ["passed";"failed";"unverified"] conformance
    evidence (text "status" conformance = "passed") (arr "evidence" conformance)
    let rationale = get "rationale" f
    shape ["pilot";"warmup";"p95"] [] rationale
    let pilots = arr "pilot" rationale
    evidence true pilots
    for p in pilots do
        let reference = text "ref" p
        if ["docs/benchmarks/gh-51/pilot-20261212w/";"docs/benchmarks/gh-51/pilot-20261212w60/";"pilot-2026-12-12-warm.json";"pilot-2026-12-12-warm60.json"] |> List.exists reference.Contains then fail ()
    text "warmup" rationale |> ignore; text "p95" rationale |> ignore
    let decision = get "decision" f
    shape ["target";"affectedTargets";"series"] [] decision
    let decisionTarget d =
        shape ["tfm";"hostRuntime"] [] d
        let a,b = text "tfm" d, text "hostRuntime" d
        if a.Trim() <> a || b.Trim() <> b then fail ()
        a,b
    let targetDecision = decisionTarget (get "target" decision)
    let affected = arr "affectedTargets" decision |> Array.map decisionTarget
    if affected.Length = 0 || (Set.ofArray affected).Count <> affected.Length || not (Array.contains targetDecision affected) then fail ()
    let decisions = arr "series" decision |> Array.map str
    if decisions.Length = 0 || (Set.ofArray decisions).Count <> decisions.Length || (decisions |> Array.exists (caches.Contains >> not)) then fail ()

// GH-164: GitHub resource retrieval is injected; this function only verifies the returned records. `validatePlan` is the
// plan schema the registered bytes must pass: the pilot schema, or (item 192, decision 4) the formal schema.
let private registrationWith (validatePlan: JsonElement -> unit) (lookup: string -> JsonElement) (input: JsonElement) =
    let fail () = invalidArg "registration" "Invalid registration"
    let rec unique (v: JsonElement) =
        match v.ValueKind with
        | JsonValueKind.Object ->
            let seen = Collections.Generic.HashSet<string>(StringComparer.Ordinal)
            for name, value in objectEntries v do
                if not (seen.Add(name)) then fail ()
                unique value
        | JsonValueKind.Array -> for value in v.EnumerateArray() do unique value
        | _ -> ()
    unique input
    let asText name obj =
        let v = field obj name
        if v.ValueKind <> JsonValueKind.String then fail ()
        v.GetString()
    let requireFields names (obj: JsonElement) =
        if obj.ValueKind <> JsonValueKind.Object then fail ()
        let entries = objectEntries obj
        let actual = entries |> Array.map fst
        if actual.Length <> (Array.distinct actual).Length || Set.ofArray actual <> Set.ofList names then fail ()
    let freeze, start = field input "freeze", field input "start"
    requireFields ["planId";"commit";"planUrl";"recordUrl";"timestamp"] freeze
    requireFields ["planId";"timestamp"] start
    offlinePlan input |> ignore
    let bytes = Convert.FromBase64String(asText "planBase64" input)
    let planText = UTF8Encoding(false, true).GetString(bytes)
    if planText.Length > 0 && planText[0] = '\uFEFF' then fail ()
    use plan = JsonDocument.Parse(planText, JsonDocumentOptions(MaxDepth = 8192))
    validatePlan plan.RootElement
    let homeVariable = if OperatingSystem.IsWindows() then "USERPROFILE" else "HOME"
    let configuredHome = Environment.GetEnvironmentVariable homeVariable
    let home = if String.IsNullOrEmpty configuredHome then Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) else configuredHome
    let requirePublic text =
        let privacyInput = "{\"text\":" + quote text + ",\"privacy\":{\"home\":" + quote home + ",\"user\":" + quote Environment.UserName + "}}"
        use privacy = JsonDocument.Parse(privacyInput)
        use publicResult = JsonDocument.Parse(publicCheck privacy.RootElement)
        if (field publicResult.RootElement "safe").ValueKind <> JsonValueKind.True then fail ()
    requirePublic planText
    let rec noAbsolutePaths (v: JsonElement) =
        match v.ValueKind with
        | JsonValueKind.Object -> for _, value in objectEntries v do noAbsolutePaths value
        | JsonValueKind.Array -> for value in v.EnumerateArray() do noAbsolutePaths value
        | JsonValueKind.String ->
            let value = v.GetString()
            if System.Text.RegularExpressions.Regex.IsMatch(value, @"%[0-9A-Fa-f]{2}") then fail ()
            if System.Text.RegularExpressions.Regex.IsMatch(value, @"[A-Za-z]:[\\/]|\\\\|(?<![A-Za-z0-9/])/") then fail ()
        | _ -> ()
    noAbsolutePaths plan.RootElement
    let planId = asText "planId" freeze
    let planUrl, recordUrl, commit = asText "planUrl" freeze, asText "recordUrl" freeze, asText "commit" freeze
    let filePath = (Uri(planUrl)).AbsolutePath.Substring(("/gze1206/morph-ui/blob/" + commit + "/").Length)
    let record = System.Text.RegularExpressions.Regex.Match(recordUrl, "/pull/([1-9][0-9]*)#issuecomment-([1-9][0-9]*)$")
    if not record.Success then fail ()
    let pull, commentId = record.Groups[1].Value, record.Groups[2].Value
    let repo = "repos/gze1206/morph-ui"
    let comment = lookup (repo + "/issues/comments/" + commentId)
    let contents = lookup (repo + "/contents/" + filePath + "?ref=" + commit)
    unique comment
    unique contents
    requirePublic (stringifyTree comment)
    requirePublic (stringifyTree contents)
    if asText "type" contents <> "file" || asText "path" contents <> filePath || asText "encoding" contents <> "base64" then fail ()
    let blob = Convert.FromBase64String(asText "content" contents)
    if not (CryptographicOperations.FixedTimeEquals(SHA256.HashData(blob), SHA256.HashData(bytes))) then fail ()
    let id = field comment "id"
    if id.ValueKind <> JsonValueKind.Number || id.GetRawText() <> commentId then fail ()
    if asText "html_url" comment <> recordUrl || asText "issue_url" comment <> "https://api.github.com/" + repo + "/issues/" + pull then fail ()
    if not (Set.contains (asText "author_association" comment) (set ["OWNER";"MEMBER";"COLLABORATOR"])) then fail ()
    let body = asText "body" comment
    let ids = System.Text.RegularExpressions.Regex.Matches(body, "(?<![0-9a-fA-F])[0-9a-fA-F]{64,}(?![0-9a-fA-F])")
    let links = System.Text.RegularExpressions.Regex.Matches(body, "https?://[^\\s)>\\]]+/blob/[^\\s)>\\]]+", System.Text.RegularExpressions.RegexOptions.IgnoreCase ||| System.Text.RegularExpressions.RegexOptions.CultureInvariant)
    if ids.Count <> 1 || ids[0].Value <> planId || links.Count <> 1 || links[0].Value <> planUrl then fail ()
    let created = asText "created_at" comment
    if created <> asText "timestamp" freeze || asText "updated_at" comment <> created then fail ()
    "{\"planId\":" + quote planId + ",\"planUrl\":" + quote planUrl + ",\"recordUrl\":" + quote recordUrl + ",\"commit\":" + quote commit + ",\"createdAt\":" + quote created + ",\"authorAssociation\":" + quote (asText "author_association" comment) + "}\n"

let private pilotRegistration (lookup: string -> JsonElement) (input: JsonElement) = registrationWith validateFsharpPilotPlan lookup input

type private RegistrationFixtureStream(bytes: byte array) =
    inherit Stream()
    let inner = new MemoryStream(bytes)
    override _.CanRead = true
    override _.CanSeek = false
    override _.CanWrite = false
    override _.Length = raise (NotSupportedException())
    override _.Position with get () = raise (NotSupportedException()) and set _ = raise (NotSupportedException())
    override _.Flush() = ()
    override _.Read(buffer, offset, count) = inner.Read(buffer, offset, count)
    override _.Seek(_, _) = raise (NotSupportedException())
    override _.SetLength(_) = raise (NotSupportedException())
    override _.Write(_, _, _) = raise (NotSupportedException())
    override _.Dispose(disposing) = if disposing then inner.Dispose()

// The fixture handler exercises the same HTTP validation without contacting the network.
type private RegistrationFixtureHandler(responses: JsonElement, status: int, link: string, mode: string) =
    inherit System.Net.Http.HttpMessageHandler()
    override _.SendAsync(request, cancellation) = task {
        if request.RequestUri.Scheme <> "https" || request.RequestUri.Host <> "api.github.com" || request.RequestUri.Port <> 443 then invalidArg "host" "Invalid API host"
        if mode = "timeout" then do! System.Threading.Tasks.Task.Delay(System.Threading.Timeout.Infinite, cancellation)
        let key = request.RequestUri.PathAndQuery.TrimStart('/')
        let value = field responses key
        let bytes = if mode = "oversize-stream" then Array.zeroCreate<byte> (16 * 1024 * 1024 + 1) else Encoding.UTF8.GetBytes(stringifyTree value)
        let response = new System.Net.Http.HttpResponseMessage(enum<System.Net.HttpStatusCode> status)
        response.Content <- if mode = "oversize-stream" then new System.Net.Http.StreamContent(new RegistrationFixtureStream(bytes)) :> System.Net.Http.HttpContent else new System.Net.Http.ByteArrayContent(bytes) :> System.Net.Http.HttpContent
        if mode = "truncated" then response.Content.Headers.ContentLength <- Nullable(int64 bytes.Length + 1L)
        if mode = "oversize" then response.Content.Headers.ContentLength <- Nullable(16L * 1024L * 1024L + 1L)
        if mode = "oversize-stream" then
            response.Content.Headers.ContentLength <- Nullable()
            response.Headers.TransferEncodingChunked <- Nullable(true)
        if link <> "" then response.Headers.TryAddWithoutValidation("Link", link) |> ignore
        return response
    }

// Requests are constructed against a fixed host and redirects are disabled by the production handler.
let private githubRegistrationLookup (documents: ResizeArray<JsonDocument>) (client: System.Net.Http.HttpClient) (timeoutMs: int) path =
    try
        use cancellation = new System.Threading.CancellationTokenSource(timeoutMs)
        use request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, Uri("https://api.github.com/" + path))
        request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json") |> ignore
        request.Headers.TryAddWithoutValidation("User-Agent", "morph-ui-measurement-host") |> ignore
        use response = client.SendAsync(request, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, cancellation.Token).GetAwaiter().GetResult()
        if int response.StatusCode <> 200 || response.Headers.Contains("Link") then invalidArg "github" "Unexpected status or pagination"
        let length = response.Content.Headers.ContentLength
        let limit = 16L * 1024L * 1024L
        if length.HasValue && (length.Value < 0L || length.Value > limit) then invalidArg "github" "Response size"
        if not length.HasValue && response.Version.Major = 1 && not (response.Headers.TransferEncodingChunked.GetValueOrDefault()) then invalidArg "github" "Unframed response"
        use stream = response.Content.ReadAsStreamAsync(cancellation.Token).GetAwaiter().GetResult()
        use buffer = new MemoryStream()
        let chunk = Array.zeroCreate<byte> 8192
        let mutable reading = true
        while reading do
            let n = stream.ReadAsync(chunk.AsMemory(), cancellation.Token).AsTask().GetAwaiter().GetResult()
            if n = 0 then reading <- false
            elif buffer.Length + int64 n > limit then invalidArg "github" "Response size"
            else buffer.Write(chunk, 0, n)
        if length.HasValue && buffer.Length <> length.Value then invalidArg "github" "Truncated response"
        let text = UTF8Encoding(false, true).GetString(buffer.ToArray())
        let doc = JsonDocument.Parse(text, JsonDocumentOptions(MaxDepth = 8192))
        documents.Add(doc)
        doc.RootElement
    with
    | :? System.Net.Http.HttpRequestException | :? IOException | :? System.Threading.Tasks.TaskCanceledException -> invalidArg "github" "Lookup failed"

// Item 192, decision 4: the public registration of a formal plan, authenticated with the pilot registration rules and the
// formal plan schema. `bytes` are the exact plan file; `freeze` and `start` are the JSON texts of the freeze and start
// records. The plan blob must be at docs/benchmarks/gh-51/<name>.json of the frozen commit. The result is what run.json
// records: the blob URL, the plan hash, the comment URL and the comment's GitHub creation time. None refuses, also when a
// lookup fails.
let private formalRegistrationWith (lookup: string -> JsonElement) (bytes: byte array) (freeze: string) (start: string) : MeasurementHost.FormalRunRecord.Registration option =
    try
        // A missing argument throws below and refuses; a plan larger than the plan reader's limit is refused here.
        if bytes.Length > rawLimit then None else
        // The JSON reader refuses a leading U+FEFF, so a record with a BOM is refused here.
        let parse (text: string) = JsonDocument.Parse(text, JsonDocumentOptions(MaxDepth = 8192))
        use freezeDocument = parse freeze
        use startDocument = parse start
        use input =
            JsonDocument.Parse(
                "{\"planBase64\":" + quote (Convert.ToBase64String bytes) + ",\"freeze\":" + freezeDocument.RootElement.GetRawText() +
                ",\"start\":" + startDocument.RootElement.GetRawText() + "}", JsonDocumentOptions(MaxDepth = 8192))
        checkDepth input.RootElement
        use evidence = JsonDocument.Parse(registrationWith validateFsharpFormalPlan lookup input.RootElement)
        let text name = (field evidence.RootElement name).GetString()
        let formats = [| "yyyy-MM-dd'T'HH:mm:ss'Z'"; "yyyy-MM-dd'T'HH:mm:ss.fff'Z'" |]
        let createdUtc = DateTime.ParseExact(text "createdAt", formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal ||| DateTimeStyles.AdjustToUniversal)
        Some { BlobUrl = text "planUrl"; BlobSha256 = text "planId"; CommentUrl = text "recordUrl"; CommentCreatedUtc = createdUtc }
    with _ -> None

/// Decision 4: `formalRegistrationWith` over lookups that return the JSON text of a GitHub API path.
let internal formalRegistration (lookup: string -> string) (bytes: byte array) (freeze: string) (start: string) : MeasurementHost.FormalRunRecord.Registration option =
    let documents = ResizeArray<JsonDocument>()
    try
        let read path =
            let document = JsonDocument.Parse(lookup path, JsonDocumentOptions(MaxDepth = 8192))
            documents.Add(document)
            document.RootElement
        formalRegistrationWith read bytes freeze start
    finally for document in documents do document.Dispose()

/// Decision 4: a registration source that authenticates against the GitHub API through `handler` on every call, with the
/// bounded lookup of the pilot registration (fixed host, status 200, no pagination, size limit, timeout). It keeps its
/// own copy of the plan bytes.
let internal formalRegistrationOver (handler: System.Net.Http.HttpMessageHandler) (timeoutMs: int) (bytes: byte array) (freeze: string) (start: string) : unit -> MeasurementHost.FormalRunRecord.Registration option =
    let bytes = if isNull bytes then null else Array.copy bytes
    fun () ->
        let documents = ResizeArray<JsonDocument>()
        try
            try
                use client = new System.Net.Http.HttpClient(handler, false)
                formalRegistrationWith (githubRegistrationLookup documents client timeoutMs) bytes freeze start
            with _ -> None
        finally for document in documents do document.Dispose()

/// Decision 4: the time limit of one GitHub registration lookup of a formal run, in milliseconds.
let internal githubRegistrationTimeoutMs = 30000

/// Decision 4: the HTTP handler of one formal registration authentication: redirects and cookies off.
let internal githubRegistrationHandler () = new System.Net.Http.HttpClientHandler(AllowAutoRedirect = false, UseCookies = false)

/// Decision 4: the GitHub registration source of a formal run: unauthenticated REST calls to api.github.com with redirects
/// and cookies off, a new connection and a new authentication on every call.
let internal githubFormalRegistration (bytes: byte array) (freeze: string) (start: string) : unit -> MeasurementHost.FormalRunRecord.Registration option =
    let bytes = if isNull bytes then null else Array.copy bytes
    fun () ->
        use handler = githubRegistrationHandler ()
        formalRegistrationOver handler githubRegistrationTimeoutMs bytes freeze start ()

// New-series approvals never reinterpret the legacy jsCommit field.
let private seriesApproved (mapping: JsonElement) (plan: JsonElement) planId platform hostHash browserHash =
    try
        let rec unique (value: JsonElement) =
            match value.ValueKind with
            | JsonValueKind.Object ->
                let names = Collections.Generic.HashSet<string>(StringComparer.Ordinal)
                for name, child in objectEntries value do
                    if not (names.Add(name)) then invalidArg "mapping" "Duplicate key"
                    unique child
            | JsonValueKind.Array -> for child in value.EnumerateArray() do unique child
            | _ -> ()
        unique mapping
        let text name value =
            let item = field value name
            if item.ValueKind <> JsonValueKind.String then invalidArg name "Expected string"
            item.GetString()
        let version, series = field mapping "version", field mapping "fsharpSeries"
        let legacy = field mapping "entries"
        if version.ValueKind <> JsonValueKind.Number || version.GetRawText() <> "1" || series.ValueKind <> JsonValueKind.Array || legacy.ValueKind <> JsonValueKind.Array then false
        elif not (validHash planId && validHash hostHash && validHash browserHash) then false
        else
            let matched = series.EnumerateArray() |> Seq.filter (fun item -> text "planId" item = planId) |> Seq.toArray
            if matched.Length <> 1 then false
            else
                let item = matched[0]
                let exactNames expected (value: JsonElement) =
                    value.ValueKind = JsonValueKind.Object && (objectEntries value |> Array.map fst |> Set.ofArray) = Set.ofList expected
                let platformMap = field item "platforms"
                let binaries = field platformMap platform
                let v2 = text "schema" plan = "gh164-fsharp-pilot-v2"
                let provenance =
                    if not v2 then exactNames ["planId";"sourceCommit";"platforms"] item
                    else
                        let sameFields names (a: JsonElement) (b: JsonElement) =
                            exactNames names a && exactNames names b && (names |> List.forall (fun name -> text name a = text name b))
                        exactNames ["planId";"sourceCommit";"platforms";"node";"jsPlaywright"] item &&
                        platformMap.ValueKind = JsonValueKind.Object &&
                        (objectEntries platformMap |> Array.forall (fun (key, value) ->
                            List.contains key ["win32-x64"; "linux-x64"] &&
                            exactNames ["measurementHost";"measurementBrowser"] value &&
                            validHash (text "measurementHost" value) && validHash (text "measurementBrowser" value))) &&
                        sameFields ["version";"platform";"sha256"] (field item "node") (field plan "node") &&
                        sameFields ["version";"sha256"] (field item "jsPlaywright") (field plan "jsPlaywright") &&
                        text "platform" (field plan "node") = platform
                provenance &&
                exactNames ["measurementHost";"measurementBrowser"] binaries &&
                text "sourceCommit" item = text "commit" (field plan "source") &&
                text "measurementHost" binaries = hostHash && text "measurementBrowser" binaries = browserHash
    with _ -> false

let private seriesPlan (input: JsonElement) =
    let encoded = field input "planBase64"
    if encoded.ValueKind <> JsonValueKind.String then invalidArg "plan" "Expected plan bytes"
    let bytes = Convert.FromBase64String(encoded.GetString())
    let text = UTF8Encoding(false, true).GetString(bytes)
    if text.Length > 0 && text[0] = '\uFEFF' then invalidArg "plan" "BOM"
    let document = JsonDocument.Parse(text, JsonDocumentOptions(MaxDepth = 8192))
    try
        checkDepth document.RootElement
        validateFsharpPilotPlan document.RootElement
        bytes, document
    with _ -> document.Dispose(); reraise()

// Remaining list item 9: the parts of a formal plan file (gh164-fsharp-formal-v1) one of its registered runs needs. The
// bytes are the exact plan file: BOM-free strict UTF-8 that the formal schema accepts. None for anything else, or a run ID
// the plan does not register.
let internal formalRunPlan (bytes: byte array) (runId: string) : MeasurementHost.FormalCommand.PlanRun option =
    try
        if isNull bytes || bytes.Length = 0 || bytes.Length > rawLimit || isNull runId then None else
        // A leading BOM is refused by the JSON reader.
        use plan = JsonDocument.Parse(UTF8Encoding(false, true).GetString(bytes), JsonDocumentOptions(MaxDepth = 8192))
        let root = plan.RootElement
        checkDepth root
        validateFsharpFormalPlan root
        let text (x: JsonElement) name = (field x name).GetString()
        let items (x: JsonElement) name = (field x name).EnumerateArray() |> List.ofSeq
        let formal = field root "formal"
        if not (items (field formal "runs") "ids" |> List.exists (fun id -> id.GetString() = runId)) then None else
        Some
            { PlanId = Convert.ToHexString(SHA256.HashData bytes).ToLowerInvariant(); RunId = runId
              Commit = text (field root "source") "commit"; BrowserVersion = text (field root "browser") "version"
              Workload = text (field formal "target") "workload"
              Groups = items formal "groups" |> List.map (fun g -> g.GetString())
              Metrics = items formal "metrics" |> List.map (fun m -> text m "name")
              TimeoutMs = (field formal "timeoutMs").GetInt32()
              Series =
                items formal "series" |> List.map (fun s ->
                    { MeasurementHost.FormalCommand.PlanSeries.Cache = text s "cache"; Warmup = (field s "warmup").GetInt32()
                      ValidTarget = (field s "validTarget").GetInt32(); MaxAttempts = (field s "maxAttempts").GetInt32() })
              Inputs = items root "inputs" |> List.map (fun i -> text i "path", text i "sha256")
              CollectorSha256 = text (field root "collector") "sha256"; NodeSha256 = text (field root "node") "sha256"
              PlaywrightSha256 = text (field root "jsPlaywright") "sha256"; BrowserSha256 = text (field root "browser") "sha256" }
    with _ -> None

// Remaining list item 9: the approval mapping check of a formal plan, the same `fsharpSeries` rule the pilot series check
// uses: one entry for the plan ID (which binds the plan bytes, its Node and Playwright fields included) with the plan's
// source commit and this platform's measurement host and browser DLL hashes. The platform must also be the plan's browser
// platform (the schema requires the same Node platform). The mapping is the exact file bytes. With the empty `fsharpSeries` this is always false.
let internal formalApproved (mapping: byte array) (bytes: byte array) (platform: string) (hostSha256: string) (browserSha256: string) =
    try
        if isNull mapping || mapping.Length > rawLimit || isNull bytes || bytes.Length > rawLimit then false else
        let mappingText, planText = UTF8Encoding(false, true).GetString(mapping), UTF8Encoding(false, true).GetString(bytes)
        use mappingDocument = JsonDocument.Parse(mappingText, JsonDocumentOptions(MaxDepth = 8192))
        use plan = JsonDocument.Parse(planText, JsonDocumentOptions(MaxDepth = 8192))
        checkDepth mappingDocument.RootElement
        checkDepth plan.RootElement
        validateFsharpFormalPlan plan.RootElement
        let planId = Convert.ToHexString(SHA256.HashData bytes).ToLowerInvariant()
        let platformOf name = (field (field plan.RootElement name) "platform").GetString()
        platformOf "browser" = platform &&
        seriesApproved mappingDocument.RootElement plan.RootElement planId platform hostSha256 browserSha256
    with _ -> false

/// Item 192, decision 5: what `formal-run` and `formal-resume` take from the host. `formalHost` gives the deployed values;
/// tests replace them. `Settings` is the host settings file path and its settings; `Hold` holds the configured directories
/// and the directories of the configured files until disposed, so none of them can be renamed; `Apart` is the file
/// identity overlap check (`FormalLock.formalPathsApart`); `Approved` is the approval mapping check for the plan bytes,
/// the plan and the browser DLL path; `Registration` is the registration source for the plan bytes and the freeze and
/// start texts; `FixedBefore` is the fixed input check before the run; `HoldRoot` holds an existing run root and the
/// directories above it; `Configure` gives the injected part of the command configuration (the dependencies, the contents
/// protection, the isolation boundary, the abort source, the isolation after check, the privacy inputs and the clock);
/// `Execute` and `Resume` are the commands.
type internal FormalHost =
    { Lookup: string -> string
      Settings: unit -> (string * MeasurementHost.HostSettings.Settings) option
      Hold: string -> MeasurementHost.HostSettings.Settings -> IDisposable option
      Apart: string -> MeasurementHost.HostSettings.Settings -> bool
      Approved: byte array -> MeasurementHost.FormalCommand.PlanRun -> string -> bool
      Registration: byte array -> string -> string -> (unit -> MeasurementHost.FormalRunRecord.Registration option)
      FixedBefore: MeasurementHost.FormalCommand.PlanRun -> MeasurementHost.FormalCommand.LocalRun -> bool
      HoldRoot: string -> IDisposable option
      Configure: MeasurementHost.FormalCommand.Config -> MeasurementHost.FormalCommand.Config
      Execute: MeasurementHost.FormalCommand.Config -> MeasurementHost.FormalCommand.Outcome
      Resume: MeasurementHost.FormalCommand.Config -> MeasurementHost.FormalCommand.Outcome }

// Item 192, decision 5: the error code of the last attempt of a run that did not end with a recorded attempt.
let private formalAttemptCode (result: MeasurementHost.FormalRun.AttemptResult) : string option =
    let cleanup (attempt: MeasurementHost.FormalAttempt.AttemptRun) =
        match attempt.Stop with
        | Some(MeasurementHost.FormalAttempt.Stop.CleanupUnconfirmed _) -> true
        | _ -> false
    match result with
    | MeasurementHost.FormalRun.AttemptResult.Recorded _ -> None
    | MeasurementHost.FormalRun.AttemptResult.Stopped(_, reasons) ->
        if List.contains FormalRunner.StopReason.CleanupUnconfirmed reasons then Some "cleanup-unconfirmed"
        elif List.contains FormalRunner.StopReason.FixedInputChanged reasons then Some "provenance-failed"
        else Some "evidence-conflict"
    | MeasurementHost.FormalRun.AttemptResult.Held attempt -> Some(if cleanup attempt then "cleanup-unconfirmed" else "evidence-conflict")
    | MeasurementHost.FormalRun.AttemptResult.Withheld(attempt, MeasurementHost.FormalRun.Withholding.OutputUnchecked) ->
        Some(if attempt.Outcomes |> List.exists (fun o -> o.Status = "timeout") then "collector-timeout" else "collector-failed")
    | MeasurementHost.FormalRun.AttemptResult.Withheld(_, MeasurementHost.FormalRun.Withholding.AfterCheckFailed) -> Some "provenance-failed"
    | MeasurementHost.FormalRun.AttemptResult.Refused(MeasurementHost.FormalAttempt.Refusal.BarrierUnresolved | MeasurementHost.FormalAttempt.Refusal.JobHandleUnsupported) ->
        Some "cleanup-unconfirmed"
    | MeasurementHost.FormalRun.AttemptResult.Refused MeasurementHost.FormalAttempt.Refusal.RunAborted
    | MeasurementHost.FormalRun.AttemptResult.Aborted _ -> Some "provenance-failed"
    | MeasurementHost.FormalRun.AttemptResult.Refused MeasurementHost.FormalAttempt.Refusal.InvalidRequest -> Some "invalid-input"
    | MeasurementHost.FormalRun.AttemptResult.Refused MeasurementHost.FormalAttempt.Refusal.MarkerUnpublished
    | MeasurementHost.FormalRun.AttemptResult.Withheld(_, MeasurementHost.FormalRun.Withholding.EvidenceUnbuilt)
    | MeasurementHost.FormalRun.AttemptResult.StopUnpublished _
    | MeasurementHost.FormalRun.AttemptResult.StopWithheld _
    | MeasurementHost.FormalRun.AttemptResult.ResultUnpublished _
    | MeasurementHost.FormalRun.AttemptResult.NotPermitted
    | MeasurementHost.FormalRun.AttemptResult.StopRecorded
    | MeasurementHost.FormalRun.AttemptResult.PrivateIdentity -> Some "evidence-conflict"

/// Item 192, decision 5: the approved error code of a formal command outcome; None is success (exit code 0, empty stdout).
/// Disabled and `input` are invalid-input; the qualification, chain, anchor, registry and abort refusals are
/// provenance-failed; `barrier` is cleanup-unconfirmed; any other refusal (`resume`, `run`), a lost qualification and an
/// unclosed run are evidence-conflict. A run succeeds only when its last attempt was recorded; otherwise the last attempt
/// gives the code (`formalAttemptCode`). Review of #324: a run that started no attempt is evidence-conflict, because
/// execute and resume start one unless a check inside the run failed.
let internal formalExit (outcome: MeasurementHost.FormalCommand.Outcome) : string option =
    match outcome with
    | MeasurementHost.FormalCommand.Outcome.Disabled -> Some "invalid-input"
    | MeasurementHost.FormalCommand.Outcome.Refused reason ->
        match reason with
        | "input" -> Some "invalid-input"
        | "qualification" | "chains" | "anchor" | "registry" | "aborted" -> Some "provenance-failed"
        | "barrier" -> Some "cleanup-unconfirmed"
        | _ -> Some "evidence-conflict"
    | MeasurementHost.FormalCommand.Outcome.Ran results ->
        match List.tryLast results with
        | None -> Some "evidence-conflict"
        | Some last -> formalAttemptCode last
    | MeasurementHost.FormalCommand.Outcome.QualificationLost _
    | MeasurementHost.FormalCommand.Outcome.Unclosed _ -> Some "evidence-conflict"

// Holds every path's directories from the drive root down to its parent (`holdAncestors`); None, with nothing held, when
// one cannot be held.
let private formalHoldAll (paths: string list) : IDisposable option =
    let held = ResizeArray<IDisposable>()
    let release () = for i in held.Count - 1 .. -1 .. 0 do (try held[i].Dispose() with _ -> ())
    try
        let all =
            paths |> List.forall (fun path ->
                match MeasurementHost.WindowsPathObservation.holdAncestors path with
                | Some h -> held.Add h; true
                | None -> false)
        if all then Some { new IDisposable with member _.Dispose() = release () }
        else
            release ()
            None
    with _ ->
        release ()
        None

// Decision 5: the management directory, the output root and the source root are held themselves (through a name below
// them), the settings file, the host evidence record and the five executables through their directories.
let private formalHold (settingsPath: string) (s: MeasurementHost.HostSettings.Settings) =
    let local = s.Local
    formalHoldAll
        ([ s.ManagementDirectory; local.OutputRoot; local.SourceRoot ] |> List.map (fun directory -> Path.Combine(directory, "held")))
    |> Option.bind (fun directories ->
        match formalHoldAll [ settingsPath; s.HostEvidence; local.Node; local.Collector; local.Browser; local.BrowserDll; local.Playwright ] with
        | Some files -> Some { new IDisposable with member _.Dispose() = files.Dispose(); directories.Dispose() }
        | None ->
            directories.Dispose()
            None)

// Decision 5: the run root and every directory above it.
let private formalHoldRoot (runRoot: string) = formalHoldAll [ Path.Combine(runRoot, MeasurementHost.FormalRunRecord.FileName) ]

// Decision 5: the checkout that holds the running host, found upward from its directory as the pilot series check does.
let private hostCheckout () =
    let rec find (directory: DirectoryInfo) =
        if isNull directory then invalidArg "source" "No source checkout"
        elif File.Exists(Path.Combine(directory.FullName, "tools", "MeasurementHost", "MeasurementHost.fsproj")) then directory.FullName
        else find directory.Parent
    find (DirectoryInfo AppContext.BaseDirectory)

/// Decision 5: the approval of the pilot series check, for a formal plan. The mapping is read at the Git HEAD of
/// `checkout` (`warmSourceChecked`: the committed blob, HEAD clean and unchanged, the plan commit present, no change of the
/// host or browser sources between the plan commit and HEAD); the host hash is `hostFile`'s and the browser DLL hash is the
/// settings file's `browserDllPath`, read without following a reparse point. Any failure refuses.
let internal formalApprovedAt (checkout: string) (hostFile: string) (bytes: byte array) (plan: MeasurementHost.FormalCommand.PlanRun) (browserDll: string) =
    try
        let mutable approved = false
        let check (mappingText: string) =
            let os = if OperatingSystem.IsWindows() then "win32" elif OperatingSystem.IsLinux() then "linux" else "unknown"
            let platform = os + "-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()
            let sha (data: byte array) = Convert.ToHexString(SHA256.HashData data).ToLowerInvariant()
            let host = sha (readBounded hostFile rawLimit)
            let browser = sha (MeasurementHost.FormalCommand.readBounded rawLimit browserDll)
            approved <- formalApproved (UTF8Encoding(false, true).GetBytes mappingText) bytes platform host browser
        use input = JsonDocument.Parse("{\"planCommit\":" + quote plan.Commit + "}")
        warmSourceChecked checkout input.RootElement (Some check) false |> ignore
        approved
    with _ -> false

// Decision 5: `formalApprovedAt` for the checkout that holds the running host and its assembly file.
let private formalHostApproved (bytes: byte array) (plan: MeasurementHost.FormalCommand.PlanRun) (browserDll: string) =
    try formalApprovedAt (hostCheckout ()) (Assembly.GetExecutingAssembly().Location) bytes plan browserDll
    with _ -> false

// Decision 5: the fixed input check of the run (the plan inputs and the four executables against the source checkout at
// the plan commit), made once before the run.
let private formalFixedBefore (plan: MeasurementHost.FormalCommand.PlanRun) (local: MeasurementHost.FormalCommand.LocalRun) =
    try
        let checks = MeasurementHost.FormalCommand.fixedInputChecks plan local
        checks.FixedAfter() = Some { Source = "clean"; Inputs = "unchanged"; External = "unchanged" }
    with _ -> false

/// Item 192, decision 5: the deployed host: the fixed host settings file read as an administrator-owned file, the held
/// paths, the file identity overlap check, the approval of the host checkout, the GitHub registration, the fixed input
/// check, and the formal commands over the refusing dependencies (`FormalCommand.defaultConfig`).
let internal formalHost () : FormalHost =
    { Lookup = Environment.GetEnvironmentVariable
      Settings =
          (fun () ->
              let path = MeasurementHost.HostSettings.defaultPath ()
              MeasurementHost.FormalLock.readHostSettings MeasurementHost.WindowsAclVerification.administratorSids path
              |> Option.map (fun (settings, _) -> path, settings))
      Hold = formalHold; Apart = MeasurementHost.FormalLock.formalPathsApart; Approved = formalHostApproved
      Registration = githubFormalRegistration; FixedBefore = formalFixedBefore; HoldRoot = formalHoldRoot
      Configure = id; Execute = MeasurementHost.FormalCommand.execute; Resume = MeasurementHost.FormalCommand.resume }

/// Decision 5: the room a run root leaves for the longest path the run writes below it, `\cold\.pending-intent-` and 32
/// hexadecimal digits (a publication's intent file).
let internal formalRunNameRoom = 54

// Decision 5: the four arguments and the optional attempt limit of the call, a decimal integer from 1 to 10000.
let private formalArguments (args: string array) =
    let limit (text: string) =
        match Int32.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture) with
        | true, value when value >= 1 && value <= 10000 && string value = text -> Some value
        | _ -> None
    match args with
    | [| plan; freeze; start; run |] -> Some(plan, freeze, start, run, None)
    | [| plan; freeze; start; run; count |] -> limit count |> Option.map (fun n -> plan, freeze, start, run, Some n)
    | _ -> None

/// Item 192, decision 5: `formal-run` (resume false) and `formal-resume` (resume true) with
/// `<plan> <freeze> <start> <run-id> [<max-attempts>]`. None is success; otherwise the approved error code. In order:
/// GH164_FORMAL_RUN=1 on a host that is not CI, before anything is read; the arguments; the host settings; the plan file,
/// the freeze and start records, the run ID among the plan's runs and a plan of one series (two series wait for an owner
/// decision), and a run root that leaves `formalRunNameRoom` characters below 260: invalid-input. The configured paths are held until the command ends and must be apart by file identity:
/// invalid-input. The approval mapping with the browser DLL: unapproved-implementation. The registration, authenticated
/// once here: registration-failed. The fixed inputs before the run and the plan configuration: provenance-failed. A new run
/// creates its run root `<outputRoot>\<run id>` only then; a resume needs it. The run root is held while the command runs
/// (provenance-failed for a new run, evidence-conflict for a resume), and the command authenticates the registration again.
/// The limit defaults to the series' maximum attempts.
let internal formalCommandWith (host: FormalHost) (resume: bool) (args: string array) : string option =
    // The code of the stage being judged; an exception ends the command with it.
    let mutable failure = "invalid-input"
    try
        if isNull (box host) || not (MeasurementHost.FormalCommand.enabled host.Lookup) then Some failure else
        match formalArguments args with
        | None -> Some failure
        | Some(planPath, freezePath, startPath, runId, limit) ->
        match host.Settings() with
        | None -> Some failure
        | Some(settingsPath, settings) ->
        let bytes = MeasurementHost.FormalCommand.readBounded rawLimit planPath
        let record path = UTF8Encoding(false, true).GetString(MeasurementHost.FormalCommand.readBounded rawLimit path)
        let freeze, start = record freezePath, record startPath
        // The longest name the run writes below its root is `cold\.pending-intent-<32 hex digits>` (54 characters with
        // the separators), and every path must stay below 260 characters.
        let runRoot = Path.Combine(settings.Local.OutputRoot, runId)
        match formalRunPlan bytes runId with
        | Some plan when plan.Series.Length = 1 && MeasurementHost.HostSettings.localName runId && runRoot.Length + formalRunNameRoom < 260 ->
            let series = plan.Series.Head
            match host.Hold settingsPath settings with
            | None -> Some failure
            | Some held ->
            use _ = held
            if not (host.Apart settingsPath settings) then Some failure else
            failure <- "unapproved-implementation"
            if not (host.Approved bytes plan settings.Local.BrowserDll) then Some failure else
            failure <- "registration-failed"
            // Every authentication, the one here and the command's own, goes through `authenticate`; a failure of either
            // is registration-failed (review of #324), whatever the command reports for it.
            let source = host.Registration bytes freeze start
            let unregistered = ref false
            let authenticate () =
                match (try source () with _ -> None) with
                | Some registration -> Some registration
                | None ->
                    unregistered.Value <- true
                    None
            if (authenticate ()).IsNone then Some failure else
            failure <- "provenance-failed"
            let paths = settings.Local
            let local: MeasurementHost.FormalCommand.LocalRun =
                { Source = paths.SourceRoot; Node = paths.Node; Collector = paths.Collector; Browser = paths.Browser; Playwright = paths.Playwright
                  RunRoot = runRoot; Limit = defaultArg limit series.MaxAttempts }
            if not (host.FixedBefore plan local) then Some failure else
            let request: MeasurementHost.FormalAttempt.AttemptRequest =
                { PlanId = plan.PlanId; RunId = runId; Cache = series.Cache; Attempt = 0; Groups = plan.Groups
                  Collection =
                      { Node = local.Node; Collector = local.Collector; Browser = local.Browser; Playwright = local.Playwright; Workload = plan.Workload
                        Warmup = series.Warmup; WorkingDirectory = local.Source; TimeoutMs = plan.TimeoutMs } }
            let injected = host.Configure { MeasurementHost.FormalCommand.defaultConfig runRoot request with Lookup = host.Lookup }
            match MeasurementHost.FormalCommand.planConfig plan series.Cache local authenticate injected with
            | None -> Some failure
            | Some config ->
            if resume then failure <- "evidence-conflict"
            if resume && not (Directory.Exists runRoot) then Some failure else
            if not resume then Directory.CreateDirectory runRoot |> ignore
            match host.HoldRoot runRoot with
            | None -> Some failure
            | Some root ->
            use _ = root
            let outcome = (if resume then host.Resume else host.Execute) config
            if unregistered.Value then Some "registration-failed" else formalExit outcome
        | _ -> Some failure
    with _ -> Some failure

let private seriesObservation (plan: JsonElement) (observation: JsonElement) (platform: string) =
    if observation.ValueKind <> JsonValueKind.Object then invalidArg "observation" "Expected observation"
    let entries = objectEntries observation
    if entries.Length <> 3 || (entries |> Array.map fst |> Set.ofArray) <> set ["version";"sha256";"playwright"] then invalidArg "observation" "Invalid observation fields"
    let text name value =
        let item = field value name
        if item.ValueKind <> JsonValueKind.String then invalidArg name "Expected string"
        item.GetString()
    let browser = field plan "browser"
    if text "platform" browser <> platform || text "revision" browser <> "1194" || text "version" observation <> text "version" browser || text "sha256" observation <> text "sha256" browser || text "playwright" observation <> "1.56.0" then invalidArg "observation" "Observation differs from plan"

let private validateLocalCollector (plan: JsonElement) (collectorPath: string) =
    try
        if not (Path.IsPathFullyQualified collectorPath) then invalidArg "collectorPath" "Expected absolute collector path"
        let mutable collectorComponent = Path.GetFullPath collectorPath
        while not (String.IsNullOrEmpty collectorComponent) do
            if (File.GetAttributes(collectorComponent) &&& FileAttributes.ReparsePoint) <> enum<FileAttributes>(0) then invalidArg "collectorPath" "Linked path"
            let parent = Path.GetDirectoryName(collectorComponent)
            collectorComponent <- if parent = collectorComponent then null else parent
        let collectorHash = Convert.ToHexString(SHA256.HashData(readBounded collectorPath rawLimit)).ToLowerInvariant()
        if collectorHash <> (field (field plan "collector") "sha256").GetString() then invalidArg "collectorPath" "Collector hash mismatch"
    with _ -> invalidArg "collectorPath" "Invalid local collector"

// The injected builder is shared with the public collector; it never authenticates facts.
let private makePilotPlan (request: JsonElement) (facts: JsonElement) =
    let fail () = invalidArg "plan" "Invalid plan creation input"
    let fields expected (value: JsonElement) =
        if value.ValueKind <> JsonValueKind.Object then fail ()
        let names = objectEntries value |> Array.map fst
        if names.Length <> (Array.distinct names).Length || Set.ofArray names <> Set.ofList expected then fail ()
    let text name (value: JsonElement) =
        let item = field value name
        if item.ValueKind <> JsonValueKind.String || String.IsNullOrEmpty(item.GetString()) then fail ()
        item.GetString()
    let allowed (pattern: string) (value: string) =
        if not (System.Text.RegularExpressions.Regex.IsMatch(value, pattern, System.Text.RegularExpressions.RegexOptions.CultureInvariant)) then fail ()
    fields ["seriesId";"warmup";"attempts"] request
    let v2 = (objectEntries facts |> Array.exists (fun (name, _) -> name = "node" || name = "jsPlaywright"))
    let factFields = ["commit";"hostHash";"runtime";"browser";"platform";"collectorHash";"inputs";"os";"cpu"]
    fields (if v2 then factFields @ ["node";"jsPlaywright"] else factFields) facts
    let browser = field facts "browser"
    fields ["version";"sha256";"playwright"] browser
    if text "playwright" browser <> "1.56.0" then fail ()
    let os, cpu, runtime, version = text "os" facts, text "cpu" facts, text "runtime" facts, text "version" browser
    allowed @"\A[A-Za-z0-9 ._(),+@:-]{1,160}\z" os
    allowed @"\A[A-Za-z0-9 ._(),+@:-]{1,160}\z" cpu
    allowed @"\A[0-9]+(?:\.[0-9]+){1,3}(?:[-+][A-Za-z0-9.-]+)?\z" runtime
    allowed @"\A[0-9]+(?:\.[0-9]+){1,3}\z" version
    let hash name value = quote (text name value)
    let metrics = [|"prepare-ms";"first-draw-ms";"frame-ms"|] |> Array.map (fun name -> "{\"name\":" + quote name + ",\"unit\":\"ms\",\"direction\":\"lower-is-better\"}") |> String.concat ","
    let rules = """{"primary":"frame-ms","guards":[{"metric":"prepare-ms","statistic":"p50"},{"metric":"first-draw-ms","statistic":"p95"}],"validTarget":30,"floorMs":0.01,"gainShare":0.05,"guardShare":0.1,"warmupPolicy":60,"warmupShare":0.05,"trendShare":0.25,"trendFloorMs":0.01,"tailIterations":10,"sideCostCapMs":16.7,"maxAttemptsFloor":48,"attemptMargin":1.25}"""
    let extra = if v2 then ",\"node\":" + stringifyTree (field facts "node") + ",\"jsPlaywright\":" + stringifyTree (field facts "jsPlaywright") else ""
    let plan = "{\"schema\":" + quote (if v2 then "gh164-fsharp-pilot-v2" else "gh164-fsharp-pilot-v1") + ",\"seriesId\":" + quote (text "seriesId" request) + ",\"generator\":{\"sha256\":" + hash "hostHash" facts + ",\"runtime\":" + quote runtime + "},\"source\":{\"commit\":" + quote (text "commit" facts) + ",\"clean\":true},\"browser\":{\"revision\":\"1194\",\"platform\":" + quote (text "platform" facts) + ",\"sha256\":" + hash "sha256" browser + ",\"version\":" + quote version + "},\"collector\":{\"id\":\"measurement-collector-v1\",\"sha256\":" + hash "collectorHash" facts + "},\"playwright\":{\"package\":\"Microsoft.Playwright\",\"version\":\"1.56.0\"},\"inputs\":" + stringifyTree (field facts "inputs") + ",\"groups\":[\"pass-off\",\"pass-on\",\"manual-optimized\"],\"metrics\":[" + metrics + "],\"cache\":\"warm\",\"warmup\":" + (field request "warmup").GetRawText() + ",\"attempts\":" + (field request "attempts").GetRawText() + ",\"rules\":" + rules + ",\"environment\":{\"os\":" + quote os + ",\"cpu\":" + quote cpu + "}" + extra + "}"
    use parsed = JsonDocument.Parse(plan, JsonDocumentOptions(MaxDepth = 8192))
    validateFsharpPilotPlan parsed.RootElement
    prettyJson parsed.RootElement + "\n"

// The formal payload keeps its original numeric tokens and array order.
let private makeFormalPlan (request: JsonElement) (facts: JsonElement) =
    let rec unique (v: JsonElement) =
        match v.ValueKind with
        | JsonValueKind.Object ->
            let names = Collections.Generic.HashSet<string>(StringComparer.Ordinal)
            for name, child in objectEntries v do
                if not (names.Add name) then invalidArg "input" "Duplicate key"
                unique child
        | JsonValueKind.Array -> for child in v.EnumerateArray() do unique child
        | _ -> ()
    unique request; unique facts
    let names = objectEntries request |> Array.map fst
    if request.ValueKind <> JsonValueKind.Object || names.Length <> 1 || names[0] <> "formal" then invalidArg "request" "Invalid formal request"
    use pilotRequest = JsonDocument.Parse("""{"seriesId":"fsharp-formal","warmup":60,"attempts":1}""")
    let pilotText = makePilotPlan pilotRequest.RootElement facts
    use pilot = JsonDocument.Parse(pilotText, JsonDocumentOptions(MaxDepth = 8192))
    let names = ["generator";"source";"browser";"collector";"playwright";"node";"jsPlaywright";"inputs";"environment"]
    let fields = names |> List.map (fun name -> quote name + ":" + (field pilot.RootElement name).GetRawText()) |> String.concat ","
    let text = "{\"schema\":\"gh164-fsharp-formal-v1\"," + fields + ",\"formal\":" + (field request "formal").GetRawText() + "}\n"
    use plan = JsonDocument.Parse(text, JsonDocumentOptions(MaxDepth = 8192))
    validateFsharpFormalPlan plan.RootElement
    text

let private writeNewPilot path (text: string) =
    if isLink path then invalidArg "output" "Output exists"
    use output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)
    let bytes = UTF8Encoding(false).GetBytes(text)
    try output.Write(bytes, 0, bytes.Length)
    with _ -> output.Dispose(); File.Delete(path); reraise()

let private createPilotPublic (isFormal: bool) (requestPath: string) (outputPath: string) =
    let rec sourceRoot (directory: DirectoryInfo) =
        if isNull directory then invalidArg "source" "No source checkout"
        elif File.Exists(Path.Combine(directory.FullName, "tools", "MeasurementHost", "MeasurementHost.fsproj")) then directory.FullName
        else sourceRoot directory.Parent
    let root = sourceRoot (DirectoryInfo(AppContext.BaseDirectory))
    let requestBytes = readBounded requestPath rawLimit
    let requestText = UTF8Encoding(false, true).GetString(requestBytes)
    if requestText.StartsWith("\uFEFF", StringComparison.Ordinal) then invalidArg "request" "BOM"
    use requestDoc = JsonDocument.Parse(requestText, JsonDocumentOptions(MaxDepth = 8192))
    let request = requestDoc.RootElement
    checkDepth request
    let names = objectEntries request |> Array.map fst
    let expected = if isFormal then set ["formal";"inputPaths";"browserPath";"collectorPath";"nodePath";"jsPlaywrightPath"] else set ["seriesId";"warmup";"attempts";"browserPath";"collectorPath";"nodePath";"jsPlaywrightPath"]
    if names.Length <> expected.Count || Set.ofArray names <> expected then invalidArg "request" "Unexpected request fields"
    let text name =
        let value = field request name
        if value.ValueKind <> JsonValueKind.String || String.IsNullOrEmpty(value.GetString()) then invalidArg name "Expected string"
        value.GetString()
    if not isFormal && not (System.Text.RegularExpressions.Regex.IsMatch(text "seriesId", @"\Afsharp-[A-Za-z0-9._-]{1,128}\z")) then invalidArg "seriesId" "Invalid identifier"
    for name, low, high in (if isFormal then [] else ["warmup", 60, 1000; "attempts", 1, 4096]) do
        let value = field request name
        let mutable parsed = 0
        if value.ValueKind <> JsonValueKind.Number || not (Int32.TryParse(value.GetRawText(), NumberStyles.None, CultureInfo.InvariantCulture, &parsed)) || parsed < low || parsed > high then invalidArg name "Invalid integer"
    let git = ProcessStartInfo("git")
    git.WorkingDirectory <- root
    git.UseShellExecute <- false
    git.RedirectStandardOutput <- true
    git.RedirectStandardError <- true
    for key in git.Environment.Keys |> Seq.toArray do
        if key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase) then git.Environment.Remove(key) |> ignore
    git.ArgumentList.Add("rev-parse"); git.ArgumentList.Add("--verify"); git.ArgumentList.Add("HEAD")
    use child = Process.Start(git)
    let stdout, stderr = child.StandardOutput.ReadToEndAsync(), child.StandardError.ReadToEndAsync()
    if not (child.WaitForExit(30000)) then child.Kill(true); invalidArg "source" "Git timed out"
    let commit = stdout.GetAwaiter().GetResult().Trim()
    stderr.GetAwaiter().GetResult() |> ignore
    if child.ExitCode <> 0 || not (System.Text.RegularExpressions.Regex.IsMatch(commit, @"\A[0-9a-f]{40}\z")) then invalidArg "source" "Git failed"
    use sourceInput = JsonDocument.Parse("{\"planCommit\":" + quote commit + "}")
    let checkSource () = warmSourceChecked root sourceInput.RootElement None false |> ignore
    checkSource ()
    let hash path = Convert.ToHexString(SHA256.HashData(readBounded path rawLimit)).ToLowerInvariant()
    let collector = text "collectorPath"
    if not (Path.IsPathFullyQualified collector) then invalidArg "collector" "Absolute path required"
    let mutable collectorPart = Path.GetFullPath collector
    while not (String.IsNullOrEmpty collectorPart) do
        if (File.GetAttributes(collectorPart) &&& FileAttributes.ReparsePoint) <> enum<FileAttributes>(0) then invalidArg "collector" "Linked path"
        let parent = Path.GetDirectoryName(collectorPart)
        collectorPart <- if parent = collectorPart then null else parent
    let collectorExpected = Path.GetFullPath(Path.Combine(root, "runtimes", "threejs", "gh51-browser-runner.mjs"))
    let comparison = if OperatingSystem.IsWindows() then StringComparison.OrdinalIgnoreCase else StringComparison.Ordinal
    if not (String.Equals(Path.GetFullPath(collector), collectorExpected, comparison)) then invalidArg "collector" "Unexpected collector"
    let collectorHash = hash collector
    let inputs =
        if not isFormal then [|"tests/fixtures/phase2/wrappers.json"; "tests/fixtures/phase2/replay.json"; "runtimes/threejs/vendor/three.module.min.js"|]
        else
            let inputPaths = field request "inputPaths"
            if inputPaths.ValueKind <> JsonValueKind.Array then invalidArg "inputPaths" "Expected array"
            let paths =
                inputPaths.EnumerateArray()
                |> Seq.map (fun item ->
                    if item.ValueKind <> JsonValueKind.String then invalidArg "inputPaths" "Expected string"
                    let path = item.GetString()
                    if not (System.Text.RegularExpressions.Regex.IsMatch(path, @"\A[A-Za-z0-9._/-]+\z")) || path.StartsWith("/") || (path.Split('/') |> Array.exists (fun part -> part = "" || part = "." || part = "..")) then invalidArg "inputPaths" "Invalid path"
                    path)
                |> Seq.toArray
            if paths.Length < 1 || paths.Length > 4096 || (Set.ofArray paths).Count <> paths.Length then invalidArg "inputPaths" "Invalid paths"
            paths
    let hashes () = inputs |> Array.map (fun path ->
        let full = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar))
        if isFormal then
            let mutable part = full
            while not (String.IsNullOrEmpty part) do
                if isLink part then invalidArg "inputPaths" "Linked path"
                let parent = Path.GetDirectoryName(part)
                part <- if parent = part then null else parent
        path, hash full)
    let before = hashes ()
    let hostHash = hash (Assembly.GetExecutingAssembly().Location)
    let browserPath = text "browserPath"
    if not (Path.IsPathFullyQualified browserPath) then invalidArg "browser" "Absolute path required"
    let browserDll = Path.Combine(root, "tools", "MeasurementBrowser", "bin", "Debug", "net11.0", "MeasurementBrowser.dll")
    let browserHash = hash browserDll
    let runtime = Environment.ProcessPath
    if not (String.Equals(Path.GetFileNameWithoutExtension(runtime), "dotnet", StringComparison.OrdinalIgnoreCase)) then invalidArg "runtime" "Use dotnet"
    let exitCode, output, error = invoke runtime [browserDll; "observe-browser"; browserPath] [||]
    if exitCode <> 0 || output.Length > 4096 || error.Length > 4096 || hash browserDll <> browserHash then invalidArg "browser" "Observation failed"
    use observation = JsonDocument.Parse(output, JsonDocumentOptions(MaxDepth = 256))
    let os = if OperatingSystem.IsWindows() then "win32" elif OperatingSystem.IsLinux() then "linux" else invalidArg "platform" "Unsupported"
    let platform = os + "-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()
    let localFile name =
        let path = text name
        if not (Path.IsPathFullyQualified path) then invalidArg name "Absolute path required"
        let full = Path.GetFullPath path
        let mutable part = full
        while not (String.IsNullOrEmpty part) do
            if (File.GetAttributes(part) &&& FileAttributes.ReparsePoint) <> enum<FileAttributes>(0) then invalidArg name "Linked path"
            let parent = Path.GetDirectoryName(part)
            part <- if parent = part then null else parent
        if (File.GetAttributes(full) &&& FileAttributes.Directory) <> enum<FileAttributes>(0) then invalidArg name "Expected file"
        full
    let nodePath, jsPath = localFile "nodePath", localFile "jsPlaywrightPath"
    if Path.GetFileName(jsPath) <> "index.mjs" then invalidArg "jsPlaywrightPath" "Expected index.mjs"
    let packagePath = Path.Combine(Path.GetDirectoryName(jsPath), "package.json")
    if (File.GetAttributes(packagePath) &&& FileAttributes.ReparsePoint) <> enum<FileAttributes>(0) then invalidArg "package" "Linked package"
    let packageBytes = readBounded packagePath rawLimit
    use package = JsonDocument.Parse(packageBytes, JsonDocumentOptions(MaxDepth = 256))
    if (field package.RootElement "name").GetString() <> "playwright-core" then invalidArg "package" "Wrong package"
    let jsVersion = (field package.RootElement "version").GetString()
    let hashFile path =
        use stream = openRegularFile path
        Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant()
    let nodeHash, jsHash = hashFile nodePath, hashFile jsPath
    let nodeExit, nodeOutput, nodeError = invokeWith true nodePath ["-p"; "JSON.stringify({version:process.versions.node,platform:process.platform+'-'+process.arch})"] [||]
    if nodeExit <> 0 || nodeOutput.Length > 4096 || nodeError.Length > 4096 then invalidArg "node" "Observation failed"
    use nodeObserved = JsonDocument.Parse(nodeOutput, JsonDocumentOptions(MaxDepth = 256))
    let nodeVersion = (field nodeObserved.RootElement "version").GetString()
    if (field nodeObserved.RootElement "platform").GetString() <> platform then invalidArg "node" "Platform differs"
    let nodeJson = "{\"version\":" + quote nodeVersion + ",\"platform\":" + quote platform + ",\"sha256\":" + quote nodeHash + "}"
    let jsJson = "{\"version\":" + quote jsVersion + ",\"sha256\":" + quote jsHash + "}"
    let inputJson = before |> Array.map (fun (path, digest) -> "{\"path\":" + quote path + ",\"sha256\":" + quote digest + "}") |> String.concat ","
    let factsJson = "{\"commit\":" + quote commit + ",\"hostHash\":" + quote hostHash + ",\"runtime\":" + quote (Environment.Version.ToString()) + ",\"browser\":" + stringifyTree observation.RootElement + ",\"platform\":" + quote platform + ",\"collectorHash\":" + quote collectorHash + ",\"inputs\":[" + inputJson + "],\"os\":" + quote (if os = "win32" then "Windows" else "Linux") + ",\"cpu\":" + quote (RuntimeInformation.ProcessArchitecture.ToString()) + ",\"node\":" + nodeJson + ",\"jsPlaywright\":" + jsJson + "}"
    let creation = if isFormal then "{\"formal\":" + (field request "formal").GetRawText() + "}" else "{\"seriesId\":" + quote (text "seriesId") + ",\"warmup\":" + (field request "warmup").GetRawText() + ",\"attempts\":" + (field request "attempts").GetRawText() + "}"
    use facts = JsonDocument.Parse(factsJson, JsonDocumentOptions(MaxDepth = 8192))
    use cleanRequest = JsonDocument.Parse(creation)
    let plan = if isFormal then makeFormalPlan cleanRequest.RootElement facts.RootElement else makePilotPlan cleanRequest.RootElement facts.RootElement
    if hashes () <> before || hash collector <> collectorHash || hash browserDll <> browserHash || hash (Assembly.GetExecutingAssembly().Location) <> hostHash || hashFile nodePath <> nodeHash || hashFile jsPath <> jsHash || readBounded packagePath rawLimit <> packageBytes then invalidArg "source" "Inputs changed"
    checkSource ()
    let homeVariable = if OperatingSystem.IsWindows() then "USERPROFILE" else "HOME"
    let home = Environment.GetEnvironmentVariable homeVariable
    use privacy = JsonDocument.Parse("{\"text\":" + quote plan + ",\"privacy\":{\"home\":" + quote (if isNull home then "" else home) + ",\"user\":" + quote Environment.UserName + "}}")
    use publicResult = JsonDocument.Parse(publicCheck privacy.RootElement)
    if (field publicResult.RootElement "safe").ValueKind <> JsonValueKind.True then invalidArg "plan" "Private data"
    writeNewPilot outputPath plan

[<DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateJobObjectW")>]
extern nativeint private CreatePilotJob(nativeint attributes, string name)
[<DllImport("kernel32.dll", SetLastError = true, EntryPoint = "AssignProcessToJobObject")>]
extern bool private AssignPilotJob(nativeint job, nativeint processHandle)
[<DllImport("kernel32.dll", SetLastError = true, EntryPoint = "TerminateJobObject")>]
extern bool private TerminatePilotJob(nativeint job, uint32 exitCode)
[<DllImport("kernel32.dll", SetLastError = true, EntryPoint = "CloseHandle")>]
extern bool private ClosePilotHandle(nativeint handle)
[<DllImport("libc", SetLastError = true, EntryPoint = "kill")>]
extern int private killPilotGroup(int pid, int signal)

let private runPilotChild (executable: string) (arguments: string list) (workingDirectory: string) (timeoutMs: int) =
    let info = ProcessStartInfo(if OperatingSystem.IsWindows() then executable else "/usr/bin/setsid")
    info.UseShellExecute <- false
    info.RedirectStandardOutput <- true
    info.RedirectStandardError <- true
    info.WorkingDirectory <- workingDirectory
    limitPilotEnvironment info
    if not (OperatingSystem.IsWindows()) then
        if not (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) then invalidArg "platform" "Unsupported platform"
        info.ArgumentList.Add(executable)
    for argument in arguments do info.ArgumentList.Add(argument)
    let job = if OperatingSystem.IsWindows() then CreatePilotJob(0n, null) else 0n
    if OperatingSystem.IsWindows() && job = 0n then raise (RawError "cleanup-unconfirmed")
    use child =
        try Process.Start(info)
        with _ ->
            if job <> 0n then ClosePilotHandle(job) |> ignore
            reraise()
    let collect (reader: StreamReader) = task {
        let buffer = Array.zeroCreate<char> 4096
        let result = StringBuilder()
        let mutable running = true
        while running do
            let! count = reader.ReadAsync(buffer.AsMemory())
            if count = 0 then running <- false
            elif result.Length + count > 1048576 then invalidArg "collector" "Output limit"
            else result.Append(buffer, 0, count) |> ignore
        return result.ToString()
    }
    let stdout, stderr = collect child.StandardOutput, collect child.StandardError
    let mutable cleaned = false
    let cleanup () =
        if not cleaned then
            cleaned <- true
            if job <> 0n then
                let ok = TerminatePilotJob(job, 1u)
                ClosePilotHandle(job) |> ignore
                if not ok then raise (RawError "cleanup-unconfirmed")
            else
                let result = killPilotGroup(-child.Id, 9)
                let error = Marshal.GetLastPInvokeError()
                if result <> 0 && error <> 3 then raise (RawError "cleanup-unconfirmed")
    try
        if job <> 0n && not (AssignPilotJob(job, child.Handle)) then raise (RawError "cleanup-unconfirmed")
        if not (child.WaitForExit(timeoutMs)) then raise (RawError "collector-timeout")
        cleanup ()
        if not (System.Threading.Tasks.Task.WhenAll([| stdout :> System.Threading.Tasks.Task; stderr :> System.Threading.Tasks.Task |]).Wait(5000)) then raise (RawError "cleanup-unconfirmed")
        let output = stdout.GetAwaiter().GetResult()
        stderr.GetAwaiter().GetResult() |> ignore
        if child.ExitCode <> 0 then raise (RawError "collector-failed")
        output
    finally
        try cleanup ()
        finally
            if not child.HasExited then
                try child.Kill(true) with :? InvalidOperationException -> ()
                child.WaitForExit(5000) |> ignore

let private pilotEvidence (input: JsonElement) =
    let planId = (field input "planId").GetString()
    let group = (field input "group").GetString()
    if not (validHash planId) || not (List.contains group ["pass-off"; "pass-on"; "manual-optimized"]) then invalidArg "evidence" "Invalid identity"
    let metrics = field input "metrics"
    let values = ["prepare-ms"; "first-draw-ms"; "frame-ms"] |> List.map (fun name ->
        let value = field metrics name
        if value.ValueKind <> JsonValueKind.Number then invalidArg "metrics" "Expected number"
        let number = value.GetDouble()
        if not (Double.IsFinite number) || number < 0.0 then invalidArg "metrics" "Invalid number"
        quote name + ":" + number.ToString("R", CultureInfo.InvariantCulture))
    "{\"kind\":\"pilot\",\"planId\":" + quote planId + ",\"group\":" + quote group + ",\"metrics\":{" + String.concat "," values + "}}\n"

let private collectPilot (plan: JsonElement) planId nodePath collectorPath browserPath playwrightPath =
    let attempts = (field plan "attempts").GetInt32()
    let warmup = (field plan "warmup").GetInt32().ToString(CultureInfo.InvariantCulture)
    let groups = [| "pass-off"; "pass-on"; "manual-optimized" |]
    let samples = ResizeArray<string>()
    for attempt in 0 .. attempts - 1 do
        for position in 0 .. groups.Length - 1 do
            let group = groups[(attempt + position) % groups.Length]
            let output = runPilotChild nodePath [collectorPath; browserPath; playwrightPath; "-"; group; "wrappers"; warmup] (Directory.GetCurrentDirectory()) 120000
            use observed = JsonDocument.Parse(output, JsonDocumentOptions(MaxDepth = 256))
            if (field observed.RootElement "group").GetString() <> group then invalidArg "collector" "Group mismatch"
            if (field observed.RootElement "browser").GetString() <> (field (field plan "browser") "version").GetString() ||
               (field observed.RootElement "sourceCommit").GetString() <> (field (field plan "source") "commit").GetString() ||
               (field observed.RootElement "sourceClean").ValueKind <> JsonValueKind.True then invalidArg "collector" "Collector provenance mismatch"
            let evidenceInput = "{\"planId\":" + quote planId + ",\"group\":" + quote group + ",\"metrics\":" + stringifyTree (field observed.RootElement "metrics") + "}"
            use evidence = JsonDocument.Parse(evidenceInput)
            samples.Add(pilotEvidence evidence.RootElement |> fun value -> value.Trim())
    "{\"kind\":\"pilot\",\"planId\":" + quote planId + ",\"samples\":[" + String.concat "," samples + "]}\n"

let private verifyPilotRuntime (plan: JsonElement) (nodePath: string) (playwrightPath: string) =
    let localFile (path: string) =
        if not (Path.IsPathFullyQualified path) then invalidArg "runtime" "Expected absolute path"
        let full = Path.GetFullPath path
        let mutable part = full
        while not (String.IsNullOrEmpty part) do
            if (File.GetAttributes(part) &&& FileAttributes.ReparsePoint) <> enum<FileAttributes>(0) then invalidArg "runtime" "Linked path"
            let parent = Path.GetDirectoryName part
            part <- if parent = part then null else parent
        if (File.GetAttributes(full) &&& FileAttributes.Directory) <> enum<FileAttributes>(0) then invalidArg "runtime" "Expected file"
        full
    let node = localFile nodePath
    let entry = localFile playwrightPath
    if Path.GetFileName(entry) <> "index.mjs" then invalidArg "runtime" "Expected entry point"
    let package = localFile (Path.Combine(Path.GetDirectoryName(entry), "package.json"))
    let hash path =
        use stream = openRegularFile path
        Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant()
    let nodeHash, entryHash, packageBytes = hash node, hash entry, readBounded package rawLimit
    use packageJson = JsonDocument.Parse(packageBytes, JsonDocumentOptions(MaxDepth = 256))
    let js = field plan "jsPlaywright"
    let expectedNode = field plan "node"
    let text name value = (field value name).GetString()
    if text "name" packageJson.RootElement <> "playwright-core" || text "version" packageJson.RootElement <> text "version" js || entryHash <> text "sha256" js || nodeHash <> text "sha256" expectedNode then invalidArg "runtime" "Provenance differs"
    let code, output, error = invokeWith true node ["-p"; "JSON.stringify({version:process.versions.node,platform:process.platform+'-'+process.arch})"] [||]
    if code <> 0 || output.Length > 4096 || error.Length > 4096 then invalidArg "runtime" "Observation failed"
    use observed = JsonDocument.Parse(output, JsonDocumentOptions(MaxDepth = 256))
    if text "version" observed.RootElement <> text "version" expectedNode || text "platform" observed.RootElement <> text "platform" expectedNode || hash node <> nodeHash || hash entry <> entryHash || readBounded package rawLimit <> packageBytes then invalidArg "runtime" "Provenance differs"

// A public series check reads its approval from Git HEAD and invokes the approved browser component.
let private pilotSeriesCli planPath freezePath startPath (browserDll: string) (browserPath: string) (collectorPath: string) =
    let rec sourceRoot (directory: DirectoryInfo) =
        if isNull directory then invalidArg "source" "No source checkout"
        elif File.Exists(Path.Combine(directory.FullName, "tools", "MeasurementHost", "MeasurementHost.fsproj")) then directory.FullName
        else sourceRoot directory.Parent
    let root = sourceRoot (DirectoryInfo(AppContext.BaseDirectory))
    let bytes = readBounded planPath rawLimit
    let text = UTF8Encoding(false, true).GetString(bytes)
    if text.Length > 0 && text[0] = '\uFEFF' then invalidArg "plan" "BOM"
    use plan = JsonDocument.Parse(text, JsonDocumentOptions(MaxDepth = 8192))
    checkDepth plan.RootElement
    validateFsharpPilotPlan plan.RootElement
    let planId = Convert.ToHexString(SHA256.HashData bytes).ToLowerInvariant()
    let commit = field (field plan.RootElement "source") "commit"
    use sourceInput = JsonDocument.Parse("{\"planCommit\":" + stringifyTree commit + "}")
    let mutable browserHash = ""
    let mutable hostHash = ""
    let mutable approvedPlatform = ""
    let checkApproval (mappingText: string) =
        let approved =
            try
                use mapping = JsonDocument.Parse(mappingText, JsonDocumentOptions(MaxDepth = 8192))
                let os = if OperatingSystem.IsWindows() then "win32" elif OperatingSystem.IsLinux() then "linux" else "unknown"
                let platform = os + "-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()
                approvedPlatform <- platform
                hostHash <- Convert.ToHexString(SHA256.HashData(readBounded (Assembly.GetExecutingAssembly().Location) rawLimit)).ToLowerInvariant()
                if not (Path.IsPathFullyQualified browserDll) then invalidArg "browserDll" "Expected absolute path"
                let full = Path.GetFullPath(browserDll)
                let mutable current = full
                while not (String.IsNullOrEmpty current) do
                    if (File.GetAttributes(current) &&& FileAttributes.ReparsePoint) <> enum<FileAttributes>(0) then invalidArg "browserDll" "Linked path"
                    let parent = Path.GetDirectoryName(current)
                    current <- if parent = current then null else parent
                browserHash <- Convert.ToHexString(SHA256.HashData(readBounded full rawLimit)).ToLowerInvariant()
                seriesApproved mapping.RootElement plan.RootElement planId platform hostHash browserHash
            with _ -> false
        if not approved then raise (RawError "unapproved-implementation")
    let source = (warmSourceChecked root sourceInput.RootElement (Some checkApproval) false).Trim()
    let readJson path =
        let raw = readBounded path rawLimit |> UTF8Encoding(false, true).GetString
        if raw.Length > 0 && raw[0] = '\uFEFF' then invalidArg "registration" "BOM"
        JsonDocument.Parse(raw, JsonDocumentOptions(MaxDepth = 8192))
    use freeze = readJson freezePath
    use start = readJson startPath
    use input = JsonDocument.Parse("{\"planBase64\":" + quote (Convert.ToBase64String bytes) + ",\"freeze\":" + freeze.RootElement.GetRawText() + ",\"start\":" + start.RootElement.GetRawText() + "}", JsonDocumentOptions(MaxDepth = 8192))
    let documents = ResizeArray<JsonDocument>()
    use handler = new System.Net.Http.HttpClientHandler(AllowAutoRedirect = false, UseCookies = false)
    use client = new System.Net.Http.HttpClient(handler)
    let registration =
        try pilotRegistration (githubRegistrationLookup documents client 30000) input.RootElement
        finally for response in documents do response.Dispose()
    validateLocalCollector plan.RootElement collectorPath
    let runtime = Environment.ProcessPath
    if not (String.Equals(Path.GetFileNameWithoutExtension(runtime), "dotnet", StringComparison.OrdinalIgnoreCase)) then invalidArg "runtime" "Use dotnet to launch the host"
    let info = ProcessStartInfo(runtime)
    info.UseShellExecute <- false
    info.RedirectStandardOutput <- true
    info.RedirectStandardError <- true
    limitPilotEnvironment info
    info.ArgumentList.Add(browserDll)
    info.ArgumentList.Add("observe-browser")
    if not (Path.IsPathFullyQualified browserPath) then invalidArg "browserPath" "Expected absolute browser path"
    info.ArgumentList.Add(browserPath)
    use child = Process.Start(info)
    let collect (reader: StreamReader) = task {
        let buffer = Array.zeroCreate<char> 1024
        let result = StringBuilder()
        let mutable reading = true
        while reading do
            let! count = reader.ReadAsync(buffer.AsMemory())
            if count = 0 then reading <- false
            elif result.Length + count > 4096 then invalidArg "observation" "Output limit"
            else result.Append(buffer, 0, count) |> ignore
        return result.ToString()
    }
    let stdout, stderr = collect child.StandardOutput, collect child.StandardError
    let all = System.Threading.Tasks.Task.WhenAll([| child.WaitForExitAsync(); stdout :> System.Threading.Tasks.Task; stderr :> System.Threading.Tasks.Task |])
    if not (all.Wait(40000)) then
        if not child.HasExited then
            try child.Kill(true) with :? InvalidOperationException -> ()
            child.WaitForExit(5000) |> ignore
        invalidArg "observation" "Timed out"
    let output, error = stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult()
    if child.ExitCode <> 0 || output.Length > 4096 || error.Length > 4096 then invalidArg "observation" "Observation failed"
    if Convert.ToHexString(SHA256.HashData(readBounded browserDll rawLimit)).ToLowerInvariant() <> browserHash then invalidArg "browserDll" "Observation component changed"
    use observed = JsonDocument.Parse(output, JsonDocumentOptions(MaxDepth = 8192))
    seriesObservation plan.RootElement observed.RootElement approvedPlatform
    "{\"planId\":" + quote planId + ",\"source\":" + source + ",\"platform\":" + quote approvedPlatform + ",\"measurementHostSha256\":" + quote hostHash + ",\"measurementBrowserSha256\":" + quote browserHash + ",\"registration\":" + registration.Trim() + ",\"observation\":" + stringifyTree observed.RootElement + "}\n"

let private blockEvidence (input: JsonElement) (bytes: byte array) =
    let text name item =
        let value = field item name
        if value.ValueKind <> JsonValueKind.String then invalidArg name "Expected string"
        jsText value
    let expectedHash = text "sha256" input
    if not (System.Text.RegularExpressions.Regex.IsMatch(expectedHash, "\\A[0-9a-f]{64}\\z")) then invalidArg "sha256" "Invalid hash"
    if Convert.ToHexString(SHA256.HashData bytes).ToLowerInvariant() <> expectedHash then invalidArg "sha256" "Hash mismatch"
    let planId, runId = text "planId" input, text "runId" input
    let content = Encoding.UTF8.GetString bytes
    if content.Length > 0 && content[0] = '\uFEFF' then invalidArg "evidence" "BOM"
    use evidence = JsonDocument.Parse(content, JsonDocumentOptions(MaxDepth = 8192))
    checkDepth evidence.RootElement
    let root = evidence.RootElement
    if text "planId" (field root "freeze") <> planId || text "planId" (field root "start") <> planId || text "runId" root <> runId then invalidArg "evidence" "Identity mismatch"
    let block = field root "blockIndex"
    if block.ValueKind <> JsonValueKind.Number then invalidArg "blockIndex" "Expected number"
    let n = block.GetDouble()
    if not (Double.IsFinite n) || abs n > 9007199254740991. || Math.Truncate n <> n then invalidArg "blockIndex" "Invalid integer"
    stringifyTree root + "\n"

let private warmFiles (input: JsonElement) =
    let text name item =
        let value = field item name
        if value.ValueKind <> JsonValueKind.String then invalidArg name "Expected string"
        jsText value
    let bytes = Convert.FromBase64String(text "planBase64" input)
    let planId = Convert.ToHexString(SHA256.HashData bytes).ToLowerInvariant()
    let runId = text "runId" input
    let planText = Encoding.UTF8.GetString bytes
    if planText.StartsWith("\uFEFF", StringComparison.Ordinal) then invalidArg "plan" "BOM"
    use plan = JsonDocument.Parse(planText, JsonDocumentOptions(MaxDepth = 8192))
    let files = field input "files"
    if files.ValueKind <> JsonValueKind.Array || files.GetArrayLength() = 0 then invalidArg "files" "Expected files"
    let seen = Collections.Generic.HashSet<string>(StringComparer.Ordinal)
    // Node converts unpaired UTF-16 surrogates to U+FFFD when passing a path to the OS.
    let osPath (path: string) =
        let result = StringBuilder(path.Length)
        let mutable i = 0
        while i < path.Length do
            let c = path[i]
            if Char.IsHighSurrogate(c) && i + 1 < path.Length && Char.IsLowSurrogate(path[i + 1]) then
                result.Append(c).Append(path[i + 1]) |> ignore
                i <- i + 2
            else
                result.Append(if Char.IsSurrogate(c) then '\uFFFD' else c) |> ignore
                i <- i + 1
        result.ToString()
    let pathKey path =
        let full = Path.GetFullPath(if path = "" then "." else path)
        if OperatingSystem.IsWindows() then
            // JS full Unicode lowercasing differs from invariant .NET casing.
            // Reject potentially cased characters and combining marks rather
            // than silently change duplicate detection; preserve lone surrogates.
            for i in 0 .. full.Length - 1 do
                let c = full[i]
                if int c > 127 then
                    let category = Char.GetUnicodeCategory c
                    let paired = Char.IsHighSurrogate c && i + 1 < full.Length && Char.IsLowSurrogate full[i + 1]
                    let cased = category = UnicodeCategory.UppercaseLetter || category = UnicodeCategory.LowercaseLetter || category = UnicodeCategory.TitlecaseLetter || Char.ToLowerInvariant c <> Char.ToUpperInvariant c
                    let mark = category = UnicodeCategory.NonSpacingMark || category = UnicodeCategory.SpacingCombiningMark || category = UnicodeCategory.EnclosingMark
                    if paired || cased || mark then invalidArg "path" "Unsupported Windows path case folding"
            full.ToLowerInvariant()
        else full
    // The JS reader checks the entire manifest for duplicates before any I/O.
    // JSON cannot preserve shared object identity, so object/array hashes are
    // distinct; primitive hashes use the same Set equality as JS.
    for file in files.EnumerateArray() do
        let path = property "path" file
        if path.ValueKind <> JsonValueKind.String then invalidArg "files" "Invalid path"
        let evidencePath = property "path" (property "processes" file)
        let hash = property "sha256" file
        let keyForHash =
            match hash.ValueKind with
            | JsonValueKind.String -> Some ("s:" + jsText hash)
            | JsonValueKind.Undefined -> Some "undefined"
            | JsonValueKind.Null -> Some "null"
            | JsonValueKind.True -> Some "true"
            | JsonValueKind.False -> Some "false"
            | JsonValueKind.Number ->
                let n = hash.GetDouble()
                Some ("number:" + string (BitConverter.DoubleToInt64Bits(if n = 0. then 0. else n)))
            | _ -> None
        let keys = [| yield "s:" + pathKey (jsText path)
                      if evidencePath.ValueKind = JsonValueKind.String then yield "s:" + pathKey (jsText evidencePath)
                      match keyForHash with Some key -> yield key | None -> () |]
        if keys |> Array.exists seen.Contains then invalidArg "files" "Duplicate files"
        for key in keys do seen.Add(key) |> ignore
    let rows = ResizeArray<int * float * string>()
    for file in files.EnumerateArray() do
        let path = text "path" file
        let rawBytes = readBounded (osPath path) rawLimit
        let rawHash = text "sha256" file
        if Convert.ToHexString(SHA256.HashData rawBytes).ToLowerInvariant() <> rawHash then invalidArg "sha256" "Hash mismatch"
        let processes = field file "processes"
        let evidencePath = text "path" processes
        let hashValue = property "sha256" processes
        let hashText = if hashValue.ValueKind = JsonValueKind.Null || hashValue.ValueKind = JsonValueKind.Undefined then "" else jsString hashValue
        if not (validHash hashText) then invalidArg "sha256" "Invalid hash"
        let evidenceBytes = readBounded (osPath evidencePath) rawLimit
        if hashValue.ValueKind <> JsonValueKind.String then invalidArg "sha256" "Hash mismatch"
        let evidenceHash = jsText hashValue
        use expected = JsonDocument.Parse("{\"sha256\":" + quote evidenceHash + ",\"planId\":" + quote planId + ",\"runId\":" + quote runId + "}")
        use evidence = JsonDocument.Parse(blockEvidence expected.RootElement evidenceBytes, JsonDocumentOptions(MaxDepth = 8192))
        let item = evidence.RootElement
        use problems = JsonDocument.Parse(blockProblems item, JsonDocumentOptions(MaxDepth = 8192))
        let reasons = ResizeArray<string>(problems.RootElement.EnumerateArray() |> Seq.map stringifyTree)
        if (property "pilot" item).ValueKind <> JsonValueKind.True then reasons.Add(quote "not a pilot block")
        let groups = field plan.RootElement "groups"
        if groups.ValueKind <> JsonValueKind.Array then invalidArg "groups" "Expected array"
        let groupNames = groups.EnumerateArray() |> Seq.map (fun value -> if value.ValueKind <> JsonValueKind.String then invalidArg "groups" "Expected strings" else jsText value) |> Seq.toArray
        let outputs = Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal)
        for group in groupNames do outputs[group] <- "null"
        let records = property "processRecords" item
        if records.ValueKind <> JsonValueKind.Null && records.ValueKind <> JsonValueKind.Undefined then
            if records.ValueKind <> JsonValueKind.Array then invalidArg "processRecords" "Expected array"
            for record in records.EnumerateArray() do
                let status = property "status" record
                let group = property "group" record
                if status.ValueKind = JsonValueKind.String && jsText status = "ok" && group.ValueKind = JsonValueKind.String && outputs.ContainsKey(jsText group) then
                    let encoded = property "stdoutBase64" record
                    let decoded =
                        if encoded.ValueKind = JsonValueKind.Null || encoded.ValueKind = JsonValueKind.Undefined || encoded.ValueKind = JsonValueKind.Number || encoded.ValueKind = JsonValueKind.True || encoded.ValueKind = JsonValueKind.False then "null"
                        elif encoded.ValueKind <> JsonValueKind.String then invalidArg "stdoutBase64" "Unsupported Buffer input"
                        else
                            try
                                let text = jsText encoded
                                let chars = text |> Seq.takeWhile ((<>) '=') |> Seq.choose (fun c -> if Char.IsAsciiLetterOrDigit c || c = '+' || c = '/' then Some c elif c = '-' then Some '+' elif c = '_' then Some '/' else None) |> Seq.toArray
                                let length = if chars.Length % 4 = 1 then chars.Length - 1 else chars.Length
                                let normalized = String(chars, 0, length).PadRight((length + 3) / 4 * 4, '=')
                                let content = Encoding.UTF8.GetString(Convert.FromBase64String normalized)
                                if content.StartsWith("\uFEFF", StringComparison.Ordinal) then "null"
                                else
                                    use parsed = JsonDocument.Parse(content, JsonDocumentOptions(MaxDepth = 8192))
                                    stringifyTree parsed.RootElement
                            with :? JsonException | :? FormatException -> "null"
                    outputs[jsText group] <- decoded
        let properties = outputs |> Seq.map (fun entry -> quote entry.Key + ":" + entry.Value) |> String.concat ","
        let block = field item "blockIndex"
        rows.Add(rows.Count, block.GetDouble(), "{\"block\":" + stringifyTree block + ",\"problems\":[" + String.concat "," reasons + "],\"outputs\":{" + properties + "}}")
    let sorted = rows |> Seq.sortBy (fun (index, block, _) -> block, index) |> Seq.map (fun (_, _, row) -> row) |> String.concat ","
    use result = JsonDocument.Parse("[" + sorted + "]", JsonDocumentOptions(MaxDepth = 8192))
    stringifyTree result.RootElement + "\n"

// GH-174: public warm summary using the same evidence and privacy boundaries.
let private warmPilotCli planPath runId manifestPath =
    if String.IsNullOrEmpty(planPath) || String.IsNullOrEmpty(runId) || String.IsNullOrEmpty(manifestPath) then invalidArg "args" "Missing argument"
    let rec sourceRoot (directory: DirectoryInfo) =
        if isNull directory then invalidArg "source" "No source checkout"
        elif File.Exists(Path.Combine(directory.FullName, "tools", "MeasurementHost", "MeasurementHost.fsproj")) then directory.FullName
        else sourceRoot directory.Parent
    let root = sourceRoot (DirectoryInfo(AppContext.BaseDirectory))
    let planBytes = readBounded planPath rawLimit
    let text = Encoding.UTF8.GetString planBytes
    if text.StartsWith("\uFEFF", StringComparison.Ordinal) then invalidArg "plan" "BOM"
    use plan = JsonDocument.Parse(text, JsonDocumentOptions(MaxDepth = 8192))
    warmRules (field plan.RootElement "rules")
    let commit = field (field (field plan.RootElement "fixed") "source") "commit"
    use sourceInput = JsonDocument.Parse("{\"planCommit\":" + stringifyTree commit + "}")
    // Read the committed mapping first, so an unapproved plan wins over source verification errors.
    let checkApproval (approvalText: string) =
      let approved =
        try
            use mapping = JsonDocument.Parse(approvalText, JsonDocumentOptions(MaxDepth = 8192))
            let entries = field mapping.RootElement "entries"
            let version = field mapping.RootElement "version"
            let planId = Convert.ToHexString(SHA256.HashData planBytes).ToLowerInvariant()
            let os = if System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows) then "win32" elif System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Linux) then "linux" elif System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX) then "darwin" else "unknown"
            let arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()
            let platform = os + "-" + arch
            let actual = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Assembly.GetExecutingAssembly().Location))).ToLowerInvariant()
            if version.ValueKind <> JsonValueKind.Number || version.GetDouble() <> 1.0 || entries.ValueKind <> JsonValueKind.Array then false
            else
                let matching = entries.EnumerateArray() |> Seq.filter (fun e -> let id = field e "planId" in id.ValueKind = JsonValueKind.String && id.GetString() = planId) |> Seq.toArray
                if matching.Length <> 1 then false
                else
                    let entry = matching[0]
                    let original = field entry "jsCommit"
                    let permitted = property platform (field entry "fsharp")
                    original.ValueKind = JsonValueKind.String && original.GetString() = commit.GetString() && permitted.ValueKind = JsonValueKind.String && permitted.GetString() = actual
        with _ -> false
      if not approved then raise (RawError "unapproved-implementation")
    use source = JsonDocument.Parse(warmSourceChecked root sourceInput.RootElement (Some checkApproval) true)
    let manifestBytes = readBounded manifestPath rawLimit
    let manifestText = Encoding.UTF8.GetString manifestBytes
    if manifestText.StartsWith("\uFEFF", StringComparison.Ordinal) then invalidArg "manifest" "BOM"
    use manifest = JsonDocument.Parse(manifestText, JsonDocumentOptions(MaxDepth = 8192))
    let fileInput = "{\"planBase64\":" + quote (Convert.ToBase64String planBytes) + ",\"runId\":" + quote runId + ",\"files\":" + stringifyTree manifest.RootElement + "}"
    use fileDoc = JsonDocument.Parse(fileInput, JsonDocumentOptions(MaxDepth = 8192))
    use blocks = JsonDocument.Parse(warmFiles fileDoc.RootElement, JsonDocumentOptions(MaxDepth = 8192))
    let reportInput = "{\"plan\":" + stringifyTree plan.RootElement + ",\"blocks\":" + stringifyTree blocks.RootElement + "}"
    use reportDoc = JsonDocument.Parse(reportInput, JsonDocumentOptions(MaxDepth = 8192))
    let report = warmReport reportDoc.RootElement
    use assembled = JsonDocument.Parse("{\"summarizer\":" + stringifyTree source.RootElement + "," + report.Trim().Substring(1), JsonDocumentOptions(MaxDepth = 8192))
    let output = prettyJson assembled.RootElement
    let homeVariable = if OperatingSystem.IsWindows() then "USERPROFILE" else "HOME"
    let configuredHome = Environment.GetEnvironmentVariable homeVariable
    let home = if String.IsNullOrEmpty configuredHome then Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) else configuredHome
    let privacyInput = "{\"text\":" + quote output + ",\"privacy\":{\"home\":" + quote home + ",\"user\":" + quote Environment.UserName + "}}"
    use privacy = JsonDocument.Parse(privacyInput, JsonDocumentOptions(MaxDepth = 8192))
    use check = JsonDocument.Parse(publicCheck privacy.RootElement)
    if (field check.RootElement "safe").ValueKind <> JsonValueKind.True then invalidArg "summary" "Private path"
    output + "\n"

let private decodeCollector (record: JsonElement) (target: JsonElement) =
    let text name item =
        let value = field item name
        if value.ValueKind <> JsonValueKind.String then invalidArg name "Expected string"
        jsText value
    let encoded = text "stdoutBase64" record
    if not (System.Text.RegularExpressions.Regex.IsMatch(encoded, "\\A(?:[A-Za-z0-9+/]{4})*(?:[A-Za-z0-9+/]{2}==|[A-Za-z0-9+/]{3}=)?\\z")) then invalidArg "stdoutBase64" "Noncanonical base64"
    let bytes = Convert.FromBase64String(encoded)
    let content = Encoding.UTF8.GetString(bytes)
    if content.Length > 0 && content[0] = '\uFEFF' then invalidArg "stdoutBase64" "BOM"
    let parsed =
        try JsonDocument.Parse(content, JsonDocumentOptions(MaxDepth = 8192))
        with :? JsonException -> invalidArg "stdoutBase64" "Invalid JSON"
    use output = parsed
    checkDepth output.RootElement
    let data = output.RootElement
    if data.ValueKind <> JsonValueKind.Object || text "group" data <> text "group" record ||
       text "engine" data <> text "engine" target || text "workload" data <> text "workload" target ||
       text "stage" data <> text "stage" target || (field data "metrics").ValueKind <> JsonValueKind.Object then invalidArg "stdoutBase64" "Invalid collector target"
    stringifyTree data

// GH-190: recompute validity and reasons from the three process records.
let private formalAttemptValidity (input: JsonElement) =
    let plan, series, attempt = field input "plan", field input "series", field input "attempt"
    let records, isolation = field input "processRecords", field input "isolation"
    let target, fixedPlan = field plan "target", field plan "fixed"
    let groupsValue, metricsValue = field plan "groups", field plan "metrics"
    if fixedPlan.ValueKind <> JsonValueKind.Object || isolation.ValueKind <> JsonValueKind.Object then invalidArg "input" "Expected fixed plan and isolation objects"
    if not (safeInteger attempt) || attempt.GetDouble() < 0. then invalidArg "attempt" "Expected nonnegative safe integer"
    if groupsValue.ValueKind <> JsonValueKind.Array || groupsValue.GetArrayLength() <> 3 || metricsValue.ValueKind <> JsonValueKind.Array || metricsValue.GetArrayLength() = 0 then invalidArg "plan" "Invalid groups or metrics"
    let text name item = let v = field item name in if v.ValueKind <> JsonValueKind.String then invalidArg name "Expected string" else jsText v
    let groups = groupsValue.EnumerateArray() |> Seq.map (fun value -> if value.ValueKind <> JsonValueKind.String || not (nonempty value) then invalidArg "groups" "Expected nonempty strings" else jsText value) |> Seq.toArray
    if (groups |> Array.sort) <> ([| "pass-off"; "pass-on"; "manual-optimized" |] |> Array.sort) || records.ValueKind <> JsonValueKind.Array || records.GetArrayLength() <> 3 then invalidArg "processRecords" "Expected three formal groups and ordered records"
    let permutations = [| [|0;1;2|]; [|0;2;1|]; [|1;0;2|]; [|1;2;0|]; [|2;0;1|]; [|2;1;0|] |]
    let order = permutations[int (attempt.GetDouble() % 6.)] |> Array.map (fun i -> groups[i])
    let metrics = metricsValue.EnumerateArray() |> Seq.map (text "name" >> quote) |> String.concat ","
    let warmup = stringifyTree (field series "warmup")
    let reasons, outputs = ResizeArray<string>(), ResizeArray<string>()
    let mutable cleanup = false
    for index in 0 .. 2 do
        let record = records[index]
        let group = text "group" record
        if group <> order[index] then invalidArg "processRecords" "Unexpected group order"
        let stateInput = "{\"record\":" + stringifyTree record + ",\"isolation\":" + stringifyTree isolation + "}"
        use stateDoc = JsonDocument.Parse(stateInput, JsonDocumentOptions(MaxDepth = 8192))
        use state = JsonDocument.Parse(formalProcessState stateDoc.RootElement, JsonDocumentOptions(MaxDepth = 8192))
        if (field state.RootElement "cleanupUnconfirmed").ValueKind = JsonValueKind.True then cleanup <- true
        let reason = field state.RootElement "reason"
        if reason.ValueKind <> JsonValueKind.Null then
            reasons.Add(group + ": " + jsText reason)
            outputs.Add("null")
        else
            let decoded = decodeCollector record target
            outputs.Add(decoded)
            let collectorInput = "{\"fixed\":" + stringifyTree fixedPlan + ",\"data\":" + decoded + ",\"warmup\":" + warmup + ",\"metrics\":[" + metrics + "]}"
            use collectorDoc = JsonDocument.Parse(collectorInput, JsonDocumentOptions(MaxDepth = 8192))
            use collector = JsonDocument.Parse(collectorReasons collectorDoc.RootElement, JsonDocumentOptions(MaxDepth = 8192))
            for reason in collector.RootElement.EnumerateArray() do reasons.Add(group + ": " + jsText reason)
    use frameDoc = JsonDocument.Parse("{\"outputs\":[" + String.concat "," outputs + "]}", JsonDocumentOptions(MaxDepth = 8192))
    if formalFrameMismatch frameDoc.RootElement then reasons.Add("frame differs between groups")
    // Non-wrapper readiness sorts the distinct unverified values. JS may throw while converting an object to a string.
    if text "workload" target <> "wrappers" then
        let primitiveKeys = System.Collections.Generic.HashSet<string>(StringComparer.Ordinal)
        let composite = ResizeArray<JsonElement>()
        let addPrimitive key = primitiveKeys.Add(key) |> ignore
        for output in (field frameDoc.RootElement "outputs").EnumerateArray() do
            let unverified = property "unverified" output
            if unverified.ValueKind <> JsonValueKind.Array then addPrimitive ("string:" + "unspecified")
            else
                for value in unverified.EnumerateArray() do
                    match value.ValueKind with
                    | JsonValueKind.Object | JsonValueKind.Array -> composite.Add(value)
                    | JsonValueKind.String -> addPrimitive ("string:" + jsText value)
                    | JsonValueKind.Number ->
                        let number = value.GetDouble()
                        addPrimitive ("number:" + (if number = 0. then "0" else string (BitConverter.DoubleToInt64Bits(number))))
                    | _ -> addPrimitive (string value.ValueKind)
        if primitiveKeys.Count + composite.Count > 1 then
            for value in composite do jsString value |> ignore
    let optional name = let v = property name input in if v.ValueKind = JsonValueKind.Undefined then "" else "," + quote name + ":" + stringifyTree v
    let envInput = "{\"fixed\":" + stringifyTree fixedPlan + ",\"cleanupUnconfirmed\":" + (if cleanup then "true" else "false") + optional "isolationAfter" + optional "fixedAfter" + "}"
    use envDoc = JsonDocument.Parse(envInput, JsonDocumentOptions(MaxDepth = 8192))
    use env = JsonDocument.Parse(formalEnvironmentState envDoc.RootElement, JsonDocumentOptions(MaxDepth = 8192))
    for reason in (field env.RootElement "invalidReasons").EnumerateArray() do reasons.Add(jsText reason)
    "{\"blockValid\":" + (if reasons.Count = 0 then "true" else "false") + ",\"invalidReasons\":[" + (reasons |> Seq.map quote |> String.concat ",") + "],\"stop\":" + stringifyTree (field env.RootElement "stop") + "}"

// GH-190: reconstruct samples from the validated process and collector states.
let private formalAttemptSamples (input: JsonElement) =
    use validity = JsonDocument.Parse(formalAttemptValidity input, JsonDocumentOptions(MaxDepth = 8192))
    let valid = (field validity.RootElement "blockValid").ValueKind = JsonValueKind.True
    let invalidReasons = (field validity.RootElement "invalidReasons").EnumerateArray() |> Seq.map jsText |> String.concat "; "
    let plan, series = field input "plan", field input "series"
    let target, fixedPlan = field plan "target", field plan "fixed"
    let records, isolation = field input "processRecords", field input "isolation"
    let text name item = let value = field item name in if value.ValueKind <> JsonValueKind.String then invalidArg name "Expected string" else jsText value
    let cache = text "cache" series
    let metrics = (field plan "metrics").EnumerateArray() |> Seq.map (fun metric -> text "name" metric, text "unit" metric) |> Seq.toArray
    let metricNames = metrics |> Array.map (fst >> quote) |> String.concat ","
    let fields = objectEntries target |> Array.map (fun (name,value) -> quote name + ":" + stringifyTree value) |> String.concat ","
    let targetFields = if fields = "" then "" else fields + ","
    let order = records.EnumerateArray() |> Seq.map (text "group" >> quote) |> String.concat ","
    let block = stringifyTree (field input "attempt")
    let warmup = stringifyTree (field series "warmup")
    let samples = ResizeArray<string>()
    for position in 0 .. records.GetArrayLength() - 1 do
        let record = records[position]
        let group = text "group" record
        let stateInput = "{\"record\":" + stringifyTree record + ",\"isolation\":" + stringifyTree isolation + "}"
        use stateDoc = JsonDocument.Parse(stateInput, JsonDocumentOptions(MaxDepth = 8192))
        use state = JsonDocument.Parse(formalProcessState stateDoc.RootElement, JsonDocumentOptions(MaxDepth = 8192))
        let kind = text "kind" state.RootElement
        let status = property "status" record
        let mutable decoded = "null"
        let mutable failure: string option = None
        if kind = "missing" then
            let code = property "errorCode" record
            failure <- Some ("not run: " + (if code.ValueKind = JsonValueKind.Undefined || code.ValueKind = JsonValueKind.Null then "unknown" else jsString code))
        elif kind = "failed" then
            failure <- Some (if status.ValueKind = JsonValueKind.String && jsText status = "ok" then "process cleanup not confirmed" else "process " + jsString status)
        else
            decoded <- decodeCollector record target
            let request = "{\"fixed\":" + stringifyTree fixedPlan + ",\"data\":" + decoded + ",\"warmup\":" + warmup + ",\"metrics\":[" + metricNames + "]}"
            use collectorInput = JsonDocument.Parse(request, JsonDocumentOptions(MaxDepth = 8192))
            use problems = JsonDocument.Parse(collectorReasons collectorInput.RootElement, JsonDocumentOptions(MaxDepth = 8192))
            let reasons = problems.RootElement.EnumerateArray() |> Seq.map jsText |> Seq.toArray
            if reasons.Length > 0 then failure <- Some (String.concat "; " reasons)
        use data = JsonDocument.Parse(decoded, JsonDocumentOptions(MaxDepth = 8192))
        for metric, unit in metrics do
            let statusText, valueText, reason =
                match failure with
                | Some reason -> (if kind = "missing" then "missing" else "failed"), "null", Some reason
                | None ->
                    let value = property metric (field data.RootElement "metrics")
                    (if valid then "ok" else "excluded"), stringifyTree value, (if valid then None else Some ("attempt invalid: " + invalidReasons))
            let json = "{" + targetFields + "\"group\":" + quote group + ",\"block\":" + block + ",\"position\":" + string position + ",\"order\":[" + order + "],\"cache\":" + quote cache + ",\"metric\":" + quote metric + ",\"unit\":" + quote unit + ",\"status\":" + quote statusText + ",\"value\":" + valueText + (reason |> Option.map (fun value -> ",\"reason\":" + quote value) |> Option.defaultValue "") + "}"
            use sample = JsonDocument.Parse(json, JsonDocumentOptions(MaxDepth = 8192))
            samples.Add(stringifyTree sample.RootElement)
    "[" + String.concat "," samples + "]"

// GH-190: extract each collector's own readiness fields after attempt validation.
let private formalAttemptCollectors (input: JsonElement) =
    formalAttemptValidity input |> ignore
    let plan = field input "plan"
    let target = field plan "target"
    let isolation = field input "isolation"
    let records = field input "processRecords"
    let collectors = ResizeArray<string>()
    for record in records.EnumerateArray() do
        let group = field record "group" |> jsText
        let request = "{\"record\":" + stringifyTree record + ",\"isolation\":" + stringifyTree isolation + "}"
        use stateInput = JsonDocument.Parse(request, JsonDocumentOptions(MaxDepth = 8192))
        use state = JsonDocument.Parse(formalProcessState stateInput.RootElement, JsonDocumentOptions(MaxDepth = 8192))
        let kind = field state.RootElement "kind" |> jsText
        let mutable ready, unverified = "null", "null"
        if kind = "ok" then
            use output = JsonDocument.Parse(decodeCollector record target, JsonDocumentOptions(MaxDepth = 8192))
            let readyValue = property "measurementReady" output.RootElement
            let unverifiedValue = property "unverified" output.RootElement
            if readyValue.ValueKind = JsonValueKind.True || readyValue.ValueKind = JsonValueKind.False then ready <- stringifyTree readyValue
            if unverifiedValue.ValueKind = JsonValueKind.Array then unverified <- stringifyTree unverifiedValue
        collectors.Add("{\"group\":" + quote group + ",\"measurementReady\":" + ready + ",\"unverified\":" + unverified + "}")
    "[" + String.concat "," collectors + "]"

// Wrapper readiness depends on the separate cross-group comparison and is not inferred here.
let private formalAttemptReadiness (input: JsonElement) =
    let target = field (field input "plan") "target"
    let workload = field target "workload"
    if workload.ValueKind <> JsonValueKind.String || jsText workload = "wrappers" then invalidArg "workload" "Wrapper readiness is unsupported"
    use validity = JsonDocument.Parse(formalAttemptValidity input, JsonDocumentOptions(MaxDepth = 8192))
    use collectors = JsonDocument.Parse(formalAttemptCollectors input, JsonDocumentOptions(MaxDepth = 8192))
    let rows = collectors.RootElement.EnumerateArray() |> Seq.toArray
    let ready = rows |> Array.forall (fun row -> (field row "measurementReady").ValueKind = JsonValueKind.True)
    let items = System.Collections.Generic.HashSet<string>(StringComparer.Ordinal)
    for row in rows do
        let unverified = field row "unverified"
        if unverified.ValueKind = JsonValueKind.Null then items.Add("unspecified") |> ignore
        else
            for value in unverified.EnumerateArray() do
                if value.ValueKind <> JsonValueKind.String then invalidArg "unverified" "Expected string entries"
                items.Add(jsText value) |> ignore
    let sorted = items |> Seq.toArray
    Array.Sort(sorted, StringComparer.Ordinal)
    let isValid = (field validity.RootElement "blockValid").ValueKind = JsonValueKind.True
    "{\"method\":\"collectors\",\"ready\":" + (if isValid && ready then "true" else "false") + ",\"status\":" + quote (if ready then "pass" else "defer") + ",\"unverified\":[" + (sorted |> Array.map quote |> String.concat ",") + "]}"

// GH-190: compare JSON by content, independent of object property order.
let rec private canonicalValue (value: JsonElement) =
    match value.ValueKind with
    | JsonValueKind.Object ->
        let names = objectEntries value |> Array.map fst |> Array.distinct
        Array.Sort(names, StringComparer.Ordinal)
        "{" + (names |> Array.map (fun name -> quote name + ":" + canonicalValue (property name value)) |> String.concat ",") + "}"
    | JsonValueKind.Array -> "[" + (value.EnumerateArray() |> Seq.map canonicalValue |> String.concat ",") + "]"
    | JsonValueKind.Undefined -> invalidArg "value" "Missing comparison value"
    | _ -> stringifyTree value

// GH-190: derive wrapper readiness from the six independently implemented checks.
let private wrapperAttemptReadiness (input: JsonElement) (isValid: bool) =
    let target = field (field input "plan") "target"
    let isolation = field input "isolation"
    let outputs = ResizeArray<string>()
    for record in (field input "processRecords").EnumerateArray() do
        let request = "{\"record\":" + stringifyTree record + ",\"isolation\":" + stringifyTree isolation + "}"
        use stateInput = JsonDocument.Parse(request, JsonDocumentOptions(MaxDepth = 8192))
        use state = JsonDocument.Parse(formalProcessState stateInput.RootElement, JsonDocumentOptions(MaxDepth = 8192))
        if jsText (field state.RootElement "kind") = "ok" then outputs.Add(decodeCollector record target) else outputs.Add("null")
    if outputs |> Seq.exists ((=) "null") then "{\"method\":\"compareWrapperGroups\",\"ready\":false,\"status\":\"not-compared\",\"unverified\":[]}"
    else
        let request = "{\"records\":[" + String.concat "," outputs + "]}"
        use source = JsonDocument.Parse(request, JsonDocumentOptions(MaxDepth = 8192))
        let provenance = wrapperProvenance source.RootElement
        use costs = JsonDocument.Parse(wrapperInputCost source.RootElement, JsonDocumentOptions(MaxDepth = 8192))
        use observations = JsonDocument.Parse(wrapperObservations source.RootElement, JsonDocumentOptions(MaxDepth = 8192))
        let identity = (wrapperIdentity source.RootElement).Trim()
        use applicability = JsonDocument.Parse(wrapperApplicability source.RootElement, JsonDocumentOptions(MaxDepth = 8192))
        let check name value = quote name + ":" + value
        let observationKeys = [| "frame"; "events"; "hidden"; "replay"; "intervals"; "logical" |]
        let observed = observationKeys |> Array.map (fun key -> check key (stringifyTree (field observations.RootElement key))) |> String.concat ","
        let applicable = [| "focus"; "hostFocus"; "assets" |] |> Array.map (fun key -> check key (stringifyTree (field applicability.RootElement key))) |> String.concat ","
        let checks = "{" + check "provenance" (provenance.Trim()) + "," + observed + "," + check "inputCost" (stringifyTree (field costs.RootElement "check")) + "," + check "wrappers" identity + "," + applicable + "}"
        let cleared = if identity = "true" then "[\"non-drawn-wrapper-identity\",\"non-drawn-wrapper-sibling-order\",\"non-drawn-wrapper-geometry-and-clip\"]" else "[]"
        let verdictInput = "{\"checks\":" + checks + ",\"records\":[" + String.concat "," outputs + "],\"cleared\":" + cleared + "}"
        use verdictSource = JsonDocument.Parse(verdictInput, JsonDocumentOptions(MaxDepth = 8192))
        use result = JsonDocument.Parse(wrapperVerdict verdictSource.RootElement, JsonDocumentOptions(MaxDepth = 8192))
        let status = jsText (field result.RootElement "status")
        "{\"method\":\"compareWrapperGroups\",\"ready\":" + (if isValid && status = "pass" then "true" else "false") + ",\"status\":" + quote status + ",\"unverified\":" + stringifyTree (field result.RootElement "unverified") + "}"

// GH-190: independently check each formal attempt before assembling the report.
let private verifiedFormalReport (input: JsonElement) =
    let plan, data = field input "plan", field input "seriesData"
    let planned, groups = field plan "series", field plan "groups"
    if data.ValueKind <> JsonValueKind.Array || planned.ValueKind <> JsonValueKind.Array || data.GetArrayLength() <> planned.GetArrayLength() || groups.ValueKind <> JsonValueKind.Array then invalidArg "seriesData" "Invalid series"
    let metrics = field plan "metrics"
    if metrics.ValueKind <> JsonValueKind.Array then invalidArg "metrics" "Invalid metrics"
    let blockSize = groups.GetArrayLength() * metrics.GetArrayLength()
    let text name item = let v = field item name in if v.ValueKind <> JsonValueKind.String then invalidArg name "Expected string" else jsText v
    let notReady = System.Collections.Generic.Dictionary<string, ResizeArray<string>>(StringComparer.Ordinal)
    let notReadyOrder = ResizeArray<string>()
    for rowIndex in 0 .. data.GetArrayLength() - 1 do
        let row = data[rowIndex]
        let series, evidence, validity, samples = field row "series", field row "evidence", field row "validity", field row "samples"
        if evidence.ValueKind <> JsonValueKind.Array || validity.ValueKind <> JsonValueKind.Array || samples.ValueKind <> JsonValueKind.Array || validity.GetArrayLength() <> evidence.GetArrayLength() || samples.GetArrayLength() <> blockSize * evidence.GetArrayLength() then invalidArg "evidence" "Invalid attempts"
        if canonicalValue series <> canonicalValue planned[rowIndex] then invalidArg "series" "Unexpected series"
        for attempt in 0 .. evidence.GetArrayLength() - 1 do
            let ev = evidence[attempt]
            let blockValid = field ev "blockValid"
            if (field ev "formal").ValueKind <> JsonValueKind.True || text "series" ev <> text "cache" series || (field ev "attempt").ValueKind <> JsonValueKind.Number || (field ev "attempt").GetDouble() <> float attempt || canonicalValue (field ev "warmup") <> canonicalValue (field series "warmup") || text "validity" ev <> "gh51-formal-v1" || canonicalValue blockValid <> canonicalValue validity[attempt] then invalidArg "evidence" "Invalid attempt metadata"
            let order = field ev "order"
            let permutations = [| [|0;1;2|]; [|0;2;1|]; [|1;0;2|]; [|1;2;0|]; [|2;0;1|]; [|2;1;0|] |]
            if groups.GetArrayLength() <> 3 || order.ValueKind <> JsonValueKind.Array || order.GetArrayLength() <> 3 then invalidArg "order" "Invalid order"
            let expectedOrder = permutations[attempt % 6] |> Array.map (fun i -> canonicalValue groups[i])
            if (order.EnumerateArray() |> Seq.map canonicalValue |> Seq.toArray) <> expectedOrder then invalidArg "order" "Unexpected order"
            let interrupted, withheld = (property "interrupted" ev).ValueKind = JsonValueKind.True, (property "withheld" ev).ValueKind = JsonValueKind.True
            if not interrupted && not withheld then
                let optional name = let value = property name ev in if value.ValueKind = JsonValueKind.Undefined then "" else "," + quote name + ":" + stringifyTree value
                let request = "{\"plan\":" + stringifyTree plan + ",\"series\":" + stringifyTree series + ",\"attempt\":" + string attempt + ",\"processRecords\":" + stringifyTree (field ev "processRecords") + ",\"isolation\":" + stringifyTree (field ev "isolation") + optional "isolationAfter" + optional "fixedAfter" + "}"
                use source = JsonDocument.Parse(request, JsonDocumentOptions(MaxDepth = 8192))
                use valid = JsonDocument.Parse(formalAttemptValidity source.RootElement, JsonDocumentOptions(MaxDepth = 8192))
                let expectedValid = field valid.RootElement "blockValid"
                if canonicalValue blockValid <> canonicalValue expectedValid || canonicalValue (field ev "invalidReasons") <> canonicalValue (field valid.RootElement "invalidReasons") then invalidArg "evidence" "Attempt validity mismatch"
                let stop = property "stop" ev
                if stop.ValueKind = JsonValueKind.Undefined || stop.ValueKind = JsonValueKind.Null then
                    if (field valid.RootElement "stop").ValueKind <> JsonValueKind.Null then invalidArg "stop" "Attempt stop mismatch"
                elif canonicalValue stop <> canonicalValue (field valid.RootElement "stop") then invalidArg "stop" "Attempt stop mismatch"
                use expectedSamples = JsonDocument.Parse(formalAttemptSamples source.RootElement, JsonDocumentOptions(MaxDepth = 8192))
                let sampleBlock = samples.EnumerateArray() |> Seq.skip (attempt * blockSize) |> Seq.take blockSize |> Seq.map canonicalValue |> Seq.toArray
                if sampleBlock <> (expectedSamples.RootElement.EnumerateArray() |> Seq.map canonicalValue |> Seq.toArray) then invalidArg "samples" "Attempt samples mismatch"
                use collectors = JsonDocument.Parse(formalAttemptCollectors source.RootElement, JsonDocumentOptions(MaxDepth = 8192))
                if canonicalValue (field ev "collectors") <> canonicalValue collectors.RootElement then invalidArg "collectors" "Attempt collectors mismatch"
                let workload = text "workload" (field plan "target")
                let readiness = if workload = "wrappers" then wrapperAttemptReadiness source.RootElement (expectedValid.ValueKind = JsonValueKind.True) else formalAttemptReadiness source.RootElement
                use ready = JsonDocument.Parse(readiness, JsonDocumentOptions(MaxDepth = 8192))
                if canonicalValue (field ev "readiness") <> canonicalValue ready.RootElement then invalidArg "readiness" "Attempt readiness mismatch"
                if expectedValid.ValueKind = JsonValueKind.True && (field ready.RootElement "ready").ValueKind <> JsonValueKind.True then
                    let key = text "method" ready.RootElement + " " + text "status" ready.RootElement
                    if not (notReady.ContainsKey key) then
                        notReady[key] <- ResizeArray<string>()
                        notReadyOrder.Add(key)
                    notReady[key].Add(text "cache" series + "-" + string attempt)
    let problems = field (field input "context") "problems"
    if problems.ValueKind <> JsonValueKind.Array then invalidArg "problems" "Expected problems"
    let prefix = "valid attempts not ready for measurement: "
    let actualProblems = problems.EnumerateArray() |> Seq.choose (fun x -> if x.ValueKind = JsonValueKind.String && (jsText x).StartsWith(prefix, StringComparison.Ordinal) then Some (jsText x) else None) |> Seq.toArray
    let expectedProblems = notReadyOrder |> Seq.map (fun key -> prefix + key + " in " + String.Join(", ", notReady[key])) |> Seq.toArray
    if actualProblems <> expectedProblems then invalidArg "problems" "Readiness problems mismatch"
    if expectedProblems.Length > 0 then
        let suffix = problems.EnumerateArray() |> Seq.skip (problems.GetArrayLength() - expectedProblems.Length) |> Seq.map (fun x -> if x.ValueKind = JsonValueKind.String then jsText x else "") |> Seq.toArray
        if suffix <> expectedProblems then invalidArg "problems" "Readiness problems order mismatch"
    formalReport input

let run args =
    match args with
    | _ when Array.length args > 0 && Array.head args = "installer-sign" -> MeasurementHost.InstallerTool.command (Array.tail args)
    | _ when Array.length args > 0 && (Array.head args = "host-observe" || Array.head args = "host-evidence-sign") -> MeasurementHost.HostQualificationTool.command (Array.head args) (Array.tail args)
    | [| "formal-attempt-collectors" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(formalAttemptCollectors doc.RootElement + "\n")
        0
    | [| "formal-attempt-readiness" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(formalAttemptReadiness doc.RootElement + "\n")
        0
    | [| "formal-attempt-samples" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(formalAttemptSamples doc.RootElement + "\n")
        0
    | [| "formal-attempt-validity" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(formalAttemptValidity doc.RootElement + "\n")
        0
    | [| "formal-collector-decode" |] ->
        use input = readJsonInput()
        checkDepth input.RootElement
        let record, target = field input.RootElement "record", field input.RootElement "target"
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(decodeCollector record target + "\n")
        0
    | [| "formal-frame-mismatch" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.Write(if formalFrameMismatch doc.RootElement then "true\n" else "false\n")
        0
    | [| "formal-environment-state" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(formalEnvironmentState doc.RootElement + "\n")
        0
    | [| "formal-process-state" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(formalProcessState doc.RootElement + "\n")
        0
    | [| "formal-collector-reasons" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(collectorReasons doc.RootElement + "\n")
        0
    | [| "formal-collector-fixed" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(collectorFixed doc.RootElement + "\n")
        0
    | [| "evidence-pair"; rawPath; evidencePath |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        let input = doc.RootElement
        let expected hashName =
            "{\"sha256\":" + (field input hashName).GetRawText() + ",\"planId\":" + (field input "planId").GetRawText() + ",\"runId\":" + (field input "runId").GetRawText() + "}"
        use rawExpected = JsonDocument.Parse(expected "rawSha256")
        use evidenceExpected = JsonDocument.Parse(expected "evidenceSha256")
        let raw = readRaw rawPath rawExpected.RootElement
        let evidence = blockEvidence evidenceExpected.RootElement (readBounded evidencePath rawLimit)
        use rawDoc = JsonDocument.Parse(raw, JsonDocumentOptions(MaxDepth = 8192))
        use evidenceDoc = JsonDocument.Parse(evidence, JsonDocumentOptions(MaxDepth = 8192))
        let block = (field evidenceDoc.RootElement "blockIndex").GetDouble()
        if (field rawDoc.RootElement "samples").EnumerateArray() |> Seq.exists (fun sample -> (field sample "block").GetDouble() <> block) then invalidArg "block" "Block mismatch"
        let result = "{\"raw\":" + raw + ",\"evidence\":" + evidence.TrimEnd() + "}"
        use output = JsonDocument.Parse(result, JsonDocumentOptions(MaxDepth = 8192))
        checkDepth output.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(stringifyTree output.RootElement + "\n")
        0
    | [| "historical-source"; root |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(historicalSource root doc.RootElement)
        0
    | [| "warm-source"; root |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.Write(warmSource root doc.RootElement)
        0
    | [| "block-evidence" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        let encoded = field doc.RootElement "evidenceBase64"
        if encoded.ValueKind <> JsonValueKind.String then invalidArg "evidenceBase64" "Expected string"
        let bytes = Convert.FromBase64String(jsText encoded)
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(blockEvidence doc.RootElement bytes)
        0
    | [| "block-evidence-file"; path |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        let bytes = readBounded path rawLimit
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(blockEvidence doc.RootElement bytes)
        0
    | [| "warm-pilot"; planPath; runId; manifestPath |] ->
        try
            Console.OutputEncoding <- UTF8Encoding(false)
            Console.Write(warmPilotCli planPath runId manifestPath)
            0
        with
        | DepthLimit -> reraise()
        | RawError _ -> reraise()
        | :? JsonException -> reraise()
        | :? ArgumentException -> reraise()
        | :? InvalidOperationException -> reraise()
        | :? Collections.Generic.KeyNotFoundException -> reraise()
        | :? FormatException -> reraise()
        | _ -> invalidArg "input" "Unsupported input"
    | args when args.Length > 1 && args[0] = "public-check-files" ->
        try publicCheckFiles args[1..] with
        | RawError _ -> reraise()
        | _ -> invalidArg "files" "Invalid files"
    | [| "public-check" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.Write(publicCheck doc.RootElement)
        0
    | [| "warm-files" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(warmFiles doc.RootElement)
        0
    | [| "warm-assemble" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        let input = doc.RootElement
        warmRules (field (field input "plan") "rules")
        let summarizer = field input "summarizer"
        if summarizer.ValueKind <> JsonValueKind.Object then invalidArg "summarizer" "Expected object"
        let report = warmReport input
        let json = "{\"summarizer\":" + stringifyTree summarizer + "," + report.Trim().Substring(1)
        use assembled = JsonDocument.Parse(json, JsonDocumentOptions(MaxDepth = 8192))
        checkDepth assembled.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(prettyJson assembled.RootElement + "\n")
        0
    | [| "warm-rules" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        warmRules doc.RootElement
        Console.Write("true\n")
        0
    | [| "warm-format" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(prettyJson doc.RootElement + "\n")
        0
    | [| "pilot-measure-fixture"; nodePath; scriptPath |] ->
        use input = readJsonInput()
        let bytes, plan = seriesPlan input.RootElement
        use plan = plan
        let id = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()
        let text name = (field input.RootElement name).GetString()
        if not (seriesApproved (field input.RootElement "approval") plan.RootElement id (text "platform") (text "hostSha256") (text "browserSha256")) then raise (RawError "unapproved-implementation")
        Console.Write(collectPilot plan.RootElement id nodePath scriptPath "unused-browser" "unused-playwright")
        0
    | [| "pilot-cleanup-fixture"; nodePath; scriptPath |] ->
        Console.Write(runPilotChild nodePath [scriptPath] (Directory.GetCurrentDirectory()) 10000)
        0
    | [| "pilot-timeout-fixture"; nodePath; scriptPath |] ->
        Console.Write(runPilotChild nodePath [scriptPath] (Directory.GetCurrentDirectory()) 200)
        0
    | [| "pilot-evidence-fixture" |] ->
        use input = readJsonInput()
        Console.Write(pilotEvidence input.RootElement)
        0
    | [| "pilot-child-fixture"; _; _ |] ->
        raise (RawError "cleanup-unconfirmed")
    | [| "pilot-runtime-fixture"; nodePath; playwrightPath |] ->
        use input = readJsonInput()
        verifyPilotRuntime input.RootElement nodePath playwrightPath
        Console.Write("true\n")
        0
    | [| "pilot-plan-run"; planPath; freeze; start; browserDll; browserPath; collectorPath; nodePath; playwrightPath; outputPath |] ->
        let bytes = readBounded planPath rawLimit
        use plan = JsonDocument.Parse(bytes, JsonDocumentOptions(MaxDepth = 8192))
        checkDepth plan.RootElement
        validateFsharpPilotPlan plan.RootElement
        if (field plan.RootElement "schema").GetString() <> "gh164-fsharp-pilot-v2" then invalidArg "plan" "Expected v2 pilot plan"
        pilotSeriesCli planPath freeze start browserDll browserPath collectorPath |> ignore
        if File.Exists(outputPath) || Directory.Exists(outputPath) || isLink outputPath then invalidArg "output" "Output exists"
        let rec sourceRoot (directory: DirectoryInfo) =
            if isNull directory then invalidArg "source" "No source checkout"
            elif File.Exists(Path.Combine(directory.FullName, "tools", "MeasurementHost", "MeasurementHost.fsproj")) then directory.FullName
            else sourceRoot directory.Parent
        let root = sourceRoot (DirectoryInfo(AppContext.BaseDirectory))
        let expectedCollector = Path.GetFullPath(Path.Combine(root, "runtimes", "threejs", "gh51-browser-runner.mjs"))
        let comparison = if OperatingSystem.IsWindows() then StringComparison.OrdinalIgnoreCase else StringComparison.Ordinal
        if not (String.Equals(Path.GetFullPath collectorPath, expectedCollector, comparison)) then invalidArg "collector" "Unexpected collector"
        let checkInputs () =
            for input in (field plan.RootElement "inputs").EnumerateArray() do
                let path = (field input "path").GetString()
                let expected = (field input "sha256").GetString()
                let actual = Convert.ToHexString(SHA256.HashData(readBounded (Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar))) rawLimit)).ToLowerInvariant()
                if actual <> expected then invalidArg "input" "Input changed"
        use source = JsonDocument.Parse("{\"planCommit\":" + stringifyTree (field (field plan.RootElement "source") "commit") + "}")
        let checkSource () = warmSourceChecked root source.RootElement None false |> ignore
        checkInputs ()
        if readBounded planPath rawLimit <> bytes then invalidArg "plan" "Plan changed"
        verifyPilotRuntime plan.RootElement nodePath playwrightPath
        let id = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()
        let output = collectPilot plan.RootElement id nodePath collectorPath browserPath playwrightPath
        if readBounded planPath rawLimit <> bytes then invalidArg "plan" "Plan changed"
        verifyPilotRuntime plan.RootElement nodePath playwrightPath
        validateLocalCollector plan.RootElement collectorPath
        checkInputs ()
        checkSource ()
        writeNewPilot outputPath output
        0
    | [| "pilot-series-check"; plan; freeze; start; browserDll; browserPath; collectorPath |] ->
        try
            Console.OutputEncoding <- UTF8Encoding(false)
            Console.Write(pilotSeriesCli plan freeze start browserDll browserPath collectorPath)
            0
        with
        | RawError _ -> reraise()
        | _ -> invalidArg "series" "Series check failed"
    | [| "pilot-series-fixture" |] ->
        try
            use input = readPilotJson()
            checkDepth input.RootElement
            let bytes, plan = seriesPlan input.RootElement
            use plan = plan
            let text name =
                let value = field input.RootElement name
                if value.ValueKind <> JsonValueKind.String then invalidArg name "Expected string"
                value.GetString()
            let planId = Convert.ToHexString(SHA256.HashData bytes).ToLowerInvariant()
            let mapping = property "approval" input.RootElement
            if not (seriesApproved mapping plan.RootElement planId (text "platform") (text "hostSha256") (text "browserSha256")) then raise (RawError "unapproved-implementation")
            let responses = field input.RootElement "responses"
            pilotRegistration (fun path -> field responses path) input.RootElement |> ignore
            validateLocalCollector plan.RootElement (text "collectorPath")
            seriesObservation plan.RootElement (field input.RootElement "observation") (text "platform")
            Console.Write("true\n")
            0
        with
        | :? JsonException | DepthLimit -> invalidArg "series" "Invalid series"
    | [| "pilot-registration" |] ->
        try
            use doc = readPilotJson()
            checkDepth doc.RootElement
            let documents = ResizeArray<JsonDocument>()
            use handler = new System.Net.Http.HttpClientHandler(AllowAutoRedirect = false, UseCookies = false)
            use client = new System.Net.Http.HttpClient(handler)
            try
                Console.OutputEncoding <- UTF8Encoding(false)
                Console.Write(pilotRegistration (githubRegistrationLookup documents client 30000) doc.RootElement)
                0
            finally
                for response in documents do response.Dispose()
        with
        | :? JsonException | DepthLimit -> invalidArg "registration" "Invalid registration"
    | [| "pilot-registration-http-fixture" |] ->
        try
            use doc = readPilotJson()
            checkDepth doc.RootElement
            let responses, http = field doc.RootElement "responses", field doc.RootElement "http"
            let status = (field http "status").GetInt32()
            let link, mode = (field http "link").GetString(), (field http "mode").GetString()
            let documents = ResizeArray<JsonDocument>()
            use handler = new RegistrationFixtureHandler(responses, status, link, mode)
            use client = new System.Net.Http.HttpClient(handler)
            try
                pilotRegistration (githubRegistrationLookup documents client 1000) doc.RootElement |> ignore
                Console.Write("true\n")
                0
            finally
                for response in documents do response.Dispose()
        with
        | :? JsonException | DepthLimit -> invalidArg "registration" "Invalid registration"
    | [| ("pilot-registration-fixture" | "pilot-registration-evidence-fixture") as operation |] ->
        try
            use doc = readPilotJson()
            checkDepth doc.RootElement
            let responses = field doc.RootElement "responses"
            if responses.ValueKind <> JsonValueKind.Object then invalidArg "responses" "Expected object"
            let names = objectEntries responses |> Array.map fst
            if names.Length <> (Array.distinct names).Length then invalidArg "responses" "Duplicate lookup"
            let evidence = pilotRegistration (fun path -> field responses path) doc.RootElement
            Console.Write(if operation = "pilot-registration-evidence-fixture" then evidence else "true\n")
            0
        with
        | :? JsonException | DepthLimit -> invalidArg "registration" "Invalid registration"
    | [| "formal-plan-create"; request; output |] ->
        try createPilotPublic true request output; 0
        with _ -> invalidArg "input" "Plan creation failed"
    | [| "formal-plan-create-fixture"; output |] ->
        try
            use doc = readPilotJson()
            checkDepth doc.RootElement
            let names = objectEntries doc.RootElement |> Array.map fst
            if names.Length <> 2 || Set.ofArray names <> set ["request";"facts"] then invalidArg "input" "Invalid fixture"
            writeNewPilot output (makeFormalPlan (field doc.RootElement "request") (field doc.RootElement "facts"))
            0
        with _ -> invalidArg "input" "Invalid fixture"
    | [| "pilot-plan-create"; request; output |] ->
        try createPilotPublic false request output; 0
        with _ -> invalidArg "input" "Plan creation failed"
    | [| "pilot-plan-create-fixture"; output |] ->
        try
            use doc = readPilotJson()
            checkDepth doc.RootElement
            let names = objectEntries doc.RootElement |> Array.map fst
            if names.Length <> 2 || Set.ofArray names <> set ["request";"facts"] then invalidArg "input" "Invalid fixture"
            writeNewPilot output (makePilotPlan (field doc.RootElement "request") (field doc.RootElement "facts"))
            0
        with _ -> invalidArg "input" "Invalid fixture"
    | [| "formal-plan-validate" |] ->
        try
            use doc = readPilotJson()
            checkDepth doc.RootElement
            validateFsharpFormalPlan doc.RootElement
            Console.Write("true\n")
            0
        with _ -> invalidArg "plan" "Invalid formal plan"
    | [| "pilot-plan-validate" |] ->
        try
            use doc = readPilotJson()
            checkDepth doc.RootElement
            validateFsharpPilotPlan doc.RootElement
            Console.Write("true\n")
            0
        with
        | :? JsonException | DepthLimit -> invalidArg "plan" "Invalid pilot plan"
    | [| "offline-plan" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(offlinePlan doc.RootElement)
        0
    | [| "pilot-report" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(pilotReport doc.RootElement)
        0
    | [| "formal-report" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        try Console.Write(verifiedFormalReport doc.RootElement)
        with DepthLimit -> invalidArg "stdoutBase64" "Collector depth exceeds limit"
        0
    | [| "formal-series" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(formalSeries doc.RootElement)
        0
    | [| "formal-progress" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.Write(formalProgress doc.RootElement)
        0
    | [| "paired-summary" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(pairedSummary doc.RootElement)
        0
    | [| "warm-report" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(warmReport doc.RootElement)
        0
    | [| "warm-settle" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(warmSettle doc.RootElement)
        0
    | [| "warm-comparison" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(warmComparison doc.RootElement)
        0
    | [| "warm-block-status" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(warmBlockStatus doc.RootElement)
        0
    | [| "block-problems" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(blockProblems doc.RootElement)
        0
    | [| "compare"; "--fixtures"; directory |] -> compareFixtures directory
    | [| "jsonl-write"; path |] ->
        use doc = readJsonInput()
        let header = field doc.RootElement "header"
        let samples = (field doc.RootElement "samples").EnumerateArray() |> Seq.toArray
        let bytes = encodeRaw header samples
        if isLink path then failRaw "raw-output-exists"
        let output =
            try new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)
            with :? IOException when File.Exists(path) || Directory.Exists(path) || isLink path -> failRaw "raw-output-exists"
        use output = output
        output.Write(bytes, 0, bytes.Length)
        0
    | [| "jsonl-read"; path |] ->
        use doc = readJsonInput()
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(readRaw path doc.RootElement)
        0
    | [| "wrapper-verdict" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(wrapperVerdict doc.RootElement)
        0
    | [| "wrapper-identity" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(wrapperIdentity doc.RootElement)
        0
    | [| "wrapper-applicability" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(wrapperApplicability doc.RootElement)
        0
    | [| "wrapper-observations" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(wrapperObservations doc.RootElement)
        0
    | [| "wrapper-input-cost" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(wrapperInputCost doc.RootElement)
        0
    | [| "wrapper-provenance" |] ->
        use doc = readJsonInput()
        checkDepth doc.RootElement
        Console.OutputEncoding <- UTF8Encoding(false)
        Console.Write(wrapperProvenance doc.RootElement)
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
        Console.Write(stringifyTree doc.RootElement)
        0
    | [| "fixture-hash" |] ->
        use doc = readJsonInput()
        let paths = (field doc.RootElement "paths").EnumerateArray() |> Seq.map (fun p -> if p.ValueKind <> JsonValueKind.String then invalidArg "paths" "Expected strings" else jsText p) |> Seq.toArray
        let files = field doc.RootElement "files"
        if files.ValueKind <> JsonValueKind.Object then invalidArg "files" "Expected an object"
        let digest (path: string) =
            if isNull path then invalidArg "path" "Expected a string"
            let value = (field files path).GetString()
            if isNull value || value.Length <> 64 || not (System.Text.RegularExpressions.Regex.IsMatch(value, "^[0-9a-f]{64}$")) then
                invalidArg "files" "Expected lowercase SHA-256"
            value
        if paths.Length = 1 then Console.Write(digest paths[0] + "\n")
        else
            let pairs = paths |> Array.map (fun path -> quote path + ":" + quote (digest path))
            let map = "{" + String.concat "," pairs + "}"
            use mapDoc = JsonDocument.Parse(map, JsonDocumentOptions(MaxDepth = 256))
            let bytes = Encoding.UTF8.GetBytes(stringifyTree mapDoc.RootElement)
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
    | arguments when arguments.Length > 0 && (arguments[0] = "formal-run" || arguments[0] = "formal-resume") ->
        match formalCommandWith (formalHost ()) (arguments[0] = "formal-resume") arguments[1..] with
        | None -> 0
        | Some code ->
            Console.Error.Write(code + "\n")
            1
    | _ ->
        Console.Error.Write("invalid-operation\n")
        1

[<EntryPoint>]
let main args =
    try run args with
    | DepthLimit -> Console.Error.Write("depth-limit\n"); 1
    | RawError code -> Console.Error.Write(code + "\n"); 1
    | :? JsonException -> Console.Error.Write("invalid-json\n"); 1
    | :? ArgumentException | :? InvalidOperationException | :? Collections.Generic.KeyNotFoundException | :? FormatException ->
        Console.Error.Write("invalid-input\n"); 1
    | ex ->
        let pilotBoundary =
            args.Length > 0 &&
            List.contains args[0] ["pilot-plan-run"; "pilot-runtime-fixture"; "pilot-evidence-fixture";
                                   "pilot-measure-fixture"; "pilot-cleanup-fixture"; "pilot-timeout-fixture";
                                   "pilot-plan-create"; "pilot-plan-create-fixture"]
        Console.Error.Write((if pilotBoundary then "invalid-input" else ex.Message) + "\n")
        1
