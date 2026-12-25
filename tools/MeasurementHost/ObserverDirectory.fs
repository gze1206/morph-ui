module MeasurementHost.ObserverDirectory

open System
open System.IO
open System.Runtime.InteropServices
open System.Security.Cryptography

// This local stand-in is not a durable or protected object store.
type ReadResult = Missing | Corrupt | Found of byte array

module private Native =
    [<DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)>]
    extern bool createWindows(string path, nativeint securityAttributes)
    [<DllImport("libc", EntryPoint = "mkdir", SetLastError = true)>]
    extern int mkdirUnix(string path, uint32 mode)
    let create path =
        if OperatingSystem.IsWindows() then createWindows(path, 0n)
        elif OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() then mkdirUnix(path, 0x1C0u) = 0
        else false

type DirectoryLog(root: string) =
    let path (sequence: int64) = Path.Combine(root, sequence.ToString("D20", Globalization.CultureInfo.InvariantCulture))
    let sync = obj()
    let mutable depth = 0
    // One writer at a time across instances: an exclusive handle on a lock file inside the log directory.
    // A reader never takes it. Nested calls on the same instance reuse the held handle.
    member _.Exclusive(action: unit -> 'a, refused: 'a) : 'a =
        lock sync (fun () ->
            if depth > 0 then
                depth <- depth + 1
                try action () finally depth <- depth - 1
            else
                let deadline = DateTime.UtcNow.AddSeconds(10.)
                let mutable handle: FileStream = null
                let mutable trying = Directory.Exists root
                while trying do
                    try
                        handle <- new FileStream(Path.Combine(root, ".writer"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)
                        trying <- false
                    with
                    | :? IOException when DateTime.UtcNow < deadline -> Threading.Thread.Sleep(5)
                    | _ -> trying <- false
                if isNull handle then refused
                else
                    depth <- 1
                    try action () finally depth <- 0; handle.Dispose())
    member _.TryCreate(sequence: int64, bytes: byte array) =
        try
            if sequence <= 0L || isNull bytes || bytes.Length = 0 || bytes.Length > 1048576 || not (Directory.Exists root) then false
            else
                let directory = path sequence
                if not (Native.create directory) then false
                else
                    let payload = Array.append bytes (SHA256.HashData bytes)
                    use file = new FileStream(Path.Combine(directory, "entry"), FileMode.CreateNew, FileAccess.Write, FileShare.None)
                    file.Write(payload, 0, payload.Length)
                    file.Flush(true)
                    true
        with _ -> false
    member _.Read(sequence: int64) =
        try
            if sequence <= 0L || not (Directory.Exists root) then Corrupt
            else
                let directory = path sequence
                let attributes =
                    try Some (File.GetAttributes directory)
                    with :? FileNotFoundException -> None | :? DirectoryNotFoundException -> None
                match attributes with
                | None -> Missing
                | Some flags when (flags &&& FileAttributes.Directory) = enum 0 || (flags &&& FileAttributes.ReparsePoint) <> enum 0 -> Corrupt
                | Some _ ->
                    let bytes = File.ReadAllBytes(Path.Combine(directory, "entry"))
                    if bytes.Length <= 32 || bytes.Length > 1048608 then Corrupt
                    else
                        let value = bytes[..bytes.Length-33]
                        if CryptographicOperations.FixedTimeEquals(SHA256.HashData value, bytes[bytes.Length-32..]) then Found value
                        else Corrupt
        with _ -> Corrupt

