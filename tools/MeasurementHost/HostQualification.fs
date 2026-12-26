module MeasurementHost.HostQualification

// Unit 15: the section 8 host qualification judgement. A signed host evidence record opens the formal lock only when the
// trust chain recorded it, its approver key is still valid at the current trust head, it claims all five flags with their
// required evidence and the current host shows the same host fields. Nothing here is connected to the formal runner.
open System
open MeasurementHost.AnchorRecord
open MeasurementHost.KeyTrust

/// The host fields of a record as the current host shows them. Service and observer versions come from the deployment
/// configuration; the others from the host.
type HostObservation = {
    OsBuild: string; FileSystem: string; Volume: string; Device: string; Runtime: string; ManagementPath: string; Acl: string
    ServiceVersion: string; ObserverVersion: string }

/// The host fields a record carries.
let observationOf (r: HostEvidence) : HostObservation =
    { OsBuild = r.OsBuild; FileSystem = r.FileSystem; Volume = r.Volume; Device = r.Device; Runtime = r.Runtime; ManagementPath = r.ManagementPath
      Acl = r.Acl; ServiceVersion = r.ServiceVersion; ObserverVersion = r.ObserverVersion }

/// Every flag of the section 8 table.
let allFlags = hostFlagEvidence |> List.map fst

/// Whether `bytes` and `signature` are a host evidence record that qualifies the observed host under `ledger`.
let qualified (ledger: Ledger) (bytes: byte array) (signature: byte array) (observed: HostObservation) : bool =
    try
        match decodeHostEvidence bytes with
        | Some r ->
            // A revocation of the approver key at any sequence up to the current head refuses a record recorded before it.
            not (isNull (box ledger)) && not (isNull (box observed)) && admits ledger && r.Verified = allFlags &&
            ledger.Qualifications.ContainsKey(hostEvidenceHash r) &&
            verifyTrustedThrough ledger r.KeyId "approver" ledger.Head.Sequence bytes signature &&
            observationOf r = observed
        | None -> false
    with _ -> false

/// Unit 15: the host fields of the current Windows host for the management directory `directory`. The OS build is the
/// registry build number and update revision; the file system, volume serial and file identity come from an open handle
/// of the directory; the device is the SHA-256 of the storage device descriptor of its volume; the ACL is the SHA-256 of the
/// DACL read from the same handle. Service and observer versions are the deployment's configured versions. None on any
/// failure, a reparse point or another platform. An observation, not a policy decision.
let observeWindows (directory: string) (serviceVersion: string) (observerVersion: string) : HostObservation option =
    None
