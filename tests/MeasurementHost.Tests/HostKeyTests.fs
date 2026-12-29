module MeasurementHost.HostKeyTests

open System
open System.Security.AccessControl
open System.Security.Cryptography
open System.Security.Cryptography.X509Certificates
open System.Security.Principal
open Xunit
open MeasurementHost.HostKey

// Item 192, remaining list item 9, decision 2: the host key adapter. The rules are tested over a fake store with test
// certificates made in memory, and the security descriptor mapping over descriptors built in memory. No test creates a key
// in a certificate store, asks the TPM, changes an ACL or needs an administrator; the Windows store is only searched
// read-only for a thumbprint no certificate has.

let private runner = "S-1-5-21-1000-2000-3000-1001"
let private administrators = "S-1-5-32-544"
let private system = "S-1-5-18"
let private users = "S-1-5-32-545"
// GENERIC_ALL, GENERIC_READ, READ_CONTROL and WRITE_DAC.
let private all = 0x10000000u
let private read = 0x80000000u
let private readControl = 0x20000u
let private writeDac = 0x40000u
let private now = DateTime.UtcNow

type private Extension =
    | Usages of string list
    | KeyUsage of X509KeyUsageFlags

// A test certificate and the parameters of its private key.
let private materialWith (curve: ECCurve) (extensions: Extension list) =
    use key = ECDsa.Create(curve)
    let request = CertificateRequest("CN=gh164 test host", key, HashAlgorithmName.SHA256)
    for extension in extensions do
        match extension with
        | Usages usages ->
            let oids = OidCollection()
            for usage in usages do oids.Add(Oid(usage)) |> ignore
            request.CertificateExtensions.Add(X509EnhancedKeyUsageExtension(oids, false))
        | KeyUsage flags -> request.CertificateExtensions.Add(X509KeyUsageExtension(flags, true))
    request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1.), DateTimeOffset.UtcNow.AddDays(1.)), key.ExportParameters(true)

let private certificateWith (curve: ECCurve) (usages: string list) = fst (materialWith curve (if usages.IsEmpty then [] else [ Usages usages ]))
let private hostCertificate () = certificateWith ECCurve.NamedCurves.nistP256 [ ClientAuthentication ]

let private ace sid mask = { Sid = sid; Kind = 0uy; Mask = mask; Flags = 0uy }
let private aces = [ ace system all; ace administrators all; ace runner read ]

let private factsOf (certificate: X509Certificate2) =
    { Certificate = certificate; Key = (try certificate.GetECDsaPrivateKey() with _ -> null); Provider = TpmProvider
      AlgorithmGroup = "ECDSA"; KeySize = 256; ExportPolicy = 0; Owner = administrators; DaclPresent = true; Aces = aces }

type private FakeStore(find: unit -> KeyFacts list, tpm: bool option) =
    member val Searched : string list = [] with get, set
    member val Found : KeyFacts list = [] with get, set
    member val TpmAsked = 0 with get, set
    interface IHostKeyStore with
        member this.Find(value) =
            this.Searched <- this.Searched @ [ value ]
            this.Found <- find ()
            this.Found
        member this.TpmP256() = this.TpmAsked <- this.TpmAsked + 1; tpm

let private storeWith (tpm: bool option) = FakeStore((fun () -> []), tpm)
let private selected (store: IHostKeyStore) (value: string) (found: KeyFacts list) = (select store now runner value found).IsSome
let private fits (facts: KeyFacts) = selected (storeWith (Some false)) facts.Certificate.Thumbprint [ facts ]

// New objects for each search, as the Windows store returns them, so `openWith` may dispose them.
let private fresh (raw: byte array) (parameters: ECParameters) () =
    let key = ECDsa.Create(parameters)
    use loaded = X509CertificateLoader.LoadCertificate(raw)
    { factsOf (loaded.CopyWithPrivateKey(key)) with Key = key }

let private disposed (facts: KeyFacts) =
    (try facts.Key.ExportParameters(false) |> ignore; false with :? ObjectDisposedException -> true) && facts.Certificate.Handle = 0n

// Decision 2: the settings name the certificate by a thumbprint of 40 uppercase hexadecimal digits.
[<Fact>]
let ``host key thumbprints are forty uppercase hexadecimal digits`` () =
    Assert.True(thumbprint (String.replicate 40 "A"))
    Assert.True(thumbprint "0123456789ABCDEF0123456789ABCDEF01234567")
    for value in [ null; ""; String.replicate 39 "A"; String.replicate 41 "A"; String.replicate 40 "a"; String.replicate 39 "A" + "G"
                   String.replicate 39 "A" + " "; " " + String.replicate 40 "A"; String.replicate 40 "A" + "\n" ] do
        Assert.Equal((value, false), (value, thumbprint value))

