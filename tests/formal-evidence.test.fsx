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
// Operator decision: a private path next to unconfirmed cleanup is detected as private; the stop record carries both reasons.
if inspectPublication "C:\\Users\\alice" "alice" false true privateRaw empty sb eb <> Private then failwith "private output next to unconfirmed cleanup must be detected"
if inspectPublication "" "" true false empty empty sb eb <> Hold then failwith "output-limit must be held"
if inspectPublication "C:\\Users\\alice" "alice" false false privateRaw empty sb eb <> Private then failwith "private output not detected"
let exited = ps |> List.map (fun x -> x.Replace("\"treeCleanup\":\"confirmed\"", "\"treeCleanup\":\"collector-exited\""))
check Valid plan sb (evidence sb "true" "null" "process-tree" "unchanged" "null" exited)
let treeFailed = proc plan.Groups[0] "exit-failed" "collector-exited" "null" :: exited.Tail
check (Invalid ProcessFailed) plan failed (evidence failed "false" "\"cleanup-unconfirmed\"" "process-tree" "unchanged" "null" treeFailed)
let invalidValue = (collector hash "2").Replace("\"value\":2", "\"value\":\"2\"")
reject plan sb (evidence sb "true" "null" "windows-job" "unchanged" "null" (proc plan.Groups[0] "ok" "confirmed" invalidValue :: ps.Tail))
// GH-164 review: each schema boundary changes only its targeted field.
let strBytes (value:byte[]) = Encoding.UTF8.GetString value
let mutate (before:string) (after:string) (value:byte[]) = (strBytes value).Replace(before,after) |> Encoding.UTF8.GetBytes
reject plan sb (mutate "\"valid\":true" "\"valid\":true,\"extra\":1" eb)
reject plan sb (mutate "\"targetMatch\":true" "\"targetMatch\":true,\"targetMatch\":true" eb)
reject plan sb (Array.append (Array.create (1024*1024) 32uy) eb)
let badUtf8 = Array.copy eb
badUtf8[10] <- 0xffuy
reject plan sb badUtf8
reject plan sb (mutate (Convert.ToHexString(SHA256.HashData(sb)).ToLowerInvariant()) (String.replicate 64 "b") eb)
let changeIdentity (p:Plan) oldValue newValue =
 let s = mutate oldValue newValue sb
 let e = mutate oldValue newValue eb |> mutate (Convert.ToHexString(SHA256.HashData(sb)).ToLowerInvariant()) (Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant())
 p,s,e
for n,expected in [128,true;129,false] do
 let id = "formal-" + String.replicate (n-7) "a"
 let p,s,e = changeIdentity {plan with RunId=id} plan.RunId id
 if expected then check Valid p s e else reject p s e
for count,expected in [64,true;65,false] do
 let name = String.replicate count "é"
 let p,s,e = changeIdentity {plan with Metrics=[name]} "frame-ms" name
 if expected then check Valid p s e else reject p s e
let reasonExpected = ["pass-off:process"; "isolation"; "fixed-changed"]
let multipleSamples = rows ["failed","null";"excluded","2";"excluded","2"]
let multipleEvidence = evidence multipleSamples "false" "\"fixed-input-changed\"" "windows-job" "changed" dirty timeout
match validateDetailed plan multipleSamples multipleEvidence with
| Ok (_, reasons, _) when reasons = reasonExpected -> ()
| other -> failwithf "expected all normalized reasons %A, got %A" reasonExpected other
for field in ["warmupMatch";"replayPass";"hasPixels"] do
 let altered = (collector hash "2").Replace("\""+field+"\":true", "\""+field+"\":false")
 let records = proc plan.Groups[0] "ok" "confirmed" altered :: ps.Tail
 check (Invalid CollectorInvalid) plan failed (evidence failed "false" "null" "windows-job" "unchanged" "null" records)
for field in ["sourceMatch";"browserMatch"] do
 let altered = (collector hash "2").Replace("\""+field+"\":true", "\""+field+"\":false")
 let records = proc plan.Groups[0] "ok" "confirmed" altered :: ps.Tail
 check (Invalid CollectorInvalid) fixedPlan failed (evidence failed "false" "null" "windows-job" "unchanged" clean records)
