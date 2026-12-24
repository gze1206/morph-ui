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
