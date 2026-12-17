#load "../tools/MeasurementHost/FormalRunner.fs"
open FormalRunner
let ev = { Validity=Valid; Stop=None; Consistent=true }
let invalid = { ev with Validity=Invalid ProcessFailed }
let series target max attempts = { Target=target; Maximum=max; Attempts=attempts }
let check expected actual = if expected <> actual then failwithf "expected %A, got %A" expected actual
check (Error EvidenceConflict) (validateRunCompletion true None true [series 1 2 [ev];series 1 2 []])
check (Ok ()) (validateRunCompletion true None true [series 1 2 [ev];series 1 2 [invalid;invalid]])
check (Error EvidenceConflict) (validateRunCompletion true (Some PrivateEvidence) true [series 1 1 [ev]])
check (Error EvidenceConflict) (validateRunCompletion true None false [series 1 1 [ev]])
check (Error EvidenceConflict) (validateRunCompletion true None true [])
check (Ok ()) (validateRunCompletion false None false [series 2 4 []])
check (Error EvidenceConflict) (validateRunCompletion true None true [series 1 2 [{ev with Stop=Some CleanupUnconfirmed}]])
check (Error EvidenceConflict) (validateRunCompletion true None true [series 2 4 [ev];series 1 1 [ev]])
