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

/// What the store reports of one certificate and its private key, read without signing: the certificate, the private key
/// handle the other facts were read from (null when it did not open), the key storage provider, the key algorithm group and
/// size, the CNG export policy flags, and the owner and DACL of the key. The caller owns the certificate and the key.
type KeyFacts =
    { Certificate: X509Certificate2; Key: ECDsa; Provider: string; AlgorithmGroup: string; KeySize: int; ExportPolicy: int
      Owner: string; DaclPresent: bool; Aces: KeyAce list }

/// The computer certificate store as the host key needs it.
type IHostKeyStore =
    /// Every certificate in `LocalMachine\My` with the thumbprint and the facts of its private key, as new objects the caller
    /// owns. A certificate whose key facts cannot be read is still reported, with an empty provider, so it still counts.
    abstract Find: string -> KeyFacts list
    /// Whether the TPM key storage provider is present and supports ECDSA P-256; None when that cannot be told.
    abstract TpmP256: unit -> bool option

/// The opened host key: the certificate for mutual TLS, the private key for request and receipt signatures (the handle its
/// facts were read from), and the SHA-256 of the certificate's SubjectPublicKeyInfo in lowercase hex, which the service's
/// peer policy pins. The holder disposes it, which disposes the certificate and the key.
type HostKey =
    { Certificate: X509Certificate2; Key: ECDsa; PublicKeyHash: string }
    interface IDisposable with
        member this.Dispose() =
            this.Key.Dispose()
            this.Certificate.Dispose()

let private thumbprintPattern = Regex(@"\A[0-9A-F]{40}\z", RegexOptions.CultureInvariant)

/// Whether `value` is a certificate thumbprint as Windows shows it: 40 uppercase hexadecimal digits. The thumbprint is SHA-1,
/// which is not collision resistant. It only selects the certificate: a second certificate with the same thumbprint is
/// refused by the count rule, only administrators write `LocalMachine\My`, and the service pins the SHA-256 of the public key.
let thumbprint (value: string) = not (isNull value) && thumbprintPattern.IsMatch value

let private administrators = set [ "S-1-5-32-544"; "S-1-5-18" ]

// Review of #319: the rights the runner's entry may grant, an allow list. GENERIC_READ, GENERIC_EXECUTE, READ_CONTROL,
// SYNCHRONIZE, FILE_READ_DATA, FILE_READ_EA, FILE_EXECUTE and FILE_READ_ATTRIBUTES; FILE_GENERIC_READ is made of them. Any
// other bit, including undefined specific rights and ACCESS_SYSTEM_SECURITY, refuses.
let private runnerRights = 0x80000000u ||| 0x20000000u ||| 0x20000u ||| 0x100000u ||| 0x1u ||| 0x8u ||| 0x20u ||| 0x80u

let private p256 = "1.2.840.10045.3.1.7"

let private publicKeyHash (certificate: X509Certificate2) =
    (SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()) |> Convert.ToHexString).ToLowerInvariant()

let private p256Key (certificate: X509Certificate2) =
    use key = certificate.GetECDsaPublicKey()
    not (isNull key) && key.ExportParameters(false).Curve.Oid.Value = p256

