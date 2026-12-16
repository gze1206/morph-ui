#r "../tools/MeasurementBrowser/bin/Debug/net11.0/Microsoft.Playwright.dll"
#r "../tools/MeasurementBrowser/bin/Debug/net11.0/MeasurementBrowser.dll"
open System
open System.IO
open System.Diagnostics
open System.Threading
open MeasurementBrowser.Program
let info = ProcessStartInfo(Environment.GetEnvironmentVariable("GH164_NODE"))
info.UseShellExecute <- false
info.RedirectStandardOutput <- true
info.RedirectStandardError <- true
info.ArgumentList.Add("-e")
info.ArgumentList.Add("process.stdin.once('data',()=>{const c=require('child_process').spawn(process.execPath,['-e','setInterval(()=>{},1000)'],{stdio:'ignore'});require('fs').writeFileSync(process.env.GH164_PIDFILE,`${process.pid} ${c.pid}`);setInterval(()=>{},1000)})")
let mutable rejected = false
try runBounded info 2500 |> ignore with :? ArgumentException -> rejected <- true
if not rejected then failwith "Timed out process was accepted"
let pids = File.ReadAllText(Environment.GetEnvironmentVariable("GH164_PIDFILE")).Split(' ') |> Array.map Int32.Parse
let alive pid =
    try use p = Process.GetProcessById(pid) in not p.HasExited
    with :? ArgumentException -> false
let mutable attempts = 0
while (pids |> Array.exists alive) && attempts < 50 do
    Thread.Sleep(100)
    attempts <- attempts + 1
if pids |> Array.exists alive then failwith "Timed out process tree remains alive"
printf "ok\n"
