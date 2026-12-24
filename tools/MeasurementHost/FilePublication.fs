module MeasurementHost.FilePublication

open System
open System.IO
open System.Runtime.InteropServices
open Microsoft.Win32.SafeHandles
open MeasurementHost.FormalAttempt

[<DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)>]
extern SafeFileHandle private CreateFileW(string name, uint32 access, uint32 share, nativeint security, uint32 creation, uint32 flags, nativeint templateHandle)
[<DllImport("kernel32.dll", SetLastError = true)>]
extern bool private FlushFileBuffers(SafeFileHandle handle)
[<DllImport("libc", EntryPoint = "open", SetLastError = true)>]
extern int private openDirectory(string path, int flags)
[<DllImport("libc", EntryPoint = "fsync", SetLastError = true)>]
extern int private fsync(int fd)
[<DllImport("libc", EntryPoint = "close", SetLastError = true)>]
extern int private closeFd(int fd)

let private flushDirectory directory =
    if OperatingSystem.IsWindows() then
        use h = CreateFileW(directory, 0x40000000u, 7u, 0n, 3u, 0x02000000u, 0n)
        not h.IsInvalid && FlushFileBuffers(h)
    elif OperatingSystem.IsLinux() then
        let fd = openDirectory(directory, 0x10000)
        if fd < 0 then false
        else try fsync(fd) = 0 finally closeFd(fd) |> ignore
    else false

// An experimental filesystem primitive. It does not validate a host, a directory handle, ACLs, or an anchor.
// A failed move or destination directory flush is uncertain; a failed intent flush precedes publication.
// Any intent or temporary file still present is retained.
let internal publishWithIo (writeFile: FileStream -> byte array -> unit) (flushFile: FileStream -> unit) (syncDirectory: string -> bool) (directory: string) (name: string) (bytes: byte array) : Publication =
    let validName =
        not (String.IsNullOrWhiteSpace name) && name <> "." && name <> ".." &&
        name = Path.GetFileName(name) && not (name.Contains('/') || name.Contains('\\') || name.Contains(':'))
    if String.IsNullOrWhiteSpace directory || not validName || isNull bytes || not (OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) then Failed
    else
        let mutable moving = false
        try
            let destination = Path.Combine(directory, name)
            let temporary = Path.Combine(directory, ".pending-" + Guid.NewGuid().ToString("N"))
            // Keep an independently flushed intent until the destination and its directory are durable.
            // A move removes the temporary name, so it cannot itself record a crash before directory flush.
            let intent = Path.Combine(directory, ".pending-intent-" + Guid.NewGuid().ToString("N"))
            do
                use file = new FileStream(intent, FileMode.CreateNew, FileAccess.Write, FileShare.None)
                file.WriteByte(1uy)
                file.Flush(true)
            if not (syncDirectory directory) then Failed
            else
                do
                    use file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)
                    writeFile file bytes
                    flushFile file
                moving <- true
                let moved, _ = MeasurementHost.PlatformProbe.NoReplaceMove(temporary, destination)
                if not moved then Uncertain
                elif not (syncDirectory directory) then Uncertain
                else
                    File.Delete(intent)
                    Durable
        with _ -> if moving then Uncertain else Failed

let internal publishWith (flushFile: FileStream -> unit) (syncDirectory: string -> bool) (directory: string) (name: string) (bytes: byte array) : Publication =
    publishWithIo (fun file bytes -> file.Write(bytes, 0, bytes.Length)) flushFile syncDirectory directory name bytes

// Production uses the same publication path with the real platform flush operations.
let Publish directory name bytes =
    publishWith (fun file -> file.Flush(true)) flushDirectory directory name bytes
