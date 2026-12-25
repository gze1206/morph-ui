module MeasurementHost.HostTransport

open System
open System.Net
open System.Net.Sockets
open System.Security.Cryptography
open System.Security.Cryptography.X509Certificates
open System.Text.Json
open System.Threading
open System.Threading.Tasks
open MeasurementHost.AnchorAuthentication
open MeasurementHost.AnchorContract
open MeasurementHost.AnchorRecord
open MeasurementHost.AnchorService
open MeasurementHost.AuthenticatedAnchorRequest
open MeasurementHost.FormalLock

// This provisional read-only wire format does not complete or clear an operation.
type private Query = { Request: MeasurementHost.AuthenticatedAnchorRequest.Request; Nonce: string; EnvelopeSignature: byte array }
type private Reply = { OperationId: string; RequestHash: string; Nonce: string; Generation: int64; Result: string; KeyId: string; Signature: byte array }
let private isHash (value: string) = not (isNull value) && value.Length = 64 && (value |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
let private stateText state = encodeAnchorState state |> Convert.ToBase64String
let private querySignatureBytes (query: Query) =
    canonical "anchor-lookup-envelope" [ "requestHash", Text query.Request.RequestHash; "requestSignature", Text (Convert.ToBase64String query.Request.Signature); "nonce", Text query.Nonce ]
let private encodeQuery (query: Query) =
    let r = query.Request
    canonical "anchor-lookup-query" [ "hostId", Text r.HostId; "installId", Text r.InstallId; "operationId", Text r.OperationId; "keyId", Text r.KeyId; "generation", Number r.ServiceGeneration; "expected", Text (stateText r.Expected); "next", Text (stateText r.Next); "requestHash", Text r.RequestHash; "requestSignature", Text (Convert.ToBase64String r.Signature); "nonce", Text query.Nonce; "envelopeSignature", Text (Convert.ToBase64String query.EnvelopeSignature) ]
let private decodeQuery (bytes: byte array) =
    try
        if isNull bytes || bytes.Length > 131072 then None else
        use doc = JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
        let root = doc.RootElement
        let expected = root.GetProperty("expected").GetString() |> Convert.FromBase64String |> decodeAnchorState
        let next = root.GetProperty("next").GetString() |> Convert.FromBase64String |> decodeAnchorState
        match expected, next with
        | Some expected, Some next ->
            let r: MeasurementHost.AuthenticatedAnchorRequest.Request = { HostId = root.GetProperty("hostId").GetString(); InstallId = root.GetProperty("installId").GetString(); OperationId = root.GetProperty("operationId").GetString(); KeyId = root.GetProperty("keyId").GetString(); ServiceGeneration = root.GetProperty("generation").GetInt64(); Expected = expected; Next = next; RequestHash = root.GetProperty("requestHash").GetString(); Signature = root.GetProperty("requestSignature").GetString() |> Convert.FromBase64String }
            let query = { Request = r; Nonce = root.GetProperty("nonce").GetString(); EnvelopeSignature = root.GetProperty("envelopeSignature").GetString() |> Convert.FromBase64String }
            if isHash query.Nonce && r.Signature.Length = 64 && query.EnvelopeSignature.Length = 64 && encodeQuery query = bytes then Some query else None
        | _ -> None
    with _ -> None
let private replyBytes (reply: Reply) =
    canonical "anchor-lookup-reply" [ "operationId", Text reply.OperationId; "requestHash", Text reply.RequestHash; "nonce", Text reply.Nonce; "generation", Number reply.Generation; "result", Text reply.Result; "keyId", Text reply.KeyId ]
let private encodeReply (reply: Reply) =
    canonical "anchor-lookup-reply-envelope" [ "operationId", Text reply.OperationId; "requestHash", Text reply.RequestHash; "nonce", Text reply.Nonce; "generation", Number reply.Generation; "result", Text reply.Result; "keyId", Text reply.KeyId; "signature", Text (Convert.ToBase64String reply.Signature) ]
let private decodeReply (bytes: byte array) =
    try
        if isNull bytes || bytes.Length > 131072 then None else
        use doc = JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
        let r = doc.RootElement
        let reply = { OperationId = r.GetProperty("operationId").GetString(); RequestHash = r.GetProperty("requestHash").GetString(); Nonce = r.GetProperty("nonce").GetString(); Generation = r.GetProperty("generation").GetInt64(); Result = r.GetProperty("result").GetString(); KeyId = r.GetProperty("keyId").GetString(); Signature = r.GetProperty("signature").GetString() |> Convert.FromBase64String }
        if isHash reply.Nonce && isHash reply.RequestHash && reply.Signature.Length = 64 && encodeReply reply = bytes then Some reply else None
    with _ -> None
let private resultText = function
    | ReplayDecision Applied -> "applied"
    | ReplayDecision NotApplied -> "not-applied"
    | ReplayConflict -> "conflict"
    | ReplayUnavailable -> "unavailable"
let private resultValue = function
    | "applied" -> ReplayDecision Applied
    | "not-applied" -> ReplayDecision NotApplied
    | "conflict" -> ReplayConflict
    | _ -> ReplayUnavailable

let internal serveOnce (client: TcpClient) (certificate: X509Certificate2) (policy: PeerPolicy) (identity: Identity) (service: DecisionService) (responseKey: ECDsa) (responseKeyId: string) (token: CancellationToken) : Task<bool> = task {
    try
        if isNull client || isNull (box service) || isNull (box identity) || not (SignerTransport.privateSocket client) then return false else
        use timeout = CancellationTokenSource.CreateLinkedTokenSource(token)
        timeout.CancelAfter(TimeSpan.FromSeconds(10.))
        let! authenticated = authenticateServer (client.GetStream()) certificate policy timeout.Token
        match authenticated with
        | None -> return false
        | Some authenticated ->
            use stream = authenticated
            let! input = SignerTransport.receive stream timeout.Token
            match input |> Option.bind decodeQuery with
            | None -> return false
            | Some query ->
                if isNull stream.RemoteCertificate then return false else
                use peer = new X509Certificate2(stream.RemoteCertificate)
                use hostKey = peer.GetECDsaPublicKey()
                if not (verify identity peer query.Request) || not (verifySignature hostKey (querySignatureBytes query) query.EnvelopeSignature) ||
                   not (service.MatchesService(identity.ServiceGeneration, responseKeyId, responseKey)) then return false else
                let request: CasRequest = { OperationId = query.Request.OperationId; Expected = query.Request.Expected; Next = query.Request.Next }
                let result = service.Lookup(request) |> resultText
                let unsigned = { OperationId = request.OperationId; RequestHash = query.Request.RequestHash; Nonce = query.Nonce; Generation = identity.ServiceGeneration; Result = result; KeyId = responseKeyId; Signature = [||] }
                let reply = { unsigned with Signature = sign responseKey (replyBytes unsigned) }
                return! SignerTransport.send stream (encodeReply reply) timeout.Token
    with _ -> return false
}

type internal Client(address: IPAddress, port: int, host: string, certificate: X509Certificate2, policy: PeerPolicy, hostKey: ECDsa, keyId: string, generation: int64, responseKey: ECDsa, responseKeyId: string, ?envelopeKey: ECDsa) =
    let envelopeKey = defaultArg envelopeKey hostKey
    let lookup (request: CasRequest) = task {
        try
            if not (SignerTransport.isPrivate address) || port <= 0 || port > 65535 || String.IsNullOrWhiteSpace host || isNull hostKey || isNull responseKey || String.IsNullOrWhiteSpace keyId || String.IsNullOrWhiteSpace responseKeyId || generation <= 0L || isNull (box request) || isNull (box request.Expected) || isNull (box request.Next) then return ReplayUnavailable else
            let unsigned: MeasurementHost.AuthenticatedAnchorRequest.Request = { HostId = request.Expected.HostId; InstallId = request.Expected.InstallId; OperationId = request.OperationId; KeyId = keyId; ServiceGeneration = generation; Expected = request.Expected; Next = request.Next; RequestHash = ""; Signature = [||] }
            let hashed = { unsigned with RequestHash = digest (payloadBytes unsigned) }
            let signed = { hashed with Signature = sign hostKey (signingBytes hashed) }
            let nonce = RandomNumberGenerator.GetBytes(32) |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()
            let unsignedQuery = { Request = signed; Nonce = nonce; EnvelopeSignature = [||] }
            let query = { unsignedQuery with EnvelopeSignature = sign envelopeKey (querySignatureBytes unsignedQuery) }
            let bytes = encodeQuery query
            if (decodeQuery bytes).IsNone then return ReplayUnavailable else
            use timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10.))
            use socket = new TcpClient(address.AddressFamily)
            do! socket.ConnectAsync(address, port, timeout.Token)
            if not (SignerTransport.privateSocket socket) then return ReplayUnavailable else
            let! authenticated = authenticateClient (socket.GetStream()) host certificate policy timeout.Token
            match authenticated with
            | None -> return ReplayUnavailable
            | Some authenticated ->
                use stream = authenticated
                let! sent = SignerTransport.send stream bytes timeout.Token
                if not sent then return ReplayUnavailable else
                let! input = SignerTransport.receive stream timeout.Token
                match input |> Option.bind decodeReply with
                | Some reply when reply.OperationId = request.OperationId && reply.RequestHash = signed.RequestHash && reply.Nonce = nonce && reply.Generation = generation && reply.KeyId = responseKeyId && verifySignature responseKey (replyBytes reply) reply.Signature -> return resultValue reply.Result
                | _ -> return ReplayUnavailable
        with _ -> return ReplayUnavailable
    }
    interface IAnchorStore with
        member _.Read() = raise (NotSupportedException())
        member _.Prepare(_) = raise (NotSupportedException())
        member _.Decide(_) = raise (NotSupportedException())
        member _.Lookup(request) = lookup request |> fun task -> task.GetAwaiter().GetResult()
        member _.DeliverDecision(_) = raise (NotSupportedException())
        member _.SendReceipt(_) = raise (NotSupportedException())
        member _.Acknowledge(_, _, _) = raise (NotSupportedException())
        member _.Complete(_, _, _) = raise (NotSupportedException())
        member _.ConfirmFinalResponse(_) = raise (NotSupportedException())
