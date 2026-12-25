module MeasurementHost.HostTransport

open System
open System.Net
open System.Net.Sockets
open System.Security.Cryptography
open System.Security.Cryptography.X509Certificates
open System.Threading
open System.Threading.Tasks
open MeasurementHost.AnchorAuthentication
open MeasurementHost.AnchorService
open MeasurementHost.AuthenticatedAnchorRequest
open MeasurementHost.FormalLock

let internal serveOnce (_client: TcpClient) (_certificate: X509Certificate2) (_policy: PeerPolicy) (_identity: Identity) (_service: DecisionService) (_responseKey: ECDsa) (_responseKeyId: string) (_token: CancellationToken) : Task<bool> = Task.FromResult false

type internal Client(address: IPAddress, port: int, _host: string, _certificate: X509Certificate2, _policy: PeerPolicy, _hostKey: ECDsa, _keyId: string, _generation: int64, _responseKey: ECDsa, _responseKeyId: string) =
    interface IAnchorStore with
        member _.Read() = raise (NotSupportedException())
        member _.Prepare(_) = raise (NotSupportedException())
        member _.Decide(_) = raise (NotSupportedException())
        member _.Lookup(_) =
            try
                if not (IPAddress.IsLoopback(address)) then ReplayUnavailable else
                use socket = new TcpClient()
                socket.Connect(address, port)
                ReplayUnavailable
            with _ -> ReplayUnavailable
        member _.DeliverDecision(_) = raise (NotSupportedException())
        member _.SendReceipt(_) = raise (NotSupportedException())
        member _.Acknowledge(_, _, _) = raise (NotSupportedException())
        member _.Complete(_, _, _) = raise (NotSupportedException())
        member _.ConfirmFinalResponse(_) = raise (NotSupportedException())
