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

    static uint Active(SafeHandle job)
    {
        if (!Native.QueryInformationJobObject(job, Native.JobObjectBasicAccountingInformation, out Native.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION info,
            Marshal.SizeOf<Native.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION>(), IntPtr.Zero)) throw new Win32Exception();
        return info.ActiveProcesses;
    }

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

    static int Main(string[] argv)
    {
        int separator = Array.IndexOf(argv, "--");
        int timeoutMs = 0, maxBytes = 0; string? cwd = null;
        for (int i = 0; separator > 0 && i + 1 < separator; i += 2)
        {
            switch (argv[i])
            {
                case "--timeout-ms": int.TryParse(argv[i + 1], out timeoutMs); break;
                case "--max-bytes": int.TryParse(argv[i + 1], out maxBytes); break;
                case "--cwd": cwd = argv[i + 1]; break;
                default: timeoutMs = 0; break;
            }
        }
        if (separator < 0 || separator + 1 >= argv.Length || timeoutMs < 1 || maxBytes < 1 || string.IsNullOrEmpty(cwd))
        {
            Fail("usage-error", "usage: Gh51JobRunner --timeout-ms N --max-bytes N --cwd DIR -- FILE [ARGS...]");
            return 2;
        }
        if (!OperatingSystem.IsWindowsVersionAtLeast(10))
        {
            Fail("isolation-unsupported", "PROC_THREAD_ATTRIBUTE_JOB_LIST requires Windows 10 or later");
            return 2;
        }
        try { return Run(argv[(separator + 1)..], timeoutMs, maxBytes, cwd); }
        catch (Exception error)
        {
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
        if (!Native.CreatePipe(out var outRead, out var outWrite, ref inherit, 0)) throw new Win32Exception();
        if (!Native.CreatePipe(out var errRead, out var errWrite, ref inherit, 0)) throw new Win32Exception();
        Native.SetHandleInformation(outRead, 1, 0);
        Native.SetHandleInformation(errRead, 1, 0);
        using var nul = Native.CreateFileW("NUL", 0x80000000, 3, ref inherit, 3, 0, IntPtr.Zero);
        if (nul.IsInvalid) throw new Win32Exception();

        IntPtr size = IntPtr.Zero;
        Native.InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref size);
        IntPtr attributes = Marshal.AllocHGlobal(size);
        IntPtr jobList = Marshal.AllocHGlobal(IntPtr.Size);
        IntPtr handleList = Marshal.AllocHGlobal(3 * IntPtr.Size);
        Native.PROCESS_INFORMATION process;
        bool created;
        int createError = 0;
        try
        {
            if (!Native.InitializeProcThreadAttributeList(attributes, 2, 0, ref size)) throw new Win32Exception();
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
            created = Native.CreateProcessW(null, commandLine, IntPtr.Zero, IntPtr.Zero, true,
                Native.EXTENDED_STARTUPINFO_PRESENT | Native.CREATE_NO_WINDOW, IntPtr.Zero, cwd, ref startup, out process);
            if (!created) createError = Marshal.GetLastWin32Error();
        }
        finally
        {
            Native.DeleteProcThreadAttributeList(attributes);
            Marshal.FreeHGlobal(attributes);
            Marshal.FreeHGlobal(jobList);
            Marshal.FreeHGlobal(handleList);
            outWrite.Dispose();
            errWrite.Dispose();
        }
        if (!created)
        {
            outRead.Dispose();
            errRead.Dispose();
            Emit(w =>
            {
                w.WriteString("event", "result"); w.WriteNumber("protocol", 1); w.WriteString("status", "spawn-error");
                w.WriteString("errorCode", $"win32:{createError}"); w.WriteString("error", new Win32Exception(createError).Message);
                w.WriteString("treeCleanup", "not-started"); w.WriteBoolean("runnerInJob", runnerInJob);
            });
            return 0;
        }
        Native.CloseHandle(process.hThread);
        var stdout = new Capture(outRead, maxBytes);
        var stderr = new Capture(errRead, maxBytes);
        Native.IsProcessInJob(process.hProcess, job, out bool childInJob);
        if (!childInJob)
        {
            Native.TerminateProcess(process.hProcess, 1);
            Native.CloseHandle(process.hProcess);
            Fail("isolation-failed", "child process is not in the runner job");
            return 0;
        }

        bool controllerClosed = false;
        var control = new Thread(() =>
        {
            try { using var input = Console.OpenStandardInput(); var b = new byte[64]; while (input.Read(b, 0, b.Length) > 0) { } } catch (IOException) { }
            Volatile.Write(ref controllerClosed, true);
        }) { IsBackground = true };
        control.Start();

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
            uint wait = Native.WaitForSingleObject(process.hProcess, 25);
            Observe();
            if (wait == Native.WAIT_OBJECT_0) break;
            if (wait != Native.WAIT_TIMEOUT) throw new Win32Exception();
            if (clock.ElapsedMilliseconds >= timeoutMs) forced = "timeout";
            else if (stdout.Truncated || stderr.Truncated) forced = "output-limit";
            else if (Volatile.Read(ref controllerClosed)) forced = "controller-closed";
            if (forced != null)
            {
                Native.TerminateJobObject(job, 1);
                Native.WaitForSingleObject(process.hProcess, 5000);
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
        stdout.Thread.Join(3000);
        stderr.Thread.Join(3000);
        if (forced == null && (stdout.Truncated || stderr.Truncated)) forced = "output-limit";
        Native.GetExitCodeProcess(process.hProcess, out uint exitCode);
        Native.CloseHandle(process.hProcess);
        string status = forced ?? (exitCode == 0 ? "ok" : "exit-failed");
        Emit(w =>
        {
            w.WriteString("event", "result"); w.WriteNumber("protocol", 1); w.WriteString("status", status);
            w.WriteNumber("exitCode", exitCode); w.WriteBoolean("runnerInJob", runnerInJob); w.WriteBoolean("childInJob", true);
            w.WriteString("treeCleanup", active == 0 ? "confirmed" : "unverified"); w.WriteNumber("activeProcesses", active);
            w.WriteNumber("drainMs", drainMs); w.WriteNumber("lingeringTerminated", lingering);
            w.WriteStartArray("processIds"); foreach (var id in seen) w.WriteNumberValue(id); w.WriteEndArray();
            w.WriteString("stdoutBase64", Convert.ToBase64String(stdout.Bytes())); w.WriteBoolean("stdoutTruncated", stdout.Truncated);
            w.WriteString("stderrBase64", Convert.ToBase64String(stderr.Bytes())); w.WriteBoolean("stderrTruncated", stderr.Truncated);
        });
        return 0;
    }
}
