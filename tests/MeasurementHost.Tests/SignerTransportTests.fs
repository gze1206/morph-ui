module MeasurementHost.SignerTransportTests

open System
open System.IO
open System.Net
open System.Net.Sockets
open System.Security.Cryptography
open System.Security.Cryptography.X509Certificates
open System.Threading
open System.Threading.Tasks
open Xunit
open MeasurementHost.AnchorAuthentication
open MeasurementHost.AnchorRecord
open MeasurementHost.ObserverDirectory
open MeasurementHost.ObserverSigner
open MeasurementHost.SignerTransport

let private digest (bytes: byte array) = SHA256.HashData(bytes) |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()
let private issue (root: X509Certificate2) (key: ECDsa) (name: string) (usage: string) =
    let request = CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256)
    request.CertificateExtensions.Add(X509BasicConstraintsExtension(false, false, 0, true))
    let uses = OidCollection()
    uses.Add(Oid(usage)) |> ignore
    request.CertificateExtensions.Add(X509EnhancedKeyUsageExtension(uses, true))
    let names = SubjectAlternativeNameBuilder()
    names.AddDnsName(name)
    request.CertificateExtensions.Add(names.Build())
    use cert = request.Create(root, DateTimeOffset.UtcNow.AddMinutes(-10), DateTimeOffset.UtcNow.AddMinutes(10), RandomNumberGenerator.GetBytes(16))
    use keyed = cert.CopyWithPrivateKey(key)
    X509CertificateLoader.LoadPkcs12(keyed.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.UserKeySet)

// GH-164 AC-9: transport accepts only loopback and private network addresses.
[<Fact>]
let ``signer transport rejects public addresses`` () =
    Assert.True(isPrivate IPAddress.Loopback)
    Assert.True(isPrivate (IPAddress.Parse("10.1.2.3")))
    Assert.True(isPrivate (IPAddress.Parse("172.16.2.3")))
    Assert.True(isPrivate (IPAddress.Parse("192.168.2.3")))
    Assert.True(isPrivate (IPAddress.Parse("fd00::1")))
    Assert.False(isPrivate (IPAddress.Parse("8.8.8.8")))
    Assert.False(isPrivate (IPAddress.Parse("172.32.0.1")))
    Assert.False(isPrivate (IPAddress.Parse("2001:4860:4860::8888")))
    Assert.True(isPrivate (IPAddress.Parse("::ffff:127.0.0.1")))
    Assert.False(isPrivate (IPAddress.Parse("::ffff:8.8.8.8")))

