module MeasurementHost.ObserverReplay

open System.Security.Cryptography
open MeasurementHost.AnchorService
open MeasurementHost.AnchorRecord

type Replay = { Head: LogHead; State: AnchorState; Operations: Set<string> }
let decisionHash (record: Record) (signature: byte array) = ""
let replay (head: LogHead) (initial: AnchorState) (generation: int64) (keyId: string) (key: ECDsa) (entries: DecisionEntry list) : Replay option = None
