module MeasurementHost.HostKey

// Item 192, remaining list item 9, decision 2: the measurement host key. It is a non-exportable ECDSA P-256 private key of a
// certificate in the computer certificate store (`LocalMachine\My`), held by the TPM key storage provider (Microsoft
// Platform Crypto Provider), or by the software key storage provider only when the TPM provider is missing or does not
// support P-256. Only the runner account and Administrators or SYSTEM may use it, as platform proposal row 31 and contract
// row 221 require. The host settings file names the certificate by its thumbprint only; no private key is in any file.
// This module checks what the store reports and opens the key. It creates no key and changes no ACL.
open System
open System.Runtime.InteropServices
open System.Security.AccessControl
open System.Security.Cryptography
open System.Security.Cryptography.X509Certificates
open System.Text.RegularExpressions

[<Literal>]
let TpmProvider = "Microsoft Platform Crypto Provider"

[<Literal>]
let SoftwareProvider = "Microsoft Software Key Storage Provider"

[<Literal>]
let ClientAuthentication = "1.3.6.1.5.5.7.3.2"

/// An access control entry of the private key: the SID, the entry type (0 allow, 1 deny, anything else unknown), the access
/// mask and the entry flags.
type KeyAce = { Sid: string; Kind: byte; Mask: uint32; Flags: byte }

/// What the store reports of one certificate and its private key, read without signing: the certificate, the key storage
/// provider, the key algorithm group and size, the CNG export policy flags, and the owner and DACL of the key.
type KeyFacts =
    { Certificate: X509Certificate2; Provider: string; AlgorithmGroup: string; KeySize: int; ExportPolicy: int
      Owner: string; DaclPresent: bool; Aces: KeyAce list }

/// The computer certificate store as the host key needs it.
type IHostKeyStore =
    /// Every certificate in `LocalMachine\My` with the thumbprint and the facts of its private key. A certificate whose
    /// key facts cannot be read is still reported, with an empty provider, so it still counts.
    abstract Find: string -> KeyFacts list
    /// Whether the TPM key storage provider is present and supports ECDSA P-256; None when that cannot be told.
    abstract TpmP256: unit -> bool option
    /// The private key of the certificate, opened for signing.
    abstract Open: X509Certificate2 -> ECDsa option

/// The opened host key: the certificate for mutual TLS, the private key for request and receipt signatures, and the
/// SHA-256 of the certificate's SubjectPublicKeyInfo in lowercase hex, which the service's peer policy pins.
type HostKey = { Certificate: X509Certificate2; Key: ECDsa; PublicKeyHash: string }

let private thumbprintPattern = Regex(@"\A[0-9A-F]{40}\z", RegexOptions.CultureInvariant)

/// Whether `value` is a certificate thumbprint as Windows shows it: 40 uppercase hexadecimal digits.
let thumbprint (value: string) = not (isNull value) && thumbprintPattern.IsMatch value

let private administrators = set [ "S-1-5-32-544"; "S-1-5-18" ]

// Rights that change, replace, remove or re-grant the key: write data, append data, write extended attributes, delete
// child, write attributes, delete, WRITE_DAC, WRITE_OWNER, MAXIMUM_ALLOWED, GENERIC_ALL and GENERIC_WRITE.
let private writeRights = 0x2u ||| 0x4u ||| 0x10u ||| 0x40u ||| 0x100u ||| 0x10000u ||| 0x40000u ||| 0x80000u ||| 0x02000000u ||| 0x10000000u ||| 0x40000000u

let private p256 = "1.2.840.10045.3.1.7"

let private publicKeyHash (certificate: X509Certificate2) =
    (SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()) |> Convert.ToHexString).ToLowerInvariant()

let private p256Key (certificate: X509Certificate2) =
    use key = certificate.GetECDsaPublicKey()
    not (isNull key) && key.KeySize = 256 && key.ExportParameters(false).Curve.Oid.Value = p256

// The certificate is the one named, carries a private key, an ECDSA P-256 public key and the client authentication usage.
let private certificateFits (value: string) (certificate: X509Certificate2) =
    not (isNull certificate) && certificate.Thumbprint = value && certificate.HasPrivateKey && p256Key certificate &&
    (certificate.Extensions |> Seq.cast<X509Extension> |> Seq.exists (fun extension ->
        match extension with
        | :? X509EnhancedKeyUsageExtension as usage -> usage.EnhancedKeyUsages |> Seq.cast<Oid> |> Seq.exists (fun oid -> oid.Value = ClientAuthentication)
        | _ -> false))

// Decision 2 and evidence `anchor-nonadmin-key-refusal`: Administrators or SYSTEM own the key, so no other account can
// re-grant it, and it has a DACL of plain allow and deny entries. Every allow entry that applies to the key names
// Administrators, SYSTEM or the runner, and the runner's grants no right that changes or re-grants the key. Deny and
// inherit-only entries grant nothing on the key.
let private accessFits (runner: string) (facts: KeyFacts) =
    not (String.IsNullOrEmpty runner) &&
    administrators.Contains facts.Owner && facts.DaclPresent && not (isNull (box facts.Aces)) &&
    facts.Aces |> List.forall (fun a ->
        not (isNull (box a)) && (a.Kind = 0uy || a.Kind = 1uy) &&
        (a.Kind = 1uy || (a.Flags &&& 0x08uy) <> 0uy || administrators.Contains a.Sid || (a.Sid = runner && (a.Mask &&& writeRights) = 0u)))