// GH-164 AC-9: TLS and the registered service key both protect observer decisions.
[<Theory>]
[<InlineData("valid")>]
[<InlineData("old-generation")>]
[<InlineData("wrong-signature")>]
[<InlineData("wrong-client-cert")>]
[<InlineData("wrong-server-pin")>]
[<InlineData("wrong-observer-key")>]
[<InlineData("wrong-host")>]
[<InlineData("revoked-client")>]
[<InlineData("revoked-server")>]
[<InlineData("noncanonical")>]
[<InlineData("oversize")>]
[<InlineData("truncated")>]
[<InlineData("lost-response")>]
let ``service sends signed decision over mutual TLS`` (mode: string) : Task = task {
    let root = Path.Combine(Path.GetTempPath(), "morph-signer-wire-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory(root) |> ignore
    let listener = new TcpListener(IPAddress.Loopback, 0)
    try
        use caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let request = CertificateRequest("CN=test root", caKey, HashAlgorithmName.SHA256)
        request.CertificateExtensions.Add(X509BasicConstraintsExtension(true, false, 0, true))
        request.CertificateExtensions.Add(X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true))
        use ca = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1))
        use serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use clientKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serverCert = issue ca serverKey "localhost" "1.3.6.1.5.5.7.3.1"
        use clientCert = issue ca clientKey "client" "1.3.6.1.5.5.7.3.2"
        use otherCert = issue ca otherKey "other" "1.3.6.1.5.5.7.3.2"
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(root), initial, observer, "observer", serviceKey, "service")
        Assert.True(signer.StartGeneration(signer.Head().Value, 7L).IsSome)
        Assert.True(signer.RegisterServiceKey())
        let mutable saved = signer.Checkpoint().Value
        let checkpoints = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(expected, current) = if expected <> saved then false else saved <- current; true }
        let guard = CheckpointBinding(signer, checkpoints, observer, "observer")
        let head = signer.Head().Value
        let next = { initial with Sequence = 1L; Hash = String.replicate 64 "b" }
        let state value = Convert.ToBase64String(encodeAnchorState value)
        let record: Record = { HostId = "host"; InstallId = "install"; OperationId = "operation"; KeyId = "service"; Expected = state initial; Requested = state next; Decision = "applied"; Sequence = head.Sequence + 1L; PreviousHash = head.Hash; ServiceGeneration = (if mode = "old-generation" then 6L else 7L) }
        let signature = sign (if mode = "wrong-signature" then otherKey else serviceKey) (encode record)
        let serverPolicy: PeerPolicy = { Root = ca; KeyHash = digest (serverKey.ExportSubjectPublicKeyInfo()); Eku = "1.3.6.1.5.5.7.3.1"; RevocationClear = fun _ -> true }
        let clientPolicy: PeerPolicy = { Root = ca; KeyHash = digest (clientKey.ExportSubjectPublicKeyInfo()); Eku = "1.3.6.1.5.5.7.3.2"; RevocationClear = fun _ -> true }
        let serverPolicy = if mode = "wrong-server-pin" then { serverPolicy with KeyHash = digest (otherKey.ExportSubjectPublicKeyInfo()) } elif mode = "revoked-server" then { serverPolicy with RevocationClear = fun _ -> false } else serverPolicy
        let clientPolicy = if mode = "revoked-client" then { clientPolicy with RevocationClear = fun _ -> false } else clientPolicy
        use cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15.))
        listener.Start()
        let port = (listener.LocalEndpoint :?> IPEndPoint).Port
        let accepting = task {
            use! accepted = listener.AcceptTcpClientAsync(cancel.Token)
            if mode = "lost-response" then
                let! authenticated = authenticateServer (accepted.GetStream()) serverCert clientPolicy cancel.Token
                match authenticated with
                | Some stream ->
                    use stream = stream
                    Assert.True(guard.AppendWithReceipt(record, signature).IsSome)
                    return false
                | None -> return false
            else return! serveOnce accepted serverCert clientPolicy guard cancel.Token
        }
        let! receipt =
            if mode = "noncanonical" || mode = "oversize" || mode = "truncated" then task {
                use socket = new TcpClient()
                do! socket.ConnectAsync(IPAddress.Loopback, port, cancel.Token)
                let! connected = authenticateClient (socket.GetStream()) "localhost" clientCert serverPolicy cancel.Token
                match connected with
                | None -> return None
                | Some stream ->
                    use stream = stream
                    let raw =
                        if mode = "noncanonical" then
                            sprintf "{\"kind\":\"signer-append-request\",\"version\":1,\"record\":\"%s\",\"signature\":\"%s\"}" (Convert.ToBase64String(encode record)) (Convert.ToBase64String signature) |> System.Text.Encoding.UTF8.GetBytes
                        else [| 0uy |]
                    let header = Array.zeroCreate<byte> 4
                    let length = if mode = "oversize" then 131073 elif mode = "truncated" then 10 else raw.Length
                    System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(Span<byte>(header), length)
                    do! stream.WriteAsync(ReadOnlyMemory<byte>(header), cancel.Token)
                    do! stream.WriteAsync(ReadOnlyMemory<byte>(raw), cancel.Token)
                    do! stream.FlushAsync(cancel.Token)
                    // Except for the truncated frame, wait until the server closes so that closing first cannot reset the
                    // connection and drop the request before the server reads it.
                    if mode <> "truncated" then
                        try
                            let! _ = receive stream cancel.Token
                            ()
                        with _ -> ()
                    return None
            } else append IPAddress.Loopback port (if mode = "wrong-host" then "wrong.example" else "localhost") (if mode = "wrong-client-cert" then otherCert else clientCert) serverPolicy (if mode = "wrong-observer-key" then otherKey else observer) "observer" record signature cancel.Token
        let! served = accepting
        if mode = "valid" then
            Assert.True(served)
            Assert.True(receipt.IsSome)
            Assert.True(verifyAppendReceipt observer "observer" record signature receipt.Value)
            Assert.Equal(receipt.Value.Head.Hash, saved.Record.Hash)
        else
            Assert.True(receipt.IsNone)
            if mode = "noncanonical" || mode = "oversize" || mode = "truncated" then
                Assert.False(served)
                Assert.Equal(Some head, signer.Head())
            if mode = "lost-response" then
                Assert.Equal(head.Sequence + 1L, signer.Head().Value.Sequence)
                Assert.Equal(signer.Head().Value.Hash, saved.Record.Hash)
    finally
        listener.Stop()
        Directory.Delete(root, true)
}

