module MeasurementHost.WindowsJobBoundaryTests

open System
open System.IO
open Xunit
open MeasurementHost.CollectionAdapter

// GH-164 AC-9: the real boundary is separate from the refusing default.
[<Fact>]
let ``windows job boundary is available without activating the default`` () =
    let boundaryType = typeof<IIsolationBoundary>.Assembly.GetType("MeasurementHost.WindowsJobBoundary+Boundary")
    Assert.NotNull(boundaryType)
    let boundary = Activator.CreateInstance(boundaryType) :?> IIsolationBoundary
    if OperatingSystem.IsWindows() then
        let executable = Path.Combine(Environment.SystemDirectory, "cmd.exe")
        let spec = { Executable = executable; Arguments = ["/d"; "/c"; "echo isolation-ok"]; WorkingDirectory = Environment.SystemDirectory; Environment = [] }
        match boundary.Launch spec with
        | Started child ->
            try
                use output = new StreamReader(child.Stdout)
                Assert.True(child.WaitForExit(10000))
                Assert.Equal("isolation-ok", output.ReadToEnd().Trim())
                Assert.Equal(Confirmed, child.TerminateScope())
            finally child.ReleaseScope()
        | result -> failwithf "Expected a Job-isolated child, got %A" result
    Assert.Equal(UnspecifiedJobHandle, (defaultBoundary ()).JobHandle)
