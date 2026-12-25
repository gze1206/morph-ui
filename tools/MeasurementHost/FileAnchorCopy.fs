module MeasurementHost.FileAnchorCopy

open MeasurementHost.AnchorService
open MeasurementHost.FormalAttempt

type Store internal (_directory: string, _initial: LogHead, _publish: string -> string -> byte array -> Publication) =
    interface IGenerationCopy with
        member _.ReadHead() = None
        member _.Append(_) = false
