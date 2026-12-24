module MeasurementHost.FileRootRegistry

open System
open MeasurementHost.FormalAttempt

type Root = { Plan: string; Run: string; Path: string; Identity: string; Ancestors: string list }
type Head = { Sequence: int64; Hash: string; Pending: bool }
type Operation = { Generation: Guid; Id: Guid; Expected: Head; Next: Head }
type IRegistryAnchor =
    abstract Read: unit -> Head option
    abstract Prepare: Operation -> bool
    abstract Confirm: Operation -> bool

type RefusingAnchor() =
    interface IRegistryAnchor with
        member _.Read() = None
        member _.Prepare(_) = false
        member _.Confirm(_) = false

type Store internal (directory: string, anchor: IRegistryAnchor, observe: string -> (string * string list) option, publish: string -> string -> byte array -> Publication) =
    member _.Read() : Root list option = None
    member _.Register(plan: string, run: string, path: string) = false
