module MeasurementHost.HostKeyTests

open System
open System.Security.Cryptography
open System.Security.Cryptography.X509Certificates
open Xunit
open MeasurementHost.HostKey

// Item 192, remaining list item 9, decision 2: the host key adapter. The rules are tested over a fake store with test
// certificates made in memory. No test creates a key in a certificate store, asks the TPM, changes an ACL or needs an
// administrator; the Windows store is only searched read-only for a thumbprint no certificate has.

let private runner = "S-1-5-21-1000-2000-3000-1001"
let private administrators = "S-1-5-32-544"
let private system = "S-1-5-18"
let private users = "S-1-5-32-545"
// GENERIC_ALL, GENERIC_READ, READ_CONTROL and WRITE_DAC.
let private all = 0x10000000u
let private read = 0x80000000u
let private readControl = 0x20000u
let private writeDac = 0x40000u

let private certificateWith (curve: ECCurve) (usages: string list) =
    use key = ECDsa.Create(curve)
    let request = CertificateRequest("CN=gh164 test host", key, HashAlgorithmName.SHA256)
    if not usages.IsEmpty then
        let oids = OidCollection()
        for usage in usages do oids.Add(Oid(usage)) |> ignore
        request.CertificateExtensions.Add(X509EnhancedKeyUsageExtension(oids, false))
    request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1.), DateTimeOffset.UtcNow.AddDays(1.))

let private hostCertificate () = certificateWith ECCurve.NamedCurves.nistP256 [ ClientAuthentication ]

let private ace sid mask = { Sid = sid; Kind = 0uy; Mask = mask; Flags = 0uy }

let private factsOf (certificate: X509Certificate2) =
    { Certificate = certificate; Provider = TpmProvider; AlgorithmGroup = "ECDSA"; KeySize = 256; ExportPolicy = 0
      Owner = administrators; DaclPresent = true; Aces = [ ace system all; ace administrators all; ace runner read ] }

type private FakeStore(found: KeyFacts list, tpm: bool option, opened: X509Certificate2 -> ECDsa option) =
    member val Searched : string list = [] with get, set
    member val TpmAsked = 0 with get, set
    interface IHostKeyStore with
        member this.Find(value) = this.Searched <- this.Searched @ [ value ]; found
        member this.TpmP256() = this.TpmAsked <- this.TpmAsked + 1; tpm
        member _.Open(certificate) = opened certificate

let private privateKey (certificate: X509Certificate2) = Option.ofObj (certificate.GetECDsaPrivateKey())
let private storeOf (facts: KeyFacts list) = FakeStore(facts, Some false, privateKey)
let private openFacts (facts: KeyFacts) = openWith (storeOf [ facts ]) runner facts.Certificate.Thumbprint

// Decision 2: the settings name the certificate by a thumbprint of 40 uppercase hexadecimal digits.
[<Fact>]
let ``host key thumbprints are forty uppercase hexadecimal digits`` () =
    Assert.True(thumbprint (String.replicate 40 "A"))
    Assert.True(thumbprint "0123456789ABCDEF0123456789ABCDEF01234567")
    for value in [ null; ""; String.replicate 39 "A"; String.replicate 41 "A"; String.replicate 40 "a"; String.replicate 39 "A" + "G"
                   String.replicate 39 "A" + " "; " " + String.replicate 40 "A"; String.replicate 40 "A" + "\n" ] do
        Assert.Equal((value, false), (value, thumbprint value))

// Decision 2: a TPM key of the named certificate opens with its certificate, its private key and the hash the service pins;
// the TPM is not asked about a TPM key.
[<Fact>]
let ``host key opens a non-exportable TPM key of the named certificate`` () =
    use certificate = hostCertificate ()
    let store = storeOf [ factsOf certificate ]
    match openWith store runner certificate.Thumbprint with
    | Some key ->
        Assert.Same(certificate, key.Certificate)
        Assert.True((certificate.PublicKey.ExportSubjectPublicKeyInfo() = key.Key.ExportSubjectPublicKeyInfo()))
        Assert.Equal((SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()) |> Convert.ToHexString).ToLowerInvariant(), key.PublicKeyHash)
        let data = Text.Encoding.UTF8.GetBytes "gh164"
        use publicKey = certificate.GetECDsaPublicKey()
        Assert.True(publicKey.VerifyData(data, key.Key.SignData(data, HashAlgorithmName.SHA256), HashAlgorithmName.SHA256))
    | None -> Assert.Fail("the TPM key was refused")
    Assert.Equal<string list>([ certificate.Thumbprint ], store.Searched)
    Assert.Equal(0, store.TpmAsked)
    // A thumbprint that is not a thumbprint is refused before the store is searched.
    let unsearched = storeOf [ factsOf certificate ]
    Assert.Equal(None, openWith unsearched runner (certificate.Thumbprint.ToLowerInvariant()))
    Assert.Equal(None, openWith unsearched runner null)
    Assert.Empty(unsearched.Searched)
    Assert.Equal(None, openWith Unchecked.defaultof<IHostKeyStore> runner certificate.Thumbprint)

