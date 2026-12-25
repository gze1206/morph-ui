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

let authenticateClient (_stream: Stream) (_targetHost: string) (_clientCertificate: X509Certificate2) (_policy: PeerPolicy) (_cancellation: CancellationToken) : Task<SslStream option> = Task.FromResult None
let authenticateServer (_stream: Stream) (_serverCertificate: X509Certificate2) (_policy: PeerPolicy) (_cancellation: CancellationToken) : Task<SslStream option> = Task.FromResult None
