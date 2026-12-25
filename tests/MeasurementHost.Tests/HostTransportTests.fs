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
        let initial: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "service" }
        let signer = Signer(DirectoryLog(observerDir), initial, observer, "observer", serviceKey, "service")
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
        let beforeHead = signer.Head().Value
        let beforeCopy = (copy :> IDecisionCopy).ReadDecisions()
        let hostPolicy: PeerPolicy = { Root = ca; KeyHash = digest (hostKey.ExportSubjectPublicKeyInfo()); Eku = "1.3.6.1.5.5.7.3.2"; RevocationClear = fun _ -> true }
        let serverPolicy: PeerPolicy = { Root = ca; KeyHash = digest (serverTlsKey.ExportSubjectPublicKeyInfo()); Eku = "1.3.6.1.5.5.7.3.1"; RevocationClear = fun _ -> true }
        let identity: Identity = { HostId = "host"; InstallId = (if mode = "wrong-install" then "other" else "install"); KeyId = "host-key"; PublicKeyHash = digest (hostKey.ExportSubjectPublicKeyInfo()); CertificateHash = digest hostCert.RawData; ServiceGeneration = 7L }
        use cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15.))
        listener.Start()
        let port = (listener.LocalEndpoint :?> IPEndPoint).Port
        let count = if mode = "valid" then 2 else 1
        let accepting = task {
            for _ in 1..count do
                use! accepted = listener.AcceptTcpClientAsync(cancel.Token)
                let! _ = serveOnce accepted serverCert hostPolicy identity service serviceKey "service" cancel.Token
                ()
        }
        let client = Client(IPAddress.Loopback, port, "localhost", (if mode = "same-key-other-cert" then otherHostCert else hostCert), serverPolicy, (if mode = "wrong-signing-key" then otherKey else hostKey), "host-key", (if mode = "old-generation" then 6L else 7L), serviceKey, "service") :> IAnchorStore
        let sent = if mode = "conflict" then { request with Next = { request.Next with Hash = String.replicate 64 "c" } } else request
        let result = client.Lookup(sent)
        if mode = "valid" then
            Assert.Equal(ReplayDecision Applied, result)
            Assert.Equal(ReplayDecision Applied, client.Lookup(sent))
        elif mode = "conflict" then Assert.Equal(ReplayConflict, result)
        else Assert.Equal(ReplayUnavailable, result)
        do! accepting
        Assert.Equal(Some beforeHead, signer.Head())
        Assert.Equal(beforeCopy, (copy :> IDecisionCopy).ReadDecisions())
    finally
        listener.Stop()
        Directory.Delete(root, true)
}
