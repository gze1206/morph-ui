module MeasurementHost.AnchorAuthenticationTests

open System
open System.Net.Security
open System.Security.Cryptography
open System.Security.Cryptography.X509Certificates
open Xunit
open MeasurementHost.AnchorAuthentication

let private sha (bytes: byte array) = Convert.ToHexString(SHA256.HashData bytes).ToLowerInvariant()
let private rootAndLeaf (eku: string) =
    let rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let rootRequest = CertificateRequest("CN=test root", rootKey, HashAlgorithmName.SHA256)
    rootRequest.CertificateExtensions.Add(X509BasicConstraintsExtension(true, false, 0, true))
    rootRequest.CertificateExtensions.Add(X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign ||| X509KeyUsageFlags.CrlSign, true))
    let root = rootRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1))
    let key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let req = CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256)
    req.CertificateExtensions.Add(X509BasicConstraintsExtension(false, false, 0, true))
    req.CertificateExtensions.Add(X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true))
    let usages = OidCollection()
    usages.Add(Oid(eku)) |> ignore
    req.CertificateExtensions.Add(X509EnhancedKeyUsageExtension(usages, true))
    let leaf = req.Create(root, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1), RandomNumberGenerator.GetBytes(16))
    rootKey, root, key, leaf

// GH-164 AC-9: the peer must chain to the pinned root and pinned public key, with a readable non-revoked log.
[<Fact>]
let ``pinned peer validates custom trust and refuses altered identity`` () =
    let rootKey, root, key, leaf = rootAndLeaf "1.3.6.1.5.5.7.3.1"
    use rootKey = rootKey
    use root = root
    use key = key
    use leaf = leaf
    let otherRootKey, otherRoot, otherKey, otherLeaf = rootAndLeaf "1.3.6.1.5.5.7.3.1"
    use otherRootKey = otherRootKey
    use otherRoot = otherRoot
    use otherKey = otherKey
    use otherLeaf = otherLeaf
    let policy = { Root = root; KeyHash = sha (key.ExportSubjectPublicKeyInfo()); Eku = "1.3.6.1.5.5.7.3.1"; RevocationClear = fun _ -> true }
    Assert.False(validatePeer refusingPolicy leaf SslPolicyErrors.None)
    Assert.True(validatePeer policy leaf SslPolicyErrors.RemoteCertificateChainErrors)
    Assert.False(validatePeer { policy with Eku = "1.3.6.1.5.5.7.3.2" } leaf SslPolicyErrors.RemoteCertificateChainErrors)
    Assert.False(validatePeer { policy with KeyHash = sha (rootKey.ExportSubjectPublicKeyInfo()) } root SslPolicyErrors.None)
    Assert.False(validatePeer { policy with Root = leaf } leaf SslPolicyErrors.None)
    let selfRequest = CertificateRequest("CN=endpoint", key, HashAlgorithmName.SHA256)
    selfRequest.CertificateExtensions.Add(X509BasicConstraintsExtension(false, false, 0, true))
    use selfSignedLeaf = selfRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(5))
    Assert.False(validatePeer { policy with Root = selfSignedLeaf } selfSignedLeaf SslPolicyErrors.None)
    use intermediateKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let caRequest = CertificateRequest("CN=intermediate", intermediateKey, HashAlgorithmName.SHA256)
    caRequest.CertificateExtensions.Add(X509BasicConstraintsExtension(true, false, 0, true))
    caRequest.CertificateExtensions.Add(X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign ||| X509KeyUsageFlags.DigitalSignature, true))
    use intermediate = caRequest.Create(root, DateTimeOffset.UtcNow.AddMinutes(-10), DateTimeOffset.UtcNow.AddMinutes(10), RandomNumberGenerator.GetBytes(16))
    Assert.False(validatePeer { policy with KeyHash = sha (intermediateKey.ExportSubjectPublicKeyInfo()) } intermediate SslPolicyErrors.RemoteCertificateChainErrors)
    Assert.False(validatePeer policy otherLeaf SslPolicyErrors.RemoteCertificateChainErrors)
    Assert.False(validatePeer { policy with Root = otherRoot } leaf SslPolicyErrors.RemoteCertificateChainErrors)
    Assert.False(validatePeer { policy with KeyHash = sha (otherKey.ExportSubjectPublicKeyInfo()) } leaf SslPolicyErrors.RemoteCertificateChainErrors)
    Assert.False(validatePeer { policy with RevocationClear = fun _ -> false } leaf SslPolicyErrors.RemoteCertificateChainErrors)
    Assert.False(validatePeer { policy with RevocationClear = fun _ -> failwith "unavailable" } leaf SslPolicyErrors.RemoteCertificateChainErrors)
    Assert.False(validatePeer policy leaf SslPolicyErrors.RemoteCertificateNameMismatch)
