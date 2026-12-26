module MeasurementHost.AnchorAudit

// Unit 13: the offline audit of section 7. It reads directory copies of the four observer chains with public keys,
// recomputes them and compares the result with the service anchor, the host chain heads and every retained checkpoint.
// It writes nothing. Keys are test keys; nothing here is deployed or connected to the formal runner.
open System
open System.Security.Cryptography
open MeasurementHost.AnchorRecord
open MeasurementHost.AnchorService
open MeasurementHost.ObserverDirectory
open MeasurementHost.KeyTrust
open MeasurementHost.ObserverSigner

/// The heads of the two host chains, the root registry and the cleanup barrier, as the measurement host reports them.
type HostChainHeads = { HostId: string; InstallId: string; Registry: LogHead; Barrier: LogHead }

/// How a recomputed anchor value binds the two host chain heads.
type IHostChainBinding =
    abstract Binds: AnchorState * HostChainHeads -> bool

type RefusingHostChainBinding() =
    interface IHostChainBinding with
        member _.Binds(_, _) = false

/// Unit 14: the real binding. An active anchor value carries the hash of the canonical `host-chain-heads` record and
/// the sequence 1 + registry sequence + barrier sequence (`AnchorRecord.bindsHostChainHeads`).
type HostChainBinding() =
    interface IHostChainBinding with
        member _.Binds(anchor, host) =
            not (isNull (box host)) && not (isNull (box host.Registry)) && not (isNull (box host.Barrier)) &&
            bindsHostChainHeads anchor host.HostId host.InstallId host.Registry.Sequence host.Registry.Hash host.Barrier.Sequence host.Barrier.Hash

/// Public keys of the chain writers. Revocation is the unit 10 decision log revocation authority; null when the log has none.
type AuditKeys = {
    Observer: ECDsa; ObserverKeyId: string; Service: ECDsa; ServiceKeyId: string; Runner: ECDsa; RunnerKeyId: string
    Root: ECDsa; RootKeyId: string; Revocation: ECDsa; RevocationKeyId: string; RevocableKeys: Set<string> }

/// Directory copies of the decision log, the prepared, resolution and trust chains.
type AuditCopy = { DecisionLog: string; Prepared: string; Resolutions: string; Trust: string }

/// Checkpoints come from every place that retains them (measurement host, approver device, offline medium).
type AuditInput = {
    Copy: AuditCopy; Initial: AnchorState; Keys: AuditKeys
    ServiceAnchor: byte array; ServiceAnchorSignature: byte array; Host: HostChainHeads
    Checkpoints: SignedCheckpoint list; ChainCheckpoints: SignedChainCheckpoint list }

/// Failures are stable codes; an empty list means the audit passed.
type AuditResult = { Passed: bool; Failures: string list; View: AuditView option }

let private p256 (key: ECDsa) = not (isNull key) && (try key.ExportParameters(false).Curve.Oid.Value = "1.2.840.10045.3.1.7" with _ -> false)

let private chainCheckpointValid (keys: AuditKeys) (saved: SignedChainCheckpoint) =
    not (isNull (box saved)) && not (isNull (box saved.Head)) && checkpointedChains.Contains saved.Head.Chain &&
    verifyChainCheckpointForKey keys.ObserverKeyId keys.Observer (encodeChainCheckpoint saved.Head) saved.Signature

/// The longest retained copy of each chain checkpoint, read only. Every other copy is compared by the audit itself.
type private RetainedChainCheckpoints(keys: AuditKeys, copies: SignedChainCheckpoint list) =
    interface IChainCheckpointStore with
        member _.Read(chain) =
            match copies |> List.filter (fun c -> chainCheckpointValid keys c && c.Head.Chain = chain) |> List.sortByDescending (fun c -> c.Head.Sequence) with
            | longest :: _ -> CheckpointSaved longest
            | [] -> CheckpointAbsent
        member _.Advance(_, _, _) = false