// Decision 2: the software key storage provider only when the TPM provider is missing or lacks P-256. A TPM that supports
// P-256, or one that cannot be told, refuses a software key.
[<Fact>]
let ``host key takes a software key only without a P-256 TPM`` () =
    use certificate = hostCertificate ()
    let software = { factsOf certificate with Provider = SoftwareProvider }
    let withTpm tpm = FakeStore([ software ], tpm, privateKey)
    let missing = withTpm (Some false)
    Assert.True((openWith missing runner certificate.Thumbprint).IsSome)
    Assert.Equal(1, missing.TpmAsked)
    for tpm in [ Some true; None ] do
        Assert.Equal((tpm, false), (tpm, (openWith (withTpm tpm) runner certificate.Thumbprint).IsSome))
    for provider in [ ""; "Microsoft Smart Card Key Storage Provider"; "Microsoft Platform Crypto Provider "; "microsoft platform crypto provider" ] do
        Assert.Equal((provider, false), (provider, (openFacts { factsOf certificate with Provider = provider }).IsSome))

// Decision 2: exactly one certificate of that thumbprint, carrying a private key, an ECDSA P-256 public key and the client
// authentication usage the service's peer policy requires; a non-exportable ECDSA P-256 key whose opened public key is the
// certificate's.
[<Fact>]
let ``host key refuses certificates and keys that do not fit`` () =
    use certificate = hostCertificate ()
    use other = hostCertificate ()
    let refused (label: string) (store: IHostKeyStore) (value: string) = Assert.Equal((label, false), (label, (openWith store runner value).IsSome))
    refused "none" (storeOf []) certificate.Thumbprint
    refused "two" (storeOf [ factsOf certificate; factsOf certificate ]) certificate.Thumbprint
    refused "another thumbprint" (storeOf [ factsOf other ]) certificate.Thumbprint
    refused "null facts" (storeOf [ Unchecked.defaultof<KeyFacts> ]) certificate.Thumbprint
    refused "null certificate" (storeOf [ { factsOf certificate with Certificate = null } ]) certificate.Thumbprint
    use publicOnly = X509CertificateLoader.LoadCertificate(certificate.RawData)
    // The store reports no private key even though the key opens.
    refused "no private key" (FakeStore([ factsOf publicOnly ], Some false, fun _ -> privateKey certificate)) certificate.Thumbprint
    use p384 = certificateWith ECCurve.NamedCurves.nistP384 [ ClientAuthentication ]
    refused "P-384" (storeOf [ factsOf p384 ]) p384.Thumbprint
    // A 256-bit curve that is not P-256.
    use brainpool = certificateWith ECCurve.NamedCurves.brainpoolP256r1 [ ClientAuthentication ]
    refused "brainpoolP256r1" (storeOf [ factsOf brainpool ]) brainpool.Thumbprint
    use rsaKey = RSA.Create(2048)
    use rsa =
        let request = CertificateRequest("CN=gh164 test host", rsaKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
        let oids = OidCollection()
        oids.Add(Oid(ClientAuthentication)) |> ignore
        request.CertificateExtensions.Add(X509EnhancedKeyUsageExtension(oids, false))
        request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1.), DateTimeOffset.UtcNow.AddDays(1.))
    refused "RSA" (storeOf [ factsOf rsa ]) rsa.Thumbprint
    use server = certificateWith ECCurve.NamedCurves.nistP256 [ "1.3.6.1.5.5.7.3.1" ]
    refused "server usage" (storeOf [ factsOf server ]) server.Thumbprint
    use noUsage = certificateWith ECCurve.NamedCurves.nistP256 []
    refused "no usage" (storeOf [ factsOf noUsage ]) noUsage.Thumbprint
    use both = certificateWith ECCurve.NamedCurves.nistP256 [ "1.3.6.1.5.5.7.3.1"; ClientAuthentication ]
    Assert.True((openFacts (factsOf both)).IsSome)
    refused "RSA key" (storeOf [ { factsOf certificate with AlgorithmGroup = "RSA" } ]) certificate.Thumbprint
    refused "384-bit key" (storeOf [ { factsOf certificate with KeySize = 384 } ]) certificate.Thumbprint
    // CNG export policy flags: allow export, allow plaintext export, allow archiving, allow plaintext archiving; -1 unread.
    for policy in [ 1; 2; 4; 8; 3; -1 ] do
        refused (sprintf "export %d" policy) (storeOf [ { factsOf certificate with ExportPolicy = policy } ]) certificate.Thumbprint
    refused "not opened" (FakeStore([ factsOf certificate ], Some false, fun _ -> None)) certificate.Thumbprint
    refused "other key opened" (FakeStore([ factsOf certificate ], Some false, fun _ -> privateKey other)) certificate.Thumbprint
    refused "open throws" (FakeStore([ factsOf certificate ], Some false, fun _ -> raise (CryptographicException()))) certificate.Thumbprint

