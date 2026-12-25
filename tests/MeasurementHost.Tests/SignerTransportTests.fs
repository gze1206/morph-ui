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

// GH-164 AC-9: TLS and the registered service key both protect observer decisions.
[<Theory>]
[<InlineData("valid")>]
[<InlineData("old-generation")>]
[<InlineData("wrong-signature")>]
[<InlineData("wrong-client-cert")>]
[<InlineData("wrong-server-pin")>]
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
        let serverPolicy = if mode = "wrong-server-pin" then { serverPolicy with KeyHash = digest (otherKey.ExportSubjectPublicKeyInfo()) } else serverPolicy
        use cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15.))
        listener.Start()
        let port = (listener.LocalEndpoint :?> IPEndPoint).Port
        let accepting = task {
            use! accepted = listener.AcceptTcpClientAsync(cancel.Token)
            return! serveOnce accepted serverCert clientPolicy guard cancel.Token
        }
        let! receipt = append IPAddress.Loopback port "localhost" (if mode = "wrong-client-cert" then otherCert else clientCert) serverPolicy observer "observer" record signature cancel.Token
        let! served = accepting
        if mode = "valid" then
            Assert.True(served)
            Assert.True(receipt.IsSome)
            Assert.True(verifyAppendReceipt observer "observer" record signature receipt.Value)
            Assert.Equal(receipt.Value.Head.Hash, saved.Record.Hash)
        else Assert.True(receipt.IsNone)
    finally
        listener.Stop()
        Directory.Delete(root, true)
}