// The provider rule of decision 2: the TPM provider, or the software provider when the TPM provider is missing or lacks
// P-256. The TPM is asked only for a software key, and a TPM that cannot be told refuses.
let private providerFits (store: IHostKeyStore) (facts: KeyFacts) =
    facts.Provider = TpmProvider || (facts.Provider = SoftwareProvider && store.TpmP256() = Some false)

/// The host key of the certificate with thumbprint `value` in `store`, for the runner account SID `runner`: exactly one
/// such certificate, fitting as above, with a non-exportable ECDSA P-256 key of an allowed provider, the access rule
/// above, and an opened private key whose public key is the certificate's. None refuses.
let internal openWith (store: IHostKeyStore) (runner: string) (value: string) : HostKey option =
    try
        if isNull (box store) || not (thumbprint value) then None else
        match store.Find value with
        | [ facts ] when not (isNull (box facts)) && certificateFits value facts.Certificate && facts.AlgorithmGroup = "ECDSA" &&
                         facts.KeySize = 256 && facts.ExportPolicy = 0 && accessFits runner facts && providerFits store facts ->
            match store.Open facts.Certificate with
            | Some key when key.ExportSubjectPublicKeyInfo() = facts.Certificate.PublicKey.ExportSubjectPublicKeyInfo() ->
                Some { Certificate = facts.Certificate; Key = key; PublicKeyHash = publicKeyHash facts.Certificate }
            | Some key -> key.Dispose(); None
            | None -> None
        | _ -> None
    with _ -> None

[<DllImport("ncrypt.dll", CharSet = CharSet.Unicode)>]
extern int private NCryptOpenStorageProvider(nativeint& provider, string name, int flags)

[<DllImport("ncrypt.dll", CharSet = CharSet.Unicode)>]
extern int private NCryptIsAlgSupported(nativeint provider, string algorithm, int flags)

[<DllImport("ncrypt.dll")>]
extern int private NCryptFreeObject(nativeint handle)

// NCRYPT_SECURITY_DESCR_PROPERTY with OWNER_SECURITY_INFORMATION and DACL_SECURITY_INFORMATION as the property flags.
let private securityProperty = "Security Descr"
let private ownerAndDacl : CngPropertyOptions = enum 0x5

let private factsOf (certificate: X509Certificate2) : KeyFacts =
    let unread = { Certificate = certificate; Provider = ""; AlgorithmGroup = ""; KeySize = 0; ExportPolicy = -1; Owner = ""; DaclPresent = false; Aces = [] }
    try
        use key = certificate.GetECDsaPrivateKey()
        match key with
        | :? ECDsaCng as cng ->
            let descriptor = RawSecurityDescriptor(cng.Key.GetProperty(securityProperty, ownerAndDacl).GetValue(), 0)
            let aces =
                if isNull descriptor.DiscretionaryAcl then [] else
                [ for ace in descriptor.DiscretionaryAcl do
                    match ace with
                    | :? CommonAce as common -> yield { Sid = common.SecurityIdentifier.Value; Kind = byte common.AceType; Mask = uint32 common.AccessMask; Flags = byte common.AceFlags }
                    | _ -> yield { Sid = ""; Kind = 255uy; Mask = 0u; Flags = 0uy } ]
            { Certificate = certificate; Provider = cng.Key.Provider.Provider; AlgorithmGroup = cng.Key.AlgorithmGroup.AlgorithmGroup
              KeySize = cng.Key.KeySize; ExportPolicy = int cng.Key.ExportPolicy
              Owner = (if isNull descriptor.Owner then "" else descriptor.Owner.Value)
              DaclPresent = not (isNull descriptor.DiscretionaryAcl); Aces = aces }
        | _ -> unread
    with _ -> unread

/// The computer certificate store of this Windows host, opened read-only. Elsewhere it finds nothing.
type WindowsHostKeyStore() =
    interface IHostKeyStore with
        member _.Find(value) =
            if not (OperatingSystem.IsWindows()) then [] else
            use store = new X509Store(StoreName.My, StoreLocation.LocalMachine)
            store.Open(OpenFlags.ReadOnly ||| OpenFlags.OpenExistingOnly)
            [ for certificate in store.Certificates.Find(X509FindType.FindByThumbprint, value, false) -> factsOf certificate ]
        member _.TpmP256() =
            if not (OperatingSystem.IsWindows()) then None else
            try
                let mutable provider = 0n
                // A provider that does not open is a missing TPM; NTE_NOT_SUPPORTED is a TPM without P-256.
                if NCryptOpenStorageProvider(&provider, TpmProvider, 0) <> 0 then Some false else
                try
                    match NCryptIsAlgSupported(provider, "ECDSA_P256", 0) with
                    | 0 -> Some true
                    | 0x80090029 -> Some false
                    | _ -> None
                finally NCryptFreeObject provider |> ignore
            with _ -> None
        member _.Open(certificate) =
            try Option.ofObj (certificate.GetECDsaPrivateKey()) with _ -> None

/// The host key named by `value` in this host's computer certificate store, for the account this process runs as.
let openMachine (value: string) : HostKey option =
    try
        if not (OperatingSystem.IsWindows()) || not (thumbprint value) then None else
        use identity = System.Security.Principal.WindowsIdentity.GetCurrent()
        openWith (WindowsHostKeyStore()) identity.User.Value value
    with _ -> None
