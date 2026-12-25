module MeasurementHost.AuthenticatedAnchorRequestTests

open System
open System.Security.Cryptography
open System.Security.Cryptography.X509Certificates
open Xunit
open MeasurementHost.AnchorRecord
open MeasurementHost.AuthenticatedAnchorRequest

// GH-164 AC-9: the signed request binds the certificate, host, install, payload and service generation.
[<Fact>]
let ``signed request binds host install payload and generation`` () =
    use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let certRequest = CertificateRequest("CN=test host", key, HashAlgorithmName.SHA256)
    use cert = certRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1))
    let duplicateRequest = CertificateRequest("CN=other host same key", key, HashAlgorithmName.SHA256)
    use sameKeyOtherCert = duplicateRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1))
    use otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256)
    let otherRequest = CertificateRequest("CN=other host", otherKey, HashAlgorithmName.SHA256)
    use otherCert = otherRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1))
    let state: AnchorState = { HostId = "host"; InstallId = "install"; Generation = 1L; Sequence = 0L; Hash = String.replicate 64 "a"; KeyId = "key" }
    let initial: Request = { HostId = "host"; InstallId = "install"; OperationId = "operation"; KeyId = "key"; ServiceGeneration = 7L; Expected = state; Next = { state with Sequence = 1L; Hash = String.replicate 64 "b" }; RequestHash = ""; Signature = [||] }
    let hashed = { initial with RequestHash = digest (payloadBytes initial) }
    let signed = { hashed with Signature = sign key (signingBytes hashed) }
    let identity: Identity = { HostId = "host"; InstallId = "install"; KeyId = "key"; PublicKeyHash = digest (key.ExportSubjectPublicKeyInfo()); CertificateHash = digest cert.RawData; ServiceGeneration = 7L }
    Assert.True(verify identity cert signed)
    Assert.False(verify identity sameKeyOtherCert signed)
    Assert.False(verify identity otherCert signed)
    Assert.False(verify { identity with HostId = "other" } cert signed)
    Assert.False(verify { identity with InstallId = "other" } cert signed)
    Assert.False(verify { identity with ServiceGeneration = 8L } cert signed)
    Assert.False(verify { identity with PublicKeyHash = digest (otherKey.ExportSubjectPublicKeyInfo()) } cert signed)
    let forOtherHost = { signed with HostId = "other" }
    let forOtherHost = { forOtherHost with RequestHash = digest (payloadBytes forOtherHost) }
    let forOtherHost = { forOtherHost with Signature = sign key (signingBytes forOtherHost) }
    Assert.False(verify identity cert forOtherHost)
    let forOtherInstall = { signed with InstallId = "other" }
    let forOtherInstall = { forOtherInstall with RequestHash = digest (payloadBytes forOtherInstall) }
    let forOtherInstall = { forOtherInstall with Signature = sign key (signingBytes forOtherInstall) }
    Assert.False(verify identity cert forOtherInstall)
    let otherKeyId = { signed with KeyId = "other" }
    let otherKeyId = { otherKeyId with Signature = sign key (signingBytes otherKeyId) }
    Assert.False(verify identity cert otherKeyId)
    let wrongState = { signed with Next = { signed.Next with HostId = "other" } }
    let wrongState = { wrongState with RequestHash = digest (payloadBytes wrongState) }
    let wrongState = { wrongState with Signature = sign key (signingBytes wrongState) }
    Assert.False(verify identity cert wrongState)
    let invalidState = { signed with Next = { signed.Next with Hash = "invalid" } }
    let invalidState = { invalidState with RequestHash = digest (payloadBytes invalidState) }
    let invalidState = { invalidState with Signature = sign key (signingBytes invalidState) }
    Assert.False(verify identity cert invalidState)
    let otherGeneration = { signed with ServiceGeneration = 8L }
    let otherGeneration = { otherGeneration with Signature = sign key (signingBytes otherGeneration) }
    Assert.False(verify identity cert otherGeneration)
    Assert.False(verify identity cert { signed with OperationId = "other" })
    Assert.False(verify identity cert { signed with RequestHash = String.replicate 64 "0" })
    Assert.False(verify identity cert { signed with ServiceGeneration = 8L })
    let changed = { signed with Next = { signed.Next with Hash = String.replicate 64 "c" } }
    let rehashed = { changed with RequestHash = digest (payloadBytes changed) }
    Assert.False(verify identity cert rehashed)
