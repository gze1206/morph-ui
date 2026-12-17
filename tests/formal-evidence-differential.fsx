#load "../tools/MeasurementHost/FormalRunner.fs"
#load "../tools/MeasurementHost/FormalEvidence.fs"
open System
open System.Text
open System.Text.Json
open FormalEvidence
open FormalRunner
let input = Console.In.ReadToEnd()
let doc = JsonDocument.Parse input
let get (e:JsonElement) (k:string) = e.GetProperty(k)
let strings (e:JsonElement) = e.EnumerateArray() |> Seq.map (fun x -> x.GetString()) |> Seq.toList
let output = doc.RootElement.EnumerateArray() |> Seq.map (fun x ->
 let p = { PlanId=String.replicate 64 "a"; RunId="formal-1"; Cache="cold"; Attempt=(get x "attempt").GetInt32(); Groups=get x "groups" |> strings; Metrics=get x "metrics" |> strings; Fixed=(get x "fixed").GetBoolean() }
 let b name = (get x name).GetString() |> Encoding.UTF8.GetBytes
 match validateDetailed p (b "samples") (b "evidence") with
 | Ok (e,reasons,samples) ->
   let primary = match e.Validity with Valid -> "valid" | Invalid ProcessFailed -> "process" | Invalid CollectorInvalid -> "collector" | Invalid FrameMismatch -> "frame" | Invalid IsolationChanged -> "isolation" | Invalid FixedInputMismatch -> "fixed"
   {| valid=e.Validity=Valid; primary=primary; reasons=reasons; samples=samples; stop=(e.Stop |> Option.map (function CleanupUnconfirmed -> "cleanup-unconfirmed" | FixedInputChanged -> "fixed-input-changed" | PrivateEvidence -> "private-evidence")) |}
 | Error _ -> failwith "evidence conflict") |> Seq.toArray
printfn "%s" (JsonSerializer.Serialize output)
