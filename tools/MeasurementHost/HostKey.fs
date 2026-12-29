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

/// Whether `value` is a certificate thumbprint as Windows shows it. Not yet implemented: refuses.
let thumbprint (_: string) = false

/// The host key of the certificate with thumbprint `value` in `store`. Not yet implemented: refuses.
let internal openWith (_: IHostKeyStore) (_: string) (_: string) : HostKey option = None

/// The computer certificate store of this Windows host. Not yet implemented: finds nothing.
type WindowsHostKeyStore() =
    interface IHostKeyStore with
        member _.Find(_) = []
        member _.TpmP256() = None
        member _.Open(_) = None

/// The host key named by `value` in this host's computer certificate store. Not yet implemented: refuses.
let openMachine (_: string) : HostKey option = None
