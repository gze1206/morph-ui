namespace Morph.Core.Backend

open System
open System.Threading
open Morph.Core

// Preliminary checks; full UIL validation and structured diagnostics are still pending.
module internal Validation =
    let valid (document: Document) =
        let present value = not (obj.ReferenceEquals(value, null))
        let finite value = Double.IsFinite value
        let ids = System.Collections.Generic.HashSet<string>()
        let validColor (value: string) =
            isNull value ||
            ((value.Length = 7 || value.Length = 9) && value[0] = '#' &&
                value.AsSpan(1).ToString() |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
        let validStyle (style: Style) =
            not (present style) ||
            (validColor style.background && validColor style.color && validColor style.imageTint
             && (isNull style.textAlign || List.contains style.textAlign ["left"; "center"; "right"])
             && (isNull style.verticalAlign || List.contains style.verticalAlign ["top"; "middle"; "bottom"])
             && (not style.fontSize.HasValue || (finite style.fontSize.Value && style.fontSize.Value > 0.))
             && (isNull style.imageSlice || (style.imageSlice.Length = 4 && style.imageSlice |> Array.forall (fun n -> finite n && n >= 0. && n <= float Int32.MaxValue && Math.Floor(n) = n))))
        let rec node (item: Node) =
            present item && present item.layout && present item.children
            && not (String.IsNullOrEmpty item.id) && ids.Add item.id
            && List.contains item.kind ["panel"; "grid"; "label"; "button"; "icon"]
            && (item.kind <> "label" && item.kind <> "button" || not (isNull item.text))
            && (item.kind <> "icon" || not (isNull item.icon))
            && validStyle item.style
            && finite item.layout.x && finite item.layout.y
            && finite item.layout.width && item.layout.width >= 0.
            && finite item.layout.height && item.layout.height >= 0.
            && List.forall node item.children
        present document && document.version = 1 && not (isNull document.name) && present document.viewport
        && finite document.viewport.width && document.viewport.width > 0.
        && finite document.viewport.height && document.viewport.height > 0.
        && present document.root && document.root.kind = "panel" && node document.root
// UIL records are mutable from C#; instance snapshots must not alias caller data.
module internal Snapshot =
    let copyOptional (value: 'a) (copy: 'a -> 'a) =
        if obj.ReferenceEquals(value, null) then value else copy value
    let rec node (item: Node) =
        { item with
            layout = { item.layout with x = item.layout.x }
            style = copyOptional item.style (fun style ->
                { style with imageSlice = if isNull style.imageSlice then null else Array.copy style.imageSlice })
            events = copyOptional item.events (fun events -> { events with click = events.click })
            grid = copyOptional item.grid (fun grid -> { grid with columns = grid.columns })
            bind = copyOptional item.bind (fun binding -> { binding with text = binding.text })
            children = List.map node item.children }
    let document (item: Document) =
        { item with viewport = { item.viewport with width = item.viewport.width }; root = node item.root }
// In-memory observations for fixture validation; not a public drawing protocol.
[<Struct>]
type internal FrameNode =
    { Id: string; Kind: string; X: float; Y: float; Width: float; Height: float
      ClipX: float; ClipY: float; ClipWidth: float; ClipHeight: float
      Visible: bool; Background: string; Image: string; ImageSlice: float array; ImageTint: string; Text: string; Icon: string
      Color: string; FontSize: Nullable<float>; TextAlign: string; VerticalAlign: string; Click: string }

module internal Frame =
    let private state (indices: System.Collections.Generic.Dictionary<string, int>) (values: string array) key =
        let mutable index = 0
        if not (isNull key) && indices.TryGetValue(key, &index) then values[index] else null

    let private resolveText indices values (template: string) =
        if isNull template then null else
        let output = System.Text.StringBuilder(template.Length)
        let mutable i = 0
        while i < template.Length do
            if template[i] = '{' then
                let mutable j = i + 1
                while j < template.Length && template[j] <> '{' && template[j] <> '}' do j <- j + 1
                if j < template.Length && template[j] = '}' && j > i + 1 then
                    let value = state indices values (template.Substring(i + 1, j - i - 1))
                    if not (isNull value) then output.Append(value) |> ignore
                    i <- j + 1
                else
                    output.Append(template[i]) |> ignore
                    i <- i + 1
            else
                output.Append(template[i]) |> ignore
                i <- i + 1
        output.ToString()
    let rec private visit (output: System.Collections.Generic.List<FrameNode>) (indices: System.Collections.Generic.Dictionary<string, int>) (values: string array) (item: Node) x y clipX clipY clipW clipH parentVisible =
        let x = x + item.layout.x
        let y = y + item.layout.y
        let binding = item.bind
        let boundWidth = if obj.ReferenceEquals(binding, null) then null else state indices values binding.width
        let mutable factor = 1.
        if not (isNull boundWidth) then
            let mutable parsed = 0.
            if Double.TryParse(boundWidth, Globalization.NumberStyles.Float, Globalization.CultureInfo.InvariantCulture, &parsed) && Double.IsFinite(parsed) then
                factor <- Math.Clamp(parsed, 0., 1.)
        let width = item.layout.width * factor
        let visibleValue = if obj.ReferenceEquals(binding, null) then null else state indices values binding.visible
        let visible = parentVisible && not (String.Equals(visibleValue, "false", StringComparison.OrdinalIgnoreCase))
        let style = item.style
        let image = if obj.ReferenceEquals(style, null) then null else style.image
        let boundImage = if obj.ReferenceEquals(binding, null) then null else state indices values binding.image
        let image = if String.IsNullOrEmpty(boundImage) then image else boundImage
        let background = if obj.ReferenceEquals(style, null) then null else style.background
        let imageTint = if obj.ReferenceEquals(style, null) then null else style.imageTint
        let color = if obj.ReferenceEquals(style, null) then null else style.color
        let fontSize = if obj.ReferenceEquals(style, null) then Nullable() else style.fontSize
        let textAlign = if obj.ReferenceEquals(style, null) then null else style.textAlign
        let verticalAlign = if obj.ReferenceEquals(style, null) then null else style.verticalAlign
        let text = if obj.ReferenceEquals(binding, null) || isNull binding.text then item.text else resolveText indices values binding.text
        let imageSlice = if obj.ReferenceEquals(style, null) || isNull style.imageSlice then null else Array.copy style.imageSlice
        let click = if obj.ReferenceEquals(item.events, null) then null else item.events.click
        let clipped = not (obj.ReferenceEquals(style, null)) && style.clip
        let left = if clipped then max clipX x else clipX
        let top = if clipped then max clipY y else clipY
        let right = if clipped then min (clipX + clipW) (x + width) else clipX + clipW
        let bottom = if clipped then min (clipY + clipH) (y + item.layout.height) else clipY + clipH
        let clipW = max 0. (right - left)
        let clipH = max 0. (bottom - top)
        output.Add({ Id = item.id; Kind = item.kind; X = x; Y = y; Width = width; Height = item.layout.height
                     ClipX = left; ClipY = top; ClipWidth = clipW; ClipHeight = clipH
                     Visible = visible; Background = background; Image = image; ImageSlice = imageSlice; ImageTint = imageTint; Text = text
                     Icon = item.icon; Color = color; FontSize = fontSize; TextAlign = textAlign; VerticalAlign = verticalAlign; Click = click })
        for child in item.children do visit output indices values child x y left top clipW clipH visible

    let build (document: Document) (indices: System.Collections.Generic.Dictionary<string, int>) (values: string array) =
        let output = System.Collections.Generic.List<FrameNode>()
        visit output indices values document.root 0. 0. 0. 0. document.viewport.width document.viewport.height true
        output.ToArray()

// Internal transport prototype; the sink may read the span only during Submit.
[<Struct>]
type internal DrawCommand =
    val NodeIndex: int
    val private Frame: FrameNode
    new(index, x: float) = { NodeIndex = index; Frame = { Unchecked.defaultof<FrameNode> with X = x } }
    new(index, frame: FrameNode) = { NodeIndex = index; Frame = frame }
    member this.Id = this.Frame.Id
    member this.Kind = this.Frame.Kind
    member this.Text = this.Frame.Text
    member this.ImageTint = this.Frame.ImageTint
    member this.Icon = this.Frame.Icon
    member this.Color = this.Frame.Color
    member this.FontSize = this.Frame.FontSize
    member this.TextAlign = this.Frame.TextAlign
    member this.VerticalAlign = this.Frame.VerticalAlign
    member this.X = this.Frame.X
    member this.Y = this.Frame.Y
    member this.Width = this.Frame.Width
    member this.Height = this.Frame.Height
    member this.ClipX = this.Frame.ClipX
    member this.ClipY = this.Frame.ClipY
    member this.ClipWidth = this.Frame.ClipWidth
    member this.ClipHeight = this.Frame.ClipHeight
    member this.Visible = this.Frame.Visible
    member this.Background = this.Frame.Background
    member this.Image = this.Frame.Image
    member this.ImageSlice = this.Frame.ImageSlice

type internal IRenderSink =
    abstract Submit: ReadOnlySpan<DrawCommand> -> unit

type internal MemoryRenderSink() =
    let commands = System.Collections.Generic.List<DrawCommand>()
    interface IRenderSink with
        member _.Submit(batch: ReadOnlySpan<DrawCommand>) =
            commands.Clear()
            for i = 0 to batch.Length - 1 do
                commands.Add(batch[i])
    member _.Snapshot() = commands.ToArray()
[<Struct>]
type internal UiEvent = { Id: string; Event: string }

[<Struct>]
type internal InputDiagnostic = { Code: string; Severity: string; NodeId: string; Field: string; Cause: string }

type internal InputResult = Handled of UiEvent option | Unsupported of InputDiagnostic

// Internal prototypes: public contracts are reviewed after browser prototypes.
[<Struct>]
type internal StateKey =
    val Owner: obj
    val Generation: int64
    val Index: int
    new(owner, generation, index) = { Owner = owner; Generation = generation; Index = index }

[<Struct>]
type internal NodeKey =
    val Owner: obj
    val Generation: int64
    val Index: int
    new(owner, generation, index) = { Owner = owner; Generation = generation; Index = index }

[<Struct>]
type internal NodeInfo = { Id: string; Kind: string; X: float; Y: float; Width: float; Height: float }

module internal NodeIndex =
    let create (document: Document) =
        let indices = System.Collections.Generic.Dictionary<string, int>(StringComparer.Ordinal)
        let nodes = System.Collections.Generic.List<NodeInfo>()
        let rec visit (item: Node) =
            indices.Add(item.id, nodes.Count)
            nodes.Add({ Id = item.id; Kind = item.kind; X = item.layout.x; Y = item.layout.y; Width = item.layout.width; Height = item.layout.height })
            for child in item.children do visit child
        visit document.root
        indices, nodes.ToArray()
type internal MemoryInstance(initial: Document) =
    let ownerThread = Thread.CurrentThread.ManagedThreadId
    let identity = obj()
    let indices = System.Collections.Generic.Dictionary<string, int>(StringComparer.Ordinal)
    let mutable values: string array = Array.empty
    let gate = CallbackGate()
    let lifetime = InstanceLifetime(gate)
    let resources = new ResourceSession(gate)
    let resourceSlots = System.Collections.Generic.Dictionary<string, ResourceSession>(StringComparer.Ordinal)
    let mutable generation = 0L
    let mutable focusedId: string = null
    let mutable active = Snapshot.document initial
    let mutable nodeIndices, nodeValues = NodeIndex.create active
    let mutable disposed = false
    let check () =
        if Thread.CurrentThread.ManagedThreadId <> ownerThread then invalidOp "Instance must be used on its creating thread."
        if disposed then raise (ObjectDisposedException("MemoryInstance"))
        gate.Check()
    let checkKey (key: StateKey) =
        if not (obj.ReferenceEquals(key.Owner, identity)) || key.Generation <> generation || key.Index < 0 || key.Index >= indices.Count then
            invalidArg "key" "State key is stale or belongs to another instance."
    let resetResources dispose =
        let failures = System.Collections.Generic.List<exn>()
        let apply (resource: ResourceSession) =
            try
                if dispose then (resource :> IDisposable).Dispose() else resource.Reset()
            with error -> failures.Add(error)
        apply resources
        for slot in resourceSlots.Values do apply slot
        if failures.Count > 0 then raise (AggregateException(failures))
    member _.CreateTextSession(host: ITextHost, policy: TextPolicy, ?fallbackFontId: string) =
        check ()
        TextSession(host, policy, ?fallbackFontId = fallbackFontId, lifetime = lifetime)
    member _.ResourcesFor(slot: string) =
        check ()
        if String.IsNullOrEmpty(slot) then invalidArg "slot" "Resource slot is required."
        let mutable resource = Unchecked.defaultof<ResourceSession>
        if not (resourceSlots.TryGetValue(slot, &resource)) then
            resource <- new ResourceSession(gate)
            resourceSlots.Add(slot, resource)
        resource
    member _.Resources =
        check ()
        resources
    member _.SubmitFrame(sink: IRenderSink) =
        check ()
        if obj.ReferenceEquals(sink, null) then nullArg "sink"
        let frame = Frame.build active indices values
        let commands = Array.zeroCreate<DrawCommand> frame.Length
        for i = 0 to frame.Length - 1 do commands[i] <- DrawCommand(i, frame[i])
        gate.Enter()
        try sink.Submit(ReadOnlySpan<DrawCommand>(commands))
        finally gate.Exit()
    member _.SnapshotFrame() =
        check ()
        Frame.build active indices values
    member _.FocusedId =
        check ()
        focusedId
    member _.ClickAt(x: float, y: float) =
        check ()
        let frame = Frame.build active indices values
        let mutable i = frame.Length - 1
        let mutable found = None
        while i >= 0 && found.IsNone do
            let node = frame[i]
            if node.Kind = "button" && node.Visible && not (String.IsNullOrEmpty(node.Click))
               && x >= node.X && x < node.X + node.Width && y >= node.Y && y < node.Y + node.Height
               && x >= node.ClipX && x < node.ClipX + node.ClipWidth && y >= node.ClipY && y < node.ClipY + node.ClipHeight then
                found <- Some { Id = node.Id; Event = node.Click }
            i <- i - 1
        focusedId <- match found with Some item -> item.Id | None -> null
        found
    member _.ActivateFocused() =
        check ()
        let frame = Frame.build active indices values
        let mutable i = 0
        let mutable found = None
        while i < frame.Length && found.IsNone do
            let node = frame[i]
            if node.Id = focusedId && node.Kind = "button" && node.Visible && not (String.IsNullOrEmpty(node.Click)) then
                found <- Some { Id = node.Id; Event = node.Click }
            i <- i + 1
        found
    member this.KeyDown(key: string) =
        check ()
        if key = "Enter" || key = " " then Handled(this.ActivateFocused())
        else Unsupported { Code = "unsupported-key"; Severity = "warning"; NodeId = null; Field = "key"; Cause = key }
    member _.Document =
        check ()
        Snapshot.document active
    member _.ResolveNode(id: string) =
        check ()
        if isNull id then nullArg "id"
        let mutable index = 0
        if not (nodeIndices.TryGetValue(id, &index)) then invalidArg "id" "Unknown node ID."
        NodeKey(identity, generation, index)
    member _.GetNode(key: NodeKey) =
        check ()
        if not (obj.ReferenceEquals(key.Owner, identity)) || key.Generation <> generation || key.Index < 0 || key.Index >= nodeValues.Length then
            invalidArg "key" "Node key is stale or belongs to another instance."
        nodeValues[key.Index]
    member _.ResolveKey(key: string) =
        check ()
        if isNull key then nullArg "key"
        let mutable index = 0
        if not (indices.TryGetValue(key, &index)) then
            index <- indices.Count
            if index = values.Length then
                let capacity = max 4 (values.Length * 2)
                Array.Resize(&values, capacity)
            indices.Add(key, index)
        StateKey(identity, generation, index)
    member _.SetValue(key: StateKey, value: string) =
        check ()
        checkKey key
        values[key.Index] <- value
    member _.GetValue(key: StateKey) =
        check ()
        checkKey key
        values[key.Index]
    member this.SetState(key: string, value: string) =
        this.SetValue(this.ResolveKey(key), value)
    member this.GetState(key: string) =
        check ()
        let mutable index = 0
        if indices.TryGetValue(key, &index) then values[index] else null
    member _.Replace(document: Document) =
        check ()
        if not (Validation.valid document) then false
        else
            let candidate = Snapshot.document document
            let newIndices, newValues = NodeIndex.create candidate
            resetResources false
            active <- candidate
            nodeIndices <- newIndices
            nodeValues <- newValues
            focusedId <- null
            generation <- generation + 1L
            lifetime.Invalidate()
            true
    interface IDisposable with
        member _.Dispose() =
            if Thread.CurrentThread.ManagedThreadId <> ownerThread then invalidOp "Instance must be used on its creating thread."
            gate.Check()
            focusedId <- null
            disposed <- true
            lifetime.MarkDisposed()
            resetResources true

type internal MemoryBackend() =
    member _.TryCreate(document: Document, required: string array, ?diagnosticSink: IDiagnosticSink) =
        let sink = defaultArg diagnosticSink null
        let error code field cause : Result<MemoryInstance, ServiceDiagnostic> =
            let diagnostic: ServiceDiagnostic = { Code = code; Severity = "error"; NodeId = null; Field = field; Cause = cause }
            try
                Diagnostics.report sink diagnostic
                Error diagnostic
            with error ->
                Error { diagnostic with Cause = diagnostic.Cause + "; diagnostic sink failed: " + error.Message }
        if obj.ReferenceEquals(document, null) then error "invalid-document" "document" "Document is null."
        elif document.version <> 1 then error "unsupported-version" "version" (document.version.ToString(Globalization.CultureInfo.InvariantCulture))
        elif not (Validation.valid document) then error "invalid-document" "document" "Document does not satisfy UIL v1."
        elif isNull required then error "invalid-capabilities" "capability" "Required capabilities are null."
        else
            let mutable missing = null
            let mutable i = 0
            while i < required.Length && isNull missing do
                let capability = required[i]
                if capability <> "render" && capability <> "pointer" && capability <> "keyboard.activate" then
                    missing <- if isNull capability then "<null>" else capability
                i <- i + 1
            if not (isNull missing) then error "unsupported-capability" "capability" missing
            else Ok (new MemoryInstance(document))
    member this.Create(document: Document) =
        match this.TryCreate(document, Array.empty) with
        | Ok instance -> instance
        | Error diagnostic -> invalidArg "document" diagnostic.Code