module MeasurementHost.AnchorRecordTests

open System.Text
open System.Security.Cryptography
open Microsoft.FSharp.Reflection
open Xunit
open MeasurementHost.AnchorRecord

// GH-164 AC-9: the same record always has one versioned byte representation.
[<Fact>]
let ``anchor record has stable versioned encoding`` () =
    let record = { HostId = "host"; InstallId = "install"; OperationId = "op"; KeyId = "key"; Expected = "old"; Requested = "new"; Decision = "applied"; Sequence = 1L; PreviousHash = "hash"; ServiceGeneration = 1L }
    let expected = "{\"version\":1,\"hostId\":\"host\",\"installId\":\"install\",\"operationId\":\"op\",\"keyId\":\"key\",\"expected\":\"old\",\"requested\":\"new\",\"decision\":\"applied\",\"sequence\":1,\"previousHash\":\"hash\",\"serviceGeneration\":1}"
    Assert.Equal(expected, Encoding.UTF8.GetString(encode record))

// GH-164 AC-9: only complete, versioned canonical bytes are accepted.
[<Fact>]
let ``anchor record round trips and rejects malformed input`` () =
    let record = { HostId = "host"; InstallId = "install"; OperationId = "op"; KeyId = "key"; Expected = "old"; Requested = "new"; Decision = "applied"; Sequence = 1L; PreviousHash = "hash"; ServiceGeneration = 1L }
    let bytes = encode record
    Assert.Equal(Some record, decode bytes)
    for bad in [ "{"; "{}"; "{\"version\":2,\"hostId\":\"host\",\"installId\":\"install\",\"operationId\":\"op\",\"keyId\":\"key\",\"expected\":\"old\",\"requested\":\"new\",\"decision\":\"applied\",\"sequence\":1,\"previousHash\":\"hash\",\"serviceGeneration\":1}"; "{\"version\":1,\"version\":1,\"hostId\":\"host\",\"installId\":\"install\",\"operationId\":\"op\",\"keyId\":\"key\",\"expected\":\"old\",\"requested\":\"new\",\"decision\":\"applied\",\"sequence\":1,\"previousHash\":\"hash\",\"serviceGeneration\":1}" ] do
        Assert.Equal(None, decode (Encoding.UTF8.GetBytes bad))
    Assert.Equal(None, decode bytes[0..bytes.Length-2])

// GH-164 AC-9: signatures bind every canonical byte to the supplied key.
[<Fact>]
let ``signature rejects changed bytes missing signature and wrong key`` () =
    use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    use wrongKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let record = { HostId = "host"; InstallId = "install"; OperationId = "op"; KeyId = "key"; Expected = "old"; Requested = "new"; Decision = "applied"; Sequence = 1L; PreviousHash = "hash"; ServiceGeneration = 1L }
    let bytes = encode record
    let signature = key.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
    Assert.True(verify key bytes signature)
    Assert.False(verify wrongKey bytes signature)
    Assert.False(verify key bytes [||])
    let altered = encode { record with OperationId = "other" }
    Assert.False(verify key altered signature)

// GH-164 AC-9: a decision must bind the values and log position, not only identifiers.
[<Fact>]
let ``decision record includes its complete decision and log position`` () =
    let fields = FSharpType.GetRecordFields(typeof<Record>) |> Array.map _.Name |> Set.ofArray
    for name in ["Expected"; "Requested"; "Decision"; "Sequence"; "PreviousHash"; "ServiceGeneration"] do
        Assert.Contains(name, fields)
