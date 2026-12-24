module MeasurementHost.AnchorRecordTests

open System.Text
open Xunit
open MeasurementHost.AnchorRecord

// GH-164 AC-9: the same record always has one versioned byte representation.
[<Fact>]
let ``anchor record has stable versioned encoding`` () =
    let record = { HostId = "host"; InstallId = "install"; OperationId = "op"; KeyId = "key" }
    let expected = "{\"version\":1,\"hostId\":\"host\",\"installId\":\"install\",\"operationId\":\"op\",\"keyId\":\"key\"}"
    Assert.Equal(expected, Encoding.UTF8.GetString(encode record))

// GH-164 AC-9: only complete, versioned canonical bytes are accepted.
[<Fact>]
let ``anchor record round trips and rejects malformed input`` () =
    let record = { HostId = "host"; InstallId = "install"; OperationId = "op"; KeyId = "key" }
    let bytes = encode record
    Assert.Equal(Some record, decode bytes)
    for bad in [ "{"; "{}"; "{\"version\":2,\"hostId\":\"host\",\"installId\":\"install\",\"operationId\":\"op\",\"keyId\":\"key\"}"; "{\"version\":1,\"version\":1,\"hostId\":\"host\",\"installId\":\"install\",\"operationId\":\"op\",\"keyId\":\"key\"}" ] do
        Assert.Equal(None, decode (Encoding.UTF8.GetBytes bad))
    Assert.Equal(None, decode bytes[0..bytes.Length-2])
