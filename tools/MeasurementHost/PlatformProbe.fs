namespace MeasurementHost

open System
open System.IO
open System.Threading
open System.Threading.Tasks
open System.Runtime.InteropServices
open Microsoft.Win32.SafeHandles

module private Native =
    [<DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)>]
    extern SafeFileHandle CreateFileW(string path, uint32 access, uint32 share, nativeint security, uint32 creation, uint32 flags, nativeint templateHandle)
    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, byte& information, uint32 size)
    [<DllImport("kernel32.dll")>]
    extern nativeint GetCurrentProcess()
    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern bool DuplicateHandle(nativeint sourceProcess, SafeFileHandle source, nativeint targetProcess, nativeint& target, uint32 access, bool inheritHandle, uint32 options)

module private JobNative =
    [<Struct; StructLayout(LayoutKind.Sequential)>]
    type BasicLimit =
        val mutable PerProcessUserTimeLimit: int64
        val mutable PerJobUserTimeLimit: int64
        val mutable LimitFlags: uint32
        val mutable MinimumWorkingSetSize: unativeint
        val mutable MaximumWorkingSetSize: unativeint
        val mutable ActiveProcessLimit: uint32
        val mutable Affinity: unativeint
        val mutable PriorityClass: uint32
        val mutable SchedulingClass: uint32
    [<Struct; StructLayout(LayoutKind.Sequential)>]
    type IoCounters =
        val mutable ReadOperations: uint64
        val mutable WriteOperations: uint64
        val mutable OtherOperations: uint64
        val mutable ReadBytes: uint64
        val mutable WriteBytes: uint64
        val mutable OtherBytes: uint64
    [<Struct; StructLayout(LayoutKind.Sequential)>]
    type ExtendedLimit =
        val mutable Basic: BasicLimit
        val mutable Io: IoCounters
        val mutable ProcessMemoryLimit: unativeint
        val mutable JobMemoryLimit: unativeint
        val mutable PeakProcessMemoryUsed: unativeint
        val mutable PeakJobMemoryUsed: unativeint
    [<Struct; StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)>]
    type StartupInfoEx =
        val mutable cb: int
        val mutable lpReserved: nativeint
        val mutable lpDesktop: nativeint
        val mutable lpTitle: nativeint
        val mutable dwX: int
        val mutable dwY: int
        val mutable dwXSize: int
        val mutable dwYSize: int
        val mutable dwXCountChars: int
        val mutable dwYCountChars: int
        val mutable dwFillAttribute: int
        val mutable dwFlags: uint32
        val mutable wShowWindow: int16
        val mutable cbReserved2: int16
        val mutable lpReserved2: nativeint
        val mutable hStdInput: nativeint
        val mutable hStdOutput: nativeint
        val mutable hStdError: nativeint
        val mutable lpAttributeList: nativeint
    [<Struct; StructLayout(LayoutKind.Sequential)>]
    type ProcessInformation =
        val mutable hProcess: nativeint
        val mutable hThread: nativeint
        val mutable dwProcessId: int
        val mutable dwThreadId: int

    [<DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)>]
    extern SafeFileHandle CreateJobObjectW(nativeint attributes, string name)
    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern bool SetInformationJobObject(SafeFileHandle job, int informationClass, ExtendedLimit& information, int length)
    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern bool QueryInformationJobObject(SafeFileHandle job, int informationClass, nativeint information, int length, nativeint returned)
    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern bool TerminateJobObject(SafeFileHandle job, uint32 exitCode)
    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern bool IsProcessInJob(nativeint processHandle, nativeint job, bool& result)
    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern bool InitializeProcThreadAttributeList(nativeint list, int count, int flags, nativeint& size)
    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern bool UpdateProcThreadAttribute(nativeint list, uint32 flags, nativeint attribute, nativeint value, nativeint size, nativeint previous, nativeint returnSize)
    [<DllImport("kernel32.dll")>]
    extern void DeleteProcThreadAttributeList(nativeint list)
    [<DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)>]
    extern bool CreateProcessW(string application, System.Text.StringBuilder commandLine, nativeint processAttributes, nativeint threadAttributes, bool inheritHandles, uint32 flags, nativeint environment, string directory, StartupInfoEx& startup, ProcessInformation& information)
    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern bool TerminateProcess(nativeint processHandle, uint32 exitCode)
    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern bool CloseHandle(nativeint handle)

    let fail () = raise (System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()))

    /// Starts a console process without inherited handles; with a job it is assigned at creation.
    let start (application: string) (commandLine: string) (job: SafeFileHandle option) =
        let mutable startup = StartupInfoEx()
        let mutable attributes = 0n
        let mutable jobList = 0n
        let mutable initialized = false
        try
            match job with
            | Some handle ->
                let mutable size = 0n
                InitializeProcThreadAttributeList(0n, 1, 0, &size) |> ignore
                attributes <- Marshal.AllocHGlobal(size)
                if not (InitializeProcThreadAttributeList(attributes, 1, 0, &size)) then fail ()
                initialized <- true
                jobList <- Marshal.AllocHGlobal(IntPtr.Size)
                Marshal.WriteIntPtr(jobList, handle.DangerousGetHandle())
                if not (UpdateProcThreadAttribute(attributes, 0u, 0x2000Dn, jobList, nativeint IntPtr.Size, 0n, 0n)) then fail ()
                startup.lpAttributeList <- attributes
                startup.cb <- Marshal.SizeOf<StartupInfoEx>()
            | None -> startup.cb <- Marshal.SizeOf<StartupInfoEx>() - IntPtr.Size
            let flags = 0x08000000u ||| (if job.IsSome then 0x80000u else 0u)
            let mutable information = ProcessInformation()
            if not (CreateProcessW(application, System.Text.StringBuilder(commandLine), 0n, 0n, false, flags, 0n, Environment.SystemDirectory, &startup, &information)) then fail ()
            CloseHandle(information.hThread) |> ignore
            information.hProcess, information.dwProcessId
        finally
            if initialized then DeleteProcThreadAttributeList(attributes)
            if attributes <> 0n then Marshal.FreeHGlobal(attributes)
            if jobList <> 0n then Marshal.FreeHGlobal(jobList)

    let jobProcessIds (job: SafeFileHandle) =
        let capacity = 32
        let size = 8 + capacity * IntPtr.Size
        let buffer = Marshal.AllocHGlobal(size)
        try
            if not (QueryInformationJobObject(job, 3, buffer, size, 0n)) then fail ()
            let count = Marshal.ReadInt32(buffer, 4)
            [| for index in 0 .. count - 1 -> int (Marshal.ReadIntPtr(buffer, 8 + index * IntPtr.Size)) |]
        finally Marshal.FreeHGlobal(buffer)

