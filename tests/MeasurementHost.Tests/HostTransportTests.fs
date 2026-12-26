module MeasurementHost.HostTransportTests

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
open MeasurementHost.AnchorContract
open MeasurementHost.AnchorRecord
open MeasurementHost.AnchorService
open MeasurementHost.AuthenticatedAnchorRequest
open MeasurementHost.FormalLock
open MeasurementHost.HostTransport
open MeasurementHost.ObserverDirectory
open MeasurementHost.ObserverSigner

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

// GH-164 AC-9: the real store interface queries the recorded decision over authenticated TLS without mutation.
[<Theory>]
[<InlineData("valid")>]
[<InlineData("conflict")>]
[<InlineData("same-key-other-cert")>]
[<InlineData("wrong-signing-key")>]
[<InlineData("wrong-install")>]
[<InlineData("old-generation")>]
[<InlineData("wrong-response-key")>]
[<InlineData("wrong-server-pin")>]
[<InlineData("wrong-envelope-key")>]
[<InlineData("wrong-reply-id")>]
[<InlineData("wrong-reply-hash")>]
[<InlineData("wrong-reply-nonce")>]
[<InlineData("wrong-reply-generation")>]
[<InlineData("wrong-reply-key-id")>]
[<InlineData("unknown-result")>]
[<InlineData("noncanonical")>]
[<InlineData("revoked-host")>]
[<InlineData("revoked-server")>]
[<InlineData("retired-service")>]
[<InlineData("lookup-wrong-host")>]
[<InlineData("lookup-wrong-install")>]
[<InlineData("lookup-wrong-next-host")>]
[<InlineData("lookup-wrong-next-install")>]
[<InlineData("lookup-wrong-expected-host")>]
[<InlineData("lookup-wrong-expected-install")>]
[<InlineData("read-wrong-host")>]
[<InlineData("read-wrong-install")>]
[<InlineData("read-old-generation")>]
[<InlineData("read-wrong-cert")>]
[<InlineData("read-wrong-key")>]
[<InlineData("read-wrong-server-pin")>]
[<InlineData("read-retired")>]
[<InlineData("read-stale-head")>]
[<InlineData("read-revoked-host")>]
[<InlineData("read-revoked-server")>]
[<InlineData("read-reply-nonce")>]
[<InlineData("read-reply-generation")>]
[<InlineData("read-reply-signature")>]
[<InlineData("read-reply-state")>]
[<InlineData("compare")>]
[<InlineData("compare-stale")>]
[<InlineData("compare-reply-mode")>]
let ``authenticated anchor client only replays matching decision`` (mode: string) : Task = task {
    let root = Path.Combine(Path.GetTempPath(), "morph-host-wire-" + Guid.NewGuid().ToString("N"))
    let observerDir, copyDir = Path.Combine(root, "observer"), Path.Combine(root, "copy")
    Directory.CreateDirectory(observerDir) |> ignore
    Directory.CreateDirectory(copyDir) |> ignore
    let listener = new TcpListener(IPAddress.Loopback, 0)
    try
        use caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let caRequest = CertificateRequest("CN=test root", caKey, HashAlgorithmName.SHA256)
        caRequest.CertificateExtensions.Add(X509BasicConstraintsExtension(true, false, 0, true))
        caRequest.CertificateExtensions.Add(X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true))
        use ca = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1))
        use serverTlsKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use hostKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serverCert = issue ca serverTlsKey "localhost" "1.3.6.1.5.5.7.3.1"
        use hostCert = issue ca hostKey "host" "1.3.6.1.5.5.7.3.2"
        use otherHostCert = issue ca hostKey "other-host" "1.3.6.1.5.5.7.3.2"
        use observer = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use serviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        use approver = ECDsa.Create(ECCurve.NamedCurves.nistP256)
        let hostCertificateId = digest hostCert.RawData
        let serverCertificateId = digest serverCert.RawData
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(observerDir), initial, observer, "observer", serviceKey, "service", revocationKey = approver, revocationKeyId = "approver", revocableKeys = set [hostCertificateId; digest otherHostCert.RawData; serverCertificateId; "host-key"; "service"; "other"])
        let genesis = signer.Head().Value
        let mutable saved = signer.Checkpoint().Value
        let checkpoints = { new ICheckpointStore with
            member _.Read() = Some saved
            member _.Advance(expected, current) = if expected <> saved then false else saved <- current; true }
        let guard = CheckpointBinding(signer, checkpoints, observer, "observer")
        let publisher dir name (bytes: byte array) = File.WriteAllBytes(Path.Combine(dir, name), bytes); MeasurementHost.FormalAttempt.Durable
        let copy = MeasurementHost.FileAnchorCopy.Store(copyDir, genesis, publisher)
        let generations = copy :> IGenerationCopy
        let service = DecisionService(GenerationService(guard :> IGenerationLog, generations), generations, copy :> IDecisionCopy, guard :> IDecisionLog, initial, serviceKey, "service")
        Assert.True(service.Start(7L))
        let request: CasRequest = { OperationId = "op"; Expected = initial; Next = { initial with Sequence = 1L; Hash = String.replicate 64 "b" } }
        Assert.Equal(Some Applied, service.Compare(request))
        if mode = "retired-service" || mode = "read-retired" then
            let newer = DecisionService(GenerationService(guard :> IGenerationLog, generations), generations, copy :> IDecisionCopy, guard :> IDecisionLog, initial, serviceKey, "service")
            Assert.True(newer.Start(8L))
        if mode = "revoked-host" || mode = "revoked-server" || mode = "read-revoked-host" || mode = "read-revoked-server" || mode = "read-stale-head" then
            let head = signer.Head().Value
            let revoked: KeyRevocation = { RevokedKeyId = (if mode = "read-stale-head" then "other" elif mode = "revoked-host" || mode = "read-revoked-host" then hostCertificateId else serverCertificateId); Reason = "compromise"; Sequence = head.Sequence + 1L; PreviousHash = head.Hash; KeyId = "approver" }
            Assert.True(guard.Revoke(revoked, sign approver (encodeKeyRevocation revoked)))
        let beforeHead = signer.Head().Value
        let beforeCopy = (copy :> IDecisionCopy).ReadDecisions()
        let hostPolicy: PeerPolicy = { Root = ca; KeyHash = digest (hostKey.ExportSubjectPublicKeyInfo()); Eku = "1.3.6.1.5.5.7.3.2"; RevocationClear = fun cert -> guard.RevocationClear([digest cert.RawData; "host-key"]) }
        let serverPolicy: PeerPolicy = { Root = ca; KeyHash = digest (serverTlsKey.ExportSubjectPublicKeyInfo()); Eku = "1.3.6.1.5.5.7.3.1"; RevocationClear = fun cert -> guard.RevocationClear([digest cert.RawData; "service"]) }
        let serverPolicy = if mode = "wrong-server-pin" || mode = "read-wrong-server-pin" then { serverPolicy with KeyHash = digest (otherKey.ExportSubjectPublicKeyInfo()) } else serverPolicy
        let identity: Identity = { HostId = "host"; InstallId = (if mode = "wrong-install" then "other" else "install"); KeyId = "host-key"; PublicKeyHash = digest (hostKey.ExportSubjectPublicKeyInfo()); CertificateHash = digest hostCert.RawData; ServiceGeneration = 7L }
        use cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15.))
        listener.Start()
        let port = (listener.LocalEndpoint :?> IPEndPoint).Port
        let count = if mode = "valid" then 3 else 1
        let mutable served = false
        let mutable acceptedConnection = false
        let accepting = task {
          try
            for _ in 1..count do
                use! accepted = listener.AcceptTcpClientAsync(cancel.Token)
                acceptedConnection <- true
                if mode.StartsWith("read-reply-") then
                    let! authenticated = authenticateServer (accepted.GetStream()) serverCert hostPolicy cancel.Token
                    match authenticated with
                    | None -> ()
                    | Some stream ->
                        use stream = stream
                        let! input = MeasurementHost.SignerTransport.receive stream cancel.Token
                        match input with
                        | None -> ()
                        | Some bytes ->
                            use doc = System.Text.Json.JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
                            let query = doc.RootElement
                            let nonce = if mode = "read-reply-nonce" then String.replicate 64 "0" else query.GetProperty("nonce").GetString()
                            let generation = if mode = "read-reply-generation" then 8L else 7L
                            let state = if mode = "read-reply-state" then { request.Next with HostId = "other" } else request.Next
                            let fields = [ "hostId", Text "host"; "installId", Text "install"; "generation", Number generation; "nonce", Text nonce; "keyId", Text "service"; "state", Text (Convert.ToBase64String(encodeAnchorState state)) ]
                            let signature = sign (if mode = "read-reply-signature" then otherKey else serviceKey) (canonical "anchor-read-response" fields)
                            let response = canonical "anchor-read-reply" (fields @ [ "signature", Text (Convert.ToBase64String signature) ])
                            let! _ = MeasurementHost.SignerTransport.send stream response cancel.Token
                            ()
                elif mode.StartsWith("wrong-reply-") || mode = "unknown-result" || mode = "compare-reply-mode" then
                    let! authenticated = authenticateServer (accepted.GetStream()) serverCert hostPolicy cancel.Token
                    match authenticated with
                    | None -> ()
                    | Some stream ->
                        use stream = stream
                        let! input = MeasurementHost.SignerTransport.receive stream cancel.Token
                        match input with
                        | None -> ()
                        | Some bytes ->
                            use doc = System.Text.Json.JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
                            let query = doc.RootElement
                            let operationId = if mode = "wrong-reply-id" then "other" else query.GetProperty("operationId").GetString()
                            let requestHash = if mode = "wrong-reply-hash" then String.replicate 64 "0" else query.GetProperty("requestHash").GetString()
                            let nonce = if mode = "wrong-reply-nonce" then String.replicate 64 "0" else query.GetProperty("nonce").GetString()
                            let generation = if mode = "wrong-reply-generation" then 8L else 7L
                            let keyId = if mode = "wrong-reply-key-id" then "other" else "service"
                            let result = if mode = "unknown-result" then "unknown" else "applied"
                            // Unit 14: a lookup reply answering a compare request is refused by its mode.
                            let replyMode = if mode = "compare-reply-mode" then "lookup" else query.GetProperty("mode").GetString()
                            let fields = [ "operationId", Text operationId; "requestHash", Text requestHash; "mode", Text replyMode; "nonce", Text nonce; "generation", Number generation; "result", Text result; "keyId", Text keyId ]
                            let signature = sign serviceKey (canonical "anchor-lookup-reply" fields)
                            let response = canonical "anchor-lookup-reply-envelope" (fields @ [ "signature", Text (Convert.ToBase64String signature) ])
                            let! _ = MeasurementHost.SignerTransport.send stream response cancel.Token
                            ()
                else
                    let! sent = serveOnce accepted serverCert hostPolicy identity service serviceKey "service" cancel.Token
                    served <- sent
          with :? OperationCanceledException -> ()
        }
        let client = Client(IPAddress.Loopback, port, "localhost", (if mode = "same-key-other-cert" || mode = "read-wrong-cert" then otherHostCert else hostCert), serverPolicy, (if mode = "wrong-signing-key" || mode = "read-wrong-key" then otherKey else hostKey), "host-key", (if mode = "old-generation" || mode = "read-old-generation" then 6L else 7L), (if mode = "wrong-response-key" then otherKey else serviceKey), "service", (if mode = "read-wrong-host" || mode = "lookup-wrong-host" then "other" else "host"), (if mode = "read-wrong-install" || mode = "lookup-wrong-install" then "other" else "install"), ?envelopeKey = (if mode = "wrong-envelope-key" then Some otherKey else None)) :> IAnchorStore
        if mode = "valid" then Assert.Equal(Some request.Next, client.Read())
        Assert.Throws<NotSupportedException>(fun () -> client.Prepare(request) |> ignore) |> ignore
        // Unit 14: the authenticated CAS. A new step from the current value applies; a stale expected value does not.
        if mode.StartsWith("compare") then
            let step: CasRequest = { OperationId = "op-2"; Expected = request.Next; Next = { request.Next with Sequence = 2L; Hash = String.replicate 64 "c" } }
            match mode with
            | "compare" ->
                Assert.Equal(Some Applied, client.Decide(step))
                Assert.Equal(Some step.Next, service.Read())
            | "compare-stale" ->
                Assert.Equal(Some NotApplied, client.Decide({ step with Expected = initial }))
                Assert.Equal(Some request.Next, service.Read())
            | _ -> Assert.Equal(None, client.Decide(step))
            do! accepting
        else
            let sent =
                if mode = "conflict" then { request with Next = { request.Next with Hash = String.replicate 64 "c" } }
                elif mode = "lookup-wrong-next-host" then { request with Next = { request.Next with HostId = "other" } }
                elif mode = "lookup-wrong-next-install" then { request with Next = { request.Next with InstallId = "other" } }
                elif mode = "lookup-wrong-expected-host" then { request with Expected = { request.Expected with HostId = "other" } }
                elif mode = "lookup-wrong-expected-install" then { request with Expected = { request.Expected with InstallId = "other" } }
                else request
            let result =
                if mode.StartsWith("read-") then
                    if client.Read().IsNone then ReplayUnavailable else ReplayDecision Applied
                elif mode = "noncanonical" then
                    let rawQuery = task {
                        use socket = new TcpClient()
                        do! socket.ConnectAsync(IPAddress.Loopback, port, cancel.Token)
                        let! connected = authenticateClient (socket.GetStream()) "localhost" hostCert serverPolicy cancel.Token
                        match connected with
                        | None -> return ReplayUnavailable
                        | Some stream ->
                            use stream = stream
                            let initial: MeasurementHost.AuthenticatedAnchorRequest.Request = { HostId = sent.Expected.HostId; InstallId = sent.Expected.InstallId; OperationId = sent.OperationId; KeyId = "host-key"; ServiceGeneration = 7L; Expected = sent.Expected; Next = sent.Next; RequestHash = ""; Signature = [||] }
                            let hashed = { initial with RequestHash = digest (payloadBytes initial) }
                            let signed = { hashed with Signature = sign hostKey (signingBytes hashed) }
                            let nonce = String.replicate 64 "a"
                            let envelope = canonical "anchor-lookup-envelope" [ "requestHash", Text signed.RequestHash; "requestSignature", Text (Convert.ToBase64String signed.Signature); "mode", Text "lookup"; "nonce", Text nonce ]
                            let outer = sign hostKey envelope
                            let raw = canonical "anchor-lookup-query" [ "mode", Text "lookup"; "installId", Text signed.InstallId; "hostId", Text signed.HostId; "operationId", Text signed.OperationId; "keyId", Text signed.KeyId; "generation", Number signed.ServiceGeneration; "expected", Text (Convert.ToBase64String(encodeAnchorState signed.Expected)); "next", Text (Convert.ToBase64String(encodeAnchorState signed.Next)); "requestHash", Text signed.RequestHash; "requestSignature", Text (Convert.ToBase64String signed.Signature); "nonce", Text nonce; "envelopeSignature", Text (Convert.ToBase64String outer) ]
                            let! sent = MeasurementHost.SignerTransport.send stream raw cancel.Token
                            if not sent then return ReplayUnavailable else
                            let! response = MeasurementHost.SignerTransport.receive stream cancel.Token
                            return if response.IsSome then ReplayDecision Applied else ReplayUnavailable
                    }
                    rawQuery.GetAwaiter().GetResult()
                else client.Lookup(sent)
            if mode.StartsWith("lookup-wrong-") then cancel.Cancel()
            if mode = "valid" then
                Assert.Equal(ReplayDecision Applied, result)
                Assert.Equal(ReplayDecision Applied, client.Lookup(sent))
            elif mode = "conflict" then Assert.Equal(ReplayConflict, result)
            else Assert.Equal(ReplayUnavailable, result)
            do! accepting
            if mode.StartsWith("lookup-wrong-") then Assert.False(acceptedConnection)
            if mode = "read-wrong-host" || mode = "read-wrong-install" || mode = "read-wrong-cert" || mode = "read-wrong-key" || mode = "read-stale-head" then Assert.False(served)
            Assert.Equal(Some beforeHead, signer.Head())
            Assert.Equal(beforeCopy, (copy :> IDecisionCopy).ReadDecisions())
    finally
        listener.Stop()
        Directory.Delete(root, true)
}
