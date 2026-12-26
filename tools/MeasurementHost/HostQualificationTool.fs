module MeasurementHost.HostQualificationTool

// Unit 15: the host qualification commands. `host-observe` prints the host fields of the current host for a management
// directory. `host-evidence-sign` is the approver's signing tool for a host evidence record: it reads the record as JSON and
// a P-256 PKCS#8 PEM key, fills the verified flags from the evidence, re-encodes the record canonically, refuses anything the
// decoder refuses and prints the canonical bytes and signature. It signs only for a key id that starts with `test-` and runs
// only with GH164_HOST_EVIDENCE_TEST_SIGNING=1; it cannot tell a test key from a real one, so a real approver key must never
// be used with it. Nothing here records the evidence in the trust chain or opens the formal lock.
open System
open System.IO
open System.Security.Cryptography
open System.Text.Json
open MeasurementHost.AnchorRecord
open MeasurementHost.HostQualification

/// The canonical bytes of a host evidence record given as JSON, with the verified flags its evidence supports.
let canonicalRecord (json: string) : byte array option =
    None

/// Signs the canonical record with the approver key when the record names `keyId` and `keyId` is a test key id. None refuses.
let signRecord (key: ECDsa) (keyId: string) (json: string) : (byte array * byte array) option =
    None

/// The observation as JSON with the record's field names.
let observationJson (o: HostObservation) : string =
    ""

/// `host-observe <directory> <service version> <observer version>` and
/// `host-evidence-sign <key.pem> <key id> <record.json>`. Exit code 1 and `host-qualification-refused` on any refusal.
let command (name: string) (args: string array) : int =
    Console.Error.Write("host-qualification-refused\n"); 1