let private usageOf<'T when 'T :> X509Extension> (certificate: X509Certificate2) =
    certificate.Extensions |> Seq.cast<X509Extension> |> Seq.tryPick (fun extension -> match extension with :? 'T as usage -> Some usage | _ -> None)

// The certificate is the one named, valid at `now`, carries a private key, an ECDSA P-256 public key and the client
// authentication usage, and a key usage extension, when present, allows digital signatures. The service's peer check
// refuses the rest too; they are refused here so a bad certificate fails before any connection.
let private certificateFits (now: DateTime) (value: string) (certificate: X509Certificate2) =
    not (isNull certificate) && certificate.Thumbprint = value && certificate.HasPrivateKey &&
    certificate.NotBefore.ToUniversalTime() <= now && now <= certificate.NotAfter.ToUniversalTime() && p256Key certificate &&
    (match usageOf<X509EnhancedKeyUsageExtension> certificate with
     | Some usage -> usage.EnhancedKeyUsages |> Seq.cast<Oid> |> Seq.exists (fun oid -> oid.Value = ClientAuthentication)
     | None -> false) &&
    (match usageOf<X509KeyUsageExtension> certificate with
     | Some usage -> usage.KeyUsages.HasFlag X509KeyUsageFlags.DigitalSignature
     | None -> true)

// Decision 2 and evidence `anchor-nonadmin-key-refusal`: Administrators or SYSTEM own the key, so no other account can
// re-grant it, and it has a DACL of plain allow and deny entries. Every allow entry that applies to the key names
// Administrators, SYSTEM or the runner, and the runner's grants only the rights above. Deny and inherit-only entries grant
// nothing on the key.
let private accessFits (runner: string) (facts: KeyFacts) =
    not (String.IsNullOrEmpty runner) &&
    administrators.Contains facts.Owner && facts.DaclPresent && not (isNull (box facts.Aces)) &&
    facts.Aces |> List.forall (fun a ->
        not (isNull (box a)) && (a.Kind = 0uy || a.Kind = 1uy) &&
        (a.Kind = 1uy || (a.Flags &&& 0x08uy) <> 0uy || administrators.Contains a.Sid || (a.Sid = runner && (a.Mask &&& ~~~runnerRights) = 0u)))

// The provider rule of decision 2: the TPM provider, or the software provider when the TPM provider is missing or lacks
// P-256. The TPM is asked only for a software key, and a TPM that cannot be told refuses.
let private providerFits (store: IHostKeyStore) (facts: KeyFacts) =
    facts.Provider = TpmProvider || (facts.Provider = SoftwareProvider && store.TpmP256() = Some false)

/// The host key of the certificate with thumbprint `value` among `found`, for the runner account SID `runner` at `now`:
/// exactly one such certificate, fitting as above, with a non-exportable ECDSA P-256 key of an allowed provider, the access
/// rule above, and a key handle whose public key is the certificate's. The facts are not disposed here. None refuses.
let internal select (store: IHostKeyStore) (now: DateTime) (runner: string) (value: string) (found: KeyFacts list) : HostKey option =
    try
        match found with
        | [ facts ] when not (isNull (box facts)) && certificateFits now value facts.Certificate && facts.AlgorithmGroup = "ECDSA" &&
                         facts.KeySize = 256 && facts.ExportPolicy = 0 && accessFits runner facts && providerFits store facts &&
                         not (isNull facts.Key) && facts.Key.ExportSubjectPublicKeyInfo() = facts.Certificate.PublicKey.ExportSubjectPublicKeyInfo() ->
            Some { Certificate = facts.Certificate; Key = facts.Key; PublicKeyHash = publicKeyHash facts.Certificate }
        | _ -> None
    with _ -> None

let private release (facts: KeyFacts) =
    if not (isNull (box facts)) then
        if not (isNull facts.Key) then (try facts.Key.Dispose() with _ -> ())
        if not (isNull facts.Certificate) then (try facts.Certificate.Dispose() with _ -> ())

/// The host key named by `value` in `store` for the runner account SID `runner`, when this process runs as `current`. A
/// runner that is not configured, or another account than this process, refuses. Every certificate and key the store
/// returned and the result does not hold is disposed. None refuses.
let internal openWith (store: IHostKeyStore) (now: DateTime) (current: string) (runner: string) (value: string) : HostKey option =
    try
        if isNull (box store) || String.IsNullOrEmpty runner || current <> runner || not (thumbprint value) then None else
        let found = store.Find value
        let result = try select store now runner value found with _ -> None
        if not (isNull (box found)) then
            for facts in found do
                match result with
                | Some key when not (isNull (box facts)) && Object.ReferenceEquals(facts.Key, key.Key) && Object.ReferenceEquals(facts.Certificate, key.Certificate) -> ()
                | _ -> release facts
        result
    with _ -> None

/// Review of #319: what an `NCryptOpenStorageProvider` status for the TPM provider and, when it opened, the
/// `NCryptIsAlgSupported` status for ECDSA P-256 say about TPM P-256 support. A provider that is not installed or a TPM
/// device that is not found is a missing TPM; an algorithm the TPM does not support is no support; success is support. Any
/// other status (access denied, no memory, a provider or TPM service error) cannot be told and refuses a software key.
let internal tpmSupport (opened: int) (algorithm: int) : bool option =
    // NTE_BAD_PROVIDER, NTE_PROV_DLL_NOT_FOUND, NTE_DEVICE_NOT_FOUND and TBS_E_TPM_NOT_FOUND.
    let missing = set [ 0x80090013; 0x8009001E; 0x80090035; 0x8028400F ]
    // Delta review of #319: STATUS_NOT_FOUND. Windows 11 build 26300 returns it from NCryptOpenStorageProvider for a provider
    // name that is not registered, as the reviewer and this change observed; it means a missing provider only when opening.
    if opened <> 0 then (if missing.Contains opened || opened = 0xC0000225 then Some false else None)
    elif algorithm = 0 then Some true
    // NTE_NOT_SUPPORTED and NTE_BAD_ALGID.
    elif algorithm = 0x80090029 || algorithm = 0x80090008 then Some false
    elif missing.Contains algorithm then Some false
    else None

/// Review of #319: the owner, whether a DACL is present and its entries, of a security descriptor in binary form. An entry
/// that is not a common entry (an object entry, for one) is kept with type 255 so the access rule refuses it; a NULL DACL is
/// no DACL; no owner is the empty owner.
let internal descriptorFacts (bytes: byte array) : string * bool * KeyAce list =
    let descriptor = RawSecurityDescriptor(bytes, 0)
    let aces =
        if isNull descriptor.DiscretionaryAcl then [] else
        [ for ace in descriptor.DiscretionaryAcl do
            match ace with
            | :? CommonAce as common -> yield { Sid = common.SecurityIdentifier.Value; Kind = byte common.AceType; Mask = uint32 common.AccessMask; Flags = byte common.AceFlags }
            | _ -> yield { Sid = ""; Kind = 255uy; Mask = 0u; Flags = 0uy } ]
    (if isNull descriptor.Owner then "" else descriptor.Owner.Value), not (isNull descriptor.DiscretionaryAcl), aces

[<DllImport("ncrypt.dll", CharSet = CharSet.Unicode)>]
extern int private NCryptOpenStorageProvider(nativeint& provider, string name, int flags)

[<DllImport("ncrypt.dll", CharSet = CharSet.Unicode)>]
extern int private NCryptIsAlgSupported(nativeint provider, string algorithm, int flags)

[<DllImport("ncrypt.dll")>]
extern int private NCryptFreeObject(nativeint handle)

// NCRYPT_SECURITY_DESCR_PROPERTY with OWNER_SECURITY_INFORMATION and DACL_SECURITY_INFORMATION as the property flags.
let private securityProperty = "Security Descr"
let private ownerAndDacl : CngPropertyOptions = enum 0x5

// The facts of a certificate, read from one private key handle that the facts then hold, so the key used is the key checked.
let private factsOf (certificate: X509Certificate2) : KeyFacts =
    let unread key = { Certificate = certificate; Key = key; Provider = ""; AlgorithmGroup = ""; KeySize = 0; ExportPolicy = -1; Owner = ""; DaclPresent = false; Aces = [] }
    let key = try certificate.GetECDsaPrivateKey() with _ -> null
    try
        match key with
        | :? ECDsaCng as cng ->
            let owner, present, aces = descriptorFacts (cng.Key.GetProperty(securityProperty, ownerAndDacl).GetValue())
            { Certificate = certificate; Key = key; Provider = cng.Key.Provider.Provider; AlgorithmGroup = cng.Key.AlgorithmGroup.AlgorithmGroup
              KeySize = cng.Key.KeySize; ExportPolicy = int cng.Key.ExportPolicy; Owner = owner; DaclPresent = present; Aces = aces }
        | _ -> unread key
    with _ -> unread key

/// The computer certificate store of this Windows host, opened read-only. Elsewhere it finds nothing.
type WindowsHostKeyStore() =
    interface IHostKeyStore with
        member _.Find(value) =
            if not (OperatingSystem.IsWindows()) then [] else
            use store = new X509Store(StoreName.My, StoreLocation.LocalMachine)
            store.Open(OpenFlags.ReadOnly ||| OpenFlags.OpenExistingOnly)
            let all = store.Certificates
            let found = all.Find(X509FindType.FindByThumbprint, value, false)
            let kept = [ for certificate in found -> certificate ]
            // The store copy of every other certificate is released now; the found ones go to the caller.
            for certificate in all do
                if not (kept |> List.exists (fun k -> Object.ReferenceEquals(k, certificate))) then certificate.Dispose()
            kept |> List.map factsOf
        member _.TpmP256() =
            if not (OperatingSystem.IsWindows()) then None else
            try
                let mutable provider = 0n
                let opened = NCryptOpenStorageProvider(&provider, TpmProvider, 0)
                if opened <> 0 then tpmSupport opened 0 else
                try tpmSupport 0 (NCryptIsAlgSupported(provider, "ECDSA_P256", 0))
                finally NCryptFreeObject provider |> ignore
            with _ -> None

/// The host key named by `value` in `store` for the configured runner account SID `runner`, compared with the user SID of
/// the account this process runs as. Windows only; the holder disposes the result.
let internal openAsCurrent (store: IHostKeyStore) (runner: string) (value: string) : HostKey option =
    try
        if not (OperatingSystem.IsWindows()) || String.IsNullOrEmpty runner || not (thumbprint value) then None else
        use identity = System.Security.Principal.WindowsIdentity.GetCurrent()
        openWith store DateTime.UtcNow identity.User.Value runner value
    with _ -> None

/// The host key named by `value` in this host's computer certificate store for the configured runner account SID
/// `runner`, which must be the account this process runs as. The holder disposes the result.
let openMachine (runner: string) (value: string) : HostKey option = openAsCurrent (WindowsHostKeyStore()) runner value
