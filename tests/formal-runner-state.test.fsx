#load "../tools/MeasurementHost/FormalRunner.fs"
open System
open FormalRunner
let eq expected actual = if expected <> actual then failwithf "expected %A, got %A" expected actual
let groups = ["b";"a";"c"]
let orders = [["b";"a";"c"];["b";"c";"a"];["a";"b";"c"];["a";"c";"b"];["c";"b";"a"];["c";"a";"b"]]
orders |> List.iteri (fun i order -> eq (Ok order) (permutation groups i); eq (Ok order) (permutation groups (i+6)))
eq (Error InvalidInput) (permutation ["a";"a";"b"] 0)
eq (Error InvalidInput) (permutation groups -1)
let attempt marker samples evidence = { Marker=marker; Samples=samples; Evidence=evidence }
let ev = { Validity=Valid; Stop=None; Consistent=true }
for m in [false;true] do
 for s in [false;true] do
  for e in [false;true] do
   let expected = if not m && not s && not e then Ok Absent elif m && not e then Error EvidenceConflict elif m && s && e then Ok (Finished ev) else Error EvidenceConflict
   eq expected (classifyAttempt (attempt m s (if e then Some ev else None)))
eq (Error EvidenceConflict) (classifyAttempt (attempt true true (Some {ev with Consistent=false})))
eq (Ok (PermanentStop CleanupUnconfirmed)) (decide 2 4 1 [ev] (Some CleanupUnconfirmed) false)
eq (Ok (PermanentStop FixedInputChanged)) (decide 2 4 1 [{ev with Stop=Some FixedInputChanged}] None false)
eq (Ok Pause) (decide 2 4 0 [ev] None false)
eq (Ok Complete) (decide 1 4 1 [ev] None false)
eq (Ok Defer) (decide 2 2 1 [{ev with Validity=Invalid ProcessFailed};{ev with Validity=Invalid ProcessFailed}] None false)
eq (Ok StartNext) (decide 2 4 1 [ev] None false)
eq (Error EvidenceConflict) (decide 1 4 1 [ev;ev] None false)
eq (Error EvidenceConflict) (decide 2 4 1 [ev] (Some PrivateEvidence) true)
let at n = DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero).AddMinutes(float n)
eq (Ok ()) (newRunInterval true 15 (at 75) [{Started=at 0; Ended=Some(at 60)}])
eq (Error EvidenceConflict) (newRunInterval true 15 (at 74) [{Started=at 0; Ended=Some(at 60)}])
eq (Error EvidenceConflict) (newRunInterval false 15 (at 75) [])
eq (Error EvidenceConflict) (newRunInterval true 15 (at 75) [{Started=at 0; Ended=None}])
eq (Error EvidenceConflict) (newRunInterval true 15 (at 75) [{Started=at 0; Ended=Some(at 20)};{Started=at 0; Ended=Some(at 30)}])
printfn "formal runner pure tests passed"
