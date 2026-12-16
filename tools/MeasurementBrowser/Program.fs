module MeasurementBrowser.Program

open System
open System.IO
open System.Diagnostics
open System.Reflection
open System.Runtime.InteropServices
open System.Security.Cryptography
open System.Text.Json
open Microsoft.Playwright

[<DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)>]
extern nativeint private CreateJobObject(nativeint attributes, string name)
[<DllImport("kernel32.dll", SetLastError = true)>]
extern bool private AssignProcessToJobObject(nativeint job, nativeint processHandle)
[<DllImport("kernel32.dll", SetLastError = true)>]
extern bool private TerminateJobObject(nativeint job, uint32 exitCode)
[<DllImport("kernel32.dll", SetLastError = true)>]
extern bool private CloseHandle(nativeint handle)
[<DllImport("libc", SetLastError = true)>]
extern int private kill(int pid, int signal)

let private trustedPath (path: string) =
    if not (Path.IsPathFullyQualified(path)) then invalidArg "browser" "Absolute path required"
    let name, hash =
        if OperatingSystem.IsWindows() then "chrome-win/headless_shell.exe", "ed19d88b4486c39c0265b0c07cbf1d6835d06069e600bede1adb09db0df46c8e"
        elif OperatingSystem.IsLinux() then "chrome-linux/headless_shell", "6c82af1bb96955970f0ff50884bcbd75f200222414dc136076ada667bf4628d1"
        else invalidArg "browser" "Unsupported platform"
    let root = if OperatingSystem.IsWindows() then Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ms-playwright") else Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "ms-playwright")
    let expected = Path.GetFullPath(Path.Combine(root, "chromium_headless_shell-1194", name.Replace('/', Path.DirectorySeparatorChar)))
    let full = Path.GetFullPath(path)
    let cmp = if OperatingSystem.IsWindows() then StringComparison.OrdinalIgnoreCase else StringComparison.Ordinal
    if not (String.Equals(path, full, cmp)) || not (String.Equals(full, expected, cmp)) || not (File.Exists(full)) then invalidArg "browser" "Untrusted browser path"
    let mutable current = full
    while not (String.IsNullOrEmpty(current)) do
        if (File.GetAttributes(current) &&& FileAttributes.ReparsePoint) <> enum<FileAttributes>(0) then invalidArg "browser" "Linked path"
        let parent = Path.GetDirectoryName(current)
        current <- if parent = current then null else parent
    full, hash

let private hashFile path =
    use input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
    Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant()

let private observe (path: string) (privateDirectory: string) = task {
    let full, expected = trustedPath path
    let before = hashFile full
    if before <> expected then invalidArg "browser" "Unexpected browser hash"
    use! playwright = Playwright.CreateAsync()
    let options = BrowserTypeLaunchOptions(ExecutablePath = full, DownloadsPath = privateDirectory, Headless = Nullable(true), Timeout = Nullable(30000.0f), Args = [| "--disable-background-networking"; "--disable-component-update"; "--disable-extensions"; "--disable-file-system"; "--disable-features=FileSystemAccessAPI"; "--no-proxy-server"; "--host-resolver-rules=MAP * ~NOTFOUND" |])
    let! browser = playwright.Chromium.LaunchAsync(options)
    let version =
        try browser.Version
        finally browser.CloseAsync().GetAwaiter().GetResult()
    if version <> "141.0.7390.37" || before <> hashFile full then invalidArg "browser" "Observation changed"
    return JsonSerializer.Serialize({| version = version; sha256 = before; playwright = "1.56.0" |}) + "\n"
}

