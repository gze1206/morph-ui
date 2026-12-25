module MeasurementHost.AnchorAuthentication

open System
open System.Net.Security
open System.Security.Cryptography
open System.Security.Cryptography.X509Certificates

type PeerPolicy = { Root: X509Certificate2; KeyHash: string; Eku: string; RevocationClear: X509Certificate2 -> bool }
let refusingPolicy = { Root = null; KeyHash = ""; Eku = ""; RevocationClear = fun _ -> false }

// Supplied revocation checking is a boundary; the actual signed log integration remains required.
let validatePeer (policy: PeerPolicy) (certificate: X509Certificate2) (errors: SslPolicyErrors) =
    try
        if isNull (box policy) || isNull policy.Root || isNull certificate || isNull (box policy.RevocationClear) ||
           String.IsNullOrWhiteSpace(policy.Eku) || String.IsNullOrWhiteSpace(policy.KeyHash) ||
           (errors <> SslPolicyErrors.None && errors <> SslPolicyErrors.RemoteCertificateChainErrors) then false
        else
            let isCa = certificate.Extensions |> Seq.cast<X509Extension> |> Seq.exists (fun extension ->
                match extension with
                | :? X509BasicConstraintsExtension as constraints -> constraints.CertificateAuthority
                | _ -> false)
            let fingerprint = SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()) |> Convert.ToHexString |> fun s -> s.ToLowerInvariant()
            if isCa || fingerprint <> policy.KeyHash then false else
            use chain = new X509Chain()
            chain.ChainPolicy.TrustMode <- X509ChainTrustMode.CustomRootTrust
            chain.ChainPolicy.CustomTrustStore.Add(policy.Root) |> ignore
            chain.ChainPolicy.DisableCertificateDownloads <- true
            chain.ChainPolicy.RevocationMode <- X509RevocationMode.NoCheck
            chain.ChainPolicy.ApplicationPolicy.Add(Oid(policy.Eku)) |> ignore
            chain.Build(certificate) && chain.ChainElements.Count > 1 && policy.RevocationClear certificate
    with _ -> false


open System.IO
open System.Threading
open System.Threading.Tasks

let private callback policy =
    RemoteCertificateValidationCallback(fun _ cert _ errors ->
        if isNull cert then false else
        use peer = new X509Certificate2(cert)
        validatePeer policy peer errors)

let authenticateClient (stream: Stream) (targetHost: string) (clientCertificate: X509Certificate2) (policy: PeerPolicy) (cancellation: CancellationToken) : Task<SslStream option> = task {
    if isNull stream || String.IsNullOrWhiteSpace targetHost || isNull clientCertificate || not clientCertificate.HasPrivateKey || isNull (box policy) || policy.Eku <> "1.3.6.1.5.5.7.3.1" then return None else
    let ssl = new SslStream(stream, false, callback policy)
    try
        let options = SslClientAuthenticationOptions()
        options.TargetHost <- targetHost
        options.ClientCertificates <- X509CertificateCollection([| clientCertificate :> X509Certificate |])
        do! ssl.AuthenticateAsClientAsync(options, cancellation)
        if ssl.IsAuthenticated && ssl.IsMutuallyAuthenticated then return Some ssl
        else ssl.Dispose(); return None
    with _ -> ssl.Dispose(); return None
}

let authenticateServer (stream: Stream) (serverCertificate: X509Certificate2) (policy: PeerPolicy) (cancellation: CancellationToken) : Task<SslStream option> = task {
    if isNull stream || isNull serverCertificate || not serverCertificate.HasPrivateKey || isNull (box policy) || policy.Eku <> "1.3.6.1.5.5.7.3.2" then return None else
    let ssl = new SslStream(stream, false, callback policy)
    try
        let options = SslServerAuthenticationOptions()
        options.ServerCertificate <- serverCertificate
        options.ClientCertificateRequired <- true
        do! ssl.AuthenticateAsServerAsync(options, cancellation)
        if ssl.IsAuthenticated && ssl.IsMutuallyAuthenticated then return Some ssl
        else ssl.Dispose(); return None
    with _ -> ssl.Dispose(); return None
}