let twoPlan = {plan with Metrics=["frame-ms";"extra-ms"]}
let twoSamples =
 [for g in plan.Groups do
   for m in twoPlan.Metrics do
    let status,value = if g=plan.Groups[0] then "failed","null" else "excluded","2"
    yield sprintf "{\"group\":\"%s\",\"metric\":\"%s\",\"status\":\"%s\",\"value\":%s}" g m status value]
 |> String.concat "," |> samples
let twoCollector first = (collector hash "2").Replace("{\"name\":\"frame-ms\",\"value\":2}", "{\"name\":\"frame-ms\",\"value\":2},{\"name\":\"extra-ms\",\"value\":"+(if first then "null" else "2")+"}")
let twoProcesses = plan.Groups |> List.mapi (fun i g -> proc g "ok" "confirmed" (twoCollector (i=0)))
check (Invalid CollectorInvalid) twoPlan twoSamples (evidence twoSamples "false" "null" "windows-job" "unchanged" "null" twoProcesses)
let withPadding (data:byte[]) n = Array.concat [data[0..data.Length-2]; Array.create (n-data.Length) 32uy; [|10uy|]]
let sbMax = withPadding sb (1024*1024)
let ebMaxSamples = evidence sbMax "true" "null" "windows-job" "unchanged" "null" ps
check Valid plan sbMax ebMaxSamples
let ebMax = withPadding eb (1024*1024)
check Valid plan sb ebMax
reject plan sb (Array.append ebMax [|10uy|])
// A valid replacement-character fixture proves every other field is consistent.
// A permissive decoder would decode the invalid byte to that same character.
let replacementGroup = "pass-\uFFFDff"
let utf8Plan = {plan with Groups=[replacementGroup;plan.Groups[1];plan.Groups[2]]}
let validUtf8Samples = mutate plan.Groups[0] replacementGroup sb
let utf8Processes = ps |> List.map (fun item -> item.Replace(plan.Groups[0],replacementGroup))
let validUtf8Evidence = evidence validUtf8Samples "true" "null" "windows-job" "unchanged" "null" utf8Processes
check Valid utf8Plan validUtf8Samples validUtf8Evidence
let replacement = [|0xefuy;0xbfuy;0xbduy|]
let at = validUtf8Samples |> Array.windowed 3 |> Array.findIndex ((=) replacement)
let badSampleUtf8 = Array.concat [validUtf8Samples[0..at-1]; [|0xffuy|]; validUtf8Samples[at+3..]]
let badUtf8Evidence = evidence badSampleUtf8 "true" "null" "windows-job" "unchanged" "null" utf8Processes
reject utf8Plan badSampleUtf8 badUtf8Evidence
let sampleExtra = mutate "\"samples\":" "\"extra\":1,\"samples\":" sb
reject plan sampleExtra (evidence sampleExtra "true" "null" "windows-job" "unchanged" "null" ps)
let sampleDuplicate = mutate "\"metric\":\"frame-ms\"" "\"metric\":\"frame-ms\",\"metric\":\"frame-ms\"" sb
reject plan sampleDuplicate (evidence sampleDuplicate "true" "null" "windows-job" "unchanged" "null" ps)
for count,accepted in [64,true;65,false] do
 let names = [for i in 1..count -> sprintf "metric-%d" i]
 let p = {plan with Metrics=names}
 let metricRows = names |> List.map (fun n -> sprintf "{\"name\":\"%s\",\"value\":2}" n) |> String.concat ","
 let coll = (collector hash "2").Replace("{\"name\":\"frame-ms\",\"value\":2}",metricRows)
 let records = p.Groups |> List.map (fun g -> proc g "ok" "confirmed" coll)
 let rows = [for g in p.Groups do for n in names -> sprintf "{\"group\":\"%s\",\"metric\":\"%s\",\"status\":\"ok\",\"value\":2}" g n] |> String.concat ","
 let s = samples rows
 let e = evidence s "true" "null" "windows-job" "unchanged" "null" records
 if accepted then check Valid p s e else reject p s e
for count,accepted in [60,true;61,false] do
 let id = "formal-" + String.replicate count "é" + "a"
 let p,s,e = changeIdentity {plan with RunId=id} plan.RunId id
 if accepted then check Valid p s e else reject p s e

printfn "formal evidence tests passed"
