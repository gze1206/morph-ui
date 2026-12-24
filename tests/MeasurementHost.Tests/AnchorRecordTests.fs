module MeasurementHost.AnchorRecordTests

open System.Text
open System.Security.Cryptography
open Microsoft.FSharp.Reflection
open Xunit
open MeasurementHost.AnchorRecord

// GH-164 AC-9: the same record always has one versioned byte representation.
[<Fact>]
let ``anchor record has stable versioned encoding`` () =
    let record = { HostId = "host"; InstallId = "install"; OperationId = "op"; KeyId = "key"; Expected = "old"; Requested = "new"; Decision = "applied"; Sequence = 1L; PreviousHash = String.replicate 64 "a"; ServiceGeneration = 1L }
    let expected = "{\"version\":1,\"hostId\":\"host\",\"installId\":\"install\",\"operationId\":\"op\",\"keyId\":\"key\",\"expected\":\"old\",\"requested\":\"new\",\"decision\":\"applied\",\"sequence\":1,\"previousHash\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"serviceGeneration\":1}"
    Assert.Equal(expected, Encoding.UTF8.GetString(encode record))
    Assert.Equal("9E168925E8124DD45BEEB689916F606E9EB3B7B7F948EED4A671934FEA0A3856", System.Convert.ToHexString(SHA256.HashData(encode record)))

// GH-164 AC-9: only complete, versioned canonical bytes are accepted.
[<Fact>]
let ``anchor record round trips and rejects malformed input`` () =
    let record = { HostId = "host"; InstallId = "install"; OperationId = "op"; KeyId = "key"; Expected = "old"; Requested = "new"; Decision = "applied"; Sequence = 1L; PreviousHash = String.replicate 64 "a"; ServiceGeneration = 1L }
    let bytes = encode record
    Assert.Equal(Some record, decode bytes)
    for bad in [ "{"; "{}"; "{\"version\":2,\"hostId\":\"host\",\"installId\":\"install\",\"operationId\":\"op\",\"keyId\":\"key\",\"expected\":\"old\",\"requested\":\"new\",\"decision\":\"applied\",\"sequence\":1,\"previousHash\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"serviceGeneration\":1}"; "{\"version\":1,\"version\":1,\"hostId\":\"host\",\"installId\":\"install\",\"operationId\":\"op\",\"keyId\":\"key\",\"expected\":\"old\",\"requested\":\"new\",\"decision\":\"applied\",\"sequence\":1,\"previousHash\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"serviceGeneration\":1}" ] do
        Assert.Equal(None, decode (Encoding.UTF8.GetBytes bad))
    Assert.Equal(None, decode bytes[0..bytes.Length-2])
    let text = Encoding.UTF8.GetString bytes
    for bad in [ text.Replace("\"keyId\":\"key\"", "\"keyId\":\"\""); text.Replace("\"decision\":\"applied\"", "\"decision\":\"other\""); text.Replace("\"sequence\":1", "\"sequence\":-1"); text + " "; text.Replace("\"version\":1", "\"version\":1,\"extra\":0") ] do
        Assert.Equal(None, decode (Encoding.UTF8.GetBytes bad))

// GH-164 AC-9: signatures bind every canonical byte to the supplied key.
[<Fact>]
let ``signature rejects changed bytes missing signature and wrong key`` () =
    use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    use wrongKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let record = { HostId = "host"; InstallId = "install"; OperationId = "op"; KeyId = "key"; Expected = "old"; Requested = "new"; Decision = "applied"; Sequence = 1L; PreviousHash = String.replicate 64 "a"; ServiceGeneration = 1L }
    let bytes = encode record
    let signature = key.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
    Assert.True(verifyForKey "key" key bytes signature)
    Assert.False(verifyForKey "key" wrongKey bytes signature)
    Assert.False(verifyForKey "key" key bytes [||])
    let altered = encode { record with OperationId = "other" }
    Assert.False(verifyForKey "key" key altered signature)
    for altered in [ { record with HostId = "other" }; { record with InstallId = "other" }; { record with KeyId = "other" }; { record with Expected = "other" }; { record with Requested = "other" }; { record with Decision = "not-applied" }; { record with Sequence = 2L }; { record with PreviousHash = String.replicate 64 "b" }; { record with ServiceGeneration = 2L } ] do
        Assert.False(verifyForKey altered.KeyId key (encode altered) signature)

// GH-164 AC-9: a decision must bind the values and log position, not only identifiers.
[<Fact>]
let ``decision record includes its complete decision and log position`` () =
    let fields = FSharpType.GetRecordFields(typeof<Record>) |> Array.map _.Name |> Set.ofArray
    for name in ["Expected"; "Requested"; "Decision"; "Sequence"; "PreviousHash"; "ServiceGeneration"] do
        Assert.Contains(name, fields)

// GH-164 AC-9: the trusted key identity must be bound to the record.
[<Fact>]
let ``verification requires a trusted key identity`` () =
    use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let record = { HostId = "host"; InstallId = "install"; OperationId = "op"; KeyId = "key"; Expected = "old"; Requested = "new"; Decision = "applied"; Sequence = 1L; PreviousHash = String.replicate 64 "a"; ServiceGeneration = 1L }
    let bytes = encode record
    let signature = key.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
    Assert.True(verifyForKey "key" key bytes signature)
    Assert.False(verifyForKey "other" key bytes signature)

[<Fact>]
let ``default verifier refuses all records`` () =
    Assert.False(refusing [||] [||])

[<Fact>]
let ``previous hash must be a lowercase sha256`` () =
    let record = { HostId = "host"; InstallId = "install"; OperationId = "op"; KeyId = "key"; Expected = "old"; Requested = "new"; Decision = "applied"; Sequence = 1L; PreviousHash = "hash"; ServiceGeneration = 1L }
    Assert.Equal(None, decode (encode record))
    Assert.Equal(None, decode (encode { record with PreviousHash = String.replicate 64 "A" }))

[<Fact>]
let ``oversized records are rejected`` () =
    let record = { HostId = String.replicate 65536 "a"; InstallId = "install"; OperationId = "op"; KeyId = "key"; Expected = "old"; Requested = "new"; Decision = "applied"; Sequence = 1L; PreviousHash = String.replicate 64 "a"; ServiceGeneration = 1L }
    Assert.Equal(None, decode (encode record))

[<Fact>]
let ``encoding rejects an unpaired surrogate`` () =
    let record = { HostId = System.String([| char 0xD800 |]); InstallId = "install"; OperationId = "op"; KeyId = "key"; Expected = "old"; Requested = "new"; Decision = "applied"; Sequence = 1L; PreviousHash = String.replicate 64 "a"; ServiceGeneration = 1L }
    Assert.ThrowsAny<System.ArgumentException>(fun () -> encode record |> ignore) |> ignore