// Decision 2: a TPM key of the named certificate opens with its certificate, the key handle its facts came from and the hash
// the service pins; the TPM is not asked about a TPM key. The holder disposes the result. Review of #319: the runner is the
// configured account and must be the account of this process; the store's objects the result does not hold are disposed.
[<Fact>]
let ``host key opens a non-exportable TPM key of the named certificate`` () =
    let certificate, parameters = materialWith ECCurve.NamedCurves.nistP256 [ Usages [ ClientAuthentication ] ]
    use certificate = certificate
    let value = certificate.Thumbprint
    let store = FakeStore((fun () -> [ fresh certificate.RawData parameters () ]), Some false)
    match openWith store now runner runner value with
    | Some key ->
        // The objects the result holds are not disposed.
        Assert.False(disposed store.Found.Head)
        Assert.Same(store.Found.Head.Certificate, key.Certificate)
        Assert.Same(store.Found.Head.Key, key.Key)
        Assert.Equal(value, key.Certificate.Thumbprint)
        Assert.Equal((SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()) |> Convert.ToHexString).ToLowerInvariant(), key.PublicKeyHash)
        let data = Text.Encoding.UTF8.GetBytes "gh164"
        use publicKey = certificate.GetECDsaPublicKey()
        Assert.True(publicKey.VerifyData(data, key.Key.SignData(data, HashAlgorithmName.SHA256), HashAlgorithmName.SHA256))
        (key :> IDisposable).Dispose()
        Assert.True(disposed store.Found.Head)
    | None -> Assert.Fail("the TPM key was refused")
    Assert.Equal<string list>([ value ], store.Searched)
    Assert.Equal(0, store.TpmAsked)
    // A refusal disposes every certificate and key the store returned.
    let two = FakeStore((fun () -> [ fresh certificate.RawData parameters (); fresh certificate.RawData parameters () ]), Some false)
    Assert.Equal(None, openWith two now runner runner value)
    Assert.Equal((2, true), (two.Found.Length, two.Found |> List.forall disposed))
    let refusedKey = FakeStore((fun () -> [ { fresh certificate.RawData parameters () with ExportPolicy = 1 } ]), Some false)
    Assert.Equal(None, openWith refusedKey now runner runner value)
    Assert.True(disposed refusedKey.Found.Head)
    // A runner that is not configured, another account than this process, a store that is missing or a thumbprint that is
    // not a thumbprint is refused before the store is searched.
    for current, configured, thumb in [ runner, null, value; runner, "", value; "", "", value; null, null, value; "S-1-5-21-1000-2000-3000-1002", runner, value
                                        null, runner, value; runner, runner, value.ToLowerInvariant(); runner, runner, null ] do
        let unsearched = FakeStore((fun () -> [ fresh certificate.RawData parameters () ]), Some false)
        Assert.Equal((current, configured, thumb, false), (current, configured, thumb, (openWith unsearched now current configured thumb).IsSome))
        Assert.Empty(unsearched.Searched)
    Assert.Equal(None, openWith Unchecked.defaultof<IHostKeyStore> now runner runner value)

// Decision 2: the software key storage provider only when the TPM provider is missing or lacks P-256. A TPM that supports
// P-256, or one that cannot be told, refuses a software key.
[<Fact>]
let ``host key takes a software key only without a P-256 TPM`` () =
    use certificate = hostCertificate ()
    let software = { factsOf certificate with Provider = SoftwareProvider }
    let missing = storeWith (Some false)
    Assert.True(selected missing certificate.Thumbprint [ software ])
    Assert.Equal(1, missing.TpmAsked)
    for tpm in [ Some true; None ] do
        Assert.Equal((tpm, false), (tpm, selected (storeWith tpm) certificate.Thumbprint [ software ]))
    for provider in [ ""; "Microsoft Smart Card Key Storage Provider"; "Microsoft Platform Crypto Provider "; "microsoft platform crypto provider" ] do
        Assert.Equal((provider, false), (provider, fits { factsOf certificate with Provider = provider }))

