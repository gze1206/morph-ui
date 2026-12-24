module MeasurementHost.AnchorRecord

open System.IO
open System.Text.Json

type Record = { HostId: string; InstallId: string; OperationId: string; KeyId: string }

let encode (record: Record) : byte array =
    use stream = new MemoryStream()
    use writer = new Utf8JsonWriter(stream)
    writer.WriteStartObject()
    writer.WriteNumber("version", 1)
    writer.WriteString("hostId", record.HostId)
    writer.WriteString("installId", record.InstallId)
    writer.WriteString("operationId", record.OperationId)
    writer.WriteString("keyId", record.KeyId)
    writer.WriteEndObject()
    writer.Flush()
    stream.ToArray()

let decode (_: byte array) : Record option = None