// Remaining list item 4: one test root, peer certificates and signing keys for every receipt case, so the cases do not each
// generate keys and import certificates while other test classes run.
let private receiptPeers =
    lazy (
        let caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let request = CertificateRequest("CN=test root", caKey, HashAlgorithmName.SHA256)
        request.CertificateExtensions.Add(X509BasicConstraintsExtension(true, false, 0, true))
        request.CertificateExtensions.Add(X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true))
        let ca = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1))
        let serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let clientKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let runner = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        (ca, serverKey, clientKey, otherKey, issue ca serverKey "localhost" "1.3.6.1.5.5.7.3.1", issue ca clientKey "client" "1.3.6.1.5.5.7.3.2", issue ca otherKey "other" "1.3.6.1.5.5.7.3.2"),
        (observer, runner, serviceKey))

// Remaining list item 4: the service submits an executor receipt and its service signature to the observer signer over
// mutual TLS on a private socket. It accepts only an entry that carries the submitted bytes, follows its previous head by
// one and holds a storage proof the observer key signed for this receipt at that head. The signer side here is a test
// completion log; the real signer is exercised in ObserverSignerTests.
[<Theory>]
[<InlineData("valid")>]
[<InlineData("wrong-client-cert")>]
[<InlineData("wrong-server-pin")>]
[<InlineData("wrong-observer-key")>]
[<InlineData("wrong-host")>]
[<InlineData("revoked-client")>]
[<InlineData("revoked-server")>]
[<InlineData("noncanonical")>]
[<InlineData("not-receipt")>]
[<InlineData("oversize")>]
[<InlineData("truncated")>]
[<InlineData("lost-response")>]
[<InlineData("refused")>]
[<InlineData("altered-receipt")>]
[<InlineData("altered-signature")>]
[<InlineData("altered-submission")>]
[<InlineData("foreign-proof")>]
[<InlineData("proof-receipt-hash")>]
[<InlineData("proof-sequence")>]
[<InlineData("proof-previous")>]
[<InlineData("proof-key-id")>]
[<InlineData("head-gap")>]
[<InlineData("proof-host")>]
[<InlineData("proof-operation")>]
[<InlineData("proof-decision")>]
[<InlineData("proof-generation")>]
[<InlineData("proof-previous-proof")>]
[<InlineData("other-previous")>]
[<InlineData("bad-head-hash")>]
[<InlineData("noncanonical-response")>]
let ``service submits a receipt to the observer signer over mutual TLS`` (mode: string) : Task = task {
    let listener = new TcpListener(IPAddress.Loopback, 0)
    try
        let (ca, serverKey, clientKey, otherKey, serverCert, clientCert, otherCert), (observer, runner, serviceKey) = receiptPeers.Force()
        let receiptRecord: CasReceipt =
            { HostId = "host"; OperationId = "operation"; Decision = "applied"; DecisionSequence = 3L; DecisionHash = String.replicate 64 "d"
              ServiceGeneration = 1L; RunnerProcess = "process-1"; KeyId = "runner" }
        let receipt = encodeCasReceipt receiptRecord
        let signature = sign runner receipt
        let submission = sign serviceKey (encodeReceiptSubmission "host" "operation" (receiptEnvelopeHash receipt signature) 1L "service")
        // The service passes the head and the last proof hash it holds; the entry must follow exactly them.
        let expectedPrevious: MeasurementHost.AnchorService.LogHead = { Sequence = 4L; Hash = String.replicate 64 "a" }
        let lastProof = String.replicate 64 "c"
        let previous = if mode = "other-previous" then { expectedPrevious with Hash = String.replicate 64 "9" } else expectedPrevious
        let head: MeasurementHost.AnchorService.LogHead =
            { Sequence = (if mode = "head-gap" then 6L else 5L); Hash = (if mode = "bad-head-hash" then String.replicate 64 "B" else String.replicate 64 "b") }
        let proof: StorageProof =
            { HostId = "host"; OperationId = "operation"; ReceiptHash = receiptEnvelopeHash receipt signature; Sequence = 5L; PreviousHash = previous.Hash
              DecisionSequence = 3L; PreviousProofHash = lastProof; ServiceGeneration = 1L; KeyId = "observer" }
        let proof =
            match mode with
            | "proof-receipt-hash" -> { proof with ReceiptHash = String.replicate 64 "e" }
            | "proof-sequence" -> { proof with Sequence = 6L }
            | "proof-previous" -> { proof with PreviousHash = String.replicate 64 "f" }
            | "proof-key-id" -> { proof with KeyId = "other" }
            | "head-gap" -> { proof with Sequence = 6L }
            | "proof-host" -> { proof with HostId = "other" }
            | "proof-operation" -> { proof with OperationId = "other" }
            | "proof-decision" -> { proof with DecisionSequence = 4L }
            | "proof-generation" -> { proof with ServiceGeneration = 2L }
            | "proof-previous-proof" -> { proof with PreviousProofHash = String.replicate 64 "e" }
            | _ -> proof
        let entry: MeasurementHost.AnchorService.ReceiptEntry =
            { Previous = previous; Head = head
              Receipt = (if mode = "altered-receipt" then encodeCasReceipt { receiptRecord with RunnerProcess = "process-2" } else receipt)
              ReceiptSignature = (if mode = "altered-signature" then sign otherKey receipt else signature)
              Proof = proof; ProofSignature = sign (if mode = "foreign-proof" then otherKey else observer) (encodeStorageProof proof)
              ServiceSignature = (if mode = "altered-submission" then sign otherKey receipt else submission) }
        let mutable calls = 0
        let completions =
            { new MeasurementHost.AnchorService.ICompletionLog with
                member _.AppendReceipt(bytes, runnerSignature, serviceSignature) =
                    calls <- calls + 1
                    if mode = "refused" || bytes <> receipt || runnerSignature <> signature || serviceSignature <> submission then None else Some entry
                member _.ReadReceipt(_) = None
                member _.AppendCompletion(_, _) = None
                member _.ReadCompletion(_) = None }
        let serverPolicy: PeerPolicy = { Root = ca; KeyHash = digest (serverKey.ExportSubjectPublicKeyInfo()); Eku = "1.3.6.1.5.5.7.3.1"; RevocationClear = fun _ -> true }
        let clientPolicy: PeerPolicy = { Root = ca; KeyHash = digest (clientKey.ExportSubjectPublicKeyInfo()); Eku = "1.3.6.1.5.5.7.3.2"; RevocationClear = fun _ -> true }
        let serverPolicy = if mode = "wrong-server-pin" then { serverPolicy with KeyHash = digest (otherKey.ExportSubjectPublicKeyInfo()) } elif mode = "revoked-server" then { serverPolicy with RevocationClear = fun _ -> false } else serverPolicy
        let clientPolicy = if mode = "revoked-client" then { clientPolicy with RevocationClear = fun _ -> false } else clientPolicy
        use cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15.))
        listener.Start()
        let port = (listener.LocalEndpoint :?> IPEndPoint).Port
        let accepting = task {
            use! accepted = listener.AcceptTcpClientAsync(cancel.Token)
            if mode = "lost-response" then
                let! authenticated = authenticateServer (accepted.GetStream()) serverCert clientPolicy cancel.Token
                match authenticated with
                | Some stream ->
                    use stream = stream
                    let! _ = receive stream cancel.Token
                    Assert.True(completions.AppendReceipt(receipt, signature, submission).IsSome)
                    return false
                | None -> return false
            elif mode = "noncanonical-response" then
                // The fields of the valid entry with kind before version.
                let! authenticated = authenticateServer (accepted.GetStream()) serverCert clientPolicy cancel.Token
                match authenticated with
                | Some stream ->
                    use stream = stream
                    let! _ = receive stream cancel.Token
                    let b64 (value: byte array) = Convert.ToBase64String value
                    let raw =
                        sprintf "{\"kind\":\"signer-receipt-response\",\"version\":1,\"previousSequence\":%d,\"previousHash\":\"%s\",\"sequence\":%d,\"headHash\":\"%s\",\"receipt\":\"%s\",\"receiptSignature\":\"%s\",\"proof\":\"%s\",\"proofSignature\":\"%s\",\"serviceSignature\":\"%s\"}"
                            entry.Previous.Sequence entry.Previous.Hash entry.Head.Sequence entry.Head.Hash (b64 entry.Receipt) (b64 entry.ReceiptSignature)
                            (b64 (encodeStorageProof entry.Proof)) (b64 entry.ProofSignature) (b64 entry.ServiceSignature)
                    let! _ = send stream (System.Text.Encoding.UTF8.GetBytes raw) cancel.Token
                    return false
                | None -> return false
            else return! serveReceiptOnce accepted serverCert clientPolicy completions cancel.Token
        }
        let! result =
            if mode = "noncanonical" || mode = "not-receipt" || mode = "oversize" || mode = "truncated" then task {
                use socket = new TcpClient()
                do! socket.ConnectAsync(IPAddress.Loopback, port, cancel.Token)
                let! connected = authenticateClient (socket.GetStream()) "localhost" clientCert serverPolicy cancel.Token
                match connected with
                | None -> return None
                | Some stream ->
                    use stream = stream
                    let raw =
                        if mode = "noncanonical" then
                            sprintf "{\"kind\":\"signer-receipt-request\",\"version\":1,\"receipt\":\"%s\",\"receiptSignature\":\"%s\",\"serviceSignature\":\"%s\"}"
                                (Convert.ToBase64String receipt) (Convert.ToBase64String signature) (Convert.ToBase64String submission) |> System.Text.Encoding.UTF8.GetBytes
                        elif mode = "not-receipt" then
                            canonical "signer-receipt-request" [ "receipt", Text (Convert.ToBase64String [| 1uy |]); "receiptSignature", Text (Convert.ToBase64String signature); "serviceSignature", Text (Convert.ToBase64String submission) ]
                        else [| 0uy |]
                    let header = Array.zeroCreate<byte> 4
                    let length = if mode = "oversize" then 131073 elif mode = "truncated" then 10 else raw.Length
                    System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(Span<byte>(header), length)
                    do! stream.WriteAsync(ReadOnlyMemory<byte>(header), cancel.Token)
                    do! stream.WriteAsync(ReadOnlyMemory<byte>(raw), cancel.Token)
                    do! stream.FlushAsync(cancel.Token)
                    // Except for the truncated frame, wait until the server closes so that closing first cannot reset the
                    // connection and drop the request before the server reads it.
                    if mode <> "truncated" then
                        try
                            let! _ = receive stream cancel.Token
                            ()
                        with _ -> ()
                    return None
            } else
                submitReceipt IPAddress.Loopback port (if mode = "wrong-host" then "wrong.example" else "localhost") (if mode = "wrong-client-cert" then otherCert else clientCert)
                    serverPolicy (if mode = "wrong-observer-key" then otherKey else observer) "observer" expectedPrevious lastProof receipt signature submission cancel.Token
        let! served = accepting
        if mode = "valid" then
            Assert.True(served)
            Assert.Equal(Some entry, result)
            Assert.Equal(1, calls)
        else
            Assert.Equal(None, result)
            if mode = "noncanonical" || mode = "not-receipt" || mode = "oversize" || mode = "truncated" then
                Assert.False(served)
                Assert.Equal(0, calls)
            if mode = "lost-response" || mode = "refused" then Assert.Equal(1, calls)
            // A connection that fails authentication never reaches the signer.
            if List.contains mode [ "wrong-client-cert"; "revoked-client"; "wrong-host"; "wrong-server-pin"; "revoked-server" ] then
                Assert.False(served)
                Assert.Equal(0, calls)
    finally
        listener.Stop()
}

