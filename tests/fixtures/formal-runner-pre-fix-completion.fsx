#load "FormalRunner.fs"
open FormalRunner
// Run against the pre-fix 89a8371 module: cold is complete, warm has no attempts.
let ev = { Validity=Valid; Stop=None; Consistent=true }
let cold = decide 1 2 1 [ev] None true
let warm = decide 1 2 1 [] None false
if warm = Ok StartNext && cold <> Error EvidenceConflict then
    failwithf "run completion should reject an unfinished warm series; cold returned %A" cold
