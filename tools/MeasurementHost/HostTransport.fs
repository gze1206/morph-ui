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
// Mode is "lookup" (unit 10 replay lookup) or "compare" (unit 14 CAS). The envelope signature and the reply bind it.
type private Query = { Request: MeasurementHost.AuthenticatedAnchorRequest.Request; Mode: string; Nonce: string; EnvelopeSignature: byte array }
type private Reply = { OperationId: string; RequestHash: string; Mode: string; Nonce: string; Generation: int64; Result: string; KeyId: string; Signature: byte array }
type private ReadQuery = { HostId: string; InstallId: string; KeyId: string; Generation: int64; Nonce: string; Signature: byte array }
type private ReadReply = { HostId: string; InstallId: string; Generation: int64; Nonce: string; KeyId: string; State: string; Signature: byte array }
let private isHash (value: string) = not (isNull value) && value.Length = 64 && (value |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
let private stateText state = encodeAnchorState state |> Convert.ToBase64String
let private readQueryFields (q: ReadQuery) = [ "hostId", Text q.HostId; "installId", Text q.InstallId; "keyId", Text q.KeyId; "generation", Number q.Generation; "nonce", Text q.Nonce ]
let private readQueryBytes q = canonical "anchor-read-request" (readQueryFields q)
let private encodeReadQuery q = canonical "anchor-read-query" (readQueryFields q @ [ "signature", Text (Convert.ToBase64String q.Signature) ])
let private decodeReadQuery (bytes: byte array) =
    try
        if isNull bytes || bytes.Length > 131072 then None else
        use doc = JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
        let r = doc.RootElement
        let q = { HostId = r.GetProperty("hostId").GetString(); InstallId = r.GetProperty("installId").GetString(); KeyId = r.GetProperty("keyId").GetString(); Generation = r.GetProperty("generation").GetInt64(); Nonce = r.GetProperty("nonce").GetString(); Signature = r.GetProperty("signature").GetString() |> Convert.FromBase64String }
        if isHash q.Nonce && q.Signature.Length = 64 && encodeReadQuery q = bytes then Some q else None
    with _ -> None
let private readReplyFields (r: ReadReply) = [ "hostId", Text r.HostId; "installId", Text r.InstallId; "generation", Number r.Generation; "nonce", Text r.Nonce; "keyId", Text r.KeyId; "state", Text r.State ]
let private readReplyBytes r = canonical "anchor-read-response" (readReplyFields r)
let private encodeReadReply r = canonical "anchor-read-reply" (readReplyFields r @ [ "signature", Text (Convert.ToBase64String r.Signature) ])
let private decodeReadReply (bytes: byte array) =
    try
        if isNull bytes || bytes.Length > 131072 then None else
        use doc = JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
        let r = doc.RootElement
        let reply = { HostId = r.GetProperty("hostId").GetString(); InstallId = r.GetProperty("installId").GetString(); Generation = r.GetProperty("generation").GetInt64(); Nonce = r.GetProperty("nonce").GetString(); KeyId = r.GetProperty("keyId").GetString(); State = r.GetProperty("state").GetString(); Signature = r.GetProperty("signature").GetString() |> Convert.FromBase64String }
        if isHash reply.Nonce && reply.Signature.Length = 64 && encodeReadReply reply = bytes then Some reply else None
    with _ -> None
let private querySignatureBytes (query: Query) =
    canonical "anchor-lookup-envelope" [ "requestHash", Text query.Request.RequestHash; "requestSignature", Text (Convert.ToBase64String query.Request.Signature); "mode", Text query.Mode; "nonce", Text query.Nonce ]
let private encodeQuery (query: Query) =
    let r = query.Request
    canonical "anchor-lookup-query" [ "mode", Text query.Mode; "hostId", Text r.HostId; "installId", Text r.InstallId; "operationId", Text r.OperationId; "keyId", Text r.KeyId; "generation", Number r.ServiceGeneration; "expected", Text (stateText r.Expected); "next", Text (stateText r.Next); "requestHash", Text r.RequestHash; "requestSignature", Text (Convert.ToBase64String r.Signature); "nonce", Text query.Nonce; "envelopeSignature", Text (Convert.ToBase64String query.EnvelopeSignature) ]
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
            let query = { Request = r; Mode = root.GetProperty("mode").GetString(); Nonce = root.GetProperty("nonce").GetString(); EnvelopeSignature = root.GetProperty("envelopeSignature").GetString() |> Convert.FromBase64String }
            if (query.Mode = "lookup" || query.Mode = "compare") && isHash query.Nonce && r.Signature.Length = 64 && query.EnvelopeSignature.Length = 64 && encodeQuery query = bytes then Some query else None
        | _ -> None
    with _ -> None
let private replyBytes (reply: Reply) =
    canonical "anchor-lookup-reply" [ "operationId", Text reply.OperationId; "requestHash", Text reply.RequestHash; "mode", Text reply.Mode; "nonce", Text reply.Nonce; "generation", Number reply.Generation; "result", Text reply.Result; "keyId", Text reply.KeyId ]
let private encodeReply (reply: Reply) =
    canonical "anchor-lookup-reply-envelope" [ "operationId", Text reply.OperationId; "requestHash", Text reply.RequestHash; "mode", Text reply.Mode; "nonce", Text reply.Nonce; "generation", Number reply.Generation; "result", Text reply.Result; "keyId", Text reply.KeyId; "signature", Text (Convert.ToBase64String reply.Signature) ]
let private decodeReply (bytes: byte array) =
    try
        if isNull bytes || bytes.Length > 131072 then None else
        use doc = JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
        let r = doc.RootElement
        let reply = { OperationId = r.GetProperty("operationId").GetString(); RequestHash = r.GetProperty("requestHash").GetString(); Mode = r.GetProperty("mode").GetString(); Nonce = r.GetProperty("nonce").GetString(); Generation = r.GetProperty("generation").GetInt64(); Result = r.GetProperty("result").GetString(); KeyId = r.GetProperty("keyId").GetString(); Signature = r.GetProperty("signature").GetString() |> Convert.FromBase64String }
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
            match input |> Option.bind decodeReadQuery, input |> Option.bind decodeQuery with
            | Some query, _ ->
                if isNull stream.RemoteCertificate then return false else
                use peer = new X509Certificate2(stream.RemoteCertificate)
                use hostKey = peer.GetECDsaPublicKey()
                if String.IsNullOrWhiteSpace identity.HostId || String.IsNullOrWhiteSpace identity.InstallId || String.IsNullOrWhiteSpace identity.KeyId ||
                   query.HostId <> identity.HostId || query.InstallId <> identity.InstallId || query.KeyId <> identity.KeyId ||
                   query.Generation <= 0L || query.Generation <> identity.ServiceGeneration ||
                   digest peer.RawData <> identity.CertificateHash || digest (peer.PublicKey.ExportSubjectPublicKeyInfo()) <> identity.PublicKeyHash ||
                   not (verifySignature hostKey (readQueryBytes query) query.Signature) ||
                   not (service.MatchesService(identity.ServiceGeneration, responseKeyId, responseKey)) then return false else
                match service.Read() with
                | Some state when state.HostId = identity.HostId && state.InstallId = identity.InstallId ->
                    let unsigned: ReadReply = { HostId = identity.HostId; InstallId = identity.InstallId; Generation = identity.ServiceGeneration; Nonce = query.Nonce; KeyId = responseKeyId; State = stateText state; Signature = [||] }
                    let reply = { unsigned with Signature = sign responseKey (readReplyBytes unsigned) }
                    return! SignerTransport.send stream (encodeReadReply reply) timeout.Token
                | _ -> return false
            | None, Some query ->
                if isNull stream.RemoteCertificate then return false else
                use peer = new X509Certificate2(stream.RemoteCertificate)
                use hostKey = peer.GetECDsaPublicKey()
                if not (verify identity peer query.Request) || not (verifySignature hostKey (querySignatureBytes query) query.EnvelopeSignature) ||
                   not (service.MatchesService(identity.ServiceGeneration, responseKeyId, responseKey)) then return false else
                let request: CasRequest = { OperationId = query.Request.OperationId; Expected = query.Request.Expected; Next = query.Request.Next }
                let result =
                    if query.Mode = "compare" then
                        match service.Compare(request) with
                        | Some Applied -> "applied"
                        | Some NotApplied -> "not-applied"
                        | None -> "unavailable"
                    else service.Lookup(request) |> resultText
                let unsigned = { OperationId = request.OperationId; RequestHash = query.Request.RequestHash; Mode = query.Mode; Nonce = query.Nonce; Generation = identity.ServiceGeneration; Result = result; KeyId = responseKeyId; Signature = [||] }
                let reply = { unsigned with Signature = sign responseKey (replyBytes unsigned) }
                return! SignerTransport.send stream (encodeReply reply) timeout.Token
            | _ -> return false
    with _ -> return false
}

