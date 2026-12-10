namespace Morph.Core.Backend

open System
open System.Threading
open Morph.Core

// Validation reports the first known invalid field without changing the document.
module internal Validation =
    let private present value = not (obj.ReferenceEquals(value, null))
    let private finite value = Double.IsFinite value
    let private issue node field cause : ServiceDiagnostic option =
        Some { Code = "invalid-document"; Severity = "error"; NodeId = node; Field = field; Cause = cause }
    let private validColor (value: string) =
        isNull value ||
        ((value.Length = 7 || value.Length = 9) && value[0] = '#' &&
            value.AsSpan(1).ToString() |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
    let private styleIssue id (style: Style) =
        if not (present style) then None
        elif not (validColor style.background) then issue id "style.background" "Invalid color."
        elif not (validColor style.color) then issue id "style.color" "Invalid color."
        elif not (validColor style.imageTint) then issue id "style.imageTint" "Invalid color."
        elif not (isNull style.textAlign) && not (List.contains style.textAlign ["left"; "center"; "right"]) then issue id "style.textAlign" "Invalid alignment."
        elif not (isNull style.verticalAlign) && not (List.contains style.verticalAlign ["top"; "middle"; "bottom"]) then issue id "style.verticalAlign" "Invalid alignment."
        elif style.fontSize.HasValue && (not (finite style.fontSize.Value) || style.fontSize.Value <= 0.) then issue id "style.fontSize" "Font size must be finite and positive."
        elif not (isNull style.imageSlice) && (style.imageSlice.Length <> 4 || not (style.imageSlice |> Array.forall (fun n -> finite n && n >= 0. && n <= float Int32.MaxValue && Math.Floor(n) = n))) then issue id "style.imageSlice" "Image slice must contain four nonnegative integers."
        else None
    let diagnose (document: Document) =
        if not (present document) then issue null "document" "Document is null."
        elif document.version <> 1 then
            Some { Code = "unsupported-version"; Severity = "error"; NodeId = null; Field = "version"; Cause = document.version.ToString(Globalization.CultureInfo.InvariantCulture) }
        elif isNull document.name then issue null "name" "Document name is required."
        elif not (present document.viewport) then issue null "viewport" "Viewport is required."
        elif not (finite document.viewport.width) || document.viewport.width <= 0. then issue null "viewport.width" "Viewport width must be finite and positive."
        elif not (finite document.viewport.height) || document.viewport.height <= 0. then issue null "viewport.height" "Viewport height must be finite and positive."
        elif not (present document.root) then issue null "root" "Root is required."
        elif document.root.kind <> "panel" then issue document.root.id "kind" "Root must be a panel."
        else
            let ids = Collections.Generic.HashSet<string>(StringComparer.Ordinal)
            let rec node parentX parentY (item: Node) =
                if not (present item) then issue null "node" "Node is null."
                elif not (present item.layout) then issue item.id "layout" "Layout is required."
                elif not (present item.children) then issue item.id "children" "Children are required."
                elif String.IsNullOrEmpty(item.id) then issue item.id "id" "Node ID is required."
                elif not (ids.Add(item.id)) then issue item.id "id" "Node ID must be unique."
                elif not (List.contains item.kind ["panel"; "grid"; "label"; "button"; "icon"]) then issue item.id "kind" "Unsupported node kind."
                elif (item.kind = "label" || item.kind = "button") && isNull item.text then issue item.id "text" "Text is required."
                elif item.kind = "icon" && isNull item.icon then issue item.id "icon" "Icon is required."
                elif not (finite item.layout.x) then issue item.id "layout.x" "Coordinate must be finite."
                elif not (finite item.layout.y) then issue item.id "layout.y" "Coordinate must be finite."
                elif not (finite item.layout.width) || item.layout.width < 0. then issue item.id "layout.width" "Width must be finite and nonnegative."
                elif not (finite item.layout.height) || item.layout.height < 0. then issue item.id "layout.height" "Height must be finite and nonnegative."
                elif not (finite (parentX + item.layout.x)) then issue item.id "layout.x" "Absolute coordinate must be finite."
                elif not (finite (parentY + item.layout.y)) then issue item.id "layout.y" "Absolute coordinate must be finite."
                elif not (finite (parentX + item.layout.x + item.layout.width)) then issue item.id "layout.width" "Right edge must be finite."
                elif not (finite (parentY + item.layout.y + item.layout.height)) then issue item.id "layout.height" "Bottom edge must be finite."
                else
                    match styleIssue item.id item.style with
                    | Some error -> Some error
                    | None ->
                        let x = parentX + item.layout.x
                        let y = parentY + item.layout.y
                        item.children |> List.tryPick (node x y)
            node 0. 0. document.root
    let valid document = diagnose document |> Option.isNone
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

type internal InputResult = Handled of UiEvent option | Unsupported of ServiceDiagnostic

type internal InputFailureException(diagnostic: BackendDiagnostic) =
    inherit InvalidOperationException(diagnostic.Code)
    member _.Diagnostic = diagnostic

module internal InputDispatch =
    let step pointerAvailable keyboardAvailable (frame: FrameNode array) (focus: string) (item: BackendInput) =
        let empty = Unchecked.defaultof<BackendEvent>
        let noError = Unchecked.defaultof<BackendDiagnostic>
        if (item.Kind = BackendInputKind.PointerClick && not pointerAvailable) || (item.Kind = BackendInputKind.KeyDown && not keyboardAvailable) then
            let name = if item.Kind = BackendInputKind.PointerClick then BackendCapabilities.Pointer.Name else BackendCapabilities.KeyboardActivate.Name
            struct (focus, false, empty, BackendDiagnostic("unsupported-capability", "error", null, "input", name))
        elif item.Kind = BackendInputKind.PointerClick then
            if not (Double.IsFinite(item.X)) || not (Double.IsFinite(item.Y)) then
                struct (focus, false, empty, BackendDiagnostic("invalid-input", "error", null, "pointer", "Pointer coordinates must be finite."))
            else
                let mutable i = frame.Length - 1
                let mutable found = false
                let mutable value = empty
                while i >= 0 && not found do
                    let node = frame[i]
                    if node.Kind = "button" && node.Visible && not (String.IsNullOrEmpty node.Click)
                       && item.X >= node.X && item.X < node.X + node.Width && item.Y >= node.Y && item.Y < node.Y + node.Height
                       && item.X >= node.ClipX && item.X < node.ClipX + node.ClipWidth && item.Y >= node.ClipY && item.Y < node.ClipY + node.ClipHeight then
                        found <- true
                        value <- BackendEvent(node.Id, node.Click)
                    i <- i - 1
                struct ((if found then value.Id else null), found, value, noError)
        elif item.Kind = BackendInputKind.KeyDown then
            if item.Key <> "Enter" && item.Key <> " " then
                struct (focus, false, empty, BackendDiagnostic("unsupported-key", "error", null, "key", "Unsupported key."))
            else
                let mutable i = 0
                let mutable found = false
                let mutable value = empty
                while i < frame.Length && not found do
                    let node = frame[i]
                    if node.Id = focus && node.Kind = "button" && node.Visible && not (String.IsNullOrEmpty node.Click) then
                        found <- true
                        value <- BackendEvent(node.Id, node.Click)
                    i <- i + 1
                struct (focus, found, value, noError)
        else struct (focus, false, empty, BackendDiagnostic("unsupported-input", "error", null, "input", "Unknown input kind."))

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
module internal PublicDiagnostics =
    let ofService (value: ServiceDiagnostic) =
        BackendDiagnostic(value.Code, value.Severity, value.NodeId, value.Field, value.Cause)

type internal MemoryInstance(initial: Document, ?diagnosticSink: IDiagnosticSink, ?pointerAvailable: bool, ?keyboardAvailable: bool) =
    let pointerAvailable = defaultArg pointerAvailable true
    let keyboardAvailable = defaultArg keyboardAvailable true
    let ownerThread = Thread.CurrentThread.ManagedThreadId
    let identity = obj()
    let indices = System.Collections.Generic.Dictionary<string, int>(StringComparer.Ordinal)
    let mutable values: string array = Array.empty
    let gate = CallbackGate()
    let lifetime = InstanceLifetime(gate)
    let resources = new ResourceSession(gate, ?diagnosticSink = diagnosticSink)
    let resourceSlots = System.Collections.Generic.Dictionary<string, ResourceSession>(StringComparer.Ordinal)
    let publicResourceSlots = System.Collections.Generic.Dictionary<string, IBackendResourceSlot>(StringComparer.Ordinal)
    let mutable generation = 0L
    let mutable focusedId: string = null
    let mutable lastDiagnostic: ServiceDiagnostic option = None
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
    let reportInputFailure (diagnostic: BackendDiagnostic) =
        try
            if diagnosticSink.IsSome then
                gate.Enter()
                try
                    Diagnostics.report diagnosticSink.Value { Code = diagnostic.Code; Severity = diagnostic.Severity; NodeId = diagnostic.NodeId; Field = diagnostic.Field; Cause = diagnostic.Cause }
                finally gate.Exit()
            diagnostic
        with
        | :? OutOfMemoryException -> reraise ()
        | error -> BackendDiagnostic(diagnostic.Code, diagnostic.Severity, diagnostic.NodeId, diagnostic.Field, diagnostic.Cause + "; diagnostic sink failed: " + error.Message)
    member _.CreateTextSession(host: ITextHost, policy: TextPolicy, ?fallbackFontId: string) =
        check ()
        TextSession(host, policy, ?fallbackFontId = fallbackFontId, lifetime = lifetime, ?diagnosticSink = diagnosticSink)
    member _.ResourcesFor(slot: string) =
        check ()
        if String.IsNullOrEmpty(slot) then invalidArg "slot" "Resource slot is required."
        let mutable resource = Unchecked.defaultof<ResourceSession>
        if not (resourceSlots.TryGetValue(slot, &resource)) then
            resource <- new ResourceSession(gate, ?diagnosticSink = diagnosticSink)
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
    member _.SubmitFrame(sink: IBackendRenderSink) =
        check ()
        if obj.ReferenceEquals(sink, null) then nullArg "sink"
        let frame = Frame.build active indices values
        let commands = Array.zeroCreate<BackendRenderCommand> frame.Length
        for i = 0 to frame.Length - 1 do
            let node = frame[i]
            let slice =
                if isNull node.ImageSlice then Nullable()
                else Nullable(BackendImageSlice.Create(node.ImageSlice[0], node.ImageSlice[1], node.ImageSlice[2], node.ImageSlice[3]))
            let image = BackendRenderImage.Create(node.Image, node.ImageTint, slice)
            let text = BackendRenderText.Create(node.Text, node.Icon, node.Color, node.FontSize, node.TextAlign, node.VerticalAlign)
            commands[i] <- BackendRenderCommand.Create(node.Id, node.Kind,
                BackendRect.Create(node.X, node.Y, node.Width, node.Height),
                BackendRect.Create(node.ClipX, node.ClipY, node.ClipWidth, node.ClipHeight),
                node.Visible, node.Background, image, text)
        gate.Enter()
        try sink.Submit(ReadOnlySpan<BackendRenderCommand>(commands))
        finally gate.Exit()
    member _.SnapshotFrame() =
        check ()
        Frame.build active indices values
    member _.FocusedId =
        check ()
        focusedId
    member _.ClickAt(x: float, y: float) =
        check ()
        let struct (focus, emitted, value, failure) = InputDispatch.step pointerAvailable keyboardAvailable (Frame.build active indices values) focusedId (BackendInput.PointerClick(x, y))
        if not (obj.ReferenceEquals(failure, null)) then raise (InputFailureException(failure))
        focusedId <- focus
        if emitted then Some { Id = value.Id; Event = value.Event } else None
    member _.ActivateFocused() =
        check ()
        let struct (_, emitted, value, failure) = InputDispatch.step pointerAvailable keyboardAvailable (Frame.build active indices values) focusedId (BackendInput.KeyDown("Enter"))
        if not (obj.ReferenceEquals(failure, null)) then raise (InputFailureException(failure))
        if emitted then Some { Id = value.Id; Event = value.Event } else None
    member _.KeyDown(key: string) =
        check ()
        let struct (_, emitted, value, failure) = InputDispatch.step pointerAvailable keyboardAvailable (Frame.build active indices values) focusedId (BackendInput.KeyDown(key))
        if obj.ReferenceEquals(failure, null) then Handled(if emitted then Some { Id = value.Id; Event = value.Event } else None)
        else Unsupported { Code = failure.Code; Severity = failure.Severity; NodeId = failure.NodeId; Field = failure.Field; Cause = failure.Cause }
    member _.Document =
        check ()
        Snapshot.document active
    member _.LastDiagnostic =
        check ()
        lastDiagnostic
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
    member _.TryReplace(document: Document) =
        check ()
        match Validation.diagnose document with
        | Some diagnostic ->
            let reported =
                try
                    if diagnosticSink.IsSome then
                        gate.Enter()
                        try Diagnostics.report diagnosticSink.Value diagnostic
                        finally gate.Exit()
                    diagnostic
                with
                | :? OutOfMemoryException -> reraise ()
                | error -> { diagnostic with Cause = diagnostic.Cause + "; diagnostic sink failed: " + error.Message }
            lastDiagnostic <- Some reported
            Error reported
        | None ->
            let candidate = Snapshot.document document
            let newIndices, newValues = NodeIndex.create candidate
            resetResources false
            active <- candidate
            nodeIndices <- newIndices
            nodeValues <- newValues
            focusedId <- null
            generation <- generation + 1L
            lifetime.Invalidate()
            lastDiagnostic <- None
            Ok ()
    member this.Replace(document: Document) =
        match this.TryReplace(document) with Ok () -> true | Error _ -> false
    interface IBackendInstance with
        member this.SetState(key, value) = this.SetState(key, value)
        member this.GetState(key) = this.GetState(key)
        member this.SubmitFrame(sink) = this.SubmitFrame(sink)
        member this.TryReplace(document, diagnostic) =
            match this.TryReplace(document) with
            | Ok () ->
                diagnostic <- Unchecked.defaultof<BackendDiagnostic>
                true
            | Error error ->
                diagnostic <- PublicDiagnostics.ofService error
                false
    interface IBackendResources with
        member this.ResourcesFor(slot) =
            check ()
            if String.IsNullOrEmpty(slot) then invalidArg "slot" "Resource slot is required."
            let mutable result = Unchecked.defaultof<IBackendResourceSlot>
            if not (publicResourceSlots.TryGetValue(slot, &result)) then
                result <- PublicResourceSlot(this.ResourcesFor(slot)) :> IBackendResourceSlot
                publicResourceSlots.Add(slot, result)
            result
    interface IBackendText with
        member this.CreateTextSession(host, policy, fallbackFontId) =
            if obj.ReferenceEquals(host, null) then nullArg "host"
            let internalPolicy = { FontId = policy.FontId; Scale = policy.Scale; WrapWidth = policy.WrapWidth }
            let fallback = if isNull fallbackFontId then None else Some fallbackFontId
            let session = this.CreateTextSession(PublicTextHost(host), internalPolicy, ?fallbackFontId = fallback)
            PublicTextSession(session) :> IBackendTextSession
    interface IBackendInput with
        member _.Supports(capability) =
            check ()
            capability.Version = 1 && ((pointerAvailable && capability.Name = BackendCapabilities.Pointer.Name) || (keyboardAvailable && capability.Name = BackendCapabilities.KeyboardActivate.Name))
        member _.SupportsKey(key) =
            check ()
            keyboardAvailable && (key = "Enter" || key = " ")
        member _.FocusedId =
            check ()
            focusedId
        member _.TryDispatch(inputs, events, count, diagnostic) =
            check ()
            count <- 0
            diagnostic <- Unchecked.defaultof<BackendDiagnostic>
            let frame = Frame.build active indices values
            let mutable nextFocus = focusedId
            let mutable i = 0
            while i < inputs.Length && obj.ReferenceEquals(diagnostic, null) do
                let struct (focus, emitted, _, failure) = InputDispatch.step pointerAvailable keyboardAvailable frame nextFocus inputs[i]
                if not (obj.ReferenceEquals(failure, null)) then
                    diagnostic <- BackendDiagnostic(failure.Code, failure.Severity, failure.NodeId, failure.Field, failure.Cause + " (input[" + i.ToString(Globalization.CultureInfo.InvariantCulture) + "])")
                else
                    nextFocus <- focus
                    if emitted then count <- count + 1
                i <- i + 1
            if not (obj.ReferenceEquals(diagnostic, null)) then
                count <- 0
                diagnostic <- reportInputFailure diagnostic
                false
            elif events.Length < count then
                diagnostic <- reportInputFailure (BackendDiagnostic("buffer-too-small", "error", null, "events", "Output buffer cannot hold all events."))
                false
            else
                let mutable cursor = 0
                let mutable replayFocus = focusedId
                for index = 0 to inputs.Length - 1 do
                    let struct (focus, emitted, value, _) = InputDispatch.step pointerAvailable keyboardAvailable frame replayFocus inputs[index]
                    replayFocus <- focus
                    if emitted then
                        events[cursor] <- value
                        cursor <- cursor + 1
                focusedId <- nextFocus
                true
    interface IDisposable with
        member _.Dispose() =
            if Thread.CurrentThread.ManagedThreadId <> ownerThread then invalidOp "Instance must be used on its creating thread."
            gate.Check()
            focusedId <- null
            disposed <- true
            lifetime.MarkDisposed()
            resetResources true

type internal MemoryBackend(?renderAvailable: bool) =
    let canRender = defaultArg renderAvailable true
    new () = MemoryBackend(?renderAvailable = None)
    member _.TryCreate(document: Document, required: BackendCapability array, ?diagnosticSink: IDiagnosticSink) =
        let sink = defaultArg diagnosticSink null
        let fail (diagnostic: ServiceDiagnostic) : Result<MemoryInstance, ServiceDiagnostic> =
            try
                Diagnostics.report sink diagnostic
                Error diagnostic
            with
            | :? OutOfMemoryException -> reraise ()
            | error ->
                Error { diagnostic with Cause = diagnostic.Cause + "; diagnostic sink failed: " + error.Message }
        let error code field cause =
            fail { Code = code; Severity = "error"; NodeId = null; Field = field; Cause = cause }
        if obj.ReferenceEquals(document, null) then error "invalid-document" "document" "Document is null."
        elif document.version <> 1 then error "unsupported-version" "version" (document.version.ToString(Globalization.CultureInfo.InvariantCulture))
        elif not (Validation.valid document) then
            match Validation.diagnose document with
            | Some diagnostic -> fail diagnostic
            | None -> error "invalid-document" "document" "Document does not satisfy UIL v1."
        elif isNull required then error "invalid-capabilities" "capability" "Required capabilities are null."
        elif not canRender then error "unsupported-capability" "capability" BackendCapabilities.Render.Name
        else
            let mutable failureCode = null
            let mutable failureCause = null
            let mutable i = 0
            while i < required.Length && isNull failureCode do
                let capability = required[i]
                if not (BackendCapabilities.IsValidName(capability.Name)) then
                    failureCode <- "invalid-capability-name"
                    failureCause <- "Invalid capability name."
                elif capability.Version <= 0 then
                    failureCode <- "invalid-capability-version"
                    failureCause <- capability.Name + "@" + capability.Version.ToString(Globalization.CultureInfo.InvariantCulture)
                elif capability.Name <> BackendCapabilities.Render.Name && capability.Name <> BackendCapabilities.Text.Name && capability.Name <> BackendCapabilities.Resource.Name && capability.Name <> BackendCapabilities.Pointer.Name && capability.Name <> BackendCapabilities.KeyboardActivate.Name then
                    failureCode <- "unsupported-capability"
                    failureCause <- if isNull capability.Name then "<null>" else capability.Name
                elif capability.Version <> 1 then
                    failureCode <- "unsupported-capability-version"
                    failureCause <- capability.Name + "@" + capability.Version.ToString(Globalization.CultureInfo.InvariantCulture)
                i <- i + 1
            if not (isNull failureCode) then error failureCode "capability" failureCause
            else Ok (new MemoryInstance(document, ?diagnosticSink = diagnosticSink))
    member this.Create(document: Document) =
        match this.TryCreate(document, Array.empty) with
        | Ok instance -> instance
        | Error diagnostic -> invalidArg "document" diagnostic.Code

/// Reference backend for testing the public runtime contract.
/// Its API is a candidate pending the first stable package baseline.
[<Sealed>]
type InMemoryBackend() =
    let backend = MemoryBackend()
    let create document required (sink: IBackendDiagnosticSink) =
        let bridge =
            if obj.ReferenceEquals(sink, null) then None
            else Some { new IDiagnosticSink with
                            member _.Emit(value) =
                                sink.Emit(PublicDiagnostics.ofService value) }
        backend.TryCreate(document, required, ?diagnosticSink = bridge)
    interface IBackend with
        member this.TryCreate(document, required, instance, diagnostic) =
            (this :> IBackendWithDiagnostics).TryCreateWithDiagnostics(document, required, null, &instance, &diagnostic)
    interface IBackendWithDiagnostics with
        member _.TryCreateWithDiagnostics(document, required, sink, instance, diagnostic) =
            match create document required sink with
            | Ok memory ->
                instance <- memory :> IBackendInstance
                diagnostic <- Unchecked.defaultof<BackendDiagnostic>
                true
            | Error error ->
                instance <- Unchecked.defaultof<IBackendInstance>
                diagnostic <- PublicDiagnostics.ofService error
                false