let runBounded (info: ProcessStartInfo) (timeoutMs: int) =
    // The worker waits for stdin before starting descendants. Enrol it first.
    let launch =
        if OperatingSystem.IsLinux() then
            let wrapper = ProcessStartInfo("/usr/bin/setsid")
            wrapper.UseShellExecute <- false
            wrapper.RedirectStandardOutput <- true
            wrapper.RedirectStandardError <- true
            wrapper.RedirectStandardInput <- true
            wrapper.WorkingDirectory <- info.WorkingDirectory
            wrapper.Environment.Clear()
            for pair in info.Environment do wrapper.Environment[pair.Key] <- pair.Value
            wrapper.ArgumentList.Add(info.FileName)
            for arg in info.ArgumentList do wrapper.ArgumentList.Add(arg)
            wrapper
        elif OperatingSystem.IsWindows() then
            info.RedirectStandardInput <- true
            info
        else invalidArg "platform" "Unsupported platform"
    let job = if OperatingSystem.IsWindows() then CreateJobObject(0n, null) else 0n
    if OperatingSystem.IsWindows() && job = 0n then invalidArg "job" "Cannot create cleanup job"
    use child =
        try Process.Start(launch)
        with _ ->
            if job <> 0n then CloseHandle(job) |> ignore
            reraise()
    let collect (reader: StreamReader) = task {
        let buffer = Array.zeroCreate<char> 1024
        let text = System.Text.StringBuilder()
        let mutable reading = true
        while reading do
            let! count = reader.ReadAsync(buffer.AsMemory())
            if count = 0 then reading <- false
            elif text.Length + count > 65536 then invalidArg "browser" "Output limit"
            else text.Append(buffer, 0, count) |> ignore
        return text.ToString()
    }
    let stdout, stderr = collect child.StandardOutput, collect child.StandardError
    let mutable cleaned = false
    let cleanup () =
        if not cleaned then
            cleaned <- true
            if job <> 0n then
                let terminated = TerminateJobObject(job, 1u)
                CloseHandle(job) |> ignore
                if not terminated then invalidArg "job" "Cannot clean up worker job"
            else
                let result = kill(-child.Id, 9)
                let error = Marshal.GetLastPInvokeError()
                if result <> 0 && error <> 3 then invalidArg "process group" "Cannot clean up worker group"
    try
        let clock = Stopwatch.StartNew()
        if job <> 0n && not (AssignProcessToJobObject(job, child.Handle)) then invalidArg "job" "Cannot assign worker"
        child.StandardInput.WriteLine("start")
        child.StandardInput.Close()
        if not (child.WaitForExitAsync().Wait(timeoutMs)) then invalidArg "browser" "Observation timed out"
        // A surviving descendant can retain the output pipes even after the worker exits.
        cleanup ()
        let remaining = max 0 (timeoutMs - int (min (int64 timeoutMs) clock.ElapsedMilliseconds))
        let streams = System.Threading.Tasks.Task.WhenAll([| stdout :> System.Threading.Tasks.Task; stderr :> System.Threading.Tasks.Task |])
        if not (streams.Wait(remaining)) then invalidArg "browser" "Observation timed out"
        let output, _error = stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult()
        if child.ExitCode <> 0 || output.Length > 1024 then invalidArg "browser" "Observation failed"
        output
    finally
        try cleanup ()
        finally
            if not child.HasExited then
                try child.Kill(true) with :? InvalidOperationException -> ()
                child.WaitForExit(5000) |> ignore

let private boundedObserve path =
    let privateDirectory = Directory.CreateTempSubdirectory("gh164-browser-").FullName
    try
        let info = ProcessStartInfo(Environment.ProcessPath)
        info.UseShellExecute <- false
        info.RedirectStandardOutput <- true
        info.RedirectStandardError <- true
        if String.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.OrdinalIgnoreCase) then info.ArgumentList.Add(Assembly.GetExecutingAssembly().Location)
        info.ArgumentList.Add("observe-internal")
        info.ArgumentList.Add(path)
        info.ArgumentList.Add(privateDirectory)
        for key in ["NODE_OPTIONS"; "NODE_PATH"; "PLAYWRIGHT_NODEJS_PATH"; "PLAYWRIGHT_DRIVER_SEARCH_PATH"; "DOTNET_STARTUP_HOOKS"; "DOTNET_ADDITIONAL_DEPS"; "DOTNET_SHARED_STORE"; "LD_PRELOAD"; "LD_LIBRARY_PATH"; "LD_AUDIT"] do info.Environment.Remove(key) |> ignore
        for key in ["TMP"; "TEMP"; "TMPDIR"] do info.Environment[key] <- privateDirectory
        runBounded info 30000
    finally
        Directory.Delete(privateDirectory, true)

[<EntryPoint>]
let main args =
    try
        match args with
        | [| "observe-browser"; path |] ->
            Console.Write(boundedObserve path)
            0
        | [| "observe-internal"; path; privateDirectory |] ->
            if Console.ReadLine() <> "start" then invalidArg "worker" "Missing start signal"
            Console.Write(observe path privateDirectory |> fun work -> work.GetAwaiter().GetResult())
            0
        | _ -> invalidArg "args" "Invalid operation"
    with _ ->
        Console.Error.Write("invalid-input\n")
        1
