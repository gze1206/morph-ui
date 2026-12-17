#load "../tools/MeasurementHost/FormalRunner.fs"
#load "../tools/MeasurementHost/FormalEvidence.fs"
open System
open System.Text
open System.Security.Cryptography
open FormalRunner
open FormalEvidence

// GH-164 AC-1: strict evidence contract and legacy validity mapping.
let plan = { PlanId = String.replicate 64 "a"; RunId = "formal-1"; Cache = "cold"; Attempt = 0; Groups = ["pass-off"; "pass-on"; "pass-new"]; Metrics = ["frame-ms"]; Fixed = false }
let hash = String.replicate 64 "a"
let collector frame value = sprintf "{\"targetMatch\":true,\"warmupMatch\":true,\"sourceMatch\":true,\"browserMatch\":true,\"replayPass\":true,\"hasPixels\":true,\"frameSha256\":\"%s\",\"metrics\":[{\"name\":\"frame-ms\",\"value\":%s}]}" frame value
let proc group status cleanup coll = sprintf "{\"group\":\"%s\",\"status\":\"%s\",\"treeCleanup\":\"%s\",\"collector\":%s}" group status cleanup coll
let ps = plan.Groups |> List.map (fun g -> proc g "ok" "confirmed" (collector hash "2"))
let sample status value = plan.Groups |> List.map (fun g -> sprintf "{\"group\":\"%s\",\"metric\":\"frame-ms\",\"status\":\"%s\",\"value\":%s}" g status value) |> String.concat ","
let bytes (s:string) = Encoding.UTF8.GetBytes(s + "\n")
let samples rows = bytes (sprintf "{\"schema\":\"gh164-formal-samples-v1\",\"planId\":\"%s\",\"runId\":\"formal-1\",\"cache\":\"cold\",\"attempt\":0,\"samples\":[%s]}" plan.PlanId rows)
let evidence (samplesBytes:byte[]) valid stop isolation after fixedAfter processes =
 let digest = Convert.ToHexString(SHA256.HashData(samplesBytes)).ToLowerInvariant()
 bytes (sprintf "{\"schema\":\"gh164-formal-attempt-evidence-v1\",\"planId\":\"%s\",\"runId\":\"formal-1\",\"cache\":\"cold\",\"attempt\":0,\"endedUtc\":\"2026-01-01T00:00:00.000Z\",\"samplesSha256\":\"%s\",\"valid\":%s,\"stop\":%s,\"isolationMethod\":\"%s\",\"isolationAfter\":\"%s\",\"processes\":[%s],\"fixedAfter\":%s}" plan.PlanId digest valid stop isolation after (String.concat "," processes) fixedAfter)
let check expected p sb eb = match validate p sb eb with Ok result when result.Validity = expected -> () | x -> failwithf "expected %A, got %A" expected x
let reject p sb eb = match validate p sb eb with Error EvidenceConflict -> () | x -> failwithf "expected conflict, got %A" x
let sb = samples (sample "ok" "2")
let eb = evidence sb "true" "null" "windows-job" "unchanged" "null" ps
check Valid plan sb eb
for before, after in ["\"attempt\":0", "\"attempt\":-1"; "\"cold\"", "\"hot\""; "2026-01-01T00:00:00.000Z", "2026-02-30T00:00:00.000Z"; "\"valid\":true", "\"valid\":\"true\""; "\"stop\":null", "\"stop\":\"timeout\""; "\"isolationMethod\":\"windows-job\"", "\"isolationMethod\":\"windows\""; "\"isolationAfter\":\"unchanged\"", "\"isolationAfter\":null"; "\"status\":\"ok\"", "\"status\":\"success\""; "\"treeCleanup\":\"confirmed\"", "\"treeCleanup\":\"unknown\""; "\"targetMatch\":true", "\"targetMatch\":false"; "\"value\":2", "\"value\":-1"; "\"frameSha256\":\""+hash+"\"", "\"frameSha256\":\"abc\""] do
 let changed = Encoding.UTF8.GetString(eb).Replace(before,after) |> Encoding.UTF8.GetBytes
 reject plan sb changed
reject plan sb (Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(eb).Replace("\"valid\":true", "\"valid\":true,\"valid\":true")))
reject plan sb (Array.append eb [|0uy|])
reject plan (Array.create (1024*1024+1) 32uy) eb
let excluded = samples (sample "excluded" "2")
let frames = ps |> List.mapi (fun i p -> if i=0 then p.Replace(hash,String.replicate 64 "b") else p)
check (Invalid FrameMismatch) plan excluded (evidence excluded "false" "null" "windows-job" "unchanged" "null" frames)
let dirty = "{\"source\":\"dirty\",\"inputs\":\"unchanged\",\"external\":\"unchanged\"}"
check (Invalid FixedInputMismatch) plan excluded (evidence excluded "false" "\"fixed-input-changed\"" "windows-job" "unchanged" dirty ps)
reject plan excluded (evidence excluded "true" "null" "windows-job" "unchanged" dirty ps)
printfn "formal evidence tests passed"
let privateBytes (s:string) = Encoding.UTF8.GetBytes s
let privateCheck s = inspectPublic "C:\\Users\\alice" "alice" (privateBytes s)
for s in ["C:\\Users\\alice\\file"; "C:%5cUsers%5calice%5cfile"; "C:\\u005cUsers\\u005calice\\u005cfile"; Convert.ToBase64String(privateBytes "C:\\Users\\alice\\file"); Convert.ToBase64String(Encoding.Unicode.GetBytes "C:\\Users\\alice\\file")] do
 if privateCheck s <> Private then failwith "private evidence accepted"
