// GH-51 group process runner (ADR 0005). Runs one command in a dedicated Windows job object,
// enforces the time and output limits, and reports whether the job drained before returning.
// Protocol 1: JSON lines on stdout. "processes" events while running, one "result" line at the end.
// Closing stdin (the controller pipe) terminates the job. If this runner dies, the job closes
// with JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE and Windows terminates its processes.
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

static class Native
{
    public const int JobObjectBasicAccountingInformation = 1, JobObjectBasicProcessIdList = 3, JobObjectExtendedLimitInformation = 9;
    public const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;
    public const uint EXTENDED_STARTUPINFO_PRESENT = 0x80000, CREATE_NO_WINDOW = 0x08000000, STARTF_USESTDHANDLES = 0x100;
    public static readonly IntPtr PROC_THREAD_ATTRIBUTE_HANDLE_LIST = 0x20002, PROC_THREAD_ATTRIBUTE_JOB_LIST = 0x2000D;
    public const uint WAIT_OBJECT_0 = 0, WAIT_TIMEOUT = 0x102;

    [StructLayout(LayoutKind.Sequential)]
    public struct SECURITY_ATTRIBUTES { public int nLength; public IntPtr lpSecurityDescriptor; public int bInheritHandle; }
    [StructLayout(LayoutKind.Sequential)]
    public struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit; public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize; public uint ActiveProcessLimit;
        public UIntPtr Affinity; public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct IO_COUNTERS { public ulong R, W, O, RB, WB, OB; }
    [StructLayout(LayoutKind.Sequential)]
    public struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION Basic; public IO_COUNTERS Io;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct JOBOBJECT_BASIC_ACCOUNTING_INFORMATION
    {
        public long TotalUserTime, TotalKernelTime, ThisPeriodTotalUserTime, ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount, TotalProcesses, ActiveProcesses, TotalTerminatedProcesses;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct STARTUPINFO
    {
        public int cb; public IntPtr lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute; public uint dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct STARTUPINFOEX { public STARTUPINFO StartupInfo; public IntPtr lpAttributeList; }
    [StructLayout(LayoutKind.Sequential)]
    public struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] public static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);
    [DllImport("kernel32", SetLastError = true)] public static extern bool SetInformationJobObject(SafeHandle job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int length);
    [DllImport("kernel32", SetLastError = true)] public static extern bool QueryInformationJobObject(SafeHandle job, int infoClass, out JOBOBJECT_BASIC_ACCOUNTING_INFORMATION info, int length, IntPtr returned);
    [DllImport("kernel32", SetLastError = true)] public static extern bool QueryInformationJobObject(SafeHandle job, int infoClass, IntPtr info, int length, IntPtr returned);
    [DllImport("kernel32", SetLastError = true)] public static extern bool TerminateJobObject(SafeHandle job, uint exitCode);
    [DllImport("kernel32", SetLastError = true)] public static extern bool IsProcessInJob(IntPtr process, SafeHandle? job, out bool result);
    [DllImport("kernel32", SetLastError = true)] public static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);
    [DllImport("kernel32")] public static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32", SetLastError = true)] public static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, ref SECURITY_ATTRIBUTES attributes, int size);
    [DllImport("kernel32", SetLastError = true)] public static extern bool SetHandleInformation(SafeHandle handle, uint mask, uint flags);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] public static extern SafeFileHandle CreateFileW(string name, uint access, uint share, ref SECURITY_ATTRIBUTES attributes, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32", SetLastError = true)] public static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
    [DllImport("kernel32", SetLastError = true)] public static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returnSize);
    [DllImport("kernel32")] public static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool CreateProcessW(string? application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, IntPtr environment, string? directory, ref STARTUPINFOEX startup, out PROCESS_INFORMATION info);
    [DllImport("kernel32", SetLastError = true)] public static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32", SetLastError = true)] public static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);
    [DllImport("kernel32", SetLastError = true)] public static extern bool TerminateProcess(IntPtr process, uint exitCode);
    [DllImport("kernel32", SetLastError = true)] public static extern bool CloseHandle(IntPtr handle);
}

