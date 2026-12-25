module MeasurementHost.SignerTransport

open System.Net
open System.Net.Sockets
open System.Security.Cryptography
open System.Security.Cryptography.X509Certificates
open System.Threading
open System.Threading.Tasks
open MeasurementHost.AnchorAuthentication
open MeasurementHost.AnchorRecord
open MeasurementHost.ObserverSigner

let internal isPrivate (_address: IPAddress) = false
let internal serveOnce (_client: TcpClient) (_certificate: X509Certificate2) (_policy: PeerPolicy) (_signer: CheckpointBinding) (_token: CancellationToken) : Task<bool> = Task.FromResult false
let internal append (address: IPAddress) (port: int) (_host: string) (_certificate: X509Certificate2) (_policy: PeerPolicy) (_observerKey: ECDsa) (_observerKeyId: string) (_record: Record) (_signature: byte array) (token: CancellationToken) : Task<AppendReceipt option> = task {
    if not (IPAddress.IsLoopback(address)) then return None else
    use client = new TcpClient()
    do! client.ConnectAsync(address, port, token)
    return None
}