if privateCheck "ordinary measurement" <> Public then failwith "public evidence rejected"
if inspectPublic "" "" [|0xffuy|] <> Hold then failwith "invalid UTF-8 accepted"
if inspectPublic "" "" (Array.zeroCreate (1024*1024+1)) <> Hold then failwith "oversized stream accepted"
let rows states = List.zip plan.Groups states |> List.map (fun (g,(s,v)) -> sprintf "{\"group\":\"%s\",\"metric\":\"frame-ms\",\"status\":\"%s\",\"value\":%s}" g s v) |> String.concat "," |> samples
let failed = rows ["failed","null";"excluded","2";"excluded","2"]
let metricNull = proc plan.Groups[0] "ok" "confirmed" (collector hash "null") :: ps.Tail
check (Invalid CollectorInvalid) plan failed (evidence failed "false" "null" "windows-job" "unchanged" "null" metricNull)
let timeout = proc plan.Groups[0] "timeout" "confirmed" "null" :: ps.Tail
check (Invalid ProcessFailed) plan failed (evidence failed "false" "null" "windows-job" "unchanged" "null" timeout)
let missing = rows ["missing","null";"excluded","2";"excluded","2"]
let notRun = proc plan.Groups[0] "not-run" "not-started" "null" :: ps.Tail
check (Invalid ProcessFailed) plan missing (evidence missing "false" "\"cleanup-unconfirmed\"" "windows-job" "unchanged" "null" notRun)
let fixedPlan = {plan with Fixed=true}
check (Invalid FixedInputMismatch) fixedPlan excluded (evidence excluded "false" "null" "windows-job" "unchanged" "null" ps)
let clean = "{\"source\":\"clean\",\"inputs\":\"unchanged\",\"external\":\"unchanged\"}"
check Valid fixedPlan sb (evidence sb "true" "null" "windows-job" "unchanged" clean ps)
reject plan failed (evidence failed "false" "null" "windows-job" "unchanged" "null" (proc plan.Groups[0] "timeout" "confirmed" (collector hash "2") :: ps.Tail))
reject plan sb (evidence sb "true" "null" "windows-job" "unchanged" "{\"source\":\"unknown\",\"inputs\":\"unchanged\",\"external\":\"unchanged\"}" ps)
reject plan sb (evidence sb "true" "null" "windows-job" "unchanged" "{\"source\":\"clean\",\"inputs\":\"unchanged\"}" ps)
let malformed = [samples (sample "ok" "null"); samples (sample "ok" "-1"); samples (sample "ok" "\"2\""); samples ((sample "ok" "2").Replace("pass-on","pass-off")); samples ((sample "ok" "2").Replace("frame-ms","other"))]
for bad in malformed do reject plan bad (evidence bad "true" "null" "windows-job" "unchanged" "null" ps)
if inspectPublication "C:\\Users\\alice" "alice" false false (privateBytes "C:\\Users\\alice\\file") (Array.zeroCreate (1024*1024+1)) sb eb <> Hold then failwith "unresolved private/oversize precedence was decided"

let privateRaw = privateBytes "C:\\Users\\alice\\file"
let empty = [||]
if inspectPublication "C:\\Users\\alice" "alice" false true privateRaw empty sb eb <> Hold then failwith "cleanup/private priority must remain unresolved"
if inspectPublication "" "" true false empty empty sb eb <> Hold then failwith "output-limit must be held"
if inspectPublication "C:\\Users\\alice" "alice" false false privateRaw empty sb eb <> Private then failwith "private output not detected"
let exited = ps |> List.map (fun x -> x.Replace("\"treeCleanup\":\"confirmed\"", "\"treeCleanup\":\"collector-exited\""))
check Valid plan sb (evidence sb "true" "null" "process-tree" "unchanged" "null" exited)
let treeFailed = proc plan.Groups[0] "exit-failed" "collector-exited" "null" :: exited.Tail
check (Invalid ProcessFailed) plan failed (evidence failed "false" "\"cleanup-unconfirmed\"" "process-tree" "unchanged" "null" treeFailed)
let invalidValue = (collector hash "2").Replace("\"value\":2", "\"value\":\"2\"")
reject plan sb (evidence sb "true" "null" "windows-job" "unchanged" "null" (proc plan.Groups[0] "ok" "confirmed" invalidValue :: ps.Tail))