let private contains (heads: Map<int64, string>) (head: LogHead) = not (isNull (box head)) && heads.TryFind head.Sequence = Some head.Hash

// Section 5 measurement host key rotation, re-checked at the heads the rotation entry cites: no open revocation fence before
// the entry, the decision log not fenced at the cited head, and every operation prepared by the cited prepared head
// resolved by a resolution checked before the entry. The cited prepared head must be the rotation marker that names this
// trust entry, so a stale prepared head with later prepared work fails closed.
let private rotationFailures (view: AuditView) =
    view.TrustSteps
    |> List.filter (fun step -> rotatesHostKey step.Before step.Event)
    |> List.collect (fun step ->
        match step.Cited with
        | None -> [ "host-rotation-uncited" ]
        | Some cited ->
            let resolvedBefore = view.ResolutionsAt |> List.filter (fun (at, _) -> at < step.Sequence) |> List.collect snd |> Set.ofList
            [ if not step.Before.OpenFences.IsEmpty then "host-rotation-revocation-fence"
              if not (contains view.Heads cited.Log) || (view.FencedAt |> Option.exists (fun at -> at <= cited.Log.Sequence)) then "host-rotation-decision-fence"
              if not (contains view.PreparedHeads cited.Prepared) then "host-rotation-prepared"
              elif view.PreparedMarkers.TryFind cited.Prepared.Sequence <> Some (step.Sequence, step.Before.Head.Hash) then "host-rotation-stale-prepared"
              elif view.PreparedOrder |> List.exists (fun (id, at) -> at <= cited.Prepared.Sequence && not (resolvedBefore.Contains id)) then "host-rotation-unresolved" ])

let private viewFailures (binding: IHostChainBinding) (input: AuditInput) (view: AuditView) =
    let keys = input.Keys
    [ // Section 7: the log must contain the longest retained checkpoint, so it must contain every retained copy.
      if input.Checkpoints.IsEmpty then "checkpoint-missing"
      for saved in input.Checkpoints do
          if isNull (box saved) || isNull (box saved.Record) || saved.Record.KeyId <> keys.ObserverKeyId ||
             not (verifyCheckpointForKey keys.ObserverKeyId keys.Observer (encodeCheckpoint saved.Record) saved.Signature) then "checkpoint-signature"
          elif not (contains view.Heads { Sequence = saved.Record.Sequence; Hash = saved.Record.Hash }) then "checkpoint-not-contained"
      for saved in input.ChainCheckpoints do
          if not (chainCheckpointValid keys saved) || saved.Head.KeyId <> keys.ObserverKeyId then "chain-checkpoint-signature"
          else
              let heads = if saved.Head.Chain = "trust" then view.Ledger.Heads else view.ResolutionHeads
              if not (contains heads { Sequence = saved.Head.Sequence; Hash = saved.Head.Hash }) then "chain-checkpoint-not-contained"
      // The service's current anchor value is the anchor the full decision log replays to.
      match (try decodeAnchorState input.ServiceAnchor with _ -> None) with
      | Some anchor when verifyAnchorStateForKey keys.ServiceKeyId keys.Service input.ServiceAnchor input.ServiceAnchorSignature && anchor = view.Anchor -> ()
      | _ -> "anchor-mismatch"
      let host = input.Host
      // The audit refuses missing host heads and another install itself, whatever the binding accepts.
      if isNull (box host) || host.HostId <> input.Initial.HostId || host.InstallId <> input.Initial.InstallId ||
         isNull (box host.Registry) || isNull (box host.Barrier) || not (try binding.Binds(view.Anchor, host) with _ -> false) then "host-chains"
      yield! rotationFailures view
      // Unit 14: an anchor that left the virgin value needs the proof consumption and the recorded completion of the
      // runner token whose CAS activated it. The audit recomputes the first CAS rule from the decision log: the first applied
      // decision from the virgin value carries the consuming token, moves to the genesis active value, and the completion
      // records that value's hash. The signer checks these when it writes; this re-check covers chains it did not write.
      let initial = input.Initial
      if initial.Sequence = 0L && initial.Hash = virginAnchorHash initial.HostId initial.InstallId && view.Anchor <> initial then
          let state (text: string) = try decodeAnchorState (Convert.FromBase64String text) with _ -> None
          let activation = view.Decisions |> List.tryFind (fun r -> r.Decision = "applied" && state r.Expected = Some initial)
          match view.Ledger.Consumption with
          | None -> "bootstrap-unconsumed"
          | Some _ when view.Ledger.BootstrapCompleted.IsNone -> "bootstrap-incomplete"
          | Some consumption ->
              let active = genesisActiveState initial
              match activation with
              | None -> "bootstrap-activation"
              | Some r ->
                  if r.OperationId <> consumption.RunnerToken then "bootstrap-token"
                  if state r.Requested <> Some active then "bootstrap-target"
                  if view.Ledger.BootstrapCompleted <> Some active.Hash then "bootstrap-completion-hash" ]

