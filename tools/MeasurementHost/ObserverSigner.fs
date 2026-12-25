module MeasurementHost.ObserverSigner

open System.Security.Cryptography
open MeasurementHost.AnchorRecord
open MeasurementHost.AnchorService
open MeasurementHost.ObserverDirectory

type SignedCheckpoint = { Record: Checkpoint; Signature: byte array }
type Signer(store: DirectoryLog, initial: AnchorState, observerKey: ECDsa, observerKeyId: string, serviceKey: ECDsa, serviceKeyId: string) =
    member _.Head() : LogHead option = None
    member _.StartGeneration(basedOn: LogHead, generation: int64) : GenerationEntry option = None
    member _.RegisterServiceKey() = false
    member _.Append(record: Record, signature: byte array) : LogHead option = None
    member _.Seal(operationId: string) = false
    member _.Checkpoint() : SignedCheckpoint option = None