// Remaining list item 4: a receipt submission is never sent to a public address or without its three parts.
[<Fact>]
let ``receipt submission refuses public addresses and missing parts`` () : Task = task {
    use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let request = CertificateRequest("CN=client", key, HashAlgorithmName.SHA256)
    use cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1))
    let policy: PeerPolicy = { Root = cert; KeyHash = ""; Eku = "1.3.6.1.5.5.7.3.1"; RevocationClear = fun _ -> true }
    let receipt = encodeCasReceipt { HostId = "host"; OperationId = "operation"; Decision = "applied"; DecisionSequence = 3L; DecisionHash = String.replicate 64 "d"; ServiceGeneration = 1L; RunnerProcess = "process-1"; KeyId = "runner" }
    let signature = Array.zeroCreate<byte> 64
    use cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5.))
    let head: MeasurementHost.AnchorService.LogHead = { Sequence = 4L; Hash = String.replicate 64 "a" }
    let lastProof = String.replicate 64 "c"
    let! publicAddress = submitReceipt (IPAddress.Parse("8.8.8.8")) 443 "localhost" cert policy observer "observer" head lastProof receipt signature signature cancel.Token
    Assert.Equal(None, publicAddress)
    let! noReceipt = submitReceipt IPAddress.Loopback 1 "localhost" cert policy observer "observer" head lastProof null signature signature cancel.Token
    Assert.Equal(None, noReceipt)
    let! shortSignature = submitReceipt IPAddress.Loopback 1 "localhost" cert policy observer "observer" head lastProof receipt [| 1uy |] signature cancel.Token
    Assert.Equal(None, shortSignature)
    let! notReceipt = submitReceipt IPAddress.Loopback 1 "localhost" cert policy observer "observer" head lastProof [| 1uy |] signature signature cancel.Token
    Assert.Equal(None, notReceipt)
}
