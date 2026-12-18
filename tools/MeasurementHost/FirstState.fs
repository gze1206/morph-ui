module MeasurementHost.FirstState

// In-memory fixture only. It does not establish real identity, history, ACLs or durability.
open System
open System.Security.Cryptography
open System.Text
open MeasurementHost.AnchorContract
open MeasurementHost.AnchorProtocol

type Proof = {
    Id: string; Host: string; Install: string; Scopes: Set<string>; History: int
    Issued: DateTimeOffset; Expires: DateTimeOffset; Nonce: string; InspectionHash: string
    Issuer: string; Signature: string
}
type Inspection = {
    CompleteHistory: bool; CompleteScopes: bool; NoPriorInstall: bool; NoLoss: bool
    AccessHeld: bool; GuardHeld: bool; NormalLockAbsent: bool; RegistryAbsent: bool; ClockTrusted: bool; NotRevoked: bool
    CurrentHash: string
}
type State = Virgin | Initializing of string
type Reservation = { Token: string; Host: string; Install: string }
type Snapshot = {
    Anchor: MeasurementHost.AnchorContract.Snapshot; State: State; Reservation: Reservation option
    UsedNonces: Set<string>; History: int
}

let private signature (p: Proof) =
    let fields = [ p.Id; p.Host; p.Install; string p.Scopes.Count ] @ Set.toList p.Scopes @ [ string p.History; p.Issued.ToString("O"); p.Expires.ToString("O"); p.Nonce; p.InspectionHash; p.Issuer ]
    let bytes = fields |> List.map (fun x -> string (Encoding.UTF8.GetByteCount x) + ":" + x) |> String.concat "" |> Encoding.UTF8.GetBytes
    use mac = new HMACSHA256(Encoding.UTF8.GetBytes "first-state-fixture-key")
    mac.ComputeHash bytes |> Convert.ToHexString

let internal sign (p: Proof) = { p with Signature = signature p }

type internal Fixture(host: string, install: string, scopes: Set<string>, history: int, ?saved: Snapshot) =
    let gate = obj()
    let anchor = saved |> Option.map (fun s -> TestDouble.Restore s.Anchor) |> Option.defaultWith (fun () -> TestDouble(0))
    let mutable state = saved |> Option.map _.State |> Option.defaultValue Virgin
    let mutable reservation = saved |> Option.bind _.Reservation
    let mutable nonces = saved |> Option.map _.UsedNonces |> Option.defaultValue Set.empty
    let mutable version = saved |> Option.map _.History |> Option.defaultValue history
    let mutable liveReservation = false
    member _.Snapshot() = lock gate (fun () -> { Anchor = anchor.Snapshot(); State = state; Reservation = reservation; UsedNonces = nonces; History = version })
    member _.Reserve(token: string) = lock gate (fun () ->
        if String.IsNullOrWhiteSpace token || reservation.IsSome || anchor.Unresolved || state <> Virgin then false
        else
            reservation <- Some { Token = token; Host = host; Install = install }
            liveReservation <- true
            true)
    member _.ChangeHistory(value: int) = lock gate (fun () -> version <- value)
    member _.Consume(proof: Proof, inspection: Inspection, now: DateTimeOffset, token: string) = lock gate (fun () ->
        let nonempty x = not (String.IsNullOrWhiteSpace x)
        let valid =
            nonempty proof.Id && nonempty proof.Host && nonempty proof.Install && nonempty proof.Nonce && nonempty proof.InspectionHash &&
            proof.Host = host && proof.Install = install && proof.Scopes = scopes && not (Set.isEmpty scopes) && Set.forall nonempty scopes &&
            proof.History = version && proof.Issuer = "fixture-installer" && proof.Signature = signature proof &&
            proof.Issued <= now && now < proof.Expires && proof.Expires > proof.Issued &&
            proof.Expires - proof.Issued <= TimeSpan.FromMinutes(15.0) && not (nonces.Contains proof.Nonce) &&
            inspection.ClockTrusted && inspection.NotRevoked && inspection.CompleteHistory && inspection.CompleteScopes && inspection.NoPriorInstall && inspection.NoLoss &&
            inspection.AccessHeld && inspection.GuardHeld && inspection.NormalLockAbsent && inspection.RegistryAbsent &&
            inspection.CurrentHash = proof.InspectionHash && state = Virgin && liveReservation &&
            reservation = Some { Token = token; Host = host; Install = install } && not anchor.Unresolved
        if not valid then false
        else
            let request = { Id = proof.Id; Hash = signature proof; Expected = 0; Next = 1 }
            if not (anchor.Prepare request) then false
            else
                match anchor.Decide request with
                | Some Applied ->
                    nonces <- nonces.Add proof.Nonce
                    state <- Initializing token
                    // The real protocol requires additional receipt and observer evidence.
                    // Until a later fixture unit models them, this is an unresolved transition.
                    true
                | _ -> false)



