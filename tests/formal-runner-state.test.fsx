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
eq (Ok (PermanentStop CleanupUnconfirmed)) (decide 2 4 1 [ev] (Some CleanupUnconfirmed))
eq (Ok (PermanentStop FixedInputChanged)) (decide 2 4 1 [{ev with Stop=Some FixedInputChanged}] None)
eq (Ok Pause) (decide 2 4 0 [ev] None)
eq (Ok Complete) (decide 1 4 1 [ev] None)
eq (Ok Defer) (decide 2 2 1 [{ev with Validity=Invalid ProcessFailed};{ev with Validity=Invalid ProcessFailed}] None)
eq (Ok StartNext) (decide 2 4 1 [ev] None)
eq (Error EvidenceConflict) (decide 1 4 1 [ev;ev] None)
eq (Error EvidenceConflict) (validateRunCompletion true (Some PrivateEvidence) true [{Target=2; Maximum=4; Attempts=[ev]}])
let at n = DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero).AddMinutes(float n)
eq (Ok ()) (newRunInterval true 15 (at 75) [{Started=at 0; Ended=Some(at 60)}])
eq (Error EvidenceConflict) (newRunInterval true 15 (at 74) [{Started=at 0; Ended=Some(at 60)}])
eq (Error EvidenceConflict) (newRunInterval false 15 (at 75) [])
eq (Error EvidenceConflict) (newRunInterval true 15 (at 75) [{Started=at 0; Ended=None}])
eq (Error EvidenceConflict) (newRunInterval true 15 (at 75) [{Started=at 0; Ended=Some(at 20)};{Started=at 0; Ended=Some(at 30)}])
printfn "formal runner pure tests passed"
let full = attempt true true (Some ev)
eq (Ok [ev]) (recover [0,full] None false true false)
eq (Error EvidenceConflict) (recover [1,full] None false true false)
eq (Error EvidenceConflict) (recover [0,full;0,full] None false true false)
eq (Error EvidenceConflict) (recover [0,attempt true false None] None false true false)
eq (Error EvidenceConflict) (recover [0,full] None true false false)
eq (Error EvidenceConflict) (recover [0,full] None false true true)
eq (Error EvidenceConflict) (recover [0,attempt true true (Some {ev with Stop=Some CleanupUnconfirmed})] (Some PrivateEvidence) false true false)
eq "invalid-input" (errorCode InvalidInput)
eq "evidence-conflict" (errorCode EvidenceConflict)

let comparisons = [ []; [true]; [false;true]; [true;true]; [false;false;false;false] ]
let decisionText = function Ok Complete -> "complete" | Ok Defer -> "defer" | Ok StartNext -> "continue" | x -> failwithf "unexpected %A" x
let reference = {| orders = [0..11] |> List.map (fun i -> permutation groups i |> Result.defaultWith (fun _ -> failwith "order")); progress = comparisons |> List.map (fun values -> values |> List.map (fun b -> {ev with Validity=if b then Valid else Invalid ProcessFailed}) |> fun evidence -> decide 2 4 1 evidence None |> decisionText) |}
printfn "REFERENCE:%s" (System.Text.Json.JsonSerializer.Serialize reference)

eq (Error EvidenceConflict) (newRunInterval true 15 (at 100) [{Started=at 0; Ended=Some(at 40)};{Started=at 50; Ended=Some(at 60)}])
eq (Ok ()) (newRunInterval true 15 (at 100) [{Started=at 55; Ended=Some(at 60)};{Started=at 0; Ended=Some(at 40)}])
eq (Error EvidenceConflict) (decide 2 4 1 [{ev with Stop=Some PrivateEvidence};ev] None)
eq (Error EvidenceConflict) (validateRunCompletion true None true [{Target=2; Maximum=4; Attempts=[{ev with Stop=Some PrivateEvidence}]}])
eq (Error InvalidInput) (decide 3 2 1 [] None)
