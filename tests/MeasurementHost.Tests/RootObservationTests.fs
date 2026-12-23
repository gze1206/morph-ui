module MeasurementHost.RootObservationTests

open System
open System.IO
open System.Runtime.InteropServices
open Microsoft.Win32.SafeHandles
open Xunit
open MeasurementHost.RootObservation

[<DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)>]
extern SafeFileHandle private CreateFileW(string path, uint32 access, uint32 share, nativeint security, uint32 creation, uint32 flags, nativeint templateHandle)
let private openEntry path = CreateFileW(path, 0u, 7u, 0n, 3u, 0x02200000u, 0n)

// GH-164 AC-9: actual open directory handles yield stable distinct identities.
[<Fact>]
let ``windows directory identity is observed from the handle`` () =
    if OperatingSystem.IsWindows() then
        let basePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))
        let first = Path.Combine(basePath, "first")
        let second = Path.Combine(basePath, "second")
        Directory.CreateDirectory(first) |> ignore
        Directory.CreateDirectory(second) |> ignore
        try
            use a = openEntry first
            use b = openEntry first
            use c = openEntry second
            Assert.False(a.IsInvalid || b.IsInvalid || c.IsInvalid)
            let identity = observe a
            Assert.True(identity.IsSome)
            Assert.Equal(identity, observe b)
            Assert.NotEqual(identity, observe c)
        finally Directory.Delete(basePath, true)