/// Recomputes the decision log, the prepared, resolution and trust chains from the copies and compares them.
let audit (binding: IHostChainBinding) (input: AuditInput) : AuditResult =
    let refused codes = { Passed = false; Failures = codes; View = None }
    try
        if isNull (box binding) || isNull (box input) || isNull (box input.Copy) || isNull (box input.Keys) || isNull (box input.Initial) ||
           isNull (box input.Checkpoints) || isNull (box input.ChainCheckpoints) || isNull input.ServiceAnchor || isNull input.ServiceAnchorSignature then refused [ "input" ]
        else
        let keys = input.Keys
        let copy = input.Copy
        if not (p256 keys.Observer && p256 keys.Service && p256 keys.Runner && p256 keys.Root) ||
           [ copy.DecisionLog; copy.Prepared; copy.Resolutions; copy.Trust ] |> List.exists String.IsNullOrWhiteSpace ||
           ([ copy.DecisionLog; copy.Prepared; copy.Resolutions; copy.Trust ] |> List.distinct |> List.length) <> 4 then refused [ "input" ]
        else
        let checkpoints = RetainedChainCheckpoints(keys, input.ChainCheckpoints) :> IChainCheckpointStore
        let initial = input.Initial
        let prepared = PreparedLog(DirectoryLog(copy.Prepared), initial.HostId, initial.InstallId, keys.Observer, keys.ObserverKeyId, keys.Runner, keys.RunnerKeyId)
        // The audit never writes, so the trust chain clock refuses.
        let trust = TrustChain(DirectoryLog(copy.Trust), initial.HostId, initial.InstallId, keys.Observer, keys.ObserverKeyId, keys.RootKeyId, keys.Root, (fun () -> failwith "the audit does not write"), checkpoints)
        let revocationKeyId = if isNull keys.RevocationKeyId then "" else keys.RevocationKeyId
        let revocable = if isNull (box keys.RevocableKeys) then Set.empty else keys.RevocableKeys
        let signer = Signer(DirectoryLog(copy.DecisionLog), initial, keys.Observer, keys.ObserverKeyId, keys.Service, keys.ServiceKeyId,
                            revocationKey = keys.Revocation, revocationKeyId = revocationKeyId, revocableKeys = revocable,
                            prepared = prepared, trust = trust, chainCheckpoints = checkpoints, resolutions = DirectoryLog(copy.Resolutions))
        match signer.AuditView() with
        | Some view ->
            let failures = viewFailures binding input view |> List.distinct
            { Passed = failures.IsEmpty; Failures = failures; View = Some view }
        | None ->
            // Name the first chain that does not replay.
            let code =
                if prepared.Head().IsNone then "prepared-chain"
                elif signer.Head().IsNone then "decision-log"
                elif signer.TrustLedger().IsNone then "trust-chain"
                elif signer.ResolutionHead().IsNone then "resolution-chain"
                else "audit-view"
            refused [ code ]
    with _ -> refused [ "input" ]
