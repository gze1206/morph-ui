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

/// How a recomputed anchor value binds the two host chain heads. The anchor state format carries one sequence and hash,
/// and the registry and barrier anchors are not yet bound to it, so the real binding is left to unit 14. The default refuses.
type IHostChainBinding =
    abstract Binds: AnchorState * HostChainHeads -> bool

type RefusingHostChainBinding() =
    interface IHostChainBinding with
        member _.Binds(_, _) = false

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

/// Placeholder: refuses every audit until the recomputation is implemented.
let audit (binding: IHostChainBinding) (input: AuditInput) : AuditResult =
    ignore (binding, input)
    { Passed = false; Failures = [ "not-implemented" ]; View = None }