// Review of #319: only a provider that is not installed or a TPM that is not found is a missing TPM, and only an algorithm
// the TPM rejects is no P-256. Every other status cannot be told.
[<Fact>]
let ``host key reads TPM support from the provider statuses`` () =
    let cases =
        [ 0, 0, Some true
          0, 0x80090029, Some false; 0, 0x80090008, Some false; 0, 0x8028400F, Some false; 0, 0x80090035, Some false
          0x80090013, 0, Some false; 0x8009001E, 0, Some false; 0x80090035, 0, Some false; 0x8028400F, 0, Some false
          // Delta review of #319: STATUS_NOT_FOUND, which Windows 11 build 26300 returns for a provider that is not registered.
          // It is a missing provider only when opening; after the provider opened it cannot be told.
          0xC0000225, 0, Some false; 0, 0xC0000225, None
          // E_ACCESSDENIED, NTE_NO_MEMORY, NTE_FAIL, TBS_E_SERVICE_NOT_RUNNING, NTE_DEVICE_NOT_READY, an unknown status.
          0x80070005, 0, None; 0x8009000E, 0, None; 0x80090020, 0, None; 0x80284008, 0, None; 0x80090030, 0, None; 1, 0, None
          0, 0x80070005, None; 0, 0x80090020, None; 0, 0x80284008, None; 0, 1, None ]
    for opened, algorithm, expected in cases do
        Assert.Equal((opened, algorithm, expected), (opened, algorithm, tpmSupport opened algorithm))

// Decision 2: exactly one certificate of that thumbprint, valid now, carrying a private key, an ECDSA P-256 public key, the
// client authentication usage the service's peer policy requires and, when it has a key usage extension, digital
// signatures; a non-exportable ECDSA P-256 key handle whose public key is the certificate's.
[<Fact>]
let ``host key refuses certificates and keys that do not fit`` () =
    use certificate = hostCertificate ()
    use other = hostCertificate ()
    let refused (label: string) (value: string) (found: KeyFacts list) = Assert.Equal((label, false), (label, selected (storeWith (Some false)) value found))
    let value = certificate.Thumbprint
    refused "none" value []
    refused "two" value [ factsOf certificate; factsOf certificate ]
    refused "another thumbprint" value [ factsOf other ]
    refused "null facts" value [ Unchecked.defaultof<KeyFacts> ]
    refused "null certificate" value [ { factsOf certificate with Certificate = null } ]
    use publicOnly = X509CertificateLoader.LoadCertificate(certificate.RawData)
    // The store reports no private key even though a key handle is there.
    refused "no private key" value [ { factsOf publicOnly with Key = certificate.GetECDsaPrivateKey() } ]
    use p384 = certificateWith ECCurve.NamedCurves.nistP384 [ ClientAuthentication ]
    refused "P-384" p384.Thumbprint [ factsOf p384 ]
    // A 256-bit curve that is not P-256.
    use brainpool = certificateWith ECCurve.NamedCurves.brainpoolP256r1 [ ClientAuthentication ]
    refused "brainpoolP256r1" brainpool.Thumbprint [ factsOf brainpool ]
    use rsaKey = RSA.Create(2048)
    use rsa =
        let request = CertificateRequest("CN=gh164 test host", rsaKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
        let oids = OidCollection()
        oids.Add(Oid(ClientAuthentication)) |> ignore
        request.CertificateExtensions.Add(X509EnhancedKeyUsageExtension(oids, false))
        request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1.), DateTimeOffset.UtcNow.AddDays(1.))
    refused "RSA" rsa.Thumbprint [ { factsOf rsa with Key = certificate.GetECDsaPrivateKey() } ]
    use server = certificateWith ECCurve.NamedCurves.nistP256 [ "1.3.6.1.5.5.7.3.1" ]
    refused "server usage" server.Thumbprint [ factsOf server ]
    use noUsage = certificateWith ECCurve.NamedCurves.nistP256 []
    refused "no usage" noUsage.Thumbprint [ factsOf noUsage ]
    use both = certificateWith ECCurve.NamedCurves.nistP256 [ "1.3.6.1.5.5.7.3.1"; ClientAuthentication ]
    Assert.True(fits (factsOf both))
    // A key usage extension, when present, must allow digital signatures.
    let signing, _ = materialWith ECCurve.NamedCurves.nistP256 [ Usages [ ClientAuthentication ]; KeyUsage X509KeyUsageFlags.DigitalSignature ]
    use signing = signing
    Assert.True(fits (factsOf signing))
    let agreement, _ = materialWith ECCurve.NamedCurves.nistP256 [ Usages [ ClientAuthentication ]; KeyUsage X509KeyUsageFlags.NonRepudiation ]
    use agreement = agreement
    refused "non-repudiation only" agreement.Thumbprint [ factsOf agreement ]
    // Valid from one day before to one day after its creation.
    for at, expected in [ certificate.NotBefore.ToUniversalTime(), true; certificate.NotAfter.ToUniversalTime(), true
                          certificate.NotBefore.ToUniversalTime().AddSeconds(-1.), false; certificate.NotAfter.ToUniversalTime().AddSeconds(1.), false ] do
        Assert.Equal((at, expected), (at, (select (storeWith (Some false)) at runner value [ factsOf certificate ]).IsSome))
    refused "RSA key" value [ { factsOf certificate with AlgorithmGroup = "RSA" } ]
    refused "384-bit key" value [ { factsOf certificate with KeySize = 384 } ]
    // CNG export policy flags: allow export, allow plaintext export, allow archiving, allow plaintext archiving; -1 unread.
    for policy in [ 1; 2; 4; 8; 3; -1 ] do
        refused (sprintf "export %d" policy) value [ { factsOf certificate with ExportPolicy = policy } ]
    refused "no key handle" value [ { factsOf certificate with Key = null } ]
    refused "other key handle" value [ { factsOf certificate with Key = other.GetECDsaPrivateKey() } ]
    let gone = certificate.GetECDsaPrivateKey()
    gone.Dispose()
    refused "disposed key handle" value [ { factsOf certificate with Key = gone } ]

