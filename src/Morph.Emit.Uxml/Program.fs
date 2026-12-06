#nowarn "9" // Native file metadata structs require explicit field offsets.

open System
open System.IO
open System.Text
open System.Text.Json
open System.Xml
open System.Xml.Linq
open System.Globalization
open System.ComponentModel
open System.Runtime.InteropServices
open Microsoft.Win32.SafeHandles

let required (e: JsonElement) (name: string) =
    match e.TryGetProperty name with
    | true, v -> v
    | _ -> failwithf "Missing required field: %s" name
let str (e: JsonElement) (name: string) =
    let value = required e name
    if value.ValueKind <> JsonValueKind.String then failwithf "Invalid %s: expected a string" name
    value.GetString()
let finiteNumber (e: JsonElement) (name: string) =
    let value = (required e name).GetDouble()
    if not (Double.IsFinite value) then failwithf "Invalid %s: expected a finite number" name
    value
let num (e: JsonElement) (name: string) = (finiteNumber e name).ToString("G17", CultureInfo.InvariantCulture)
let optional (e: JsonElement) (name: string) = match e.TryGetProperty name with true,v -> Some v | _ -> None
let private jsonOptions = JsonSerializerOptions(WriteIndented = true, NewLine = "\n")

type CapabilityDiagnostic = { id: string; field: string; reason: string }

let private emitWithReport report (json: string) =
    use doc = JsonDocument.Parse json
    let d = doc.RootElement
    if (required d "version").GetInt32() <> 1 then failwith "Unsupported version"
    str d "name" |> ignore
    let viewport = required d "viewport"
    let viewportWidth = finiteNumber viewport "width"
    let viewportHeight = finiteNumber viewport "height"
    if viewportWidth <= 0. || viewportHeight <= 0. then failwith "Invalid viewport size"
    let root = required d "root"
    if str root "kind" <> "panel" then failwith "Root must be a panel"
    let ids = Collections.Generic.HashSet<string>()
    let css = StringBuilder()
    let styles = Collections.Generic.Dictionary<string, string>()
    let events = Collections.Generic.Dictionary<string, string>()
    let bindings = Collections.Generic.Dictionary<string, Collections.Generic.Dictionary<string, string>>()
    let ui = XNamespace.Get "UnityEngine.UIElements"
    let rec node (n: JsonElement) =
        let id = str n "id"
        if id.Length = 0 then failwith "Empty node id"
        if not (ids.Add id) then failwithf "Duplicate id: %s" id
        let kind = str n "kind"
        let warn field reason = report { id = id; field = field; reason = reason }
        match optional n "bind" with
        | Some b ->
            let fields = Collections.Generic.Dictionary<string, string>()
            for name in ["text"; "width"; "visible"] do
                match optional b name with Some _ -> fields.Add(name, str b name) | None -> ()
            if (optional b "image").IsSome then
                warn "bind.image" "Image binding is omitted from the UXML export."
            bindings.Add(id, fields)
        | None -> ()
        let tag = match kind with "panel" | "grid" | "icon" -> "VisualElement" | "label" -> "Label" | "button" -> "Button" | _ -> failwithf "Invalid kind: %s" kind
        let el = XElement(ui + tag)
        el.SetAttributeValue(XName.Get "name", id)
        if kind = "label" || kind = "button" then el.SetAttributeValue(XName.Get "text", str n "text")
        if kind = "icon" then
            el.SetAttributeValue(XName.Get "tooltip", str n "icon")
            warn "icon" "The icon is represented by a VisualElement tooltip."
        if (optional n "grid").IsSome then
            warn "grid" "Grid metadata is omitted; children use their fixed UIL coordinates."
        match optional n "events" with
        | Some eventNode ->
            match optional eventNode "click" with
            | Some _ when kind = "button" -> events.Add(id, str eventNode "click")
            | Some _ -> warn "events.click" "Only button click declarations are exported."
            | None -> ()
        | None -> ()
        let layout = required n "layout"
        let geometry = [yield "position: absolute"; for key,prop in ["x","left";"y","top";"width","width";"height","height"] do yield sprintf "%s: %spx" prop (num layout key)]
        el.SetAttributeValue(XName.Get "style", String.concat "; " geometry + ";")
        let declarations = ResizeArray<string>()
        match optional n "style" with
        | Some style ->
            match optional style "clip" with
            | Some value when value.ValueKind = JsonValueKind.True ->
                warn "style.clip" "Clipping is omitted from the UXML export."
            | _ -> ()
            for field in ["textAlign"; "verticalAlign"] do
                if (optional style field).IsSome then
                    warn ("style." + field) "Text alignment is omitted from the UXML export."
            for key,prop in ["background","background-color";"color","color";"imageTint","-unity-background-image-tint-color"] do
                match optional style key with
                | Some value ->
                    let s = value.GetString()
                    if isNull s || not (System.Text.RegularExpressions.Regex.IsMatch(s, "^#([0-9a-fA-F]{6}|[0-9a-fA-F]{8})$")) then failwithf "Invalid color: %s" key
                    declarations.Add(sprintf "  %s: %s;" prop (s.ToLowerInvariant()))
                | None -> ()
            match optional style "fontSize" with Some _ -> declarations.Add(sprintf "  font-size: %spx;" (num style "fontSize")) | None -> ()
            match optional style "image" with
            | Some _ ->
                let path = str style "image"
                if String.IsNullOrWhiteSpace(path) || path |> Seq.exists Char.IsControl then failwith "Invalid image path"
                let escaped = path.Replace("\\", "\\\\").Replace("\"", "\\\"")
                declarations.Add(sprintf "  background-image: url(\"%s\");" escaped)
                declarations.Add("  -unity-background-scale-mode: stretch-to-fill;")
            | None -> ()
            match optional style "imageSlice" with
            | Some value ->
                if value.ValueKind <> JsonValueKind.Array || value.GetArrayLength() <> 4 then
                    failwith "imageSlice must contain four integers"
                for i, side in [0,"left"; 1,"top"; 2,"right"; 3,"bottom"] do
                    let margin = value[i]
                    let number =
                        match margin.ValueKind with
                        | JsonValueKind.Number ->
                            match margin.TryGetInt32() with
                            | true, number -> number
                            | _ -> failwith "imageSlice must contain four integers"
                        | _ -> failwith "imageSlice must contain four integers"
                    if number < 0 then failwith "imageSlice must be nonnegative"
                    declarations.Add(sprintf "  -unity-slice-%s: %d;" side number)
            | None -> ()
        | None -> ()
        let classes = ResizeArray<string>()
        if kind = "icon" then classes.Add("morph-icon")
        if declarations.Count > 0 then
            let key = String.concat "\n" declarations
            let cls =
                match styles.TryGetValue key with
                | true, existing -> existing
                | _ ->
                    let name = sprintf "morph-style-%d" styles.Count
                    styles.Add(key, name)
                    css.Append('.').Append(name).Append(" {\n").Append(key).Append("\n}\n\n") |> ignore
                    name
            classes.Add cls
        if classes.Count > 0 then el.SetAttributeValue(XName.Get "class", String.concat " " classes)
        for child in (required n "children").EnumerateArray() do el.Add(node child :> obj)
        el
    let container = XElement(ui + "UXML", XAttribute(XNamespace.Xmlns + "ui", ui.NamespaceName))
    container.Add(node root :> obj)
    let xml = StringBuilder()
    do
        use writer = XmlWriter.Create(xml, XmlWriterSettings(Indent = true, OmitXmlDeclaration = true, NewLineChars = "\n"))
        container.WriteTo(writer)
    xml.ToString() + "\n", css.ToString(), JsonSerializer.Serialize(events, jsonOptions) + "\n", JsonSerializer.Serialize(bindings, jsonOptions) + "\n"

