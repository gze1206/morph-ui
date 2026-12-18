module MeasurementHost.CleanupBarrier

open System
open System.IO
open System.Security.Cryptography
open System.Text

// These records are structural fixtures. They do not authenticate cleanup or enable execution.
type Active = { Token: string; PlanId: string; RunId: string; Series: string; Attempt: int; Group: string; Isolation: string }
type Resolution = NotStarted | IsolationEnded
type ChainKind = Barrier | Registry
type Event = Genesis of kind: ChainKind * hostId: string * installId: string | Active of Active | Resolved of token: string * evidence: Resolution
type Record = { Sequence: int64; PreviousHash: string; Event: Event }
type Anchor = { InitialSequence: int64; InitialHash: string; Sequence: int64; Hash: string; Pending: bool }
type Inspection = Incomplete of Set<string> | StructurallyResolved

let private fieldValid (value: string) =
    not (String.IsNullOrWhiteSpace(value)) && value = value.Trim() && value.Length <= 256
    && (try UTF8Encoding(false, true).GetByteCount(value) |> ignore; true with :? EncoderFallbackException -> false)

let private hashValid (value: string) =
    not (isNull value) && value.Length = 64 && value |> Seq.forall (fun c -> (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))

let private eventValid = function
    | Genesis(_, host, install) -> fieldValid host && fieldValid install
    | Active a -> not (obj.ReferenceEquals(a, null)) && fieldValid a.Token && fieldValid a.PlanId && fieldValid a.RunId && fieldValid a.Series && a.Attempt >= 0 && fieldValid a.Group && fieldValid a.Isolation
    | Resolved(token, _) -> fieldValid token

// BinaryWriter prefixes every string with its UTF-8 byte length; event tags and sequence are explicit.
let recordHash (record: Record) =
    use buffer = new MemoryStream()
    use writer = new BinaryWriter(buffer, Encoding.UTF8, true)
    writer.Write(record.Sequence)
    writer.Write(record.PreviousHash)
    match record.Event with
    | Genesis(kind, host, install) -> writer.Write(0uy); writer.Write(if kind = Barrier then 0uy else 1uy); writer.Write(host); writer.Write(install)
    | Active a ->
        writer.Write(1uy); writer.Write(a.Token); writer.Write(a.PlanId); writer.Write(a.RunId)
        writer.Write(a.Series); writer.Write(a.Attempt); writer.Write(a.Group); writer.Write(a.Isolation)
    | Resolved(token, evidence) ->
        writer.Write(2uy); writer.Write(token); writer.Write(if evidence = NotStarted then 0uy else 1uy)
    writer.Flush()
    SHA256.HashData(buffer.ToArray()) |> Convert.ToHexString |> fun hash -> hash.ToLowerInvariant()

// The caller must supply an authenticated, monotonic anchor; the real anchor is unavailable.
// Success only describes record structure and must never authorize a child or operator recovery.
let inspect (anchor: Anchor option) (records: Record list) =
    try
        match anchor, records with
        | Some a, first :: _ when not (obj.ReferenceEquals(a, null)) && not a.Pending && a.InitialSequence = 0L && hashValid a.InitialHash && a.Sequence >= 0L && hashValid a.Hash ->
            let mutable previous = ""
            let mutable active = Set.empty
            let mutable seen = Set.empty
            let mutable valid = true
            for index, record in records |> List.indexed do
                if obj.ReferenceEquals(record, null) then valid <- false
                elif record.Sequence <> int64 index || record.PreviousHash <> previous || not (eventValid record.Event) then valid <- false
                else
                    match index, record.Event with
                    | 0, Genesis(Barrier, _, _) when recordHash record = a.InitialHash -> ()
                    | 0, _ | _, Genesis _ -> valid <- false
                    | _, Active item when not (seen.Contains item.Token) ->
                        active <- active.Add item.Token
                        seen <- seen.Add item.Token
                    | _, Resolved(token, _) when active.Contains token -> active <- active.Remove token
                    | _ -> valid <- false
                    previous <- recordHash record
            if not valid || a.Sequence <> int64 (records.Length - 1) || a.Hash <> previous then None
            elif active.IsEmpty then Some StructurallyResolved
            else Some (Incomplete active)
        | _ -> None
    with
    | :? ArgumentException | :? NullReferenceException -> None
