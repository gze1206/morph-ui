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

// Remaining list item 4: the service submits an executor receipt with its service signature to the observer signer over
// the same authenticated private socket and frame as decisions. The signer appends the receipt and signs its storage proof;
// the service checks that the returned entry carries the submitted bytes and a proof the observer key signed for them.
// Provisional wire format, used only by injected test endpoints; the service still confirms the entry by reading it back.
let private base64 (bytes: byte array) = Convert.ToBase64String bytes
let private encodeReceiptRequest (receipt: byte array) (signature: byte array) (submission: byte array) =
    canonical "signer-receipt-request" [ "receipt", Text (base64 receipt); "receiptSignature", Text (base64 signature); "serviceSignature", Text (base64 submission) ]
let private decodeReceiptRequest (bytes: byte array) =
    try
        if isNull bytes || bytes.Length > limit then None else
        use doc = JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
        let field (name: string) = Convert.FromBase64String(doc.RootElement.GetProperty(name).GetString())
        let receipt, signature, submission = field "receipt", field "receiptSignature", field "serviceSignature"
        if (decodeCasReceipt receipt).IsSome && signature.Length = 64 && submission.Length = 64 && encodeReceiptRequest receipt signature submission = bytes then
            Some (receipt, signature, submission)
        else None
    with _ -> None
let private encodeReceiptResponse (entry: ReceiptEntry) =
    canonical "signer-receipt-response" [ "previousSequence", Number entry.Previous.Sequence; "previousHash", Text entry.Previous.Hash
                                          "sequence", Number entry.Head.Sequence; "headHash", Text entry.Head.Hash
                                          "receipt", Text (base64 entry.Receipt); "receiptSignature", Text (base64 entry.ReceiptSignature)
                                          "proof", Text (base64 (encodeStorageProof entry.Proof)); "proofSignature", Text (base64 entry.ProofSignature)
                                          "serviceSignature", Text (base64 entry.ServiceSignature) ]
let private decodeReceiptResponse (bytes: byte array) =
    try
        if isNull bytes || bytes.Length > limit then None else
        use doc = JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
        let root = doc.RootElement
        let field (name: string) = Convert.FromBase64String(root.GetProperty(name).GetString())
        match decodeStorageProof (field "proof") with
        | Some proof ->
            let entry: ReceiptEntry =
                { Previous = { Sequence = root.GetProperty("previousSequence").GetInt64(); Hash = root.GetProperty("previousHash").GetString() }
                  Head = { Sequence = root.GetProperty("sequence").GetInt64(); Hash = root.GetProperty("headHash").GetString() }
                  Receipt = field "receipt"; ReceiptSignature = field "receiptSignature"; Proof = proof; ProofSignature = field "proofSignature"
                  ServiceSignature = field "serviceSignature" }
            if encodeReceiptResponse entry = bytes then Some entry else None
        | None -> None
    with _ -> None

let private isHash (value: string) = not (isNull value) && value.Length = 64 && value |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))
let private validHead (head: LogHead) = not (isNull (box head)) && head.Sequence >= 0L && isHash head.Hash

/// The returned entry carries exactly the submitted receipt, executor signature and service signature and follows the head
/// the service holds (`previous`) by one. Its storage proof names this receipt's host, operation, decision sequence and
/// service generation, the new head's sequence, the previous head's hash, the last proof hash the service holds and the
/// observer key, and that key signed it. These are the values `AnchorService` checks when it completes the operation. The
/// new head's hash is not in the signed proof, so only mutual TLS authenticates it; the service must still read the entry
/// back before it relies on that hash, and that read path is not part of this transport.
let internal receiptEntryMatches (observerKey: ECDsa) (observerKeyId: string) (previous: LogHead) (previousProofHash: string) (receipt: byte array) (signature: byte array) (submission: byte array) (entry: ReceiptEntry) =
    match decodeCasReceipt receipt with
    | None -> false
    | Some cas ->
        not (isNull (box entry)) && not (isNull (box entry.Proof)) && entry.Previous = previous && validHead entry.Head &&
        entry.Receipt = receipt && entry.ReceiptSignature = signature && entry.ServiceSignature = submission &&
        entry.Previous.Sequence < Int64.MaxValue && entry.Head.Sequence = entry.Previous.Sequence + 1L &&
        entry.Proof.Sequence = entry.Head.Sequence && entry.Proof.PreviousHash = entry.Previous.Hash &&
        entry.Proof.HostId = cas.HostId && entry.Proof.OperationId = cas.OperationId && entry.Proof.DecisionSequence = cas.DecisionSequence &&
        entry.Proof.ServiceGeneration = cas.ServiceGeneration && entry.Proof.PreviousProofHash = previousProofHash &&
        entry.Proof.ReceiptHash = receiptEnvelopeHash receipt signature && entry.Proof.KeyId = observerKeyId &&
        verifyStorageProofForKey observerKeyId observerKey (encodeStorageProof entry.Proof) entry.ProofSignature

/// Serves one receipt submission: mutual TLS on a private socket, one canonical request, the signer's append, one response.
let internal serveReceiptOnce (client: TcpClient) (certificate: X509Certificate2) (policy: PeerPolicy) (completions: ICompletionLog) (token: CancellationToken) : Task<bool> = task {
    try
        if isNull client || isNull (box completions) || not (privateSocket client) then return false else
        use timeout = CancellationTokenSource.CreateLinkedTokenSource(token)
        timeout.CancelAfter(TimeSpan.FromSeconds(10.))
        let! authenticated = authenticateServer (client.GetStream()) certificate policy timeout.Token
        match authenticated with
        | None -> return false
        | Some authenticated ->
            use stream = authenticated
            let! input = receive stream timeout.Token
            match input |> Option.bind decodeReceiptRequest with
            | Some (receipt, signature, submission) ->
                match completions.AppendReceipt(receipt, signature, submission) with
                | Some entry -> return! send stream (encodeReceiptResponse entry) timeout.Token
                | None -> return false
            | None -> return false
    with _ -> return false
}

/// Submits one executor receipt and its service signature to the observer signer at a private address and returns the
/// entry when it matches the submission and carries a storage proof signed by the observer key; None otherwise.
let internal submitReceipt (address: IPAddress) (port: int) (host: string) (certificate: X509Certificate2) (policy: PeerPolicy) (observerKey: ECDsa) (observerKeyId: string) (previous: LogHead) (previousProofHash: string) (receipt: byte array) (signature: byte array) (submission: byte array) (token: CancellationToken) : Task<ReceiptEntry option> = task {
    try
        if not (isPrivate address) || port <= 0 || port > 65535 || String.IsNullOrWhiteSpace host || isNull observerKey || String.IsNullOrWhiteSpace observerKeyId ||
           not (validHead previous) || not (isHash previousProofHash) || isNull receipt || isNull signature || isNull submission then return None else
        let receipt, signature, submission = Array.copy receipt, Array.copy signature, Array.copy submission
        let bytes = encodeReceiptRequest receipt signature submission
        if (decodeReceiptRequest bytes).IsNone then return None else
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
            match response |> Option.bind decodeReceiptResponse with
            | Some entry when receiptEntryMatches observerKey observerKeyId previous previousProofHash receipt signature submission entry -> return Some entry
            | _ -> return None
    with _ -> return None
}