// Decision 2 and evidence `anchor-nonadmin-key-refusal`, with a fake ACL: Administrators or SYSTEM own the key, and only
// Administrators, SYSTEM and the runner may use it. Review of #319: the runner may only read and use it, an allow list of
// rights. Deny and inherit-only entries grant nothing on the key.
[<Fact>]
let ``host key refuses keys other accounts may use or re-grant`` () =
    use certificate = hostCertificate ()
    let good = factsOf certificate
    let check (label: string) (expected: bool) (facts: KeyFacts) = Assert.Equal((label, expected), (label, fits facts))
    check "system owner" true { good with Owner = system }
    check "deny users" true { good with Aces = good.Aces @ [ { ace users all with Kind = 1uy } ] }
    check "inherit-only users" true { good with Aces = good.Aces @ [ { ace users all with Flags = 0x08uy } ] }
    check "inherited administrators" true { good with Aces = [ { ace administrators all with Flags = 0x10uy }; ace runner read ] }
    // GENERIC_READ, GENERIC_EXECUTE, READ_CONTROL, SYNCHRONIZE, FILE_READ_DATA, FILE_READ_EA, FILE_EXECUTE, FILE_READ_ATTRIBUTES
    // and FILE_GENERIC_READ.
    for mask in [ read; 0x20000000u; readControl; 0x100000u; 0x1u; 0x8u; 0x20u; 0x80u; 0x120089u; read ||| 0x20000000u ||| readControl ||| 0x100000u ||| 0xA9u ] do
        check (sprintf "runner 0x%x" mask) true { good with Aces = [ ace administrators all; ace runner mask ] }
    check "no runner entry" true { good with Aces = [ ace system all; ace administrators all ] }
    check "runner owner" false { good with Owner = runner }
    check "users owner" false { good with Owner = users }
    check "no owner" false { good with Owner = "" }
    check "no DACL" false { good with DaclPresent = false; Aces = [] }
    check "null entries" false { good with Aces = Unchecked.defaultof<KeyAce list> }
    check "null entry" false { good with Aces = good.Aces @ [ Unchecked.defaultof<KeyAce> ] }
    for sid in [ users; "S-1-1-0"; "S-1-5-11"; "S-1-5-4"; "S-1-5-21-1000-2000-3000-1002" ] do
        check ("allow " + sid) false { good with Aces = good.Aces @ [ ace sid read ] }
    check "inherited users" false { good with Aces = good.Aces @ [ { ace users read with Flags = 0x10uy } ] }
    // Write and re-grant rights, undefined specific rights, ACCESS_SYSTEM_SECURITY and the other generic rights.
    for mask in [ all; writeDac; 0x80000u; 0x10000u; 0x40000000u; 0x02000000u; 0x2u; 0x4u; 0x10u; 0x40u; 0x100u
                  0x200u; 0x400u; 0x8000u; 0x01000000u; 0x00200000u; 0x04000000u ] do
        check (sprintf "runner 0x%x" mask) false { good with Aces = [ ace administrators all; ace runner (read ||| mask) ] }
    check "unknown entry" false { good with Aces = good.Aces @ [ { ace administrators all with Kind = 2uy } ] }
    check "object entry" false { good with Aces = good.Aces @ [ { ace administrators all with Kind = 5uy } ] }
    // No runner account refuses, even for a key only Administrators and SYSTEM may use.
    let administratorsOnly = { good with Aces = [ ace system all; ace administrators all ] }
    Assert.True(fits administratorsOnly)
    for account in [ null; "" ] do
        Assert.Equal((account, false), (account, (select (storeWith (Some false)) now account certificate.Thumbprint [ administratorsOnly ]).IsSome))
    // Delta review of #319: a runner that is SYSTEM is taken today, as SYSTEM's entries are administrator entries and the
    // runner allow list does not apply. Whether a dedicated runner account is required is left with the choice of where the
    // runner SID is bound.
    Assert.True((select (storeWith (Some false)) now system certificate.Thumbprint [ administratorsOnly ]).IsSome)

