module MeasurementHost.SignerTransport

open System
open System.IO
open System.Net
open System.Net.Sockets
open System.Security.Cryptography
open System.Security.Cryptography.X509Certificates
open System.Text.Json
open System.Threading
open System.Threading.Tasks
open MeasurementHost.AnchorAuthentication
open MeasurementHost.AnchorRecord
open MeasurementHost.AnchorService
open MeasurementHost.ObserverSigner

// This provisional wire format is only used by the injected test endpoints.
let private limit = 131072
let internal isPrivate (address: IPAddress) =
    if isNull address then false else
    let ip = if address.IsIPv4MappedToIPv6 then address.MapToIPv4() else address
    if IPAddress.IsLoopback ip then true
    elif ip.AddressFamily = AddressFamily.InterNetwork then
        let b = ip.GetAddressBytes()
        b[0] = 10uy || (b[0] = 172uy && b[1] >= 16uy && b[1] <= 31uy) || (b[0] = 192uy && b[1] = 168uy)
    elif ip.AddressFamily = AddressFamily.InterNetworkV6 then (ip.GetAddressBytes()[0] &&& 0xfeuy) = 0xfcuy
    else false

let private encodeRequest (record: Record) (signature: byte array) =
    canonical "signer-append-request" [ "record", Text (encode record |> Convert.ToBase64String); "signature", Text (Convert.ToBase64String signature) ]
let private decodeRequest (bytes: byte array) =
    try
        if isNull bytes || bytes.Length > limit then None else
        use doc = JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
        let recordBytes = Convert.FromBase64String(doc.RootElement.GetProperty("record").GetString())
        let signature = Convert.FromBase64String(doc.RootElement.GetProperty("signature").GetString())
        match decode recordBytes with
        | Some record when signature.Length = 64 && encodeRequest record signature = bytes -> Some (record, signature)
        | _ -> None
    with _ -> None

let private encodeResponse (receipt: AppendReceipt) =
    canonical "signer-append-response" [ "operationId", Text receipt.OperationId; "recordHash", Text receipt.RecordHash; "generation", Number receipt.Generation; "sequence", Number receipt.Head.Sequence; "headHash", Text receipt.Head.Hash; "observerKeyId", Text receipt.ObserverKeyId; "signature", Text (Convert.ToBase64String receipt.Signature) ]
let private decodeResponse (bytes: byte array) =
    try
        if isNull bytes || bytes.Length > limit then None else
        use doc = JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
        let root = doc.RootElement
        let receipt: AppendReceipt = { OperationId = root.GetProperty("operationId").GetString(); RecordHash = root.GetProperty("recordHash").GetString(); Generation = root.GetProperty("generation").GetInt64(); Head = { Sequence = root.GetProperty("sequence").GetInt64(); Hash = root.GetProperty("headHash").GetString() }; ObserverKeyId = root.GetProperty("observerKeyId").GetString(); Signature = Convert.FromBase64String(root.GetProperty("signature").GetString()) }
        if receipt.Signature.Length = 64 && encodeResponse receipt = bytes then Some receipt else None
    with _ -> None

let internal receive (stream: Stream) (token: CancellationToken) : Task<byte array option> = task {
    let exact length = task {
        let bytes = Array.zeroCreate<byte> length
        let mutable position = 0
        let mutable ended = false
        while not ended && position < length do
            let! count = stream.ReadAsync(Memory<byte>(bytes, position, length - position), token)
            if count = 0 then ended <- true else position <- position + count
        return if ended then None else Some bytes
    }
    let! header = exact 4
    match header with
    | None -> return None
    | Some header ->
        let length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(ReadOnlySpan<byte>(header))
        if length <= 0 || length > limit then return None else return! exact length
}
let internal send (stream: Stream) (bytes: byte array) (token: CancellationToken) : Task<bool> = task {
    if isNull bytes || bytes.Length = 0 || bytes.Length > limit then return false else
    let header = Array.zeroCreate<byte> 4
    System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(Span<byte>(header), bytes.Length)
    do! stream.WriteAsync(ReadOnlyMemory<byte>(header), token)
    do! stream.WriteAsync(ReadOnlyMemory<byte>(bytes), token)
    do! stream.FlushAsync(token)
    return true
}
let internal privateSocket (client: TcpClient) =
    try
        let local = client.Client.LocalEndPoint :?> IPEndPoint
        let remote = client.Client.RemoteEndPoint :?> IPEndPoint
        isPrivate local.Address && isPrivate remote.Address
    with _ -> false

