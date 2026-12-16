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
info.ArgumentList.Add("process.stdin.once('data',()=>{const c=require('child_process').spawn(process.execPath,['-e','setInterval(()=>{},1000)'],{stdio:process.env.GH164_INHERIT==='1'?'inherit':'ignore',detached:process.platform==='win32'});c.unref();require('fs').writeFileSync(process.env.GH164_PIDFILE,String(c.pid));process.exit(0)})")
let path=Environment.GetEnvironmentVariable("GH164_PIDFILE")
let alive pid = try use p=Process.GetProcessById(pid) in not p.HasExited with :? ArgumentException -> false
try
    let elapsed=Stopwatch.StartNew()
    runBounded info 10000 |> ignore
    if elapsed.ElapsedMilliseconds > 7000L then failwith "Cleanup waited for inherited pipe timeout"
    let pid=File.ReadAllText(path) |> Int32.Parse
    let mutable attempts=0
    while alive pid && attempts < 30 do Thread.Sleep(100); attempts <- attempts + 1
    if alive pid then failwith "Descendant survived worker exit"
    printf "ok\n"
finally
    if File.Exists(path) then
        let mutable pid=0
        if Int32.TryParse(File.ReadAllText(path), &pid) then
            try use p=Process.GetProcessById(pid) in if not p.HasExited then p.Kill(true) with :? ArgumentException -> ()
