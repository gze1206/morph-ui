module FormalEvidence

open System
open System.Text
open System.Text.Json
open System.Security.Cryptography
open System.Globalization
open System.Text.RegularExpressions
open FormalRunner

type Plan = { PlanId:string; RunId:string; Cache:string; Attempt:int; Groups:string list; Metrics:string list; Fixed:bool }
type Metric = { Name:string; Value:float option }
type Collector = { Warmup:bool; Source:bool; Browser:bool; Replay:bool; Pixels:bool; Frame:string option; Metrics:Metric list }
type Process =  { Group:string; Status:string; Cleanup:string; Collector:Collector option }
type FixedAfter = { Source:string; Inputs:string; External:string }
type Sample = { Group:string; Metric:string; Status:string; Value:float option }
type PrivacyResult = Public | Private | Hold
let private utf8 = UTF8Encoding(false,true)
let private limit = 1024*1024
let private fail() = raise (FormatException())
let private require b = if not b then fail()
let private text (x:JsonElement) =
 require (x.ValueKind = JsonValueKind.String)
 x.GetString()
let private boolValue (x:JsonElement) =
 require (x.ValueKind = JsonValueKind.True || x.ValueKind = JsonValueKind.False)
 x.GetBoolean()
let private obj (keys:string list) (x:JsonElement) =
 require (x.ValueKind = JsonValueKind.Object)
 let names = x.EnumerateObject() |> Seq.map (fun p -> p.Name) |> Seq.toList
 require (names.Length = keys.Length && Set.ofList names = Set.ofList keys)
let private prop (key:string) (x:JsonElement) = x.GetProperty(key)
let private str key x = prop key x |> text
let private boolean key x = prop key x |> boolValue
let private arr (x:JsonElement) = require (x.ValueKind = JsonValueKind.Array); x.EnumerateArray() |> Seq.toList
let private choice allowed value = require (List.contains value allowed); value
let private hash (s:string) = Regex.IsMatch(s,"\A[0-9a-f]{64}\z")
let private optional f (x:JsonElement) = if x.ValueKind = JsonValueKind.Null then None else Some (f x)
let private number (x:JsonElement) =
 require (x.ValueKind = JsonValueKind.Number)
 let mutable n = 0.0
 require (x.TryGetDouble(&n) && Double.IsFinite n && n >= 0.0)
 n
let private intValue (x:JsonElement) =
 require (x.ValueKind = JsonValueKind.Number)
 let mutable n = 0
 require (x.TryGetInt32(&n)); n
let private parsed (bytes:byte[]) =
 require (not (isNull bytes) && bytes.Length > 0 && bytes.Length <= limit && bytes[bytes.Length-1]=10uy)
 require (bytes.Length < 3 || bytes[0..2] <> [|0xefuy;0xbbuy;0xbfuy|])
 let _ = utf8.GetString bytes
 JsonDocument.Parse(ReadOnlyMemory<byte>(bytes))
let private identity (plan:Plan) schema (x:JsonElement) =
 require (str "schema" x = schema && str "planId" x = plan.PlanId && str "runId" x = plan.RunId && str "cache" x = plan.Cache && intValue (prop "attempt" x) = plan.Attempt)
let private noPath (s:string) = not (s.Contains('/') || s.Contains('\\'))
let private validPlan (p:Plan) =
 require (hash p.PlanId && utf8.GetByteCount(p.RunId) <= 128 && p.RunId.StartsWith("formal-") && noPath p.RunId && List.contains p.Cache ["cold";"warm"] && p.Attempt >= 0 && p.Attempt <= 9999)
 require (p.Metrics.Length > 0 && p.Metrics.Length <= 64 && Set.count (Set.ofList p.Metrics) = p.Metrics.Length && (p.Metrics |> List.forall (fun s -> not (String.IsNullOrWhiteSpace s) && noPath s && utf8.GetByteCount s <= 128)))
 require (p.Groups.Length = 3 && Set.count (Set.ofList p.Groups) = 3 && List.forall noPath p.Groups)