sealed class Capture
{
    readonly int max;
    readonly MemoryStream kept = new();
    public volatile bool Truncated;
    public readonly Thread Thread;
    public Capture(SafeFileHandle read, int max)
    {
        this.max = max;
        Thread = new Thread(() =>
        {
            using var stream = new FileStream(read, FileAccess.Read, 4096, false);
            var buffer = new byte[4096];
            int count;
            try
            {
                while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    lock (kept)
                    {
                        int room = Math.Max(0, max - (int)kept.Length);
                        kept.Write(buffer, 0, Math.Min(room, count));
                        if (count > room) Truncated = true;
                    }
                }
            }
            catch (IOException) { }
        }) { IsBackground = true };
        Thread.Start();
    }
    public byte[] Bytes() { lock (kept) return kept.ToArray(); }
}

static class Runner
{
    static readonly object Gate = new();
    const int LingerGraceMs = 2000;

    static void Emit(Action<Utf8JsonWriter> body)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer)) { writer.WriteStartObject(); body(writer); writer.WriteEndObject(); }
        lock (Gate)
        {
            var stdout = Console.OpenStandardOutput();
            stdout.Write(buffer.ToArray());
            stdout.WriteByte((byte)'\n');
            stdout.Flush();
        }
    }

    static void Fail(string status, string error)
    {
        Emit(w => { w.WriteString("event", "result"); w.WriteNumber("protocol", 1); w.WriteString("status", status); w.WriteString("error", error); w.WriteString("treeCleanup", "not-started"); });
    }

    // CommandLineToArgvW quoting so the child sees the same argument array.
    static string Quote(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0) return arg;
        var sb = new StringBuilder("\"");
        for (int i = 0; i < arg.Length; i++)
        {
            int slashes = 0;
            while (i < arg.Length && arg[i] == '\\') { slashes++; i++; }
            if (i == arg.Length) { sb.Append('\\', slashes * 2); break; }
            if (arg[i] == '"') sb.Append('\\', slashes * 2 + 1).Append('"');
            else sb.Append('\\', slashes).Append(arg[i]);
        }
        return sb.Append('"').ToString();
    }

    static Native.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION Accounting(SafeHandle job)
    {
        if (!Native.QueryInformationJobObject(job, Native.JobObjectBasicAccountingInformation, out Native.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION info,
            Marshal.SizeOf<Native.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION>(), IntPtr.Zero)) throw new Win32Exception();
        return info;
    }

    static uint Active(SafeHandle job) => Accounting(job).ActiveProcesses;

    static IEnumerable<long> ProcessIds(SafeHandle job)
    {
        const int capacity = 4096;
        int size = 2 * sizeof(uint) + capacity * IntPtr.Size;
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!Native.QueryInformationJobObject(job, Native.JobObjectBasicProcessIdList, buffer, size, IntPtr.Zero)) throw new Win32Exception();
            int count = Marshal.ReadInt32(buffer, sizeof(uint));
            var ids = new long[count];
            for (int i = 0; i < count; i++) ids[i] = Marshal.ReadIntPtr(buffer, 2 * sizeof(uint) + i * IntPtr.Size).ToInt64();
            return ids;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    // Batch files run through cmd.exe, which does not honour CommandLineToArgvW quoting, so arguments
    // could become commands. Windows normalizes a path (trailing dots and spaces, "." and ".." segments,
    // "/" separators) before it decides how to run it, so the check applies to a path that is already in
    // that normal form: a local drive path ending in ".exe", with "\" separators only, no stream suffix and no
    // empty, "." or "..", or dot- or space-ending segment. The check is lexical; Path.GetFullPath is not used
    // because it also expands 8.3 short names (RUNNER~1), which are valid. The same string is then passed
    // to CreateProcessW.
    static string? CommandError(string file)
    {
        if (file.Length < 4 || !char.IsAsciiLetter(file[0]) || file[1] != ':' || file[2] != '\\')
            return "the executable must be a local drive path such as C:\\dir\\tool.exe";
        if (file.IndexOf(':', 2) >= 0) return "a colon after the drive (stream syntax) is not accepted";
        if (file.Any(c => c < ' ' || c == '/' || c is '"' or '*' or '?' or '<' or '>' or '|'))
            return "the executable path contains characters that are not accepted";
        if (file[3..].Split('\\').Any(segment => segment.Length == 0 || segment.EndsWith('.') || segment.EndsWith(' ')))
            return "the executable path must not contain empty, dot or space-ending segments";
        if (!file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return "only .exe files are accepted";
        return null;
    }

    static int Main(string[] argv)
    {
        const string usage = "usage: Gh51JobRunner --timeout-ms N(1-600000) --max-bytes N(1-16777216) --cwd DIR -- FILE [ARGS...]";
        int separator = Array.IndexOf(argv, "--");
        int timeoutMs = 0, maxBytes = 0; string? cwd = null;
        var given = new HashSet<string>();
        bool valid = separator >= 0 && separator % 2 == 0 && separator + 1 < argv.Length;
        for (int i = 0; valid && i < separator; i += 2)
        {
            string name = argv[i], value = argv[i + 1];
            valid = given.Add(name) && name switch
            {
                "--timeout-ms" => int.TryParse(value, out timeoutMs) && timeoutMs is >= 1 and <= 600000,
                "--max-bytes" => int.TryParse(value, out maxBytes) && maxBytes is >= 1 and <= 16777216,
                "--cwd" => (cwd = value).Length > 0,
                _ => false,
            };
        }
        if (!valid || given.Count != 3)
        {
            Fail("usage-error", usage);
            return 2;
        }
        string? commandError = CommandError(argv[separator + 1]);
        if (commandError != null)
        {
            Fail("usage-error", commandError);
            return 2;
        }
        if (!OperatingSystem.IsWindowsVersionAtLeast(10))
        {
            Fail("isolation-unsupported", "PROC_THREAD_ATTRIBUTE_JOB_LIST requires Windows 10 or later");
            return 2;
        }
        try { return Run(argv[(separator + 1)..], timeoutMs, maxBytes, cwd!); }
        catch (Exception error)
        {
            // Failures before the child was created reach here. After creation Supervise reports its own errors;
            // only a failure to write that report (stdout already broken) can also land here, and then the
            // controller sees no result line and treats cleanup as unverified.
            Fail("runner-error", error.Message);
            return 2;
        }
    }

    static int Run(string[] command, int timeoutMs, int maxBytes, string cwd)
    {
        Native.IsProcessInJob(Native.GetCurrentProcess(), IntPtr.Zero, out bool runnerInJob);
        using var job = Native.CreateJobObjectW(IntPtr.Zero, null);
        if (job.IsInvalid) throw new Win32Exception();
        // No breakaway flags: descendants stay in this job. Closing the last handle kills the job.
        var limits = new Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        limits.Basic.LimitFlags = Native.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        if (!Native.SetInformationJobObject(job, Native.JobObjectExtendedLimitInformation, ref limits, Marshal.SizeOf(limits))) throw new Win32Exception();

        var inherit = new Native.SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<Native.SECURITY_ATTRIBUTES>(), bInheritHandle = 1 };
        SafeFileHandle? outRead = null, outWrite = null, errRead = null, errWrite = null, nul = null;
        IntPtr attributes = IntPtr.Zero, jobList = IntPtr.Zero, handleList = IntPtr.Zero;
        bool attributesReady = false, created = false;
        int createError = 0;
        Native.PROCESS_INFORMATION process = default;
        try
        {
            if (!Native.CreatePipe(out outRead, out outWrite, ref inherit, 0)) throw new Win32Exception();
            if (!Native.CreatePipe(out errRead, out errWrite, ref inherit, 0)) throw new Win32Exception();
            if (!Native.SetHandleInformation(outRead, 1, 0) || !Native.SetHandleInformation(errRead, 1, 0)) throw new Win32Exception();
            nul = Native.CreateFileW("NUL", 0x80000000, 3, ref inherit, 3, 0, IntPtr.Zero);
            if (nul.IsInvalid) throw new Win32Exception();
            IntPtr size = IntPtr.Zero;
            Native.InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref size);
            attributes = Marshal.AllocHGlobal(size);
            jobList = Marshal.AllocHGlobal(IntPtr.Size);
            handleList = Marshal.AllocHGlobal(3 * IntPtr.Size);
            if (!Native.InitializeProcThreadAttributeList(attributes, 2, 0, ref size)) throw new Win32Exception();
            attributesReady = true;
            Marshal.WriteIntPtr(jobList, job.DangerousGetHandle());
            Marshal.WriteIntPtr(handleList, 0, nul.DangerousGetHandle());
            Marshal.WriteIntPtr(handleList, IntPtr.Size, outWrite.DangerousGetHandle());
            Marshal.WriteIntPtr(handleList, 2 * IntPtr.Size, errWrite.DangerousGetHandle());
            if (!Native.UpdateProcThreadAttribute(attributes, 0, Native.PROC_THREAD_ATTRIBUTE_JOB_LIST, jobList, IntPtr.Size, IntPtr.Zero, IntPtr.Zero) ||
                !Native.UpdateProcThreadAttribute(attributes, 0, Native.PROC_THREAD_ATTRIBUTE_HANDLE_LIST, handleList, 3 * IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception();
            var startup = new Native.STARTUPINFOEX { lpAttributeList = attributes };
            startup.StartupInfo.cb = Marshal.SizeOf<Native.STARTUPINFOEX>();
            startup.StartupInfo.dwFlags = Native.STARTF_USESTDHANDLES;
            startup.StartupInfo.hStdInput = nul.DangerousGetHandle();
            startup.StartupInfo.hStdOutput = outWrite.DangerousGetHandle();
            startup.StartupInfo.hStdError = errWrite.DangerousGetHandle();
            var commandLine = new StringBuilder(string.Join(" ", command.Select(Quote)));
            // The application name is the fully qualified file, so no search path is involved.
            created = Native.CreateProcessW(command[0], commandLine, IntPtr.Zero, IntPtr.Zero, true,
                Native.EXTENDED_STARTUPINFO_PRESENT | Native.CREATE_NO_WINDOW, IntPtr.Zero, cwd, ref startup, out process);
            if (!created) createError = Marshal.GetLastWin32Error();
        }
        finally
        {
            if (attributesReady) Native.DeleteProcThreadAttributeList(attributes);
            if (attributes != IntPtr.Zero) Marshal.FreeHGlobal(attributes);
            if (jobList != IntPtr.Zero) Marshal.FreeHGlobal(jobList);
            if (handleList != IntPtr.Zero) Marshal.FreeHGlobal(handleList);
            outWrite?.Dispose();
            errWrite?.Dispose();
            nul?.Dispose();
            if (!created) { outRead?.Dispose(); errRead?.Dispose(); }
        }
        if (!created)
        {
            Emit(w =>
            {
                w.WriteString("event", "result"); w.WriteNumber("protocol", 1); w.WriteString("status", "spawn-error");
                w.WriteString("errorCode", $"win32:{createError}"); w.WriteString("error", new Win32Exception(createError).Message);
                w.WriteString("treeCleanup", "not-started"); w.WriteBoolean("runnerInJob", runnerInJob);
            });
            return 0;
        }
        Native.CloseHandle(process.hThread);
        try { return Supervise(job, process.hProcess, outRead!, errRead!, timeoutMs, maxBytes, runnerInJob); }
        catch (Exception error)
        {
            // The child has started. Terminate the job and report whether it drained; never "not-started".
            string cleanup = "unverified";
            try
            {
                Native.TerminateJobObject(job, 1);
                var drain = Stopwatch.StartNew();
                while (Active(job) > 0 && drain.ElapsedMilliseconds < 10000) Thread.Sleep(20);
                if (Active(job) == 0) cleanup = "confirmed";
            }
            catch (Exception) { }
            Emit(w =>
            {
                w.WriteString("event", "result"); w.WriteNumber("protocol", 1); w.WriteString("status", "runner-error");
                w.WriteString("error", error.Message); w.WriteString("treeCleanup", cleanup); w.WriteBoolean("runnerInJob", runnerInJob);
            });
            return 2;
        }
        finally { Native.CloseHandle(process.hProcess); }
    }

    static int Supervise(SafeFileHandle job, IntPtr hProcess, SafeFileHandle outRead, SafeFileHandle errRead, int timeoutMs, int maxBytes, bool runnerInJob)
    {
        var stdout = new Capture(outRead, maxBytes);
        var stderr = new Capture(errRead, maxBytes);
        if (!Native.IsProcessInJob(hProcess, job, out bool childInJob)) throw new Win32Exception();
        if (!childInJob)
        {
            // The root is outside the job, so the job cannot account for it or its descendants.
            Native.TerminateProcess(hProcess, 1);
            Native.WaitForSingleObject(hProcess, 5000);
            Emit(w =>
            {
                w.WriteString("event", "result"); w.WriteNumber("protocol", 1); w.WriteString("status", "isolation-failed");
                w.WriteString("error", "child process is not in the runner job"); w.WriteString("treeCleanup", "unverified"); w.WriteBoolean("runnerInJob", runnerInJob);
            });
            return 0;
        }

        bool controllerClosed = false;
        var control = new Thread(() =>
        {
            try { using var input = Console.OpenStandardInput(); var b = new byte[64]; while (input.Read(b, 0, b.Length) > 0) { } } catch (IOException) { }
            Volatile.Write(ref controllerClosed, true);
        }) { IsBackground = true };
        control.Start();

        // Polled IDs; processes that start and end between polls are only in totalProcesses.
        var seen = new SortedSet<long>();
        void Observe()
        {
            int before = seen.Count;
            foreach (var id in ProcessIds(job)) seen.Add(id);
            if (seen.Count != before) Emit(w => { w.WriteString("event", "processes"); w.WriteStartArray("ids"); foreach (var id in seen) w.WriteNumberValue(id); w.WriteEndArray(); });
        }

        var clock = Stopwatch.StartNew();
        string? forced = null;
        while (true)
        {
            uint wait = Native.WaitForSingleObject(hProcess, 25);
            Observe();
            if (wait == Native.WAIT_OBJECT_0) break;
            if (wait != Native.WAIT_TIMEOUT) throw new Win32Exception();
            if (clock.ElapsedMilliseconds >= timeoutMs) forced = "timeout";
            else if (stdout.Truncated || stderr.Truncated) forced = "output-limit";
            else if (Volatile.Read(ref controllerClosed)) forced = "controller-closed";
            if (forced != null)
            {
                Native.TerminateJobObject(job, 1);
                Native.WaitForSingleObject(hProcess, 5000);
                break;
            }
        }
        Observe();
        // A console host can outlive the root by a few milliseconds. Processes still active after
        // the grace period are lingering descendants: count them and terminate the job.
        uint lingering = 0;
        if (forced == null)
        {
            var grace = Stopwatch.StartNew();
            while (Active(job) > 0 && grace.ElapsedMilliseconds < LingerGraceMs) { Observe(); Thread.Sleep(20); }
            lingering = Active(job);
            if (lingering > 0) Native.TerminateJobObject(job, 1);
        }
        var drain = Stopwatch.StartNew();
        uint active;
        while ((active = Active(job)) > 0 && drain.ElapsedMilliseconds < 10000) Thread.Sleep(20);
        long drainMs = drain.ElapsedMilliseconds;
        uint totalProcesses = Accounting(job).TotalProcesses;
        stdout.Thread.Join(3000);
        stderr.Thread.Join(3000);
        if (forced == null && (stdout.Truncated || stderr.Truncated)) forced = "output-limit";
        if (!Native.GetExitCodeProcess(hProcess, out uint exitCode)) throw new Win32Exception();
        // A root that exits cleanly but leaves descendants broke the "close what you started" contract.
        string status = forced ?? (exitCode != 0 ? "exit-failed" : lingering > 0 ? "ok-lingering" : "ok");
        Emit(w =>
        {
            w.WriteString("event", "result"); w.WriteNumber("protocol", 1); w.WriteString("status", status);
            w.WriteNumber("exitCode", exitCode); w.WriteBoolean("runnerInJob", runnerInJob); w.WriteBoolean("childInJob", true);
            w.WriteString("treeCleanup", active == 0 ? "confirmed" : "unverified"); w.WriteNumber("activeProcesses", active);
            w.WriteNumber("drainMs", drainMs); w.WriteNumber("lingeringTerminated", lingering); w.WriteNumber("totalProcesses", totalProcesses);
            w.WriteStartArray("processIds"); foreach (var id in seen) w.WriteNumberValue(id); w.WriteEndArray();
            w.WriteString("stdoutBase64", Convert.ToBase64String(stdout.Bytes())); w.WriteBoolean("stdoutTruncated", stdout.Truncated);
            w.WriteString("stderrBase64", Convert.ToBase64String(stderr.Bytes())); w.WriteBoolean("stderrTruncated", stderr.Truncated);
        });
        return 0;
    }
}
