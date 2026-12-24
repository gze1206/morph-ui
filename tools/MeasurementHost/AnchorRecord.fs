module MeasurementHost.AnchorRecord

open System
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

let decode (bytes: byte array) : Record option =
    try
        if isNull bytes || bytes.Length > 65536 then None else
        use doc = JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
        let root = doc.RootElement
        let names = root.EnumerateObject() |> Seq.map _.Name |> Seq.toArray
        if names <> [| "version"; "hostId"; "installId"; "operationId"; "keyId" |] then None
        elif root.GetProperty("version").GetInt32() <> 1 then None
        else
            let record = { HostId = root.GetProperty("hostId").GetString(); InstallId = root.GetProperty("installId").GetString(); OperationId = root.GetProperty("operationId").GetString(); KeyId = root.GetProperty("keyId").GetString() }
            if [record.HostId; record.InstallId; record.OperationId; record.KeyId] |> List.exists String.IsNullOrWhiteSpace then None
            elif encode record <> bytes then None
            else Some record
    with _ -> None

let verify (key: System.Security.Cryptography.ECDsa) (bytes: byte array) (signature: byte array) =
    try
        not (isNull key) && not (isNull signature) && signature.Length = 64
        && key.ExportParameters(false).Curve.Oid.Value = "1.2.840.10045.3.1.7"
        && (decode bytes).IsSome
        && key.VerifyData(bytes, signature, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
    with _ -> false
