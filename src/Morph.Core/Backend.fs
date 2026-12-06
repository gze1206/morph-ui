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
        let validStyle (style: Style) =
            not (present style) || isNull style.imageSlice ||
            (style.imageSlice.Length = 4 && style.imageSlice |> Array.forall (fun n -> finite n && n >= 0. && n <= float Int32.MaxValue && Math.Floor(n) = n))
        let rec node (item: Node) =
            present item && present item.layout && present item.children
            && not (String.IsNullOrWhiteSpace item.id) && ids.Add item.id
            && List.contains item.kind ["panel"; "grid"; "label"; "button"; "icon"]
            && (item.kind <> "label" && item.kind <> "button" || not (isNull item.text))
            && (item.kind <> "icon" || not (isNull item.icon))
            && validStyle item.style
            && finite item.layout.x && finite item.layout.y
            && finite item.layout.width && item.layout.width >= 0.
            && finite item.layout.height && item.layout.height >= 0.
            && List.forall node item.children
        present document && document.version = 1 && present document.viewport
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
// Internal prototypes: public contracts are reviewed after browser prototypes.
[<Struct>]
type internal StateKey =
    val Owner: obj
    val Generation: int64
    val Index: int
    new(owner, generation, index) = { Owner = owner; Generation = generation; Index = index }

type internal MemoryInstance(initial: Document) =
    let ownerThread = Thread.CurrentThread.ManagedThreadId
    let identity = obj()
    let indices = System.Collections.Generic.Dictionary<string, int>(StringComparer.Ordinal)
    let mutable values: string array = Array.empty
    let mutable generation = 0L
    let mutable active = Snapshot.document initial
    let mutable disposed = false
    let check () =
        if Thread.CurrentThread.ManagedThreadId <> ownerThread then invalidOp "Instance must be used on its creating thread."
        if disposed then raise (ObjectDisposedException("MemoryInstance"))
    let checkKey (key: StateKey) =
        if not (obj.ReferenceEquals(key.Owner, identity)) || key.Generation <> generation || key.Index < 0 || key.Index >= indices.Count then
            invalidArg "key" "State key is stale or belongs to another instance."
    member _.Document =
        check ()
        Snapshot.document active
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
            active <- Snapshot.document document
            generation <- generation + 1L
            true
    interface IDisposable with
        member _.Dispose() =
            if Thread.CurrentThread.ManagedThreadId <> ownerThread then invalidOp "Instance must be used on its creating thread."
            disposed <- true

type internal MemoryBackend() =
    member _.Create(document: Document) =
        if not (Validation.valid document) then invalidArg "document" "Invalid or unsupported document."
        new MemoryInstance(document)
// A minimal transport experiment, not the complete UIL render representation.
[<Struct>]
type internal DrawCommand =
    val NodeIndex: int
    val X: float
    new(nodeIndex, x) = { NodeIndex = nodeIndex; X = x }

type internal IRenderSink =
    abstract Submit: ReadOnlySpan<DrawCommand> -> unit

type internal MemoryRenderSink() =
    let commands = System.Collections.Generic.List<DrawCommand>()
    interface IRenderSink with
        member _.Submit(batch: ReadOnlySpan<DrawCommand>) =
            for i = 0 to batch.Length - 1 do
                commands.Add(batch[i])
    member _.Snapshot() = commands.ToArray()