type internal Client(address: IPAddress, port: int, host: string, certificate: X509Certificate2, policy: PeerPolicy, hostKey: ECDsa, keyId: string, generation: int64, responseKey: ECDsa, responseKeyId: string, hostId: string, installId: string, ?envelopeKey: ECDsa) =
    let envelopeKey = defaultArg envelopeKey hostKey
    let read () = task {
        try
            if not (SignerTransport.isPrivate address) || port <= 0 || port > 65535 || String.IsNullOrWhiteSpace host || isNull hostKey || isNull responseKey || String.IsNullOrWhiteSpace keyId || String.IsNullOrWhiteSpace responseKeyId || String.IsNullOrWhiteSpace hostId || String.IsNullOrWhiteSpace installId || generation <= 0L then return None else
            let nonce = RandomNumberGenerator.GetBytes(32) |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()
            let unsigned: ReadQuery = { HostId = hostId; InstallId = installId; KeyId = keyId; Generation = generation; Nonce = nonce; Signature = [||] }
            let query = { unsigned with Signature = sign hostKey (readQueryBytes unsigned) }
            use timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10.))
            use socket = new TcpClient(address.AddressFamily)
            do! socket.ConnectAsync(address, port, timeout.Token)
            if not (SignerTransport.privateSocket socket) then return None else
            let! authenticated = authenticateClient (socket.GetStream()) host certificate policy timeout.Token
            match authenticated with
            | None -> return None
            | Some stream ->
                use stream = stream
                let! sent = SignerTransport.send stream (encodeReadQuery query) timeout.Token
                if not sent then return None else
                let! input = SignerTransport.receive stream timeout.Token
                match input |> Option.bind decodeReadReply with
                | Some reply when reply.HostId = hostId && reply.InstallId = installId && reply.Nonce = nonce && reply.Generation = generation && reply.KeyId = responseKeyId && verifySignature responseKey (readReplyBytes reply) reply.Signature ->
                    let bytes = Convert.FromBase64String reply.State
                    if Convert.ToBase64String(bytes) <> reply.State then return None else
                    match decodeAnchorState bytes with
                    | Some state when state.HostId = hostId && state.InstallId = installId -> return Some state
                    | _ -> return None
                | _ -> return None
        with _ -> return None
    }
    // Sends one signed CAS request in `mode` and returns the verified result text.
    let exchange (mode: string) (request: CasRequest) = task {
        try
            if not (SignerTransport.isPrivate address) || port <= 0 || port > 65535 || String.IsNullOrWhiteSpace host || isNull hostKey || isNull responseKey || String.IsNullOrWhiteSpace keyId || String.IsNullOrWhiteSpace responseKeyId || generation <= 0L || isNull (box request) || isNull (box request.Expected) || isNull (box request.Next) then return None else
            if String.IsNullOrWhiteSpace hostId || String.IsNullOrWhiteSpace installId || request.Expected.HostId <> hostId || request.Expected.InstallId <> installId || request.Next.HostId <> hostId || request.Next.InstallId <> installId then return None else
            let unsigned: MeasurementHost.AuthenticatedAnchorRequest.Request = { HostId = request.Expected.HostId; InstallId = request.Expected.InstallId; OperationId = request.OperationId; KeyId = keyId; ServiceGeneration = generation; Expected = request.Expected; Next = request.Next; RequestHash = ""; Signature = [||] }
            let hashed = { unsigned with RequestHash = digest (payloadBytes unsigned) }
            let signed = { hashed with Signature = sign hostKey (signingBytes hashed) }
            let nonce = RandomNumberGenerator.GetBytes(32) |> Convert.ToHexString |> fun value -> value.ToLowerInvariant()
            let unsignedQuery = { Request = signed; Mode = mode; Nonce = nonce; EnvelopeSignature = [||] }
            let query = { unsignedQuery with EnvelopeSignature = sign envelopeKey (querySignatureBytes unsignedQuery) }
            let bytes = encodeQuery query
            if (decodeQuery bytes).IsNone then return None else
            use timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10.))
            use socket = new TcpClient(address.AddressFamily)
            do! socket.ConnectAsync(address, port, timeout.Token)
            if not (SignerTransport.privateSocket socket) then return None else
            let! authenticated = authenticateClient (socket.GetStream()) host certificate policy timeout.Token
            match authenticated with
            | None -> return None
            | Some authenticated ->
                use stream = authenticated
                let! sent = SignerTransport.send stream bytes timeout.Token
                if not sent then return None else
                let! input = SignerTransport.receive stream timeout.Token
                match input |> Option.bind decodeReply with
                | Some reply when reply.OperationId = request.OperationId && reply.RequestHash = signed.RequestHash && reply.Mode = mode && reply.Nonce = nonce && reply.Generation = generation && reply.KeyId = responseKeyId && verifySignature responseKey (replyBytes reply) reply.Signature -> return Some reply.Result
                | _ -> return None
        with _ -> return None
    }
    let lookup request = task { let! result = exchange "lookup" request in return result |> Option.map resultValue |> Option.defaultValue ReplayUnavailable }
    // Unit 14: the authenticated CAS. Only a signed "applied" or "not-applied" reply is a decision; anything else is unknown.
    let decide request = task {
        let! result = exchange "compare" request
        return match result with Some "applied" -> Some Applied | Some "not-applied" -> Some NotApplied | _ -> None }
    interface IAnchorStore with
        member _.Read() = read () |> fun task -> task.GetAwaiter().GetResult()
        member _.Prepare(_) = raise (NotSupportedException())
        member _.Decide(request) = decide request |> fun task -> task.GetAwaiter().GetResult()
        member _.Lookup(request) = lookup request |> fun task -> task.GetAwaiter().GetResult()
        member _.DeliverDecision(_) = raise (NotSupportedException())
        member _.SendReceipt(_) = raise (NotSupportedException())
        member _.Acknowledge(_, _, _) = raise (NotSupportedException())
        member _.Complete(_, _, _) = raise (NotSupportedException())
        member _.ConfirmFinalResponse(_) = raise (NotSupportedException())