let internal serveOnce (client: TcpClient) (certificate: X509Certificate2) (policy: PeerPolicy) (signer: CheckpointBinding) (token: CancellationToken) : Task<bool> = task {
    try
        if isNull client || isNull (box signer) || not (privateSocket client) then return false else
        use timeout = CancellationTokenSource.CreateLinkedTokenSource(token)
        timeout.CancelAfter(TimeSpan.FromSeconds(10.))
        let! authenticated = authenticateServer (client.GetStream()) certificate policy timeout.Token
        match authenticated with
        | None -> return false
        | Some authenticated ->
            use stream = authenticated
            let! input = receive stream timeout.Token
            match input |> Option.bind decodeRequest with
            | Some (record, signature) ->
                match signer.AppendWithReceipt(record, signature) with
                | Some receipt -> return! send stream (encodeResponse receipt) timeout.Token
                | None -> return false
            | None -> return false
    with _ -> return false
}
let internal append (address: IPAddress) (port: int) (host: string) (certificate: X509Certificate2) (policy: PeerPolicy) (observerKey: ECDsa) (observerKeyId: string) (record: Record) (signature: byte array) (token: CancellationToken) : Task<AppendReceipt option> = task {
    try
        if not (isPrivate address) || port <= 0 || port > 65535 || String.IsNullOrWhiteSpace host || isNull observerKey || String.IsNullOrWhiteSpace observerKeyId || isNull (box record) || isNull signature || signature.Length <> 64 then return None else
        if [record.HostId; record.InstallId; record.OperationId; record.KeyId; record.Expected; record.Requested; record.Decision; record.PreviousHash] |> List.exists (fun value -> isNull value || value.Length > 65536) then return None else
        let signed = Array.copy signature
        let bytes = encodeRequest record signed
        if (decodeRequest bytes).IsNone then return None else
        use timeout = CancellationTokenSource.CreateLinkedTokenSource(token)
        timeout.CancelAfter(TimeSpan.FromSeconds(10.))
        use client = new TcpClient(address.AddressFamily)
        do! client.ConnectAsync(address, port, timeout.Token)
        if not (privateSocket client) then return None else
        let! authenticated = authenticateClient (client.GetStream()) host certificate policy timeout.Token
        match authenticated with
        | None -> return None
        | Some authenticated ->
            use stream = authenticated
            let! sent = send stream bytes timeout.Token
            if not sent then return None else
            let! response = receive stream timeout.Token
            match response |> Option.bind decodeResponse with
            | Some receipt when verifyAppendReceipt observerKey observerKeyId record signed receipt -> return Some receipt
            | _ -> return None
    with _ -> return None
}

// Remaining list item 4: receipt submission from the service to the observer signer. Refuses until implemented.
let internal serveReceiptOnce (client: TcpClient) (certificate: X509Certificate2) (policy: PeerPolicy) (completions: ICompletionLog) (token: CancellationToken) : Task<bool> =
    Task.FromResult false
let internal submitReceipt (address: IPAddress) (port: int) (host: string) (certificate: X509Certificate2) (policy: PeerPolicy) (observerKey: ECDsa) (observerKeyId: string) (receipt: byte array) (signature: byte array) (submission: byte array) (token: CancellationToken) : Task<ReceiptEntry option> =
    Task.FromResult None
