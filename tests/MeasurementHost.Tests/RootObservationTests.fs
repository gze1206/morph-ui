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

// GH-164 AC-9: missing data, malformed identities, reparse points and query failures fail closed.
[<Fact>]
let ``directory observations reject incomplete or failed queries`` () =
    let good = { Volume = 1UL; IdLow = 2UL; IdHigh = 3UL }
    let identity () = Some good
    Assert.Equal(Some good, selectObservation (fun () -> Some 0x10u) identity)
    for flags in [None; Some 0u; Some 0x410u] do
        let mutable called = false
        Assert.True((selectObservation (fun () -> flags) (fun () -> called <- true; identity())).IsNone)
        Assert.False(called)
    let ids = [None; Some { good with Volume = 0UL }; Some { good with IdLow = 0UL; IdHigh = 0UL }]
    for id in ids do Assert.True((selectObservation (fun () -> Some 0x10u) (fun () -> id)).IsNone)
    Assert.True((selectObservation (fun () -> raise (IOException("attributes failed"))) identity).IsNone)
    Assert.True((selectObservation (fun () -> Some 0x10u) (fun () -> raise (IOException("identity failed")))).IsNone)
    Assert.True((observe null).IsNone)

// GH-164 AC-9: an open file and a closed handle are never directory evidence.
[<Fact>]
let ``windows observation rejects files and closed handles`` () =
    if OperatingSystem.IsWindows() then
        let path = Path.GetTempFileName()
        try
            use file = openEntry path
            Assert.False(file.IsInvalid)
            Assert.True((observe file).IsNone)
            file.Dispose()
            Assert.True((observe file).IsNone)
        finally File.Delete(path)