let private sidOf (value: string) = SecurityIdentifier(value)
let private commonAce (flags: AceFlags) (qualifier: AceQualifier) (mask: int) (sid: string) = CommonAce(flags, qualifier, mask, sidOf sid, false, null) :> GenericAce

// A self-relative security descriptor in binary form with `owner` and, when `dacl` is Some, a DACL of those entries.
let private descriptorBytes (owner: string option) (dacl: GenericAce list option) =
    let acl =
        dacl |> Option.map (fun entries ->
            let raw = RawAcl(GenericAcl.AclRevision, entries.Length)
            entries |> List.iteri (fun i entry -> raw.InsertAce(i, entry))
            raw)
    let control = ControlFlags.SelfRelative ||| (if acl.IsSome then ControlFlags.DiscretionaryAclPresent else ControlFlags.None)
    let descriptor = RawSecurityDescriptor(control, (owner |> Option.map sidOf |> Option.toObj), null, null, Option.toObj acl)
    let bytes = Array.zeroCreate<byte> descriptor.BinaryLength
    descriptor.GetBinaryForm(bytes, 0)
    bytes

// Review of #319: the owner and DACL of the key are read from its security descriptor bytes. Entry types and flags keep
// their values, entries that are not common entries become type 255, a NULL DACL is no DACL, and no owner is the empty
// owner; the access rule then judges what was read. SIDs are Windows only, as the store that reads the descriptor is.
[<Fact>]
let ``host key reads the owner and DACL from the security descriptor`` () =
    if OperatingSystem.IsWindows() then
        let allowed = AceQualifier.AccessAllowed
        let entries =
            [ commonAce AceFlags.None allowed (int all) system; commonAce AceFlags.None allowed (int all) administrators
              commonAce AceFlags.None allowed (int read) runner ]
        let owner, present, found = descriptorFacts (descriptorBytes (Some administrators) (Some entries))
        Assert.Equal((administrators, true), (owner, present))
        Assert.Equal<KeyAce list>(aces, found)
        use certificate = hostCertificate ()
        let judged (bytes: byte array) =
            let owner, present, found = descriptorFacts bytes
            fits { factsOf certificate with Owner = owner; DaclPresent = present; Aces = found }
        Assert.True(judged (descriptorBytes (Some administrators) (Some entries)))
        // A deny entry inherited from a parent and an inherit-only allow entry keep their type and flags.
        let flagged =
            [ commonAce AceFlags.Inherited AceQualifier.AccessDenied (int all) users; commonAce AceFlags.InheritOnly allowed (int read) users ]
        let _, _, found = descriptorFacts (descriptorBytes (Some system) (Some flagged))
        Assert.Equal<KeyAce list>([ { Sid = users; Kind = 1uy; Mask = all; Flags = 0x10uy }; { Sid = users; Kind = 0uy; Mask = read; Flags = 0x08uy } ], found)
        Assert.True(judged (descriptorBytes (Some system) (Some (entries @ flagged))))
        // A NULL DACL, which grants everyone everything, is no DACL: the DACL-present flag with no DACL, and a descriptor
        // without the flag. An empty DACL is a DACL without entries.
        let nullDacl =
            let descriptor = RawSecurityDescriptor(ControlFlags.SelfRelative ||| ControlFlags.DiscretionaryAclPresent, sidOf administrators, null, null, null)
            let bytes = Array.zeroCreate<byte> descriptor.BinaryLength
            descriptor.GetBinaryForm(bytes, 0)
            bytes
        // SE_DACL_PRESENT in the control word and a zero DACL offset.
        Assert.Equal((0x4us, 0), (BitConverter.ToUInt16(nullDacl, 2) &&& 0x4us, BitConverter.ToInt32(nullDacl, 16)))
        Assert.Equal((administrators, false, ([]: KeyAce list)), descriptorFacts nullDacl)
        Assert.False(judged nullDacl)
        Assert.Equal(("", false, ([]: KeyAce list)), descriptorFacts (descriptorBytes None None))
        Assert.False(judged (descriptorBytes (Some administrators) None))
        Assert.Equal((administrators, true, ([]: KeyAce list)), descriptorFacts (descriptorBytes (Some administrators) (Some [])))
        Assert.False(judged (descriptorBytes None (Some entries)))
        // A callback entry keeps its own type and an object entry becomes type 255; the access rule refuses both.
        let callback = CommonAce(AceFlags.None, allowed, int read, sidOf administrators, true, [| 0uy; 0uy; 0uy; 0uy |]) :> GenericAce
        let _, _, found = descriptorFacts (descriptorBytes (Some administrators) (Some [ callback ]))
        Assert.Equal<KeyAce list>([ { Sid = administrators; Kind = 9uy; Mask = read; Flags = 0uy } ], found)
        Assert.False(judged (descriptorBytes (Some administrators) (Some (entries @ [ callback ]))))
        let objectAce =
            ObjectAce(AceFlags.None, allowed, int read, sidOf administrators, ObjectAceFlags.ObjectAceTypePresent, Guid("bf967aba-0de6-11d0-a285-00aa003049e2"), Guid.Empty, false, null) :> GenericAce
        let _, _, found = descriptorFacts (descriptorBytes (Some administrators) (Some [ objectAce ]))
        Assert.Equal<KeyAce list>([ { Sid = ""; Kind = 255uy; Mask = 0u; Flags = 0uy } ], found)
        Assert.False(judged (descriptorBytes (Some administrators) (Some (entries @ [ objectAce ]))))
        // Another account's read entry is refused as read from the bytes too.
        Assert.False(judged (descriptorBytes (Some administrators) (Some (entries @ [ commonAce AceFlags.None allowed (int read) users ]))))

