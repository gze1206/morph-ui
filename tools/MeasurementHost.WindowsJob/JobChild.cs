using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MeasurementHost.WindowsJobNative;

// This class is not connected to the formal runner. The caller owns the returned job.
public sealed class JobChild
{
    sealed record PendingCleanup(int Pid, SafeFileHandle Job, SafeFileHandle Process);
    static readonly object pendingGate = new();
    static readonly List<PendingCleanup> pending = [];
    readonly SafeFileHandle job;
    readonly SafeFileHandle process;
    bool released;
    public Stream Stdout { get; }
    public Stream Stderr { get; }
    internal IntPtr JobHandleForTest => job.DangerousGetHandle();

    JobChild(SafeFileHandle job, SafeFileHandle process, Stream stdout, Stream stderr)
        => (this.job, this.process, Stdout, Stderr) = (job, process, stdout, stderr);

    static void Require(bool condition)
    {
        if (!condition) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    // CommandLineToArgvW-compatible quoting, also used by the existing GH-51 helper.
    static string Quote(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0) return arg;
        var result = new StringBuilder("\"");
        for (int i = 0; i < arg.Length; i++)
        {
            int slashes = 0;
            while (i < arg.Length && arg[i] == '\\') { slashes++; i++; }
            if (i == arg.Length) { result.Append('\\', slashes * 2); break; }
            if (arg[i] == '"') result.Append('\\', slashes * 2 + 1).Append('"');
            else result.Append('\\', slashes).Append(arg[i]);
        }
        return result.Append('"').ToString();
    }

    public static JobChild Start(string executable, string[] arguments, string workingDirectory, KeyValuePair<string, string>[] environment)
        => StartCore(executable, arguments, workingDirectory, environment, false, false, null, false, false, false, false, null);

    internal static JobChild StartWithoutJobForTest(string executable, string[] arguments, string workingDirectory,
        KeyValuePair<string, string>[] environment, Action<int> created)
        => StartCore(executable, arguments, workingDirectory, environment, true, false, created, false, false, false, false, null);

    internal static JobChild StartWithInheritableJobForTest(string executable, string[] arguments, string workingDirectory,
        KeyValuePair<string, string>[] environment, Action<int> created)
        => StartCore(executable, arguments, workingDirectory, environment, false, true, created, false, false, false, false, null);

    internal static JobChild StartWithCleanupFailureForTest(string executable, string[] arguments, string workingDirectory,
        KeyValuePair<string, string>[] environment, Action<int> created, bool failTerminate, bool failWait, bool failScope)
        => StartCore(executable, arguments, workingDirectory, environment, true, false, created, failTerminate, failWait, failScope, false, null);

    internal static JobChild StartWithAssignedFailureForTest(string executable, string[] arguments, string workingDirectory,
        KeyValuePair<string, string>[] environment, Action<int, SafeFileHandle> afterResume,
        bool failJobTermination, bool failTerminate, bool failWait, bool failScope)
        => StartCore(executable, arguments, workingDirectory, environment, false, false, null,
            failTerminate, failWait, failScope, failJobTermination, afterResume);

    // Unconfirmed cleanup retains both handles until an explicit successful retry.
    public static int[] PendingProcessIds()
    {
        lock (pendingGate) return pending.Select(item => item.Pid).Distinct().ToArray();
    }

    public static bool RetryPendingCleanup(int pid) => RetryPendingCleanupCore(pid, false, false, false, false);

    internal static bool RetryPendingCleanupForTest(int pid, bool failJobTermination, bool failTerminate, bool failWait, bool failScope)
        => RetryPendingCleanupCore(pid, failJobTermination, failTerminate, failWait, failScope);

    static bool RetryPendingCleanupCore(int pid, bool failJobTermination, bool failTerminate, bool failWait, bool failScope)
    {
        lock (pendingGate)
        {
            var items = pending.Where(item => item.Pid == pid).ToArray();
            if (items.Length == 0) return false;
            foreach (var item in items)
            {
                if (!StopAndConfirm(item.Job, item.Process, failTerminate, failWait, failScope, failJobTermination)) return false;
                pending.Remove(item);
                item.Process.Dispose();
                item.Job.Dispose();
            }
            return true;
        }
    }

    static bool StopAndConfirm(SafeFileHandle job, SafeFileHandle process, bool failTerminate, bool failWait, bool failScope, bool failJobTermination)
    {
        try
        {
            bool jobTerminated = !failJobTermination && Native.TerminateJobObject(job, 1);
            bool processTerminated = !failTerminate && Native.TerminateProcess(process.DangerousGetHandle(), 1);
            uint wait = failWait ? uint.MaxValue : Native.WaitForSingleObject(process.DangerousGetHandle(), (processTerminated || failScope) ? 10000u : 0u);
            if (wait != Native.WAIT_OBJECT_0) return false;
            return ConfirmEmpty(() =>
            {
                if (failScope || !Native.QueryInformationJobObject(job, Native.JobObjectBasicAccountingInformation, out Native.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION info,
                    Marshal.SizeOf<Native.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION>(), IntPtr.Zero)) return null;
                return info.ActiveProcesses;
            }, jobTerminated ? 10000 : 0);
        }
        catch { return false; }
    }

