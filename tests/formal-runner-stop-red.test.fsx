#load "../tools/MeasurementHost/FormalRunner.fs"
open FormalRunner
let marker samples = { Marker=true; Samples=samples; Evidence=None }
for reason in [CleanupUnconfirmed; FixedInputChanged; PrivateEvidence] do
 for samples in [false; true] do
  match recover [0, marker samples] (Some reason) false true false with
  | Ok [] -> ()
  | actual -> failwithf "stop %A samples=%b: expected Ok [], got %A" reason samples actual
