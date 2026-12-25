module MeasurementHost.AnchorAuthentication

open System.Security.Cryptography.X509Certificates
open System.Net.Security

type PeerPolicy = { Root: X509Certificate2; KeyHash: string; Eku: string; RevocationClear: X509Certificate2 -> bool }
let refusingPolicy = { Root = null; KeyHash = ""; Eku = ""; RevocationClear = fun _ -> false }

let validatePeer (_policy: PeerPolicy) (_certificate: X509Certificate2) (_errors: SslPolicyErrors) = false