module private PublishNative =
    [<DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)>]
    extern bool MoveFileExW(string existing, string destination, uint32 flags)
    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern bool FlushFileBuffers(SafeFileHandle handle)
    [<DllImport("libc", SetLastError = true, EntryPoint = "renameat2")>]
    extern int renameat2(int olddir, string oldpath, int newdir, string newpath, uint32 flags)
    [<DllImport("libc", SetLastError = true, EntryPoint = "fsync")>]
    extern int fsync(int fd)
    [<DllImport("libc", SetLastError = true, EntryPoint = "open")>]
    extern int openPath(string path, int flags)
    [<DllImport("libc", SetLastError = true, EntryPoint = "close")>]
    extern int closeDescriptor(int fd)

    /// Deterministic payload so the observer can tell a complete file from any other content.
    let payload (seed: int) (size: int) = Array.init size (fun index -> byte ((index * 31 + seed * 7) % 251))

/// Isolated experiments only; these observations do not authorize a host.
type PlatformProbe =
    static member ShouldRunPublishLockExperiment(windows: bool, optedIn: bool, ci: bool) =
        windows && optedIn && not ci

    /// Attempt every cleanup action and report all failures to the caller.
    static member RunExperimentCleanup(actions: Action array) =
        let failures = ResizeArray<Exception>()
        for action in actions do
            try action.Invoke() with error -> failures.Add(error)
        if failures.Count > 0 then raise (AggregateException(failures))

    /// Always close the process handle, including when termination fails.
    static member DisposeExperimentProcess(terminate: Action, close: Action) =
        try terminate.Invoke() finally close.Invoke()

    /// Preserve the directory when any process could not be confirmed stopped.
    static member CleanupExperimentScope(actions: Action array, deleteRoot: Action) =
        PlatformProbe.RunExperimentCleanup(actions)
        deleteRoot.Invoke()

    /// A timeout is reported only after the reader has actually stopped.
    static member StopExperimentReader(cancellation: CancellationTokenSource, reader: Task, timeout: TimeSpan) =
        try cancellation.Cancel()
        finally
            if not (reader.Wait(timeout)) then
                try reader.GetAwaiter().GetResult()
                finally raise (TimeoutException("destination reader did not stop in time"))

    static member PublishSourcesMatch(expected: byte array array, actual: byte array array) =
        expected.Length = actual.Length && Array.forall2 (=) expected actual

    static member PublishWinnerMatches(expected: byte array array, outcomes: bool array, destination: byte array) =
        if expected.Length <> outcomes.Length then false
        else
            let winners = outcomes |> Array.indexed |> Array.filter snd
            winners.Length = 1 && expected[fst winners[0]] = destination

    /// Refuses a publish round unless both sources sit in the destination directory, were completely
    /// written and flushed, the destination was absent before release and the contenders are separate processes.
    static member ValidatePublishRound(sameDirectory: bool, sourcesComplete: bool, destinationAbsent: bool, contendersDistinct: bool) =
        if not sameDirectory then raise (InvalidOperationException("publish sources are not in the destination directory"))
        if not sourcesComplete then raise (InvalidOperationException("publish sources were not completely written and flushed"))
        if not destinationAbsent then raise (InvalidOperationException("publish destination existed before release"))
        if not contendersDistinct then raise (InvalidOperationException("publish contenders are not separate processes"))

    /// Refuses a lock round unless the lock file existed before acquisition and another live process reported holding it.
    static member ValidateLockRound(fileExisted: bool, holderSeparate: bool, holderReported: bool, holderAlive: bool) =
        if not fileExisted then raise (InvalidOperationException("lock file did not exist before acquisition"))
        if not holderSeparate then raise (InvalidOperationException("lock holder is not a separate process"))
        if not holderReported then raise (InvalidOperationException("lock holder did not report the lock"))
        if not holderAlive then raise (InvalidOperationException("lock holder was not alive at the attempt"))

    static member PublishPayload(seed: int, size: int) = PublishNative.payload seed size

    /// Same-volume rename that never replaces an existing destination and never falls back to copying.
    static member NoReplaceMove(source: string, destination: string) : bool * int =
        if OperatingSystem.IsWindows() then
            // Flags 0: no MOVEFILE_REPLACE_EXISTING and no MOVEFILE_COPY_ALLOWED.
            let moved = PublishNative.MoveFileExW(source, destination, 0u)
            moved, (if moved then 0 else Marshal.GetLastPInvokeError())
        elif OperatingSystem.IsLinux() then
            // AT_FDCWD with RENAME_NOREPLACE.
            let result = PublishNative.renameat2(-100, source, -100, destination, 1u)
            result = 0, (if result = 0 then 0 else Marshal.GetLastPInvokeError())
        else raise (PlatformNotSupportedException())

    /// Calls the native flush primitives on a new file, a read-only handle and the directory, and reports each result.
    static member ObserveFlush(directory: string) : string array =
        let file = Path.Combine(directory, "flush.probe")
        let lines = ResizeArray<string>()
        if OperatingSystem.IsWindows() then
            let flush label (handle: SafeFileHandle) =
                if handle.IsInvalid then lines.Add(sprintf "%s open=false error=%d" label (Marshal.GetLastPInvokeError()))
                else
                    let flushed = PublishNative.FlushFileBuffers(handle)
                    lines.Add(sprintf "%s open=true flush=%b error=%d" label flushed (if flushed then 0 else Marshal.GetLastPInvokeError()))
            do
                use stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None)
                stream.Write(PublishNative.payload 0 4096, 0, 4096)
                flush "FlushFileBuffers file-write-handle" stream.SafeFileHandle
            do
                use readOnly = Native.CreateFileW(file, 0x80000000u, 7u, 0n, 3u, 0u, 0n)
                flush "FlushFileBuffers file-read-only-handle" readOnly
            do
                use writable = Native.CreateFileW(directory, 0x40000000u, 7u, 0n, 3u, 0x02000000u, 0n)
                flush "FlushFileBuffers directory-write-handle" writable
            do
                use readable = Native.CreateFileW(directory, 0x80000000u, 7u, 0n, 3u, 0x02000000u, 0n)
                flush "FlushFileBuffers directory-read-handle" readable
        elif OperatingSystem.IsLinux() then
            let sync label (descriptor: int) =
                if descriptor < 0 then lines.Add(sprintf "%s open=false errno=%d" label (Marshal.GetLastPInvokeError()))
                else
                    let result = PublishNative.fsync(descriptor)
                    lines.Add(sprintf "%s open=true fsync=%d errno=%d" label result (if result = 0 then 0 else Marshal.GetLastPInvokeError()))
            let openSync label path flags =
                let descriptor = PublishNative.openPath(path, flags)
                try sync label descriptor finally if descriptor >= 0 then PublishNative.closeDescriptor(descriptor) |> ignore
            do
                use stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None)
                stream.Write(PublishNative.payload 0 4096, 0, 4096)
                sync "fsync file-write-descriptor" (int (stream.SafeFileHandle.DangerousGetHandle()))
            // O_RDONLY, O_RDONLY|O_DIRECTORY and O_WRONLY|O_DIRECTORY on x86-64 Linux.
            openSync "fsync file-read-only-descriptor" file 0
            openSync "fsync directory-read-descriptor" directory 0x10000
            openSync "fsync directory-write-descriptor" directory 0x10001
        else raise (PlatformNotSupportedException())
        File.Delete(file)
        lines.ToArray()

    /// Runs in a disposable contender process. Commands arrive on standard input, one per line:
    /// `prepare <round> <size> <seed>` writes and flushes a temporary file next to the destination,
    /// `go <round> <timestamp> <name>` spins until the shared monotonic timestamp and then publishes without replacement,
    /// `partial <round> <size> <seed>` writes and flushes half of a temporary file and waits to be killed, `quit` ends.
    static member RunPublishContender(directory: string, label: string) =
        Console.Out.WriteLine(sprintf "contender pid=%d frequency=%d" Environment.ProcessId Diagnostics.Stopwatch.Frequency)
        Console.Out.Flush()
        let temporary round = Path.Combine(directory, sprintf "%s.%s.tmp" label round)
        let write (path: string) (bytes: byte array) count =
            use stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)
            stream.Write(bytes, 0, count)
            // FileStream.Flush(true) calls FlushFileBuffers on Windows and fsync on Linux.
            stream.Flush(true)
            stream.Length
        let mutable running = true
        while running do
            let line = Console.In.ReadLine()
            let fields = if isNull line then [| "quit" |] else line.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            match fields with
            | [| "prepare"; round; size; seed |] ->
                let path = temporary round
                let length = write path (PublishNative.payload (int seed) (int size)) (int size)
                Console.Out.WriteLine(sprintf "ready %s %s %d" round (Path.GetFileName(path)) length)
            | [| "go"; round; target; name |] ->
                let release = int64 target
                while Diagnostics.Stopwatch.GetTimestamp() < release do Thread.SpinWait(20)
                let started = Diagnostics.Stopwatch.GetTimestamp()
                let moved, error = PlatformProbe.NoReplaceMove(temporary round, Path.Combine(directory, name))
                let finished = Diagnostics.Stopwatch.GetTimestamp()
                Console.Out.WriteLine(sprintf "moved %s %b %d %d %d" round moved error started finished)
            | [| "partial"; round; size; seed |] ->
                let path = temporary round
                let length = write path (PublishNative.payload (int seed) (int size)) (int size / 2)
                Console.Out.WriteLine(sprintf "partial %s %s %d" round (Path.GetFileName(path)) length)
                Console.Out.Flush()
                Thread.Sleep(Timeout.Infinite)
            | _ -> running <- false
            Console.Out.Flush()

    static member ValidateGuardCreateFailure(invalid: bool, errorCode: int) =
        if not invalid then raise (InvalidOperationException("guard recreation unexpectedly succeeded"))
        if errorCode <> 5 then raise (System.ComponentModel.Win32Exception(errorCode))

    static member ObserveGuardDeletion(path: string) =
        if not (OperatingSystem.IsWindows()) then raise (PlatformNotSupportedException())
        use guard = Native.CreateFileW(path, 0x40010000u, 0u, 0n, 1u, 0u, 0n)
        if guard.IsInvalid then raise (System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()))
        let mutable duplicate = 0n
        let current = Native.GetCurrentProcess()
        if not (Native.DuplicateHandle(current, guard, current, &duplicate, 0u, false, 2u)) then
            raise (System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()))
        use other = new SafeFileHandle(duplicate, true)
        let mutable disposition = 1uy
        let requested = Native.SetFileInformationByHandle(guard, 4, &disposition, 1u)
        if not requested then raise (System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()))
        guard.Dispose()
        use contender = Native.CreateFileW(path, 0x40000000u, 0u, 0n, 1u, 0u, 0n)
        let errorCode = Marshal.GetLastPInvokeError()
        PlatformProbe.ValidateGuardCreateFailure(contender.IsInvalid, errorCode)
        other.Dispose()
        let absent = not (File.Exists(path))
        use recreated = Native.CreateFileW(path, 0x40000000u, 0u, 0n, 1u, 0u, 0n)
        [| requested; true; absent && not recreated.IsInvalid |]

    /// Refuses a Job fixture unless the parent is in no job, the child was assigned at creation,
    /// the control is in no job and the child's descendant was observed in the job.
    static member ValidateJobFixture(parentInAnyJob: bool, childInJob: bool, controlInJob: bool, controlInAnyJob: bool, descendantInJob: bool) =
        if parentInAnyJob then raise (InvalidOperationException("parent process is inside an outer job"))
        if not childInJob then raise (InvalidOperationException("job child was not assigned at creation"))
        if controlInJob then raise (InvalidOperationException("control process is inside the job"))
        if controlInAnyJob then raise (InvalidOperationException("control process is inside an outer job"))
        if not descendantInJob then raise (InvalidOperationException("job descendant was not observed"))

    /// Runs in a disposable parent process: creates a named job, a child assigned at creation that
    /// starts a descendant, and a control outside the job; reports them and then waits to be killed.
    static member RunJobParent(jobName: string, killOnClose: bool) =
        if not (OperatingSystem.IsWindows()) then raise (PlatformNotSupportedException())
        let mutable parentInJob = false
        if not (JobNative.IsProcessInJob(Native.GetCurrentProcess(), 0n, &parentInJob)) then JobNative.fail ()
        let job = JobNative.CreateJobObjectW(0n, jobName)
        if job.IsInvalid then JobNative.fail ()
        if killOnClose then
            let mutable basic = JobNative.BasicLimit()
            basic.LimitFlags <- 0x2000u
            let mutable limits = JobNative.ExtendedLimit()
            limits.Basic <- basic
            if not (JobNative.SetInformationJobObject(job, 9, &limits, Marshal.SizeOf<JobNative.ExtendedLimit>())) then JobNative.fail ()
        let system = Environment.SystemDirectory
        let ping = Path.Combine(system, "PING.EXE")
        let shell = Path.Combine(system, "cmd.exe")
        let child, _ = JobNative.start shell (sprintf "\"%s\" /d /c %s -n 600 127.0.0.1" shell ping) (Some job)
        let mutable control = 0n
        let mutable controlId = 0
        try
            let handle, pid = JobNative.start ping (sprintf "\"%s\" -n 600 127.0.0.1" ping) None
            control <- handle
            controlId <- pid
            let mutable childInJob = false
            let mutable controlInJob = true
            let mutable controlInAnyJob = false
            if not (JobNative.IsProcessInJob(child, job.DangerousGetHandle(), &childInJob)) then JobNative.fail ()
            if not (JobNative.IsProcessInJob(control, job.DangerousGetHandle(), &controlInJob)) then JobNative.fail ()
            if not (JobNative.IsProcessInJob(control, 0n, &controlInAnyJob)) then JobNative.fail ()
            let deadline = Diagnostics.Stopwatch.StartNew()
            // A console child can bring conhost into the job, so the descendant is matched by image name.
            let snapshot () =
                JobNative.jobProcessIds job
                |> Array.map (fun pid ->
                    let name = try (using (Diagnostics.Process.GetProcessById(pid)) (fun p -> p.ProcessName)) with :? ArgumentException | :? InvalidOperationException -> "exited"
                    pid, name)
            let hasDescendant (entries: (int * string) array) = entries |> Array.exists (fun (_, name) -> String.Equals(name, "PING", StringComparison.OrdinalIgnoreCase))
            let mutable entries = snapshot ()
            while not (hasDescendant entries) && deadline.ElapsedMilliseconds < 10000L do
                Thread.Sleep(50)
                entries <- snapshot ()
            PlatformProbe.ValidateJobFixture(parentInJob, childInJob, controlInJob, controlInAnyJob, hasDescendant entries)
            let pids = entries |> Array.map (fun (pid, name) -> sprintf "%d:%s" pid name)
            Console.Out.WriteLine(sprintf "ready parent=%d ambientInJob=%b controlInAnyJob=%b jobPids=%s control=%d" Environment.ProcessId parentInJob controlInAnyJob (String.Join(",", pids)) controlId)
            Console.Out.Flush()
        with _ ->
            JobNative.TerminateJobObject(job, 1u) |> ignore
            if control <> 0n then JobNative.TerminateProcess(control, 1u) |> ignore
            reraise ()
        Thread.Sleep(Timeout.Infinite)
        // Keeps the job handle reachable while the parent waits; finalizing it would close the job early.
        GC.KeepAlive(job)

    static member RaceExclusiveCreate(path: string) =
        use gate = new Barrier(2)
        let attempt () =
            if not (gate.SignalAndWait(TimeSpan.FromSeconds(10.0))) then
                failwith "bootstrap rendezvous timed out"
            try
                use _file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)
                true
            with :? IOException when File.Exists(path) -> false
        let first = Task.Run(Func<bool>(attempt))
        let second = Task.Run(Func<bool>(attempt))
        if not (Task.WaitAll([| first :> Task; second :> Task |], TimeSpan.FromSeconds(15.0))) then
            failwith "bootstrap contenders timed out"
        [| first.Result; second.Result |] |> Array.filter id |> Array.length
