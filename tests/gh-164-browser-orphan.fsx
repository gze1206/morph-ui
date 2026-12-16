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
info.ArgumentList.Add("const c=require('child_process').spawn(process.execPath,['-e','setInterval(()=>{},1000)'],{stdio:'ignore',detached:process.platform==='win32'});c.unref();require('fs').writeFileSync(process.env.GH164_PIDFILE,String(c.pid));process.exit(0)")
runBounded info 10000 |> ignore
let pid = File.ReadAllText(Environment.GetEnvironmentVariable("GH164_PIDFILE")) |> Int32.Parse
let alive () = try use p=Process.GetProcessById(pid) in not p.HasExited with :? ArgumentException -> false
try
    let mutable attempts=0
    while alive () && attempts < 30 do Thread.Sleep(100); attempts <- attempts + 1
    if alive () then failwith "Descendant survived worker exit"
    printf "ok\n"
finally
    try use p=Process.GetProcessById(pid) in if not p.HasExited then p.Kill(true) with :? ArgumentException -> ()