// Decision 2 and evidence `anchor-nonadmin-key-refusal`, with a fake ACL: Administrators or SYSTEM own the key, and only
// Administrators, SYSTEM and the runner may use it. The runner may not change or re-grant it. Deny and inherit-only
// entries grant nothing on the key.
[<Fact>]
let ``host key refuses keys other accounts may use or re-grant`` () =
    use certificate = hostCertificate ()
    let fits = factsOf certificate
    let check (label: string) (expected: bool) (facts: KeyFacts) = Assert.Equal((label, expected), (label, (openFacts facts).IsSome))
    check "system owner" true { fits with Owner = system }
    check "deny users" true { fits with Aces = fits.Aces @ [ { ace users all with Kind = 1uy } ] }
    check "inherit-only users" true { fits with Aces = fits.Aces @ [ { ace users all with Flags = 0x08uy } ] }
    check "inherited administrators" true { fits with Aces = [ { ace administrators all with Flags = 0x10uy }; ace runner read ] }
    check "runner read control" true { fits with Aces = [ ace administrators all; ace runner (read ||| readControl) ] }
    check "no runner entry" true { fits with Aces = [ ace system all; ace administrators all ] }
    check "runner owner" false { fits with Owner = runner }
    check "users owner" false { fits with Owner = users }
    check "no owner" false { fits with Owner = "" }
    check "no DACL" false { fits with DaclPresent = false; Aces = [] }
    check "null entries" false { fits with Aces = Unchecked.defaultof<KeyAce list> }
    check "null entry" false { fits with Aces = fits.Aces @ [ Unchecked.defaultof<KeyAce> ] }
    for sid in [ users; "S-1-1-0"; "S-1-5-11"; "S-1-5-4"; "S-1-5-21-1000-2000-3000-1002" ] do
        check ("allow " + sid) false { fits with Aces = fits.Aces @ [ ace sid read ] }
    check "inherited users" false { fits with Aces = fits.Aces @ [ { ace users read with Flags = 0x10uy } ] }
    for mask in [ all; writeDac; 0x80000u; 0x10000u; 0x40000000u; 0x02000000u; 0x2u; 0x4u; 0x10u; 0x40u; 0x100u ] do
        check (sprintf "runner 0x%x" mask) false { fits with Aces = [ ace administrators all; ace runner (read ||| mask) ] }
    check "unknown entry" false { fits with Aces = fits.Aces @ [ { ace administrators all with Kind = 2uy } ] }
    check "object entry" false { fits with Aces = fits.Aces @ [ { ace administrators all with Kind = 5uy } ] }
    // No runner account refuses, even for a key only Administrators and SYSTEM may use.
    let administratorsOnly = { fits with Aces = [ ace system all; ace administrators all ] }
    Assert.True((openWith (storeOf [ administratorsOnly ]) runner certificate.Thumbprint).IsSome)
    for account in [ null; "" ] do
        Assert.Equal((account, false), (account, (openWith (storeOf [ administratorsOnly ]) account certificate.Thumbprint).IsSome))

// Decision 2: the Windows store is searched read-only; a thumbprint no certificate has finds nothing and opens nothing.
// Elsewhere the store finds nothing.
[<Fact>]
let ``host key machine store finds no certificate for an unused thumbprint`` () =
    let unused = "00000000000000000000000000000000000000A1"
    Assert.Empty((WindowsHostKeyStore() :> IHostKeyStore).Find unused)
    Assert.Equal(None, openMachine unused)
    Assert.Equal(None, openMachine "not a thumbprint")
    if not (OperatingSystem.IsWindows()) then
        Assert.Equal(None, (WindowsHostKeyStore() :> IHostKeyStore).TpmP256())