let emit json = emitWithReport ignore json

module private FileIdentity =
    [<Struct; StructLayout(LayoutKind.Sequential)>]
    type WindowsFileId =
        val mutable Volume: uint64
        val mutable IdLow: uint64
        val mutable IdHigh: uint64

    // Linux statx has a fixed 256-byte ABI across supported architectures.
    [<Struct; StructLayout(LayoutKind.Explicit, Size = 256)>]
    type LinuxStatx =
        [<FieldOffset(0)>] val mutable Mask: uint32
        [<FieldOffset(32)>] val mutable Inode: uint64
        [<FieldOffset(136)>] val mutable DeviceMajor: uint32
        [<FieldOffset(140)>] val mutable DeviceMinor: uint32

    // Darwin's 64-bit-inode struct stat on x64 and arm64.
    [<Struct; StructLayout(LayoutKind.Explicit, Size = 144)>]
    type MacStat =
        [<FieldOffset(0)>] val mutable Device: uint32
        [<FieldOffset(8)>] val mutable Inode: uint64

    [<DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)>]
    extern SafeFileHandle private openWindowsFile(string path, uint32 access, FileShare share, nativeint security, uint32 disposition, uint32 flags, nativeint templateFile)

    [<DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)>]
    extern bool private getWindowsFileInfo(SafeFileHandle handle, int infoClass, WindowsFileId& info, uint32 size)

    [<DllImport("libc", EntryPoint = "statx", SetLastError = true)>]
    extern int private linuxStat(int directoryFd, string path, int flags, uint32 mask, LinuxStatx& info)

    [<DllImport("libc", EntryPoint = "syscall", SetLastError = true)>]
    extern nativeint private linuxStatSyscall(nativeint number, int directoryFd, string path, int flags, uint32 mask, LinuxStatx& info)

    [<DllImport("libc", EntryPoint = "stat$INODE64", SetLastError = true)>]
    extern int private macStatX64(string path, MacStat& info)

    [<DllImport("libc", EntryPoint = "stat", SetLastError = true)>]
    extern int private macStatArm64(string path, MacStat& info)

    let private cannotInspect path (error: int) =
        failwithf "Cannot check file identity for '%s': %s" path (Win32Exception(error).Message)

    let private windowsIdentity (path: string) =
        // Match .NET's extended-path handling for long names and trailing dots or spaces.
        let nativePath =
            if path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal) then path
            elif path.Length < 260 && not (path.EndsWith('.') || path.EndsWith(' ')) then path
            elif path.StartsWith(@"\\", StringComparison.Ordinal) then @"\\?\UNC\" + path.Substring(2)
            else @"\\?\" + path
        let openExisting = 3u
        let backupSemantics = 0x02000000u
        use handle = openWindowsFile(nativePath, 0u, FileShare.ReadWrite ||| FileShare.Delete, 0n, openExisting, backupSemantics, 0n)
        if handle.IsInvalid then
            match Marshal.GetLastPInvokeError() with
            | 2 | 3 -> None // ERROR_FILE_NOT_FOUND, ERROR_PATH_NOT_FOUND
            | error -> cannotInspect path error
        else
            let fileIdInfo = 18
            let mutable info = WindowsFileId()
            if not (getWindowsFileInfo(handle, fileIdInfo, &info, uint32 sizeof<WindowsFileId>)) then
                cannotInspect path (Marshal.GetLastPInvokeError())
            Some (info.Volume, info.IdLow, info.IdHigh)

    let private missingUnixFile path =
        match Marshal.GetLastPInvokeError() with
        | 2 | 20 -> None // ENOENT, ENOTDIR
        | error -> cannotInspect path error

    let private linuxStatxNumber () =
        // Linux UAPI numbers for runtimes whose libc does not export statx.
        match RuntimeInformation.ProcessArchitecture with
        | Architecture.X64 -> 332n
        | Architecture.X86 | Architecture.Ppc64le -> 383n
        | Architecture.Arm | Architecture.Armv6 -> 397n
        | Architecture.Arm64 | Architecture.LoongArch64 | Architecture.RiscV64 -> 291n
        | Architecture.S390x -> 379n
        | arch -> failwithf "File identity is unavailable on Linux %O without libc statx." arch

    let tryGet path =
        if OperatingSystem.IsWindows() then windowsIdentity path
        elif OperatingSystem.IsLinux() then
            let currentDirectory = -100 // AT_FDCWD
            let inode = 0x100u // STATX_INO
            let mutable info = LinuxStatx()
            let result =
                try nativeint (linuxStat(currentDirectory, path, 0, inode, &info))
                with :? EntryPointNotFoundException ->
                    linuxStatSyscall(linuxStatxNumber (), currentDirectory, path, 0, inode, &info)
            if result <> 0n then missingUnixFile path
            elif info.Mask &&& inode = 0u then failwithf "File identity is unavailable for '%s'." path
            else Some (uint64 info.DeviceMajor, uint64 info.DeviceMinor, info.Inode)
        elif OperatingSystem.IsMacOS() then
            let mutable info = MacStat()
            let result =
                if RuntimeInformation.ProcessArchitecture = Architecture.Arm64 then macStatArm64(path, &info)
                else macStatX64(path, &info)
            if result <> 0 then missingUnixFile path
            else Some (uint64 info.Device, info.Inode, 0UL)
        else
            failwith "Diagnostics path validation requires Windows, Linux or macOS."

