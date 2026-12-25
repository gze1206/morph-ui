module MeasurementHost.AuthenticatedAnchorRequest

open System
open System.Security.Cryptography
open System.Security.Cryptography.X509Certificates
open MeasurementHost.AnchorRecord

type Request = { HostId: string; InstallId: string; OperationId: string; KeyId: string; ServiceGeneration: int64; Expected: AnchorState; Next: AnchorState; RequestHash: string; Signature: byte array }
type Identity = { HostId: string; InstallId: string; KeyId: string; PublicKeyHash: string; CertificateHash: string; ServiceGeneration: int64 }

let payloadBytes (request: Request) =
    canonical "cas-request-payload" [ "hostId", Text request.HostId; "installId", Text request.InstallId; "operationId", Text request.OperationId; "expected", Text (encodeAnchorState request.Expected |> Convert.ToBase64String); "next", Text (encodeAnchorState request.Next |> Convert.ToBase64String) ]
let digest (bytes: byte array) = SHA256.HashData(bytes) |> Convert.ToHexString |> fun text -> text.ToLowerInvariant()
let signingBytes (request: Request) =
    canonical "authenticated-cas-request" [ "requestHash", Text request.RequestHash; "keyId", Text request.KeyId; "serviceGeneration", Number request.ServiceGeneration ]
let verify (identity: Identity) (certificate: X509Certificate2) (request: Request) =
    try
        if isNull (box identity) || isNull certificate || isNull (box request) || isNull (box request.Expected) || isNull (box request.Next) ||
           [identity.HostId; identity.InstallId; identity.KeyId; identity.PublicKeyHash; identity.CertificateHash; request.OperationId] |> List.exists String.IsNullOrWhiteSpace then false
        elif request.HostId <> identity.HostId || request.InstallId <> identity.InstallId || request.KeyId <> identity.KeyId ||
             request.ServiceGeneration <= 0L || request.ServiceGeneration <> identity.ServiceGeneration ||
             request.Expected.HostId <> identity.HostId || request.Expected.InstallId <> identity.InstallId ||
             request.Next.HostId <> identity.HostId || request.Next.InstallId <> identity.InstallId then false
        elif decodeAnchorState (encodeAnchorState request.Expected) <> Some request.Expected || decodeAnchorState (encodeAnchorState request.Next) <> Some request.Next then false
        elif digest certificate.RawData <> identity.CertificateHash || digest (certificate.PublicKey.ExportSubjectPublicKeyInfo()) <> identity.PublicKeyHash || digest (payloadBytes request) <> request.RequestHash then false
        else
            use key = certificate.GetECDsaPublicKey()
            verifySignature key (signingBytes request) request.Signature
    with _ -> false
