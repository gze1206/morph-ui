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
        let rec node (item: Node) =
            present item && present item.layout && present item.children
            && not (String.IsNullOrWhiteSpace item.id) && ids.Add item.id
            && List.contains item.kind ["panel"; "grid"; "label"; "button"; "icon"]
            && finite item.layout.x && finite item.layout.y
            && finite item.layout.width && item.layout.width >= 0.
            && finite item.layout.height && item.layout.height >= 0.
            && List.forall node item.children
        present document && document.version = 1 && present document.viewport
        && finite document.viewport.width && document.viewport.width > 0.
        && finite document.viewport.height && document.viewport.height > 0.
        && present document.root && document.root.kind = "panel" && node document.root
// Internal prototype: the public contract is reviewed after browser prototypes.
type internal MemoryInstance(initial: Document) =
    let owner = Thread.CurrentThread.ManagedThreadId
    let state = System.Collections.Generic.Dictionary<string, string>()
    let mutable active = initial
    let mutable disposed = false
    let check () =
        if Thread.CurrentThread.ManagedThreadId <> owner then invalidOp "Instance must be used on its creating thread."
        if disposed then raise (ObjectDisposedException("MemoryInstance"))
    member _.Document =
        check ()
        active
    member _.SetState(key: string, value: string) =
        check ()
        state[key] <- value
    member _.GetState(key: string) =
        check ()
        match state.TryGetValue key with
        | true, value -> value
        | false, _ -> null
    member _.Replace(document: Document) =
        check ()
        if not (Validation.valid document) then false
        else
            active <- document
            true
    interface IDisposable with
        member _.Dispose() =
            if Thread.CurrentThread.ManagedThreadId <> owner then invalidOp "Instance must be used on its creating thread."
            disposed <- true

type internal MemoryBackend() =
    member _.Create(document: Document) =
        if not (Validation.valid document) then invalidArg "document" "Invalid or unsupported document."
        new MemoryInstance(document)