let private validateDiagnosticPath (args: string array) =
    let diagnosticPath = Path.GetFullPath args[5]
    let otherPaths = args[0..4] |> Array.map Path.GetFullPath
    let comparison = if OperatingSystem.IsWindows() then StringComparison.OrdinalIgnoreCase else StringComparison.Ordinal
    let rejectCollision () = failwith "Diagnostics path must refer to a different file from the input and other outputs."
    if otherPaths |> Array.exists (fun path -> String.Equals(path, diagnosticPath, comparison)) then
        rejectCollision ()
    match FileIdentity.tryGet diagnosticPath with
    | Some identity when otherPaths |> Array.exists (fun path -> FileIdentity.tryGet path = Some identity) ->
        rejectCollision ()
    | _ -> ()

[<EntryPoint>]
let main args =
    try
        if args.Length <> 5 && args.Length <> 6 then
            failwith "Usage: Morph.Emit.Uxml <input.json> <output.uxml> <output.uss> <events.json> <bindings.json> [diagnostics.json]"
        if args.Length = 6 then validateDiagnosticPath args
        let input = File.ReadAllText args[0]
        let diagnostics = ResizeArray<CapabilityDiagnostic>()
        let uxml, uss, eventJson, bindingJson =
            if args.Length = 6 then emitWithReport diagnostics.Add input else emit input
        File.WriteAllText(args[1], uxml)
        File.WriteAllText(args[2], uss)
        File.WriteAllText(args[3], eventJson)
        File.WriteAllText(args[4], bindingJson)
        if args.Length = 6 then
            File.WriteAllText(args[5], JsonSerializer.Serialize(diagnostics, jsonOptions) + "\n")
        0
    with e -> eprintfn "%s" e.Message; 1
