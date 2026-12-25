module MeasurementHost.ObserverDirectory

type ReadResult = Missing | Corrupt | Found of byte array

type DirectoryLog(root: string) =
    member _.TryCreate(sequence: int64, bytes: byte array) = false
    member _.Read(sequence: int64) = Missing