// GH-164 AC-9: a pinned but expired certificate cannot authenticate.
[<Fact>]
let ``expired peer is refused`` () =
    use rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let rootRequest = CertificateRequest("CN=test root", rootKey, HashAlgorithmName.SHA256)
    rootRequest.CertificateExtensions.Add(X509BasicConstraintsExtension(true, false, 0, true))
    rootRequest.CertificateExtensions.Add(X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true))
    use root = rootRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(1))
    use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let request = CertificateRequest("CN=expired", key, HashAlgorithmName.SHA256)
    request.CertificateExtensions.Add(X509BasicConstraintsExtension(false, false, 0, true))
    use leaf = request.Create(root, DateTimeOffset.UtcNow.AddHours(-2), DateTimeOffset.UtcNow.AddHours(-1), RandomNumberGenerator.GetBytes(16))
    let policy = { Root = root; KeyHash = sha (key.ExportSubjectPublicKeyInfo()); Eku = "1.3.6.1.5.5.7.3.1"; RevocationClear = fun _ -> true }
    Assert.False(validatePeer policy leaf SslPolicyErrors.RemoteCertificateChainErrors)

open System.Net
open System.Net.Sockets
open System.Threading
open System.Threading.Tasks

let private issueLeaf (root: X509Certificate2) (key: ECDsa) (name: string) (usage: string) =
    let request = CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256)
    request.CertificateExtensions.Add(X509BasicConstraintsExtension(false, false, 0, true))
    request.CertificateExtensions.Add(X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true))
    let uses = OidCollection()
    uses.Add(Oid(usage)) |> ignore
    request.CertificateExtensions.Add(X509EnhancedKeyUsageExtension(uses, true))
    let names = SubjectAlternativeNameBuilder()
    names.AddDnsName(name)
    request.CertificateExtensions.Add(names.Build())
    use publicLeaf = request.Create(root, DateTimeOffset.UtcNow.AddMinutes(-10), DateTimeOffset.UtcNow.AddMinutes(10), RandomNumberGenerator.GetBytes(16))
    use keyed = publicLeaf.CopyWithPrivateKey(key)
    X509CertificateLoader.LoadPkcs12(keyed.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.UserKeySet)

// GH-164 AC-9: mutual TLS checks both independently pinned peers on a real loopback connection.
[<Theory>]
[<InlineData("valid")>]
[<InlineData("server-key")>]
[<InlineData("client-key")>]
[<InlineData("server-name")>]
[<InlineData("revoked-server")>]
[<InlineData("revoked-client")>]
let ``mutual TLS requires pinned client and server`` (mode: string) : Task = task {
    use rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let rootRequest = CertificateRequest("CN=test root", rootKey, HashAlgorithmName.SHA256)
    rootRequest.CertificateExtensions.Add(X509BasicConstraintsExtension(true, false, 0, true))
    rootRequest.CertificateExtensions.Add(X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true))
    use root = rootRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1))
    use serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    use clientKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    use serverCert = issueLeaf root serverKey "localhost" "1.3.6.1.5.5.7.3.1"
    use clientCert = issueLeaf root clientKey "client" "1.3.6.1.5.5.7.3.2"
    let serverPolicy = { Root = root; KeyHash = sha (serverKey.ExportSubjectPublicKeyInfo()); Eku = "1.3.6.1.5.5.7.3.1"; RevocationClear = fun _ -> true }
    let clientPolicy = { Root = root; KeyHash = sha (clientKey.ExportSubjectPublicKeyInfo()); Eku = "1.3.6.1.5.5.7.3.2"; RevocationClear = fun _ -> true }
    let serverPolicy = if mode = "server-key" then { serverPolicy with KeyHash = sha (clientKey.ExportSubjectPublicKeyInfo()) } elif mode = "revoked-server" then { serverPolicy with RevocationClear = fun _ -> false } else serverPolicy
    let clientPolicy = if mode = "client-key" then { clientPolicy with KeyHash = sha (serverKey.ExportSubjectPublicKeyInfo()) } elif mode = "revoked-client" then { clientPolicy with RevocationClear = fun _ -> false } else clientPolicy
    use cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10.))
    let listener = new TcpListener(IPAddress.Loopback, 0)
    listener.Start()
    try
        let port = (listener.LocalEndpoint :?> IPEndPoint).Port
        use client = new TcpClient()
        let acceptTask = listener.AcceptTcpClientAsync()
        do! client.ConnectAsync(IPAddress.Loopback, port)
        use! server = acceptTask
        let serverTask = authenticateServer (server.GetStream()) serverCert clientPolicy cancel.Token
        let clientTask = authenticateClient (client.GetStream()) (if mode = "server-name" then "wrong.example" else "localhost") clientCert serverPolicy cancel.Token
        let! connectedClient = clientTask
        let! connectedServer = serverTask
        try
            if mode = "valid" then
                Assert.True(connectedClient.IsSome)
                Assert.True(connectedServer.IsSome)
                Assert.True(connectedClient.Value.IsMutuallyAuthenticated)
                Assert.True(connectedServer.Value.IsMutuallyAuthenticated)
            elif mode = "client-key" || mode = "revoked-client" then Assert.True(connectedServer.IsNone)
            else Assert.True(connectedClient.IsNone)
        finally
            connectedClient |> Option.iter (fun stream -> stream.Dispose())
            connectedServer |> Option.iter (fun stream -> stream.Dispose())
    finally listener.Stop()
}