let private collect (p:Plan) x =
 obj ["targetMatch";"warmupMatch";"sourceMatch";"browserMatch";"replayPass";"hasPixels";"frameSha256";"metrics"] x
 require (boolean "targetMatch" x)
 if not p.Fixed then require (boolean "sourceMatch" x && boolean "browserMatch" x)
 let frame = optional text (prop "frameSha256" x)
 require (frame |> Option.forall hash)
 let metrics = arr (prop "metrics" x) |> List.map (fun m -> obj ["name";"value"] m; {Name=str "name" m;Value=optional number (prop "value" m)})
 require (List.map (fun m -> m.Name) metrics = p.Metrics)
 { Warmup=boolean "warmupMatch" x; Source=boolean "sourceMatch" x; Browser=boolean "browserMatch" x; Replay=boolean "replayPass" x; Pixels=boolean "hasPixels" x; Frame=frame; Metrics=metrics }
let private unconfirmed method' (proc:Process) =
 proc.Status = "not-run" || proc.Cleanup = "unverified" || (if method' = "windows-job" then not (List.contains proc.Cleanup ["confirmed";"not-started"]) else proc.Status = "exit-failed")
let private processes (p:Plan) method' order x =
 let items = arr x |> List.map (fun v ->
  obj ["group";"status";"treeCleanup";"collector"] v
  let proc : Process = { Group=str "group" v; Status=str "status" v |> choice ["ok";"exit-failed";"spawn-error";"timeout";"output-limit";"runner-spawn-error";"runner-failed";"runner-error";"isolation-failed";"isolation-unsupported";"usage-error";"controller-closed";"ok-lingering";"not-run"]; Cleanup=str "treeCleanup" v |> choice ["confirmed";"not-started";"collector-exited";"unverified"]; Collector=optional (collect p) (prop "collector" v) }
  require (proc.Collector.IsNone || (proc.Status = "ok" && not (unconfirmed method' proc)))
  proc)
 require (List.map (fun (a:Process) -> a.Group) items = order); items
let private fixedAfter x =
 optional (fun v -> obj ["source";"inputs";"external"] v; {Source=str "source" v |> choice ["clean";"dirty"];Inputs=str "inputs" v |> choice ["unchanged";"changed"];External=str "external" v |> choice ["unchanged";"changed"]}) x
let private readSamples (p:Plan) order x =
 obj ["schema";"planId";"runId";"cache";"attempt";"samples"] x
 identity p "gh164-formal-samples-v1" x
 let samples = arr (prop "samples" x) |> List.map (fun v ->
  obj ["group";"metric";"status";"value"] v
  let item = {Group=str "group" v;Metric=str "metric" v;Status=str "status" v |> choice ["ok";"failed";"missing";"excluded"];Value=optional number (prop "value" v)}
  require (item.Value.IsSome = List.contains item.Status ["ok";"excluded"]); item)
 require (List.map (fun (s:Sample) -> s.Group,s.Metric) samples = [for g in order do for m in p.Metrics do yield g,m]); samples
let private changed f = f.Source <> "clean" || f.Inputs <> "unchanged" || f.External <> "unchanged"
let private goodCollector (p:Plan) (c:Collector) = c.Warmup && (not p.Fixed || (c.Source && c.Browser)) && c.Replay && c.Pixels && List.forall (fun (m:Metric) -> m.Value.IsSome) c.Metrics
type SampleDetail = { group:string; metric:string; status:string; value:float option; reasons:string list }
// Diagnostic categories describe only information retained in normalized evidence.
let validateDetailed (p:Plan) (sampleBytes:byte[]) (evidenceBytes:byte[]) : Result<Evidence * string list * SampleDetail list,Error> =
 try
  validPlan p
  let order = match permutation p.Groups p.Attempt with Ok o -> o | _ -> fail()
  use sd = parsed sampleBytes
  use ed = parsed evidenceBytes
  let samples = readSamples p order sd.RootElement
  let e = ed.RootElement
  obj ["schema";"planId";"runId";"cache";"attempt";"endedUtc";"samplesSha256";"valid";"stop";"isolationMethod";"isolationAfter";"processes";"fixedAfter"] e
  identity p "gh164-formal-attempt-evidence-v1" e
  let date = str "endedUtc" e
  let mutable dt = DateTimeOffset.MinValue
  require (DateTimeOffset.TryParseExact(date,"yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal ||| DateTimeStyles.AdjustToUniversal,&dt))
  let digest = str "samplesSha256" e
  require (hash digest && digest = Convert.ToHexString(SHA256.HashData sampleBytes).ToLowerInvariant())
  let recorded = boolean "valid" e
  let stop = optional (text >> choice ["cleanup-unconfirmed";"fixed-input-changed";"private-evidence"]) (prop "stop" e)
  let method' = str "isolationMethod" e |> choice ["windows-job";"process-tree"]
  let after = str "isolationAfter" e |> choice ["unchanged";"changed";"unverified"]
  let ps = processes p method' order (prop "processes" e)
  let fixed' = fixedAfter (prop "fixedAfter" e)
  let cleanup = ps |> List.exists (unconfirmed method')
  let badProcess = ps |> List.exists (fun x -> x.Status <> "ok" || unconfirmed method' x)
  let badCollector = ps |> List.exists (fun x -> x.Collector |> Option.forall (goodCollector p >> not))
  let cs = ps |> List.choose (fun x -> x.Collector)
  let frameBad = cs.Length=3 && (cs |> List.exists (fun c -> c.Frame.IsNone) || (cs |> List.map (fun c -> c.Frame) |> Set.ofList |> Set.count) <> 1)
  let fixedBad = (p.Fixed && fixed'.IsNone) || (fixed' |> Option.exists changed)
  let validity = if badProcess then Invalid ProcessFailed elif badCollector then Invalid CollectorInvalid elif frameBad then Invalid FrameMismatch elif after <> "unchanged" then Invalid IsolationChanged elif fixedBad then Invalid FixedInputMismatch else Valid
  let computedStop = if cleanup then Some CleanupUnconfirmed elif fixed' |> Option.exists changed then Some FixedInputChanged else None
  let stopText = computedStop |> Option.map (function CleanupUnconfirmed -> "cleanup-unconfirmed" | FixedInputChanged -> "fixed-input-changed" | PrivateEvidence -> "private-evidence")
  require (recorded = (validity=Valid) && stop = stopText)
  let expected =
   [ for proc in ps do
      for name in p.Metrics do
       let status,value =
        if proc.Status = "not-run" then "missing",None
        elif proc.Status <> "ok" || unconfirmed method' proc || (proc.Collector |> Option.forall (goodCollector p >> not)) then "failed",None
        else
         let value = proc.Collector.Value.Metrics |> List.find (fun m -> m.Name=name) |> fun m -> m.Value
         (if validity=Valid then "ok" else "excluded"),value
       yield {Group=proc.Group;Metric=name;Status=status;Value=value} ]
  require (samples=expected)
  let processReasons =
   [ for proc in ps do
     yield [ let group code = proc.Group + ":" + code
      if proc.Status <> "ok" || unconfirmed method' proc then yield group "process"
      else
       match proc.Collector with
       | None -> yield group "collector"
       | Some c ->
        if not c.Warmup then yield group "warmup"
        if p.Fixed && not c.Source then yield group "source"
        elif p.Fixed && not c.Browser then yield group "browser"
        if not c.Replay then yield group "replay"
        if not c.Pixels then yield group "pixels"
        for m in c.Metrics do
         if m.Value.IsNone then yield group ("metric:"+m.Name) ] ]
  let reasons =
   [ yield! List.concat processReasons
     if frameBad then yield "frame"
     if after <> "unchanged" then yield "isolation"
     if p.Fixed && fixed'.IsNone then yield "fixed-missing"
     if fixed' |> Option.exists changed then yield "fixed-changed" ]
  let details =
   expected |> List.map (fun s ->
    let detail =
     match s.Status with
     | "missing" -> [s.Group+":process"]
     | "failed" -> List.zip ps processReasons |> List.find (fun (proc,_) -> proc.Group=s.Group) |> snd
     | "excluded" -> reasons
     | _ -> []
    {group=s.Group;metric=s.Metric;status=s.Status;value=s.Value;reasons=detail})
  Ok ({Validity=validity;Stop=computedStop;Consistent=true}, reasons, details)
 with _ -> Error EvidenceConflict

let validate p samples evidence =
 validateDetailed p samples evidence |> Result.map (fun (result,_,_) -> result)

// No raw text or finding is returned; unknown or incomplete bytes must be held.
let inspectPublic (home:string) (user:string) (bytes:byte[]) =
 try
  if isNull bytes || bytes.Length > limit then Hold else
  let original = utf8.GetString bytes
  let unicode (s:string) = Regex.Replace(s, @"\\+u([0-9a-fA-F]{4})", MatchEvaluator(fun m -> string (char (Convert.ToInt32(m.Groups[1].Value,16)))) )
  let percent (s:string) = Regex.Replace(s, @"(?:%[0-9a-fA-F]{2})+", MatchEvaluator(fun m -> try Uri.UnescapeDataString(m.Value) with _ -> m.Value))
  let variants s = [s;unicode s;percent s;percent (unicode s);unicode (percent s)]
  let scan (s:string) =
   let folded = s.Replace("\\\\","\\").Replace('/','\\').ToLowerInvariant()
   let home' = if isNull home then "" else home.Replace('/','\\').ToLowerInvariant()
   let user' = if isNull user then "" else user.ToLowerInvariant()
   let homeFound = home'.Length > 0 && folded.Contains(home')
   let segment = user'.Length > 1 && Regex.IsMatch(folded, @"(^|\\)" + Regex.Escape(user') + @"(\\|$)",RegexOptions.Multiline)
   let word = user'.Length >= 4 && Regex.IsMatch(folded, @"(^|[^a-z0-9])" + Regex.Escape(user') + @"([^a-z0-9]|$)",RegexOptions.Multiline)
   homeFound || segment || word || Regex.IsMatch(folded, @"(?:^|[^a-z0-9_])(?:[a-z]:)?\\(?:users|home)\\[^\\\s\""'`]+",RegexOptions.Multiline)
  let mutable found = variants original |> List.exists scan
  let tokens = Regex.Matches(original,@"(?<![A-Za-z0-9+/])[A-Za-z0-9+/]{16,}={0,2}(?![A-Za-z0-9+/=])") |> Seq.cast<Match> |> Seq.map (fun m -> m.Value)
  let literals = Regex.Matches(original, "\"((?:[^\"\\\\]|\\\\.)*)\"") |> Seq.cast<Match> |> Seq.map (fun m -> Regex.Replace(m.Groups[1].Value, @"\\[rn]|\s", ""))
  for value in Seq.append tokens literals |> Seq.distinct do
   if value.Length >= 16 && value.Length % 4 = 0 && Regex.IsMatch(value,@"\A[A-Za-z0-9+/]+={0,2}\z") then
    try
     let data = Convert.FromBase64String value
     let utf8Text = Encoding.UTF8.GetString data
     let utf16Text = if data.Length % 2 = 0 then Encoding.Unicode.GetString data else ""
     if (variants utf8Text |> List.exists scan) || (variants utf16Text |> List.exists scan) then found <- true
    with :? FormatException -> ()
  if found then Private else Public
 with _ -> Hold

// A hold takes precedence when bytes are incomplete or undecodable; its stop policy is unresolved.
// A private path is Private also when cleanup is unconfirmed: the stop record then carries both reasons (operator decision).
// cleanupUnconfirmed is kept for callers; it no longer changes the result.
let inspectPublication home user outputExceeded (cleanupUnconfirmed: bool) stdout stderr sampleBytes evidenceBytes =
 let results = [stdout;stderr;sampleBytes;evidenceBytes] |> List.map (inspectPublic home user)
 if outputExceeded || List.contains Hold results then Hold
 elif List.contains Private results then if cleanupUnconfirmed then Hold else Private
 else Public
