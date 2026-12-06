namespace Morph.Core.Backend

open System
open System.Threading
open Morph.Core

// Internal prototype: the public contract is reviewed after browser prototypes.
type internal MemoryInstance(initial: Document) =
    let owner = Thread.CurrentThread.ManagedThreadId
    let mutable active = initial
    let mutable disposed = false
    let check () =
        if Thread.CurrentThread.ManagedThreadId <> owner then invalidOp "Instance must be used on its creating thread."
        if disposed then raise (ObjectDisposedException("MemoryInstance"))
    member _.Document =
        check ()
        active
    member _.Replace(document: Document) =
        check ()
        if obj.ReferenceEquals(document, null) || document.version <> 1 then false
        else
            active <- document
            true
    interface IDisposable with
        member _.Dispose() =
            if Thread.CurrentThread.ManagedThreadId <> owner then invalidOp "Instance must be used on its creating thread."
            disposed <- true

type internal MemoryBackend() =
    member _.Create(document: Document) =
        if obj.ReferenceEquals(document, null) || document.version <> 1 then invalidArg "document" "Unsupported document."
        new MemoryInstance(document)
