open System
open System.IO
open System.Text
open System.Text.Json
open System.Xml
open System.Xml.Linq
open System.Globalization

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

[<EntryPoint>]
let main args =
    try
        if args.Length <> 5 && args.Length <> 6 then
            failwith "Usage: Morph.Emit.Uxml <input.json> <output.uxml> <output.uss> <events.json> <bindings.json> [diagnostics.json]"
        if args.Length = 6 then
            let diagnosticPath = Path.GetFullPath args[5]
            let comparison = if OperatingSystem.IsWindows() then StringComparison.OrdinalIgnoreCase else StringComparison.Ordinal
            if args[0..4] |> Array.exists (fun path -> String.Equals(Path.GetFullPath path, diagnosticPath, comparison)) then
                failwith "Diagnostics path must differ from the input and other output paths."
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