// Decision 2: the Windows store is searched read-only; a thumbprint no certificate has finds nothing and opens nothing.
// Elsewhere the store finds nothing. Review of #319: without a configured runner the machine key does not open.
[<Fact>]
let ``host key machine store finds no certificate for an unused thumbprint`` () =
    let unused = "00000000000000000000000000000000000000A1"
    Assert.Empty((WindowsHostKeyStore() :> IHostKeyStore).Find unused)
    Assert.Equal(None, openMachine runner unused)
    Assert.Equal(None, openMachine runner "not a thumbprint")
    Assert.Equal(None, openMachine null unused)
    Assert.Equal(None, openMachine "" unused)
    if not (OperatingSystem.IsWindows()) then
        Assert.Equal(None, (WindowsHostKeyStore() :> IHostKeyStore).TpmP256())

// Delta review of #319: the machine entry compares the configured runner with the user SID of this process, over a fake
// store holding a key only that account and administrators may use.
[<Fact>]
let ``host key machine entry compares the runner with this process account`` () =
    if OperatingSystem.IsWindows() then
        use identity = WindowsIdentity.GetCurrent()
        let current = identity.User.Value
        let certificate, parameters = materialWith ECCurve.NamedCurves.nistP256 [ Usages [ ClientAuthentication ] ]
        use certificate = certificate
        let found () = [ { fresh certificate.RawData parameters () with Aces = [ ace system all; ace administrators all; ace current read ] } ]
        match openAsCurrent (FakeStore(found, Some false)) current certificate.Thumbprint with
        | Some key -> (key :> IDisposable).Dispose()
        | None -> Assert.Fail("the key of this process account was refused")
        for configured in [ runner; system; ""; null ] do
            let store = FakeStore(found, Some false)
            Assert.Equal((configured, false), (configured, (openAsCurrent store configured certificate.Thumbprint).IsSome))
            Assert.Empty(store.Searched)
