module MeasurementHost.AnchorRecordTests

open System.Text
open System.Security.Cryptography
open Microsoft.FSharp.Reflection
open Xunit
open MeasurementHost.AnchorRecord

let private domain = Encoding.ASCII.GetBytes "morph-ui.gh-164.anchor-record.v1\000"
let private order = System.Numerics.BigInteger.Parse("0FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551", System.Globalization.NumberStyles.HexNumber)
let private scalar (bytes: byte array) = System.Numerics.BigInteger(System.ReadOnlySpan<byte>(bytes), true, true)
let private field (value: System.Numerics.BigInteger) =
    let bytes = value.ToByteArray(true, true)
    Array.append (Array.zeroCreate (32 - bytes.Length)) bytes
let private signRecord (key: ECDsa) (bytes: byte array) = sign key bytes
// Signs an arbitrary input in the low-S form, so only the input differs from an accepted signature.
let private signLowS (key: ECDsa) (input: byte array) =
    let signature = key.SignData(input, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
    let s = scalar signature[32..]
    if s <= order / System.Numerics.BigInteger(2) then signature else Array.append signature[..31] (field (order - s))

// Reproduced failing output of the first eight red commits: docs/gh-164-anchor-record-red-evidence.md
// GH-164 AC-9: the same record always has one versioned byte representation.
[<Fact>]
let ``anchor record has stable versioned encoding`` () =
    let record = { HostId = "host"; InstallId = "install"; OperationId = "op"; KeyId = "key"; Expected = "old"; Requested = "new"; Decision = "applied"; Sequence = 1L; PreviousHash = String.replicate 64 "a"; ServiceGeneration = 1L }
    let expected = "{\"version\":1,\"kind\":\"decision\",\"hostId\":\"host\",\"installId\":\"install\",\"operationId\":\"op\",\"keyId\":\"key\",\"expected\":\"old\",\"requested\":\"new\",\"decision\":\"applied\",\"sequence\":1,\"previousHash\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"serviceGeneration\":1}"
    Assert.Equal(expected, Encoding.UTF8.GetString(encode record))
    Assert.Equal("7609FF3C17C1B6A76C314628E03A9F7815901F65A2B2472A612888FAA07BC991", System.Convert.ToHexString(SHA256.HashData(encode record)))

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
    let signature = signRecord key bytes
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
    let signature = signRecord key bytes
    Assert.True(verifyForKey "key" key bytes signature)
    Assert.False(verifyForKey "other" key bytes signature)

// GH-164 AC-9: a signature is bound to the anchor-record domain and the decision kind.
[<Fact>]
let ``signature is bound to its domain and record kind`` () =
    use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let record = { HostId = "host"; InstallId = "install"; OperationId = "op"; KeyId = "key"; Expected = "old"; Requested = "new"; Decision = "applied"; Sequence = 1L; PreviousHash = String.replicate 64 "a"; ServiceGeneration = 1L }
    let bytes = encode record
    Assert.Equal("2E1142C1C3E608657232173D3809C4CB7BEBD85A8FD445764F23E1D323E91D06", System.Convert.ToHexString(SHA256.HashData(Array.append domain bytes)))
    Assert.True(verifyForKey "key" key bytes (signRecord key bytes))
    let otherDomain = Encoding.ASCII.GetBytes "morph-ui.gh-164.anchor-checkpoint.v1\000"
    for input in [ bytes; Array.append otherDomain bytes ] do
        let signature = signLowS key input
        Assert.True(scalar signature[32..] <= order / System.Numerics.BigInteger(2))
        Assert.True(key.VerifyData(input, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
        Assert.False(verifyForKey "key" key bytes signature)
    let text = Encoding.UTF8.GetString bytes
    for changed in [ text.Replace("\"kind\":\"decision\"", "\"kind\":\"checkpoint\""); text.Replace("\"kind\":\"decision\"", "\"kind\":\"Decision\""); text.Replace("\"kind\":\"decision\",", "") ] do
        let changed = Encoding.UTF8.GetBytes changed
        Assert.NotEqual<byte array>(bytes, changed)
        Assert.Equal(None, decode changed)
        Assert.False(verifyForKey "key" key changed (signRecord key changed))

// GH-164 AC-9: each equivalent (r, s) / (r, n-s) pair has one accepted representation: 64-byte r||s with 1 <= s <= n/2.
// Randomized ECDSA can still produce several valid low-S signatures for the same record.
[<Fact>]
let ``signature accepts only the low-S fixed-length form`` () =
    use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let record = { HostId = "host"; InstallId = "install"; OperationId = "op"; KeyId = "key"; Expected = "old"; Requested = "new"; Decision = "applied"; Sequence = 1L; PreviousHash = String.replicate 64 "a"; ServiceGeneration = 1L }
    let bytes = encode record
    let input = Array.append domain bytes
    for _ in 1..32 do
        let signature = signRecord key bytes
        Assert.Equal(64, signature.Length)
        Assert.True(scalar signature[32..] <= order / System.Numerics.BigInteger(2), "signing must produce the low-S form")
        Assert.True(verifyForKey "key" key bytes signature)
        let high = Array.append signature[..31] (field (order - scalar signature[32..]))
        Assert.True(key.VerifyData(input, high, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
        Assert.False(verifyForKey "key" key bytes high)
    let signature = signRecord key bytes
    let der = key.SignData(input, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)
    for bad in [ der; signature[..62]; Array.append signature [| 0uy |]; Array.append signature[..31] (Array.zeroCreate 32); Array.append (Array.zeroCreate 32) signature[32..]; Array.append (field order) signature[32..]; Array.append signature[..31] (field order) ] do
        Assert.False(verifyForKey "key" key bytes bad)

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

// GH-164 AC-9: storage proofs have a fixed canonical byte representation.
[<Fact>]
let ``storage proof accepts fixed canonical vector`` () =
    let vector = "{\"version\":1,\"kind\":\"storage-proof\",\"hostId\":\"host\",\"operationId\":\"op\",\"receiptHash\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"sequence\":2,\"previousHash\":\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\",\"decisionSequence\":1,\"previousProofHash\":\"cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc\",\"serviceGeneration\":1,\"keyId\":\"key\"}"
    let methodInfo = typeof<Record>.DeclaringType.GetMethod("validateStorageProof")
    Assert.NotNull(methodInfo)
    Assert.True(unbox<bool> (methodInfo.Invoke(null, [| box (Encoding.UTF8.GetBytes vector) |])))

// GH-164 AC-9: the storage proof signature binds every field and the record kind.
[<Fact>]
let ``storage proof signatures bind all fields`` () =
    let proof: StorageProof = { HostId = "host"; OperationId = "op"; ReceiptHash = String.replicate 64 "a"; Sequence = 2L; PreviousHash = String.replicate 64 "b"; DecisionSequence = 1L; PreviousProofHash = String.replicate 64 "c"; ServiceGeneration = 1L; KeyId = "key" }
    let bytes = encodeStorageProof proof
    Assert.Equal("F44499701F14D52433BD51ED5C254526EE70FEF9C2EDB05817567266AC304554", System.Convert.ToHexString(SHA256.HashData(bytes)))
    Assert.Equal(Some proof, decodeStorageProof bytes)
    use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let signature = sign key bytes
    Assert.True(verifyStorageProofForKey "key" key bytes signature)
    let altered = [ { proof with HostId = "other" }; { proof with OperationId = "other" }; { proof with ReceiptHash = String.replicate 64 "d" }; { proof with Sequence = 3L }; { proof with PreviousHash = String.replicate 64 "d" }; { proof with DecisionSequence = 2L }; { proof with PreviousProofHash = String.replicate 64 "d" }; { proof with ServiceGeneration = 2L }; { proof with KeyId = "other" } ]
    for changed in altered do
        Assert.False(verifyStorageProofForKey changed.KeyId key (encodeStorageProof changed) signature)
    Assert.False(verifyStorageProofForKey "other" key bytes signature)
    Assert.False(verifyStorageProofForKey "key" key bytes (Array.append signature [| 0uy |]))
    let high = Array.append signature[..31] (field (order - scalar signature[32..]))
    Assert.False(verifyStorageProofForKey "key" key bytes high)
    for changed in [ Encoding.UTF8.GetString(bytes).Replace("storage-proof", "checkpoint"); Encoding.UTF8.GetString(bytes) + " "; Encoding.UTF8.GetString(bytes).Replace("\"keyId\":\"key\"", "\"keyId\":\"\"") ] do
        Assert.Equal(None, decodeStorageProof (Encoding.UTF8.GetBytes changed))

type private CheckpointWrongCurve() =
    inherit ECDsa()
    override _.SignHash(_) = failwith "not used"
    override _.VerifyHash(_: byte array, _: byte array) = true
    override _.ExportParameters(_) = ECParameters(Curve = ECCurve.NamedCurves.nistP384)

// GH-164 AC-9: checkpoints use one canonical representation and bind the signed log head.
[<Fact>]
let ``checkpoint canonical vector and signatures reject invalid inputs`` () =
    let vector = "{\"version\":1,\"kind\":\"checkpoint\",\"sequence\":42,\"hash\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"keyId\":\"observer\"}"
    let bytes = Encoding.UTF8.GetBytes vector
    let validate = typeof<Record>.DeclaringType.GetMethod("validateCheckpoint")
    let verify = typeof<Record>.DeclaringType.GetMethod("verifyCheckpointForKey")
    Assert.NotNull(validate)
    Assert.NotNull(verify)
    let valid input = unbox<bool> (validate.Invoke(null, [| box input |]))
    let verifyWith id key input signature = unbox<bool> (verify.Invoke(null, [| box id; box key; box input; box signature |]))
    Assert.True(valid bytes)
    for bad in [ "{"; "{}"; vector.Replace("\"version\":1", "\"version\":2"); vector.Replace("\"version\":1", "\"version\":1,\"version\":1"); vector.Replace("\"version\":1", "\"version\":1,\"extra\":0"); vector.Replace("\"kind\":\"checkpoint\"", "\"kind\":\"decision\""); vector.Replace("\"sequence\":42", "\"sequence\":-1"); vector.Replace("\"keyId\":\"observer\"", "\"keyId\":\"\""); vector.Replace(String.replicate 64 "a", String.replicate 64 "A"); vector.Replace(String.replicate 64 "a", "abc"); vector + " " ] do
        Assert.False(valid (Encoding.UTF8.GetBytes bad))
    Assert.False(valid (Array.zeroCreate<byte> 65537))
    Assert.False(valid (Encoding.UTF8.GetBytes(vector.Replace("observer", String.replicate 65536 "x"))))
    use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    use wrongKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let signature = sign key bytes
    Assert.True(verifyWith "observer" key bytes signature)
    Assert.False(verifyWith "other" key bytes signature)
    Assert.False(verifyWith "observer" wrongKey bytes signature)
    use wrongCurve = new CheckpointWrongCurve()
    Assert.False(verifyWith "observer" wrongCurve bytes signature)
    Assert.False(verifyWith "observer" key bytes (null: byte array))
    Assert.False(verifyWith "observer" (null: ECDsa) bytes signature)
    for changed in [ vector.Replace("\"sequence\":42", "\"sequence\":43"); vector.Replace(String.replicate 64 "a", String.replicate 64 "b"); vector.Replace("\"observer\"", "\"other\"") ] do
        Assert.False(verifyWith (if changed.Contains("\"other\"") then "other" else "observer") key (Encoding.UTF8.GetBytes changed) signature)
    Assert.False(verifyWith "observer" key bytes signature[..62])
    Assert.False(verifyWith "observer" key bytes (Array.append signature [| 0uy |]))
    Assert.False(verifyWith "observer" key bytes (Array.append signature[..31] (field (order - scalar signature[32..]))))
    Assert.False(verifyWith "observer" key bytes (signLowS key bytes))

// GH-164 AC-9: checkpoint encoding has a fixed vector and rejects invalid Unicode.
[<Fact>]
let ``checkpoint encoding matches fixed bytes`` () =
    let checkpoint: Checkpoint = { Sequence = 42L; Hash = String.replicate 64 "a"; KeyId = "observer" }
    let bytes = encodeCheckpoint checkpoint
    let expected = "{\"version\":1,\"kind\":\"checkpoint\",\"sequence\":42,\"hash\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"keyId\":\"observer\"}"
    Assert.Equal(expected, Encoding.UTF8.GetString bytes)
    Assert.Equal("88BCA2F65E77E827527236B385CCA886C277AA0C71002370629FD64D6EBF8E7B", System.Convert.ToHexString(SHA256.HashData(bytes)))
    Assert.Equal("83E7B95BDB31F6838E1D6D69C2BAECF23747E4C9002EB24CE9329156D7BAC488", System.Convert.ToHexString(SHA256.HashData(signingInput bytes)))
    Assert.Equal(Some checkpoint, decodeCheckpoint bytes)
    Assert.ThrowsAny<System.ArgumentException>(fun () -> encodeCheckpoint { checkpoint with KeyId = System.String([| char 0xD800 |]) } |> ignore) |> ignore

let private storageProof: StorageProof = { HostId = "host"; OperationId = "op"; ReceiptHash = String.replicate 64 "a"; Sequence = 2L; PreviousHash = String.replicate 64 "b"; DecisionSequence = 1L; PreviousProofHash = String.replicate 64 "c"; ServiceGeneration = 1L; KeyId = "key" }

// GH-164 AC-9: the storage proof decoder rejects each malformed input on its own path, not only through the checkpoint tests.
[<Fact>]
let ``storage proof rejects malformed inputs`` () =
    let bytes = encodeStorageProof storageProof
    let vector = Encoding.UTF8.GetString bytes
    let cases = [
        "{"; "{}"; "[]"
        vector.Replace("\"version\":1", "\"version\":2")
        vector.Replace("\"version\":1", "\"version\":1,\"version\":1")
        vector.Replace("\"version\":1", "\"version\":1,\"extra\":0")
        vector.Replace("\"sequence\":2", "\"sequence\":-1")
        vector.Replace("\"decisionSequence\":1", "\"decisionSequence\":-1")
        vector.Replace("\"serviceGeneration\":1", "\"serviceGeneration\":-1")
        vector.Replace("\"hostId\":\"host\"", "\"hostId\":\"\"")
        vector.Replace("\"operationId\":\"op\"", "\"operationId\":\" \"")
        vector.Replace(String.replicate 64 "a", String.replicate 64 "A")
        vector.Replace(String.replicate 64 "b", "abc")
        vector.Replace(String.replicate 64 "c", String.replicate 64 "C")
        vector.Replace(String.replicate 64 "c", String.replicate 63 "c") ]
    Assert.Equal(Some storageProof, decodeStorageProof bytes)
    for bad in cases do
        Assert.Equal(None, decodeStorageProof (Encoding.UTF8.GetBytes bad))
    Assert.Equal(None, decodeStorageProof bytes[0..bytes.Length-2])
    Assert.Equal(None, decodeStorageProof (Array.zeroCreate<byte> 65537))
    Assert.Equal(None, decodeStorageProof (encodeStorageProof { storageProof with HostId = String.replicate 65536 "x" }))
    Assert.ThrowsAny<System.ArgumentException>(fun () -> encodeStorageProof { storageProof with HostId = System.String([| char 0xD800 |]) } |> ignore) |> ignore

// GH-164 AC-9: a storage proof signature must cover the anchor-record domain and come from a P-256 key in the fixed low-S form.
[<Fact>]
let ``storage proof signatures reject wrong domain key and curve`` () =
    let bytes = encodeStorageProof storageProof
    use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    use wrongKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let signature = sign key bytes
    Assert.True(verifyStorageProofForKey "key" key bytes signature)
    Assert.False(verifyStorageProofForKey "key" wrongKey bytes signature)
    use wrongCurve = new CheckpointWrongCurve()
    Assert.False(verifyStorageProofForKey "key" wrongCurve bytes signature)
    Assert.False(verifyStorageProofForKey "key" (null: ECDsa) bytes signature)
    Assert.False(verifyStorageProofForKey "key" key bytes (null: byte array))
    Assert.False(verifyStorageProofForKey "key" key bytes [||])
    Assert.False(verifyStorageProofForKey "key" key bytes signature[..62])
    let otherDomain = Encoding.ASCII.GetBytes "morph-ui.gh-164.anchor-checkpoint.v1\000"
    for input in [ bytes; Array.append otherDomain bytes ] do
        let unbound = signLowS key input
        Assert.True(key.VerifyData(input, unbound, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
        Assert.False(verifyStorageProofForKey "key" key bytes unbound)
    let negative = encodeStorageProof { storageProof with Sequence = -1L }
    Assert.False(verifyStorageProofForKey "key" key negative (sign key negative))

// P-256 generator point: a public test vector, not a key anyone holds secretly.
let private generatorPoint = "046b17d1f2e12c4247f8bce6e563a440f277037d812deb33a0f4a13945d898c2964fe342e2fe1a7f9b8ee7eb4a7c0f9e162bce33576b315ececbb6406837bf51f5"
let private recordFunction name = typeof<Record>.DeclaringType.GetMethod(name: string)

// Checks a reflected validate/verify pair against one fixed vector, malformed variants and signature tampering.
let private checkSignedKind (validateName: string) (verifyName: string) (vector: string) (signerId: string) (bad: string list) (changed: string list) =
    let validate = recordFunction validateName
    let verify = recordFunction verifyName
    Assert.NotNull(validate)
    Assert.NotNull(verify)
    let valid (input: byte array) = unbox<bool> (validate.Invoke(null, [| box input |]))
    let verifyWith (id: string) (key: ECDsa) (input: byte array) (signature: byte array) = unbox<bool> (verify.Invoke(null, [| box id; box key; box input; box signature |]))
    let bytes = Encoding.UTF8.GetBytes vector
    Assert.True(valid bytes)
    let common = [ "{"; "{}"; "[]"; vector + " "
                   vector.Replace("\"version\":1", "\"version\":2")
                   vector.Replace("\"version\":1", "\"version\":1,\"version\":1")
                   vector.Replace("\"version\":1", "\"version\":1,\"extra\":0")
                   vector.Replace(sprintf "\"keyId\":\"%s\"" signerId, "\"keyId\":\"\"") ]
    for input in common @ bad do
        Assert.False(valid (Encoding.UTF8.GetBytes input))
    Assert.False(valid (Array.zeroCreate<byte> 65537))
    Assert.False(valid (Encoding.UTF8.GetBytes(vector.Replace(sprintf "\"keyId\":\"%s\"" signerId, sprintf "\"keyId\":\"%s\"" (String.replicate 65536 "x")))))
    Assert.False(valid bytes[0..bytes.Length-2])
    use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    use wrongKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let signature = sign key bytes
    Assert.True(verifyWith signerId key bytes signature)
    Assert.False(verifyWith "other" key bytes signature)
    Assert.False(verifyWith signerId wrongKey bytes signature)
    use wrongCurve = new CheckpointWrongCurve()
    Assert.False(verifyWith signerId wrongCurve bytes signature)
    Assert.False(verifyWith signerId (null: ECDsa) bytes signature)
    Assert.False(verifyWith signerId key bytes (null: byte array))
    Assert.False(verifyWith signerId key bytes signature[..62])
    Assert.False(verifyWith signerId key bytes (Array.append signature [| 0uy |]))
    Assert.False(verifyWith signerId key bytes (Array.append signature[..31] (field (order - scalar signature[32..]))))
    Assert.False(verifyWith signerId key bytes (signLowS key bytes))
    for input in common @ bad do
        let raw = Encoding.UTF8.GetBytes input
        Assert.False(verifyWith signerId key raw (sign key raw))
    for input in changed do
        Assert.True(valid (Encoding.UTF8.GetBytes input))
        Assert.False(verifyWith signerId key (Encoding.UTF8.GetBytes input) signature)

let private keyRegistrationVector =
    "{\"version\":1,\"kind\":\"key-registration\",\"registeredKeyId\":\"approver-1\",\"role\":\"approver\",\"publicKey\":\"" + generatorPoint + "\",\"sequence\":3,\"previousHash\":\"" + String.replicate 64 "a" + "\",\"keyId\":\"root\"}"

// GH-164 AC-9: a key registration record has one canonical form, a valid P-256 public key, a known role and a signature over every field.
[<Fact>]
let ``key registration canonical vector and signatures reject invalid inputs`` () =
    let v = keyRegistrationVector
    let offCurve = generatorPoint.Substring(0, 129) + (if generatorPoint.EndsWith "5" then "6" else "5")
    checkSignedKind "validateKeyRegistration" "verifyKeyRegistrationForKey" v "root"
        [ v.Replace("\"kind\":\"key-registration\"", "\"kind\":\"key-revocation\"")
          v.Replace("\"registeredKeyId\":\"approver-1\"", "\"registeredKeyId\":\" \"")
          v.Replace("\"role\":\"approver\"", "\"role\":\"operator\"")
          v.Replace("\"role\":\"approver\"", "\"role\":\"Approver\"")
          v.Replace(generatorPoint, offCurve)
          v.Replace(generatorPoint, generatorPoint.ToUpperInvariant())
          v.Replace(generatorPoint, "02" + generatorPoint.Substring(2, 64))
          v.Replace(generatorPoint, "05" + generatorPoint.Substring(2))
          v.Replace(generatorPoint, generatorPoint.Substring(0, 128))
          v.Replace("\"sequence\":3", "\"sequence\":-1")
          v.Replace(String.replicate 64 "a", String.replicate 64 "A")
          v.Replace(String.replicate 64 "a", String.replicate 63 "a") ]
        [ v.Replace("approver-1", "approver-2")
          v.Replace("\"role\":\"approver\"", "\"role\":\"installer\"")
          v.Replace("\"sequence\":3", "\"sequence\":4")
          v.Replace(String.replicate 64 "a", String.replicate 64 "b") ]
    for role in [ "recovery-root"; "host"; "service"; "observer"; "approver"; "installer" ] do
        Assert.True(unbox<bool> ((recordFunction "validateKeyRegistration").Invoke(null, [| box (Encoding.UTF8.GetBytes(v.Replace("\"role\":\"approver\"", sprintf "\"role\":\"%s\"" role))) |])))

// GH-164 AC-9: the typed key registration encoder produces the fixed vector and rejects invalid Unicode.
[<Fact>]
let ``key registration encoding matches fixed bytes`` () =
    let registration: KeyRegistration = { RegisteredKeyId = "approver-1"; Role = "approver"; PublicKey = generatorPoint; Sequence = 3L; PreviousHash = String.replicate 64 "a"; KeyId = "root" }
    let bytes = encodeKeyRegistration registration
    Assert.Equal(keyRegistrationVector, Encoding.UTF8.GetString bytes)
    Assert.Equal("B83C455C4A3B0AAEBFF78663A11CB28127690DE12F1617B991EC9350664460A6", System.Convert.ToHexString(SHA256.HashData(bytes)))
    Assert.Equal(Some registration, decodeKeyRegistration bytes)
    Assert.ThrowsAny<System.ArgumentException>(fun () -> encodeKeyRegistration { registration with RegisteredKeyId = System.String([| char 0xD800 |]) } |> ignore) |> ignore

let private keyRevocationVector =
    "{\"version\":1,\"kind\":\"key-revocation\",\"revokedKeyId\":\"approver-1\",\"reason\":\"compromise\",\"sequence\":4,\"previousHash\":\"" + String.replicate 64 "b" + "\",\"keyId\":\"root\"}"

// GH-164 AC-9: a key revocation record names the revoked key, a known reason and its log position under one signature.
[<Fact>]
let ``key revocation canonical vector and signatures reject invalid inputs`` () =
    let v = keyRevocationVector
    checkSignedKind "validateKeyRevocation" "verifyKeyRevocationForKey" v "root"
        [ v.Replace("\"kind\":\"key-revocation\"", "\"kind\":\"key-registration\"")
          v.Replace("\"revokedKeyId\":\"approver-1\"", "\"revokedKeyId\":\"\"")
          v.Replace("\"reason\":\"compromise\"", "\"reason\":\"expired\"")
          v.Replace("\"reason\":\"compromise\"", "\"reason\":\"\"")
          v.Replace("\"sequence\":4", "\"sequence\":-1")
          v.Replace(String.replicate 64 "b", String.replicate 64 "B")
          v.Replace(String.replicate 64 "b", String.replicate 65 "b") ]
        [ v.Replace("approver-1", "approver-2")
          v.Replace("\"reason\":\"compromise\"", "\"reason\":\"rotation\"")
          v.Replace("\"sequence\":4", "\"sequence\":5")
          v.Replace(String.replicate 64 "b", String.replicate 64 "c") ]
    for reason in [ "rotation"; "compromise"; "loss" ] do
        Assert.True(unbox<bool> ((recordFunction "validateKeyRevocation").Invoke(null, [| box (Encoding.UTF8.GetBytes(v.Replace("\"reason\":\"compromise\"", sprintf "\"reason\":\"%s\"" reason))) |])))

// GH-164 AC-9: the typed key revocation encoder produces the fixed vector and rejects invalid Unicode.
[<Fact>]
let ``key revocation encoding matches fixed bytes`` () =
    let revocation: KeyRevocation = { RevokedKeyId = "approver-1"; Reason = "compromise"; Sequence = 4L; PreviousHash = String.replicate 64 "b"; KeyId = "root" }
    let bytes = encodeKeyRevocation revocation
    Assert.Equal(keyRevocationVector, Encoding.UTF8.GetString bytes)
    Assert.Equal("7F85F89B4273B00950FC4306C74D2849354168C59C3383461B855F1C5836FD60", System.Convert.ToHexString(SHA256.HashData(bytes)))
    Assert.Equal(Some revocation, decodeKeyRevocation bytes)
    Assert.ThrowsAny<System.ArgumentException>(fun () -> encodeKeyRevocation { revocation with Reason = System.String([| char 0xDC00 |]) } |> ignore) |> ignore

let private planReceiptVector =
    "{\"version\":1,\"kind\":\"plan-receipt\",\"action\":\"restore-plan\",\"recoveryId\":\"recovery-1\",\"planHash\":\"" + String.replicate 64 "c" + "\",\"sequence\":5,\"previousHash\":\"" + String.replicate 64 "d" + "\",\"observedAt\":1798156800000,\"keyId\":\"observer\"}"

// GH-164 AC-9: a plan receipt binds one of the four approval actions, the recovery, the plan hash, its log position and the observer time.
[<Fact>]
let ``plan receipt canonical vector and signatures reject invalid inputs`` () =
    let v = planReceiptVector
    checkSignedKind "validatePlanReceipt" "verifyPlanReceiptForKey" v "observer"
        [ v.Replace("\"kind\":\"plan-receipt\"", "\"kind\":\"plan-approval\"")
          v.Replace("\"action\":\"restore-plan\"", "\"action\":\"restore\"")
          v.Replace("\"recoveryId\":\"recovery-1\"", "\"recoveryId\":\" \"")
          v.Replace(String.replicate 64 "c", String.replicate 64 "C")
          v.Replace(String.replicate 64 "c", "")
          v.Replace("\"sequence\":5", "\"sequence\":-1")
          v.Replace(String.replicate 64 "d", String.replicate 63 "d")
          v.Replace("\"observedAt\":1798156800000", "\"observedAt\":-1")
          v.Replace("\"observedAt\":1798156800000", "\"observedAt\":\"2026-12-25\"") ]
        [ v.Replace("\"action\":\"restore-plan\"", "\"action\":\"fence-release\"")
          v.Replace("recovery-1", "recovery-2")
          v.Replace(String.replicate 64 "c", String.replicate 64 "e")
          v.Replace("\"sequence\":5", "\"sequence\":6")
          v.Replace(String.replicate 64 "d", String.replicate 64 "e")
          v.Replace("\"observedAt\":1798156800000", "\"observedAt\":1798156800001") ]
    for action in [ "restore-plan"; "restore-completion"; "fence-release"; "guard-removal" ] do
        Assert.True(unbox<bool> ((recordFunction "validatePlanReceipt").Invoke(null, [| box (Encoding.UTF8.GetBytes(v.Replace("\"action\":\"restore-plan\"", sprintf "\"action\":\"%s\"" action))) |])))

// GH-164 AC-9: the typed plan receipt encoder produces the fixed vector and rejects invalid Unicode.
[<Fact>]
let ``plan receipt encoding matches fixed bytes`` () =
    let receipt: PlanReceipt = { Action = "restore-plan"; RecoveryId = "recovery-1"; PlanHash = String.replicate 64 "c"; Sequence = 5L; PreviousHash = String.replicate 64 "d"; ObservedAt = 1798156800000L; KeyId = "observer" }
    let bytes = encodePlanReceipt receipt
    Assert.Equal(planReceiptVector, Encoding.UTF8.GetString bytes)
    Assert.Equal("DDEF66292164539C08B3A71670A794D8FD53398D2626FBA6B37396989C77E5E4", System.Convert.ToHexString(SHA256.HashData(bytes)))
    Assert.Equal(Some receipt, decodePlanReceipt bytes)
    Assert.ThrowsAny<System.ArgumentException>(fun () -> encodePlanReceipt { receipt with RecoveryId = System.String([| char 0xD800 |]) } |> ignore) |> ignore

let private planApprovalVector =
    "{\"version\":1,\"kind\":\"plan-approval\",\"action\":\"restore-plan\",\"recoveryId\":\"recovery-1\",\"planHash\":\"" + String.replicate 64 "c" + "\",\"receiptSequence\":5,\"receiptHash\":\"" + String.replicate 64 "e" + "\",\"keyId\":\"approver-1\"}"

// GH-164 AC-9: a plan approval names the same action, recovery and plan hash as its receipt and binds that receipt entry.
[<Fact>]
let ``plan approval canonical vector and signatures reject invalid inputs`` () =
    let v = planApprovalVector
    checkSignedKind "validatePlanApproval" "verifyPlanApprovalForKey" v "approver-1"
        [ v.Replace("\"kind\":\"plan-approval\"", "\"kind\":\"plan-receipt\"")
          v.Replace("\"action\":\"restore-plan\"", "\"action\":\"Restore-plan\"")
          v.Replace("\"recoveryId\":\"recovery-1\"", "\"recoveryId\":\"\"")
          v.Replace(String.replicate 64 "c", String.replicate 63 "c")
          v.Replace("\"receiptSequence\":5", "\"receiptSequence\":-1")
          v.Replace(String.replicate 64 "e", String.replicate 64 "E") ]
        [ v.Replace("\"action\":\"restore-plan\"", "\"action\":\"guard-removal\"")
          v.Replace("recovery-1", "recovery-2")
          v.Replace(String.replicate 64 "c", String.replicate 64 "f")
          v.Replace("\"receiptSequence\":5", "\"receiptSequence\":6")
          v.Replace(String.replicate 64 "e", String.replicate 64 "f") ]

// GH-164 AC-9: the typed plan approval encoder produces the fixed vector and rejects invalid Unicode.
[<Fact>]
let ``plan approval encoding matches fixed bytes`` () =
    let approval: PlanApproval = { Action = "restore-plan"; RecoveryId = "recovery-1"; PlanHash = String.replicate 64 "c"; ReceiptSequence = 5L; ReceiptHash = String.replicate 64 "e"; KeyId = "approver-1" }
    let bytes = encodePlanApproval approval
    Assert.Equal(planApprovalVector, Encoding.UTF8.GetString bytes)
    Assert.Equal("00901E8849C78A22BC861CA4FC5BE47C2D8F8BE8181D32CF53AE79D5C920915A", System.Convert.ToHexString(SHA256.HashData(bytes)))
    Assert.Equal(Some approval, decodePlanApproval bytes)
    Assert.ThrowsAny<System.ArgumentException>(fun () -> encodePlanApproval { approval with KeyId = System.String([| char 0xD800 |]) } |> ignore) |> ignore

let private anchorStateVector =
    "{\"version\":1,\"kind\":\"anchor-state\",\"hostId\":\"host\",\"installId\":\"install\",\"generation\":1,\"sequence\":7,\"hash\":\"" + String.replicate 64 "f" + "\",\"keyId\":\"service\"}"

// GH-164 AC-9: the anchor value (generation, sequence, hash) of one host and install has one canonical signed form.
[<Fact>]
let ``anchor state canonical vector and signatures reject invalid inputs`` () =
    let v = anchorStateVector
    checkSignedKind "validateAnchorState" "verifyAnchorStateForKey" v "service"
        [ v.Replace("\"kind\":\"anchor-state\"", "\"kind\":\"checkpoint\"")
          v.Replace("\"hostId\":\"host\"", "\"hostId\":\"\"")
          v.Replace("\"installId\":\"install\"", "\"installId\":\" \"")
          v.Replace("\"generation\":1", "\"generation\":-1")
          v.Replace("\"sequence\":7", "\"sequence\":-1")
          v.Replace(String.replicate 64 "f", String.replicate 64 "F")
          v.Replace(String.replicate 64 "f", String.replicate 63 "f") ]
        [ v.Replace("\"hostId\":\"host\"", "\"hostId\":\"other\"")
          v.Replace("\"installId\":\"install\"", "\"installId\":\"other\"")
          v.Replace("\"generation\":1", "\"generation\":2")
          v.Replace("\"sequence\":7", "\"sequence\":8")
          v.Replace(String.replicate 64 "f", String.replicate 64 "0") ]

// GH-164 AC-9: the typed anchor state encoder produces the fixed vector and rejects invalid Unicode.
[<Fact>]
let ``anchor state encoding matches fixed bytes`` () =
    let state: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 7L; Hash = String.replicate 64 "f"; KeyId = "service" }
    let bytes = encodeAnchorState state
    Assert.Equal(anchorStateVector, Encoding.UTF8.GetString bytes)
    Assert.Equal("7A5A6C7894459D69F1C942A58CA36C505EFBA6CC400191A8A545DA29783C8011", System.Convert.ToHexString(SHA256.HashData(bytes)))
    Assert.Equal(Some state, decodeAnchorState bytes)
    Assert.ThrowsAny<System.ArgumentException>(fun () -> encodeAnchorState { state with HostId = System.String([| char 0xDC00 |]) } |> ignore) |> ignore

// GH-164 AC-9: the AnchorProtocol fixture hashes canonical anchor-record bytes and signs them with P-256 test keys, not HMAC over %A text.
[<Fact>]
let ``anchor protocol fixture uses canonical records and test key signatures`` () =
    let protocol = typeof<MeasurementHost.AnchorProtocol.FixtureIssuer>.DeclaringType
    let flags = System.Reflection.BindingFlags.Static ||| System.Reflection.BindingFlags.Public ||| System.Reflection.BindingFlags.NonPublic
    let find (name: string) = protocol.GetMethod(name, flags)
    for name in [ "responseBytes"; "receiptBytes"; "evidenceBytes"; "authorizationBytes"; "fixtureKey" ] do
        Assert.NotNull(find name)
    let call name (value: obj) = (find name).Invoke(null, [| value |])
    let text (value: obj) = Encoding.UTF8.GetString(unbox<byte array> value)
    let request: MeasurementHost.AnchorContract.Request = { Id = "op"; Hash = String.replicate 64 "a"; Expected = 1; Next = 2 }
    let issuer = MeasurementHost.AnchorProtocol.FixtureIssuer()
    let receipt = issuer.IssueReceipt request
    let evidence = issuer.IssueEvidence receipt
    let authorization = issuer.IssueRecoveryAuthorization(request, "fence-1")
    Assert.Equal("{\"version\":1,\"kind\":\"anchor-response\",\"operationId\":\"op\",\"requestHash\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"expected\":1,\"next\":2,\"decision\":\"applied\"}", text (call "responseBytes" request))
    Assert.Equal("f5bba50d4b40a05bedd7bb727135883f9f83736a76bde789a6e9be80908ec4fd", receipt.ResponseHash)
    Assert.Equal("{\"version\":1,\"kind\":\"anchor-receipt\",\"operationId\":\"op\",\"responseHash\":\"f5bba50d4b40a05bedd7bb727135883f9f83736a76bde789a6e9be80908ec4fd\",\"keyId\":\"fixture-runner\"}", text (call "receiptBytes" receipt))
    // The receipt hash covers the shared domain prefix and a separate envelope that also carries the receipt signature.
    let envelope = "{\"version\":1,\"kind\":\"anchor-receipt-envelope\",\"operationId\":\"op\",\"responseHash\":\"f5bba50d4b40a05bedd7bb727135883f9f83736a76bde789a6e9be80908ec4fd\",\"keyId\":\"fixture-runner\",\"signature\":\"" + receipt.Signature + "\"}"
    Assert.NotNull(find "receiptEnvelopeBytes")
    Assert.Equal(envelope, text (call "receiptEnvelopeBytes" receipt))
    Assert.Equal(System.Convert.ToHexString(SHA256.HashData(Array.append domain (Encoding.UTF8.GetBytes envelope))).ToLowerInvariant(), evidence.ReceiptHash)
    Assert.Equal("{\"version\":1,\"kind\":\"completion-evidence\",\"operationId\":\"op\",\"receiptHash\":\"" + evidence.ReceiptHash + "\",\"keyId\":\"fixture-observer\"}", text (call "evidenceBytes" evidence))
    Assert.Equal("{\"version\":1,\"kind\":\"recovery-authorization\",\"operationId\":\"op\",\"requestHash\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"fence\":\"fence-1\",\"keyId\":\"fixture-approver\"}", text (call "authorizationBytes" authorization))
    let check (issuerName: string) (bytes: byte array) (signature: string) =
        Assert.Equal(128, signature.Length)
        Assert.Equal(signature.ToLowerInvariant(), signature)
        let raw = System.Convert.FromHexString signature
        let key = unbox<ECDsa> (call "fixtureKey" issuerName)
        Assert.True(scalar raw[32..] <= order / System.Numerics.BigInteger(2))
        Assert.True(key.VerifyData(signingInput bytes, raw, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
        Assert.False(key.VerifyData(bytes, raw, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
    check "fixture-runner" (unbox (call "receiptBytes" receipt)) receipt.Signature
    check "fixture-observer" (unbox (call "evidenceBytes" evidence)) evidence.Signature
    check "fixture-approver" (unbox (call "authorizationBytes" authorization)) authorization.Signature

let private preparedVector =
    "{\"version\":1,\"kind\":\"prepared-request\",\"hostId\":\"host\",\"installId\":\"install\",\"operationId\":\"op-1\",\"requestHash\":\"" + String.replicate 64 "a" + "\",\"runnerProcess\":\"process-1\",\"keyId\":\"runner\"}"

// GH-164 AC-9: an executor prepared record binds the host, install, operation, request hash and executor process.
[<Fact>]
let ``prepared request canonical vector and signatures reject invalid inputs`` () =
    let v = preparedVector
    checkSignedKind "validatePreparedRequest" "verifyPreparedRequestForKey" v "runner"
        [ v.Replace("\"kind\":\"prepared-request\"", "\"kind\":\"cas-receipt\"")
          v.Replace("\"hostId\":\"host\"", "\"hostId\":\" \"")
          v.Replace("\"operationId\":\"op-1\"", "\"operationId\":\"\"")
          v.Replace("\"runnerProcess\":\"process-1\"", "\"runnerProcess\":\"\"")
          v.Replace(String.replicate 64 "a", String.replicate 64 "A")
          v.Replace(String.replicate 64 "a", String.replicate 63 "a") ]
        [ v.Replace("\"hostId\":\"host\"", "\"hostId\":\"other\"")
          v.Replace("\"installId\":\"install\"", "\"installId\":\"other\"")
          v.Replace("op-1", "op-2")
          v.Replace(String.replicate 64 "a", String.replicate 64 "b")
          v.Replace("process-1", "process-2") ]
    let record: PreparedRequest = { HostId = "host"; InstallId = "install"; OperationId = "op-1"; RequestHash = String.replicate 64 "a"; RunnerProcess = "process-1"; KeyId = "runner" }
    Assert.Equal(v, Encoding.UTF8.GetString(encodePreparedRequest record))
    Assert.Equal(Some record, decodePreparedRequest (encodePreparedRequest record))

// GH-164 AC-9: the prepared request hash covers the decision fields that identify one CAS request.
[<Fact>]
let ``cas request hash binds every request field`` () =
    let hash = casRequestHash "host" "install" "op" "old" "new"
    Assert.Equal(64, hash.Length)
    Assert.Equal(hash.ToLowerInvariant(), hash)
    let canonicalBytes = Encoding.UTF8.GetBytes "{\"version\":1,\"kind\":\"cas-request\",\"hostId\":\"host\",\"installId\":\"install\",\"operationId\":\"op\",\"expected\":\"old\",\"requested\":\"new\"}"
    Assert.Equal(System.Convert.ToHexString(SHA256.HashData(Array.append domain canonicalBytes)).ToLowerInvariant(), hash)
    for other in [ casRequestHash "other" "install" "op" "old" "new"; casRequestHash "host" "other" "op" "old" "new"; casRequestHash "host" "install" "other" "old" "new"; casRequestHash "host" "install" "op" "other" "new"; casRequestHash "host" "install" "op" "old" "other" ] do
        Assert.NotEqual<string>(hash, other)

let private casReceiptVector =
    "{\"version\":1,\"kind\":\"cas-receipt\",\"hostId\":\"host\",\"operationId\":\"op-1\",\"decision\":\"applied\",\"decisionSequence\":4,\"decisionHash\":\"" + String.replicate 64 "b" + "\",\"serviceGeneration\":2,\"runnerProcess\":\"process-1\",\"keyId\":\"runner\"}"

// GH-164 AC-9: an executor receipt names the decision entry, its decision and the service generation it received.
[<Fact>]
let ``cas receipt canonical vector and signatures reject invalid inputs`` () =
    let v = casReceiptVector
    checkSignedKind "validateCasReceipt" "verifyCasReceiptForKey" v "runner"
        [ v.Replace("\"kind\":\"cas-receipt\"", "\"kind\":\"prepared-request\"")
          v.Replace("\"decision\":\"applied\"", "\"decision\":\"unknown\"")
          v.Replace("\"decisionSequence\":4", "\"decisionSequence\":0")
          v.Replace("\"serviceGeneration\":2", "\"serviceGeneration\":0")
          v.Replace("\"runnerProcess\":\"process-1\"", "\"runnerProcess\":\" \"")
          v.Replace(String.replicate 64 "b", String.replicate 64 "B") ]
        [ v.Replace("\"hostId\":\"host\"", "\"hostId\":\"other\"")
          v.Replace("op-1", "op-2")
          v.Replace("\"decision\":\"applied\"", "\"decision\":\"not-applied\"")
          v.Replace("\"decisionSequence\":4", "\"decisionSequence\":5")
          v.Replace(String.replicate 64 "b", String.replicate 64 "c")
          v.Replace("\"serviceGeneration\":2", "\"serviceGeneration\":3")
          v.Replace("process-1", "process-2") ]
    let record: CasReceipt = { HostId = "host"; OperationId = "op-1"; Decision = "applied"; DecisionSequence = 4L; DecisionHash = String.replicate 64 "b"; ServiceGeneration = 2L; RunnerProcess = "process-1"; KeyId = "runner" }
    Assert.Equal(v, Encoding.UTF8.GetString(encodeCasReceipt record))
    Assert.Equal(Some record, decodeCasReceipt (encodeCasReceipt record))

// GH-164 AC-9: receipt and proof hashes include the domain prefix, and the receipt hash also covers the executor signature.
[<Fact>]
let ``receipt and storage proof hashes are domain separated`` () =
    let bytes = Encoding.UTF8.GetBytes casReceiptVector
    let signature = Array.init 64 byte
    Assert.Equal(System.Convert.ToHexString(SHA256.HashData(Array.concat [ domain; bytes; signature ])).ToLowerInvariant(), receiptEnvelopeHash bytes signature)
    Assert.NotEqual<string>(receiptEnvelopeHash bytes signature, receiptEnvelopeHash bytes (Array.init 64 (fun i -> byte (i + 1))))
    let proof: StorageProof = { HostId = "host"; OperationId = "op"; ReceiptHash = String.replicate 64 "a"; Sequence = 2L; PreviousHash = String.replicate 64 "b"; DecisionSequence = 1L; PreviousProofHash = noPreviousProof; ServiceGeneration = 1L; KeyId = "observer" }
    Assert.Equal(System.Convert.ToHexString(SHA256.HashData(Array.append domain (encodeStorageProof proof))).ToLowerInvariant(), storageProofHash proof)
    Assert.Equal(String.replicate 64 "0", noPreviousProof)
    Assert.True(validateStorageProof (encodeStorageProof proof))

let private completionVector =
    "{\"version\":1,\"kind\":\"completion\",\"hostId\":\"host\",\"operationId\":\"op-1\",\"proofHash\":\"" + String.replicate 64 "c" + "\",\"sequence\":6,\"previousHash\":\"" + String.replicate 64 "d" + "\",\"serviceGeneration\":2,\"keyId\":\"service\"}"

// GH-164 AC-9: a completion entry cites one storage proof at one log position under the service key.
[<Fact>]
let ``completion canonical vector and signatures reject invalid inputs`` () =
    let v = completionVector
    checkSignedKind "validateCompletion" "verifyCompletionForKey" v "service"
        [ v.Replace("\"kind\":\"completion\"", "\"kind\":\"completion-evidence\"")
          v.Replace("\"operationId\":\"op-1\"", "\"operationId\":\"\"")
          v.Replace(String.replicate 64 "c", String.replicate 63 "c")
          v.Replace("\"sequence\":6", "\"sequence\":0")
          v.Replace(String.replicate 64 "d", String.replicate 64 "D")
          v.Replace("\"serviceGeneration\":2", "\"serviceGeneration\":0") ]
        [ v.Replace("\"hostId\":\"host\"", "\"hostId\":\"other\"")
          v.Replace("op-1", "op-2")
          v.Replace(String.replicate 64 "c", String.replicate 64 "e")
          v.Replace("\"sequence\":6", "\"sequence\":7")
          v.Replace(String.replicate 64 "d", String.replicate 64 "e")
          v.Replace("\"serviceGeneration\":2", "\"serviceGeneration\":3") ]
    let record: Completion = { HostId = "host"; OperationId = "op-1"; ProofHash = String.replicate 64 "c"; Sequence = 6L; PreviousHash = String.replicate 64 "d"; ServiceGeneration = 2L; KeyId = "service" }
    Assert.Equal(v, Encoding.UTF8.GetString(encodeCompletion record))
    Assert.Equal(Some record, decodeCompletion (encodeCompletion record))

let private resolutionVector =
    "{\"version\":1,\"kind\":\"process-resolution\",\"hostId\":\"host\",\"runnerProcess\":\"process-1\",\"resolvedOperationIds\":[\"op-1\",\"op-2\"],\"preparedSequence\":3,\"preparedHash\":\"" + String.replicate 64 "b" + "\",\"logSequence\":7,\"logHash\":\"" + String.replicate 64 "c" + "\",\"sequence\":8,\"previousHash\":\"" + String.replicate 64 "e" + "\",\"keyId\":\"approver\"}"

// GH-164 AC-9: one resolution record lists every resolved operation of one executor process in ordinal order.
[<Fact>]
let ``process resolution canonical vector and signatures reject invalid inputs`` () =
    let v = resolutionVector
    checkSignedKind "validateProcessResolution" "verifyProcessResolutionForKey" v "approver"
        [ v.Replace("\"kind\":\"process-resolution\"", "\"kind\":\"recovery-authorization\"")
          v.Replace("[\"op-1\",\"op-2\"]", "[]")
          v.Replace("[\"op-1\",\"op-2\"]", "[\"op-2\",\"op-1\"]")
          v.Replace("[\"op-1\",\"op-2\"]", "[\"op-1\",\"op-1\"]")
          v.Replace("[\"op-1\",\"op-2\"]", "[\"op-1\",\" \"]")
          v.Replace("[\"op-1\",\"op-2\"]", "[\"op-1\",2]")
          v.Replace("[\"op-1\",\"op-2\"]", "\"op-1\"")
          v.Replace("\"runnerProcess\":\"process-1\"", "\"runnerProcess\":\"\"")
          v.Replace("\"sequence\":8", "\"sequence\":0")
          v.Replace("\"preparedSequence\":3", "\"preparedSequence\":-1")
          v.Replace("\"logSequence\":7", "\"logSequence\":-1")
          v.Replace(String.replicate 64 "b", String.replicate 64 "B")
          v.Replace(String.replicate 64 "c", String.replicate 63 "c")
          v.Replace(String.replicate 64 "e", String.replicate 64 "E") ]
        [ v.Replace("\"hostId\":\"host\"", "\"hostId\":\"other\"")
          v.Replace("process-1", "process-2")
          v.Replace("[\"op-1\",\"op-2\"]", "[\"op-1\"]")
          v.Replace("[\"op-1\",\"op-2\"]", "[\"op-1\",\"op-2\",\"op-3\"]")
          v.Replace("\"sequence\":8", "\"sequence\":9")
          v.Replace("\"preparedSequence\":3", "\"preparedSequence\":4")
          v.Replace(String.replicate 64 "b", String.replicate 64 "d")
          v.Replace("\"logSequence\":7", "\"logSequence\":6")
          v.Replace(String.replicate 64 "c", String.replicate 64 "d")
          v.Replace(String.replicate 64 "e", String.replicate 64 "f") ]
    let record: ProcessResolution = { HostId = "host"; RunnerProcess = "process-1"; ResolvedOperationIds = [ "op-1"; "op-2" ]; PreparedSequence = 3L; PreparedHash = String.replicate 64 "b"; LogSequence = 7L; LogHash = String.replicate 64 "c"; Sequence = 8L; PreviousHash = String.replicate 64 "e"; KeyId = "approver" }
    Assert.Equal(v, Encoding.UTF8.GetString(encodeProcessResolution record))
    Assert.Equal(Some record, decodeProcessResolution (encodeProcessResolution record))

// GH-164 AC-9: the service signs each receipt submission so the observer accepts receipts only through the service.
[<Fact>]
let ``receipt submission bytes bind the receipt hash and service generation`` () =
    let bytes = encodeReceiptSubmission "host" "op-1" (String.replicate 64 "a") 2L "service"
    Assert.Equal("{\"version\":1,\"kind\":\"receipt-submission\",\"hostId\":\"host\",\"operationId\":\"op-1\",\"receiptHash\":\"" + String.replicate 64 "a" + "\",\"serviceGeneration\":2,\"keyId\":\"service\"}", Encoding.UTF8.GetString bytes)
    use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let signature = sign key bytes
    Assert.True(verifySignature key bytes signature)
    for changed in [ encodeReceiptSubmission "other" "op-1" (String.replicate 64 "a") 2L "service"; encodeReceiptSubmission "host" "op-2" (String.replicate 64 "a") 2L "service"
                     encodeReceiptSubmission "host" "op-1" (String.replicate 64 "b") 2L "service"; encodeReceiptSubmission "host" "op-1" (String.replicate 64 "a") 3L "service"
                     encodeReceiptSubmission "host" "op-1" (String.replicate 64 "a") 2L "other" ] do
        Assert.False(verifySignature key changed signature)