    static JobChild StartCore(string executable, string[] arguments, string workingDirectory,
        KeyValuePair<string, string>[] environment, bool omitJobForTest, bool inheritableJobForTest, Action<int>? createdForTest,
        bool failTerminateForTest, bool failWaitForTest, bool failScopeForTest, bool failJobTerminationForTest,
        Action<int, SafeFileHandle>? afterResumeForTest)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10)) throw new PlatformNotSupportedException();
        lock (pendingGate)
            if (pending.Count != 0) throw new InvalidOperationException("Unconfirmed child cleanup requires recovery");
        if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathFullyQualified(executable) ||
            !executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || executable.Contains('\0') ||
            string.IsNullOrWhiteSpace(workingDirectory) || !Path.IsPathFullyQualified(workingDirectory) || workingDirectory.Contains('\0') ||
            arguments is null || arguments.Any(a => a is null || a.Contains('\0')) || environment is null)
            throw new ArgumentException("Invalid child specification");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in environment)
            if (string.IsNullOrEmpty(pair.Key) || pair.Key.Contains('=') || pair.Key.Contains('\0') ||
                pair.Value is null || pair.Value.Contains('\0') || !names.Add(pair.Key))
                throw new ArgumentException("Invalid environment");

        var env = string.Concat(environment.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => p.Key + "=" + p.Value + "\0")) + "\0";
        if (environment.Length == 0) env += "\0";
        IntPtr jobSecurity = IntPtr.Zero;
        if (inheritableJobForTest)
        {
            var security = new Native.SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<Native.SECURITY_ATTRIBUTES>(), bInheritHandle = 1 };
            jobSecurity = Marshal.AllocHGlobal(Marshal.SizeOf<Native.SECURITY_ATTRIBUTES>());
            Marshal.StructureToPtr(security, jobSecurity, false);
        }
        SafeFileHandle job;
        try { job = Native.CreateJobObjectW(jobSecurity, null); }
        finally { if (jobSecurity != IntPtr.Zero) Marshal.FreeHGlobal(jobSecurity); }
        if (job.IsInvalid) { job.Dispose(); throw new Win32Exception(); }
        SafeFileHandle? outputRead = null, outputWrite = null, errorRead = null, errorWrite = null, input = null;
        SafeFileHandle? processHandle = null;
        FileStream? stdout = null, stderr = null;
        IntPtr attributes = IntPtr.Zero, jobs = IntPtr.Zero, handles = IntPtr.Zero, envBlock = IntPtr.Zero;
        bool attributesReady = false, transferred = false, created = false, retained = false;
        Native.PROCESS_INFORMATION child = default;
        try
        {
            Require(Native.GetHandleInformation(job, out uint handleFlags) && (handleFlags & 1) == 0);
            var limits = new Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            limits.Basic.LimitFlags = Native.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            Require(Native.SetInformationJobObject(job, Native.JobObjectExtendedLimitInformation, ref limits, Marshal.SizeOf(limits)));
            var inheritable = new Native.SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<Native.SECURITY_ATTRIBUTES>(), bInheritHandle = 1 };
            Require(Native.CreatePipe(out outputRead, out outputWrite, ref inheritable, 0));
            Require(Native.CreatePipe(out errorRead, out errorWrite, ref inheritable, 0));
            Require(Native.SetHandleInformation(outputRead, 1, 0) && Native.SetHandleInformation(errorRead, 1, 0));
            input = Native.CreateFileW("NUL", 0x80000000, 3, ref inheritable, 3, 0, IntPtr.Zero);
            Require(!input.IsInvalid);
            IntPtr size = IntPtr.Zero;
            Native.InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref size);
            if (size == IntPtr.Zero) throw new Win32Exception();
            attributes = Marshal.AllocHGlobal(size);
            jobs = Marshal.AllocHGlobal(IntPtr.Size);
            handles = Marshal.AllocHGlobal(3 * IntPtr.Size);
            Require(Native.InitializeProcThreadAttributeList(attributes, 2, 0, ref size));
            attributesReady = true;
            Marshal.WriteIntPtr(jobs, job.DangerousGetHandle());
            Marshal.WriteIntPtr(handles, 0, input.DangerousGetHandle());
            Marshal.WriteIntPtr(handles, IntPtr.Size, outputWrite.DangerousGetHandle());
            Marshal.WriteIntPtr(handles, 2 * IntPtr.Size, errorWrite.DangerousGetHandle());
            if (!omitJobForTest)
                Require(Native.UpdateProcThreadAttribute(attributes, 0, Native.PROC_THREAD_ATTRIBUTE_JOB_LIST, jobs, IntPtr.Size, IntPtr.Zero, IntPtr.Zero));
            Require(Native.UpdateProcThreadAttribute(attributes, 0, Native.PROC_THREAD_ATTRIBUTE_HANDLE_LIST, handles, 3 * IntPtr.Size, IntPtr.Zero, IntPtr.Zero));
            var startup = new Native.STARTUPINFOEX { lpAttributeList = attributes };
            startup.StartupInfo.cb = Marshal.SizeOf<Native.STARTUPINFOEX>();
            startup.StartupInfo.dwFlags = Native.STARTF_USESTDHANDLES;
            startup.StartupInfo.hStdInput = input.DangerousGetHandle();
            startup.StartupInfo.hStdOutput = outputWrite.DangerousGetHandle();
            startup.StartupInfo.hStdError = errorWrite.DangerousGetHandle();
            envBlock = Marshal.StringToHGlobalUni(env);
            var command = new StringBuilder(string.Join(" ", new[] { executable }.Concat(arguments).Select(Quote)));
            // Suspended, with Job assignment and the exact inheritable handle list at creation.
            created = Native.CreateProcessW(executable, command, IntPtr.Zero, IntPtr.Zero, true,
                Native.EXTENDED_STARTUPINFO_PRESENT | Native.CREATE_NO_WINDOW | 0x4u | 0x400u,
                envBlock, workingDirectory, ref startup, out child);
            Require(created);
            createdForTest?.Invoke(child.dwProcessId);
            Require(Native.IsProcessInJob(child.hProcess, job, out bool assigned) && assigned);
            Require(Native.ResumeThread(child.hThread) != uint.MaxValue);
            afterResumeForTest?.Invoke(child.dwProcessId, job);
            Native.CloseHandle(child.hThread);
            child.hThread = IntPtr.Zero;
            outputWrite.Dispose(); outputWrite = null;
            errorWrite.Dispose(); errorWrite = null;
            input.Dispose(); input = null;
            stdout = new FileStream(outputRead, FileAccess.Read, 4096, false);
            outputRead = null;
            stderr = new FileStream(errorRead, FileAccess.Read, 4096, false);
            errorRead = null;
            processHandle = new SafeFileHandle(child.hProcess, true);
            child.hProcess = IntPtr.Zero;
            var result = new JobChild(job, processHandle, stdout, stderr);
            transferred = true;
            return result;
        }
        finally
        {
            if (child.hThread != IntPtr.Zero) Native.CloseHandle(child.hThread);
            if (!transferred && child.hProcess != IntPtr.Zero)
            {
                processHandle = new SafeFileHandle(child.hProcess, true);
                child.hProcess = IntPtr.Zero;
            }
            if (!transferred && processHandle is not null)
            {
                if (!StopAndConfirm(job, processHandle, failTerminateForTest, failWaitForTest, failScopeForTest, failJobTerminationForTest))
                {
                    lock (pendingGate) pending.Add(new PendingCleanup(child.dwProcessId, job, processHandle));
                    retained = true;
                }
                else processHandle.Dispose();
            }
            if (attributesReady) Native.DeleteProcThreadAttributeList(attributes);
            if (attributes != IntPtr.Zero) Marshal.FreeHGlobal(attributes);
            if (jobs != IntPtr.Zero) Marshal.FreeHGlobal(jobs);
            if (handles != IntPtr.Zero) Marshal.FreeHGlobal(handles);
            if (envBlock != IntPtr.Zero) Marshal.FreeHGlobal(envBlock);
            outputRead?.Dispose(); outputWrite?.Dispose(); errorRead?.Dispose(); errorWrite?.Dispose(); input?.Dispose();
            if (!transferred)
            {
                if (!retained) job.Dispose();
                stdout?.Dispose();
                stderr?.Dispose();
            }
        }
    }

    public bool WaitForExit(int milliseconds)
    {
        if (milliseconds < 0) throw new ArgumentOutOfRangeException(nameof(milliseconds));
        uint result = Native.WaitForSingleObject(process.DangerousGetHandle(), (uint)milliseconds);
        if (result == Native.WAIT_OBJECT_0) return true;
        if (result == Native.WAIT_TIMEOUT) return false;
        throw new Win32Exception();
    }

    public int ExitCode
    {
        get { Require(Native.GetExitCodeProcess(process.DangerousGetHandle(), out uint code)); return unchecked((int)code); }
    }

    public bool TerminateScope()
    {
        if (!Native.TerminateJobObject(job, 1)) return false;
        return ConfirmEmpty(() =>
        {
            if (!Native.QueryInformationJobObject(job, Native.JobObjectBasicAccountingInformation, out Native.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION info,
                Marshal.SizeOf<Native.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION>(), IntPtr.Zero)) return null;
            return info.ActiveProcesses;
        }, 10000);
    }

    internal static bool ConfirmEmpty(Func<uint?> query, int timeoutMs)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            var active = query();
            if (!active.HasValue) return false;
            if (active.Value == 0) return true;
            if (timer.ElapsedMilliseconds < timeoutMs) Thread.Sleep(20);
        } while (timer.ElapsedMilliseconds < timeoutMs);
        return false;
    }

    public void ReleaseScope()
    {
        if (released) throw new InvalidOperationException("Scope already released");
        released = true;
        try { job.Dispose(); } finally { process.Dispose(); }
    }
}
