#load "../tools/MeasurementHost/FormalRunner.fs"
open System
open FormalRunner
let ev = { Validity=Valid; Stop=None; Consistent=true }
let stop reason = match decide 2 4 1 [{ev with Stop=Some reason}] None with Ok (PermanentStop _) -> true | _ -> false
let interrupted samples = match recover [(0,{Marker=true; Samples=samples; Evidence=None})] None false true false with Error EvidenceConflict -> true | _ -> false
let at n = DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero).AddSeconds(float n)
let interval endAt now = match newRunInterval true 15 (at now) [{Started=at 0; Ended=endAt |> Option.map at}] with Ok () -> true | _ -> false
let result = {| stops = [CleanupUnconfirmed;FixedInputChanged;PrivateEvidence] |> List.map stop; pause = (decide 2 4 0 [ev] None = Ok Pause); resume = (decide 2 4 1 [ev] None = Ok StartNext); interrupted = [false;true] |> List.map interrupted; interval = [interval (Some 3000) 3900; interval (Some 3000) 3899; interval None 3900] |}
printfn "%s" (System.Text.Json.JsonSerializer.Serialize result)
