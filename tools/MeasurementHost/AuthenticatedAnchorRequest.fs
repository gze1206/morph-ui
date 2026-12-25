module MeasurementHost.AuthenticatedAnchorRequest

open System
open System.Security.Cryptography
open System.Security.Cryptography.X509Certificates
open MeasurementHost.AnchorRecord

type Request = { HostId: string; InstallId: string; OperationId: string; KeyId: string; ServiceGeneration: int64; Expected: AnchorState; Next: AnchorState; RequestHash: string; Signature: byte array }
type Identity = { HostId: string; InstallId: string; KeyId: string; PublicKeyHash: string; ServiceGeneration: int64 }

let payloadBytes (request: Request) =
    canonical "cas-request-payload" [ "hostId", Text request.HostId; "installId", Text request.InstallId; "operationId", Text request.OperationId; "expected", Text (encodeAnchorState request.Expected |> Convert.ToBase64String); "next", Text (encodeAnchorState request.Next |> Convert.ToBase64String) ]
let digest (bytes: byte array) = SHA256.HashData(bytes) |> Convert.ToHexString |> fun text -> text.ToLowerInvariant()
let signingBytes (request: Request) =
    canonical "authenticated-cas-request" [ "requestHash", Text request.RequestHash; "keyId", Text request.KeyId; "serviceGeneration", Number request.ServiceGeneration ]
let verify (_identity: Identity) (_certificate: X509Certificate2) (_request: Request) = false
