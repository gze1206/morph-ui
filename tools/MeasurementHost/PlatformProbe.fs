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

/// Isolated experiments only; these observations do not authorize a host.
type PlatformProbe =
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
