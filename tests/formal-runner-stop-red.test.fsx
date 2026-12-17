#load "../tools/MeasurementHost/FormalRunner.fs"
open FormalRunner
let marker samples = { Marker=true; Samples=samples; Evidence=None }
for reason in [CleanupUnconfirmed; FixedInputChanged; PrivateEvidence] do
 for samples in [false; true] do
  match recover [0, marker samples] (Some reason) false true false with
  | Ok [] -> ()
  | actual -> failwithf "stop %A samples=%b: expected Ok [], got %A" reason samples actual
let full reason = {Marker=true;Samples=true;Evidence=Some {Validity=Invalid ProcessFailed;Stop=Some reason;Consistent=true}}
for reason in [CleanupUnconfirmed;FixedInputChanged;PrivateEvidence] do
 let complete = full reason
 if recover [(0,complete)] None false true false <> Ok [complete.Evidence.Value] then failwith "evidence stop was not preserved"
 if recover [(0,complete)] (Some reason) true true false <> Error EvidenceConflict then failwith "completion and stop conflict"
 if recover [(0,complete)] (Some (if reason=PrivateEvidence then FixedInputChanged else PrivateEvidence)) false true false <> Error EvidenceConflict then failwith "conflicting stop reasons"
 if decide 2 4 0 [complete.Evidence.Value] None <> Ok (PermanentStop reason) then failwith "stop takes precedence over invocation limit"
 if recover [(0,marker false)] None false true false <> Error EvidenceConflict then failwith "incomplete evidence resumed"
 if recover [(0,{Marker=false;Samples=true;Evidence=None})] (Some reason) false true false <> Error EvidenceConflict then failwith "contradictory evidence accepted"
