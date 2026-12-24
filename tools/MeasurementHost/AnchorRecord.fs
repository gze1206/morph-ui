module MeasurementHost.AnchorRecord

type Record = { HostId: string; InstallId: string; OperationId: string; KeyId: string }

let encode (_: Record) : byte array = [||]
